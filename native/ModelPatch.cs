using System;
using System.Linq;
using System.Web.Script.Serialization;

namespace BugPet
{
    sealed class ModelPatch
    {
        public int line {get;set;}
        public string before {get;set;}
        public string after {get;set;}

        internal const string Prompt=@"在诊断文字后，如果能确定当前 Keil 文件内的最小修复，另起一行写 <KEIL_FIX>，接一个 JSON 对象，最后另起一行写 </KEIL_FIX>。不要用 Markdown 包裹。
格式示例 {""line"":12,""before"":""    int a;"",""after"":""    unsigned int a;""}
line 是替换起始行的原始行号。before 必须逐字照抄输入中连续的完整源码行，去掉行号及 | 后的一个分隔空格，保留全部缩进、注释和尾空格。after 给出相应完整新行。多行用 JSON 的 \n 转义。仅一处连续修改，最多 11 行，改动部分用 ASCII，保留中文注释。不改变无关逻辑，不加命令，不猜测硬件参数。信息不足、需要其他文件时只给分析。";

        internal string Preview {
            get { return "AI 建议 · 第 "+line+" 行起\n原文\n"+before+"\n修改后\n"+after; }
        }

        internal static ModelPatch Parse(ref string report,SourceView view)
        {
            const string open="<KEIL_FIX>", close="</KEIL_FIX>";
            int pos=report.IndexOf(open,StringComparison.Ordinal);
            if(pos<0) return null;
            var body=report.Substring(pos+open.Length).Trim();
            report=report.Substring(0,pos).TrimEnd();
            if(!body.EndsWith(close,StringComparison.Ordinal) || body.Length>8000 || view==null || view.Issue==null) return null;
            try {
                var json=new JavaScriptSerializer{RecursionLimit=4};
                var obj=json.DeserializeObject(body.Substring(0,body.Length-close.Length)) as System.Collections.Generic.Dictionary<string,object>;
                if(obj==null || obj.Count!=3 || !obj.ContainsKey("line") || !(obj["line"] is int)) return null;
                var p=new ModelPatch{line=(int)obj["line"],before=obj["before"] as string,after=obj["after"] as string};
                if(String.IsNullOrWhiteSpace(p.before) || String.IsNullOrWhiteSpace(p.after)) return null;
                p.before=p.before.Replace("\r\n","\n");
                p.after=p.after.Replace("\r\n","\n");
                var lines=view.Source.Split('\n');
                var old=p.before.Split('\n');
                if(p.line<Math.Max(1,view.Issue.Line-5) || p.line>lines.Length ||
                    p.line+old.Length-1>view.Issue.Line+5 || old.Any(s=>s.Length>300) ||
                    !old.SequenceEqual(lines.Skip(p.line-1).Take(old.Length)) ||
                    p.after.Split('\n').Length>11 || p.after.Length>1600 || p.before==p.after ||
                    p.after.Any(c=>Char.IsControl(c) && c!='\n' && c!='\t')) return null;
                if(TokenEdit.Plan(p.before,p.after,System.Text.Encoding.UTF8.GetBytes(p.before),true)==null) return null;
                return p;
            } catch(Exception) { return null; }
        }
    }
}
