using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace BugPet
{
    // Trusted rules embedded at build time. Never load project code or invoke a toolchain.
    sealed class LanguageChecks
    {
        sealed class Catalog {
            public Dictionary<string,string> masks {get;set;}
            public LanguageChecks[] languages {get;set;}
            public string call {get;set;}
            public string wide {get;set;}
            public string ascii {get;set;}
            public string pythonHeader {get;set;}
        }
        public string name {get;set;}
        public string syntax {get;set;}
        public string[] ext {get;set;}
        public Dictionary<string,string> typos {get;set;}
        public string[][] rules {get;set;}
        Regex mask;
        Regex[] patterns;
        static readonly Catalog data;
        static readonly Dictionary<string,LanguageChecks> files=new Dictionary<string,LanguageChecks>(StringComparer.OrdinalIgnoreCase);
        static readonly Regex calls,header;
        internal static readonly string Filter;
        internal static readonly Regex Title;
        static Regex Pattern(string expression)
        {
            return new Regex(expression,RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(180));
        }
        static LanguageChecks()
        {
            using(var stream=typeof(LanguageChecks).Assembly.GetManifestResourceStream("BugPet.languages.json"))
            using(var reader=new StreamReader(stream))
                data=new JavaScriptSerializer().Deserialize<Catalog>(reader.ReadToEnd());
            var filters=new List<string>();
            foreach(var item in data.languages) {
                item.mask=Pattern(data.masks[item.syntax]);
                item.patterns=item.rules.Select(r=>Pattern(r[0])).ToArray();
                foreach(var suffix in item.ext) files.Add(suffix,item);
                filters.Add(item.name+"|"+String.Join(";",item.ext.Select(e=>"*."+e)));
            }
            calls=Pattern(data.call);
            header=Pattern(data.pythonHeader);
            Filter="全部支持的代码文件|"+String.Join(";",files.Keys.Select(e=>"*."+e))+"|"+String.Join("|",filters);
            Title=Pattern(@"(?i)([^\\/:*?""<>|]+?\.(?:"+String.Join("|",files.Keys)+@"))(?=\s|$|\*)");
        }
        internal static LanguageChecks For(string path)
        {
            LanguageChecks item;
            return path!=null && files.TryGetValue(Path.GetExtension(path).TrimStart('.'),out item) ? item : null;
        }

        static Finding Edit(int row,string line,int pos,int size,string replacement,string reason)
        {
            return new Finding{Line=row+1,Reason=reason,Replacement=line.Remove(pos,size).Insert(pos,replacement)};
        }
        internal Finding Check(string source)
        {
            try { return Scan(source); }
            catch(RegexMatchTimeoutException) { return null; }
        }
        Finding Scan(string source)
        {
            var raw=source.Split('\n');
            var chars=source.ToCharArray();
            foreach(Match m in mask.Matches(source)) {
                bool literal="\"'\u0060".IndexOf(source[m.Index])>=0;
                for(int j=m.Index;j<m.Index+m.Length;j++)
                    if(chars[j]!='\n') chars[j]=literal?'_':' ';
            }
            string clean=new string(chars);
            var lines=clean.Split('\n');
            var comma=syntax=="json" ? Pattern(@",(?=\s*[}\]])").Match(clean) : null;
            int trailing=comma!=null && comma.Success ? comma.Index : -1;
            int offset=0;
            for(int i=0;i<lines.Length;offset+=lines[i++].Length+1) {
                string code=lines[i],line=raw[i];
                if(code.Length>2000 || String.IsNullOrWhiteSpace(code)) continue;
                if(trailing>=offset && trailing<offset+line.Length)
                    return Edit(i,line,trailing-offset,1,"","JSON 末项后多了一个逗号。");
                if(syntax!="html" && syntax!="yaml" && syntax!="shell" && syntax!="ps") {
                    int col=code.IndexOfAny(data.wide.ToCharArray());
                    if(col>=0) {
                        string mark=data.ascii[data.wide.IndexOf(code[col])].ToString();
                        return Edit(i,line,col,1,mark,"这里可能需要英文标点 “"+mark+"”。");
                    }
                }
                if(syntax=="python" && i+1<lines.Length && header.IsMatch(code)) {
                    var s=code.TrimEnd();
                    if(s.IndexOfAny(new[]{':','\\','[','{'})<0 && s.Count(c=>c=='(')==s.Count(c=>c==')') &&
                        lines[i+1].Length-lines[i+1].TrimStart().Length>code.Length-code.TrimStart().Length &&
                        lines[i+1].Trim().Length>0)
                        return Edit(i,line,s.Length,0,":","Python 代码块开头可能少了冒号。");
                }
                for(int n=0;n<patterns.Length;n++) {
                    var m=patterns[n].Match(code);
                    if(!m.Success) continue;
                    int pre=m.Groups[1].Length;
                    string next=rules[n][1];
                    return Edit(i,line,m.Index+pre,m.Length-pre,next,name+" · 请检查这里的"+(next.Trim()==""?"缩进。":"拼写，是否想写 "+next+"？"));
                }
                if(typos.Count==0 || !code.Contains("(")) continue;
                foreach(Match m in calls.Matches(code)) {
                    string key=m.Groups[2].Value,next;
                    if(!typos.TryGetValue(key,out next)) continue;
                    var root=Regex.Escape(key.Split('.')[0].TrimEnd('!'));
                    if(Pattern(@"\b(?:def|func|function|fn|class|let|var|const|void|int|local|fun|val)\s+"+root+@"\b").IsMatch(clean)) continue;
                    return Edit(i,line,m.Groups[2].Index,key.Length,next,name+" · "+key+" 是否应为 "+next+"？");
                }
            }
            // Do not guess an edit for unmatched delimiters. Preprocessor branches,
            // regex literals and Rust lifetimes can change the meaning of a bracket.
            if(!new[]{"python","js","c","php","rust","json","css","lua","sql"}.Contains(syntax)
                || (syntax=="js" && clean.Contains("/")) || (syntax=="rust" && source.Contains("'"))
                || (syntax=="c" && (clean.Contains("#if") || clean.Contains("#define")))) return null;
            const string opens="([{",closes=")]}";
            var stack=new Stack<int>();
            for(int j=0;j<clean.Length;j++) {
                int close=closes.IndexOf(clean[j]);
                if(opens.IndexOf(clean[j])>=0) stack.Push(j);
                else if(close>=0) {
                    if(stack.Count==0 || clean[stack.Peek()]!=opens[close])
                        return Bracket(clean,j,"右括号 "+clean[j]+" 与前面的代码不匹配。");
                    stack.Pop();
                }
            }
            if(stack.Count==0) return null;
            int at=stack.Peek();
            return Bracket(clean,at,"左括号 "+clean[at]+" 可能缺少对应的 "+closes[opens.IndexOf(clean[at])]+"。");
        }
        static Finding Bracket(string source,int pos,string reason)
        {
            int line=1;
            for(int j=0;j<pos;j++) if(source[j]=='\n') line++;
            return new Finding{Line=line,Reason=reason};
        }
    }
}
