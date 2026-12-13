using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Controls;
namespace BugPet {
  static class NativeTest {
    static string root=AppDomain.CurrentDomain.BaseDirectory;
    static void Require(bool x,string desc) { if(!x)throw new Exception(desc); Console.WriteLine("OK: "+desc); }
    static void Shot(Window w,string file){
        var view=(FrameworkElement)w.Content;
        view.Measure(new Size(w.Width,Double.PositiveInfinity));
        var size=new Size(w.Width,Math.Ceiling(view.DesiredSize.Height));
        view.Arrange(new Rect(0,0,size.Width,size.Height));
        view.UpdateLayout();
        var bmp=new RenderTargetBitmap((int)size.Width*2,(int)size.Height*2,192,192,PixelFormats.Pbgra32);
        bmp.Render(view);
        var enc=new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using(var f=File.Create(Path.Combine(root,file)))enc.Save(f);
    }
    [STAThread] static int Main(string[] args){
      try{
        foreach(string name in new[]{"intro","hello","here","issue","compiler","semicolon","bracket","colon","mark","spelling"}) {
            var clip=Voice.Clip(name);
            Require(!String.IsNullOrEmpty(Voice.Phrase(name)),"offline phrase "+name);
            if(clip==null) continue;
            using(var player=new System.Media.SoundPlayer(new MemoryStream(clip))) {
                player.Load();
                Require(clip.Length>20000 && player.IsLoadCompleted && BitConverter.ToInt32(clip,24)==24000,"voice "+name);
            }
        }
        Require(Voice.Choose("上一条语句末尾可能少了英文分号。",false)=="semicolon" &&
            Voice.Choose("代码里有中文标点",false)=="mark" &&
            Voice.Choose("括号不匹配",false)=="bracket" &&
            Voice.Choose("C141",true)=="compiler" &&
            Voice.Choose("这里缺少冒号",false)=="colon" &&
            Voice.Choose("变量名可能拼错了",false)=="spelling" &&
            Voice.Choose(null,false)=="issue","voice selection");
        var coverage=new[] {
            new[]{"c","pritnf(1);","printf(1);"}, new[]{"cpp","std::cuot << 1;","std::cout << 1;"},
            new[]{"py","pritn(1)","print(1)"}, new[]{"js","cosnole.log(1);","console.log(1);"},
            new[]{"ts","cosnole.log(1);","console.log(1);"},new[]{"java","System.out.pritnln(1);","System.out.println(1);"},
            new[]{"cs","Console.Writeline(1);","Console.WriteLine(1);"},new[]{"go","fmt.Prinln(1)","fmt.Println(1)"},
            new[]{"rs","pritnln!(1);","println!(1);"},new[]{"kt","pritnln(1)","println(1)"},
            new[]{"swift","pritn(1)","print(1)"},new[]{"dart","pritn(1);","print(1);"},
            new[]{"php","ehco 1;","echo 1;"},new[]{"rb","ptus 1","puts 1"},
            new[]{"lua","pritn(1)","print(1)"},new[]{"r","pritn(1)","print(1)"},
            new[]{"m","dsip(1);","disp(1);"},new[]{"sql","SELETC 1;","SELECT 1;"},
            new[]{"sh","ehco 1","echo 1"},new[]{"ps1","Write-Hsot 1","Write-Host 1"},
            new[]{"html","<div calss=\"x\"></div>","<div class=\"x\"></div>"},new[]{"vue","<div calss=\"x\"></div>","<div class=\"x\"></div>"},
            new[]{"css","colro: red;","color: red;"},new[]{"json","{\"test\":1,}","{\"test\":1}"},
            new[]{"yaml","\tchild: 1","  child: 1"}
        };
        foreach(var c in coverage)
        {
            string file="sample."+c[0];
            var bad=SourceCheck.Inspect(file,c[1],"test",null).Issue;
            var good=SourceCheck.Inspect(file,c[2],"test",null).Issue;
            Require(bad!=null && bad.Line==1 && bad.Replacement==c[2] && good==null,"saved-file rule and clean counterpart: "+c[0]);
            var path=Path.Combine(root,file);
            File.WriteAllText(path,c[1]);
            var picked=EditorSource.Read(IntPtr.Zero,path,false);
            Require(EditorSource.IsSource(path) && picked.Issue.Replacement==c[2] && picked.Keil==null &&
                picked.Excerpt().Contains("语言：") && File.ReadAllText(path)==c[1],"read only follow: "+c[0]);
        }
        var bracket=SourceCheck.Inspect("a.java","void f(){\n  run(1];\n}","test",null).Issue;
        Require(bracket.Line==2 && bracket.Replacement==null && bracket.Reason.Contains("括号"),"bracket hint only");
        Require(SourceCheck.Inspect("a.ts","/*\nconsole.lgo(0)\n*/\nconst s = '【中文】';","test",null).Issue==null,"comments and Chinese strings");
        Require(SourceCheck.Inspect("a.py","if True  # 中文注释\n    pass","test",null).Issue.Replacement=="if True:  # 中文注释","colon before comment");
        var fixture=Environment.GetEnvironmentVariable("MIKAN_KEIL_FIXTURE");
        if(!String.IsNullOrEmpty(fixture))
        {
            var project=Path.Combine(fixture,"CSAMPLE.uvproj");
            var c=Path.Combine(fixture,"CSAMPLE1.C");
            var d=Path.Combine(fixture,"QA Output");
            var log=Path.Combine(d,"XiaojuCheck.build_log.htm");
            var original=File.ReadAllBytes(log);
            try
            {
                foreach(var step in new[] { "good", "bad", "fixed" })
                {
                    File.Copy(Path.Combine(fixture,step+".htm"),log,true);
                    File.SetLastWriteTimeUtc(log,DateTime.UtcNow.AddSeconds(1));
                    var observed=EditorSource.BuildLog(project,c);
                    Require(observed.Contains("Rebuild target 'Standard'") && !observed.Contains("Tool Versions"),"Keil configured path, executable and localized output only: "+step);
                    var issue=SourceCheck.Compiler(observed,"CSAMPLE1.C",100);
                    Require(step=="bad" ? issue!=null && issue.Line==17 && issue.Compiler.Contains("C141") : issue==null,"genuine Keil compiler: "+step);
                }
                File.SetLastWriteTimeUtc(log,DateTime.UtcNow.AddDays(-1));
                Require(!EditorSource.BuildLog(project,c).Contains("Rebuild target"),"stale build output is not reused");
                Require(EditorSource.ReadKeilOutput("<pre><h2>Output:</h2>partial")=="","partial log ignored");
                Require(EditorSource.ReadKeilOutput("<pre><h2>Output:</h2>x &lt; y\nBuild Time Elapsed: 00:00:00</pre>").Contains("x < y"),"HTML entities decoded");
            }
            finally { File.WriteAllBytes(log,original); }
        }
        var day=new DateTime(2026,12,12);
        var usage=new TokenUsage{billingModel="deepseek-flash",prompt_tokens=150,completion_tokens=25,prompt_cache_hit_tokens=50};
        Require(TokenUsage.Record(usage,root,day).EndsWith("¥0.000201"),"cache pricing");
        Require(TokenUsage.Record(usage,root,day).EndsWith("¥0.000402"),"daily yuan total");
        Require(TokenUsage.Record(null,root,day).EndsWith("¥0.000402"),"missing usage leaves daily total alone");
        Require(TokenUsage.Record(usage,root,day.AddDays(1)).EndsWith("¥0.000201"),"new Beijing day");
        Require(usage.Estimate(day.AddDays(2).AddHours(9))==0.000402m && usage.Estimate(day.AddHours(10))==0.000201m,"peak vs weekend");
        usage.billingModel="deepseek-v4-pro";
        Require(usage.Estimate(new DateTime(2027,2,9,10,0,0))==0.000795m,"Pro holiday rate");
        usage.billingModel="unknown";
        Require(usage.Estimate(day)==null,"unpriced model");
        var open=Chime.Wave(true);
        File.WriteAllBytes(Path.Combine(root,"open.wav"),open);
        using(var player=new System.Media.SoundPlayer(new MemoryStream(open))) { player.Load(); Require(player.IsLoadCompleted && open.Length==13004,"opening chime"); }
        using(var sprite=new CatSprite()) {
            using(var sheet=new System.Drawing.Bitmap(468,156))
            using(var g=System.Drawing.Graphics.FromImage(sheet)) {
                for(int i=0;i<3;i++) g.DrawImageUnscaled(sprite.Draw(i==1?2.7:1,i==2?0.3:10,false),156*i,0);
                sheet.Save(Path.Combine(root,"anime.png"),System.Drawing.Imaging.ImageFormat.Png);
            }
            for(int i=0;i<90;i++) {
                var frame=sprite.Draw(i*0.1,i*0.1,false);
                for(int k=0;k<frame.Width;k++)
                    if(frame.GetPixel(k,0).A>15 || frame.GetPixel(k,frame.Height-1).A>15 ||
                       frame.GetPixel(0,k).A>15 || frame.GetPixel(frame.Width-1,k).A>15) throw new Exception("sprite clipped");
            }
            Require(true,"all animation poses fit the desktop window");
            int counter=0;
            string preview=Environment.GetEnvironmentVariable("MIKAN_PREVIEW");
            for(int a=0;a<4;a++) {
                double begin=20+a*20;
                sprite.Start(a,begin);
                int[] durations={38,119,55,42};
                for(int i=0;i<durations[a];i++) {
                    var frame=sprite.Draw(begin+i*.1,30,false);
                    for(int k=0;k<frame.Width;k++)
                        if(frame.GetPixel(k,0).A>15 || frame.GetPixel(k,frame.Height-1).A>15 ||
                           frame.GetPixel(0,k).A>15 || frame.GetPixel(frame.Width-1,k).A>15) throw new Exception("clipped idle "+a);
                    if(!String.IsNullOrEmpty(preview)) {
                        using(var shot=new System.Drawing.Bitmap(156,156))
                        using(var g=System.Drawing.Graphics.FromImage(shot)) {
                            g.Clear(System.Drawing.Color.FromArgb(255,246,229));
                            g.DrawImageUnscaled(frame,0,0);
                            shot.Save(Path.Combine(preview,(counter++).ToString("D3")+".png"),System.Drawing.Imaging.ImageFormat.Png);
                        }
                    }
                }
            }
            Require(true,"idle action bounds");
        }
        using(var stream=typeof(CatSprite).Assembly.GetManifestResourceStream("BugPet.mikan.png"))
        using(var artwork=System.Drawing.Image.FromStream(stream))
        using(var anim=new MikanAnimation(artwork)) {
            double phase;
            Require(anim.IdlePose(0,false,out phase)==-1 && anim.IdlePose(6,false,out phase)>=0,"automatic idle");
            Require(anim.IdlePose(6.1,true,out phase)==-1 && anim.IdlePose(7,false,out phase)==-1,"activity interrupts idle");
            anim.Start(1,10);
            Require(anim.IdlePose(13,false,out phase)==7 && anim.IdlePose(23,false,out phase)==-1,"nap and wake");
            int pick=anim.IdlePose(40,false,out phase);
            Require(pick>=0 && pick!=4,"no back-to-back repeat");
        }
        var panel=new DiagnosisWindow(delegate{},delegate{},delegate{});
        panel.LoadPreview(new Message{id=1,desktop=true,location="demo.c",hasDiagnostic=true,text="int i;"});
        panel.Close();
        var sample=SourceCheck.Inspect("demo.c","unsigned char key_read()\nunsigned char num;","Keil","*** ERROR C132 IN LINE 2 OF demo.c: 'num': not in formal parameter list");
        Require(sample.Issue.Line==1 && sample.Issue.Compiler.Contains("C132") && sample.Issue.Replacement=="unsigned char key_read();","C51 missing prototype semicolon");
        Require(SourceCheck.Local("void test(void)\n{\n printf(\"中文，标点\"); // 注释；\n return;\n}\n")==null,"valid function, strings and comments");
        Require(SourceCheck.Local("int x = 1；").Replacement=="int x = 1;","wide punctuation");
        Require(SourceCheck.Local("printf(\"ok\") // note\n}").Replacement=="printf(\"ok\"); // note","preserve end comment");
        Require(SourceCheck.Compiler("foo.c(7): error: #20: undefined","foo.c",10).Line==7,"ARMCC diagnostic");
        Require(SourceCheck.Compiler("foo.c:3:18: warning: aaa","foo.c",10).Line==3,"ARMClang diagnostic");
        Require(SourceCheck.Compiler("foo.c:3:18: warning: aaa","other.c",10)==null,"reject unrelated file");
        var typo=SourceCheck.Inspect("example.c","void Timer1_Init(void)\n{\n}\nTimwe1_Init();","Keil","*** WARNING C206 IN LINE 4 OF example.c: 'Timwe1_Init': missing function-prototype");
        Require(typo.Issue.Replacement=="Timer1_Init();","C206 identifier");
        var wave=Chime.Wave();
        Require(wave.Length==23084 && BitConverter.ToInt32(wave,24)==24000,"WAV output");
        File.WriteAllBytes(Path.Combine(root,"chime.wav"),wave);
        foreach(int cp in new[]{936,65001}) {
            var enc=Encoding.GetEncoding(cp);
            var before="/* 中文 */ pritnf(\"ok\"); // 保持";
            var after=before.Replace("pritnf","printf");
            var plan=TokenEdit.Plan(before,after,enc.GetBytes(before));
            Require(plan.Insert=="nt" && plan.Start==enc.GetByteCount("/* 中文 */ pri") && plan.End==plan.Start+2 &&
                plan.Expected.SequenceEqual(enc.GetBytes(after)),"minimal byte edit "+cp);
            var mark=TokenEdit.Plan("int i；","int i;",enc.GetBytes("int i；"));
            Require(mark.Start==5 && mark.End==enc.GetByteCount("int i；") && mark.Insert==";","full-width punctuation "+cp);
            var semi=TokenEdit.Plan("i++ // 注释","i++; // 注释",enc.GetBytes("i++ // 注释"));
            Require(semi.Start==3 && semi.End==3 && semi.Insert==";","insert before comment "+cp);
        }
        Require(TokenEdit.Plan("x","x;",new byte[]{121})==null &&
            TokenEdit.Plan("x","x;\n",new byte[]{120})==null &&
            TokenEdit.Plan("x","x",new byte[]{120})==null,"reject stale, multiline and empty edits");
        var deletion=TokenEdit.Plan("printff()","printf()",Encoding.ASCII.GetBytes("printff()"));
        Require(deletion.Insert=="" && deletion.End-deletion.Start==1,"remove extra character");
        var hidden=SourceCheck.Inspect("example.c","void Timer1_Init(void);\n/* Timwe1_Init(); */ Timwe1_Init();","Keil","*** WARNING C206 IN LINE 2 OF example.c: 'Timwe1_Init': missing function-prototype");
        Require(hidden.Issue.Replacement=="/* Timwe1_Init(); */ Timer1_Init();","C206 ignores comments");
        var other=SourceCheck.Inspect(sample.Name,sample.Source,sample.Origin,null);
        sample.Keil=new KeilTarget{Window=(IntPtr)7,Tab=(IntPtr)8,Snapshot=sample.Source};
        other.Keil=new KeilTarget{Window=(IntPtr)7,Tab=(IntPtr)8,Snapshot=sample.Source};
        Require(EditorSource.SameProposal(sample,other),"same live buffer");
        other.Keil.Tab=(IntPtr)9;
        Require(!EditorSource.SameProposal(sample,other),"reject switched tab with same name");
        other.Keil.Tab=(IntPtr)8;
        other.Keil.Snapshot+=" ";
        Require(!EditorSource.SameProposal(sample,other),"reject continued typing");
        var ai=SourceCheck.Inspect("demo.c","int add(int a,int b)\n{\n    sum = a + b;\n    return sum;\n}\n\n\n\n\nint outside;","Keil","*** ERROR C202 IN LINE 3 OF demo.c: 'sum': undefined identifier");
        string reply="原因\n未声明\n<KEIL_FIX>\n{\"line\":3,\"before\":\"    sum = a + b;\",\"after\":\"    int sum;\\n    sum = a + b;\"}\n</KEIL_FIX>";
        string report=reply;
        var fix=ModelPatch.Parse(ref report,ai);
        Require(fix!=null && fix.line==3 && fix.after.Contains(";\n") && !report.Contains("KEIL_FIX"),"model patch separated from explanation");
        var delta=TokenEdit.Plan(fix.before,fix.after.Replace("\n","\r\n"),Encoding.ASCII.GetBytes(fix.before),true);
        Require(delta.Insert=="int sum;\r\n    ","multiline replacement retains CRLF");
        foreach(string bad in new[]{reply.Replace("sum =","total ="),reply.Replace(":3,",":10,").Replace("    sum = a + b;","int outside;"),
            reply.Replace(":3,",":0,"),reply.Replace(":3,",":3,\"path\":\"other.c\","),reply.Replace("</KEIL_FIX>",""),reply+reply,"<KEIL_FIX>bad</KEIL_FIX>"}) {
            report=bad;
            Require(ModelPatch.Parse(ref report,ai)==null,"reject invalid or out-of-scope AI edit");
        }
        int clicks=0;
        var n=new Nudge(sample.Location+" · Keil · 编辑区",sample.Issue.Reason,sample.Issue.Replacement,sample.Issue.Replacement,delegate{},delegate { clicks++; return null; });
        Shot(n,"keil-popup.png");
        var button=(Button)((FrameworkElement)n.Content).FindName("Apply");
        Require(button.Visibility==Visibility.Visible && clicks==0,"only apply on click");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(n.Finished && clicks==1 && !button.IsEnabled,"one click applies once");
        n.Close();
        Require(EditorSource.SameCode("void m(); // hello\n", "void m(); // world\n"),"comment encoding does not interfere");
        Require(!EditorSource.SameCode("foo(); // hello\n", "bar(); // hello\n"),"stale report ignored");
        Require(!EditorSource.SameCode("char *url=\"https://a\";","char *url=\"https://b\";"),"don't ignore changes inside strings");
        File.WriteAllText(Path.Combine(root,"MikanCheck.c"),"unsigned char key_read()\nunsigned char num;");
        var test=EditorSource.Read(IntPtr.Zero,Path.Combine(root,"MikanCheck.c"),false);
        Require(test.Issue.Line==1 && test.Issue.Replacement=="unsigned char key_read();","other editors - saved file watch");
        using(var player=new System.Media.SoundPlayer(new MemoryStream(wave))) { player.Load(); Require(player.IsLoadCompleted,"SoundPlayer load"); }
        return 0;
      }catch(Exception e){Console.WriteLine(e);return 1;}
    }
  }
}
