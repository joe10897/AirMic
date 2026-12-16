using System;
using System.Collections.Generic;

namespace AirMic
{
    public static class Localization
    {
        public const string LangZhTw = "zh-TW";
        public const string LangEnUs = "en-US";

        private static string _currentLanguage = LangZhTw;

        private static readonly Dictionary<string, string> _zhTw = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "AppTitle", "AirMic 隨身麥克風" },
            { "HeaderTitle", "AirMic" },
            { "AppSubtitle", "隨身無線麥克風" },
            { "LangZhShort", "繁中" },
            { "LangEnShort", "EN" },
            { "LangSwitchTooltip", "切換介面語言（繁體中文 / English）" },

            { "SectionConnection", "手機掃碼連線" },
            { "StatusStarting", "正在啟動伺服器…" },
            { "StatusWaiting", "等待 Android 掃碼連線" },
            { "StatusConnected", "已連線" },
            { "StatusConnectedDetail", "已連線 · {0} · {1} ms" },
            { "StatusConnectedLatency", "收音中・{0} ms" },
            { "StatusConnectedMuted", "已連線・待機中（{0} ms）" },
            { "StatusAutoPttWinH", "Win+H 聯動收音中・{0} ms" },
            { "StatusAutoPttApp", "聯動收音中 ({0})・{1} ms" },
            { "StatusTapPhoneToArm", "請點一下手機啟用待機" },
            { "StatusServerError", "伺服器啟動失敗" },
            { "CopyUrl", "複製網址" },
            { "UrlCopied", "已複製 ✓" },
            { "HttpsTip", "首次連線請點「進階 → 繼續前往」" },
            { "QrLoading", "產生 QR Code 中…" },

            { "SectionMic", "麥克風控制" },
            { "MicLive", "收音中" },
            { "MicAutoLive", "聯動收音中" },
            { "MicTapPhoneToArm", "待手機啟用" },
            { "MicMuted", "已靜音" },
            { "MicStandby", "待機中" },
            { "MicPttStandby", "長按待機中" },
            { "MuteBtn", "靜音" },
            { "UnmuteBtn", "取消靜音" },
            { "GainLabel", "輸入增益" },
            { "OutputDeviceLabel", "虛擬麥克風輸出" },
            { "NoVirtualDevice", "未偵測到虛擬麥克風（請安裝 VB-Cable）" },
            { "NoActiveVirtualDevice", "未啟用虛擬麥克風（請啟用 VB-Cable）" },
            { "RefreshTooltip", "重新掃描音訊裝置" },
            { "AutoTriggerCheck", "自動聯動 Win+H" },
            { "AutoTriggerTooltip", "當 Win+H 或程式啟用虛擬麥克風時，自動喚醒手機收音並在結束時切回待機" },
            { "AutoScopeWinH", "僅 Win+H" },
            { "AutoScopeAll", "全部程式" },
            { "AutoScopeTooltip", "選擇自動聯動範圍：「僅 Win+H」可避免其他程式誤觸發" },
            { "CaptureNotReadyHint", "提示：CABLE Output 錄音端點未就緒，自動聯動暫停" },

            { "SectionGuard", "音響保護狀態" },
            { "GuardChecking", "正在檢查系統預設音響…" },
            { "GuardSafe", "實體音響正常：{0}" },
            { "GuardHijacked", "預設音響已被虛擬線材接管：{0}" },
            { "GuardNoPhysical", "實體音響正常（未偵測到其他裝置）" },
            { "GuardNoDriverHint", "提示：尚未偵測到 VB-Cable 虛擬驅動" },
            { "GuardDriverDisabledHint", "提示：VB-Cable 已停用，請至音效設定啟用（勿設為預設播放）" },
            { "RestoreSpeakerBtn", "一鍵恢復實體音響" },
            { "RestoreSuccess", "已恢復實體音響：{0}" },
            { "RestoreFailed", "恢復失敗：{0}" },

