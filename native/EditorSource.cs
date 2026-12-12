using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using System.Xml;

namespace BugPet
{
    // Passive, bounded reads only. No keyboard hooks, clipboard polling, compiling or saving.
    static partial class EditorSource
    {
        const int Limit=512*1024;
        static readonly Regex SourceName=new Regex(@"\.(c|cc|cpp|cxx|h|hpp|hh)$", RegexOptions.IgnoreCase);
        internal static bool IsSource(string path) { return LanguageChecks.For(path)!=null; }
        [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out int pid);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd,StringBuilder text,int length);
        [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr hwnd,ChildVisitor callback,IntPtr data);
        delegate bool ChildVisitor(IntPtr child,IntPtr data);
        [DllImport("user32.dll",CharSet=CharSet.Unicode,EntryPoint="SendMessageTimeoutW")]
        static extern IntPtr ReadText(IntPtr hwnd,uint message,IntPtr wParam,StringBuilder buffer,uint flags,uint timeout,out IntPtr result);
        [DllImport("user32.dll",CharSet=CharSet.Unicode,EntryPoint="SendMessageTimeoutW")]
        static extern IntPtr Query(IntPtr hwnd,uint message,IntPtr wParam,IntPtr unused,uint flags,uint timeout,out IntPtr result);

        internal static string ProgramName(IntPtr handle)
        {
            int pid;
            GetWindowThreadProcessId(handle,out pid);
            if (pid==0) return "";
            try { using(var p=Process.GetProcessById(pid)) return p.ProcessName.ToLowerInvariant(); }
            catch { return ""; }
        }

        static string Class(IntPtr hwnd)
        {
            var result=new StringBuilder(128);
            GetClassName(hwnd,result,result.Capacity);
            return result.ToString();
        }

        static IEnumerable<IntPtr> Children(IntPtr hwnd)
        {
            var result=new List<IntPtr>();
            if(hwnd!=IntPtr.Zero) EnumChildWindows(hwnd,delegate(IntPtr child,IntPtr unused) {
                if(IsWindowVisible(child)) result.Add(child);
                return result.Count<500;
            },IntPtr.Zero);
            return result;
        }

        static string Text(IntPtr hwnd)
        {
            IntPtr length,actual;
            if(hwnd==IntPtr.Zero || Query(hwnd,14,IntPtr.Zero,IntPtr.Zero,2,100,out length)==IntPtr.Zero ||
                length.ToInt64()<1 || length.ToInt64()>Limit) return "";
            var buffer=new StringBuilder(length.ToInt32()+1);
            ReadText(hwnd,13,(IntPtr)buffer.Capacity,buffer,2,150,out actual);
            return buffer.ToString();
        }

