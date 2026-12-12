using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Rectangle = System.Drawing.Rectangle;

namespace BugPet
{
    abstract class PetDialog : Window
    {
        readonly FrameworkElement view;

        protected T Get<T>(string name) where T : FrameworkElement
        {
            return (T)view.FindName(name);
        }

        protected void Visible(string name, bool visible)
        {
            Get<FrameworkElement>(name).Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }

        protected PetDialog(bool settings)
        {
            Title = settings ? "小橘诊断室 · 模型设置" : "小橘诊断室 · 代码诊断";
            FontFamily = new FontFamily("Microsoft YaHei UI");
            FontSize = 13;
            Foreground = BrushFor("#352C28");
            Width = 520;
            Height = settings ? 584 : 554;
            MinWidth = 426;
            MinHeight = 405;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            WindowStartupLocation = WindowStartupLocation.Manual;
            using (var stream = GetType().Assembly.GetManifestResourceStream("BugPet.Panels.xaml"))
                Content = view = (FrameworkElement)XamlReader.Load(stream);
            Visible("Settings", settings);
            Visible("Diagnosis", !settings);
            Visible("Configure", !settings);
            Visible("ToolLine", !settings);
            Get<Button>("Exit").Click += delegate { Close(); };
            Get<Button>("Mini").Click += delegate { WindowState = WindowState.Minimized; };
            Get<Grid>("Handle").MouseLeftButtonDown += MoveDialog;
            Get<Grid>("Hero").MouseLeftButtonDown += MoveDialog;
            PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Escape) { e.Handled = true; Close(); }
            };
            System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(this);
        }

        protected static Brush BrushFor(string hex)
        {
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        }

        void MoveDialog(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed) DragMove();
        }

        public void PlaceNear(Rectangle pet, Rectangle area)
        {
            // The native pet reports screen pixels, WPF uses device-independent units.
            SourceInitialized += delegate
            {
                var transform = PresentationSource.FromVisual(this).CompositionTarget.TransformFromDevice;
                var start = transform.Transform(new Point(area.Left, area.Top));
                var end = transform.Transform(new Point(area.Right, area.Bottom));
                var near = transform.Transform(new Point(pet.Left, pet.Bottom));
                var far = transform.Transform(new Point(pet.Right, pet.Bottom));
                Width = Math.Min(Width, end.X - start.X);
                Height = Math.Min(Height, end.Y - start.Y);
                var x = near.X - Width;
                if (x < start.X) x = far.X;
                Left = Math.Max(start.X, Math.Min(x, end.X - Width));
                Top = Math.Max(start.Y, Math.Min(near.Y - Height + 10, end.Y - Height));
            };
        }

        public void Reveal()
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            if (!IsVisible) Show();
            Activate();
        }
    }

    sealed class DiagnosisWindow : PetDialog
    {
        enum View { Edit, Pending, Answer, Problem }
        readonly Action configure;
        readonly Action<int, int, string, string> analyze;
        readonly Action cancelRequest;
        readonly TextBox editor;
        readonly Button action;
        readonly TextBlock heading;
        readonly TextBlock caption;
        readonly DispatcherTimer ticks = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        int id, requestId, phase;
        string endpoint, location, initial = "", answer = "";
        bool hasDiagnostic;
        bool desktop;
        View mode;

        internal DiagnosisWindow(Action configure, Action<int, int, string, string> analyze, Action cancelRequest, Action<int> correct = null) : base(false)
        {
            this.configure = configure;
            this.analyze = analyze;
            this.cancelRequest = cancelRequest;
            var cat = new BitmapImage();
            using (var stream = typeof(CatSprite).Assembly.GetManifestResourceStream("BugPet.mikan.png"))
            {
                cat.BeginInit();
                cat.CacheOption = BitmapCacheOption.OnLoad;
                cat.DecodePixelWidth = 720;
                cat.StreamSource = stream;
                cat.EndInit();
                cat.Freeze();
            }
            Get<Image>("Mikan").Source = new CroppedBitmap(cat,new Int32Rect(0,0,cat.PixelWidth/3,cat.PixelHeight));
            heading = Get<TextBlock>("Heading");
            caption = Get<TextBlock>("Caption");
            editor = Get<TextBox>("Editor");
            action = Get<Button>("Action");
            action.Click += delegate { Act(); };
            Get<Button>("Configure").Click += delegate { configure(); };
            Get<Button>("Service").Click += delegate { configure(); };
            Get<Button>("Source").Click += delegate { SetView(View.Edit); };
            Get<Button>("Back").Click += delegate { SetView(View.Answer); };
            Get<Button>("Paste").Click += delegate
            {
                editor.Focus();
                editor.Paste();
            };
            Get<Button>("Correct").Click += delegate
            {
                Get<Button>("Correct").IsEnabled = false;
                correct(id);
            };
            editor.TextChanged += delegate { answer = ""; Visible("Correction", false); RefreshInput(); };
            ContentRendered += delegate { if (mode == View.Edit) editor.Focus(); };
            ticks.Tick += delegate
            {
                if (mode == View.Pending) heading.Text = "正在分析" + new string('·', ++phase % 3 + 1);
                else { ticks.Stop(); SetAction(); }
            };
        }

        internal void LoadPreview(Message message)
        {
            ticks.Stop();
            id = message.id;
            Visible("Usage",false);
            desktop = message.desktop;
            location = message.location;
            hasDiagnostic = message.hasDiagnostic;
            initial = (message.text ?? "").Replace("\r\n", "\n");
            answer = "";
            editor.Text = initial.Replace("\n", "\r\n");
            editor.CaretIndex = hasDiagnostic ? 0 : editor.Text.Length;
            Visible("Correction", !String.IsNullOrWhiteSpace(message.fix));
            Visible("Correct", true);
            Get<Button>("Correct").IsEnabled = true;
            Get<Button>("Correct").Content = message.keilEdit ? "一键修正" : desktop ? "复制修正行" : "应用修正";
            Get<TextBlock>("Change").Text = message.fix;
            Get<TextBlock>("Change").ToolTip = message.fix;
            SetModel(message.endpoint, message.model);
            SetView(View.Edit);
            if (message.autoAnalyze && hasDiagnostic && !String.IsNullOrEmpty(endpoint) && action.IsEnabled) Act();
        }

        internal void Corrected(Message message)
        {
            if (message.id != id) return;
            Visible("Correct", false);
            Get<TextBlock>("Change").Text = message.text;
            Get<TextBlock>("Change").ToolTip = message.text;
        }

        internal void SetModel(string value, string model)
        {
            endpoint = value;
            string destination = String.IsNullOrEmpty(value) ? "点击配置服务地址" : value;
            Get<TextBlock>("Destination").Text = destination;
            Get<Button>("Service").ToolTip = destination;
            Get<TextBlock>("Model").Text = String.IsNullOrEmpty(model) ? "未设置模型" : model;
            SetAction();
            RefreshInput();
        }

        void SetView(View next)
        {
            mode = next;
            ticks.Stop();
            bool output = next == View.Answer || next == View.Problem;
            Get<Canvas>("Portrait").LayoutTransform = output ? new ScaleTransform(0.81,0.81) : Transform.Identity;
            Visible("InputPanel", !output);
            Visible("OutputPanel", output);
            Visible("Source", output);
            Visible("Service", !output);
            editor.IsReadOnly = next == View.Pending;
            string context = String.IsNullOrEmpty(location) ? "手动输入的报错" : location;
            caption.Text = context;
            switch (next)
            {
                case View.Edit:
                    heading.Text = hasDiagnostic ? "核对报错内容" : String.IsNullOrEmpty(location) ? "遇到报错了？" : "暂未发现报错";
                    caption.Text = hasDiagnostic ? context : String.IsNullOrEmpty(location)
                        ? "在 VS Code 中打开文件，或粘贴终端报错。" : "可以在下方补充终端报错或异常现象。";
                    if(desktop && !hasDiagnostic) caption.Text = String.IsNullOrEmpty(location)
                        ? "在 Keil 打开 C 文件，或右键跟随已保存的代码文件。也可以粘贴报错。" : context+" · 可补充报错和附近代码。";
                    break;
                case View.Pending:
                    heading.Text = "正在分析·";
                    phase = 0;
                    ticks.Start();
                    break;
                case View.Answer:
                    heading.Text = "诊断结果";
                    break;
                case View.Problem:
                    heading.Text = "分析未完成";
                    break;
            }
            RefreshInput();
            SetAction();
        }

        void RefreshInput()
        {
            var text = editor.Text;
            var empty = String.IsNullOrWhiteSpace(text);
            bool edited = text.Replace("\r\n", "\n").Trim() != initial.Trim();
            Visible("Placeholder", text.Length == 0);
            Visible("Back", mode == View.Edit && answer.Length != 0);
            Visible("Paste", mode == View.Edit && answer.Length == 0);
            Get<TextBlock>("EditorLabel").Text = mode == View.Pending ? "本次分析内容" : "报错与代码";
            Get<TextBlock>("Count").Text = text.Length.ToString("N0") + " / 16,000";
            action.IsEnabled = mode != View.Edit || String.IsNullOrEmpty(endpoint) ||
                (id > 0 && !empty && (hasDiagnostic || edited));
        }

        void SetAction()
        {
            string label = "开始分析";
            string icon = "M7,2 Q7,9 1,9 Q7,9 7,16 Q7,9 13,9 Q7,9 7,2 Z M14,1 V6 M11.5,3.5 H16.5";
            if (mode == View.Pending) { label = "停止分析"; icon = "M4,4 H14 V14 H4 Z"; }
            else if (mode == View.Answer) { label = "复制结果"; icon = "M6,6 H16 V16 H6 Z M3,12 H2 V2 H12 V3"; }
            else if (String.IsNullOrEmpty(endpoint)) { label = "设置模型"; icon = "M2,9 H16 M10,3 L16,9 10,15"; }
            else if (mode == View.Problem) { label = "重新分析"; icon = "M2,2 V7 H7 M2,7 A7,7 0 1 1 3,13"; }
            Get<TextBlock>("ActionLabel").Text = label;
            Get<System.Windows.Shapes.Path>("ActionIcon").Data = Geometry.Parse(icon);
        }

        void Act()
        {
            if (mode == View.Pending)
            {
                cancelRequest();
                SetView(View.Edit);
                heading.Text = "已停止分析";
            }
            else if (mode == View.Answer)
            {
                string label;
                try { Clipboard.SetText(answer); label = "已复制"; }
                catch (ExternalException) { label = "请重试复制"; }
                Get<TextBlock>("ActionLabel").Text = label;
                ticks.Interval = TimeSpan.FromMilliseconds(1500);
                ticks.Start();
            }
            else if (String.IsNullOrEmpty(endpoint)) configure();
            else
            {
                ticks.Interval = TimeSpan.FromMilliseconds(400);
                SetView(View.Pending);
                analyze(id, ++requestId, endpoint, editor.Text);
            }
        }

        internal bool Complete(Message message)
        {
            if (message.id != id || message.requestId != requestId || mode != View.Pending) return false;
            if (message.error) Failed(message.text);
            else
            {
                answer = message.text ?? "";
                Get<TextBlock>("Usage").Text=message.meter;
                Visible("Usage",!String.IsNullOrEmpty(message.meter));
                if(desktop && message.keilEdit && !String.IsNullOrEmpty(message.fix))
                {
                    Visible("Correction",true);
                    Visible("Correct",true);
                    Get<Button>("Correct").IsEnabled=true;
                    Get<Button>("Correct").Content="一键修正";
                    Get<TextBlock>("Change").Text=message.fix;
                    Get<TextBlock>("Change").ToolTip=message.fix;
                }
                RenderReport(answer, false);
                SetView(View.Answer);
            }
            return true;
        }

        internal void Failed(string text)
        {
            answer = "";
            RenderReport(text ?? "", true);
            SetView(View.Problem);
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            ticks.Stop();
            if (mode == View.Pending) cancelRequest();
            base.OnClosing(e);
        }

        // Match the prompt's three headings. Never treat the model's output as markup.
        static readonly Regex Section = new Regex(
            @"^\s*(?:#{1,4}\s*)?(?:\d+[.、]\s*)?[*「【]*(原因|证据|怎么修)[*」】]*\s*(?:[：:]\**\s*|$)");

        void RenderReport(string text, bool error)
        {
            var reader = Get<RichTextBox>("Reader");
            var panel = reader.Document.Blocks;
            panel.Clear();
            string title = error ? "请求失败" : "";
            var body = new List<string>();
            bool code = false;
            foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
            {
                if (line.TrimStart().StartsWith("\u0060\u0060\u0060")) code = !code;
                var match = Section.Match(line);
                if (!code && match.Success)
                {
                    AddSection(panel, title, body);
                    title = match.Groups[1].Value;
                    body.Clear();
                    string rest = line.Substring(match.Length);
                    if (rest.Length > 0) body.Add(rest);
                }
                else body.Add(line);
            }
            AddSection(panel, title, body);
            reader.CaretPosition = reader.Document.ContentStart;
            reader.ScrollToHome();
        }

        static void AddSection(BlockCollection report, string title, List<string> lines)
        {
            string body = String.Join("\n", lines).Trim();
            if (title == "" && body == "") return;
            bool fix = title == "怎么修", evidence = title == "证据";
            var accent = BrushFor(fix ? "#22785B" : evidence ? "#516CAF" : "#C84D17");
            var background = BrushFor(fix ? "#E2F6ED" : evidence ? "#EAF0FF" : "#FFECDD");
            if (report.Count > 0)
                report.Add(new BlockUIContainer(new Border { Height=1, Margin=new Thickness(0,11,0,10), Background=BrushFor("#EFE8E1") }));
            if (title != "")
            {
                var row = new StackPanel { Orientation=Orientation.Horizontal, Margin=new Thickness(0,1,0,5) };
                var mark = new System.Windows.Shapes.Path {
                    Width=16, Height=16, Stroke=accent, StrokeThickness=1.7, StrokeLineJoin=PenLineJoin.Round,
                    StrokeStartLineCap=PenLineCap.Round, StrokeEndLineCap=PenLineCap.Round,
                    Data=Geometry.Parse(fix ? "M2,8 L6,12 14,4" : evidence ?
                        "M2,7 a5,5 0 1 0 10,0 a5,5 0 1 0 -10,0 M11,11 L14,14" :
                        "M8,4 V9 M8,12 V12.2 M1,8 a7,7 0 1 0 14,0 a7,7 0 1 0 -14,0")
                };
                row.Children.Add(new Border { Child=mark, Background=background, Padding=new Thickness(5), CornerRadius=new CornerRadius(8) });
                row.Children.Add(new TextBlock { Text=title, Margin=new Thickness(8,0,0,0), VerticalAlignment=VerticalAlignment.Center,
                    FontWeight=FontWeights.Bold, FontSize=15 });
                report.Add(new BlockUIContainer(row));
            }
            var paragraph = new Paragraph { LineHeight=22, Margin=new Thickness(title == "" ? 0 : 34,0,0,0) };
            foreach (string part in Regex.Split(body, @"(\x60[^\x60\n]+\x60|\*\*[^*\n]+\*\*)"))
            {
                var run = new Run(part);
                if (part.StartsWith("**") && part.Length > 4 && part.EndsWith("**"))
                {
                    run.Text = part.Substring(2, part.Length-4);
                    run.FontWeight = FontWeights.Bold;
                }
                else if (part.StartsWith("\u0060") && part.EndsWith("\u0060") && part.Length > 2)
                {
                    run.Text = part.Substring(1,part.Length-2);
                    run.FontFamily = new FontFamily("Consolas, Microsoft YaHei UI");
                    run.Background = BrushFor("#FFF2E5");
                    run.Foreground = BrushFor("#A44318");
                }
                paragraph.Inlines.Add(run);
            }
            report.Add(paragraph);
        }
    }

    sealed class SettingsWindow : PetDialog
    {
        internal SettingsWindow(Message message, Action<string, string, string, string, bool> submit) : base(true)
        {
            var url = Get<TextBox>("Url");
            var model = Get<TextBox>("ModelId");
            var key = Get<PasswordBox>("Key");
            var auto = Get<CheckBox>("Auto");
            var clear = Get<CheckBox>("RemoveKey");
            var save = Get<Button>("Save");
            url.Text = message.endpoint ?? "";
            model.Text = message.model ?? "";
            auto.IsChecked = message.autoAnalyze;
            key.PasswordChanged += delegate { Visible("KeyHint", key.SecurePassword.Length == 0); };
            clear.Checked += delegate { key.Clear(); key.IsEnabled = false; Visible("KeyHint", false); };
            clear.Unchecked += delegate { key.IsEnabled = true; Visible("KeyHint", true); };
            Get<Button>("Discard").Click += delegate { Close(); };
            save.Click += delegate
            {
                save.IsEnabled = false;
                Get<TextBlock>("Error").Text = "";
                var value = key.Password.Trim();
                string keyAction = clear.IsChecked == true ? "clear" : value == "" ? "keep" : "replace";
                submit(url.Text, model.Text, value, keyAction, auto.IsChecked == true);
            };
        }

        internal void Saved() { Close(); }

        internal void Failed(string text)
        {
            Get<TextBlock>("Error").Text = text;
            Get<Button>("Save").IsEnabled = true;
        }
    }
}
