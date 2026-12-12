using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace BugPet
{
    // A proposal is tied to one live buffer, never just a path or a tab name.
    sealed class KeilTarget
    {
        internal IntPtr Window, Mdi, Tab, Control;
        internal int Pid;
        internal string Snapshot;

        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
        internal static KeilTarget Capture(IntPtr window, IntPtr mdi, IntPtr tab, IntPtr control, string text)
        {
            int pid;
            GetWindowThreadProcessId(window,out pid);
            return new KeilTarget {Window=window,Mdi=mdi,Tab=tab,Control=control,Snapshot=text,Pid=pid};
        }

        internal bool Matches(KeilTarget other)
        {
            return other!=null && other.Pid==Pid && other.Window==Window && other.Mdi==Mdi &&
                other.Tab==Tab && other.Control==Control && other.Snapshot==Snapshot;
        }
    }

    // Scintilla measures positions in bytes. Locate just the changed token, without
    // re-encoding or rewriting the rest of a GBK or UTF-8 line.
    sealed class TokenEdit
    {
        internal int Start, End;
        internal string Insert;
        internal byte[] Expected;

        internal static TokenEdit Plan(string before,string after,byte[] bytes,bool block=false)
        {
            if(before==null || String.IsNullOrEmpty(after) || before==after || (!block && after.IndexOfAny(new[]{'\r','\n','\0'})>=0)) return null;
            int left=0,right=0;
            while(left<before.Length && left<after.Length && before[left]==after[left]) left++;
            while(right<before.Length-left && right<after.Length-left &&
                before[before.Length-1-right]==after[after.Length-1-right]) right++;
            string insert=after.Substring(left,after.Length-left-right);
            if(insert.Length>(block?512:64) || insert.Any(c=>c>126 || (c<33 && !(block && " \r\n\t".Contains(c))))) return null;
            if(block && before.Substring(left,before.Length-left-right).Any(c=>c>127 && !"，；：（）｛｝【】＝".Contains(c))) return null;

            foreach(int page in new[]{65001,936,1252,28591})
            {
                try {
                    var enc=Encoding.GetEncoding(page,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
                    if(!enc.GetBytes(before).SequenceEqual(bytes)) continue;
                    return new TokenEdit {
                        Start=enc.GetByteCount(before.Substring(0,left)),
                        End=enc.GetByteCount(before.Substring(0,before.Length-right)),
                        Insert=insert,Expected=enc.GetBytes(after)
                    };
                } catch(EncoderFallbackException) { }
            }
            return null;
        }
    }

    static partial class EditorSource
    {
        const uint SciGetLength=2006, SciGetCharAt=2007, SciGetUndoCollection=2019,
            SciGetLineEnd=2136, SciGetReadOnly=2140, SciGetSelectionStart=2143,
            SciGetSelectionEnd=2145, SciSetSel=2160, SciLineStart=2167, SciGetSelections=2570,
            SciBeginUndo=2078, SciEndUndo=2079;
        const string Stale="文件或代码已变化，请在 Keil 里重新点小橘。";
        [DllImport("user32.dll")] static extern bool IsChild(IntPtr parent,IntPtr child);
        [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr hwnd);
        [DllImport("user32.dll",EntryPoint="SendMessageTimeoutA",CharSet=CharSet.Ansi)]
        static extern IntPtr ReplaceSelection(IntPtr hwnd,uint message,IntPtr canUndo,string value,
            uint flags,uint timeout,out IntPtr result);

        static int Sci(IntPtr hwnd,uint message,int w=0,int l=0)
        {
            IntPtr result;
            if(Query(hwnd,message,(IntPtr)w,(IntPtr)l,2,300,out result)==IntPtr.Zero)
                throw new InvalidOperationException();
            // 32-bit Keil returns signed char values zero-extended on 64-bit Windows.
            return message==SciGetCharAt ? unchecked((byte)result.ToInt64()) : result.ToInt32();
        }

        static bool StillActive(KeilTarget t)
        {
            int pid;
            GetWindowThreadProcessId(t.Window,out pid);
            IntPtr active;
            return pid==t.Pid && pid!=0 && IsWindowEnabled(t.Window) && IsWindowVisible(t.Control) &&
                IsWindowEnabled(t.Control) && Class(t.Control)=="Scintilla" &&
                IsChild(t.Window,t.Mdi) && IsChild(t.Tab,t.Control) &&
                Query(t.Mdi,0x0229,IntPtr.Zero,IntPtr.Zero,2,200,out active)!=IntPtr.Zero && active==t.Tab;
        }

        static byte[] LineBytes(IntPtr h,int line,int start)
        {
            return Bytes(h,start,Sci(h,SciGetLineEnd,line)-start);
        }

        static byte[] Bytes(IntPtr h,int start,int length)
        {
            if(start<0 || length<0 || length>4096) throw new InvalidOperationException();
            var bytes=new byte[length];
            for(int i=0;i<length;i++) bytes[i]=unchecked((byte)Sci(h,SciGetCharAt,start+i));
            return bytes;
        }

        // WM_GETTEXT can be lossy for µVision's ANSI controls. Recheck the
        // actual line, including comments, before offering an edit.
        static SourceView CheckLiveLine(IntPtr control,SourceView view,string log)
        {
            int index=view.Issue.Line-1;
            var lines=view.Source.Split('\n');
            var line=lines[index];
            if(!line.Any(c=>c>127 || c=='?')) return view;
            int start=Sci(control,SciLineStart,index);
            var bytes=LineBytes(control,index,start);
            if(TokenEdit.Plan(line,view.Issue.Replacement,bytes)!=null) return view;
            string decoded;
            try { decoded=new UTF8Encoding(false,true).GetString(bytes); }
            catch(DecoderFallbackException) {
                decoded=Encoding.GetEncoding(936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback).GetString(bytes);
            }
            lines[index]=decoded;
            return SourceCheck.Inspect(view.Name,String.Join("\n",lines),view.Origin,log);
        }

        internal static bool SameProposal(SourceView a,SourceView b)
        {
            return a!=null && b!=null && a.Keil!=null && a.Keil.Matches(b.Keil) && a.Name==b.Name &&
                a.Project==b.Project && a.Source==b.Source && a.Issue!=null && b.Issue!=null &&
                a.Issue.Line==b.Issue.Line && a.Issue.Replacement==b.Issue.Replacement;
        }

        // Invoked only by an explicit click. null means the replacement was verified.
        internal static string ApplyKeil(SourceView view,ModelPatch patch=null)
        {
            bool submitted=false;
            const string verify="请在 Keil 核对修改，如有需要按 Ctrl+Z 撤销。";
            try {
                var target=view.Keil;
                if(target==null || !StillActive(target) || !SameProposal(view,Read(target.Window,null,patch!=null))) return Stale;
                var h=target.Control;
                if(Sci(h,SciGetReadOnly)!=0 || Sci(h,SciGetUndoCollection)==0)
                    return "编辑区只读或不支持撤销，未修改。";
                if(Sci(h,SciGetSelections)>1) return "请先退出多选模式，再点小橘。";
                int line=(patch==null ? view.Issue.Line : patch.line)-1;
                var old=patch==null ? view.Source.Split('\n')[line] : patch.before;
                var next=patch==null ? view.Issue.Replacement : patch.after;
                int start=Sci(h,SciLineStart,line),length=Sci(h,SciGetLength);
                int last=line+old.Count(c=>c=='\n');
                var original=Bytes(h,start,Sci(h,SciGetLineEnd,last)-start);
                var eol=target.Snapshot.Contains("\r\n") ? "\r\n" : "\n";
                var edit=TokenEdit.Plan(old.Replace("\n",eol),next.Replace("\n",eol),original,patch!=null);
                if(edit==null) return "无法核对这行的编码，未修改。";
                if(!StillActive(target) || Text(h)!=target.Snapshot) return Stale;

                int from=start+edit.Start,to=start+edit.End;
                Sci(h,SciSetSel,from,to);
                if(Sci(h,SciGetSelectionStart)!=from || Sci(h,SciGetSelectionEnd)!=to ||
                    Sci(h,SciGetSelections)>1 || !StillActive(target) || Text(h)!=target.Snapshot) return Stale;
                // µVision can truncate EM_REPLACESEL at the first UTF-16 NUL byte.
                // Use single ASCII characters and keep the whole edit undoable in one step.
                Sci(h,SciBeginUndo);
                try {
                    for(int i=0;i<Math.Max(1,edit.Insert.Length);i++)
                    {
                        if(i>0 && (Sci(h,SciGetSelectionStart)!=from+i || Sci(h,SciGetSelectionEnd)!=from+i ||
                            Sci(h,SciGetLength)!=length-(to-from)+i || !StillActive(target))) return verify;
                        IntPtr unused;
                        string part=edit.Insert.Length==0 ? "" : edit.Insert.Substring(i,1);
                        submitted=true;
                        if(ReplaceSelection(h,0x00c2,(IntPtr)1,part,2,750,out unused)==IntPtr.Zero) return verify;
                    }
                } finally { Sci(h,SciEndUndo); }
                if(Sci(h,SciGetLength)!=length+edit.Insert.Length-(to-from) ||
                    !Bytes(h,start,edit.Expected.Length).SequenceEqual(edit.Expected)) return verify;
                return null;
            } catch { return submitted ? verify : "Keil 编辑区暂不可用，未修改。"; }
        }
    }
}
