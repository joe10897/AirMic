using System;
using System.Collections.Generic;

namespace PortableMic
{
    /// <summary>
    /// PC 端自動聯動手機收音的觸發模式。
    /// </summary>
    public enum AutoTriggerMode
    {
        Off = 0,
        VoiceTypingOnly = 1,
        AnyCaptureApp = 2
    }

    /// <summary>
    /// 表示一個 Windows 音訊輸出裝置資訊。
    /// </summary>
    public class AudioDeviceInfo
    {
        public string Id { get; set; }
        public int WaveOutId { get; set; }
        public string Name { get; set; }
        public bool IsVirtual { get; set; }
        public bool IsDefault { get; set; }

        public AudioDeviceInfo()
        {
            Id = string.Empty;
            WaveOutId = -1;
            Name = string.Empty;
            IsVirtual = false;
            IsDefault = false;
        }

        public override string ToString()
        {
            return Name ?? string.Empty;
        }
    }

    /// <summary>
    /// 表示系統預設喇叭輸出的保護檢查狀態。
    /// </summary>
    public class GuardStatus
    {
        public bool IsSafe { get; set; }
        public string CurrentDefaultName { get; set; }
        public string CurrentDefaultId { get; set; }
        public string PreferredPhysicalName { get; set; }
        public string PreferredPhysicalId { get; set; }
        public bool HasVirtualMicDriver { get; set; }
        public string VirtualTargetName { get; set; }

        public GuardStatus()
        {
            IsSafe = true;
            CurrentDefaultName = string.Empty;
            CurrentDefaultId = string.Empty;
            PreferredPhysicalName = string.Empty;
            PreferredPhysicalId = string.Empty;
            HasVirtualMicDriver = false;
            VirtualTargetName = string.Empty;
        }
    }

    /// <summary>
    /// 表示目前連線中之手機麥克風用戶端狀態。
    /// </summary>
    public class ClientStatusInfo
    {
        public bool IsConnected { get; set; }
        public string ClientIp { get; set; }
        public string DeviceName { get; set; }
        public int LatencyMs { get; set; }
        public bool ClientMuted { get; set; }
        public bool ClientArmed { get; set; }
        public bool RemotePttActive { get; set; }

        public ClientStatusInfo()
        {
            IsConnected = false;
            ClientIp = string.Empty;
            DeviceName = string.Empty;
            LatencyMs = 0;
            ClientMuted = false;
            ClientArmed = false;
            RemotePttActive = false;
        }
    }

    /// <summary>
    /// 表示虛擬麥克風錄音端點（CABLE Output）之 WASAPI 錄音活動狀態。
    /// </summary>
    public class MicActivityInfo
    {
        public bool IsActive { get; set; }
        public string ProcessName { get; set; }
        public int ProcessId { get; set; }
        public bool CaptureDeviceReady { get; set; }

        public MicActivityInfo()
        {
            IsActive = false;
            ProcessName = string.Empty;
            ProcessId = 0;
            CaptureDeviceReady = false;
        }
    }

    /// <summary>
    /// 應用程式使用者設定。
    /// </summary>
    public class AppConfig
    {
        public string Language { get; set; }
        public int Port { get; set; }
        public float Gain { get; set; }
        public string TargetVirtualDeviceName { get; set; }
        public string PreferredPhysicalSpeakerId { get; set; }
        public bool MinimizeToTray { get; set; }
        public int AutoTriggerMode { get; set; }

        public AppConfig()
        {
            Language = "zh-TW";
            Port = 8443;
            Gain = 1.0f;
            TargetVirtualDeviceName = string.Empty;
            PreferredPhysicalSpeakerId = string.Empty;
            MinimizeToTray = true;
            AutoTriggerMode = (int)PortableMic.AutoTriggerMode.VoiceTypingOnly;
        }
    }

    /// <summary>
    /// 負責將 PCM 音訊串流送入指定 Windows 音訊輸出裝置（虛擬麥克風驅動）的橋接介面。
    /// </summary>
    public interface IAudioBridge : IDisposable
    {
        List<AudioDeviceInfo> ListOutputDevices();
        bool Start(int waveOutDeviceId);
        void Stop();
        void PushPcm16(byte[] pcmBytes, int offset, int count);
        void ResetForNewUtterance();
        bool IsRunning { get; }
        bool Muted { get; set; }
        float Gain { get; set; }
        float CurrentLevel { get; }
        string ActiveDeviceName { get; }
        int BufferedMs { get; }
    }

    /// <summary>
    /// 負責監控與保護系統預設實體喇叭輸出，避免被虛擬音訊驅動劫持。
    /// </summary>
    public interface IAudioOutputGuard
    {
        GuardStatus CheckStatus(string preferredPhysicalSpeakerId);
        List<AudioDeviceInfo> ListPhysicalPlaybackDevices();
        bool RestorePhysicalDefaultOutput(string preferredPhysicalSpeakerId, out string restoredName, out string error);
    }

    /// <summary>
    /// 負責監聽虛擬麥克風錄音端點（CABLE Output）之 WASAPI 錄音工作階段，
    /// 供 Windows 語音輸入（Win+H）或其他程式啟用麥克風時自動聯動手機端開關收音。
    /// </summary>
    public interface IMicCaptureMonitor : IDisposable
    {
        AutoTriggerMode Mode { get; set; }
        bool IsRunning { get; }
        bool IsCaptureActive { get; }
        bool CaptureDeviceReady { get; }
        void Start();
        void Stop();
        void RefreshNow();
        event Action<MicActivityInfo> CaptureActivityChanged;
    }

    /// <summary>
    /// 負責提供手機端連線的本地 HTTPS / WebSocket 伺服器介面。
    /// </summary>
    public interface IMicServer : IDisposable
    {
        string ServerUrl { get; }
        string LocalIp { get; }
        int Port { get; }
        bool IsRunning { get; }
        void Start(int port, string webRootPath, string certPath);
        void Stop();
        void SendStatus(bool muted, string targetDevice);
        void SendRemotePtt(bool active, string reason);
        event Action<byte[], int, int> PcmFrameReceived;
        event Action<ClientStatusInfo> ClientStatusChanged;
        event Action<string> LogMessage;
    }
}
