using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace BugPet
{
    sealed class Finding
    {
        public int Line;
        public string Reason, Replacement, Compiler;
    }

    sealed class SourceView
    {
        public string Name, Source, Origin, Project;
        public Finding Issue;
        public KeilTarget Keil;
        public string Location
        {
            get { return Name + (Issue == null ? "" : " · 第 " + Issue.Line + " 行"); }
        }

        public string Excerpt()
        {
            var b = new StringBuilder();
            b.AppendLine("文件：" + Name + "（" + Origin + "）");
            var language=LanguageChecks.For(Name);
            if(language!=null) b.AppendLine("语言："+language.name);
            if(Issue==null) return b.ToString();
            b.AppendLine("位置：第 " + Issue.Line + " 行");
            b.AppendLine("本地提示：" + Issue.Reason);
            if (!String.IsNullOrEmpty(Issue.Compiler)) b.AppendLine("编译器：" + Issue.Compiler);
            var lines = Source.Split('\n');
            for (int n = Math.Max(1, Issue.Line - 5); n <= Math.Min(lines.Length, Issue.Line + 5); n++)
            {
                string line = lines[n-1];
                b.AppendLine(n + " | " + (line.Length <= 300 ? line : line.Substring(0, 300) + "…"));
            }
            return b.ToString();
        }
    }

    static class SourceCheck
    {
        static readonly Regex Types = new Regex(@"^(?:(?:extern|static|const|volatile|signed|unsigned|code|data|xdata|idata|pdata|bdata|register)\s+)*(?:void|char|short|long|int|float|double|bit|sbit|sfr|sfr16|u?int(?:8|16|32|64)_t|u(?:8|16|32)|bool)\b");
        static readonly Regex Prototype = new Regex(@"\b[A-Za-z_]\w*\s*\([^;{}()]*\)\s*$");
        static readonly Regex Statement = new Regex(@"^(?:return\s+.+|break|continue|[a-zA-Z_]\w*(?:\[[^\]]+\])?\s*(?:\+\+|--|[+\-*/|&]?=[^=].*)|(?:printf|puts|scanf|delay_ms|memset)\s*\(.*\))$");
        static readonly Regex Listing = new Regex(@"^\s*\*{3}\s+(ERROR|WARNING)\s+(\w+)\s+IN LINE\s+(\d+)\s+OF\s+((?:[A-Za-z]:[\\/])?[^:\r\n]+?):\s*(.*)$", RegexOptions.IgnoreCase);
        static readonly Regex Build = new Regex(@"^\s*(.+?\.[a-z0-9]+)(?:\((\d+)(?:,\d+)?\)|:(\d+)(?::\d+)?)\s*:\s*((?:fatal )?(?:error|warning).*)$", RegexOptions.IgnoreCase);
        const string Wide = "，；：（）｛｝【】＝";
        const string Ascii = ",;:(){}[]=";

        // Preserve columns but ignore punctuation inside string literals and comments.
        static string Mask(string line, ref bool comment)
        {
            var clean = line.ToCharArray();
            char quote = '\0';
            for (int i=0; i<line.Length; i++)
            {
                char c = line[i], next = i+1<line.Length ? line[i+1] : '\0';
                if (comment)
                {
                    clean[i]=' ';
                    if (c=='*' && next=='/') { clean[++i]=' '; comment=false; }
                }
                else if (quote!='\0')
                {
                    clean[i]='_';
                    if (c=='\\' && i+1<line.Length) clean[++i]='_';
                    else if (c==quote) quote='\0';
                }
                else if (c=='/' && next=='/') return new string(clean,0,i);
                else if (c=='/' && next=='*') { comment=true; clean[i]=' '; clean[++i]=' '; }
                else if (c=='"' || c=='\'') { quote=c; clean[i]='_'; }
            }
            return new string(clean);
        }

        internal static Finding Local(string source)
        {
            string[] lines=source.Split('\n');
            bool block=false, macro=false;
            string prev="";
            int index=-1, end=0;
            for (int i=0; i<lines.Length; i++)
            {
                if (lines[i].Length > 2000) { prev=""; continue; }
                var masked=Mask(lines[i],ref block).TrimEnd();
                string text=masked.TrimStart();
                if (text=="" || macro || text.StartsWith("#"))
                {
                    if (macro || text.StartsWith("#")) { prev=""; macro=text.EndsWith("\\"); }
                    continue;
                }
                int col=masked.IndexOfAny(Wide.ToCharArray());
                if (col>=0)
                {
                    var normal=Ascii[Wide.IndexOf(masked[col])];
                    return new Finding {Line=i+1,Reason="代码里有中文标点 “"+masked[col]+"”，试试英文 “"+normal+"”。",
                        Replacement=lines[i].Remove(col,1).Insert(col,normal.ToString())};
                }
                bool typed=Types.IsMatch(prev);
                bool nextDecl=Types.IsMatch(text);
                bool boundary=nextDecl || text.StartsWith("}") || Regex.IsMatch(text,@"^(?:if|for|while|return|switch)\b|^[A-Za-z_]\w*\s*(?:\(|[+\-*/]?=[^=])");
                bool proto=typed && !prev.Contains("=") && Prototype.IsMatch(prev);
                bool variable=typed && !proto && Regex.IsMatch(prev,@"\s+[*\s]*[a-zA-Z_]\w*(?:\[\d*\])?(?:\s*=\s*[\w.+-]+)?$");
                if (index>=0 && !prev.EndsWith(";") && !prev.EndsWith("{") &&
                    ((proto && nextDecl) || (boundary && (variable || Statement.IsMatch(prev)))))
                    return new Finding {Line=index+1,Reason=proto ? "函数声明末尾可能漏了分号。若要定义函数，请检查左花括号。" : "上一条语句末尾可能少了英文分号。",
                        Replacement=lines[index].Insert(end,";")};
                var typo=Regex.Match(masked,@"^\s*(pritnf|prinf|pirntf|printff|sacnf)\s*\(");
                if (typo.Success)
                {
                    string name=typo.Groups[1].Value=="sacnf" ? "scanf":"printf";
                    int p=typo.Groups[1].Index;
                    return new Finding {Line=i+1,Reason="函数名可能拼错了，是否想写 "+name+"？",
                        Replacement=lines[i].Remove(p,typo.Groups[1].Length).Insert(p,name)};
                }
                index=i; end=masked.Length; prev=text;
            }
            return null;
        }

        internal static Finding Compiler(string raw, string file, int lineCount)
        {
            Finding warning=null;
            foreach (var row in raw.Split('\n'))
            {
                string s=row.Trim();
                if (s.Length>1200) continue;
                var match=Listing.Match(s);
                string code, name, number;
                if (match.Success)
                {
                    name=match.Groups[4].Value;
                    number=match.Groups[3].Value;
                    code=match.Groups[1].Value+" "+match.Groups[2].Value+": "+match.Groups[5].Value;
                }
                else
                {
                    match=Build.Match(s);
                    if (!match.Success) continue;
                    name=match.Groups[1].Value;
                    number=match.Groups[2].Value+match.Groups[3].Value;
                    code=match.Groups[4].Value;
                }
                int line;
                if (!String.Equals(name.Split('\\','/').Last(),file,StringComparison.OrdinalIgnoreCase) ||
                    !Int32.TryParse(number,out line) || line<1 || line>lineCount) continue;
                var finding=new Finding {Line=line,Compiler=code,Reason="编译器报告了问题，请先检查这一行和上一行。"};
                if (!code.StartsWith("warning",StringComparison.OrdinalIgnoreCase)) return finding;
                if (warning==null) warning=finding;
            }
            return warning;
        }

        static void CheckFunctionName(Finding f,string source)
        {
            var match=Regex.Match(f.Compiler,@"\bC206\b\s*:\s*'([A-Za-z_]\w{3,63})'");
            if(!match.Success) return;
            string called=match.Groups[1].Value;
            f.Reason="C206 · 找不到 "+called+" 的函数声明，请检查拼写或头文件。";
            var lines=source.Split('\n');
            var options=new System.Collections.Generic.HashSet<string>();
            bool comment=false;
            string callLine="";
            for(int row=0;row<lines.Length;row++)
            {
                var line=lines[row];
                if(line.Length>2000) return;
                var masked=Mask(line,ref comment);
                if(row==f.Line-1) callLine=masked;
                var code=masked.Trim();
                if(!Types.IsMatch(code)) continue;
                var decl=Regex.Match(code,@"\b([A-Za-z_]\w*)\s*\(");
                string name=decl.Groups[1].Value;
                if(name==called) return;
                if(name.Length!=called.Length || name[0]!=called[0]) continue;
                int diff=0;
                for(int i=0;i<name.Length;i++)
                    if(name[i]!=called[i]) diff+=Char.IsDigit(name[i]) || Char.IsDigit(called[i]) ? 3 : 1;
                if(diff<=(name.Length>=9?2:1)) options.Add(name);
            }
            if(options.Count!=1) return;
            string lineText=lines[f.Line-1],suggestion=options.First();
            var call=Regex.Match(callLine,@"\b"+Regex.Escape(called)+@"(?=\s*\()");
            if(!call.Success || call.NextMatch().Success || lineText.Length>500) return;
            f.Reason="C206 · "+called+" 没有声明。文件中有 "+suggestion+"，是不是拼错了？";
            f.Replacement=lineText.Remove(call.Index,called.Length).Insert(call.Index,suggestion);
        }

        internal static SourceView Inspect(string file, string source, string origin, string log)
        {
            source=source.Replace("\r\n","\n").Replace('\r','\n');
            var language=LanguageChecks.For(file);
            var local=language!=null && (language.name=="C" || language.name=="C++") ? Local(source) : null;
            if(local==null && language!=null && language.name!="C") local=language.Check(source);
            var build=Compiler(log ?? "",file,source.Count(c=>c=='\n')+1);
            if(build!=null) CheckFunctionName(build,source);
            if (local!=null && build!=null && Math.Abs(build.Line-local.Line)<=1)
                local.Compiler="第 "+build.Line+" 行 · "+build.Compiler;
            var issue=local;
            if (build!=null && (local==null || build.Line+1<local.Line && !build.Compiler.StartsWith("warning",StringComparison.OrdinalIgnoreCase))) issue=build;
            return new SourceView {Name=file,Origin=origin,Source=source,Issue=issue};
        }
    }
}
