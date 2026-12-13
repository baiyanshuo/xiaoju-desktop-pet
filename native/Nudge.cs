using System;
using System.IO;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Forms.Integration;
using System.Windows.Markup;
using System.Xml;

namespace BugPet
{
    static class Chime
    {
        internal static readonly string Folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Xiaoju");
        static readonly string Muted=Path.Combine(Folder,"muted");
        internal static bool Enabled
        {
            get { return !File.Exists(Muted); }
            set
            {
                Directory.CreateDirectory(Folder);
                if(value) File.Delete(Muted);
                else File.WriteAllText(Muted,"1");
            }
        }

        // A quiet two-note rising chime, with a short attack and a smooth release.
        internal static byte[] Wave(bool opening=false)
        {
            const int rate=24000;
            int n=opening ? 6480 : 11520;
            using(var stream=new MemoryStream())
            using(var w=new BinaryWriter(stream))
            {
                w.Write(0x46464952); w.Write(36+n*2); w.Write(0x45564157); w.Write(0x20746D66);
                w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(2*rate);
                w.Write((short)2); w.Write((short)16); w.Write(0x61746164); w.Write(n*2);
                for(int i=0;i<n;i++)
                {
                    double t=i/(double)rate;
                    double sound=opening
                        ? (0.65*Note(t,784)+0.54*Note(t-0.065,1174.66))*Math.Exp(-3*t)
                        : Note(t,659.25)+0.8*Note(t-0.12,987.77);
                    w.Write((short)(6200*sound*Math.Min(1,(n-i)/720.0)));
                }
                return stream.ToArray();
            }
        }
        static double Note(double t,double f)
        {
            return t<0 ? 0 : Math.Sin(2*Math.PI*f*t)*Math.Min(t*90,1)*Math.Exp(-10*t);
        }
        internal static void Play(bool opening=false)
        {
            if(!Enabled) return;
            Voice.Queue(null,opening);
        }
    }

    // Only fixed local phrases reach the audio player. Diagnostics are never spoken verbatim.
    static class Voice
    {
        static readonly object gate=new object();
        static readonly string[] greetings={"intro","hello","here"};
        static int index;
        static bool playing,openingNow,waitingOpening;
        static string waiting;
        static readonly System.Diagnostics.Stopwatch clock=System.Diagnostics.Stopwatch.StartNew();
        static long lastClick=-10000;
        static string Flag(bool greeting) {
            return Path.Combine(Chime.Folder,greeting?"no-greeting":"no-voice-alert");
        }
        internal static bool Enabled(bool greeting) { return !File.Exists(Flag(greeting)); }
        internal static void Set(bool greeting,bool enabled) {
            Directory.CreateDirectory(Chime.Folder);
            if(enabled) File.Delete(Flag(greeting));
            else File.WriteAllText(Flag(greeting),"1");
        }
        internal static string Choose(string reason,bool compiler) {
            string s=(reason??"").ToLowerInvariant();
            if(s.Contains("标点") || s.Contains("逗号") || s.Contains("punctuation")) return "mark";
            if(s.Contains("分号") || s.Contains("semicolon") || s.Contains("expected ';'") || s.Contains("';' expected")) return "semicolon";
            if(s.Contains("冒号") || s.Contains("expected ':'")) return "colon";
            if(s.Contains("括号") || s.Contains("bracket") || s.Contains("parenthes") || s.Contains("unclosed") || s.Contains("was never closed")) return "bracket";
            if(s.Contains("拼错") || s.Contains("拼写") || s.Contains("是否应为") || s.Contains("did you mean")) return "spelling";
            return compiler?"compiler":"issue";
        }
        internal static void Alert(string reason,bool compiler=false) {
            Queue(Choose(reason,compiler),false);
        }
        internal static void Greet() {
            if(!Chime.Enabled || clock.ElapsedMilliseconds-lastClick<850) return;
            lastClick=clock.ElapsedMilliseconds;
            if(Queue(greetings[index],true)) index=(index+1)%greetings.Length;
        }
        internal static string Phrase(string name) {
            switch(name) {
                case "intro": return "嗨！我是小橘，你的桌面编程搭子！";
                case "hello": return "嗨，小橘来啦！";
                case "here": return "我在呀，一起看看吧！";
                case "issue": return "咦，代码有个小问题，快来看看吧！";
                case "compiler": return "编译报错啦，点我看看原因吧！";
                case "bracket": return "咦，括号好像没配对哦！";
                case "semicolon": return "抓到啦！漏了个分号。";
                case "colon": return "这里好像少了一个冒号哦！";
                case "mark": return "这个标点，好像用错啦！";
                case "spelling": return "小橘发现，这里可能拼错啦！";
                default: return null;
            }
        }
        static bool Speak(string name) {
            var phrase=Phrase(name);
            if(phrase==null) return false;
            try {
                using(var voice=new System.Speech.Synthesis.SpeechSynthesizer()) {
                    foreach(var item in voice.GetInstalledVoices()) {
                        if(!item.Enabled || item.VoiceInfo.Culture.TwoLetterISOLanguageName!="zh") continue;
                        voice.SelectVoice(item.VoiceInfo.Name);
                        voice.Speak(phrase);
                        return true;
                    }
                }
            } catch { /* Fall back to the original chime. */ }
            return false;
        }
        internal static byte[] Clip(string name) {
            using(var resource=typeof(Voice).Assembly.GetManifestResourceStream("BugPet.voice."+name+".wav"))
            using(var bytes=new MemoryStream()) {
                if(resource==null) return null;
                resource.CopyTo(bytes);
                return bytes.ToArray();
            }
        }
        internal static bool Queue(string name,bool opening) {
            if(!Chime.Enabled) return false;
            lock(gate) {
                if(playing) {
                    if(openingNow==opening || name==null || waiting!=null) return false;
                    waiting=name;
                    waitingOpening=opening;
                    return true;
                }
                playing=true;
                openingNow=opening;
            }
            System.Threading.ThreadPool.QueueUserWorkItem(delegate {
                while(true) {
                    try {
                        if(Chime.Enabled) {
                            bool spoken=name!=null && Enabled(opening);
                            byte[] data=spoken ? Clip(name) : null;
                            if(data!=null || !spoken || !Speak(name)) {
                                using(var audio=new SoundPlayer(new MemoryStream(data??Chime.Wave(opening)))) audio.PlaySync();
                            }
                        }
                    } catch { /* Audio is optional. */ }
                    lock(gate) {
                        if(waiting==null) { playing=false; return; }
                        name=waiting;
                        waiting=null;
                        opening=openingNow=waitingOpening;
                    }
                }
            });
            return true;
        }
    }

