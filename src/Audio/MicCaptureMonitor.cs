using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace AirMic
{
    /// <summary>
    /// 透過 Windows Core Audio WASAPI（eCapture + IAudioSessionManager2）事件驅動監聽
    /// 虛擬麥克風錄音端點（CABLE Output / VB-Audio）的錄音工作階段狀態。
    /// 當 Windows 語音輸入（Win+H / TextInputHost）或目標程式啟動錄音時立即通知上層聯動手機開麥，
    /// 結束時套用 150ms 短防抖後通知切回待機。
    /// 全程唯讀監聽，絕不更動任何系統預設錄音或播放裝置。
    /// </summary>
    public class MicCaptureMonitor : IMicCaptureMonitor
    {
        private const uint DEVICE_STATE_ACTIVE = 0x00000001;
        private const uint STGM_READ = 0x00000000;
        private const uint CLSCTX_ALL = 23;
        private const ushort VT_EMPTY = 0;
        private const ushort VT_LPWSTR = 31;
        private const int S_OK = 0;

        private const int HealthCheckIntervalMs = 3000;
        private const int InactiveDebounceMs = 150;

        private static readonly Guid IID_IAudioSessionManager2 = new Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");

        private static readonly PROPERTYKEY PKEY_Device_FriendlyName = new PROPERTYKEY
        {
            fmtid = new Guid(0xa45c254e, 0xdf1c, 0x4efd, 0x80, 0x20, 0x67, 0xd1, 0x46, 0xa8, 0x50, 0xe0),
            pid = 14
        };

        private static readonly string[] VirtualCaptureKeywords = new string[]
        {
            "CABLE Output",
            "VB-Audio",
            "Virtual Cable",
            "Virtual Audio",
            "VoiceMeeter"
        };

        private static readonly string[] VoiceTypingWhitelist = new string[]
        {
            "TextInputHost",
            "WindowsInternal.ComposableShell.Experiences.TextInput.InputApp",
            "VoiceAccess"
        };

        private static readonly string[] AnyAppBlacklist = new string[]
        {
            "SystemSettings",
            "rundll32",
            "mmc",
            "AirMic",
            "PortableMic",
            "audiodg",
            "Idle",
            "System"
        };

        private readonly object _stateLock = new object();

        private AutoTriggerMode _mode;
        private volatile bool _running;
        private bool _disposed;
        private bool _isCaptureActive;
        private bool _captureDeviceReady;
        private string _activeProcessName;
        private int _activeProcessId;

        private AutoResetEvent _signalEvent;
        private Thread _monitorThread;

        private volatile bool _rescanSessionsRequested;
        private volatile bool _healthCheckRequested;
        private volatile bool _reattachRequested;
        private volatile bool _modeChangedRequested;

        public event Action<MicActivityInfo> CaptureActivityChanged;

        public MicCaptureMonitor()
        {
            _mode = AutoTriggerMode.VoiceTypingOnly;
            _activeProcessName = string.Empty;
            _activeProcessId = 0;
        }

        public AutoTriggerMode Mode
        {
            get
            {
                lock (_stateLock)
                {
                    return _mode;
                }
            }
            set
            {
                bool changed = false;
                lock (_stateLock)
                {
                    if (_mode != value)
                    {
                        _mode = value;
                        changed = true;
                    }
                }
                if (changed)
                {
                    _modeChangedRequested = true;
                    SignalMonitorThread();
                }
            }
        }

        public bool IsRunning
        {
            get { return _running; }
        }

        public bool IsCaptureActive
        {
            get
            {
                lock (_stateLock)
                {
                    return _isCaptureActive;
                }
            }
        }

        public bool CaptureDeviceReady
        {
            get
            {
                lock (_stateLock)
                {
                    return _captureDeviceReady;
                }
            }
        }

        /// <summary>
        /// 依據自動聯動模式、行程編號、行程名稱與是否為系統音效工作階段，判斷是否應觸發自動聯動收音。
        /// </summary>
        public static bool ShouldTriggerForProcess(AutoTriggerMode mode, int pid, string processName, bool isSystemSounds)
        {
            if (mode == AutoTriggerMode.Off)
            {
                return false;
            }

            if (pid <= 0 || isSystemSounds)
            {
                return false;
            }

            string normalized = NormalizeProcessName(processName);
            if (string.IsNullOrEmpty(normalized))
            {
                return false;
            }

            if (mode == AutoTriggerMode.VoiceTypingOnly)
            {
                for (int i = 0; i < VoiceTypingWhitelist.Length; i++)
                {
                    if (string.Equals(normalized, VoiceTypingWhitelist[i], StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
                return false;
            }

            if (mode == AutoTriggerMode.AnyCaptureApp)
            {
                for (int i = 0; i < AnyAppBlacklist.Length; i++)
                {
                    if (string.Equals(normalized, AnyAppBlacklist[i], StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }
                return true;
            }

            return false;
        }

        public void Start()
        {
            lock (_stateLock)
            {
                if (_disposed || _running)
                {
                    return;
                }

                _signalEvent = new AutoResetEvent(false);
                _running = true;
                _healthCheckRequested = true;
                _rescanSessionsRequested = true;
                _reattachRequested = false;
                _modeChangedRequested = false;

                _monitorThread = new Thread(MonitorLoop);
                _monitorThread.Name = "AirMic.CaptureMonitor";
                _monitorThread.IsBackground = true;
                try
                {
                    _monitorThread.SetApartmentState(ApartmentState.MTA);
                }
                catch
                {
                }
                _monitorThread.Start();
            }
        }

        public void Stop()
        {
            Thread threadToJoin = null;
            AutoResetEvent eventToClose = null;
            bool needNotifyInactive = false;
            bool deviceReadySnapshot = false;

            lock (_stateLock)
            {
                if (!_running && _monitorThread == null)
                {
                    return;
                }

                _running = false;
                threadToJoin = _monitorThread;
                _monitorThread = null;
                eventToClose = _signalEvent;
                _signalEvent = null;

                if (_isCaptureActive)
                {
                    _isCaptureActive = false;
                    _activeProcessName = string.Empty;
                    _activeProcessId = 0;
                    needNotifyInactive = true;
                }
                deviceReadySnapshot = _captureDeviceReady;
            }

            if (eventToClose != null)
            {
                try
                {
                    eventToClose.Set();
                }
                catch
                {
                }
            }

            if (threadToJoin != null && threadToJoin.IsAlive && threadToJoin != Thread.CurrentThread)
            {
                try
                {
                    threadToJoin.Join(1500);
                }
                catch
                {
                }
            }

            if (eventToClose != null)
            {
                try
                {
                    eventToClose.Close();
                }
                catch
                {
                }
            }

            if (needNotifyInactive)
            {
                RaiseActivityChanged(false, string.Empty, 0, deviceReadySnapshot);
            }
        }

        public void RefreshNow()
        {
            if (_disposed)
            {
                return;
            }

            if (_running)
            {
                _healthCheckRequested = true;
                _rescanSessionsRequested = true;
                SignalMonitorThread();
                return;
            }

            // 未啟動監聽執行緒時，提供單次唯讀端點就緒檢查
            string foundId;
            string foundName;
            bool ready = TryFindActiveVirtualCaptureEndpointInfo(out foundId, out foundName);
            lock (_stateLock)
            {
                _captureDeviceReady = ready;
            }
        }

        public void Dispose()
        {
            lock (_stateLock)
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
            }
            Stop();
        }

        private void SignalMonitorThread()
        {
            AutoResetEvent ev = _signalEvent;
            if (ev != null)
            {
                try
                {
                    ev.Set();
                }
                catch
                {
                }
            }
        }

        private void MonitorLoop()
        {
            MonitorSessionContext ctx = new MonitorSessionContext(this);
            DateTime nextHealthCheckUtc = DateTime.MinValue;
            DateTime inactiveDeadlineUtc = DateTime.MaxValue;
            bool hasPendingInactive = false;

            try
            {
                while (_running)
                {
                    DateTime nowUtc = DateTime.UtcNow;
                    bool forceHealth = _healthCheckRequested;
                    bool forceReattach = _reattachRequested;
                    bool forceRescan = _rescanSessionsRequested;
                    bool modeChanged = _modeChangedRequested;

                    _healthCheckRequested = false;
                    _reattachRequested = false;
                    _rescanSessionsRequested = false;
                    _modeChangedRequested = false;

                    if (forceReattach || forceHealth || nowUtc >= nextHealthCheckUtc)
                    {
                        ctx.EnsureAttached(forceReattach);
                        nextHealthCheckUtc = DateTime.UtcNow.AddMilliseconds(HealthCheckIntervalMs);
                        forceRescan = true;
                    }

                    if (forceRescan && ctx.IsAttached)
                    {
                        ctx.SyncSessions();
                    }

                    // 評估目前所有受監聽的錄音工作階段
                    AutoTriggerMode currentMode = Mode;
                    bool anyMatchingActive = false;
                    string matchProcessName = string.Empty;
                    int matchProcessId = 0;

                    if (ctx.IsAttached && currentMode != AutoTriggerMode.Off)
                    {
                        ctx.EvaluateActiveSession(currentMode, out anyMatchingActive, out matchProcessName, out matchProcessId);
                    }

                    bool ready = ctx.IsAttached;
                    bool prevActive;
                    bool prevReady;
                    string prevProcess;
                    int prevPid;

                    lock (_stateLock)
                    {
                        prevActive = _isCaptureActive;
                        prevReady = _captureDeviceReady;
                        prevProcess = _activeProcessName ?? string.Empty;
                        prevPid = _activeProcessId;
                    }

                    if (anyMatchingActive)
                    {
                        // Inactive -> Active：零延遲立即觸發，並取消任何待執行的關閉防抖
                        hasPendingInactive = false;
                        inactiveDeadlineUtc = DateTime.MaxValue;

                        bool changed = (!prevActive) ||
                                       (prevReady != ready) ||
                                       (prevPid != matchProcessId) ||
                                       !string.Equals(prevProcess, matchProcessName, StringComparison.OrdinalIgnoreCase);

                        if (changed)
                        {
                            UpdateStateAndNotify(true, matchProcessName, matchProcessId, ready);
                        }
                    }
                    else
                    {
                        if (prevActive)
                        {
                            // 若使用者手動關閉自動聯動（Mode == Off）或裝置已遺失，立即切回待機不等防抖
                            if (currentMode == AutoTriggerMode.Off || !ready || modeChanged)
                            {
                                hasPendingInactive = false;
                                inactiveDeadlineUtc = DateTime.MaxValue;
                                UpdateStateAndNotify(false, string.Empty, 0, ready);
                            }
                            else
                            {
                                // Active -> Inactive：套用 150ms 短防抖防瞬間閃斷
                                DateTime checkNow = DateTime.UtcNow;
                                if (!hasPendingInactive)
                                {
                                    hasPendingInactive = true;
                                    inactiveDeadlineUtc = checkNow.AddMilliseconds(InactiveDebounceMs);
                                }
                                else if (checkNow >= inactiveDeadlineUtc)
                                {
                                    hasPendingInactive = false;
                                    inactiveDeadlineUtc = DateTime.MaxValue;
                                    UpdateStateAndNotify(false, string.Empty, 0, ready);
                                }
                            }
                        }
                        else
                        {
                            hasPendingInactive = false;
                            inactiveDeadlineUtc = DateTime.MaxValue;
                            if (prevReady != ready)
                            {
                                UpdateStateAndNotify(false, string.Empty, 0, ready);
                            }
                        }
                    }

                    if (!_running)
                    {
                        break;
                    }

                    // 計算下一次喚醒時間（待機時休眠 3 秒 0% CPU；防抖期間精準等待剩餘毫秒）
                    int waitMs = HealthCheckIntervalMs;
                    DateTime afterUtc = DateTime.UtcNow;

                    double msToHealth = (nextHealthCheckUtc - afterUtc).TotalMilliseconds;
                    if (msToHealth < 50.0)
                    {
                        msToHealth = 50.0;
                    }
                    if (msToHealth < waitMs)
                    {
                        waitMs = (int)Math.Ceiling(msToHealth);
                    }

                    if (hasPendingInactive)
                    {
                        double msToDebounce = (inactiveDeadlineUtc - afterUtc).TotalMilliseconds;
                        if (msToDebounce <= 1.0)
                        {
                            waitMs = 1;
                        }
                        else if (msToDebounce < waitMs)
                        {
                            waitMs = (int)Math.Ceiling(msToDebounce);
                        }
                    }

                    AutoResetEvent ev = _signalEvent;
                    if (ev != null)
                    {
                        try
                        {
                            ev.WaitOne(waitMs);
                        }
                        catch (ObjectDisposedException)
                        {
                            break;
                        }
                    }
                    else
                    {
                        break;
                    }
                }
            }
            finally
            {
                ctx.DetachAll();
            }
        }

        private void UpdateStateAndNotify(bool isActive, string processName, int processId, bool captureDeviceReady)
        {
            lock (_stateLock)
            {
                _isCaptureActive = isActive;
                _activeProcessName = processName ?? string.Empty;
                _activeProcessId = processId;
                _captureDeviceReady = captureDeviceReady;
            }
            RaiseActivityChanged(isActive, processName, processId, captureDeviceReady);
        }

        private void RaiseActivityChanged(bool isActive, string processName, int processId, bool captureDeviceReady)
        {
            Action<MicActivityInfo> handler = CaptureActivityChanged;
            if (handler == null)
            {
                return;
            }

            MicActivityInfo info = new MicActivityInfo();
            info.IsActive = isActive;
            info.ProcessName = processName ?? string.Empty;
            info.ProcessId = processId;
            info.CaptureDeviceReady = captureDeviceReady;

            try
            {
                handler(info);
            }
            catch
            {
            }
        }

        private void OnComSessionCreatedSignal()
        {
            _rescanSessionsRequested = true;
            SignalMonitorThread();
        }

        private void OnComSessionStateSignal()
        {
            SignalMonitorThread();
        }

        private void OnComSessionDisconnectedSignal(bool deviceOrServerLost)
        {
            if (deviceOrServerLost)
            {
                _reattachRequested = true;
            }
            _rescanSessionsRequested = true;
            SignalMonitorThread();
        }

        private static string NormalizeProcessName(string processName)
        {
            if (string.IsNullOrWhiteSpace(processName))
            {
                return string.Empty;
            }

            string trimmed = processName.Trim();
            if (trimmed.IndexOf('\\') >= 0 || trimmed.IndexOf('/') >= 0)
            {
                try
                {
                    trimmed = Path.GetFileName(trimmed) ?? trimmed;
                }
                catch
                {
                }
            }

            if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = trimmed.Substring(0, trimmed.Length - 4);
            }

            return trimmed.Trim();
        }

        private static string ResolveProcessNameById(int pid)
        {
            if (pid <= 0)
            {
                return string.Empty;
            }
            try
            {
                using (Process proc = Process.GetProcessById(pid))
                {
                    return NormalizeProcessName(proc.ProcessName);
                }
            }
            catch
            {
                return string.Empty;
            }
        }

        private static bool IsVirtualCaptureDeviceName(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return false;
            }
            for (int i = 0; i < VirtualCaptureKeywords.Length; i++)
            {
                if (name.IndexOf(VirtualCaptureKeywords[i], StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsPreferredVirtualCaptureName(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return false;
            }
            return name.IndexOf("CABLE Output", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("VB-Audio", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool TryFindActiveVirtualCaptureEndpointInfo(out string endpointId, out string endpointName)
        {
            endpointId = string.Empty;
            endpointName = string.Empty;

            IMMDeviceEnumerator enumerator = null;
            IMMDeviceCollection collection = null;
            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                if (enumerator.EnumAudioEndpoints(EDataFlow.eCapture, DEVICE_STATE_ACTIVE, out collection) < 0 || collection == null)
                {
                    return false;
                }

                uint count = 0;
                if (collection.GetCount(out count) < 0)
                {
                    return false;
                }

                for (uint i = 0; i < count; i++)
                {
                    IMMDevice device = null;
                    try
                    {
                        if (collection.Item(i, out device) >= 0 && device != null)
                        {
                            string name = GetDeviceFriendlyNameSafe(device);
                            if (!IsVirtualCaptureDeviceName(name))
                            {
                                continue;
                            }

                            string id = GetDeviceIdSafe(device);
                            if (string.IsNullOrEmpty(id))
                            {
                                continue;
                            }

                            if (string.IsNullOrEmpty(endpointId) ||
                                (IsPreferredVirtualCaptureName(name) && !IsPreferredVirtualCaptureName(endpointName)))
                            {
                                endpointId = id;
                                endpointName = name;
                            }
                        }
                    }
                    finally
                    {
                        SafeReleaseCom(device);
                    }
                }

                return !string.IsNullOrEmpty(endpointId);
            }
            catch
            {
                return false;
            }
            finally
            {
                SafeReleaseCom(collection);
                SafeReleaseCom(enumerator);
            }
        }

        private static string GetDeviceIdSafe(IMMDevice device)
        {
            if (device == null)
            {
                return string.Empty;
            }
            try
            {
                string id;
                if (device.GetId(out id) >= 0 && id != null)
                {
                    return id;
                }
            }
            catch
            {
            }
            return string.Empty;
        }

        private static string GetDeviceFriendlyNameSafe(IMMDevice device)
        {
            if (device == null)
            {
                return string.Empty;
            }

            IPropertyStore store = null;
            PROPVARIANT pv = new PROPVARIANT();
            try
            {
                if (device.OpenPropertyStore(STGM_READ, out store) >= 0 && store != null)
                {
                    PROPERTYKEY key = PKEY_Device_FriendlyName;
                    if (store.GetValue(ref key, out pv) >= 0)
                    {
                        if (pv.vt == VT_LPWSTR && pv.pointerValue != IntPtr.Zero)
                        {
                            string name = Marshal.PtrToStringUni(pv.pointerValue);
                            return name != null ? name.Trim() : string.Empty;
                        }
                    }
                }
            }
            catch
            {
            }
            finally
            {
                if (pv.vt != VT_EMPTY)
                {
                    try
                    {
                        PropVariantClear(ref pv);
                    }
                    catch
                    {
                    }
                }
                SafeReleaseCom(store);
            }

            return string.Empty;
        }

        private static void SafeReleaseCom(object comObj)
        {
            if (comObj != null && Marshal.IsComObject(comObj))
            {
                try
                {
                    Marshal.ReleaseComObject(comObj);
                }
                catch
                {
                }
            }
        }

        /// <summary>
        /// 僅於單一 MTA 監聽執行緒內操作所有 COM 生命週期（裝置、工作階段管理員與事件掛載）。
        /// </summary>
        private sealed class MonitorSessionContext
        {
            private readonly MicCaptureMonitor _owner;
            private readonly SessionCreatedCallback _createdCallback;
            private readonly Dictionary<string, TrackedSession> _sessions;

            private string _attachedDeviceId;
            private IMMDevice _device;
            private IAudioSessionManager2 _sessionManager;
            private bool _sessionNotificationRegistered;

            public MonitorSessionContext(MicCaptureMonitor owner)
            {
                _owner = owner;
                _createdCallback = new SessionCreatedCallback(owner);
                _sessions = new Dictionary<string, TrackedSession>(StringComparer.OrdinalIgnoreCase);
                _attachedDeviceId = string.Empty;
            }

            public bool IsAttached
            {
                get { return _sessionManager != null && !string.IsNullOrEmpty(_attachedDeviceId); }
            }

            public void EnsureAttached(bool forceReattach)
            {
                string targetId;
                string targetName;
                bool found = TryFindActiveVirtualCaptureEndpointInfo(out targetId, out targetName);

                if (!found)
                {
                    DetachAll();
                    return;
                }

                if (!forceReattach && IsAttached && string.Equals(_attachedDeviceId, targetId, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                DetachAll();

                IMMDeviceEnumerator enumerator = null;
                IMMDevice device = null;
                object mgrObj = null;
                try
                {
                    enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                    if (enumerator.GetDevice(targetId, out device) < 0 || device == null)
                    {
                        return;
                    }

                    Guid iid = IID_IAudioSessionManager2;
                    if (device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out mgrObj) < 0 || mgrObj == null)
                    {
                        SafeReleaseCom(device);
                        return;
                    }

                    IAudioSessionManager2 manager = mgrObj as IAudioSessionManager2;
                    if (manager == null)
                    {
                        SafeReleaseCom(mgrObj);
                        SafeReleaseCom(device);
                        return;
                    }

                    _device = device;
                    _sessionManager = manager;
                    _attachedDeviceId = targetId;

                    // 註冊新工作階段建立通知（並隨後呼叫 GetSessionEnumerator 以啟用 Windows 事件推送）
                    if (_sessionManager.RegisterSessionNotification(_createdCallback) >= 0)
                    {
                        _sessionNotificationRegistered = true;
                    }

                    SyncSessions();
                }
                catch
                {
                    DetachAll();
                }
                finally
                {
                    SafeReleaseCom(enumerator);
                }
            }

            public void SyncSessions()
            {
                if (_sessionManager == null)
                {
                    return;
                }

                IAudioSessionEnumerator sessionEnum = null;
                HashSet<string> seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                try
                {
                    int hrEnum = _sessionManager.GetSessionEnumerator(out sessionEnum);
                    if (hrEnum < 0 || sessionEnum == null)
                    {
                        // 音訊服務重啟或端點無效時自動重掛
                        DetachAll();
                        return;
                    }

                    int count = 0;
                    if (sessionEnum.GetCount(out count) < 0)
                    {
                        return;
                    }

                    for (int i = 0; i < count; i++)
                    {
                        IAudioSessionControl2 ctrl = null;
                        bool ownershipTransferred = false;
                        try
                        {
                            if (sessionEnum.GetSession(i, out ctrl) < 0 || ctrl == null)
                            {
                                continue;
                            }

                            string key = BuildSessionKey(ctrl, i);
                            seenKeys.Add(key);

                            int stateInt = 0;
                            ctrl.GetState(out stateInt);

                            TrackedSession existing;
                            if (_sessions.TryGetValue(key, out existing))
                            {
                                existing.CurrentState = stateInt;
                                if (existing.Disconnected)
                                {
                                    // 舊工作階段已標記中斷但系統仍回傳有效物件，以新狀態覆寫
                                    existing.Disconnected = false;
                                }
                                continue;
                            }

                            uint pid = 0;
                            ctrl.GetProcessId(out pid);
                            bool isSystemSounds = (ctrl.IsSystemSoundsSession() == S_OK);
                            string procName = ResolveProcessNameById((int)pid);

                            TrackedSession tracked = new TrackedSession(_owner, ctrl, key, (int)pid, procName, isSystemSounds, stateInt);
                            tracked.RegisterEvents();
                            _sessions[key] = tracked;
                            ownershipTransferred = true;
                        }
                        catch
                        {
                        }
                        finally
                        {
                            if (!ownershipTransferred)
                            {
                                SafeReleaseCom(ctrl);
                            }
                        }
                    }

                    // 清理已結束或不再出現的舊工作階段，避免 COM 物件殘留
                    List<string> staleKeys = null;
                    foreach (KeyValuePair<string, TrackedSession> pair in _sessions)
                    {
                        if (!seenKeys.Contains(pair.Key) || pair.Value.Disconnected || pair.Value.CurrentState == (int)AudioSessionState.Expired)
                        {
                            if (staleKeys == null)
                            {
                                staleKeys = new List<string>();
                            }
                            staleKeys.Add(pair.Key);
                        }
                    }

                    if (staleKeys != null)
                    {
                        for (int i = 0; i < staleKeys.Count; i++)
                        {
                            TrackedSession stale;
                            if (_sessions.TryGetValue(staleKeys[i], out stale))
                            {
                                _sessions.Remove(staleKeys[i]);
                                stale.Release();
                            }
                        }
                    }
                }
                catch
                {
                }
                finally
                {
                    SafeReleaseCom(sessionEnum);
                }
            }

            public void EvaluateActiveSession(AutoTriggerMode mode, out bool isActive, out string processName, out int processId)
            {
                isActive = false;
                processName = string.Empty;
                processId = 0;

                foreach (KeyValuePair<string, TrackedSession> pair in _sessions)
                {
                    TrackedSession session = pair.Value;
                    if (session == null || session.Disconnected)
                    {
                        continue;
                    }

                    if (session.CurrentState != (int)AudioSessionState.Active)
                    {
                        continue;
                    }

                    // 若初次建立時行程名稱為空，嘗試即時重查一次
                    if (string.IsNullOrEmpty(session.ProcessName) && session.ProcessId > 0)
                    {
                        session.ProcessName = ResolveProcessNameById(session.ProcessId);
                    }

                    if (ShouldTriggerForProcess(mode, session.ProcessId, session.ProcessName, session.IsSystemSounds))
                    {
                        isActive = true;
                        processName = session.ProcessName;
                        processId = session.ProcessId;
                        return;
                    }
                }
            }

            public void DetachAll()
            {
                foreach (KeyValuePair<string, TrackedSession> pair in _sessions)
                {
                    try
                    {
                        pair.Value.Release();
                    }
                    catch
                    {
                    }
                }
                _sessions.Clear();

                if (_sessionManager != null && _sessionNotificationRegistered)
                {
                    try
                    {
                        _sessionManager.UnregisterSessionNotification(_createdCallback);
                    }
                    catch
                    {
                    }
                    _sessionNotificationRegistered = false;
                }

                SafeReleaseCom(_sessionManager);
                _sessionManager = null;

                SafeReleaseCom(_device);
                _device = null;

                _attachedDeviceId = string.Empty;
            }

            private static string BuildSessionKey(IAudioSessionControl2 ctrl, int fallbackIndex)
            {
                try
                {
                    string instanceId;
                    if (ctrl.GetSessionInstanceIdentifier(out instanceId) >= 0 && !string.IsNullOrEmpty(instanceId))
                    {
                        return instanceId;
                    }
                }
                catch
                {
                }

                try
                {
                    string sessionId;
                    uint pid;
                    ctrl.GetProcessId(out pid);
                    if (ctrl.GetSessionIdentifier(out sessionId) >= 0 && !string.IsNullOrEmpty(sessionId))
                    {
                        return string.Format("{0}#{1}", sessionId, pid);
                    }
                    return string.Format("pid:{0}#{1}", pid, fallbackIndex);
                }
                catch
                {
                    return string.Format("idx:{0}", fallbackIndex);
                }
            }
        }

        private sealed class SessionCreatedCallback : IAudioSessionNotification
        {
            private readonly MicCaptureMonitor _owner;

            public SessionCreatedCallback(MicCaptureMonitor owner)
            {
                _owner = owner;
            }

            public int OnSessionCreated(IntPtr newSession)
            {
                // 嚴禁於 COM 回呼執行緒同步呼叫 Core Audio；僅喚醒 MTA 監聽執行緒重新同步
                _owner.OnComSessionCreatedSignal();
                return S_OK;
            }
        }

        private sealed class TrackedSession : IAudioSessionEvents
        {
            private readonly MicCaptureMonitor _owner;
            private IAudioSessionControl2 _control;
            private bool _eventsRegistered;

            public readonly string Key;
            public readonly int ProcessId;
            public readonly bool IsSystemSounds;
            public string ProcessName;
            public volatile int CurrentState;
            public volatile bool Disconnected;

            public TrackedSession(
                MicCaptureMonitor owner,
                IAudioSessionControl2 control,
                string key,
                int processId,
                string processName,
                bool isSystemSounds,
                int initialState)
            {
                _owner = owner;
                _control = control;
                Key = key;
                ProcessId = processId;
                ProcessName = processName ?? string.Empty;
                IsSystemSounds = isSystemSounds;
                CurrentState = initialState;
                Disconnected = false;
            }

            public void RegisterEvents()
            {
                if (_control == null || _eventsRegistered)
                {
                    return;
                }
                try
                {
                    if (_control.RegisterAudioSessionNotification(this) >= 0)
                    {
                        _eventsRegistered = true;
                    }
                }
                catch
                {
                }
            }

            public void Release()
            {
                if (_control != null)
                {
                    if (_eventsRegistered)
                    {
                        try
                        {
                            _control.UnregisterAudioSessionNotification(this);
                        }
                        catch
                        {
                        }
                        _eventsRegistered = false;
                    }
                    SafeReleaseCom(_control);
                    _control = null;
                }
            }

            public int OnDisplayNameChanged(string newDisplayName, ref Guid eventContext)
            {
                return S_OK;
            }

            public int OnIconPathChanged(string newIconPath, ref Guid eventContext)
            {
                return S_OK;
            }

            public int OnSimpleVolumeChanged(float newVolume, bool newMute, ref Guid eventContext)
            {
                return S_OK;
            }

            public int OnChannelVolumeChanged(uint channelCount, IntPtr newChannelVolumeArray, uint changedChannel, ref Guid eventContext)
            {
                return S_OK;
            }

            public int OnGroupingParamChanged(ref Guid newGroupingParam, ref Guid eventContext)
            {
                return S_OK;
            }

            public int OnStateChanged(AudioSessionState newState)
            {
                CurrentState = (int)newState;
                if (newState == AudioSessionState.Expired)
                {
                    Disconnected = true;
                    _owner.OnComSessionDisconnectedSignal(false);
                }
                else
                {
                    _owner.OnComSessionStateSignal();
                }
                return S_OK;
            }

            public int OnSessionDisconnected(AudioSessionDisconnectReason disconnectReason)
            {
                Disconnected = true;
                CurrentState = (int)AudioSessionState.Expired;
                bool deviceLost = (disconnectReason == AudioSessionDisconnectReason.DeviceRemoval ||
                                   disconnectReason == AudioSessionDisconnectReason.ServerShutdown ||
                                   disconnectReason == AudioSessionDisconnectReason.FormatChanged);
                _owner.OnComSessionDisconnectedSignal(deviceLost);
                return S_OK;
            }
        }

        private enum EDataFlow : uint
        {
            eRender = 0,
            eCapture = 1,
            eAll = 2
        }

        private enum AudioSessionState : int
        {
            Inactive = 0,
            Active = 1,
            Expired = 2
        }

        private enum AudioSessionDisconnectReason : int
        {
            DeviceRemoval = 0,
            ServerShutdown = 1,
            FormatChanged = 2,
            SessionLogoff = 3,
            SessionDisconnected = 4,
            ExclusiveModeOverride = 5
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROPERTYKEY
        {
            public Guid fmtid;
            public uint pid;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct PROPVARIANT
        {
            [FieldOffset(0)]
            public ushort vt;
            [FieldOffset(2)]
            public ushort wReserved1;
            [FieldOffset(4)]
            public ushort wReserved2;
            [FieldOffset(6)]
            public ushort wReserved3;
            [FieldOffset(8)]
            public IntPtr pointerValue;
            [FieldOffset(16)]
            public IntPtr extraValue;
        }

        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PROPVARIANT pvar);

        [ComImport]
        [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumerator
        {
        }

        [ComImport]
        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig]
            int EnumAudioEndpoints(EDataFlow dataFlow, uint dwStateMask, out IMMDeviceCollection ppDevices);

            [PreserveSig]
            int GetDefaultAudioEndpoint(EDataFlow dataFlow, uint role, out IMMDevice ppEndpoint);

            [PreserveSig]
            int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice ppDevice);

            [PreserveSig]
            int RegisterEndpointNotificationCallback(IntPtr pClient);

            [PreserveSig]
            int UnregisterEndpointNotificationCallback(IntPtr pClient);
        }

        [ComImport]
        [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceCollection
        {
            [PreserveSig]
            int GetCount(out uint pcDevices);

            [PreserveSig]
            int Item(uint nDevice, out IMMDevice ppDevice);
        }

        [ComImport]
        [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig]
            int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);

            [PreserveSig]
            int OpenPropertyStore(uint stgmAccess, out IPropertyStore ppProperties);

            [PreserveSig]
            int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);

            [PreserveSig]
            int GetState(out uint pdwState);
        }

        [ComImport]
        [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            [PreserveSig]
            int GetCount(out uint cProps);

            [PreserveSig]
            int GetAt(uint iProp, out PROPERTYKEY pkey);

            [PreserveSig]
            int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);

            [PreserveSig]
            int SetValue(ref PROPERTYKEY key, ref PROPVARIANT propvar);

            [PreserveSig]
            int Commit();
        }

        [ComImport]
        [Guid("641DD20B-4D41-49CC-ABA3-174B9477BB08")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionNotification
        {
            [PreserveSig]
            int OnSessionCreated(IntPtr newSession);
        }

        [ComImport]
        [Guid("24918ACC-64B3-37C1-8CA9-74A66E9957A8")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionEvents
        {
            [PreserveSig]
            int OnDisplayNameChanged([MarshalAs(UnmanagedType.LPWStr)] string newDisplayName, ref Guid eventContext);

            [PreserveSig]
            int OnIconPathChanged([MarshalAs(UnmanagedType.LPWStr)] string newIconPath, ref Guid eventContext);

            [PreserveSig]
            int OnSimpleVolumeChanged(float newVolume, [MarshalAs(UnmanagedType.Bool)] bool newMute, ref Guid eventContext);

            [PreserveSig]
            int OnChannelVolumeChanged(uint channelCount, IntPtr newChannelVolumeArray, uint changedChannel, ref Guid eventContext);

            [PreserveSig]
            int OnGroupingParamChanged(ref Guid newGroupingParam, ref Guid eventContext);

            [PreserveSig]
            int OnStateChanged(AudioSessionState newState);

            [PreserveSig]
            int OnSessionDisconnected(AudioSessionDisconnectReason disconnectReason);
        }

        [ComImport]
        [Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionManager2
        {
            [PreserveSig]
            int GetAudioSessionControl(IntPtr audioSessionGuid, uint streamFlags, out IntPtr sessionControl);

            [PreserveSig]
            int GetSimpleAudioVolume(IntPtr audioSessionGuid, uint streamFlags, out IntPtr audioVolume);

            [PreserveSig]
            int GetSessionEnumerator(out IAudioSessionEnumerator sessionEnum);

            [PreserveSig]
            int RegisterSessionNotification(IAudioSessionNotification sessionNotification);

            [PreserveSig]
            int UnregisterSessionNotification(IAudioSessionNotification sessionNotification);

            [PreserveSig]
            int RegisterDuckNotification([MarshalAs(UnmanagedType.LPWStr)] string sessionId, IntPtr duckNotification);

            [PreserveSig]
            int UnregisterDuckNotification(IntPtr duckNotification);
        }

        [ComImport]
        [Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionEnumerator
        {
            [PreserveSig]
            int GetCount(out int sessionCount);

            [PreserveSig]
            int GetSession(int sessionIndex, out IAudioSessionControl2 session);
        }

        [ComImport]
        [Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl2
        {
            [PreserveSig]
            int GetState(out int pRetVal);

            [PreserveSig]
            int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);

            [PreserveSig]
            int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);

            [PreserveSig]
            int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);

            [PreserveSig]
            int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);

            [PreserveSig]
            int GetGroupingParam(out Guid pRetVal);

            [PreserveSig]
            int SetGroupingParam(ref Guid overrideValue, ref Guid eventContext);

            [PreserveSig]
            int RegisterAudioSessionNotification(IAudioSessionEvents newNotifications);

            [PreserveSig]
            int UnregisterAudioSessionNotification(IAudioSessionEvents newNotifications);

            [PreserveSig]
            int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);

            [PreserveSig]
            int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);

            [PreserveSig]
            int GetProcessId(out uint pRetVal);

            [PreserveSig]
            int IsSystemSoundsSession();

            [PreserveSig]
            int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
        }
    }
}
