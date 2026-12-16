using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace PortableMic
{
    public static class Program
    {
        private const uint PW_RENDERFULLCONTENT = 0x00000002;

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

        [STAThread]
        public static int Main(string[] args)
        {
            EnableDpiAwareness();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string screenshotPath = null;
            bool smokeTest = false;
            string overrideLang = null;

            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    string arg = args[i] ?? string.Empty;
                    if (string.Equals(arg, "--smoke-test", StringComparison.OrdinalIgnoreCase))
                    {
                        smokeTest = true;
                    }
                    else if (string.Equals(arg, "--screenshot", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    {
                        screenshotPath = args[++i];
                    }
                    else if (string.Equals(arg, "--lang", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    {
                        overrideLang = args[++i];
                    }
                }
            }

            if (smokeTest)
            {
                return RunSmokeTest();
            }

            if (!string.IsNullOrWhiteSpace(screenshotPath))
            {
                return RunScreenshotCapture(screenshotPath, overrideLang);
            }

            bool createdNew;
            using (Mutex singleInstance = new Mutex(true, "Local\\PortableMic_SingleInstance", out createdNew))
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                ConfigStore configStore = new ConfigStore(Path.Combine(baseDir, "config.json"));
                AppConfig config = configStore.Load();
                if (!string.IsNullOrWhiteSpace(overrideLang))
                {
                    config.Language = Localization.NormalizeLanguage(overrideLang);
                }
                Localization.SetLanguage(config.Language);

                if (!createdNew)
                {
                    bool signaledExisting = TrySignalExistingInstance();
                    if (!signaledExisting)
                    {
                        MessageBox.Show(
                            Localization.Get("AlreadyRunningMessage"),
                            Localization.Get("AppTitle"),
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Information);
                    }
                    return 0;
                }

                string webRoot = ResolveWebRoot(baseDir);
                string certPath = Path.Combine(baseDir, "certs", "portable-mic.pfx");

                WaveOutBridge audioBridge = new WaveOutBridge();
                AudioOutputGuard audioGuard = new AudioOutputGuard();
                MicHttpsServer micServer = new MicHttpsServer();
                MicCaptureMonitor captureMonitor = new MicCaptureMonitor();

                micServer.PcmFrameReceived += audioBridge.PushPcm16;

                EventWaitHandle activateEvent = null;
                ManualResetEvent shutdownEvent = new ManualResetEvent(false);
                Thread activationThread = null;

                try
                {
                    try
                    {
                        activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\PortableMic_ActivateEvent");
                    }
                    catch
                    {
                        activateEvent = null;
                    }

                    using (MainForm form = new MainForm(
                        configStore,
                        config,
                        audioBridge,
                        audioGuard,
                        micServer,
                        captureMonitor,
                        webRoot,
                        certPath,
                        false))
                    {
                        if (activateEvent != null)
                        {
                            MainForm targetForm = form;
                            EventWaitHandle waitActivate = activateEvent;
                            ManualResetEvent waitShutdown = shutdownEvent;
                            activationThread = new Thread(delegate()
                            {
                                WaitHandle[] handles = new WaitHandle[] { waitShutdown, waitActivate };
                                while (true)
                                {
                                    int idx = WaitHandle.WaitAny(handles);
                                    if (idx == 0)
                                    {
                                        break;
                                    }
                                    if (idx == 1)
                                    {
                                        try { targetForm.RestoreFromTray(); } catch { }
                                    }
                                }
                            });
                            activationThread.IsBackground = true;
                            activationThread.Name = "PortableMic.SingleInstanceListener";
                            activationThread.Start();
                        }

                        Application.Run(form);
                    }
                }
                finally
                {
                    try { shutdownEvent.Set(); } catch { }
                    if (activationThread != null)
                    {
                        try { activationThread.Join(500); } catch { }
                    }
                    if (activateEvent != null)
                    {
                        try { activateEvent.Dispose(); } catch { }
                    }
                    try { shutdownEvent.Dispose(); } catch { }

                    micServer.PcmFrameReceived -= audioBridge.PushPcm16;
                    try { captureMonitor.Dispose(); } catch { }
                    try { micServer.Dispose(); } catch { }
                    try { audioBridge.Dispose(); } catch { }
                }

                return 0;
            }
        }

        private static bool TrySignalExistingInstance()
        {
            try
            {
                using (EventWaitHandle existingEvent = EventWaitHandle.OpenExisting("Local\\PortableMic_ActivateEvent"))
                {
                    existingEvent.Set();
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        private static int RunSmokeTest()
        {
            try
            {
                Localization.ResetToDefault();
                if (!Localization.IsTraditionalChinese)
                {
                    return 2;
                }

                using (Bitmap qr = QrCodeGenerator.GenerateBitmap("https://192.168.1.100:8443", 180))
                {
                    if (qr == null || qr.Width < 64 || qr.Width != qr.Height)
                    {
                        return 3;
                    }
                }

                AudioOutputGuard guard = new AudioOutputGuard();
                GuardStatus guardStatus = guard.CheckStatus(string.Empty);
                if (guardStatus == null)
                {
                    return 4;
                }

                using (WaveOutBridge bridge = new WaveOutBridge())
                using (MicHttpsServer server = new MicHttpsServer())
                using (MicCaptureMonitor monitor = new MicCaptureMonitor())
                {
                    AppConfig cfg = ConfigStore.CreateDefault();
                    using (MainForm form = new MainForm(
                        null,
                        cfg,
                        bridge,
                        guard,
                        server,
                        monitor,
                        ResolveWebRoot(AppDomain.CurrentDomain.BaseDirectory),
                        string.Empty,
                        true))
                    {
                        form.CreateControl();
                    }
                }

                return 0;
            }
            catch
            {
                return 1;
            }
        }

        private static int RunScreenshotCapture(string outputPath, string overrideLang)
        {
            try
            {
                AppConfig cfg = ConfigStore.CreateDefault();
                if (!string.IsNullOrWhiteSpace(overrideLang))
                {
                    cfg.Language = Localization.NormalizeLanguage(overrideLang);
                }
                Localization.SetLanguage(cfg.Language);

                AudioOutputGuard guard = new AudioOutputGuard();
                using (WaveOutBridge bridge = new WaveOutBridge())
                using (MicHttpsServer server = new MicHttpsServer())
                using (MicCaptureMonitor monitor = new MicCaptureMonitor())
                using (MainForm form = new MainForm(
                    null,
                    cfg,
                    bridge,
                    guard,
                    server,
                    monitor,
                    ResolveWebRoot(AppDomain.CurrentDomain.BaseDirectory),
                    string.Empty,
                    true))
                {
                    form.Shown += delegate(object s, EventArgs e)
                    {
                        System.Windows.Forms.Timer captureTimer = new System.Windows.Forms.Timer();
                        captureTimer.Interval = 450;
                        captureTimer.Tick += delegate(object ts, EventArgs te)
                        {
                            captureTimer.Stop();
                            captureTimer.Dispose();
                            try
                            {
                                form.Refresh();
                                Application.DoEvents();
                                SaveWindowScreenshot(form, outputPath);
                            }
                            finally
                            {
                                form.ForceExitForAutomation();
                            }
                        };
                        captureTimer.Start();
                    };

                    Application.Run(form);
                }

                return File.Exists(outputPath) ? 0 : 1;
            }
            catch
            {
                return 1;
            }
        }

        private static void SaveWindowScreenshot(Form form, string outputPath)
        {
            string fullPath = Path.GetFullPath(outputPath);
            string dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            int width = Math.Max(1, form.Width);
            int height = Math.Max(1, form.Height);

            using (Bitmap bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb))
            {
                bool captured = false;
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    IntPtr hdc = g.GetHdc();
                    try
                    {
                        captured = PrintWindow(form.Handle, hdc, PW_RENDERFULLCONTENT);
                        if (!captured)
                        {
                            captured = PrintWindow(form.Handle, hdc, 0);
                        }
                    }
                    finally
                    {
                        g.ReleaseHdc(hdc);
                    }
                }

                if (!captured)
                {
                    form.DrawToBitmap(bmp, new Rectangle(0, 0, width, height));
                }

                bmp.Save(fullPath, ImageFormat.Png);
            }
        }

        private static string ResolveWebRoot(string baseDir)
        {
            string local = Path.Combine(baseDir, "mobile-web");
            if (Directory.Exists(local))
            {
                return local;
            }

            try
            {
                DirectoryInfo parent = Directory.GetParent(baseDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (parent != null)
                {
                    string parentWeb = Path.Combine(parent.FullName, "mobile-web");
                    if (Directory.Exists(parentWeb))
                    {
                        return parentWeb;
                    }
                }
            }
            catch
            {
            }

            return local;
        }

        private static void EnableDpiAwareness()
        {
            try
            {
                SetProcessDPIAware();
            }
            catch
            {
            }
        }
    }
}