            { "MinimizeToTray", "關閉視窗時縮小至系統匣" },
            { "TrayShow", "顯示主視窗" },
            { "TrayMute", "靜音切換（目前：收音中）" },
            { "TrayUnmute", "靜音切換（目前：已靜音）" },
            { "TrayAutoTriggerOn", "自動聯動 Win+H（已開啟）" },
            { "TrayAutoTriggerOff", "自動聯動 Win+H（已關閉）" },
            { "TrayRestoreSpeaker", "恢復實體音響" },
            { "TrayExit", "結束程式" },
            { "TrayTooltipWaiting", "AirMic 隨身麥克風 — 等待連線" },
            { "TrayTooltipConnected", "AirMic 隨身麥克風 — 已連線 ({0} ms)" },
            { "TrayTooltipMuted", "AirMic 隨身麥克風 — 已靜音" },
            { "TrayMinimizedTitle", "AirMic 隨身麥克風" },
            { "TrayMinimizedBody", "已縮小至系統匣並在背景持續收音，雙擊圖示即可開啟。" },
            { "AlreadyRunningMessage", "AirMic 隨身麥克風已在執行中，請查看桌面視窗或右下角系統匣圖示。" },

            { "ErrorNoOutputStart", "無法開啟音訊裝置：{0}" }
        };

        private static readonly Dictionary<string, string> _enUs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "AppTitle", "AirMic" },
            { "HeaderTitle", "AirMic" },
            { "AppSubtitle", "Wireless Phone Microphone" },
            { "LangZhShort", "繁中" },
            { "LangEnShort", "EN" },
            { "LangSwitchTooltip", "Switch UI language (繁體中文 / English)" },

            { "SectionConnection", "Phone Link" },
            { "StatusStarting", "Starting server…" },
            { "StatusWaiting", "Waiting for Android scan" },
            { "StatusConnected", "Connected" },
            { "StatusConnectedDetail", "Connected · {0} · {1} ms" },
            { "StatusConnectedLatency", "Speaking · {0} ms" },
            { "StatusConnectedMuted", "Connected · Standby ({0} ms)" },
            { "StatusAutoPttWinH", "Win+H Live · {0} ms" },
            { "StatusAutoPttApp", "Auto Live ({0}) · {1} ms" },
            { "StatusTapPhoneToArm", "Tap phone to arm mic" },
            { "StatusServerError", "Server failed to start" },
            { "CopyUrl", "Copy URL" },
            { "UrlCopied", "Copied ✓" },
            { "HttpsTip", "First visit: tap \"Advanced → Proceed\"" },
            { "QrLoading", "Generating QR Code…" },

            { "SectionMic", "Microphone Control" },
            { "MicLive", "Live" },
            { "MicAutoLive", "Auto Live" },
            { "MicTapPhoneToArm", "Arm on Phone" },
            { "MicMuted", "Muted" },
            { "MicStandby", "Standby" },
            { "MicPttStandby", "PTT Standby" },
            { "MuteBtn", "Mute" },
            { "UnmuteBtn", "Unmute" },
            { "GainLabel", "Input Gain" },
            { "OutputDeviceLabel", "Virtual Mic Output" },
            { "NoVirtualDevice", "No virtual mic detected (Install VB-Cable)" },
            { "NoActiveVirtualDevice", "Virtual mic disabled (Enable VB-Cable)" },
            { "RefreshTooltip", "Rescan audio devices" },
            { "AutoTriggerCheck", "Auto-trigger Win+H" },
            { "AutoTriggerTooltip", "Auto-wake phone mic when Win+H or an app captures audio, and return to standby when done" },
            { "AutoScopeWinH", "Win+H Only" },
            { "AutoScopeAll", "All Apps" },
            { "AutoScopeTooltip", "Choose auto-trigger scope: Win+H Only prevents accidental triggers" },
            { "CaptureNotReadyHint", "Note: CABLE Output capture endpoint not ready; auto-trigger paused" },

            { "SectionGuard", "Speaker Protection" },
            { "GuardChecking", "Checking default audio output…" },
            { "GuardSafe", "Physical speaker safe: {0}" },
            { "GuardHijacked", "Default output hijacked by virtual cable: {0}" },
            { "GuardNoPhysical", "Physical speaker safe" },
            { "GuardNoDriverHint", "Note: VB-Cable virtual driver not detected" },
            { "GuardDriverDisabledHint", "Note: VB-Cable is disabled. Enable in Sound settings (not default)" },
            { "RestoreSpeakerBtn", "Restore Physical Speaker" },
            { "RestoreSuccess", "Restored physical speaker: {0}" },
            { "RestoreFailed", "Restore failed: {0}" },

            { "MinimizeToTray", "Minimize to tray on close" },
            { "TrayShow", "Show Window" },
            { "TrayMute", "Toggle Mute (Live)" },
            { "TrayUnmute", "Toggle Mute (Muted)" },
            { "TrayAutoTriggerOn", "Auto-trigger Win+H (On)" },
            { "TrayAutoTriggerOff", "Auto-trigger Win+H (Off)" },
            { "TrayRestoreSpeaker", "Restore Physical Speaker" },
            { "TrayExit", "Exit" },
            { "TrayTooltipWaiting", "AirMic — Waiting" },
            { "TrayTooltipConnected", "AirMic — Connected ({0} ms)" },
            { "TrayTooltipMuted", "AirMic — Muted" },
            { "TrayMinimizedTitle", "AirMic" },
            { "TrayMinimizedBody", "Minimized to tray and running in background. Double-click icon to open." },
            { "AlreadyRunningMessage", "AirMic is already running. Check the window or system tray icon." },

            { "ErrorNoOutputStart", "Failed to open audio device: {0}" }
        };

        public static event Action LanguageChanged;

        /// <summary>
        /// Current UI language. Always defaults to Traditional Chinese (zh-TW)
        /// regardless of Windows OS display culture.
        /// </summary>
        public static string CurrentLanguage
        {
            get { return _currentLanguage; }
        }

        public static bool IsTraditionalChinese
        {
            get { return string.Equals(_currentLanguage, LangZhTw, StringComparison.OrdinalIgnoreCase); }
        }

        public static string NormalizeLanguage(string languageCode)
        {
            if (string.IsNullOrWhiteSpace(languageCode))
            {
                return LangZhTw;
            }
            string trimmed = languageCode.Trim();
            if (trimmed.StartsWith("en", StringComparison.OrdinalIgnoreCase))
            {
                return LangEnUs;
            }
            return LangZhTw;
        }

        public static void SetLanguage(string languageCode)
        {
            string normalized = NormalizeLanguage(languageCode);
            bool changed = !string.Equals(_currentLanguage, normalized, StringComparison.OrdinalIgnoreCase);
            _currentLanguage = normalized;
            if (changed)
            {
                Action handler = LanguageChanged;
                if (handler != null)
                {
                    handler();
                }
            }
        }

        public static string ToggleLanguage()
        {
            string next = IsTraditionalChinese ? LangEnUs : LangZhTw;
            SetLanguage(next);
            return _currentLanguage;
        }

        public static void ResetToDefault()
        {
            SetLanguage(LangZhTw);
        }

        public static string Get(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                return string.Empty;
            }

            Dictionary<string, string> active = IsTraditionalChinese ? _zhTw : _enUs;
            string value;
            if (active.TryGetValue(key, out value))
            {
                return value;
            }
            if (_zhTw.TryGetValue(key, out value))
            {
                return value;
            }
            return key;
        }

        public static string Format(string key, params object[] args)
        {
            string template = Get(key);
            if (args == null || args.Length == 0)
            {
                return template;
            }
            try
            {
                return string.Format(template, args);
            }
            catch (FormatException)
            {
                return template;
            }
        }
    }
}
