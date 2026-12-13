using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace BugPet
{
    sealed class StandalonePet : IDisposable
    {
        readonly PetWindow pet;
        readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer { Interval=850 };
        readonly ToolStripMenuItem follow;
        readonly ToolStripMenuItem stop;
        DesktopModel model=DesktopModel.Load();
        CancellationTokenSource pending;
        IntPtr editor;
        int sequence;
        bool busy, queued, disposed;
        string pinned, candidate, last;
        DateTime lastSound=DateTime.MinValue;
        Nudge bubble;
        SourceView current;
        ModelPatch patch;
        bool corrected;

        internal StandalonePet(PetWindow pet, ContextMenuStrip menu)
        {
            this.pet=pet;
            follow=new ToolStripMenuItem("跟随已保存的代码文件…",null,delegate { Pick(); });
            stop=new ToolStripMenuItem("返回前台编辑器",null,delegate { Watch(null); });
            stop.Visible=false;
            menu.Items.Add(follow);
            menu.Items.Add(stop);
            menu.Items.Add("粘贴报错分析",null,delegate { Open(null); });
            menu.Items.Add(new ToolStripSeparator());
            timer.Tick+=delegate {
                if(Program.Wake!=null && Program.Wake.WaitOne(0)) {
                    pet.Receive(new Message {type="show"});
                    last=null;
                }
                Check(false);
            };
            pet.Shown+=delegate { timer.Start(); };
        }

        void Pick()
        {
            using(var dialog=new OpenFileDialog {
                Title="选择要跟随的源文件（只读取已保存的内容）",
                Filter=LanguageChecks.Filter,
                RestoreDirectory=true,CheckFileExists=true })
                if(dialog.ShowDialog(pet)==DialogResult.OK && EditorSource.IsSource(dialog.FileName))
                    Watch(dialog.FileName);
        }

        void Watch(string path)
        {
            pinned=path;
            last=candidate=null;
            stop.Visible=path!=null;
            follow.Text=path==null ? "跟随已保存的代码文件…" : "正在跟随 "+Path.GetFileName(path)+" · 换文件…";
            Dismiss();
            pet.SetStandaloneIssue(false);
            if(path!=null) Check(false);
        }

        void Dismiss() { if(bubble!=null) bubble.Close(); }

        internal void Check(bool clicked)
        {
            if(disposed) return;
            if(busy) { queued|=clicked; return; }
            var foreground=EditorSource.GetForegroundWindow();
            var app=EditorSource.ProgramName(foreground);
            if(app=="uv4" || app=="uv3" || app=="uv2" || app=="notepad++" || app=="codeblocks" || app=="devcpp")
                editor=foreground;
            else if(pinned==null)
            {
                if(app!="xiaoju" && app!="bugpet" && app!="bugpet-keil") editor=IntPtr.Zero;
                if(!clicked) { pet.SetStandaloneIssue(false); return; }
            }
            if(editor==IntPtr.Zero && pinned==null)
            {
                if(clicked) Open(null);
                return;
            }
            busy=true;
            var target=editor;
            var path=pinned;
            ThreadPool.QueueUserWorkItem(delegate {
                SourceView data=null;
                try { data=EditorSource.Read(target,path,clicked); }
                catch(Exception) { /* The foreground window or project may have closed. */ }
                try {
                    pet.BeginInvoke(new Action(delegate {
                        busy=false;
                        if(disposed) return;
                        if(queued) { queued=false; Check(true); return; }
                        if(path!=pinned || (!clicked && path==null && EditorSource.GetForegroundWindow()!=target)) return;
                        Update(data,clicked);
                    }));
                } catch(InvalidOperationException) { }
            });
        }

        void Update(SourceView data,bool clicked)
        {
            var f=data==null ? null : data.Issue;
            pet.SetStandaloneIssue(f!=null);
            string key=f==null ? "" : data.Project+"|"+data.Name+"|"+f.Line+"|"+f.Reason+"|"+f.Compiler+"|"+f.Replacement;
            if(clicked) { Open(data); return; }
            // Wait for two matching samples before interrupting a writer. Do not repeat a persistent issue.
            if(candidate!=key) { candidate=key; if(bubble!=null && !bubble.Finished) Dismiss(); return; }
            if(f==null) { last=null; return; }
            if(last==key || DateTime.UtcNow-lastSound<TimeSpan.FromSeconds(9)) return;
            last=key;
            lastSound=DateTime.UtcNow;
            string description=f.Reason;
            if(f.Compiler!=null && f.Replacement==null) description=f.Compiler;
            Dismiss();
            Func<string> apply=null;
            if(data.Keil!=null && f.Replacement!=null) apply=delegate { return Apply(data); };
            bubble=new Nudge(data.Location+" · "+data.Origin,description,f.Replacement,f.Replacement,delegate { Open(data); },apply);
            bubble.Closed+=delegate { bubble=null; };
            bubble.ShowBy(pet.Bounds,Screen.FromControl(pet).WorkingArea);
            Voice.Alert(f.Reason+" "+f.Compiler,f.Compiler!=null);
        }

        internal void Open(SourceView data)
        {
            Dismiss();
            Cancel();
            current=data;
            patch=null;
            corrected=false;
            var f=data==null ? null:data.Issue;
            var preview=new Message { type="preview", id=++sequence, endpoint=model.endpoint,model=model.model,
                autoAnalyze=model.autoAnalyze,hasDiagnostic=f!=null,desktop=true,
                location=data==null ? "" : data.Location+" · "+data.Origin,
                text=data==null ? "" : data.Excerpt(),fix=f==null ? null : f.Replacement,
                keilEdit=data!=null && data.Keil!=null };
            pet.Receive(preview);
        }

        internal void Settings()
        {
            pet.Receive(new Message {type="settings",endpoint=model.endpoint,model=model.model,autoAnalyze=model.autoAnalyze});
        }

        internal void Save(string url,string name,string secret,string operation,bool auto)
        {
            try {
                Uri old,next;
                bool same=Uri.TryCreate(url,UriKind.Absolute,out next) && Uri.TryCreate(model.endpoint,UriKind.Absolute,out old)
                    && next.GetLeftPart(UriPartial.Authority)==old.GetLeftPart(UriPartial.Authority);
                var updated=new DesktopModel {
                    endpoint=url.Trim(),model=name.Trim(),autoAnalyze=auto,
                    key=operation=="replace" ? secret : operation=="keep" && same ? model.key : ""
                };
                updated.Save();
                model=updated;
                pet.Receive(new Message {type="settingsSaved",endpoint=model.endpoint,model=model.model});
            } catch(ArgumentException e) { pet.Receive(new Message {type="settingsError",text=e.Message}); }
              catch { pet.Receive(new Message {type="settingsError",text="保存失败，请检查本机存储。"}); }
        }

        string Apply(SourceView data,ModelPatch proposal=null)
        {
            if(pinned!=null || editor!=data.Keil.Window) return "已切换文件或窗口，请重新检查。";
            string error=EditorSource.ApplyKeil(data,proposal);
            if(error==null) pet.SetStandaloneIssue(false);
            return error;
        }

        internal void Correct(int id)
        {
            if(current==null || id!=sequence || current.Issue==null || corrected) return;
            corrected=true;
            if(current.Keil!=null)
            {
                if(patch==null && current.Issue.Replacement==null) return;
                var error=Apply(current,patch);
                pet.Receive(new Message {type="corrected",id=id,error=error!=null,
                    text=error ?? "已在 Keil 修正，按 Ctrl+Z 可撤销。"});
                return;
            }
            string result="已复制修正行，请在编辑器中核对后粘贴";
            try { Clipboard.SetText(current.Issue.Replacement); }
            catch { result="剪贴板正忙，请稍后重试。"; }
            pet.Receive(new Message {type="corrected",id=id,text=result});
        }

        internal void Cancel()
        {
            if(pending!=null) pending.Cancel();
            pending=null;
        }

        internal async void Analyze(int id,int requestId,string endpoint,string text)
        {
            Cancel();
            var run=pending=new CancellationTokenSource();
            string response=null;
            TokenUsage usage=null;
            bool offer=current!=null && current.Keil!=null && !corrected &&
                text.Replace("\r\n","\n").TrimEnd()==current.Excerpt().Replace("\r\n","\n").TrimEnd();
            try {
                if(id==sequence && endpoint==model.endpoint)
                    response=await model.Explain(text,run.Token,offer,value=>usage=value);
            } catch { /* Never include model credentials or HTTP headers in an error message. */ }
            finally { run.Dispose(); }
            if(disposed || run!=pending || id!=sequence) return;
            pending=null;
            patch=offer && !corrected && response!=null ? ModelPatch.Parse(ref response,current) : null;
            if(offer && !corrected && response!=null && patch==null)
                response+="\n\n没有可核对的 AI 修改方案，已保留分析供参考。";
            pet.Receive(new Message {type="result",id=id,requestId=requestId,error=response==null,
                keilEdit=patch!=null,fix=patch==null ? null : patch.Preview,usage=usage,
                text=response ?? "无法获取模型回复。请检查网络、服务地址、模型 ID 和密钥。仍可查看原文中的本地提示。"});
        }

        public void Dispose()
        {
            disposed=true;
            Cancel();
            timer.Dispose();
            Dismiss();
        }
    }
}
