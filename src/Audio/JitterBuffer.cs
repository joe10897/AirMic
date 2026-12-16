using System;

namespace PortableMic
{
    /// <summary>
    /// 執行緒安全的 PCM 音訊環狀緩衝區（Jitter Buffer）。
    /// 固定格式：48000 Hz、單聲道（Mono）、16-bit Little-Endian Signed PCM。
    /// 預設預緩衝約 60ms（3 個 20ms 音框），上限約 240ms（溢位時丟棄最舊音訊以維持低延遲）。
    /// 支援長按說話（Push-to-Talk）友善切換：解除靜音時自動清空殘留舊緩衝，並套用 4ms 平滑淡入／淡出斜坡消除爆音。
    /// </summary>
    public class JitterBuffer
    {
        public const int SampleRate = 48000;
        public const int Channels = 1;
        public const int BitsPerSample = 16;
        public const int BytesPerSample = 2;
        public const int BytesPerMs = (SampleRate * Channels * BytesPerSample) / 1000; // 96 bytes/ms
        public const int SamplesPerMs = SampleRate / 1000; // 48 samples/ms
        public const int FrameMs = 20;
        public const int FrameBytes = FrameMs * BytesPerMs; // 1920 bytes (960 samples)
        public const int DefaultPrebufferMs = 60;
        public const int DefaultMaxBufferMs = 240;
        public const int DefaultFadeMs = 4;
        public const int DefaultFadeSamples = DefaultFadeMs * SamplesPerMs; // 192 samples (~4ms)

        private readonly object _syncRoot = new object();
        private readonly byte[] _ring;
        private readonly int _capacity;
        private readonly int _prebufferBytes;
        private readonly int _prebufferMs;
        private readonly int _maxBufferMs;
        private readonly int _fadeSamples;

        private int _readPos;
        private int _writePos;
        private int _bufferedBytes;
        private bool _primed;

        private float _gain;
        private bool _muted;
        private float _currentLevel;

        private int _fadeInRemaining;
        private bool _hasPlayedSinceClear;

        /// <summary>
        /// 使用預設參數（預緩衝 60ms、最大緩衝 240ms）建立 JitterBuffer。
        /// </summary>
        public JitterBuffer()
            : this(DefaultPrebufferMs, DefaultMaxBufferMs)
        {
        }

        /// <summary>
        /// 使用自訂預緩衝與最大緩衝毫秒數建立 JitterBuffer。
        /// </summary>
        public JitterBuffer(int prebufferMs, int maxBufferMs)
        {
            if (maxBufferMs < FrameMs)
            {
                maxBufferMs = FrameMs;
            }
            if (prebufferMs < 0)
            {
                prebufferMs = 0;
            }
            if (prebufferMs > maxBufferMs)
            {
                prebufferMs = maxBufferMs;
            }

            _prebufferMs = prebufferMs;
            _maxBufferMs = maxBufferMs;
            _capacity = AlignToSample(maxBufferMs * BytesPerMs);
            if (_capacity < BytesPerSample)
            {
                _capacity = BytesPerSample;
            }
            _prebufferBytes = AlignToSample(prebufferMs * BytesPerMs);
            _fadeSamples = DefaultFadeSamples;
            _ring = new byte[_capacity];

            _readPos = 0;
            _writePos = 0;
            _bufferedBytes = 0;
            _primed = (_prebufferBytes == 0);
            _gain = 1.0f;
            _muted = false;
            _currentLevel = 0.0f;
            _fadeInRemaining = 0;
            _hasPlayedSinceClear = false;
        }

        /// <summary>
        /// 目標預緩衝毫秒數。
        /// </summary>
        public int PrebufferMs
        {
            get { return _prebufferMs; }
        }

        /// <summary>
        /// 最大緩衝毫秒數上限。
        /// </summary>
        public int MaxBufferMs
        {
            get { return _maxBufferMs; }
        }

        /// <summary>
        /// 最大緩衝位元組容量。
        /// </summary>
        public int CapacityBytes
        {
            get { return _capacity; }
        }

        /// <summary>
        /// 目前已緩衝的位元組數。
        /// </summary>
        public int BufferedBytes
        {
            get
            {
                lock (_syncRoot)
                {
                    return _bufferedBytes;
                }
            }
        }