    sealed class Nudge : Window
    {
        readonly DispatcherTimer timer=new DispatcherTimer { Interval=TimeSpan.FromSeconds(12) };
        internal bool Finished { get; private set; }
        internal Nudge(string location,string reason,string suggestion,string copy,Action analyze,Func<string> apply=null)
        {
            Title="小橘 · 纠错提醒";
            Width=356; SizeToContent=SizeToContent.Height; ShowActivated=false;
            WindowStyle=WindowStyle.None; ResizeMode=ResizeMode.NoResize;
            Background=Brushes.Transparent; AllowsTransparency=true; Topmost=true; ShowInTaskbar=false;
            FontFamily=new FontFamily("Microsoft YaHei UI");
            var view=(FrameworkElement)XamlReader.Parse(@"
<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
 Margin='10' Background='#FFFAF2' BorderBrush='#F3C593' BorderThickness='1' CornerRadius='17' Padding='16,12,15,14'>
 <Border.Effect><DropShadowEffect ShadowDepth='2' BlurRadius='15' Opacity='0.22'/></Border.Effect>
 <Border.Resources>
  <Style TargetType='Button'>
   <Setter Property='Cursor' Value='Hand'/><Setter Property='Padding' Value='10,6'/>
   <Setter Property='Foreground' Value='#7C492A'/><Setter Property='Background' Value='#FFF0DF'/>
   <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Button'>
    <Border Background='{TemplateBinding Background}' CornerRadius='8' Padding='{TemplateBinding Padding}'>
     <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
    </Border>
    <ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter Property='Opacity' Value='0.8'/></Trigger></ControlTemplate.Triggers>
   </ControlTemplate></Setter.Value></Setter>
  </Style>
 </Border.Resources>
 <StackPanel>
  <DockPanel>
   <Button Name='Dismiss' DockPanel.Dock='Right' Background='Transparent' Padding='6,0' FontSize='18' Content='×' ToolTip='关闭提示'/>
   <Border DockPanel.Dock='Left' Background='#EC6829' Width='19' Height='19' CornerRadius='10' Margin='0,0,7,0'>
    <TextBlock Text='!' Foreground='White' FontSize='13' FontWeight='Bold' HorizontalAlignment='Center'/>
   </Border>
   <TextBlock Name='Location' TextTrimming='CharacterEllipsis' Foreground='#A5491F' VerticalAlignment='Center' FontWeight='Bold' FontSize='13'/>
  </DockPanel>
  <TextBlock Name='Reason' Foreground='#483B32' LineHeight='21' TextWrapping='Wrap' MaxHeight='63' TextTrimming='CharacterEllipsis' FontSize='14' Margin='0,9,0,0'/>
  <Border Name='Example' Background='#F8ECDD' CornerRadius='7' Margin='0,8,0,0' Padding='9,7'>
   <TextBlock Name='Change' FontFamily='Consolas, Microsoft YaHei UI' FontSize='14' Foreground='#944218' TextTrimming='CharacterEllipsis'/>
  </Border>
  <StackPanel Name='Actions' Orientation='Horizontal' Margin='0,12,0,0' HorizontalAlignment='Right'>
   <Button Name='Copy' Content='复制修正行' Margin='0,0,8,0'/>
   <Button Name='Analyze' Content='详细分析' Foreground='White' Background='#E96120'/>
   <Button Name='Apply' Content='一键修正' Margin='8,0,0,0' Foreground='White' Background='#E96120'
           FontWeight='SemiBold' Padding='13,6' ToolTip='修改当前 Keil 编辑区，可按 Ctrl+Z 撤销'/>
  </StackPanel>
 </StackPanel>
</Border>");
            Content=view;
            ((TextBlock)view.FindName("Location")).Text=location;
            ((TextBlock)view.FindName("Reason")).Text=reason;
            ((TextBlock)view.FindName("Change")).Text=(suggestion??"").Trim();
            if(String.IsNullOrEmpty(suggestion)) ((Border)view.FindName("Example")).Visibility=Visibility.Collapsed;
            var button=(Button)view.FindName("Copy");
            if(String.IsNullOrEmpty(copy)) button.Visibility=Visibility.Collapsed;
            button.Click+=delegate {
                try { Clipboard.SetText(copy); button.Content="已复制"; }
                catch { button.Content="请重试"; }
            };
            ((Button)view.FindName("Dismiss")).Click+=delegate { Close(); };
            if(analyze==null) ((Button)view.FindName("Analyze")).Visibility=Visibility.Collapsed;
            else ((Button)view.FindName("Analyze")).Click+=delegate { Close(); analyze(); };
            var fix=(Button)view.FindName("Apply");
            if(apply==null) fix.Visibility=Visibility.Collapsed;
            else
            {
                var details=(Button)view.FindName("Analyze");
                details.ClearValue(Control.ForegroundProperty);
                details.ClearValue(Control.BackgroundProperty);
                fix.Click+=delegate {
                    fix.IsEnabled=false;
                    string error=apply();
                    Finished=true;
                    var message=(TextBlock)view.FindName("Reason");
                    message.Text=error ?? "已在 Keil 修正，按 Ctrl+Z 可撤销。";
                    if(error==null) message.Foreground=new SolidColorBrush(Color.FromRgb(29,117,78));
                    ((StackPanel)view.FindName("Actions")).Visibility=Visibility.Collapsed;
                    timer.Stop();
                    timer.Interval=TimeSpan.FromSeconds(error==null ? 4 : 7);
                    timer.Start();
                };
            }
            timer.Tick+=delegate { Close(); };
            MouseEnter+=delegate { if(!Finished) timer.Stop(); };
            MouseLeave+=delegate { timer.Start(); };
            Closed+=delegate { timer.Stop(); };
            ElementHost.EnableModelessKeyboardInterop(this);
        }

        internal void ShowBy(System.Drawing.Rectangle pet,System.Drawing.Rectangle screen)
        {
            WindowStartupLocation=WindowStartupLocation.Manual;
            ContentRendered+=delegate { timer.Start(); };
            SourceInitialized+=delegate {
                var scale=PresentationSource.FromVisual(this).CompositionTarget.TransformFromDevice;
                var top=scale.Transform(new Point(screen.Left,screen.Top));
                var bottom=scale.Transform(new Point(screen.Right,screen.Bottom));
                var edge=scale.Transform(new Point(pet.Left,pet.Bottom));
                var other=scale.Transform(new Point(pet.Right,pet.Bottom));
                var view=(FrameworkElement)Content;
                view.Measure(new Size(Width,Double.PositiveInfinity));
                double h=view.DesiredSize.Height;
                Left=Math.Max(top.X,Math.Min(bottom.X-Width,edge.X-Width<top.X ? other.X:edge.X-Width));
                Top=Math.Max(top.Y,Math.Min(bottom.Y-h,edge.Y-h));
            };
            Show();
        }
    }
}
