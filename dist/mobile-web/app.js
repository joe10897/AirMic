'use strict';

(function () {
  const TARGET_SAMPLE_RATE = 48000;
  // 弱網背壓保護：超過約 160ms（16 KB）尚未送出時略過舊音框，避免延遲越積越大
  const MAX_WS_BUFFERED_BYTES = 16384;
  // 手動長按放開後保留 150ms 尾音緩衝，避免切掉最後一個字
  const PTT_TAIL_MS = 150;
  const PING_INTERVAL_LIVE_MS = 2000;
  const PING_INTERVAL_IDLE_MS = 5000;
  const OLED_SHIFT_INTERVAL_MS = 60000;
  const MODE_STORAGE_KEY = 'portableMic.inputMode';

  // UI 元素
  const brandDot = document.getElementById('brandDot');
  const connBadge = document.getElementById('connBadge');
  const rttBadge = document.getElementById('rttBadge');
  const alertBanner = document.getElementById('alertBanner');
  const alertTitle = document.getElementById('alertTitle');
  const alertDesc = document.getElementById('alertDesc');
  const remoteNeedArmBanner = document.getElementById('remoteNeedArmBanner');
  const remoteNeedArmTitle = document.getElementById('remoteNeedArmTitle');
  const pcMuteBanner = document.getElementById('pcMuteBanner');

  const modePttBtn = document.getElementById('modePttBtn');
  const modeContBtn = document.getElementById('modeContBtn');
  const micRingWrap = document.getElementById('micRingWrap');
  const mainMicBtn = document.getElementById('mainMicBtn');
  const micIconOn = document.getElementById('micIconOn');
  const micIconOff = document.getElementById('micIconOff');
  const micStateText = document.getElementById('micStateText');
  const micSubText = document.getElementById('micSubText');
  const deskStandbyBtn = document.getElementById('deskStandbyBtn');
  const stopBtn = document.getElementById('stopBtn');

  const meterFill = document.getElementById('meterFill');
  const levelPercent = document.getElementById('levelPercent');
  const toggleNs = document.getElementById('toggleNs');
  const toggleAgc = document.getElementById('toggleAgc');
  const wakeLockStatus = document.getElementById('wakeLockStatus');
  const targetDeviceStatus = document.getElementById('targetDeviceStatus');

  const installSection = document.getElementById('installSection');
  const installAppBtn = document.getElementById('installAppBtn');
  const installGuide = document.getElementById('installGuide');
  const closeInstallGuideBtn = document.getElementById('closeInstallGuideBtn');

  // OLED 桌上暗屏待機元素
  const oledOverlay = document.getElementById('oledOverlay');
  const oledContent = document.getElementById('oledContent');
  const oledStatusText = document.getElementById('oledStatusText');
  const oledSubText = document.getElementById('oledSubText');
  const oledMeterFill = document.getElementById('oledMeterFill');

  // 狀態變數
  let inputMode = loadSavedMode(); // 'ptt'（預設長按說話）| 'continuous'（連續收音）
  let ws = null;
  let reconnectTimer = null;
  let reconnectDelayMs = 1000;
  let pingTimer = null;
  let currentPingIntervalMs = 0;
  let lastRttMs = null;

  let isAudioArmed = false;
  let isArming = false;
  let isMuted = true;
  let intentionalRelease = false;

  // 手動與遠端聯動狀態（OR 閘仲裁）
  let activePointerId = null;
  let isPointerHeld = false;
  let pttTailTimer = null;
  let localContinuousActive = false;
  let remotePttActive = false;
  let remotePttReason = 'Win+H';

  // OLED 暗屏待機狀態
  let isOledStandby = false;
  let oledShiftTimer = null;

  let audioCtx = null;
  let mediaStream = null;
  let sourceNode = null;
  let workletNode = null;
  let fallbackProcessor = null;
  let silentGain = null;
  let wakeLockSentinel = null;

  let deferredInstallPrompt = null;
  let targetMeterLevel = 0;
  let displayMeterLevel = 0;

  function loadSavedMode() {
    try {
      const saved = window.localStorage.getItem(MODE_STORAGE_KEY);
      if (saved === 'continuous' || saved === 'ptt') {
        return saved;
      }
    } catch (_err) {
    }
    return 'ptt';
  }

  function saveMode(mode) {
    try {
      window.localStorage.setItem(MODE_STORAGE_KEY, mode);
    } catch (_err) {
    }
  }

  function triggerVibrate(pattern) {
    if (typeof navigator !== 'undefined' && typeof navigator.vibrate === 'function') {
      try {
        navigator.vibrate(pattern);
      } catch (_err) {
      }
    }
  }

  function showAlert(title, message) {
    alertTitle.textContent = title;
    alertDesc.textContent = message;
    alertBanner.classList.remove('hidden');
  }

  function hideAlert() {
    alertBanner.classList.add('hidden');
  }

  function detectDeviceName() {
    const ua = navigator.userAgent || '';
    const androidMatch = ua.match(/Android\s+[\d.]+;\s*([^;)]+)/i);
    if (androidMatch && androidMatch[1]) {
      const cleaned = androidMatch[1].replace(/Build\/.*$/i, '').trim();
      if (cleaned.length > 0 && cleaned !== 'K') {
        return cleaned;
      }
      return 'Android Chrome';
    }
    if (/Android/i.test(ua)) {
      return 'Android 手機';
    }
    if (/iPhone|iPad/i.test(ua)) {
      return 'iOS 裝置';
    }
    return '行動裝置瀏覽器';
  }

  function checkSecureContextSupport() {
    if (!window.isSecureContext) {
      showAlert(
        '需要安全連線（HTTPS）',
        'Android Chrome 僅允許在 HTTPS 安全網址下啟用麥克風。請確認網址以 https:// 開頭，若出現憑證警告請點「進階」→「繼續前往」。'
      );
      return false;
    }

    if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) {
      showAlert(
        '無法存取麥克風介面',
        '目前瀏覽器不支援麥克風收音，請改用 Android 版 Google Chrome 並透過 HTTPS 網址開啟。'
      );
      return false;
    }

    return true;
  }

  function updateConnectionUi(state) {
    connBadge.classList.remove('connected', 'reconnecting', 'disconnected');
    brandDot.classList.remove('online', 'offline');

    if (state === 'connected') {
      connBadge.textContent = '已連線';
      connBadge.classList.add('connected');
      brandDot.classList.add('online');
    } else if (state === 'reconnecting') {
      connBadge.textContent = '重連中';
      connBadge.classList.add('reconnecting');
    } else {
      connBadge.textContent = '未連線';
      connBadge.classList.add('disconnected');
      brandDot.classList.add('offline');
      rttBadge.textContent = '-- ms';
    }
  }

  function updateModeTabsUi() {
    const isPtt = inputMode === 'ptt';
    modePttBtn.classList.toggle('active', isPtt);
    modePttBtn.setAttribute('aria-selected', isPtt ? 'true' : 'false');
    modeContBtn.classList.toggle('active', !isPtt);
    modeContBtn.setAttribute('aria-selected', !isPtt ? 'true' : 'false');
  }

  function updateOledUi() {
    if (!isOledStandby) {
      return;
    }

    const live = isAudioArmed && !isMuted;
    oledOverlay.classList.toggle('live', live);

    if (live) {
      if (remotePttActive) {
        oledStatusText.textContent = (remotePttReason || 'Win+H') + ' 聯動收音中';
        oledSubText.textContent = '電腦結束語音輸入將自動靜音';
      } else {
        oledStatusText.textContent = '收音中';
        oledSubText.textContent = '即時傳輸至電腦虛擬麥克風';
      }
    } else {
      oledStatusText.textContent = '等待電腦 Win+H 聯動中';
      oledSubText.textContent = lastRttMs !== null
        ? '已省電待機・延遲 ' + lastRttMs + ' ms'
        : '已省電待機・零網路流量';
      oledMeterFill.style.width = '0%';
    }
  }

  function updateMicUi() {
    updateModeTabsUi();
    mainMicBtn.classList.remove('state-idle', 'state-armed', 'state-attention', 'state-live', 'state-muted', 'pressing');
    micRingWrap.classList.remove('live', 'attention');

    // 未預熱卻收到電腦遠端聯動請求：顯示醒目閃爍防呆提示
    const needsArmForRemote = remotePttActive && !isAudioArmed;
    if (needsArmForRemote) {
      remoteNeedArmTitle.textContent = '電腦端（' + (remotePttReason || 'Win+H') + '）請求收音';
      remoteNeedArmBanner.classList.remove('hidden');
      micRingWrap.classList.add('attention');
      mainMicBtn.classList.add('state-attention');
      micIconOn.classList.remove('hidden');
      micIconOff.classList.add('hidden');
      micStateText.textContent = isArming ? '啟動中...' : '點一下啟用';
      micSubText.textContent = '啟用後立即自動聯動收音';
      stopBtn.classList.add('hidden');
      targetMeterLevel = 0;
      updateOledUi();
      return;
    }

    remoteNeedArmBanner.classList.add('hidden');

    if (isAudioArmed && remotePttActive && !isMuted) {
      mainMicBtn.classList.add('state-live');
      micRingWrap.classList.add('live');
      micIconOn.classList.remove('hidden');
      micIconOff.classList.add('hidden');
      micStateText.textContent = '聯動收音中';
      micSubText.textContent = (remotePttReason || 'Win+H') + ' 自動控制中';
      stopBtn.textContent = '釋放麥克風';
      stopBtn.classList.remove('hidden');
      updateOledUi();
      return;
    }

    if (inputMode === 'ptt') {
      if (isPointerHeld) {
        mainMicBtn.classList.add('pressing');
      }

      if (!isAudioArmed) {
        mainMicBtn.classList.add('state-idle');
        micIconOn.classList.remove('hidden');
        micIconOff.classList.add('hidden');
        micStateText.textContent = isArming ? '啟動中...' : '啟動待機';
        micSubText.textContent = isArming ? '正在準備低延遲麥克風' : '點一下啟用 Win+H 聯動或長按';
        stopBtn.classList.add('hidden');
        targetMeterLevel = 0;
      } else if (!isMuted) {
        mainMicBtn.classList.add('state-live');
        micRingWrap.classList.add('live');
        micIconOn.classList.remove('hidden');
        micIconOff.classList.add('hidden');
        micStateText.textContent = '說話中';
        micSubText.textContent = isPointerHeld ? '放開自動靜音' : '尾音緩衝中...';
        stopBtn.textContent = '釋放麥克風';
        stopBtn.classList.remove('hidden');
      } else {
        mainMicBtn.classList.add('state-armed');
        micIconOn.classList.remove('hidden');
        micIconOff.classList.add('hidden');
        micStateText.textContent = '按住說話';
        micSubText.textContent = '已就緒・等待 Win+H 或長按';
        stopBtn.textContent = '釋放麥克風';
        stopBtn.classList.remove('hidden');
        targetMeterLevel = 0;
      }
      updateOledUi();
      return;
    }

    // 連續收音模式
    if (!isAudioArmed) {
      mainMicBtn.classList.add('state-idle');
      micIconOn.classList.remove('hidden');
      micIconOff.classList.add('hidden');
      micStateText.textContent = isArming ? '啟動中...' : '待機';
      micSubText.textContent = isArming ? '正在準備低延遲麥克風' : '點擊開始連續收音';
      stopBtn.classList.add('hidden');
      targetMeterLevel = 0;
    } else if (isMuted) {
      mainMicBtn.classList.add('state-muted');
      micIconOn.classList.add('hidden');
      micIconOff.classList.remove('hidden');
      micStateText.textContent = '已靜音';
      micSubText.textContent = '點擊恢復收音・支援 Win+H 聯動';
      stopBtn.textContent = '釋放麥克風';
      stopBtn.classList.remove('hidden');
      targetMeterLevel = 0;
    } else {
      mainMicBtn.classList.add('state-live');
      micRingWrap.classList.add('live');
      micIconOn.classList.remove('hidden');
      micIconOff.classList.add('hidden');
      micStateText.textContent = '收音中';
      micSubText.textContent = '點擊暫時靜音';
      stopBtn.textContent = '釋放麥克風';
      stopBtn.classList.remove('hidden');
    }

    updateOledUi();
  }

  function sendJson(obj) {
    if (ws && ws.readyState === WebSocket.OPEN) {
      try {
        ws.send(JSON.stringify(obj));
      } catch (_err) {
      }
    }
  }

  function clearPingTimer() {
    if (pingTimer !== null) {
      clearInterval(pingTimer);
      pingTimer = null;
      currentPingIntervalMs = 0;
    }
  }

  function updatePingCadence(sendImmediately) {
    if (!ws || ws.readyState !== WebSocket.OPEN) {
      clearPingTimer();
      return;
    }

    const desiredMs = (isAudioArmed && !isMuted) ? PING_INTERVAL_LIVE_MS : PING_INTERVAL_IDLE_MS;
    const sendPing = () => {
      const payload = { type: 'ping', ts: Date.now() };
      if (lastRttMs !== null) {
        payload.rtt = lastRttMs;
      }
      sendJson(payload);
    };

    if (pingTimer !== null && currentPingIntervalMs === desiredMs) {
      if (sendImmediately) {
        sendPing();
      }
      return;
    }

    clearPingTimer();
    currentPingIntervalMs = desiredMs;
    if (sendImmediately) {
      sendPing();
    }
    pingTimer = setInterval(sendPing, desiredMs);
  }

  function scheduleReconnect() {
    if (reconnectTimer !== null) {
      return;
    }
    updateConnectionUi('reconnecting');
    const delay = reconnectDelayMs;
    reconnectDelayMs = Math.min(reconnectDelayMs * 1.5, 5000);

    reconnectTimer = setTimeout(() => {
      reconnectTimer = null;
      connectWebSocket();
    }, delay);
  }

  function computeShouldBeLive() {
    if (!isAudioArmed) {
      return false;
    }
    if (remotePttActive) {
      return true;
    }
    if (inputMode === 'ptt') {
      return isPointerHeld || pttTailTimer !== null;
    }
    return localContinuousActive;
  }

  function syncMuteGateFromSources() {
    if (!isAudioArmed) {
      isMuted = true;
      targetMeterLevel = 0;
      updateMicUi();
      updatePingCadence(false);
      return;
    }

    const shouldBeLive = computeShouldBeLive();
    setMuteGate(!shouldBeLive);
  }

  function handleRemotePttMessage(active, reason) {
    const nextActive = Boolean(active);
    remotePttActive = nextActive;
    if (reason) {
      remotePttReason = String(reason);
    }

    if (nextActive) {
      cancelPttTailTimer();
      if (!isAudioArmed) {
        // 未預熱防呆：震動並閃爍提示使用者點一次解鎖麥克風
        triggerVibrate([30, 60, 30]);
        exitOledStandby();
        updateMicUi();
        return;
      }

      if (audioCtx && audioCtx.state === 'suspended') {
        audioCtx.resume().catch(() => {});
      }
      if (isMuted) {
        triggerVibrate(18);
      }
      setMuteGate(false);
    } else {
      // 遠端停止（如 Win+H 關閉）：若使用者沒有手動按住或連續收音，立即關閘不補 150ms 尾音
      syncMuteGateFromSources();
    }
  }

  function connectWebSocket() {
    if (ws && (ws.readyState === WebSocket.OPEN || ws.readyState === WebSocket.CONNECTING)) {
      return;
    }

    const wsProto = window.location.protocol === 'https:' ? 'wss:' : 'ws:';
    const wsUrl = wsProto + '//' + window.location.host + '/ws';

    try {
      ws = new WebSocket(wsUrl);
      ws.binaryType = 'arraybuffer';
    } catch (_err) {
      scheduleReconnect();
      return;
    }

    ws.onopen = () => {
      reconnectDelayMs = 1000;
      lastRttMs = null;
      updateConnectionUi('connected');
      sendJson({
        type: 'hello',
        device: detectDeviceName(),
        muted: !isAudioArmed || isMuted,
        armed: isAudioArmed
      });
      updatePingCadence(true);
    };

    ws.onmessage = (event) => {
      if (typeof event.data !== 'string') {
        return;
      }

      let msg = null;
      try {
        msg = JSON.parse(event.data);
      } catch (_err) {
        return;
      }

      if (!msg || !msg.type) {
        return;
      }

      if (msg.type === 'pong' && typeof msg.ts === 'number') {
        const measured = Math.max(1, Math.round(Date.now() - msg.ts));
        const firstSample = lastRttMs === null;
        lastRttMs = measured;
        rttBadge.textContent = measured + ' ms';
        updateOledUi();
        if (firstSample) {
          sendJson({ type: 'latency', ms: measured });
        }
      } else if (msg.type === 'status') {
        if (msg.muted) {
          pcMuteBanner.classList.remove('hidden');
        } else {
          pcMuteBanner.classList.add('hidden');
        }
        if (msg.targetDevice) {
          targetDeviceStatus.textContent = '目標：' + msg.targetDevice;
        }
      } else if (msg.type === 'remote_ptt') {
        handleRemotePttMessage(msg.active, msg.reason);
      }
    };

    ws.onerror = () => {
    };

    ws.onclose = () => {
      clearPingTimer();
      ws = null;
      // 斷線時先清除遠端聯動狀態，避免重連前卡在持續開麥
      if (remotePttActive) {
        remotePttActive = false;
        syncMuteGateFromSources();
      }
      updateConnectionUi('disconnected');
      scheduleReconnect();
    };
  }

  async function requestWakeLock() {
    if (!('wakeLock' in navigator) || !navigator.wakeLock) {
      wakeLockStatus.textContent = '螢幕常亮：不支援';
      return;
    }

    try {
      if (wakeLockSentinel) {
        return;
      }
      wakeLockSentinel = await navigator.wakeLock.request('screen');
      wakeLockStatus.textContent = '螢幕常亮：已開啟';

      wakeLockSentinel.addEventListener('release', () => {
        wakeLockSentinel = null;
        wakeLockStatus.textContent = '螢幕常亮：待機';
      });
    } catch (_err) {
      wakeLockStatus.textContent = '螢幕常亮：待機';
    }
  }

  async function releaseWakeLock() {
    if (wakeLockSentinel) {
      try {
        await wakeLockSentinel.release();
      } catch (_err) {
      }
      wakeLockSentinel = null;
    }
    wakeLockStatus.textContent = '螢幕常亮：待機';
  }

  function getAudioConstraints() {
    return {
      audio: {
        channelCount: { ideal: 1 },
        sampleRate: { ideal: TARGET_SAMPLE_RATE },
        echoCancellation: true,
        noiseSuppression: Boolean(toggleNs.checked),
        autoGainControl: Boolean(toggleAgc.checked)
      },
      video: false
    };
  }

  function setMuteGate(nextMuted) {
    const mutedBool = Boolean(nextMuted);
    isMuted = mutedBool;
    if (workletNode) {
      workletNode.port.postMessage({ type: 'mute', muted: mutedBool });
    }
    if (mutedBool) {
      targetMeterLevel = 0;
    }
    sendJson({ type: 'mute', muted: mutedBool });
    updateMicUi();
    updatePingCadence(false);
  }

  function cancelPttTailTimer() {
    if (pttTailTimer !== null) {
      clearTimeout(pttTailTimer);
      pttTailTimer = null;
    }
  }

  function sendPcmBuffer(buffer, rms) {
    if (!isAudioArmed || isMuted) {
      targetMeterLevel = 0;
      return;
    }

    const boosted = Math.min(1, Math.pow(rms * 3.8, 0.72));
    targetMeterLevel = boosted;

    if (ws && ws.readyState === WebSocket.OPEN && ws.bufferedAmount < MAX_WS_BUFFERED_BYTES) {
      try {
        ws.send(buffer);
      } catch (_err) {
      }
    }
  }

  function handleUnexpectedTrackEnded() {
    if (intentionalRelease || !isAudioArmed) {
      return;
    }
    exitOledStandby();
    releaseAudioPipeline().then(() => {
      showAlert(
        '麥克風連線已中斷',
        '手機麥克風已被系統或其他程式（如來電）接管，請點擊下方按鈕重新啟用待機。'
      );
    });
  }

  async function ensureAudioArmed(startMuted) {
    if (isAudioArmed) {
      if (audioCtx && audioCtx.state === 'suspended') {
        try {
          await audioCtx.resume();
        } catch (_err) {
        }
      }
      return true;
    }

    if (isArming) {
      return false;
    }

    if (!checkSecureContextSupport()) {
      return false;
    }

    isArming = true;
    intentionalRelease = false;
    hideAlert();
    updateMicUi();
    connectWebSocket();

    try {
      mediaStream = await navigator.mediaDevices.getUserMedia(getAudioConstraints());
    } catch (err) {
      isArming = false;
      updateMicUi();
      handleMicError(err);
      return false;
    }

    try {
      const tracks = mediaStream.getAudioTracks();
      for (let i = 0; i < tracks.length; i += 1) {
        tracks[i].addEventListener('ended', handleUnexpectedTrackEnded);
      }

      const AudioCtxCtor = window.AudioContext || window.webkitAudioContext;
      try {
        audioCtx = new AudioCtxCtor({
          sampleRate: TARGET_SAMPLE_RATE,
          latencyHint: 'interactive'
        });
      } catch (_ctorErr) {
        audioCtx = new AudioCtxCtor();
      }

      if (audioCtx.state === 'suspended') {
        await audioCtx.resume();
      }

      sourceNode = audioCtx.createMediaStreamSource(mediaStream);
      silentGain = audioCtx.createGain();
      silentGain.gain.value = 0;

      const initialMuted = Boolean(startMuted) && !remotePttActive;

      if (audioCtx.audioWorklet) {
        await audioCtx.audioWorklet.addModule('/pcm-processor.js');
        workletNode = new AudioWorkletNode(audioCtx, 'pcm-processor', {
          numberOfInputs: 1,
          numberOfOutputs: 1,
          channelCount: 1
        });

        workletNode.port.postMessage({ type: 'mute', muted: initialMuted });
        workletNode.port.onmessage = (event) => {
          const data = event.data;
          if (!data) {
            return;
          }
          if (data.type === 'pcm' && data.buffer) {
            sendPcmBuffer(data.buffer, data.rms || 0);
          } else if (data.type === 'level') {
            targetMeterLevel = 0;
          }
        };

        sourceNode.connect(workletNode);
        workletNode.connect(silentGain);
        silentGain.connect(audioCtx.destination);
      } else {
        setupFallbackScriptProcessor();
      }

      isAudioArmed = true;
      isArming = false;
      sendJson({ type: 'armed', armed: true });
      setMuteGate(initialMuted);
      await requestWakeLock();
      return true;
    } catch (err) {
      isArming = false;
      await releaseAudioPipeline();
      showAlert('音訊引擎初始化失敗', '無法啟動收音管線：' + (err && err.message ? err.message : '未知錯誤'));
      return false;
    }
  }

  function setupFallbackScriptProcessor() {
    const bufferSize = 1024;
    fallbackProcessor = audioCtx.createScriptProcessor(bufferSize, 1, 1);
    const ratio = audioCtx.sampleRate / TARGET_SAMPLE_RATE;
    const needResample = Math.abs(audioCtx.sampleRate - TARGET_SAMPLE_RATE) > 1;
    let prevSample = 0;
    let resamplePos = 0;
    let outBuf = new ArrayBuffer(960 * 2);
    let outView = new DataView(outBuf);
    let outIdx = 0;
    let sumSq = 0;

    const pushSample = (sample) => {
      const clamped = Math.max(-1, Math.min(1, sample));
      sumSq += clamped * clamped;
      const intVal = clamped < 0
        ? Math.max(-32768, Math.round(clamped * 32768))
        : Math.min(32767, Math.round(clamped * 32767));
      outView.setInt16(outIdx * 2, intVal, true);
      outIdx += 1;
      if (outIdx >= 960) {
        const rms = Math.sqrt(sumSq / 960);
        const sendBuf = outBuf;
        outBuf = new ArrayBuffer(960 * 2);
        outView = new DataView(outBuf);
        outIdx = 0;
        sumSq = 0;
        sendPcmBuffer(sendBuf, rms);
      }
    };

    fallbackProcessor.onaudioprocess = (ev) => {
      if (!isAudioArmed || isMuted) {
        targetMeterLevel = 0;
        return;
      }
      const ch = ev.inputBuffer.getChannelData(0);
      if (!needResample) {
        for (let i = 0; i < ch.length; i += 1) {
          pushSample(ch[i]);
        }
      } else {
        let pos = resamplePos;
        while (pos < ch.length) {
          const idx = Math.floor(pos);
          const frac = pos - idx;
          const s0 = idx === 0 ? prevSample : ch[idx - 1];
          const s1 = ch[idx];
          pushSample(s0 + (s1 - s0) * frac);
          pos += ratio;
        }
        prevSample = ch[ch.length - 1];
        resamplePos = pos - ch.length;
      }
    };

    sourceNode.connect(fallbackProcessor);
    fallbackProcessor.connect(silentGain);
    silentGain.connect(audioCtx.destination);
  }

  async function releaseAudioPipeline() {
    intentionalRelease = true;
    cancelPttTailTimer();
    exitOledStandby();

    isPointerHeld = false;
    activePointerId = null;
    localContinuousActive = false;
    isAudioArmed = false;
    isMuted = true;
    targetMeterLevel = 0;

    if (workletNode) {
      try {
        workletNode.port.onmessage = null;
        workletNode.disconnect();
      } catch (_err) {
      }
      workletNode = null;
    }

    if (fallbackProcessor) {
      try {
        fallbackProcessor.onaudioprocess = null;
        fallbackProcessor.disconnect();
      } catch (_err) {
      }
      fallbackProcessor = null;
    }

    if (sourceNode) {
      try {
        sourceNode.disconnect();
      } catch (_err) {
      }
      sourceNode = null;
    }

    if (silentGain) {
      try {
        silentGain.disconnect();
      } catch (_err) {
      }
      silentGain = null;
    }

    if (mediaStream) {
      const tracks = mediaStream.getTracks();
      for (let i = 0; i < tracks.length; i += 1) {
        try {
          tracks[i].removeEventListener('ended', handleUnexpectedTrackEnded);
          tracks[i].stop();
        } catch (_err) {
        }
      }
      mediaStream = null;
    }

    if (audioCtx) {
      try {
        await audioCtx.close();
      } catch (_err) {
      }
      audioCtx = null;
    }

    await releaseWakeLock();
    sendJson({ type: 'armed', armed: false });
    sendJson({ type: 'mute', muted: true });
    updateMicUi();
    updatePingCadence(false);
    intentionalRelease = false;
  }

  // ===== OLED 桌上暗屏待機 =====
  function shiftOledContent() {
    if (!isOledStandby) {
      return;
    }
    const dx = Math.round((Math.random() * 2 - 1) * 14);
    const dy = Math.round((Math.random() * 2 - 1) * 18);
    oledContent.style.transform = 'translate(' + dx + 'px, ' + dy + 'px)';
  }

  async function enterOledStandby() {
    if (!isAudioArmed) {
      const startMuted = inputMode === 'ptt' ? true : !localContinuousActive;
      const ok = await ensureAudioArmed(startMuted);
      if (!ok) {
        return;
      }
    }

    await requestWakeLock();
    isOledStandby = true;
    oledOverlay.classList.remove('hidden');
    oledContent.style.transform = 'translate(0px, 0px)';
    updateOledUi();

    if (oledShiftTimer !== null) {
      clearInterval(oledShiftTimer);
    }
    oledShiftTimer = setInterval(shiftOledContent, OLED_SHIFT_INTERVAL_MS);
  }

  function exitOledStandby() {
    if (!isOledStandby) {
      return;
    }
    isOledStandby = false;
    oledOverlay.classList.add('hidden');
    oledOverlay.classList.remove('live');
    if (oledShiftTimer !== null) {
      clearInterval(oledShiftTimer);
      oledShiftTimer = null;
    }
  }

  // ===== 長按說話（Push-to-Talk）控制 =====
  async function handlePttPressStart(event) {
    if (inputMode !== 'ptt') {
      return;
    }
    if (event.button !== undefined && event.button !== 0 && event.pointerType === 'mouse') {
      return;
    }

    event.preventDefault();
    cancelPttTailTimer();
    isPointerHeld = true;
    activePointerId = event.pointerId;

    if (typeof mainMicBtn.setPointerCapture === 'function') {
      try {
        mainMicBtn.setPointerCapture(event.pointerId);
      } catch (_err) {
      }
    }

    if (isAudioArmed) {
      if (audioCtx && audioCtx.state === 'suspended') {
        audioCtx.resume().catch(() => {});
      }
      triggerVibrate(18);
      setMuteGate(false);
      return;
    }

    // 首次點擊／按住：預熱麥克風管線；若同時遠端已請求或手指仍按住即刻開麥
    updateMicUi();
    const ok = await ensureAudioArmed(true);
    if (!ok) {
      isPointerHeld = false;
      activePointerId = null;
      updateMicUi();
      return;
    }

    if (inputMode === 'ptt' && (isPointerHeld || remotePttActive)) {
      triggerVibrate(18);
      setMuteGate(false);
    } else {
      syncMuteGateFromSources();
    }
  }

  function handlePttPressEnd(immediateMute) {
    if (inputMode !== 'ptt') {
      return;
    }

    const wasHeld = isPointerHeld;
    isPointerHeld = false;
    activePointerId = null;

    // 若此時電腦端遠端聯動仍在進行，維持收音不被手指放開打斷
    if (remotePttActive) {
      updateMicUi();
      return;
    }

    if (!isAudioArmed || isMuted) {
      updateMicUi();
      return;
    }

    cancelPttTailTimer();
    if (immediateMute) {
      setMuteGate(true);
      return;
    }

    // 手動長按放開保留 150ms 尾音緩衝，避免切掉句尾最後一字
    if (wasHeld) {
      updateMicUi();
    }
    pttTailTimer = setTimeout(() => {
      pttTailTimer = null;
      if (inputMode === 'ptt' && !isPointerHeld && !remotePttActive && isAudioArmed) {
        triggerVibrate(10);
        setMuteGate(true);
      }
    }, PTT_TAIL_MS);
  }

  // ===== 連續收音控制 =====
  async function handleContinuousClick() {
    if (inputMode !== 'continuous') {
      return;
    }

    if (!isAudioArmed) {
      localContinuousActive = true;
      const ok = await ensureAudioArmed(false);
      if (ok) {
        triggerVibrate(15);
      } else {
        localContinuousActive = false;
      }
      return;
    }

    localContinuousActive = !localContinuousActive;
    triggerVibrate(12);
    syncMuteGateFromSources();
  }

  function switchInputMode(nextMode) {
    if (nextMode !== 'ptt' && nextMode !== 'continuous') {
      return;
    }
    if (inputMode === nextMode) {
      return;
    }

    cancelPttTailTimer();
    isPointerHeld = false;
    activePointerId = null;
    inputMode = nextMode;
    saveMode(nextMode);

    if (isAudioArmed) {
      localContinuousActive = (nextMode === 'continuous');
      syncMuteGateFromSources();
    } else {
      updateMicUi();
    }
  }

  async function applyAudioConstraintChanges() {
    if (!isAudioArmed || !mediaStream) {
      return;
    }

    const track = mediaStream.getAudioTracks()[0];
    if (!track || typeof track.applyConstraints !== 'function') {
      return;
    }

    try {
      await track.applyConstraints({
        echoCancellation: true,
        noiseSuppression: Boolean(toggleNs.checked),
        autoGainControl: Boolean(toggleAgc.checked)
      });
    } catch (_err) {
      const prevMuted = isMuted;
      const prevContinuous = localContinuousActive;
      await releaseAudioPipeline();
      localContinuousActive = prevContinuous;
      await ensureAudioArmed(prevMuted);
    }
  }

  function handleMicError(err) {
    const name = err && err.name ? err.name : '';
    if (name === 'NotAllowedError' || name === 'PermissionDeniedError') {
      showAlert(
        '麥克風權限被拒絕',
        '請點選 Chrome 網址列左側圖示 →「權限」→ 允許「麥克風」，再重新點一下按鈕。'
      );
    } else if (name === 'NotFoundError' || name === 'DevicesNotFoundError') {
      showAlert('找不到麥克風裝置', '系統未偵測到可用的手機麥克風，請確認裝置硬體狀態。');
    } else if (name === 'NotReadableError' || name === 'TrackStartError') {
      showAlert('麥克風正被其他程式使用', '請先關閉其他正在錄音或通話的應用程式，然後重試。');
    } else {
      showAlert(
        '無法啟動麥克風',
        '發生錯誤：' + (err && err.message ? err.message : name || '未知錯誤')
      );
    }
  }

  function renderMeterLoop() {
    const smoothing = targetMeterLevel > displayMeterLevel ? 0.38 : 0.18;
    displayMeterLevel += (targetMeterLevel - displayMeterLevel) * smoothing;
    if (displayMeterLevel < 0.005) {
      displayMeterLevel = 0;
    }

    const pct = Math.min(100, Math.round(displayMeterLevel * 100));
    meterFill.style.width = pct + '%';
    levelPercent.textContent = pct + '%';
    if (isOledStandby && isAudioArmed && !isMuted) {
      oledMeterFill.style.width = pct + '%';
    }

    window.requestAnimationFrame(renderMeterLoop);
  }

  // ===== 桌面捷徑與 PWA 引導 =====
  function setupPwaInstall() {
    const isStandalone =
      (window.matchMedia && window.matchMedia('(display-mode: standalone)').matches) ||
      window.navigator.standalone === true;

    if (isStandalone) {
      installSection.classList.add('hidden');
    }

    if ('serviceWorker' in navigator && window.isSecureContext) {
      navigator.serviceWorker.register('/sw.js').catch(() => {
        // 本機自簽憑證環境下 Chrome 會略過 Service Worker，靜默忽略不影響任何功能
      });
    }

    window.addEventListener('beforeinstallprompt', (event) => {
      event.preventDefault();
      deferredInstallPrompt = event;
      installSection.classList.remove('hidden');
    });

    window.addEventListener('appinstalled', () => {
      deferredInstallPrompt = null;
      installSection.classList.add('hidden');
      installGuide.classList.add('hidden');
    });

    installAppBtn.addEventListener('click', async () => {
      if (deferredInstallPrompt) {
        try {
          deferredInstallPrompt.prompt();
          const result = await deferredInstallPrompt.userChoice;
          if (result && result.outcome === 'accepted') {
            installSection.classList.add('hidden');
          }
        } catch (_err) {
          installGuide.classList.toggle('hidden');
        }
        deferredInstallPrompt = null;
      } else {
        installGuide.classList.toggle('hidden');
      }
    });

    closeInstallGuideBtn.addEventListener('click', () => {
      installGuide.classList.add('hidden');
    });
  }

  // ===== 事件綁定 =====
  modePttBtn.addEventListener('click', () => switchInputMode('ptt'));
  modeContBtn.addEventListener('click', () => switchInputMode('continuous'));

  mainMicBtn.addEventListener('contextmenu', (event) => {
    event.preventDefault();
  });

  mainMicBtn.addEventListener('selectstart', (event) => {
    event.preventDefault();
  });

  mainMicBtn.addEventListener('pointerdown', (event) => {
    if (inputMode === 'ptt') {
      handlePttPressStart(event);
    }
  });

  mainMicBtn.addEventListener('pointerup', (event) => {
    if (inputMode === 'ptt' && (activePointerId === null || event.pointerId === activePointerId)) {
      handlePttPressEnd(false);
    }
  });

  mainMicBtn.addEventListener('pointercancel', (event) => {
    if (inputMode === 'ptt' && (activePointerId === null || event.pointerId === activePointerId)) {
      handlePttPressEnd(false);
    }
  });

  mainMicBtn.addEventListener('lostpointercapture', () => {
    if (inputMode === 'ptt' && isPointerHeld) {
      handlePttPressEnd(false);
    }
  });

  mainMicBtn.addEventListener('click', () => {
    if (inputMode === 'continuous') {
      handleContinuousClick();
    }
  });

  deskStandbyBtn.addEventListener('click', () => {
    enterOledStandby();
  });

  oledOverlay.addEventListener('click', () => {
    exitOledStandby();
  });

  stopBtn.addEventListener('click', () => {
    releaseAudioPipeline();
  });

  toggleNs.addEventListener('change', () => {
    applyAudioConstraintChanges();
  });

  toggleAgc.addEventListener('change', () => {
    applyAudioConstraintChanges();
  });

  window.addEventListener('blur', () => {
    if (inputMode === 'ptt' && isPointerHeld) {
      handlePttPressEnd(false);
    }
  });

  document.addEventListener('visibilitychange', () => {
    if (document.visibilityState === 'hidden') {
      if (inputMode === 'ptt' && isPointerHeld && !remotePttActive) {
        handlePttPressEnd(true);
      }
    } else if (document.visibilityState === 'visible') {
      if (isAudioArmed) {
        requestWakeLock();
        if (audioCtx && audioCtx.state === 'suspended') {
          audioCtx.resume().catch(() => {});
        }
      }
      if (!ws || ws.readyState === WebSocket.CLOSED) {
        connectWebSocket();
      }
    }
  });

  window.addEventListener('online', () => {
    reconnectDelayMs = 1000;
    connectWebSocket();
  });

  window.addEventListener('beforeunload', () => {
    releaseWakeLock();
  });

  // 初始化
  setupPwaInstall();
  updateMicUi();
  checkSecureContextSupport();
  connectWebSocket();
  window.requestAnimationFrame(renderMeterLoop);
})();
