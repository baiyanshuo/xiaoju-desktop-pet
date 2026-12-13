using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace BugPet
{
    static class Program
    {
        internal const string Instance = @"Local\Xiaoju.Desktop.Active";
        internal static EventWaitHandle Wake;
        [STAThread]
        static void Main(string[] args)
        {
            if (Array.IndexOf(args, "--initialize") >= 0)
            {
                Environment.ExitCode=DesktopModel.Initialize();
                return;
            }
            bool independent=Array.IndexOf(args,"--standalone")>=0 ||
                Path.GetFileNameWithoutExtension(Application.ExecutablePath).Equals("Xiaoju",StringComparison.OrdinalIgnoreCase);
            if(independent)
            {
                bool first;
                Wake=new EventWaitHandle(false,EventResetMode.AutoReset,Instance,out first);
                if(!first) { Wake.Set(); Wake.Dispose(); return; }
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new PetWindow(independent));
            if (Wake!=null) Wake.Dispose();
        }
    }

    sealed class Message
    {
        public string type { get; set; }
        public string text { get; set; }
        public string note { get; set; }
        public string endpoint { get; set; }
        public string model { get; set; }
        public string location { get; set; }
        public string fix { get; set; }
        public int id { get; set; }
        public int requestId { get; set; }
        public bool hasDiagnostic { get; set; }
        public bool autoAnalyze { get; set; }
        public bool error { get; set; }
        public bool desktop { get; set; }
        public bool keilEdit { get; set; }
        public TokenUsage usage { get; set; }
        internal string meter;
    }

    sealed class PetWindow : Form
    {
        readonly CatSprite sprite;
        readonly System.Windows.Forms.Timer animationTimer = new System.Windows.Forms.Timer { Interval = 40 };
        readonly Stopwatch animationClock = Stopwatch.StartNew();
        readonly JavaScriptSerializer json = new JavaScriptSerializer();
        readonly StreamWriter output;
        readonly StandalonePet standalone;
        readonly ToolTip hint = new ToolTip();
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        DiagnosisWindow diagnosis;
        SettingsWindow settings;
        Point mouseDown;
        Point originalLocation;
        bool moved;
        double lastGreeting;
        bool analyzing;
        bool hasIssue;
        bool openingSettings;
        Nudge inlineHint;
        string lastHint;
        DateTime hintTime=DateTime.MinValue;
        bool inactive;
        readonly System.Windows.Forms.Timer foregroundTimer = new System.Windows.Forms.Timer { Interval = 400 };

        public PetWindow(bool independent=false)
        {
            Text = "报错桌宠";
            AccessibleName = "读取当前代码诊断";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            AutoScaleMode = AutoScaleMode.None;
            KeyPreview = true;
            Cursor = Cursors.Hand;
            float scale;
            using (var screen = Graphics.FromHwnd(IntPtr.Zero)) scale = screen.DpiX / 96f;
            sprite = new CatSprite(scale);
            ClientSize = sprite.Size;
            var workArea = Screen.FromPoint(Cursor.Position).WorkingArea;
            int gap = (int)Math.Round(32 * scale);
            Location = new Point(workArea.Right - Width - gap, workArea.Bottom - Height - gap);
            animationTimer.Tick += delegate { DrawPet(); };
            hint.SetToolTip(this, "点击读取报错 · 拖动移动 · 右键设置");
            if (independent) standalone = new StandalonePet(this,menu);
            else output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
            menu.Items.Add("模型 API 设置", null, delegate { OpenSettings(); });
            var actions=new ToolStripMenuItem("小橘的动作");
            for(int i=0;i<MikanAnimation.Names.Length;i++) {
                int index=i;
                actions.DropDownItems.Add(MikanAnimation.Names[i],null,delegate {
                    lastGreeting=-10;
                    sprite.Start(index,animationClock.Elapsed.TotalSeconds);
                });
            }
            menu.Opening+=delegate { actions.Enabled=!analyzing && !hasIssue; };
            menu.Items.Add(actions);
            var sound = new ToolStripMenuItem("声音总开关") { Checked=Chime.Enabled };
            sound.Click += delegate {
                try { Chime.Enabled=!Chime.Enabled; sound.Checked=Chime.Enabled; if(sound.Checked) Chime.Play(); }
                catch { MessageBox.Show("无法保存提示音设置。"); }
            };
            menu.Items.Add(sound);
            var greeting = new ToolStripMenuItem("点击问候");
            var alerts = new ToolStripMenuItem("报错语音");
            menu.Opening+=delegate {
                sound.Checked=Chime.Enabled;
                greeting.Checked=Voice.Enabled(true);
                alerts.Checked=Voice.Enabled(false);
                greeting.Enabled=alerts.Enabled=sound.Checked;
            };
            greeting.Click+=delegate {
                try { Voice.Set(true,!greeting.Checked); if(Voice.Enabled(true)) Voice.Greet(); }
                catch { MessageBox.Show("无法保存语音设置。"); }
            };
            alerts.Click+=delegate {
                try { Voice.Set(false,!alerts.Checked); }
                catch { MessageBox.Show("无法保存语音设置。"); }
            };
            menu.Items.Add(greeting);
            menu.Items.Add(alerts);
            menu.Items.Add("试一下提醒", null, delegate { Demo(); });
            menu.Items.Add("关闭桌宠", null, delegate { Send(new { action = "closed" }); Close(); });
            ContextMenuStrip = menu;
            foregroundTimer.Tick += delegate { UpdateVisibility(); };
        }

        void UpdateVisibility()
        {
            if (inactive) return;
            var front=EditorSource.ProgramName(EditorSource.GetForegroundWindow());
            if (front=="xiaoju" || front=="bugpet" || front=="bugpet-keil") return;
            bool hide;
            if (standalone!=null)
            {
                hide=front=="code" && LinkedPetPresent();
            }
            else
            {
                EventWaitHandle desktop=null;
                hide=front!="code" && EventWaitHandle.TryOpenExisting(Program.Instance,out desktop);
                if(hide) desktop.Dispose();
            }
            if(hide && Visible) { Hide(); animationTimer.Stop(); }
            if(!hide && !Visible) { Show(); animationTimer.Start(); }
        }

        EventWaitHandle linked;
        static bool LinkedPetPresent()
        {
            EventWaitHandle handle;
            if(!EventWaitHandle.TryOpenExisting(@"Local\Xiaoju.Code.Active",out handle)) return false;
            using(handle) return handle.WaitOne(0);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                const int WS_EX_LAYERED = 0x80000;
                const int WS_EX_TOOLWINDOW = 0x80;
                var parameters = base.CreateParams;
                parameters.ExStyle |= WS_EX_LAYERED | WS_EX_TOOLWINDOW;
                return parameters;
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override void WndProc(ref System.Windows.Forms.Message m)
        {
            // Let a pet click keep the foreground editor focused until the preview opens.
            if (m.Msg==0x21 && standalone!=null) { m.Result=(IntPtr)3; return; }
            base.WndProc(ref m);
        }

        internal void Demo()
        {
            var sample=SourceCheck.Inspect("示例.c","unsigned char key_read()\nunsigned char num;","本地示例",null);
            var bubble=new Nudge("小橘 · 提醒示例",sample.Issue.Reason,sample.Issue.Replacement,sample.Issue.Replacement,null);
            bubble.ShowBy(Bounds,Screen.FromControl(this).WorkingArea);
            Voice.Alert(sample.Issue.Reason);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            DrawPet();
        }

        void DrawPet()
        {
            if (!IsHandleCreated || IsDisposed) return;
            double seconds = animationClock.Elapsed.TotalSeconds;
            sprite.Show(Handle, seconds, seconds - lastGreeting, analyzing, hasIssue,Capture);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Location = Clamp(Location);
            animationTimer.Start();
            if(standalone==null) linked=new EventWaitHandle(true,EventResetMode.ManualReset,@"Local\Xiaoju.Code.Active");
            foregroundTimer.Start();
            if (standalone == null) new Thread(ReadMessages) { IsBackground = true, Name = "VS Code messages" }.Start();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (standalone != null) standalone.Dispose();
                if (linked!=null) linked.Dispose();
                if (inlineHint!=null) inlineHint.Close();
                foregroundTimer.Dispose();
                animationTimer.Dispose();
                sprite.Dispose();
                hint.Dispose();
                menu.Dispose();
            }
            base.Dispose(disposing);
        }

        void ReadMessages()
        {
            var reader = new JavaScriptSerializer();
            try
            {
                using (var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false)))
                {
                    string line;
                    while ((line = input.ReadLine()) != null)
                    {
                        var message = reader.Deserialize<Message>(line);
                        BeginInvoke(new Action(delegate { Receive(message); }));
                    }
                }
            }
            catch (IOException) { }
            catch (InvalidOperationException) { return; }
            catch (ArgumentException) { }
            try { BeginInvoke(new Action(Close)); }
            catch (InvalidOperationException) { }
        }

        internal void SetStandaloneIssue(bool found) { hasIssue = found; }

        void Send(object message)
        {
            if (output == null) return;
            try { output.WriteLine(json.Serialize(message)); }
            catch (IOException) { Close(); }
        }

        void OpenSettings()
        {
            if (settings != null)
            {
                settings.Reveal();
                return;
            }
            if (openingSettings) return;
            openingSettings = true;
            if(standalone!=null) standalone.Settings();
            else Send(new { action = "settings" });
        }

        internal void Receive(Message message)
        {
            switch (message.type)
            {
                case "hint":
                    hasIssue = message.hasDiagnostic;
                    if(!hasIssue) { lastHint=null; if(inlineHint!=null) inlineHint.Close(); }
                    else if (!String.IsNullOrEmpty(message.location) && lastHint!=message.location+message.note &&
                        DateTime.UtcNow-hintTime>TimeSpan.FromSeconds(10) && Visible)
                    {
                        lastHint=message.location+message.note;
                        hintTime=DateTime.UtcNow;
                        if(inlineHint!=null) inlineHint.Close();
                        inlineHint=new Nudge(message.location,message.note,
                            String.IsNullOrEmpty(message.text) ? "Alt+Q 查看快速修复" : message.text+" · Alt+Q 修正",null,CaptureIssue);
                        inlineHint.Closed+=delegate { inlineHint=null; };
                        inlineHint.ShowBy(Bounds,Screen.FromControl(this).WorkingArea);
                        Voice.Alert(message.note);
                    }
                    hint.SetToolTip(this, hasIssue
                        ? (String.IsNullOrEmpty(message.text) ? "发现报错或警告" : message.text + " · 在编辑器按 Alt+Q 修正") + " · 点击分析"
                        : "点击读取报错 · 拖动移动 · 右键设置");
                    break;
                case "corrected":
                    if (diagnosis != null) diagnosis.Corrected(message);
                    break;
                case "standby":
                    inactive=true;
                    if (inlineHint!=null) inlineHint.Close();
                    animationTimer.Stop();
                    Hide();
                    break;
                case "show":
                    inactive=false;
                    Location = Clamp(Location);
                    Greet();
                    if (!Visible) Show();
                    animationTimer.Start();
                    break;
                case "preview":
                    ShowPreview(message);
                    break;
                case "result":
                    if(!message.error) message.meter=TokenUsage.Record(message.usage,Chime.Folder,DateTime.UtcNow.AddHours(8));
                    if (diagnosis != null && diagnosis.Complete(message)) analyzing = false;
                    break;
                case "settings":
                    ShowSettings(message);
                    break;
                case "settingsSaved":
                    if (diagnosis != null) diagnosis.SetModel(message.endpoint, message.model);
                    if (settings != null) settings.Saved();
                    break;
                case "settingsError":
                    if (settings != null) settings.Failed(message.text);
                    break;
                case "failure":
                    openingSettings = false;
                    analyzing = false;
                    if (diagnosis != null) diagnosis.Failed(message.text);
                    else MessageBox.Show(this, message.text, Text);
                    break;
            }
        }

        void ShowPreview(Message message)
        {
            if(inlineHint!=null) inlineHint.Close();
            Greet();
            analyzing = false;
            if (diagnosis == null)
            {
                diagnosis = new DiagnosisWindow(
                    OpenSettings,
                    delegate(int id, int requestId, string endpoint, string text)
                    {
                        analyzing = true;
                        if(standalone!=null) standalone.Analyze(id,requestId,endpoint,text);
                        else Send(new { action = "analyze", id, requestId, endpoint, text });
                    },
                    delegate
                    {
                        analyzing = false;
                        if(standalone!=null) standalone.Cancel();
                        else Send(new { action = "cancel" });
                    },
                    delegate(int id) { if(standalone!=null) standalone.Correct(id); else Send(new { action = "correct", id }); });
                diagnosis.PlaceNear(Bounds, Screen.FromControl(this).WorkingArea);
                diagnosis.Closed += delegate { diagnosis = null; };
            }
            diagnosis.LoadPreview(message);
            diagnosis.Reveal();
        }

        void ShowSettings(Message message)
        {
            openingSettings = false;
            var dialog = new SettingsWindow(message, delegate(string endpoint, string model, string key, string keyAction, bool autoAnalyze)
            {
                if(standalone!=null) standalone.Save(endpoint,model,key,keyAction,autoAnalyze);
                else Send(new { action = "saveSettings", endpoint, model, key, keyAction, autoAnalyze });
            });
            settings = dialog;
            if (diagnosis != null && diagnosis.IsVisible) dialog.Owner = diagnosis;
            dialog.PlaceNear(Bounds, Screen.FromControl(this).WorkingArea);
            dialog.Closed += delegate { settings = null; };
            dialog.Reveal();
        }

        void Greet()
        {
            double now = animationClock.Elapsed.TotalSeconds;
            // Keep a quick hover followed by a click in the same wave.
            if (now - lastGreeting >= MikanAnimation.WaveDuration) lastGreeting = now;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            if (!Capture && !analyzing) Greet();
        }

        static Point KeepInside(Point point, Size size, Rectangle area)
        {
            return new Point(
                Math.Max(area.Left, Math.Min(point.X, area.Right - size.Width)),
                Math.Max(area.Top, Math.Min(point.Y, area.Bottom - size.Height)));
        }

        Point Clamp(Point point)
        {
            var bounds = new Rectangle(point, Size);
            return KeepInside(point, Size, Screen.FromRectangle(bounds).WorkingArea);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            mouseDown = Cursor.Position;
            originalLocation = Location;
            moved = false;
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!Capture || e.Button != MouseButtons.Left) return;
            var delta = Cursor.Position - new Size(mouseDown);
            if (Math.Abs(delta.X) >= 5 || Math.Abs(delta.Y) >= 5) moved = true;
            if (moved) Location = Clamp(originalLocation + new Size(delta));
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            Capture = false;
            if (!moved && ClientRectangle.Contains(e.Location)) {
                Voice.Greet();
                CaptureIssue();
            }
        }

        void CaptureIssue() { if (standalone != null) standalone.Check(true); else Send(new { action = "capture" }); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode != Keys.Enter && e.KeyCode != Keys.Space) return;
            e.Handled = true;
            e.SuppressKeyPress = true;
            CaptureIssue();
        }

    }

}
