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
            System.Threading.ThreadPool.QueueUserWorkItem(delegate {
                try { using(var audio=new SoundPlayer(new MemoryStream(Wave(opening)))) audio.PlaySync(); }
                catch { /* Audio is optional, the visual reminder remains available. */ }
            });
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
