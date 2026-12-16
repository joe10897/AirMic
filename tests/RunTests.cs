using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using AirMic;

namespace AirMicTests
{
    public static class RunTests
    {
        private static int _passed = 0;
        private static int _failed = 0;

        public static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            Console.WriteLine("=== AirMic 自動化測試開始 ===");

            string repoRoot = FindRepoRoot();
            Console.WriteLine(string.Format("專案根目錄：{0}", repoRoot));

            // 必須先測試 Localization 在 en-US 執行緒文化下仍強制預設 zh-TW
            RunTest("Localization_DefaultZhTwOnEnUsAndSwitching", TestLocalization);
            RunTest("JitterBuffer_PushPullUnderrunOverflowGainMuteRms", TestJitterBuffer);
            RunTest("JitterBuffer_MuteToUnmuteClearsOldBufferAndFadesIn", TestJitterBufferMuteUnmuteFadeIn);
            RunTest("MicCaptureMonitor_TriggerRulesAndReadOnlyDeviceCheck", TestMicCaptureMonitor);
            RunTest("QrCodeGenerator_GeneratesValidSquareBitmap", TestQrCodeGenerator);
            RunTest("MicHttpsServer_EndToEndHttpsAndRfc6455WebSocket", delegate() { TestMicHttpsServerEndToEnd(repoRoot); });
            RunTest("MicHttpsServer_PwaAssetsAndPathTraversalDefense", delegate() { TestMicHttpsServerPwaAndSecurity(repoRoot); });
            RunTest("MicHttpsServer_RemotePttArmedAndReconnectSync", delegate() { TestMicHttpsServerRemotePttSync(repoRoot); });
            RunTest("AudioOutputGuard_ReadOnlyCheckDetectsVirtualAndDefault", TestAudioOutputGuardReadOnly);

            Console.WriteLine(string.Format("=== 測試完成：通過 {0} 項，失敗 {1} 項 ===", _passed, _failed));
            return _failed == 0 ? 0 : 1;
        }

        private static void RunTest(string name, Action testBody)
        {
            try
            {
                testBody();
                _passed++;
                Console.WriteLine(string.Format("[PASS] {0}", name));
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine(string.Format("[FAIL] {0}: {1}", name, ex.Message));
                Console.WriteLine(ex.StackTrace);
            }
        }

        private static void AssertTrue(bool condition, string message)
        {
            if (!condition)
            {
                throw new Exception("斷言失敗：" + message);
            }
        }

