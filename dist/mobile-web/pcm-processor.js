'use strict';

const TARGET_SAMPLE_RATE = 48000;
const FRAME_SAMPLES = 960; // 20ms @ 48000 Hz

class PcmProcessor extends AudioWorkletProcessor {
  constructor() {
    super();
    this.muted = true;
    this.ratio = sampleRate / TARGET_SAMPLE_RATE;
    this.needResample = Math.abs(sampleRate - TARGET_SAMPLE_RATE) > 1;
    this.prevSample = 0;
    this.resamplePos = 0;

    this.outBuffer = new ArrayBuffer(FRAME_SAMPLES * 2);
    this.outView = new DataView(this.outBuffer);
    this.outIndex = 0;
    this.sumSq = 0;

    this.port.onmessage = (event) => {
      const data = event.data;
      if (data && data.type === 'mute') {
        const nextMuted = Boolean(data.muted);
        if (nextMuted !== this.muted) {
          this.muted = nextMuted;
          this.outIndex = 0;
          this.sumSq = 0;
          this.resamplePos = 0;
          if (this.muted) {
            this.port.postMessage({ type: 'level', rms: 0 });
          }
        }
      }
    };
  }

  pushSample(sample) {
    let clamped = sample;
    if (clamped > 1.0) clamped = 1.0;
    else if (clamped < -1.0) clamped = -1.0;

    this.sumSq += clamped * clamped;

    const intVal = clamped < 0
      ? Math.max(-32768, Math.round(clamped * 32768))
      : Math.min(32767, Math.round(clamped * 32767));

    this.outView.setInt16(this.outIndex * 2, intVal, true);
    this.outIndex += 1;

    if (this.outIndex >= FRAME_SAMPLES) {
      const rms = Math.sqrt(this.sumSq / FRAME_SAMPLES);
      const transferBuf = this.outBuffer;

      this.outBuffer = new ArrayBuffer(FRAME_SAMPLES * 2);
      this.outView = new DataView(this.outBuffer);
      this.outIndex = 0;
      this.sumSq = 0;

      if (!this.muted) {
        this.port.postMessage({ type: 'pcm', buffer: transferBuf, rms: rms }, [transferBuf]);
      }
    }
  }

  process(inputs) {
    // 待機靜音時直接跳過重取樣與封包配置，維持極低 CPU 與零網路流量
    if (this.muted) {
      return true;
    }

    if (!inputs || inputs.length === 0 || !inputs[0] || inputs[0].length === 0) {
      return true;
    }

    const channel = inputs[0][0];
    if (!channel || channel.length === 0) {
      return true;
    }

    if (!this.needResample) {
      for (let i = 0; i < channel.length; i += 1) {
        this.pushSample(channel[i]);
      }
      return true;
    }

    // 跨區塊連續線性插值重取樣至精確 48000 Hz
    const len = channel.length;
    let pos = this.resamplePos;
    const ratio = this.ratio;

    while (pos < len) {
      const idx = Math.floor(pos);
      const frac = pos - idx;
      const s0 = idx === 0 ? this.prevSample : channel[idx - 1];
      const s1 = channel[idx];
      const interpolated = s0 + (s1 - s0) * frac;
      this.pushSample(interpolated);
      pos += ratio;
    }

    this.prevSample = channel[len - 1];
    this.resamplePos = pos - len;
    return true;
  }
}

registerProcessor('pcm-processor', PcmProcessor);