        /// <summary>
        /// 目前已緩衝的音訊長度（毫秒）。
        /// </summary>
        public int BufferedMs
        {
            get
            {
                lock (_syncRoot)
                {
                    return _bufferedBytes / BytesPerMs;
                }
            }
        }

        /// <summary>
        /// 是否已完成預緩衝並處於可播放狀態。
        /// </summary>
        public bool IsPrimed
        {
            get
            {
                lock (_syncRoot)
                {
                    return _primed;
                }
            }
        }

        /// <summary>
        /// 軟體增益倍率（範圍 0.0f 至 2.0f）。
        /// </summary>
        public float Gain
        {
            get
            {
                lock (_syncRoot)
                {
                    return _gain;
                }
            }
            set
            {
                float clamped = value;
                if (float.IsNaN(clamped) || float.IsInfinity(clamped) || clamped < 0.0f)
                {
                    clamped = 0.0f;
                }
                else if (clamped > 2.0f)
                {
                    clamped = 2.0f;
                }
                lock (_syncRoot)
                {
                    _gain = clamped;
                }
            }
        }

        /// <summary>
        /// 是否靜音。
        /// 靜音時 Pull 仍會推進緩衝區並輸出靜音資料，音量表歸零；
        /// 當從靜音（true）切回解除靜音（false）時，會自動清空殘留舊緩衝並啟動 4ms 平滑淡入斜坡，
        /// 防止播到上一句尾音並消除切換爆音。
        /// </summary>
        public bool Muted
        {
            get
            {
                lock (_syncRoot)
                {
                    return _muted;
                }
            }
            set
            {
                lock (_syncRoot)
                {
                    if (_muted == value)
                    {
                        return;
                    }

                    _muted = value;
                    if (_muted)
                    {
                        _currentLevel = 0.0f;
                    }
                    else
                    {
                        // 由靜音切回開音：清空舊緩衝、重置預緩衝並排程 4ms 平滑淡入
                        _readPos = 0;
                        _writePos = 0;
                        _bufferedBytes = 0;
                        _primed = (_prebufferBytes == 0);
                        _currentLevel = 0.0f;
                        _fadeInRemaining = _fadeSamples;
                    }
                }
            }
        }

        /// <summary>
        /// 經過平滑處理的目前輸出 RMS 音量等級（0.0f 至 1.0f）。
        /// </summary>
        public float CurrentLevel
        {
            get
            {
                lock (_syncRoot)
                {
                    return _currentLevel;
                }
            }
        }

        /// <summary>
        /// 清空緩衝區並重置預緩衝狀態與音量表。
        /// </summary>
        public void Clear()
        {
            lock (_syncRoot)
            {
                _readPos = 0;
                _writePos = 0;
                _bufferedBytes = 0;
                _primed = (_prebufferBytes == 0);
                _currentLevel = 0.0f;
                _fadeInRemaining = 0;
                _hasPlayedSinceClear = false;
            }
        }

        /// <summary>
        /// 清除殘留緩衝並排程 4ms 淡入斜坡，適合新一段語音輸入開始前呼叫。
        /// </summary>
        public void ResetForNewUtterance()
        {
            lock (_syncRoot)
            {
                _readPos = 0;
                _writePos = 0;
                _bufferedBytes = 0;
                _primed = (_prebufferBytes == 0);
                _currentLevel = 0.0f;
                _fadeInRemaining = _fadeSamples;
            }
        }

