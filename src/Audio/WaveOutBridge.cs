using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace PortableMic
{
    /// <summary>
    /// 透過 Windows Multimedia API (winmm.dll) 將 48kHz 單聲道 16-bit PCM 音訊
    /// 直接輸出至指定虛擬麥克風裝置（例如 VB-Audio Virtual Cable 的 CABLE Input）。
    /// 針對長按說話（Push-to-Talk）最佳化低延遲（4×20ms 佇列 + 40ms 預緩衝），
    /// 並在靜音或停止說話瞬間自動套用 4ms 淡出斜坡以消除爆音，待機時持續輸送乾淨靜音維持裝置連線。
    /// 絕不修改系統預設播放裝置。
    /// </summary>
    public class WaveOutBridge : IAudioBridge
    {
        private const int BufferCount = 4;
        private const int VoicePrebufferMs = 40; // 2 個 20ms 音框：兼顧低延遲長按說話與 Wi-Fi 抗抖動
        private const int FrameBytes = JitterBuffer.FrameBytes; // 1920 bytes = 20ms @ 48kHz mono 16-bit
        private const int FadeOutSamples = JitterBuffer.DefaultFadeSamples; // 192 samples (~4ms)

        private const int MMSYSERR_NOERROR = 0;
        private const ushort WAVE_FORMAT_PCM = 1;
        private const uint CALLBACK_EVENT = 0x00050000;
        private const uint WHDR_DONE = 0x00000001;

        private static readonly string[] VirtualDeviceKeywords = new string[]
        {
            "CABLE Input",
            "CABLE In",
            "VB-Audio",
            "Virtual Audio",
            "VoiceMeeter",
            "Virtual Cable"
        };

        private static readonly int WaveHdrSize = Marshal.SizeOf(typeof(WAVEHDR));
        private static readonly int WaveHdrFlagsOffset = Marshal.OffsetOf(typeof(WAVEHDR), "dwFlags").ToInt32();

        private readonly object _stateLock = new object();
        private readonly JitterBuffer _jitterBuffer;

        private IntPtr _hWaveOut;
        private AutoResetEvent _bufferDoneEvent;
        private BufferSlot[] _slots;
        private Thread _pumpThread;
        private volatile bool _running;
        private bool _disposed;
        private string _activeDeviceName;

        public WaveOutBridge()
        {
            _jitterBuffer = new JitterBuffer(VoicePrebufferMs, JitterBuffer.DefaultMaxBufferMs);
            _hWaveOut = IntPtr.Zero;
            _activeDeviceName = string.Empty;
        }

        /// <summary>
        /// 依裝置名稱進行不分語系與大小寫的虛擬音訊裝置判斷。
        /// </summary>
        internal static bool IsVirtualAudioDeviceName(string deviceName)
        {
            if (string.IsNullOrEmpty(deviceName))
            {
                return false;
            }
            for (int i = 0; i < VirtualDeviceKeywords.Length; i++)
            {
                if (deviceName.IndexOf(VirtualDeviceKeywords[i], StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        public bool IsRunning
        {
            get { return _running; }
        }

        public bool Muted
        {
            get { return _jitterBuffer.Muted; }
            set { _jitterBuffer.Muted = value; }
        }

        public float Gain
        {
            get { return _jitterBuffer.Gain; }
            set { _jitterBuffer.Gain = value; }
        }

        public float CurrentLevel
        {
            get { return _running ? _jitterBuffer.CurrentLevel : 0.0f; }
        }

        public string ActiveDeviceName
        {
            get
            {
                lock (_stateLock)
                {
                    return _activeDeviceName ?? string.Empty;
                }
            }
        }

        public int BufferedMs
        {
            get { return _jitterBuffer.BufferedMs; }
        }

        /// <summary>
        /// 列出目前 Windows 系統上所有可用的 waveOut 音訊輸出裝置。
        /// </summary>
        public List<AudioDeviceInfo> ListOutputDevices()
        {
            List<AudioDeviceInfo> result = new List<AudioDeviceInfo>();
            uint count = waveOutGetNumDevs();
            uint capsSize = (uint)Marshal.SizeOf(typeof(WAVEOUTCAPSW));

            for (uint i = 0; i < count; i++)
            {
                WAVEOUTCAPSW caps = new WAVEOUTCAPSW();
                int mmResult = waveOutGetDevCapsW(new IntPtr((long)i), ref caps, capsSize);
                if (mmResult != MMSYSERR_NOERROR)
                {
                    continue;
                }

                string name = caps.szPname != null ? caps.szPname.Trim() : string.Empty;
                AudioDeviceInfo info = new AudioDeviceInfo();
                info.Id = string.Format("waveout:{0}", i);
                info.WaveOutId = (int)i;
                info.Name = name;
                info.IsVirtual = IsVirtualAudioDeviceName(name);
                info.IsDefault = (i == 0);
                result.Add(info);
            }

            return result;
        }

        /// <summary>
        /// 開啟指定 waveOut 裝置並啟動背景音訊播放執行緒。
        /// 僅開啟明確指定的裝置編號，不會使用系統預設裝置。
        /// </summary>
        public bool Start(int waveOutDeviceId)
        {
            lock (_stateLock)
            {
                if (_disposed)
                {
                    return false;
                }

                StopLocked();

                if (waveOutDeviceId < 0)
                {
                    return false;
                }

                uint numDevs = waveOutGetNumDevs();
                if ((uint)waveOutDeviceId >= numDevs)
                {
                    return false;
                }

                try
                {
                    // 查詢目標裝置名稱
                    string targetName = string.Empty;
                    WAVEOUTCAPSW caps = new WAVEOUTCAPSW();
                    if (waveOutGetDevCapsW(new IntPtr(waveOutDeviceId), ref caps, (uint)Marshal.SizeOf(typeof(WAVEOUTCAPSW))) == MMSYSERR_NOERROR)
                    {
                        targetName = caps.szPname != null ? caps.szPname.Trim() : string.Empty;
                    }

                    WAVEFORMATEX format = new WAVEFORMATEX();
                    format.wFormatTag = WAVE_FORMAT_PCM;
                    format.nChannels = (ushort)JitterBuffer.Channels;
                    format.nSamplesPerSec = (uint)JitterBuffer.SampleRate;
                    format.wBitsPerSample = (ushort)JitterBuffer.BitsPerSample;
                    format.nBlockAlign = (ushort)((format.nChannels * format.wBitsPerSample) / 8);
                    format.nAvgBytesPerSec = format.nSamplesPerSec * format.nBlockAlign;
                    format.cbSize = 0;

                    _bufferDoneEvent = new AutoResetEvent(false);
                    IntPtr hWaveOut = IntPtr.Zero;
                    IntPtr eventHandle = _bufferDoneEvent.SafeWaitHandle.DangerousGetHandle();

                    int openResult = waveOutOpen(
                        out hWaveOut,
                        waveOutDeviceId,
                        ref format,
                        eventHandle,
                        IntPtr.Zero,
                        CALLBACK_EVENT);

                    if (openResult != MMSYSERR_NOERROR || hWaveOut == IntPtr.Zero)
                    {
                        CleanupResourcesLocked();
                        return false;
                    }

                    _hWaveOut = hWaveOut;
                    _jitterBuffer.Clear();

                    // 預先配置並準備多個 20ms 非受控音訊緩衝區
                    _slots = new BufferSlot[BufferCount];
                    byte[] silence = new byte[FrameBytes];

                    for (int i = 0; i < BufferCount; i++)
                    {
                        BufferSlot slot = new BufferSlot();
                        _slots[i] = slot;
                        slot.DataPtr = Marshal.AllocHGlobal(FrameBytes);
                        slot.HeaderPtr = Marshal.AllocHGlobal(WaveHdrSize);
                        Marshal.Copy(silence, 0, slot.DataPtr, FrameBytes);

                        WAVEHDR hdr = new WAVEHDR();
                        hdr.lpData = slot.DataPtr;
                        hdr.dwBufferLength = (uint)FrameBytes;
                        hdr.dwBytesRecorded = 0;
                        hdr.dwUser = new IntPtr(i);
                        hdr.dwFlags = 0;
                        hdr.dwLoops = 0;
                        hdr.lpNext = IntPtr.Zero;
                        hdr.reserved = IntPtr.Zero;
                        Marshal.StructureToPtr(hdr, slot.HeaderPtr, false);

                        int prepResult = waveOutPrepareHeader(_hWaveOut, slot.HeaderPtr, (uint)WaveHdrSize);
                        if (prepResult != MMSYSERR_NOERROR)
                        {
                            CleanupResourcesLocked();
                            return false;
                        }

                        slot.Prepared = true;
                    }

                    // 先行排入所有靜音緩衝區啟動串流時鐘（待機亦維持虛擬麥克風連線）
                    for (int i = 0; i < BufferCount; i++)
                    {
                        int writeResult = waveOutWrite(_hWaveOut, _slots[i].HeaderPtr, (uint)WaveHdrSize);
                        if (writeResult != MMSYSERR_NOERROR)
                        {
                            CleanupResourcesLocked();
                            return false;
                        }
                    }

                    _activeDeviceName = targetName;
                    _running = true;

                    _pumpThread = new Thread(PumpLoop);
                    _pumpThread.Name = "PortableMic.WaveOutPump";
                    _pumpThread.IsBackground = true;
                    _pumpThread.Priority = ThreadPriority.AboveNormal;
                    _pumpThread.Start();

                    return true;
                }
                catch
                {
                    CleanupResourcesLocked();
                    return false;
                }
            }
        }

        /// <summary>
        /// 將手機傳來的 48kHz 16-bit Little-Endian 單聲道 PCM 資料送入緩衝區。
        /// </summary>
        public void PushPcm16(byte[] pcmBytes, int offset, int count)
        {
            if (!_running || _disposed)
            {
                return;
            }
            _jitterBuffer.Push(pcmBytes, offset, count);
        }

        /// <summary>
        /// 清除殘留舊緩衝並排程 4ms 淡入斜坡，於自動聯動或新一段語音輸入開始前呼叫。
        /// </summary>
        public void ResetForNewUtterance()
        {
            if (_disposed)
            {
                return;
            }
            _jitterBuffer.ResetForNewUtterance();
        }

        /// <summary>
        /// 停止音訊輸出並釋放 waveOut 裝置資源。
        /// </summary>
        public void Stop()
        {
            lock (_stateLock)
            {
                StopLocked();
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
                StopLocked();
            }
        }

        private void PumpLoop()
        {
            byte[] pullBuffer = new byte[FrameBytes];
            short lastOutputSample = 0;
            int consecutiveWriteErrors = 0;

            while (_running)
            {
                BufferSlot[] slots = _slots;
                IntPtr hWaveOut = _hWaveOut;
                if (slots == null || hWaveOut == IntPtr.Zero)
                {
                    break;
                }

                bool wroteAny = false;
                bool hadError = false;

                for (int i = 0; i < slots.Length; i++)
                {
                    if (!_running)
                    {
                        break;
                    }

                    BufferSlot slot = slots[i];
                    if (slot == null || !slot.Prepared || slot.HeaderPtr == IntPtr.Zero)
                    {
                        continue;
                    }

                    uint flags = (uint)Marshal.ReadInt32(slot.HeaderPtr, WaveHdrFlagsOffset);
                    if ((flags & WHDR_DONE) != 0)
                    {
                        int bytesRead = _jitterBuffer.Pull(pullBuffer, 0, FrameBytes);
                        bool isSilentFrame = (bytesRead == 0) || _jitterBuffer.Muted;

                        if (isSilentFrame)
                        {
                            // 若前一音框結束於非零電平，在靜音音框開頭補上 4ms 淡出斜坡消除爆音
                            if (lastOutputSample != 0)
                            {
                                ApplySilentFrameFadeOut(pullBuffer, lastOutputSample);
                                lastOutputSample = 0;
                            }
                        }
                        else
                        {
                            lastOutputSample = (short)(pullBuffer[FrameBytes - 2] | (pullBuffer[FrameBytes - 1] << 8));
                        }

                        Marshal.Copy(pullBuffer, 0, slot.DataPtr, FrameBytes);
                        int wr = waveOutWrite(hWaveOut, slot.HeaderPtr, (uint)WaveHdrSize);
                        if (wr == MMSYSERR_NOERROR)
                        {
                            wroteAny = true;
                            consecutiveWriteErrors = 0;
                        }
                        else
                        {
                            hadError = true;
                            consecutiveWriteErrors++;
                        }
                    }
                }

                if (!_running)
                {
                    break;
                }

                // 若裝置暫時異常導致連續寫入失敗，適度退讓避免長期常駐空轉耗用 CPU
                int waitMs = wroteAny ? 15 : 10;
                if (hadError && consecutiveWriteErrors >= 50)
                {
                    waitMs = 50;
                }

                AutoResetEvent ev = _bufferDoneEvent;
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
                    Thread.Sleep(waitMs);
                }
            }
        }

        private static void ApplySilentFrameFadeOut(byte[] silentFrame, short startSample)
        {
            int maxSamples = silentFrame.Length / 2;
            int rampSamples = Math.Min(FadeOutSamples, maxSamples);
            for (int s = 0; s < rampSamples; s++)
            {
                double factor = 1.0 - ((double)(s + 1) / (double)rampSamples);
                short val = (short)Math.Round(startSample * factor);
                int idx = s * 2;
                silentFrame[idx] = (byte)(val & 0xFF);
                silentFrame[idx + 1] = (byte)((val >> 8) & 0xFF);
            }
        }

        private void StopLocked()
        {
            _running = false;

            if (_bufferDoneEvent != null)
            {
                try
                {
                    _bufferDoneEvent.Set();
                }
                catch (ObjectDisposedException)
                {
                }
            }

            Thread thread = _pumpThread;
            _pumpThread = null;
            if (thread != null && thread.IsAlive && thread != Thread.CurrentThread)
            {
                try
                {
                    thread.Join(1000);
                }
                catch
                {
                }
            }

            CleanupResourcesLocked();
            _jitterBuffer.Clear();
            _activeDeviceName = string.Empty;
        }

        private void CleanupResourcesLocked()
        {
            if (_hWaveOut != IntPtr.Zero)
            {
                try
                {
                    waveOutReset(_hWaveOut);
                }
                catch
                {
                }
            }

            if (_slots != null)
            {
                for (int i = 0; i < _slots.Length; i++)
                {
                    BufferSlot slot = _slots[i];
                    if (slot == null)
                    {
                        continue;
                    }

                    if (slot.Prepared && _hWaveOut != IntPtr.Zero && slot.HeaderPtr != IntPtr.Zero)
                    {
                        try
                        {
                            waveOutUnprepareHeader(_hWaveOut, slot.HeaderPtr, (uint)WaveHdrSize);
                        }
                        catch
                        {
                        }
                        slot.Prepared = false;
                    }

                    if (slot.HeaderPtr != IntPtr.Zero)
                    {
                        Marshal.FreeHGlobal(slot.HeaderPtr);
                        slot.HeaderPtr = IntPtr.Zero;
                    }

                    if (slot.DataPtr != IntPtr.Zero)
                    {
                        Marshal.FreeHGlobal(slot.DataPtr);
                        slot.DataPtr = IntPtr.Zero;
                    }
                }
                _slots = null;
            }

            if (_hWaveOut != IntPtr.Zero)
            {
                try
                {
                    waveOutClose(_hWaveOut);
                }
                catch
                {
                }
                _hWaveOut = IntPtr.Zero;
            }

            if (_bufferDoneEvent != null)
            {
                try
                {
                    _bufferDoneEvent.Close();
                }
                catch
                {
                }
                _bufferDoneEvent = null;
            }
        }

        private class BufferSlot
        {
            public IntPtr DataPtr;
            public IntPtr HeaderPtr;
            public bool Prepared;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
        private struct WAVEOUTCAPSW
        {
            public ushort wMid;
            public ushort wPid;
            public uint vDriverVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szPname;
            public uint dwFormats;
            public ushort wChannels;
            public ushort wReserved1;
            public uint dwSupport;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEHDR
        {
            public IntPtr lpData;
            public uint dwBufferLength;
            public uint dwBytesRecorded;
            public IntPtr dwUser;
            public uint dwFlags;
            public uint dwLoops;
            public IntPtr lpNext;
            public IntPtr reserved;
        }

        [DllImport("winmm.dll", SetLastError = false)]
        private static extern uint waveOutGetNumDevs();

        [DllImport("winmm.dll", CharSet = CharSet.Unicode, SetLastError = false)]
        private static extern int waveOutGetDevCapsW(IntPtr uDeviceID, ref WAVEOUTCAPSW pwoc, uint cbwoc);

        [DllImport("winmm.dll", SetLastError = false)]
        private static extern int waveOutOpen(
            out IntPtr phwo,
            int uDeviceID,
            ref WAVEFORMATEX pwfx,
            IntPtr dwCallback,
            IntPtr dwInstance,
            uint fdwOpen);

        [DllImport("winmm.dll", SetLastError = false)]
        private static extern int waveOutPrepareHeader(IntPtr hwo, IntPtr pwh, uint cbwh);

        [DllImport("winmm.dll", SetLastError = false)]
        private static extern int waveOutUnprepareHeader(IntPtr hwo, IntPtr pwh, uint cbwh);

        [DllImport("winmm.dll", SetLastError = false)]
        private static extern int waveOutWrite(IntPtr hwo, IntPtr pwh, uint cbwh);

        [DllImport("winmm.dll", SetLastError = false)]
        private static extern int waveOutReset(IntPtr hwo);

        [DllImport("winmm.dll", SetLastError = false)]
        private static extern int waveOutClose(IntPtr hwo);
    }
}