        private static void AssertEqual<T>(T expected, T actual, string message)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
            {
                throw new Exception(string.Format("斷言失敗：{0}（預期：{1}，實際：{2}）", message, expected, actual));
            }
        }

        private static void TestLocalization()
        {
            CultureInfo prevCulture = Thread.CurrentThread.CurrentCulture;
            CultureInfo prevUiCulture = Thread.CurrentThread.CurrentUICulture;
            try
            {
                CultureInfo enUs = new CultureInfo("en-US");
                Thread.CurrentThread.CurrentCulture = enUs;
                Thread.CurrentThread.CurrentUICulture = enUs;

                // 初始狀態未呼叫任何切換前，即應為 zh-TW
                AssertEqual(Localization.LangZhTw, Localization.CurrentLanguage, "在 en-US 系統文化下初始語言必須為 zh-TW");
                AssertTrue(Localization.IsTraditionalChinese, "IsTraditionalChinese 預設必須為 true");
                AssertEqual("AirMic 隨身麥克風", Localization.Get("AppTitle"), "預設標題必須為繁體中文「AirMic 隨身麥克風」");
                AssertEqual("AirMic", Localization.Get("HeaderTitle"), "預設主標頭應為 AirMic");
                AssertEqual("等待 Android 掃碼連線", Localization.Get("StatusWaiting"), "預設等待文案應為繁體中文");

                // 驗證 ConfigStore 預設語言亦強制為 zh-TW
                AppConfig defaultCfg = ConfigStore.CreateDefault();
                AssertEqual(Localization.LangZhTw, defaultCfg.Language, "ConfigStore 預設語言必須為 zh-TW");

                // 驗證事件觸發與切換至 en-US
                int changeCount = 0;
                Action onChanged = delegate()
                {
                    changeCount++;
                };
                Localization.LanguageChanged += onChanged;
                try
                {
                    Localization.SetLanguage("en-US");
                    AssertEqual(Localization.LangEnUs, Localization.CurrentLanguage, "切換後語言應為 en-US");
                    AssertTrue(!Localization.IsTraditionalChinese, "切換至 en-US 後 IsTraditionalChinese 應為 false");
                    AssertEqual("AirMic", Localization.Get("AppTitle"), "英文模式下標題應為 AirMic");
                    AssertEqual(1, changeCount, "切換至 en-US 應觸發一次 LanguageChanged 事件");

                    // 切換回 zh-TW
                    string toggled = Localization.ToggleLanguage();
                    AssertEqual(Localization.LangZhTw, toggled, "ToggleLanguage 應切回 zh-TW");
                    AssertEqual(Localization.LangZhTw, Localization.CurrentLanguage, "切回後語言應為 zh-TW");
                    AssertEqual("AirMic 隨身麥克風", Localization.Get("AppTitle"), "切回後標題應為繁體中文「AirMic 隨身麥克風」");
                    AssertEqual(2, changeCount, "切回 zh-TW 應再觸發一次 LanguageChanged 事件");

                    // 驗證 ResetToDefault 在 en-US 文化下仍為 zh-TW
                    Localization.SetLanguage("en-US");
                    Localization.ResetToDefault();
                    AssertEqual(Localization.LangZhTw, Localization.CurrentLanguage, "ResetToDefault 必須還原為 zh-TW");
                }
                finally
                {
                    Localization.LanguageChanged -= onChanged;
                }
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = prevCulture;
                Thread.CurrentThread.CurrentUICulture = prevUiCulture;
            }
        }

        private static void TestJitterBuffer()
        {
            JitterBuffer jb = new JitterBuffer();
            AssertEqual(48000, JitterBuffer.SampleRate, "取樣率應為 48000 Hz");
            AssertEqual(1920, JitterBuffer.FrameBytes, "20ms 音框大小應為 1920 位元組");

            // 1. Underrun（空緩衝區）應補零且不阻塞
            byte[] outBuf = new byte[JitterBuffer.FrameBytes];
            for (int i = 0; i < outBuf.Length; i++)
            {
                outBuf[i] = 0x7F;
            }
            int readEmpty = jb.Pull(outBuf, 0, outBuf.Length);
            AssertEqual(0, readEmpty, "空緩衝區 Pull 應回傳 0");
            for (int i = 0; i < outBuf.Length; i++)
            {
                AssertEqual((byte)0, outBuf[i], "Underrun 輸出緩衝區必須全補為 0（靜音）");
            }

            // 2. 預緩衝（60ms = 3 個 20ms 音框）與精確 Push/Pull 驗證
            byte[] frame1 = MakeConstantPcmFrame(1000);
            byte[] frame2 = MakeConstantPcmFrame(2000);
            byte[] frame3 = MakeConstantPcmFrame(3000);

            jb.Push(frame1, 0, frame1.Length);
            jb.Push(frame2, 0, frame2.Length);
            AssertTrue(!jb.IsPrimed, "僅 40ms 時尚未達 60ms 預緩衝門檻");

            int readBeforePrime = jb.Pull(outBuf, 0, outBuf.Length);
            AssertEqual(0, readBeforePrime, "未達預緩衝門檻時 Pull 應補靜音");

            jb.Push(frame3, 0, frame3.Length);
            AssertTrue(jb.IsPrimed, "達 60ms 時應進入已預緩衝狀態");
            AssertEqual(60, jb.BufferedMs, "緩衝長度應為 60ms");

            int r1 = jb.Pull(outBuf, 0, outBuf.Length);
            AssertEqual(JitterBuffer.FrameBytes, r1, "第一次 Pull 應讀滿 1920 bytes");
            AssertEqual((short)1000, ReadInt16Le(outBuf, 0), "第一個音框取樣值應為 1000");
            AssertTrue(jb.CurrentLevel > 0.0f && jb.CurrentLevel <= 1.0f, "有訊號時 CurrentLevel 應大於 0 且不超過 1");

            int r2 = jb.Pull(outBuf, 0, outBuf.Length);
            AssertEqual(JitterBuffer.FrameBytes, r2, "第二次 Pull 應讀滿 1920 bytes");
            AssertEqual((short)2000, ReadInt16Le(outBuf, 0), "第二個音框取樣值應為 2000");

            int r3 = jb.Pull(outBuf, 0, outBuf.Length);
            AssertEqual(JitterBuffer.FrameBytes, r3, "第三次 Pull 應讀滿 1920 bytes");
            AssertEqual((short)3000, ReadInt16Le(outBuf, 0), "第三個音框取樣值應為 3000");

            // 讀空後再次 Pull 應安全 Underrun 補零
            for (int i = 0; i < outBuf.Length; i++)
            {
                outBuf[i] = 0x55;
            }
            int rAfterEmpty = jb.Pull(outBuf, 0, outBuf.Length);
            AssertEqual(0, rAfterEmpty, "讀空後再次 Pull 應回傳 0");
            AssertEqual((short)0, ReadInt16Le(outBuf, 0), "讀空後 Underrun 應補零");

            // 3. Overflow 延遲上限裁切（寫入 20 個 20ms = 400ms 音框，上限 240ms = 12 音框）
            jb.Clear();
            for (short idx = 1; idx <= 20; idx++)
            {
                byte[] tagged = MakeConstantPcmFrame((short)(idx * 100));
                jb.Push(tagged, 0, tagged.Length);
            }
            AssertTrue(jb.BufferedMs <= JitterBuffer.DefaultMaxBufferMs, "溢位後緩衝長度不得超過 240ms 上限");
            AssertEqual(JitterBuffer.DefaultMaxBufferMs, jb.BufferedMs, "溢位後應維持於最大上限 240ms");

            // 最舊的 8 個音框（1..8）應已被丟棄，最先讀出的應為第 9 個音框（900）
            int rOverflow = jb.Pull(outBuf, 0, outBuf.Length);
            AssertEqual(JitterBuffer.FrameBytes, rOverflow, "溢位後 Pull 應正常讀滿一幀");
            AssertEqual((short)900, ReadInt16Le(outBuf, 0), "溢位應丟棄最舊音框並保留最新音框（預期第 9 幀=900）");

            // 4. Gain 與 Int16 飽和截斷（Clipping）
            jb.Clear();
            jb.Gain = 2.0f;
            byte[] hotFrame = new byte[JitterBuffer.FrameBytes];
            for (int s = 0; s < JitterBuffer.FrameBytes / 2; s++)
            {
                short val = (s % 2 == 0) ? (short)25000 : (short)-25000;
                WriteInt16Le(hotFrame, s * 2, val);
            }
            jb.Push(hotFrame, 0, hotFrame.Length);
            jb.Push(hotFrame, 0, hotFrame.Length);
            jb.Push(hotFrame, 0, hotFrame.Length);

            int rGain = jb.Pull(outBuf, 0, outBuf.Length);
            AssertEqual(JitterBuffer.FrameBytes, rGain, "Gain 測試應讀滿一幀");
            AssertEqual(short.MaxValue, ReadInt16Le(outBuf, 0), "正向溢位應截斷於 Int16.MaxValue (32767)");
            AssertEqual(short.MinValue, ReadInt16Le(outBuf, 2), "負向溢位應截斷於 Int16.MinValue (-32768)");
            AssertTrue(jb.CurrentLevel > 0.3f && jb.CurrentLevel <= 1.0f, "大振幅訊號 RMS 等級應明顯上升且不超過 1.0");

            // 5. Gain 縮小驗證（0.5x）
            jb.Gain = 0.5f;
            int rHalf = jb.Pull(outBuf, 0, outBuf.Length);
            AssertEqual(JitterBuffer.FrameBytes, rHalf, "0.5x 增益應讀滿一幀");
            AssertEqual((short)12500, ReadInt16Le(outBuf, 0), "0.5x 增益應將 25000 縮放為 12500");

            // 6. Mute 靜音驗證
            jb.Muted = true;
            AssertEqual(0.0f, jb.CurrentLevel, "設為靜音時 CurrentLevel 應歸零");
            int rMuted = jb.Pull(outBuf, 0, outBuf.Length);
            AssertEqual(JitterBuffer.FrameBytes, rMuted, "靜音時仍應推進緩衝區");
            for (int i = 0; i < outBuf.Length; i++)
            {
                AssertEqual((byte)0, outBuf[i], "靜音時輸出資料必須全為 0");
            }
            AssertEqual(0.0f, jb.CurrentLevel, "靜音 Pull 後 CurrentLevel 仍必須為 0");
        }

        private static void TestJitterBufferMuteUnmuteFadeIn()
        {
            JitterBuffer jb = new JitterBuffer();
            byte[] outBuf = new byte[JitterBuffer.FrameBytes];

            // 1. 靜音期間推入舊音訊（12000）
            jb.Muted = true;
            byte[] staleFrame = MakeConstantPcmFrame(12000);
            jb.Push(staleFrame, 0, staleFrame.Length);
            jb.Push(staleFrame, 0, staleFrame.Length);
            jb.Push(staleFrame, 0, staleFrame.Length);
            AssertTrue(jb.BufferedBytes > 0, "靜音期間緩衝區應有暫存資料");

            // 2. 由靜音切回解除靜音：必須立即清除殘留舊資料，不應播到上一句尾音
            jb.Muted = false;
            AssertEqual(0, jb.BufferedBytes, "解除靜音時必須清空所有殘留舊緩衝資料");
            AssertTrue(!jb.IsPrimed, "解除靜音後應重置預緩衝狀態");

            // 3. 推入新語音段（20000），確認讀出資料為新音訊且開頭具有平滑淡入斜坡（無爆音）
            byte[] freshFrame = MakeConstantPcmFrame(20000);
            jb.Push(freshFrame, 0, freshFrame.Length);
            jb.Push(freshFrame, 0, freshFrame.Length);
            jb.Push(freshFrame, 0, freshFrame.Length);

            int readBytes = jb.Pull(outBuf, 0, outBuf.Length);
            AssertEqual(JitterBuffer.FrameBytes, readBytes, "解除靜音後新語音段應能讀滿一幀");

            short s0 = ReadInt16Le(outBuf, 0);
            short s48 = ReadInt16Le(outBuf, 48 * 2);
            short s96 = ReadInt16Le(outBuf, 96 * 2);
            short s144 = ReadInt16Le(outBuf, 144 * 2);
            short s192 = ReadInt16Le(outBuf, 192 * 2);
            short s500 = ReadInt16Le(outBuf, 500 * 2);

            AssertEqual((short)0, s0, "淡入起點 s[0] 必須為 0 以消除切換爆音");
            AssertTrue(s0 < s48 && s48 < s96 && s96 < s144 && s144 < s192,
                string.Format("淡入斜坡應嚴格單調遞增（s0={0}, s48={1}, s96={2}, s144={3}, s192={4}）", s0, s48, s96, s144, s192));
            AssertTrue(s96 >= 8000 && s96 <= 12000,
                string.Format("4ms 淡入中點 s[96] 應接近 10000，實際：{0}", s96));
            AssertEqual((short)20000, s192, "4ms（192 samples）淡入完成後應達完整新音訊振幅 20000");
            AssertEqual((short)20000, s500, "後續取樣應維持新音訊 20000，無舊音訊殘留");
        }

        private static void TestMicCaptureMonitor()
        {
            // 1. Off 模式一律不觸發
            AssertTrue(!MicCaptureMonitor.ShouldTriggerForProcess(AutoTriggerMode.Off, 1234, "TextInputHost", false),
                "Off 模式不應觸發 TextInputHost");
            AssertTrue(!MicCaptureMonitor.ShouldTriggerForProcess(AutoTriggerMode.Off, 1234, "msedge", false),
                "Off 模式不應觸發 msedge");

            // 2. VoiceTypingOnly 模式：僅放行 Win+H / VoiceAccess / InputApp，阻擋瀏覽器與系統設定
            AssertTrue(MicCaptureMonitor.ShouldTriggerForProcess(AutoTriggerMode.VoiceTypingOnly, 8920, "TextInputHost", false),
                "VoiceTypingOnly 應放行 TextInputHost");
            AssertTrue(MicCaptureMonitor.ShouldTriggerForProcess(AutoTriggerMode.VoiceTypingOnly, 8920, "textinputhost.exe", false),
                "VoiceTypingOnly 應不分大小寫放行 textinputhost.exe");
            AssertTrue(MicCaptureMonitor.ShouldTriggerForProcess(AutoTriggerMode.VoiceTypingOnly, 4321, "VoiceAccess", false),
                "VoiceTypingOnly 應放行 VoiceAccess");
            AssertTrue(MicCaptureMonitor.ShouldTriggerForProcess(AutoTriggerMode.VoiceTypingOnly, 4322, "WindowsInternal.ComposableShell.Experiences.TextInput.InputApp", false),
                "VoiceTypingOnly 應放行 Win10 InputApp");
            AssertTrue(!MicCaptureMonitor.ShouldTriggerForProcess(AutoTriggerMode.VoiceTypingOnly, 5555, "chrome", false),
                "VoiceTypingOnly 必須阻擋 chrome");
            AssertTrue(!MicCaptureMonitor.ShouldTriggerForProcess(AutoTriggerMode.VoiceTypingOnly, 5556, "SystemSettings", false),
                "VoiceTypingOnly 必須阻擋 SystemSettings");
            AssertTrue(!MicCaptureMonitor.ShouldTriggerForProcess(AutoTriggerMode.VoiceTypingOnly, 0, "TextInputHost", false),
                "VoiceTypingOnly 必須阻擋 pid=0");
            AssertTrue(!MicCaptureMonitor.ShouldTriggerForProcess(AutoTriggerMode.VoiceTypingOnly, 8920, "TextInputHost", true),
                "VoiceTypingOnly 必須阻擋系統音效工作階段");

            // 3. AnyCaptureApp 模式：放行一般程式，排除系統設定/系統音效/本程式
            AssertTrue(MicCaptureMonitor.ShouldTriggerForProcess(AutoTriggerMode.AnyCaptureApp, 2001, "msedge", false),
                "AnyCaptureApp 應放行 msedge");
            AssertTrue(MicCaptureMonitor.ShouldTriggerForProcess(AutoTriggerMode.AnyCaptureApp, 2002, "Discord", false),
                "AnyCaptureApp 應放行 Discord");
            AssertTrue(!MicCaptureMonitor.ShouldTriggerForProcess(AutoTriggerMode.AnyCaptureApp, 0, "Idle", false),
                "AnyCaptureApp 必須排除 pid=0");
            AssertTrue(!MicCaptureMonitor.ShouldTriggerForProcess(AutoTriggerMode.AnyCaptureApp, 2003, "msedge", true),
                "AnyCaptureApp 必須排除 isSystemSounds=true");
            AssertTrue(!MicCaptureMonitor.ShouldTriggerForProcess(AutoTriggerMode.AnyCaptureApp, 2004, "SystemSettings", false),
                "AnyCaptureApp 必須排除 SystemSettings");
            AssertTrue(!MicCaptureMonitor.ShouldTriggerForProcess(AutoTriggerMode.AnyCaptureApp, 2005, "rundll32", false),
                "AnyCaptureApp 必須排除 rundll32");
            AssertTrue(!MicCaptureMonitor.ShouldTriggerForProcess(AutoTriggerMode.AnyCaptureApp, 2006, "mmc", false),
                "AnyCaptureApp 必須排除 mmc");
            AssertTrue(!MicCaptureMonitor.ShouldTriggerForProcess(AutoTriggerMode.AnyCaptureApp, 2007, "AirMic", false),
                "AnyCaptureApp 必須排除 AirMic");
            AssertTrue(!MicCaptureMonitor.ShouldTriggerForProcess(AutoTriggerMode.AnyCaptureApp, 2007, "AirMic.exe", false),
                "AnyCaptureApp 必須排除 AirMic.exe");
            AssertTrue(!MicCaptureMonitor.ShouldTriggerForProcess(AutoTriggerMode.AnyCaptureApp, 2007, "PortableMic", false),
                "AnyCaptureApp 必須相容排除舊名 PortableMic");
            AssertTrue(!MicCaptureMonitor.ShouldTriggerForProcess(AutoTriggerMode.AnyCaptureApp, 2008, "audiodg", false),
                "AnyCaptureApp 必須排除 audiodg");

            // 4. 本機唯讀掛載驗證（不更動任何系統預設音訊設定）
            AudioOutputGuard guard = new AudioOutputGuard();
            GuardStatus before = guard.CheckStatus(string.Empty);

            using (MicCaptureMonitor monitor = new MicCaptureMonitor())
            {
                monitor.Mode = AutoTriggerMode.VoiceTypingOnly;
                monitor.Start();
                AssertTrue(monitor.IsRunning, "MicCaptureMonitor 啟動後 IsRunning 應為 true");

                int waited = 0;
                while (!monitor.CaptureDeviceReady && waited < 1500)
                {
                    Thread.Sleep(50);
                    waited += 50;
                }

                AssertTrue(monitor.CaptureDeviceReady, "應能唯讀掛載本機 CABLE Output 並回報 CaptureDeviceReady=true");
                Console.WriteLine(string.Format("  [MicCaptureMonitor] CaptureDeviceReady={0}，IsCaptureActive={1}",
                    monitor.CaptureDeviceReady,
                    monitor.IsCaptureActive));
                monitor.Stop();
            }

            GuardStatus after = guard.CheckStatus(string.Empty);
            AssertEqual(before.CurrentDefaultId, after.CurrentDefaultId, "MicCaptureMonitor 不得更動系統預設播放裝置");
        }

        private static void TestQrCodeGenerator()
        {
            const string testUrl = "https://192.168.1.100:8443";
            using (Bitmap bmp = QrCodeGenerator.GenerateBitmap(testUrl, 220))
            {
                AssertTrue(bmp != null, "產生的 QR Code Bitmap 不得為 null");
                AssertEqual(bmp.Width, bmp.Height, "QR Code Bitmap 必須為正方形");
                AssertTrue(bmp.Width >= 100, "QR Code 寬度應大於等於 100px");

                // 確認四周白邊（Quiet Zone）為白色
                Color corner = bmp.GetPixel(0, 0);
                AssertTrue(corner.R > 240 && corner.G > 240 && corner.B > 240, "QR Code 角落應為白色靜默區");

                int darkPixels = 0;
                int lightPixels = 0;
                for (int y = 0; y < bmp.Height; y++)
                {
                    for (int x = 0; x < bmp.Width; x++)
                    {
                        Color c = bmp.GetPixel(x, y);
                        if (c.R < 80 && c.G < 80 && c.B < 80)
                        {
                            darkPixels++;
                        }
                        else if (c.R > 200 && c.G > 200 && c.B > 200)
                        {
                            lightPixels++;
                        }
                    }
                }

                int total = bmp.Width * bmp.Height;
                double darkRatio = (double)darkPixels / total;
                AssertTrue(darkPixels > 0 && lightPixels > 0, "QR Code 必須同時包含深色模組與淺色背景");
                AssertTrue(darkRatio > 0.10 && darkRatio < 0.70,
                    string.Format("QR Code 深色像素比例異常：{0:P1}", darkRatio));
            }
        }

        private static void TestMicHttpsServerEndToEnd(string repoRoot)
        {
            AssertEqual("airmic", CertHelper.DefaultCertPassword, "CertHelper 預設密碼應為 airmic");

            string webRoot = Path.Combine(repoRoot, "mobile-web");
            AssertTrue(Directory.Exists(webRoot), "找不到 mobile-web 目錄：" + webRoot);

            string tempDir = Path.Combine(Path.GetTempPath(), "airmic-e2e-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            string certPath = Path.Combine(tempDir, "airmic-test.pfx");

            using (MicHttpsServer server = new MicHttpsServer())
            {
                byte[] receivedPcm = null;
                ManualResetEvent pcmSignal = new ManualResetEvent(false);

                server.PcmFrameReceived += delegate(byte[] data, int offset, int count)
                {
                    if (receivedPcm == null && count > 0)
                    {
                        receivedPcm = new byte[count];
                        Buffer.BlockCopy(data, offset, receivedPcm, 0, count);
                        pcmSignal.Set();
                    }
                };

                try
                {
                    server.Start(18443, webRoot, certPath);
                    AssertTrue(server.IsRunning, "MicHttpsServer 啟動後 IsRunning 應為 true");
                    AssertTrue(server.Port >= 18443 && server.Port <= 18448, "監聽連接埠應落在預期區間");

                    // 步驟 1：驗證 GET / 回傳繁體中文 index.html
                    using (TcpClient httpClient = new TcpClient("127.0.0.1", server.Port))
                    {
                        httpClient.ReceiveTimeout = 5000;
                        httpClient.SendTimeout = 5000;
                        using (SslStream ssl = new SslStream(httpClient.GetStream(), false, AcceptAnyCertificate))
                        {
                            ssl.AuthenticateAsClient("localhost", null, SslProtocols.Tls12 | SslProtocols.Tls11 | SslProtocols.Tls, false);
                            string req = "GET / HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n";
                            byte[] reqBytes = Encoding.ASCII.GetBytes(req);
                            ssl.Write(reqBytes, 0, reqBytes.Length);
                            ssl.Flush();

                            string httpResponse = ReadAllUtf8(ssl);
                            AssertTrue(httpResponse.StartsWith("HTTP/1.1 200", StringComparison.Ordinal),
                                "GET / 必須回傳 HTTP/1.1 200 OK");
                            AssertTrue(httpResponse.IndexOf("AirMic 隨身麥克風", StringComparison.Ordinal) >= 0,
                                "GET / 回應內容必須包含繁體中文「AirMic 隨身麥克風」");
                            AssertTrue(httpResponse.IndexOf("zh-Hant", StringComparison.Ordinal) >= 0,
                                "GET / 回應 HTML 應標示繁體中文 zh-Hant");
                        }
                    }

                    // 步驟 2：透過 TcpClient + SslStream 進行 RFC 6455 WebSocket 握手與收發驗證
                    using (TcpClient wsClient = new TcpClient("127.0.0.1", server.Port))
                    {
                        wsClient.ReceiveTimeout = 5000;
                        wsClient.SendTimeout = 5000;
                        using (SslStream ssl = new SslStream(wsClient.GetStream(), false, AcceptAnyCertificate))
                        {
                            ssl.AuthenticateAsClient("localhost", null, SslProtocols.Tls12 | SslProtocols.Tls11 | SslProtocols.Tls, false);

                            string wsKey = Convert.ToBase64String(Encoding.ASCII.GetBytes("AirMicTestKey001"));
                            string upgradeReq =
                                "GET /ws HTTP/1.1\r\n" +
                                "Host: localhost:" + server.Port + "\r\n" +
                                "Upgrade: websocket\r\n" +
                                "Connection: Upgrade\r\n" +
                                "Sec-WebSocket-Key: " + wsKey + "\r\n" +
                                "Sec-WebSocket-Version: 13\r\n\r\n";
                            byte[] upgradeBytes = Encoding.ASCII.GetBytes(upgradeReq);
                            ssl.Write(upgradeBytes, 0, upgradeBytes.Length);
                            ssl.Flush();

                            string headers = ReadHttpHeaders(ssl);
                            AssertTrue(headers.StartsWith("HTTP/1.1 101", StringComparison.Ordinal),
                                "WebSocket 升級必須回傳 101 Switching Protocols，實際：" + headers);

                            string expectedAccept = ComputeWebSocketAccept(wsKey);
                            AssertTrue(headers.IndexOf(expectedAccept, StringComparison.Ordinal) >= 0,
                                "Sec-WebSocket-Accept 雜湊值不符合 RFC 6455 規範");

                            // 2a. 測試 JSON 文字 ping -> pong（若連線初始先收到 status 幀則略過並繼續讀取）
                            string pingJson = "{\"type\":\"ping\",\"ts\":987654}";
                            SendMaskedWsFrame(ssl, 0x1, Encoding.UTF8.GetBytes(pingJson));

                            string replyText = null;
                            for (int attempt = 0; attempt < 5; attempt++)
                            {
                                byte replyOpcode;
                                byte[] replyPayload = ReadServerWsFrame(ssl, out replyOpcode);
                                AssertEqual((byte)0x1, replyOpcode, "預期收到文字幀回應 (opcode 0x1)");
                                string text = Encoding.UTF8.GetString(replyPayload);
                                if (text.IndexOf("\"type\":\"status\"", StringComparison.Ordinal) >= 0)
                                {
                                    continue;
                                }
                                replyText = text;
                                break;
                            }
                            AssertTrue(replyText != null &&
                                       replyText.IndexOf("\"pong\"", StringComparison.Ordinal) >= 0 &&
                                       replyText.IndexOf("987654", StringComparison.Ordinal) >= 0,
                                "JSON ping 必須回傳包含 pong 與對應 ts 的回應，實際：" + (replyText ?? "<null>"));

                            // 2b. 測試 RFC 6455 控制幀 ping (0x9) -> pong (0xA)
                            byte[] ctrlPayload = Encoding.ASCII.GetBytes("hi-ping");
                            SendMaskedWsFrame(ssl, 0x9, ctrlPayload);
                            byte pongOpcode;
                            byte[] pongPayload = ReadServerWsFrame(ssl, out pongOpcode);
                            AssertEqual((byte)0xA, pongOpcode, "控制幀 Ping (0x9) 必須收到 Pong (0xA)");
                            AssertBytesEqual(ctrlPayload, pongPayload, "Pong 載荷必須與 Ping 一致");

                            // 2c. 產生 440Hz 正弦波 20ms (960 samples = 1920 bytes) Int16 LE PCM 並以遮罩二進位幀傳送
                            byte[] sineFrame = MakeSineWave440HzPcmFrame(960);
                            SendMaskedWsFrame(ssl, 0x2, sineFrame);

                            bool signaled = pcmSignal.WaitOne(3000);
                            AssertTrue(signaled, "伺服器在 3 秒內未觸發 PcmFrameReceived 事件");
                            AssertBytesEqual(sineFrame, receivedPcm, "伺服器收到的 440Hz PCM 二進位位元組必須與發送端完全一致");

                            // 傳送正常關閉幀
                            SendMaskedWsFrame(ssl, 0x8, new byte[0]);
                        }
                    }
                }
                finally
                {
                    server.Stop();
                    pcmSignal.Dispose();
                    try
                    {
                        if (Directory.Exists(tempDir))
                        {
                            Directory.Delete(tempDir, true);
                        }
                    }
                    catch
                    {
                    }
                }
            }
        }

        private static void TestMicHttpsServerPwaAndSecurity(string repoRoot)
        {
            string webRoot = Path.Combine(repoRoot, "mobile-web");
            AssertTrue(Directory.Exists(webRoot), "找不到 mobile-web 目錄：" + webRoot);

            string tempDir = Path.Combine(Path.GetTempPath(), "airmic-pwa-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            string certPath = Path.Combine(tempDir, "airmic-pwa.pfx");

            using (MicHttpsServer server = new MicHttpsServer())
            {
                try
                {
                    server.Start(18453, webRoot, certPath);
                    AssertTrue(server.IsRunning, "MicHttpsServer 啟動後 IsRunning 應為 true");

                    // 1. /manifest.json -> 200 OK + application/manifest+json
                    string manifestHeaders;
                    byte[] manifestBody = SendHttpsGet(server.Port, "/manifest.json", out manifestHeaders);
                    AssertTrue(manifestHeaders.StartsWith("HTTP/1.1 200", StringComparison.Ordinal),
                        "GET /manifest.json 必須回傳 200 OK，實際：" + FirstLine(manifestHeaders));
                    AssertTrue(manifestHeaders.IndexOf("application/manifest+json", StringComparison.OrdinalIgnoreCase) >= 0,
                        "GET /manifest.json Content-Type 必須為 application/manifest+json，實際：" + manifestHeaders);
                    string manifestText = Encoding.UTF8.GetString(manifestBody);
                    AssertTrue(manifestText.IndexOf("AirMic 隨身麥克風", StringComparison.Ordinal) >= 0,
                        "manifest.json 必須包含繁體中文名稱「AirMic 隨身麥克風」");
                    AssertTrue(manifestText.IndexOf("\"short_name\"", StringComparison.Ordinal) >= 0 &&
                               manifestText.IndexOf("AirMic", StringComparison.Ordinal) >= 0,
                        "manifest.json 必須包含 short_name AirMic");
                    AssertTrue(manifestText.IndexOf("standalone", StringComparison.OrdinalIgnoreCase) >= 0,
                        "manifest.json 必須設定 display: standalone");
                    AssertTrue(manifestText.IndexOf("\"id\"", StringComparison.Ordinal) >= 0 &&
                               (manifestText.IndexOf("\"id\": \"/\"", StringComparison.Ordinal) >= 0 ||
                                manifestText.IndexOf("\"id\":\"/\"", StringComparison.Ordinal) >= 0),
                        "manifest.json 必須包含 \"id\": \"/\"");
                    int pngIdx = manifestText.IndexOf("icon-192.png", StringComparison.OrdinalIgnoreCase);
                    int svgIdx = manifestText.IndexOf("icon.svg", StringComparison.OrdinalIgnoreCase);
                    AssertTrue(pngIdx >= 0 && svgIdx >= 0 && pngIdx < svgIdx,
                        "manifest.json 中 PNG 圖示（icon-192.png）必須排在 SVG（icon.svg）之前");

                    // 2. /icons/icon-192.png -> 200 OK + image/png + PNG magic bytes
                    string pngHeaders;
                    byte[] pngBody = SendHttpsGet(server.Port, "/icons/icon-192.png", out pngHeaders);
                    AssertTrue(pngHeaders.StartsWith("HTTP/1.1 200", StringComparison.Ordinal),
                        "GET /icons/icon-192.png 必須回傳 200 OK，實際：" + FirstLine(pngHeaders));
                    AssertTrue(pngHeaders.IndexOf("image/png", StringComparison.OrdinalIgnoreCase) >= 0,
                        "GET /icons/icon-192.png Content-Type 必須為 image/png，實際：" + pngHeaders);
                    AssertTrue(pngBody != null && pngBody.Length > 1000 &&
                               pngBody[0] == 0x89 && pngBody[1] == 0x50 && pngBody[2] == 0x4E && pngBody[3] == 0x47,
                        "GET /icons/icon-192.png 必須回傳有效 PNG 二進位檔");

                    // 3. /icons/icon.svg -> 200 OK + image/svg+xml
                    string svgHeaders;
                    byte[] svgBody = SendHttpsGet(server.Port, "/icons/icon.svg", out svgHeaders);
                    AssertTrue(svgHeaders.StartsWith("HTTP/1.1 200", StringComparison.Ordinal),
                        "GET /icons/icon.svg 必須回傳 200 OK，實際：" + FirstLine(svgHeaders));
                    AssertTrue(svgHeaders.IndexOf("image/svg+xml", StringComparison.OrdinalIgnoreCase) >= 0,
                        "GET /icons/icon.svg Content-Type 必須為 image/svg+xml，實際：" + svgHeaders);
                    string svgText = Encoding.UTF8.GetString(svgBody);
                    AssertTrue(svgText.IndexOf("<svg", StringComparison.OrdinalIgnoreCase) >= 0,
                        "GET /icons/icon.svg 必須包含有效 <svg> 內容");

                    // 4. /sw.js -> 200 OK + application/javascript
                    string swHeaders;
                    byte[] swBody = SendHttpsGet(server.Port, "/sw.js", out swHeaders);
                    AssertTrue(swHeaders.StartsWith("HTTP/1.1 200", StringComparison.Ordinal),
                        "GET /sw.js 必須回傳 200 OK，實際：" + FirstLine(swHeaders));
                    AssertTrue(swHeaders.IndexOf("javascript", StringComparison.OrdinalIgnoreCase) >= 0,
                        "GET /sw.js Content-Type 必須包含 javascript，實際：" + swHeaders);
                    AssertTrue(swBody != null && swBody.Length > 50, "GET /sw.js 內容不得為空");

                    // 5. 路徑遍歷防禦（必須回傳 403 或 404，絕不可回傳 200）
                    string[] traversalPaths = new string[]
                    {
                        "/../README.md",
                        "/%2e%2e/README.md",
                        "/icons/../../README.md"
                    };
                    for (int i = 0; i < traversalPaths.Length; i++)
                    {
                        string travHeaders;
                        SendHttpsGet(server.Port, traversalPaths[i], out travHeaders);
                        bool blocked = travHeaders.StartsWith("HTTP/1.1 403", StringComparison.Ordinal) ||
                                       travHeaders.StartsWith("HTTP/1.1 404", StringComparison.Ordinal);
                        AssertTrue(blocked,
                            string.Format("路徑遍歷 {0} 必須被阻擋回傳 403/404，實際：{1}", traversalPaths[i], FirstLine(travHeaders)));
                    }
                }
                finally
                {
                    server.Stop();
                    try
                    {
                        if (Directory.Exists(tempDir))
                        {
                            Directory.Delete(tempDir, true);
                        }
                    }
                    catch
                    {
                    }
                }
            }
        }

        private static void TestMicHttpsServerRemotePttSync(string repoRoot)
        {
            string webRoot = Path.Combine(repoRoot, "mobile-web");
            string tempDir = Path.Combine(Path.GetTempPath(), "airmic-rptt-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            string certPath = Path.Combine(tempDir, "airmic-rptt.pfx");

            using (MicHttpsServer server = new MicHttpsServer())
            {
                object statusLock = new object();
                ClientStatusInfo lastStatus = new ClientStatusInfo();
                ManualResetEvent armedSignal = new ManualResetEvent(false);
                ManualResetEvent disconnectSignal = new ManualResetEvent(false);

                server.ClientStatusChanged += delegate(ClientStatusInfo info)
                {
                    if (info == null)
                    {
                        return;
                    }
                    lock (statusLock)
                    {
                        lastStatus = info;
                    }
                    if (info.IsConnected && info.ClientArmed)
                    {
                        armedSignal.Set();
                    }
                    if (!info.IsConnected)
                    {
                        disconnectSignal.Set();
                    }
                };

                try
                {
                    server.Start(18463, webRoot, certPath);
                    AssertTrue(server.IsRunning, "MicHttpsServer 啟動後 IsRunning 應為 true");

                    // 連線 1：驗證 armed 狀態回報與 SendRemotePtt(true, "Win+H")
                    using (TcpClient ws1 = new TcpClient("127.0.0.1", server.Port))
                    {
                        ws1.ReceiveTimeout = 5000;
                        ws1.SendTimeout = 5000;
                        using (SslStream ssl1 = OpenTestWebSocket(ws1, server.Port))
                        {
                            SendMaskedWsFrame(ssl1, 0x1, Encoding.UTF8.GetBytes("{\"type\":\"hello\",\"device\":\"Pixel-QA\",\"armed\":false}"));
                            SendMaskedWsFrame(ssl1, 0x1, Encoding.UTF8.GetBytes("{\"type\":\"armed\",\"armed\":true}"));

                            AssertTrue(armedSignal.WaitOne(3000), "伺服器未在 3 秒內更新 ClientStatusInfo.ClientArmed=true");

                            server.SendRemotePtt(true, "Win+H");
                            string rpttFrame = ReadNextWsTextMatching(ssl1, "\"remote_ptt\"", 6);
                            AssertTrue(rpttFrame != null &&
                                       rpttFrame.IndexOf("\"active\":true", StringComparison.Ordinal) >= 0 &&
                                       rpttFrame.IndexOf("Win+H", StringComparison.Ordinal) >= 0,
                                "SendRemotePtt(true, \"Win+H\") 應下發 active:true 與 Win+H，實際：" + (rpttFrame ?? "<null>"));

                            lock (statusLock)
                            {
                                AssertTrue(lastStatus.ClientArmed, "ClientStatusInfo.ClientArmed 應為 true");
                                AssertTrue(lastStatus.RemotePttActive, "ClientStatusInfo.RemotePttActive 應為 true");
                            }

                            disconnectSignal.Reset();
                            SendMaskedWsFrame(ssl1, 0x8, new byte[0]);
                        }
                    }

                    AssertTrue(disconnectSignal.WaitOne(3000), "斷線後應觸發 ClientStatusChanged");
                    lock (statusLock)
                    {
                        AssertTrue(!lastStatus.IsConnected, "斷線後 IsConnected 應為 false");
                        AssertTrue(!lastStatus.ClientArmed, "斷線後 ClientArmed 應重置為 false");
                        AssertTrue(!lastStatus.RemotePttActive, "斷線後 RemotePttActive 應重置為 false");
                    }

                    // 連線 2：在伺服器仍維持 _remotePttActive=true 時重連，應自動補發 remote_ptt 同步
                    using (TcpClient ws2 = new TcpClient("127.0.0.1", server.Port))
                    {
                        ws2.ReceiveTimeout = 5000;
                        ws2.SendTimeout = 5000;
                        using (SslStream ssl2 = OpenTestWebSocket(ws2, server.Port))
                        {
                            SendMaskedWsFrame(ssl2, 0x1, Encoding.UTF8.GetBytes("{\"type\":\"hello\",\"device\":\"Pixel-QA\",\"armed\":true}"));

                            string replayFrame = ReadNextWsTextMatching(ssl2, "\"remote_ptt\"", 6);
                            AssertTrue(replayFrame != null &&
                                       replayFrame.IndexOf("\"active\":true", StringComparison.Ordinal) >= 0 &&
                                       replayFrame.IndexOf("Win+H", StringComparison.Ordinal) >= 0,
                                "手機重連後應自動補發目前 remote_ptt active:true 狀態，實際：" + (replayFrame ?? "<null>"));

                            server.SendRemotePtt(false, "Win+H");
                            string stopFrame = ReadNextWsTextMatching(ssl2, "\"remote_ptt\"", 6);
                            AssertTrue(stopFrame != null &&
                                       stopFrame.IndexOf("\"active\":false", StringComparison.Ordinal) >= 0,
                                "SendRemotePtt(false, \"Win+H\") 應下發 active:false，實際：" + (stopFrame ?? "<null>"));

                            SendMaskedWsFrame(ssl2, 0x8, new byte[0]);
                        }
                    }
                }
                finally
                {
                    server.Stop();
                    armedSignal.Dispose();
                    disconnectSignal.Dispose();
                    try
                    {
                        if (Directory.Exists(tempDir))
                        {
                            Directory.Delete(tempDir, true);
                        }
                    }
                    catch
                    {
                    }
                }
            }
        }

        private static SslStream OpenTestWebSocket(TcpClient client, int port)
        {
            SslStream ssl = new SslStream(client.GetStream(), false, AcceptAnyCertificate);
            ssl.AuthenticateAsClient("localhost", null, SslProtocols.Tls12 | SslProtocols.Tls11 | SslProtocols.Tls, false);
            string wsKey = Convert.ToBase64String(Encoding.ASCII.GetBytes("AirMicRpttKey001"));
            string upgradeReq =
                "GET /ws HTTP/1.1\r\n" +
                "Host: localhost:" + port + "\r\n" +
                "Upgrade: websocket\r\n" +
                "Connection: Upgrade\r\n" +
                "Sec-WebSocket-Key: " + wsKey + "\r\n" +
                "Sec-WebSocket-Version: 13\r\n\r\n";
            byte[] upgradeBytes = Encoding.ASCII.GetBytes(upgradeReq);
            ssl.Write(upgradeBytes, 0, upgradeBytes.Length);
            ssl.Flush();
            string headers = ReadHttpHeaders(ssl);
            AssertTrue(headers.StartsWith("HTTP/1.1 101", StringComparison.Ordinal),
                "WebSocket 升級必須回傳 101 Switching Protocols，實際：" + FirstLine(headers));
            return ssl;
        }

        private static string ReadNextWsTextMatching(Stream stream, string expectedSubstring, int maxFrames)
        {
            for (int i = 0; i < maxFrames; i++)
            {
                byte opcode;
                byte[] payload = ReadServerWsFrame(stream, out opcode);
                if (opcode == 0x1)
                {
                    string text = Encoding.UTF8.GetString(payload);
                    if (text.IndexOf(expectedSubstring, StringComparison.Ordinal) >= 0)
                    {
                        return text;
                    }
                }
            }
            return null;
        }

        private static byte[] SendHttpsGet(int port, string requestPath, out string headers)
        {
            using (TcpClient client = new TcpClient("127.0.0.1", port))
            {
                client.ReceiveTimeout = 5000;
                client.SendTimeout = 5000;
                using (SslStream ssl = new SslStream(client.GetStream(), false, AcceptAnyCertificate))
                {
                    ssl.AuthenticateAsClient("localhost", null, SslProtocols.Tls12 | SslProtocols.Tls11 | SslProtocols.Tls, false);
                    string req = "GET " + requestPath + " HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n";
                    byte[] reqBytes = Encoding.ASCII.GetBytes(req);
                    ssl.Write(reqBytes, 0, reqBytes.Length);
                    ssl.Flush();

                    headers = ReadHttpHeaders(ssl);
                    using (MemoryStream ms = new MemoryStream())
                    {
                        byte[] buf = new byte[4096];
                        while (true)
                        {
                            int n = ssl.Read(buf, 0, buf.Length);
                            if (n <= 0)
                            {
                                break;
                            }
                            ms.Write(buf, 0, n);
                        }
                        return ms.ToArray();
                    }
                }
            }
        }

        private static string FirstLine(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }
            int idx = text.IndexOf('\r');
            if (idx < 0)
            {
                idx = text.IndexOf('\n');
            }
            return idx >= 0 ? text.Substring(0, idx) : text;
        }

        private static void TestAudioOutputGuardReadOnly()
        {
            AudioOutputGuard guard = new AudioOutputGuard();

            // 唯讀檢查（嚴禁呼叫 RestorePhysicalDefaultOutput）
            GuardStatus before = guard.CheckStatus(string.Empty);
            AssertTrue(before != null, "CheckStatus 不得回傳 null");
            AssertTrue(!string.IsNullOrEmpty(before.CurrentDefaultId), "應能回報目前 Windows 預設播放裝置 ID");
            AssertTrue(!string.IsNullOrEmpty(before.CurrentDefaultName), "應能回報目前 Windows 預設播放裝置名稱");
            AssertTrue(before.HasVirtualMicDriver, "應偵測到本機已安裝之 VB-Audio Virtual Cable 驅動");
            AssertTrue(
                !string.IsNullOrEmpty(before.VirtualTargetName) &&
                (before.VirtualTargetName.IndexOf("VB-Audio", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 before.VirtualTargetName.IndexOf("CABLE", StringComparison.OrdinalIgnoreCase) >= 0),
                "VirtualTargetName 應包含 VB-Audio 或 CABLE，實際：" + before.VirtualTargetName);

            List<AudioDeviceInfo> physicalDevices = guard.ListPhysicalPlaybackDevices();
            AssertTrue(physicalDevices != null && physicalDevices.Count > 0, "應至少列出一個作用中的實體播放裝置");
            for (int i = 0; i < physicalDevices.Count; i++)
            {
                AssertTrue(!physicalDevices[i].IsVirtual, "ListPhysicalPlaybackDevices 不得包含虛擬裝置：" + physicalDevices[i].Name);
            }

            // 再次檢查確認系統預設播放裝置完全未被改動
            GuardStatus after = guard.CheckStatus(string.Empty);
            AssertEqual(before.CurrentDefaultId, after.CurrentDefaultId, "唯讀檢查後系統預設播放裝置 ID 不得改變");
            AssertEqual(before.CurrentDefaultName, after.CurrentDefaultName, "唯讀檢查後系統預設播放裝置名稱不得改變");

            Console.WriteLine(string.Format("  [AudioOutputGuard] 目前預設播放：{0}（IsSafe={1}），虛擬驅動：{2}，實體裝置數：{3}",
                before.CurrentDefaultName,
                before.IsSafe,
                before.VirtualTargetName,
                physicalDevices.Count));
        }

        private static byte[] MakeConstantPcmFrame(short sampleValue)
        {
            byte[] buf = new byte[JitterBuffer.FrameBytes];
            int samples = buf.Length / 2;
            for (int i = 0; i < samples; i++)
            {
                WriteInt16Le(buf, i * 2, sampleValue);
            }
            return buf;
        }

        private static byte[] MakeSineWave440HzPcmFrame(int sampleCount)
        {
            byte[] buf = new byte[sampleCount * 2];
            double freq = 440.0;
            double sampleRate = 48000.0;
            for (int i = 0; i < sampleCount; i++)
            {
                double t = i / sampleRate;
                short val = (short)Math.Round(Math.Sin(2.0 * Math.PI * freq * t) * 16000.0);
                WriteInt16Le(buf, i * 2, val);
            }
            return buf;
        }

        private static void WriteInt16Le(byte[] buf, int offset, short val)
        {
            buf[offset] = (byte)(val & 0xFF);
            buf[offset + 1] = (byte)((val >> 8) & 0xFF);
        }

        private static short ReadInt16Le(byte[] buf, int offset)
        {
            return (short)(buf[offset] | (buf[offset + 1] << 8));
        }

        private static void AssertBytesEqual(byte[] expected, byte[] actual, string message)
        {
            AssertTrue(actual != null, message + "（實際為 null）");
            AssertEqual(expected.Length, actual.Length, message + "（長度不符）");
            for (int i = 0; i < expected.Length; i++)
            {
                if (expected[i] != actual[i])
                {
                    throw new Exception(string.Format("斷言失敗：{0}（第 {1} 位元組不符：預期 0x{2:X2}，實際 0x{3:X2}）",
                        message, i, expected[i], actual[i]));
                }
            }
        }

        private static bool AcceptAnyCertificate(object sender, X509Certificate certificate, X509Chain chain, SslPolicyErrors sslPolicyErrors)
        {
            return true;
        }

        private static string ReadAllUtf8(Stream stream)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                byte[] buffer = new byte[4096];
                while (true)
                {
                    int read = stream.Read(buffer, 0, buffer.Length);
                    if (read <= 0)
                    {
                        break;
                    }
                    ms.Write(buffer, 0, read);
                }
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        private static string ReadHttpHeaders(Stream stream)
        {
            List<byte> bytes = new List<byte>();
            while (bytes.Count < 16384)
            {
                int b = stream.ReadByte();
                if (b < 0)
                {
                    break;
                }
                bytes.Add((byte)b);
                int n = bytes.Count;
                if (n >= 4 &&
                    bytes[n - 4] == (byte)'\r' &&
                    bytes[n - 3] == (byte)'\n' &&
                    bytes[n - 2] == (byte)'\r' &&
                    bytes[n - 1] == (byte)'\n')
                {
                    break;
                }
            }
            return Encoding.ASCII.GetString(bytes.ToArray());
        }

        private static string ComputeWebSocketAccept(string key)
        {
            using (SHA1 sha1 = SHA1.Create())
            {
                byte[] hash = sha1.ComputeHash(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11"));
                return Convert.ToBase64String(hash);
            }
        }

        private static void SendMaskedWsFrame(Stream stream, byte opcode, byte[] payload)
        {
            byte[] mask = new byte[] { 0x37, 0xFA, 0x21, 0x3D };
            int len = payload != null ? payload.Length : 0;

            using (MemoryStream ms = new MemoryStream())
            {
                ms.WriteByte((byte)(0x80 | (opcode & 0x0F)));
                if (len < 126)
                {
                    ms.WriteByte((byte)(0x80 | len));
                }
                else if (len <= 65535)
                {
                    ms.WriteByte((byte)(0x80 | 126));
                    ms.WriteByte((byte)((len >> 8) & 0xFF));
                    ms.WriteByte((byte)(len & 0xFF));
                }
                else
                {
                    ms.WriteByte((byte)(0x80 | 127));
                    ulong ulen = (ulong)len;
                    for (int shift = 56; shift >= 0; shift -= 8)
                    {
                        ms.WriteByte((byte)((ulen >> shift) & 0xFF));
                    }
                }

                ms.Write(mask, 0, 4);
                for (int i = 0; i < len; i++)
                {
                    ms.WriteByte((byte)(payload[i] ^ mask[i & 3]));
                }

                byte[] frame = ms.ToArray();
                stream.Write(frame, 0, frame.Length);
                stream.Flush();
            }
        }

        private static byte[] ReadServerWsFrame(Stream stream, out byte opcode)
        {
            byte[] header = ReadExact(stream, 2);
            opcode = (byte)(header[0] & 0x0F);
            bool masked = (header[1] & 0x80) != 0;
            long payloadLen = header[1] & 0x7F;

            if (payloadLen == 126)
            {
                byte[] ext = ReadExact(stream, 2);
                payloadLen = (ext[0] << 8) | ext[1];
            }
            else if (payloadLen == 127)
            {
                byte[] ext = ReadExact(stream, 8);
                payloadLen = 0;
                for (int i = 0; i < 8; i++)
                {
                    payloadLen = (payloadLen << 8) | ext[i];
                }
            }

            byte[] maskKey = masked ? ReadExact(stream, 4) : null;
            byte[] data = payloadLen > 0 ? ReadExact(stream, (int)payloadLen) : new byte[0];
            if (masked && maskKey != null)
            {
                for (int i = 0; i < data.Length; i++)
                {
                    data[i] = (byte)(data[i] ^ maskKey[i & 3]);
                }
            }
            return data;
        }

        private static byte[] ReadExact(Stream stream, int count)
        {
            byte[] buffer = new byte[count];
            int offset = 0;
            while (offset < count)
            {
                int read = stream.Read(buffer, offset, count - offset);
                if (read <= 0)
                {
                    throw new EndOfStreamException("讀取 WebSocket 串流時意外中斷。");
                }
                offset += read;
            }
            return buffer;
        }

        private static string FindRepoRoot()
        {
            string[] candidates = new string[]
            {
                Environment.CurrentDirectory,
                AppDomain.CurrentDomain.BaseDirectory,
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ".."),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..")
            };

            for (int i = 0; i < candidates.Length; i++)
            {
                try
                {
                    string full = Path.GetFullPath(candidates[i]);
                    if (Directory.Exists(Path.Combine(full, "mobile-web")) &&
                        Directory.Exists(Path.Combine(full, "src")))
                    {
                        return full;
                    }
                }
                catch
                {
                }
            }

            return Environment.CurrentDirectory;
        }
    }
}