        static string FileText(string path)
        {
            if (String.IsNullOrEmpty(path) || !File.Exists(path)) return "";
            using(var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            {
                if (f.Length>Limit || f.Length==0) return "";
                byte[] bytes=new byte[f.Length];
                int n=0,r;
                while(n<bytes.Length && (r=f.Read(bytes,n,bytes.Length-n))>0) n+=r;
                string value;
                try { value=new UTF8Encoding(false,true).GetString(bytes,0,n); }
                catch(DecoderFallbackException) { value=Encoding.GetEncoding(936).GetString(bytes,0,n); }
                return value.TrimStart('\uFEFF');
            }
        }

        static string ProjectFile(string project,string name)
        {
            if (String.IsNullOrEmpty(project) || !File.Exists(project)) return null;
            string root=Path.GetDirectoryName(project)+Path.DirectorySeparatorChar;
            string direct=Path.Combine(root,name);
            if (File.Exists(direct)) return direct;
            using (var reader=XmlReader.Create(project,new XmlReaderSettings { DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=2000000 }))
            {
                while(reader.ReadToFollowing("FilePath"))
                {
                    string rel=reader.ReadElementContentAsString();
                    if (Path.IsPathRooted(rel) || !String.Equals(Path.GetFileName(rel),name,StringComparison.OrdinalIgnoreCase)) continue;
                    string resolved=Path.GetFullPath(Path.Combine(root,rel));
                    if (resolved.StartsWith(root,StringComparison.OrdinalIgnoreCase) && File.Exists(resolved)) return resolved;
                }
            }
            return null;
        }

        static string ProjectChild(string root,string relative)
        {
            if(String.IsNullOrWhiteSpace(relative)) relative=".";
            if(Path.IsPathRooted(relative)) return null;
            var full=Path.GetFullPath(Path.Combine(root,relative));
            if(!String.Equals(full.TrimEnd('\\','/'),root.TrimEnd('\\','/'),StringComparison.OrdinalIgnoreCase) &&
                !full.StartsWith(root.TrimEnd('\\','/')+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)) return null;
            var segment=full;
            while(!String.Equals(segment.TrimEnd('\\','/'),root.TrimEnd('\\','/'),StringComparison.OrdinalIgnoreCase))
            {
                if((File.Exists(segment)||Directory.Exists(segment)) &&
                    (File.GetAttributes(segment)&FileAttributes.ReparsePoint)!=0) return null;
                segment=Path.GetDirectoryName(segment.TrimEnd('\\','/'));
                if(segment==null) return null;
            }
            return full;
        }

        static string XmlValue(XmlNode parent,string name)
        {
            var match=parent==null ? null : parent.SelectSingleNode(name);
            return match==null ? "" : match.InnerText.Trim();
        }

        internal static string ReadKeilOutput(string html)
        {
            var start=Regex.Match(html,@"<h2\b[^>]*>\s*Output\s*:\s*</h2\s*>",RegexOptions.IgnoreCase);
            if(!start.Success) return "";
            var body=html.Substring(start.Index+start.Length);
            var end=Regex.Match(body,@"</pre\s*>",RegexOptions.IgnoreCase);
            if(!end.Success || !Regex.IsMatch(body.Substring(0,end.Index),@"(?im)^\s*Build Time Elapsed\s*:")) return "";
            return System.Net.WebUtility.HtmlDecode(body.Substring(0,end.Index)).Trim();
        }

        internal static string BuildLog(string project,string file)
        {
            if (String.IsNullOrEmpty(project) || String.IsNullOrEmpty(file) || !File.Exists(file)) return "";
            try
            {
                var doc=new XmlDocument { XmlResolver=null };
                using(var reader=XmlReader.Create(project,new XmlReaderSettings { DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=2000000 }))
                    doc.Load(reader);
                string root=Path.GetDirectoryName(Path.GetFullPath(project));
                string source=Path.GetFullPath(file);
                var valid=doc.SelectNodes("/Project/Targets/Target").Cast<XmlNode>().Where(t=>
                    t.SelectNodes("Groups/Group/Files/File/FilePath").Cast<XmlNode>().Any(n=>
                        String.Equals(ProjectChild(root,n.InnerText.Trim()),source,StringComparison.OrdinalIgnoreCase))).ToArray();
                // The visible file alone cannot identify which of several targets was built.
                if(valid.Length!=1) return "";
                var options=valid[0].SelectSingleNode("TargetOption/TargetCommonOption");
                var output=ProjectChild(root,XmlValue(options,"OutputDirectory"));
                var name=XmlValue(options,"OutputName");
                var threshold=File.GetLastWriteTimeUtc(source);
                var projectStamp=File.GetLastWriteTimeUtc(project);
                if(projectStamp>threshold) threshold=projectStamp;
                if(output!=null && name.Length>0 && name.IndexOfAny(Path.GetInvalidFileNameChars())<0 && name!="." && name!="..")
                {
                    string item=ProjectChild(root,Path.Combine(output.Substring(root.Length).TrimStart('\\','/'),
                        Path.GetFileNameWithoutExtension(name)+".build_log.htm"));
                    if(item!=null && File.Exists(item) && File.GetLastWriteTimeUtc(item)>=threshold)
                    {
                        string data=ReadKeilOutput(FileText(item));
                        if(data.Length>0) return data;
                        // A current build log may still be writing; don't revive older diagnostics.
                        return "";
                    }
                }
                var listing=ProjectChild(root,XmlValue(options,"ListingPath"));
                if(listing==null) return "";
                var list=ProjectChild(root,Path.Combine(listing.Substring(root.Length).TrimStart('\\','/'),
                    Path.GetFileNameWithoutExtension(file)+".lst"));
                return list!=null && File.Exists(list) && File.GetLastWriteTimeUtc(list)>=threshold ? FileText(list) : "";
            }
            catch(Exception e)
            {
                if(e is IOException || e is UnauthorizedAccessException || e is XmlException || e is ArgumentException ||
                    e is NotSupportedException || e is System.Security.SecurityException) return "";
                throw;
            }
        }

        static string Output(IntPtr window)
        {
            // Keil's Compile command may only update its Build Output, not the HTML log.
            var root=AutomationElement.FromHandle(window);
            var output=root.FindFirst(TreeScope.Children,new PropertyCondition(AutomationElement.NameProperty,"Build Output"));
            if(output==null) return "";
            var rows=output.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));
            var sb=new StringBuilder();
            for(int i=Math.Max(0,rows.Count-180);i<rows.Count;i++) sb.AppendLine(rows[i].Current.Name);
            return sb.ToString();
        }

        static string KeilBuffer(IntPtr editor,out IntPtr control)
        {
            control=IntPtr.Zero;
            if (editor==IntPtr.Zero) return "";
            foreach(var hwnd in Children(editor))
            {
                string value=Text(hwnd);
                if(Class(hwnd)=="Scintilla" && value.Length>0) { control=hwnd; return value; }
                if (value.Contains("\n") || value.Contains("\r") || value.Contains(";") || value.StartsWith("#")) return value;
            }
            // Some µVision versions expose the document as the accessible name of a pane.
            var panes=AutomationElement.FromHandle(editor).FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Pane));
            foreach (AutomationElement pane in panes)
            {
                var text=pane.Current.Name;
                if(text.Length<=Limit && (text.Contains("\n") || text.Contains("\r"))) return text;
            }
            return "";
        }

        internal static bool SameCode(string current, string saved)
        {
            // Keil may transcode comments differently from the GBK file on disk.
            // Check every source line including literals, ignoring only // comments.
            var a=current.Replace("\r","").TrimEnd().Split('\n');
            var b=saved.Replace("\r","").TrimEnd().Split('\n');
            if(a.Length!=b.Length) return false;
            for(int i=0;i<a.Length;i++)
            {
                if(a[i]==b[i]) continue;
                int p=a[i].IndexOf("//",StringComparison.Ordinal);
                if(p<0 || p!=b[i].IndexOf("//",StringComparison.Ordinal) ||
                    a[i].Substring(0,p)!=b[i].Substring(0,p) || a[i].Substring(0,p).IndexOfAny(new[]{'"','\''})>=0)
                    return false;
            }
            return true;
        }

        internal static SourceView Read(IntPtr hwnd,string pinned,bool onClick)
        {
            if(!String.IsNullOrEmpty(pinned))
            {
                var source=FileText(pinned);
                if(source.Length==0) return null;
                var picked=SourceCheck.Inspect(Path.GetFileName(pinned),source,"手动跟随 · 已保存",null);
                picked.Project=pinned;
                return picked;
            }
            if(hwnd==IntPtr.Zero) return null;
            string app=ProgramName(hwnd);
            if(app=="notepad++" || app=="codeblocks" || app=="devcpp")
            {
                var match=LanguageChecks.Title.Match(Text(hwnd));
                if(!match.Success) return null;
                var buffers=Children(hwnd).Where(h=>Class(h)=="Scintilla").ToArray();
                if(buffers.Length!=1) return null;
                var doc=Text(buffers[0]);
                return doc.Length>0 ? SourceCheck.Inspect(match.Groups[1].Value.Trim(),doc,app,null) : null;
            }
            if(app!="uv4" && app!="uv3" && app!="uv2") return null;
            string caption=Text(hwnd);
            var proj=Regex.Match(caption,@"(?i)^([A-Z]:\\.+?\.uvprojx?)\b");
            string project=proj.Success ? proj.Groups[1].Value : null;
            var mdi=Children(hwnd).FirstOrDefault(h=>Class(h)=="MDIClient");
            IntPtr editor=IntPtr.Zero;
            if(mdi!=IntPtr.Zero) Query(mdi,0x0229,IntPtr.Zero,IntPtr.Zero,2,150,out editor);
            bool active=editor!=IntPtr.Zero;
            if(editor==IntPtr.Zero && mdi!=IntPtr.Zero)
                editor=Children(mdi).FirstOrDefault(h=>SourceName.IsMatch(Text(h).TrimEnd(' ','*')));
            if(editor==IntPtr.Zero) return null;
            string name=Path.GetFileName(Text(editor).TrimEnd(' ','*'));
            if(String.IsNullOrEmpty(name) || !SourceName.IsMatch(name)) return null;
            var file=ProjectFile(project,name);
            string buffer="";
            IntPtr control=IntPtr.Zero;
            try { buffer=KeilBuffer(editor,out control); } catch(ElementNotAvailableException) { }
            string observed=buffer;
            string saved=FileText(file);
            if(buffer.Length==0 && (Text(editor).Contains("*") || saved.Length==0)) return null;
            // Older µVision builds expose GBK bytes as ANSI. Match the exact file bytes
            // before restoring their encoding; never replace a modified buffer with disk text.
            if(buffer.Length!=0 && file!=null && saved.Length!=0 && buffer.Length!=saved.Length)
            {
                byte[] bytes=File.ReadAllBytes(file);
                foreach (int cp in new[] { Encoding.Default.CodePage, 1252, 28591 })
                    if (Encoding.GetEncoding(cp).GetString(bytes)==buffer) { buffer=saved; break; }
            }
            bool savedVersion=buffer.Length==0 || SameCode(buffer,saved);
            if(savedVersion && saved.Length>0 && buffer.Length>0 && !Text(editor).Contains("*")) buffer=saved;
            string log=savedVersion ? BuildLog(project,file) : "";
            if(onClick && savedVersion && log.Length==0 && !Text(editor).Contains("*"))
                try { log=Output(hwnd); } catch(ElementNotAvailableException) { }
            var result=SourceCheck.Inspect(name,buffer.Length==0 ? saved : buffer,
                buffer.Length==0 ? "Keil · 已保存" : "Keil · 编辑区",log);
            if(active && control!=IntPtr.Zero && result.Issue!=null && !String.IsNullOrEmpty(result.Issue.Replacement))
            {
                try {
                    int originalLine=result.Issue.Line;
                    result=CheckLiveLine(control,result,log);
                    if(result.Issue!=null && result.Issue.Line==originalLine && !String.IsNullOrEmpty(result.Issue.Replacement))
                        result.Keil=KeilTarget.Capture(hwnd,mdi,editor,control,observed);
                }
                catch(InvalidOperationException) { }
                catch(DecoderFallbackException) { }
            }
            if(active && control!=IntPtr.Zero && result.Issue!=null && result.Issue.Replacement==null)
                result.Keil=KeilTarget.Capture(hwnd,mdi,editor,control,observed);
            result.Project=project;
            return result;
        }
    }
}