        /// <summary>
        /// 寫入 16-bit Little-Endian PCM 音訊資料。若超出最大緩衝容量，會自動丟棄最舊資料以控制延遲。
        /// </summary>
        public void Push(byte[] pcmBytes, int offset, int count)
        {
            if (pcmBytes == null || count <= 0)
            {
                return;
            }
            if (offset < 0 || offset >= pcmBytes.Length)
            {
                return;
            }
            int availableInSource = pcmBytes.Length - offset;
            if (count > availableInSource)
            {
                count = availableInSource;
            }

            // 確保 16-bit 取樣對齊（偶數位元組）
            int alignedCount = AlignToSample(count);
            if (alignedCount <= 0)
            {
                return;
            }

            lock (_syncRoot)
            {
                // 若單次寫入超過整個環狀緩衝區容量，只保留最新的一段以維持最低延遲
                if (alignedCount >= _capacity)
                {
                    int skip = alignedCount - _capacity;
                    int startOffset = offset + skip;
                    Buffer.BlockCopy(pcmBytes, startOffset, _ring, 0, _capacity);
                    _readPos = 0;
                    _writePos = 0;
                    _bufferedBytes = _capacity;
                    if (_bufferedBytes >= _prebufferBytes)
                    {
                        _primed = true;
                    }
                    return;
                }

                // 若寫入後會溢位，丟棄最舊的位元組（維持 2-byte 取樣對齊）
                int freeSpace = _capacity - _bufferedBytes;
                if (alignedCount > freeSpace)
                {
                    int overflow = alignedCount - freeSpace;
                    if ((overflow & 1) != 0)
                    {
                        overflow++;
                        if (overflow > _bufferedBytes)
                        {
                            overflow = _bufferedBytes;
                        }
                    }
                    _readPos = (_readPos + overflow) % _capacity;
                    _bufferedBytes -= overflow;
                }

                // 分最多兩段複製進環狀緩衝區
                int firstPart = Math.Min(alignedCount, _capacity - _writePos);
                Buffer.BlockCopy(pcmBytes, offset, _ring, _writePos, firstPart);
                int secondPart = alignedCount - firstPart;
                if (secondPart > 0)
                {
                    Buffer.BlockCopy(pcmBytes, offset + firstPart, _ring, 0, secondPart);
                }

                _writePos = (_writePos + alignedCount) % _capacity;
                _bufferedBytes += alignedCount;

                if (!_primed && _bufferedBytes >= _prebufferBytes)
                {
                    _primed = true;
                }
            }
        }

