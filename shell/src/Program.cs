using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace GamePet
{
    /// <summary>A hidden window that owns the global hotkey registration.</summary>
    internal sealed class HotkeyWindow : NativeWindow, IDisposable
    {
        private const int HotkeyId = 0x4741;
        private bool registered;

        public event EventHandler Pressed;

        public HotkeyWindow()
        {
            CreateParams parameters = new CreateParams();
            parameters.Caption = "GamePetHotkey";
            CreateHandle(parameters);
        }

        public bool Register(string combination, out string error)
        {
            error = string.Empty;
            Unregister();
            uint modifiers;
            uint virtualKey;
            if (!HotkeyParser.TryParse(combination, out modifiers, out virtualKey, out error)) return false;
            if (!Native.RegisterHotKey(Handle, HotkeyId, modifiers | Native.MOD_NOREPEAT, virtualKey))
            {
                error = "系统占用了这个热键（" + combination + "）";
                return false;
            }
            registered = true;
            return true;
        }

        public void Unregister()
        {
            if (!registered) return;
            Native.UnregisterHotKey(Handle, HotkeyId);
            registered = false;
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == Native.WM_HOTKEY && message.WParam.ToInt32() == HotkeyId)
            {
                EventHandler handler = Pressed;
                if (handler != null) handler(this, EventArgs.Empty);
                return;
            }
            base.WndProc(ref message);
        }

        public void Dispose()
        {
            Unregister();
            if (Handle != IntPtr.Zero) DestroyHandle();
        }
    }

    internal static class HotkeyParser
    {
        public static bool TryParse(string combination, out uint modifiers, out uint virtualKey, out string error)
        {
            modifiers = 0;
            virtualKey = 0;
            error = string.Empty;
            if (string.IsNullOrEmpty(combination) || combination.Trim() == string.Empty)
            {
                error = "热键是空的";
                return false;
            }
            string[] parts = combination.Split('+');
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i].Trim();
                if (part == string.Empty) continue;
                string lower = part.ToLowerInvariant();
                if (lower == "ctrl" || lower == "control")
                {
                    modifiers |= Native.MOD_CONTROL;
                    continue;
                }
                if (lower == "alt") { modifiers |= Native.MOD_ALT; continue; }
                if (lower == "shift") { modifiers |= Native.MOD_SHIFT; continue; }
                if (lower == "win" || lower == "super" || lower == "meta")
                {
                    modifiers |= Native.MOD_WIN;
                    continue;
                }
                object parsed;
                try
                {
                    parsed = Enum.Parse(typeof(Keys), part, true);
                }
                catch
                {
                    error = "认不出这个键：" + part;
                    return false;
                }
                virtualKey = (uint)(Keys)parsed;
            }
            if (virtualKey == 0)
            {
                error = "热键里要有一个普通键（例如 G）";
                return false;
            }
            return true;
        }
    }

    internal sealed class WindowTarget
    {
        public IntPtr Handle = IntPtr.Zero;
        public string Title = string.Empty;
        public string Process = string.Empty;

        public bool IsUsable
        {
            get
            {
                return Handle != IntPtr.Zero
                    && Native.IsWindow(Handle)
                    && Native.IsWindowVisible(Handle)
                    && !Native.IsIconic(Handle);
            }
        }
    }

    /// <summary>One-shot command line switches, mostly for testing without a mouse.</summary>
    internal static class Options
    {
        public static bool OpenPanel;
        public static string Ask = string.Empty;
        public static string Window = string.Empty;
        public static string SaveCapture = string.Empty;
        public static bool CaptureFirst;

        public static void Parse(string[] args)
        {
            if (args == null) return;
            for (int i = 0; i < args.Length; i++)
            {
                string argument = args[i];
                if (argument == "--panel")
                {
                    OpenPanel = true;
                    continue;
                }
                if (argument == "--ask" && i + 1 < args.Length)
                {
                    Ask = args[i + 1];
                    OpenPanel = true;
                    i++;
                    continue;
                }
                if (argument == "--window" && i + 1 < args.Length)
                {
                    Window = args[i + 1];
                    i++;
                    continue;
                }
                if (argument == "--save-capture" && i + 1 < args.Length)
                {
                    SaveCapture = args[i + 1];
                    i++;
                    continue;
                }
                if (argument == "--capture-first")
                {
                    CaptureFirst = true;
                }
            }
        }
    }

    internal sealed class PetApp : ApplicationContext
    {
        private readonly Settings settings;
        private readonly string exeDirectory;
        private readonly Dictionary<string, Bitmap> sprites;
        private PetWindow pet;
        private HotkeyWindow hotkey;
        private NotifyIcon tray;
        private readonly System.Windows.Forms.Timer tracker;

        private PanelWindow panel;
        private WindowTarget lastExternal = new WindowTarget();
        private readonly WindowTarget pinnedWindow = new WindowTarget();
        private Shot lastCapture;
        private AskJob currentJob;
        private bool quitting;
        private string trayHint = "启动中";

        public PetApp()
        {
            Log.Write("PetApp: begin");
            exeDirectory = AppDomain.CurrentDomain.BaseDirectory;
            settings = Settings.Load();
            Log.Write("PetApp: settings " + Settings.FilePath + " hotkey=" + settings.Hotkey + " scale=" + settings.PetScale);

            sprites = Assets.LoadAll(exeDirectory);
            Log.Write("PetApp: sprites " + sprites.Count);
            if (sprites.Count == 0)
            {
                sprites["idle"] = Assets.DrawFallback(256);
                Log.Write("PetApp: using drawn fallback sprite");
            }

            Point start = new Point(settings.PetX, settings.PetY);
            if (settings.PetX < 0 || settings.PetY < 0)
            {
                Rectangle area = Screen.PrimaryScreen.WorkingArea;
                start = new Point(area.Right - 260, area.Bottom - 300);
            }

            pet = new PetWindow(sprites, settings.PetScale, start);
            pet.PetClicked += OnPetClicked;
            pet.ContextRequested += OnPetContextMenu;
            Log.Write("PetApp: pet constructed at " + start.X + "," + start.Y);
            pet.Show();
            pet.Start();
            pet.MoveTo(start);
            Log.Write("PetApp: pet shown size=" + pet.PetSize.Width + "x" + pet.PetSize.Height);

            tray = new NotifyIcon();
            tray.Text = "GamePet";
            tray.Icon = LoadIcon();
            tray.Visible = true;
            tray.DoubleClick += OnPetClicked;
            tray.ContextMenuStrip = BuildMenu();
            Log.Write("PetApp: tray ready");

            hotkey = new HotkeyWindow();
            hotkey.Pressed += OnHotkey;
            string error;
            if (!hotkey.Register(settings.Hotkey, out error))
            {
                trayHint = error;
                tray.Text = "GamePet - " + error;
                Log.Write("PetApp: hotkey failed " + error);
            }
            else
            {
                Log.Write("PetApp: hotkey registered " + settings.Hotkey);
            }

            tracker = new System.Windows.Forms.Timer();
            tracker.Interval = 600;
            tracker.Tick += OnTrackTimer;
            tracker.Start();
            Log.Write("PetApp: tracker started");

            ThreadPool.QueueUserWorkItem(delegate { ProbeBridge(); });
            Log.Write("PetApp: ready");

            if (Options.Window.Length > 0)
            {
                IntPtr target = Native.FindTopLevelWindow(Options.Window);
                if (target != IntPtr.Zero)
                {
                    pinnedWindow.Handle = target;
                    pinnedWindow.Title = Native.WindowTitle(target);
                    pinnedWindow.Process = Native.ProcessName(Native.WindowProcessId(target));
                    lastExternal.Handle = target;
                    lastExternal.Title = pinnedWindow.Title;
                    lastExternal.Process = pinnedWindow.Process;
                    Log.Write("forced window " + Options.Window + " -> " + pinnedWindow.Title);
                }
                else
                {
                    Log.Write("forced window not found: " + Options.Window);
                }
            }

            if (Options.OpenPanel || Options.Ask.Length > 0)
            {
                System.Windows.Forms.Timer once = new System.Windows.Forms.Timer();
                once.Interval = 900;
                once.Tick += delegate
                {
                    once.Stop();
                    once.Dispose();
                    Log.Write("one-shot: panel=" + Options.OpenPanel + " ask='" + Options.Ask + "'");
                    if (!lastExternal.IsUsable) NudgeForeground();
                    OpenPanel(false);
                    if (Options.Ask.Length > 0) StartAsk(Options.Ask, "[]");
                };
                once.Start();
            }
        }

        /// <summary>Let the window tracker see whatever is in front before the panel takes over.</summary>
        private void NudgeForeground()
        {
            OnTrackTimer(null, EventArgs.Empty);
        }

        /// <summary>
        /// Pick up sprites the plugin serves and swap them in. Runs off the UI
        /// thread after the pet is already up, so a stale bridge never delays
        /// the first paint.
        /// </summary>
        private void RefreshSpritesInBackground()
        {
            BridgeInfo bridge = Bridge.Read();
            if (bridge == null) return;
            Assets.RefreshFromBridge(bridge);
            Dictionary<string, Bitmap> refreshed = Assets.LoadAll(exeDirectory);
            if (refreshed.Count == 0) return;
            Post(delegate
            {
                if (pet != null && !quitting)
                {
                    pet.ReplaceSprites(refreshed);
                    Log.Write("sprites refreshed from " + bridge.Origin);
                }
            });
        }

        private Icon LoadIcon()
        {
            string[] candidates = new string[]
            {
                Path.Combine(Settings.SpriteCacheDirectory, "pet.ico"),
                Path.Combine(exeDirectory, "sprites", "pet.ico"),
            };
            foreach (string candidate in candidates)
            {
                try
                {
                    if (File.Exists(candidate)) return new Icon(candidate);
                }
                catch
                {
                    /* fall through */
                }
            }
            try
            {
                return Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch
            {
                return SystemIcons.Application;
            }
        }

        private ContextMenuStrip BuildMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add(new ToolStripMenuItem("打开面板（" + settings.Hotkey + "）", null, delegate { OpenPanel(false); }));
            menu.Items.Add(new ToolStripMenuItem("重新截图", null, delegate { Recapture(); }));
            menu.Items.Add(new ToolStripMenuItem("清空对话", null, delegate
            {
                if (panel != null) panel.SendReset();
            }));
            menu.Items.Add(new ToolStripMenuItem("宠物归位", null, delegate
            {
                Rectangle area = Screen.PrimaryScreen.WorkingArea;
                pet.MoveTo(new Point(area.Right - 260, area.Bottom - 300));
                PersistPosition();
            }));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("打开设置文件", null, delegate
            {
                try
                {
                    settings.Save();
                    Process.Start(new ProcessStartInfo(Settings.FilePath) { UseShellExecute = true });
                }
                catch
                {
                    /* explorer may be unavailable */
                }
            }));
            menu.Items.Add(new ToolStripMenuItem("退出", null, delegate { Quit(); }));
            return menu;
        }

        private void ProbeBridge()
        {
            BridgeInfo info = Bridge.Read();
            string hint = info == null ? "没读到 bridge.json，先启动 DSH 桌面端" : "就绪 · " + info.Origin;
            trayHint = hint;
            Log.Write("bridge probe: " + hint);
            try
            {
                if (!quitting && tray != null)
                {
                    tray.Text = "GamePet - " + (hint.Length > 54 ? hint.Substring(0, 54) : hint);
                }
            }
            catch
            {
                /* the tray balloon is cosmetic */
            }
            if (info != null) RefreshSpritesInBackground();
        }

        private void OnTrackTimer(object sender, EventArgs e)
        {
            IntPtr foreground = Native.GetForegroundWindow();
            if (foreground == IntPtr.Zero) return;
            uint pid = Native.WindowProcessId(foreground);
            if (pid == (uint)Process.GetCurrentProcess().Id) return;

            string title = Native.WindowTitle(foreground);
            if (title.Length == 0) return;

            string className = Native.WindowClass(foreground);
            if (className == "Shell_TrayWnd" || className == "Progman" || className == "WorkerW") return;

            lastExternal.Handle = foreground;
            lastExternal.Title = title;
            lastExternal.Process = Native.ProcessName(pid);
        }

        private void OnHotkey(object sender, EventArgs e)
        {
            if (panel != null && panel.Visible)
            {
                panel.Refocus();
                return;
            }
            OpenPanel(false);
        }

        private void OnPetClicked(object sender, EventArgs e)
        {
            OpenPanel(false);
        }

        private void OnPetContextMenu(object sender, EventArgs e)
        {
            if (tray != null && tray.ContextMenuStrip != null)
            {
                tray.ContextMenuStrip.Show(Cursor.Position);
            }
        }

        /// <summary>Grab the window that was in front before the pet was clicked.</summary>
        private Shot CaptureTarget()
        {
            IntPtr handle = IntPtr.Zero;
            if (pinnedWindow.IsUsable) handle = pinnedWindow.Handle;
            if (handle == IntPtr.Zero && lastExternal.IsUsable) handle = lastExternal.Handle;
            if (handle == IntPtr.Zero)
            {
                IntPtr foreground = Native.GetForegroundWindow();
                uint pid = Native.WindowProcessId(foreground);
                if (pid != (uint)Process.GetCurrentProcess().Id && Native.WindowTitle(foreground).Length > 0)
                {
                    handle = foreground;
                }
            }
            if (handle == IntPtr.Zero)
            {
                Shot empty = new Shot();
                empty.Problem = "还没看到游戏窗口：先点一下游戏，再按 " + settings.Hotkey;
                Log.Write("capture: no target window");
                return empty;
            }
            Shot shot = Capture.OfWindow(handle, settings.MaxEdge, settings.JpegQuality);
            Log.Write("capture: hwnd=" + handle + " title='" + shot.Title + "' proc=" + shot.Process
                + " jpeg=" + (shot.Jpeg == null ? 0 : shot.Jpeg.Length) + " size=" + shot.Width + "x" + shot.Height
                + " blank=" + shot.Blank + " problem=" + shot.Problem);
            if (Options.SaveCapture.Length > 0 && shot.Jpeg != null && shot.Jpeg.Length > 0)
            {
                try
                {
                    File.WriteAllBytes(Options.SaveCapture, shot.Jpeg);
                    Log.Write("capture: saved " + Options.SaveCapture);
                }
                catch (Exception error)
                {
                    Log.Write("capture: save failed", error);
                }
            }
            return shot;
        }

        private void OpenPanel(bool refreshCapture)
        {
            if (panel == null) panel = CreatePanel();

            // Capture first: once the panel is on screen it covers part of the
            // game, and the frame should be what the player was looking at when
            // they pressed the hotkey.
            if (refreshCapture || !HasGoodCapture())
            {
                lastCapture = CaptureTarget();
            }

            BridgeInfo info = Bridge.Read();
            if (info == null)
            {
                panel.Open("about:blank", PlacePanel(), PanelSize());
                panel.SendHint("没读到 bridge.json：先启动 DSH 桌面端，插件会把地址写进去。");
                return;
            }

            panel.Open(info.PanelUrl, PlacePanel(), PanelSize());
            panel.SendContext(lastExternal.Title, lastExternal.Process);
            ReportCapture();
            pet.SetBusy(false);
        }

        private bool HasGoodCapture()
        {
            return lastCapture != null
                && lastCapture.Hwnd != IntPtr.Zero
                && lastCapture.Jpeg != null
                && lastCapture.Jpeg.Length > 0
                && lastCapture.Hwnd == lastExternal.Handle;
        }

        private void ReportCapture()
        {
            if (panel == null || lastCapture == null) return;
            if (!string.IsNullOrEmpty(lastCapture.Problem))
            {
                panel.SendHint(lastCapture.Problem);
                return;
            }
            panel.SendContext(lastCapture.Title, lastCapture.Process);
            panel.SendCaptured(lastCapture.Width, lastCapture.Height);
            if (lastCapture.Blank)
            {
                panel.SendHint("这一帧几乎是纯色，可能没截到内容；点「重拍」再试。");
            }
        }

        private void Recapture()
        {
            lastCapture = CaptureTarget();
            ReportCapture();
        }

        private PanelWindow CreatePanel()
        {
            PanelWindow created = new PanelWindow(settings.DevTools, settings.PanelWidth, settings.PanelHeight, PlacePanel());
            created.PageMessage += OnPageMessage;
            return created;
        }

        private Size PanelSize()
        {
            return new Size(settings.PanelWidth, settings.PanelHeight);
        }

        /// <summary>Put the panel beside the pet, inside the pet's monitor.</summary>
        private Point PlacePanel()
        {
            Point petPoint = pet.HomeLocation;
            Size petSize = pet.PetSize;
            Size size = PanelSize();
            Screen screen = Screen.FromPoint(petPoint);
            Rectangle area = screen.WorkingArea;

            int gap = 10;
            int x = petPoint.X - size.Width - gap;
            if (x < area.Left) x = petPoint.X + Math.Max(petSize.Width, 48) + gap;
            if (x + size.Width > area.Right) x = area.Right - size.Width - gap;

            int y = petPoint.Y + petSize.Height / 2 - size.Height / 2;
            if (y < area.Top) y = area.Top + gap;
            if (y + size.Height > area.Bottom) y = area.Bottom - size.Height - gap;

            if (x < area.Left) x = area.Left + gap;
            if (y < area.Top) y = area.Top + gap;
            return new Point(x, y);
        }

        private void OnPageMessage(string json)
        {
            try
            {
                HandlePageMessage(json);
            }
            catch (Exception error)
            {
                if (panel != null) panel.SendHint("壳里出错了：" + error.Message);
            }
        }

        private void HandlePageMessage(string json)
        {
            object message = Json.TryParse(json);
            if (message == null) return;
            string type = Json.GetString(message, "type", string.Empty);

            if (type == "ready")
            {
                panel.FlushPending();
                panel.SendContext(lastExternal.Title, lastExternal.Process);
                ReportCapture();
                return;
            }
            if (type == "close")
            {
                if (currentJob != null)
                {
                    currentJob.Cancel();
                    currentJob = null;
                }
                pet.SetBusy(false);
                if (panel != null) panel.Hide();
                PersistPosition();
                return;
            }
            if (type == "recapture")
            {
                Recapture();
                return;
            }
            if (type == "ask")
            {
                string question = Json.GetString(message, "question", string.Empty).Trim();
                if (question == string.Empty) return;
                string history = Json.Serialize(Json.Get(message, "history"));
                StartAsk(question, history);
                return;
            }
        }

        private void StartAsk(string question, string historyJson)
        {
            Log.Write("ask: " + question);
            if (currentJob != null) currentJob.Cancel();

            if (lastCapture == null || lastCapture.Jpeg == null || lastCapture.Jpeg.Length == 0)
            {
                lastCapture = CaptureTarget();
                ReportCapture();
            }

            BridgeInfo info = Bridge.Read();
            if (info == null)
            {
                if (panel != null) panel.Send("{\"type\":\"error\",\"message\":\"没读到 bridge.json，先启动 DSH 桌面端\"}");
                return;
            }

            AskJob job = new AskJob();
            currentJob = job;
            pet.SetBusy(true);

            Shot shot = lastCapture;
            string windowTitle = lastExternal.Title;
            string process = lastExternal.Process;
            int maxTokens = settings.MaxTokens;

            ThreadPool.QueueUserWorkItem(delegate
            {
                Bridge.Ask(info, question, historyJson, shot, maxTokens, job, delegate(object evt)
                {
                    try
                    {
                        Post(delegate { HandleModelEvent(evt, job); });
                    }
                    catch
                    {
                        /* the window may be gone */
                    }
                });
                Post(delegate
                {
                    if (ReferenceEquals(currentJob, job)) currentJob = null;
                });
            });

            if (windowTitle.Length > 0 && panel != null) panel.SendContext(windowTitle, process);
        }

        private void HandleModelEvent(object evt, AskJob job)
        {
            if (!ReferenceEquals(currentJob, job) || panel == null) return;
            string kind = Json.GetString(evt, "t", string.Empty);
            if (kind == "d")
            {
                panel.Send("{\"type\":\"delta\",\"text\":" + Json.Quote(Json.GetString(evt, "text", string.Empty)) + "}");
                return;
            }
            if (kind == "done")
            {
                panel.Send("{\"type\":\"done\"}");
                pet.SetBusy(false);
                pet.Celebrate();
                return;
            }
            if (kind == "error")
            {
                panel.Send("{\"type\":\"error\",\"message\":" + Json.Quote(Json.GetString(evt, "message", "出错了")) + "}");
                pet.SetBusy(false);
            }
        }

        private void Post(Action action)
        {
            try
            {
                if (pet == null || !pet.IsHandleCreated) return;
                pet.BeginInvoke(action);
            }
            catch
            {
                /* shutting down */
            }
        }

        private void PersistPosition()
        {
            try
            {
                Point home = pet.HomeLocation;
                if (settings.PetX != home.X || settings.PetY != home.Y)
                {
                    settings.PetX = home.X;
                    settings.PetY = home.Y;
                    settings.Save();
                }
            }
            catch
            {
                /* best effort */
            }
        }

        private void Quit()
        {
            quitting = true;
            PersistPosition();
            if (hotkey != null) hotkey.Dispose();
            if (tray != null)
            {
                tray.Visible = false;
                tray.Dispose();
            }
            ExitThread();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (tracker != null) tracker.Dispose();
                if (hotkey != null) hotkey.Dispose();
                if (pet != null) pet.Dispose();
                if (panel != null) panel.Dispose();
                if (tray != null) tray.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal static class Program
    {
        private static Mutex instanceMutex;

        [STAThread]
        private static void Main(string[] args)
        {
            Options.Parse(args);
            Log.Reset();
            Log.Write("start pid=" + Process.GetCurrentProcess().Id + " base=" + AppDomain.CurrentDomain.BaseDirectory);

            if (Options.CaptureFirst)
            {
                IntPtr early = Native.FindTopLevelWindow(Options.Window);
                Log.Write("capture-first target=" + early);
                if (early != IntPtr.Zero)
                {
                    Log.Write("capture-first raw: " + Capture.Raw(early));
                    Shot probe = Capture.OfWindow(early, 1600, 82);
                    Log.Write("capture-first result jpeg=" + (probe.Jpeg == null ? 0 : probe.Jpeg.Length)
                        + " blank=" + probe.Blank + " problem=" + probe.Problem);
                    if (Options.SaveCapture.Length > 0 && probe.Jpeg != null)
                    {
                        try
                        {
                            File.WriteAllBytes(Options.SaveCapture, probe.Jpeg);
                        }
                        catch (Exception error)
                        {
                            Log.Write("capture-first save failed", error);
                        }
                    }

                    // Same call from an MTA worker: PrintWindow's DWM path can
                    // behave differently inside an STA message loop.
                    System.Threading.Thread worker = new System.Threading.Thread(delegate()
                    {
                        Shot again = Capture.OfWindow(early, 1600, 82);
                        Log.Write("capture-first MTA jpeg=" + (again.Jpeg == null ? 0 : again.Jpeg.Length)
                            + " blank=" + again.Blank + " problem=" + again.Problem);
                        if (Options.SaveCapture.Length > 0 && again.Jpeg != null)
                        {
                            try
                            {
                                File.WriteAllBytes(Options.SaveCapture + ".mta.jpg", again.Jpeg);
                            }
                            catch (Exception error)
                            {
                                Log.Write("capture-first MTA save failed", error);
                            }
                        }
                    });
                    worker.IsBackground = true;
                    worker.SetApartmentState(System.Threading.ApartmentState.MTA);
                    worker.Start();
                    worker.Join(15000);
                }
                return;
            }

            bool created;
            instanceMutex = new Mutex(true, "Global\\GamePet-SingleInstance-9f1c", out created);
            if (!created)
            {
                Log.ShowAndQuit("GamePet", "GamePet 已经在跑了：看右下角托盘里的蜜蜂图标。");
                return;
            }
            Log.Write("mutex acquired");

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs failed)
            {
                Log.Write("ui thread exception", failed.Exception);
                MessageBox.Show(failed.Exception.ToString(), "GamePet 出错");
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs failed)
            {
                Exception error = failed.ExceptionObject as Exception;
                if (error != null) Log.Write("unhandled exception", error);
                else Log.Write("unhandled exception " + failed.ExceptionObject);
            };

            try
            {
                Directory.CreateDirectory(Settings.AppDirectory);
                Log.Write("app data ready: " + Settings.AppDirectory);
            }
            catch (Exception error)
            {
                Log.Write("app data unavailable", error);
            }

            try
            {
                PetApp app = new PetApp();
                Log.Write("app constructed");
                try
                {
                    Application.Run(app);
                }
                finally
                {
                    app.Dispose();
                    GC.KeepAlive(instanceMutex);
                }
                Log.Write("app finished");
            }
            catch (Exception error)
            {
                Log.Write("fatal at startup", error);
                Log.ShowAndQuit("GamePet 启动失败", error.Message + Environment.NewLine + Environment.NewLine + "详细日志：" + Log.FilePath);
            }
        }
    }
}