        /// <summary>
        /// 讀取指定長度的 PCM 音訊資料並套用增益、靜音、防爆音斜坡與 RMS 計算。
        /// 永遠不會阻塞；當緩衝不足（Underrun）或尚未完成預緩衝時，會以靜音（0）填滿避免爆音。
        /// 回傳實際自緩衝區取出的有效位元組數（其餘部分已補零）。
        /// </summary>
        public int Pull(byte[] dest, int offset, int count)
        {
            if (dest == null || count <= 0)
            {
                return 0;
            }
            if (offset < 0 || offset >= dest.Length)
            {
                return 0;
            }
            int maxDest = dest.Length - offset;
            if (count > maxDest)
            {
                count = maxDest;
            }

            int alignedCount = AlignToSample(count);
            if (alignedCount <= 0)
            {
                Array.Clear(dest, offset, count);
                return 0;
            }

            int bytesRead = 0;
            float gain;
            bool muted;
            int fadeInRemaining = 0;
            bool partialUnderrun = false;

            lock (_syncRoot)
            {
                gain = _gain;
                muted = _muted;

                if (!_primed)
                {
                    if (_bufferedBytes >= _prebufferBytes && _bufferedBytes > 0)
                    {
                        _primed = true;
                    }
                    else
                    {
                        Array.Clear(dest, offset, count);
                        DecayLevelLocked(muted);
                        return 0;
                    }
                }

                if (_bufferedBytes < BytesPerSample)
                {
                    // 發生 Underrun（例如長按說話放開後停止推流）：
                    // 重置預緩衝門檻並輸出靜音，同時排程下次開口說話時的 4ms 淡入斜坡
                    _primed = (_prebufferBytes == 0);
                    if (_hasPlayedSinceClear)
                    {
                        _fadeInRemaining = _fadeSamples;
                    }
                    Array.Clear(dest, offset, count);
                    DecayLevelLocked(muted);
                    return 0;
                }

                bytesRead = Math.Min(alignedCount, _bufferedBytes);
                bytesRead = AlignToSample(bytesRead);

                int firstPart = Math.Min(bytesRead, _capacity - _readPos);
                Buffer.BlockCopy(_ring, _readPos, dest, offset, firstPart);
                int secondPart = bytesRead - firstPart;
                if (secondPart > 0)
                {
                    Buffer.BlockCopy(_ring, 0, dest, offset + firstPart, secondPart);
                }

                _readPos = (_readPos + bytesRead) % _capacity;
                _bufferedBytes -= bytesRead;

                if (bytesRead < alignedCount)
                {
                    // 部分 Underrun：補零尾部並重新進入預緩衝狀態，同時對尾部套用平滑淡出
                    partialUnderrun = true;
                    Array.Clear(dest, offset + bytesRead, count - bytesRead);
                    if (_bufferedBytes == 0)
                    {
                        _primed = (_prebufferBytes == 0);
                        if (_hasPlayedSinceClear)
                        {
                            _fadeInRemaining = _fadeSamples;
                        }
                    }
                }
                else if (count > alignedCount)
                {
                    dest[offset + alignedCount] = 0;
                }

                if (!muted)
                {
                    _hasPlayedSinceClear = true;
                    fadeInRemaining = _fadeInRemaining;
                    int activeSampleCount = bytesRead / BytesPerSample;
                    if (_fadeInRemaining > 0)
                    {
                        _fadeInRemaining -= activeSampleCount;
                        if (_fadeInRemaining < 0)
                        {
                            _fadeInRemaining = 0;
                        }
                    }
                }
            }

            // 靜音時覆寫為靜音並歸零音量表
            if (muted)
            {
                Array.Clear(dest, offset, count);
                lock (_syncRoot)
                {
                    _currentLevel = 0.0f;
                }
                return bytesRead;
            }

            // 套用增益、4ms 淡入／尾部淡出斜坡（含 Int16 飽和截斷）並計算 RMS 音量
            int totalSamples = alignedCount / BytesPerSample;
            int activeSamples = bytesRead / BytesPerSample;
            int fadeOutLen = partialUnderrun ? Math.Min(_fadeSamples, activeSamples) : 0;
            int fadeOutStart = activeSamples - fadeOutLen;
            bool unitGain = Math.Abs(gain - 1.0f) < 0.0001f;
            double sumSquares = 0.0;

            for (int i = 0; i < activeSamples; i++)
            {
                int idx = offset + (i * 2);
                short sample = (short)(dest[idx] | (dest[idx + 1] << 8));
                float scale = gain;
                bool needsRewrite = !unitGain;

                if (fadeInRemaining > 0)
                {
                    int done = _fadeSamples - fadeInRemaining;
                    float fadeInFactor = (float)done / (float)_fadeSamples;
                    scale *= fadeInFactor;
                    fadeInRemaining--;
                    needsRewrite = true;
                }

                if (fadeOutLen > 0 && i >= fadeOutStart)
                {
                    int remain = activeSamples - i;
                    float fadeOutFactor = (float)(remain - 1) / (float)fadeOutLen;
                    if (fadeOutFactor < 0.0f)
                    {
                        fadeOutFactor = 0.0f;
                    }
                    scale *= fadeOutFactor;
                    needsRewrite = true;
                }

                short outSample;
                if (!needsRewrite)
                {
                    outSample = sample;
                }
                else
                {
                    int scaled = (int)Math.Round(sample * scale);
                    if (scaled > short.MaxValue)
                    {
                        scaled = short.MaxValue;
                    }
                    else if (scaled < short.MinValue)
                    {
                        scaled = short.MinValue;
                    }
                    outSample = (short)scaled;
                    dest[idx] = (byte)(outSample & 0xFF);
                    dest[idx + 1] = (byte)((outSample >> 8) & 0xFF);
                }

                double normalized = outSample / 32768.0;
                sumSquares += normalized * normalized;
            }

            float rms = totalSamples > 0 ? (float)Math.Sqrt(sumSquares / totalSamples) : 0.0f;
            if (rms > 1.0f)
            {
                rms = 1.0f;
            }

            lock (_syncRoot)
            {
                if (_muted)
                {
                    _currentLevel = 0.0f;
                }
                else
                {
                    float prev = _currentLevel;
                    float alpha = (rms > prev) ? 0.55f : 0.25f;
                    float smoothed = prev + (alpha * (rms - prev));
                    if (smoothed < 0.0005f)
                    {
                        smoothed = 0.0f;
                    }
                    else if (smoothed > 1.0f)
                    {
                        smoothed = 1.0f;
                    }
                    _currentLevel = smoothed;
                }
            }

            return bytesRead;
        }

        private void DecayLevelLocked(bool muted)
        {
            if (muted)
            {
                _currentLevel = 0.0f;
                return;
            }
            _currentLevel *= 0.70f;
            if (_currentLevel < 0.0005f)
            {
                _currentLevel = 0.0f;
            }
        }

        private static int AlignToSample(int byteCount)
        {
            return byteCount & ~1;
        }
    }
}
