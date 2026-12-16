<div align="center">
  <img src="mobile-web/icons/icon-192.png" alt="AirMic App Icon" width="96" height="96" />
  <h1>AirMic</h1>
  <p><strong>Turn your Android phone into a low-latency wireless Windows microphone over local Wi-Fi</strong></p>
  <p>No Phone App Required ・ Hands-Free <code>Win + H</code> Auto-Trigger ・ 48kHz PCM Streaming ・ Built-in Speaker Protection</p>

  <p>
    <strong>English</strong> | <a href="README.zh-TW.md">繁體中文</a>
  </p>

  <p>
    <img src="https://img.shields.io/badge/OS-Windows%2010%2F11-0078D6?style=flat-square&logo=windows" alt="Windows 10/11" />
    <img src="https://img.shields.io/badge/Mobile-Android%20Chrome-34A853?style=flat-square&logo=googlechrome&logoColor=white" alt="Android Chrome" />
    <img src="https://img.shields.io/badge/.NET%20Framework-4.x%20Zero--Dependency-512BD4?style=flat-square" alt=".NET Framework 4.x Zero-Dependency" />
    <img src="https://img.shields.io/badge/Audio-48kHz%2016--bit%20PCM-0EA5E9?style=flat-square" alt="48kHz PCM" />
    <img src="https://img.shields.io/badge/UI-Traditional%20Chinese%20%2F%20English-1F2937?style=flat-square" alt="Traditional Chinese / English" />
  </p>
</div>

<p align="center">
  <img src="docs/ui-preview-en.png" alt="AirMic Desktop UI (English)" width="380" />
</p>

<p align="center">
  <em>AirMic launches in Traditional Chinese (<code>zh-TW</code>) by default—even on English Windows—and includes a one-click <code>繁中 / EN</code> live toggle in the top-right corner.</em>
</p>

---

## Features

- **Zero Mobile App Installation**: Scan the QR code from your PC using Android Chrome and start streaming over encrypted local HTTPS + WebSocket—no cloud servers, no APK sideloading. Add it to your Android Home screen as a crisp icon shortcut in two taps.
- **Hands-Free `Win + H` Auto-Trigger**: Uses event-driven Windows WASAPI capture session monitoring on `CABLE Output`. Press `Win + H` on your PC and your phone opens its mic automatically (~70–90 ms end-to-end, no clipped first syllables), then returns to silent standby the instant dictation stops.
- **OLED Pure-Black Desk Standby**: Leave your phone face-up on your desk in true `#000000` black standby mode with subtle 60-second anti-burn-in pixel shift, zero audio traffic while idle, and instant visual glow when triggered.
- **Push-to-Talk & Continuous Modes**: Walkie-talkie style Push-to-Talk by default (pre-warmed audio pipeline, 150 ms release tail so the last word is never cut off, and 4 ms fade-in/fade-out ramps on Windows to eliminate clicks/pops), plus one-tap Continuous mode for calls and meetings.
- **Clean 48 kHz PCM Voice Pipeline**: Captures via `AudioWorklet` with linear resampling to exact 48 kHz / 16-bit mono PCM, with **Noise Suppression**, **Auto Gain Control**, and **Echo Cancellation** enabled by default, streaming over `TCP_NODELAY` WebSockets into a thread-safe Windows jitter buffer.
- **Built-in Speaker Output Guard**: Writes directly to your virtual cable device via `winmm.dll` (`waveOutOpen`) without ever touching your Windows default playback device, and continuously monitors Core Audio with a one-click **Restore Physical Speaker** safeguard if a driver ever hijacks default output.
- **Zero External Dependencies**: Compiles directly into a single lightweight `AirMic.exe` using Windows' built-in .NET Framework 4.x compiler (`csc.exe`)—no .NET SDK or Visual Studio required.

---

## Architecture

```mermaid
flowchart LR
    Phone["Android Chrome\nAudioWorklet (48kHz PCM)\nOLED Standby / Push-to-Talk"]
    Server["AirMic Local Server\nTcpListener + SslStream\nHTTPS & RFC 6455 /ws"]
    Bridge["JitterBuffer + WaveOutBridge\n40ms Prebuffer & 4ms De-Pop Ramp"]
    VIn["VB-Audio Virtual Cable\nCABLE Input (Render)"]
    VOut["VB-Audio Virtual Cable\nCABLE Output (Capture)"]
    Apps["Windows Voice Typing (Win + H)\nEdge / Antigravity / Voice Apps"]
    Monitor["MicCaptureMonitor\nEvent-Driven WASAPI (1-5ms)"]
    Guard["AudioOutputGuard\nRead-Only Monitor & 1-Click Restore"]
    Speaker["Physical Speakers / Headset\nUnchanged Default Playback"]

    Phone -- "LAN WSS Binary PCM" --> Server
    Server -- "48kHz Int16 PCM" --> Bridge
    Bridge -- "Direct winmm waveOut" --> VIn
    VIn -- "Virtual Audio Loop" --> VOut
    VOut -- "System Mic Input" --> Apps
    VOut -. "Active / Inactive State" .-> Monitor
    Monitor -. "remote_ptt Trigger" .-> Server
    Server -. "WSS JSON Sync" .-> Phone
    Guard -. "Protects Default Output" .-> Speaker
```

---

## Prerequisites

1. **Windows PC**: Windows 10 or 11 (64-bit) with **[VB-Audio Virtual Cable](https://vb-audio.com/Cable/)** installed (provides `CABLE Input` playback and `CABLE Output` recording devices).
2. **Android Phone**: Google Chrome browser.
3. **Same Local Network**: Both devices connected to the same Wi-Fi LAN (without router AP/client isolation).

---

## Quick Start

### 1. Build (No .NET SDK Needed)
Run from the repository root in PowerShell:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\build.ps1
```

The build script uses Windows' built-in .NET Framework 4.x compiler (`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`), embeds a multi-resolution `.ico` icon, and outputs `dist\AirMic.exe` along with `dist\mobile-web\` and `dist\scripts\generate-cert.ps1`.

### 2. Launch the Desktop App
Double-click **`dist\AirMic.exe`**:
- Automatically detects your primary LAN IPv4 address and generates a local self-signed HTTPS certificate (`dist\certs\airmic.pfx`) without requiring administrator privileges.
- Displays a crisp **QR Code** and local URL (e.g., `https://192.168.1.29:8443`).
- Automatically selects `VB-Audio Virtual Cable` as the virtual microphone target (never auto-selects physical speakers and never alters Windows' default playback device).
- If Windows Defender Firewall prompts on first launch, allow access on **Private networks**.
- Want English UI immediately? Click **`EN`** in the top-right toggle (`繁中 / EN`); your preference is saved automatically to `config.json`.

### 3. Scan & Accept the Local Self-Signed Certificate (`Advanced -> Proceed`)
Scan the QR code on your Android phone and open the link in **Chrome**.  
Modern browsers require **HTTPS** to grant microphone access (`getUserMedia`). Because AirMic runs entirely on your private LAN with no external servers, it generates a local self-signed certificate. On your first visit, Chrome displays a standard local-certificate warning:

```text
┌─────────────────────────────────────────────┐
│  ▲ Your connection is not private           │
│  NET::ERR_CERT_AUTHORITY_INVALID            │
│                                             │
│  [Advanced]  ◄─── Step 1: Tap "Advanced"    │
│                                             │
│  ─────────────────────────────────────────  │
│  (Link appears at the bottom once expanded) │
│                                             │
│  Proceed to 192.168.x.x (unsafe)            │
│       ▲                                     │
│       └────────── Step 2: Tap "Proceed"     │
└─────────────────────────────────────────────┘
```

> **Privacy Note**: Audio stays strictly encrypted on your local Wi-Fi between your phone and PC—nothing is ever sent to the internet.

### 4. Select the Virtual Microphone in Windows
Open Windows **Settings → System → Sound → Input** and set your default microphone to:
- **`CABLE Output (VB-Audio Virtual Cable)`**

---

## Hands-Free `Win + H` Auto-Trigger Mode

No need to reach for your phone every time you press `Win + H`. AirMic's event-driven **WASAPI capture monitor** detects when Windows Voice Typing activates `CABLE Output` and wakes your phone automatically:

### How to Use
1. After scanning the QR code, tap **"Arm Standby"** (or tap the main mic button once) on your phone to unlock the browser's audio context and pre-warm `AudioWorklet`. (If you press `Win + H` before arming, both the PC and phone flash a gentle reminder so you never talk into an unarmed mic.)
2. Tap **"OLED Desk Standby"** on your phone: the screen switches to pure `#000000` black with subtle 60-second anti-burn-in pixel shift and zero binary audio traffic while waiting. Tap anywhere to exit dark mode.
3. Press **`Win + H`** in any text field on your PC:
   - Within ~1–5 ms of `TextInputHost` opening `CABLE Output`, AirMic sends `remote_ptt` over your local WebSocket; your phone opens its mic gate in < 2 ms (~70–90 ms total startup, faster than human speech onset after the `Win + H` chime).
   - When you finish speaking, press `Esc`, close the bar, or let voice typing auto-timeout, your phone returns to silent standby immediately.

### Trigger Scope & Anti-False-Trigger Safeguards
Right below the Virtual Mic Output selector in the **Microphone Control** card:
- **`Win+H Only` (Default)**: Allowlists Windows voice typing hosts (`TextInputHost`, `VoiceAccess`, Win10 `InputApp`), making it 100% immune to accidental triggers from browser tabs or Windows Sound settings.
- **`All Apps`**: Automatically wakes the phone whenever any normal app (Edge, Discord, Zoom, Teams, etc.) captures from `CABLE Output`, while blocklisting Windows system noise (`SystemSettings`, `rundll32`, `mmc`, `audiodg`, system sounds, and `AirMic` itself).
- **Privacy Controls**:
  - The PC **Mute** button is always the master override (no audio is ever played while muted on PC).
  - Tap **Release Mic** on your phone at any time to hard-close `getUserMedia`—the PC can never remotely reopen a released microphone.

### Tip: Traditional Chinese Voice Typing in Antigravity
Antigravity's built-in microphone button uses its own speech recognizer, which may output Simplified Chinese. To dictate fluent **Traditional Chinese** inside Antigravity, simply click the Antigravity chat box, switch your Windows keyboard to Traditional Chinese Bopomofo (`Win + Space`), and press **`Win + H`**—AirMic's hands-free auto-trigger will handle the rest automatically.

---

## Push-to-Talk & Continuous Modes

Alongside `Win + H` auto-trigger, the mobile web page supports two manual modes (saved in `localStorage`):
- **Push-to-Talk (Default)**: Hold the main button to talk; releasing keeps a **150 ms tail buffer** so the final syllable is never clipped. Long-press text selection and context menus are disabled, with haptic vibration and pulse feedback. On Windows, unmuting flushes stale frames and applies a **4 ms fade-in ramp** to prevent clicks/pops.
- **Continuous Mode**: Tap once to stay live for voice calls and meetings; tap again to mute or stop.

---

## Adding AirMic to Your Android Home Screen

Launch AirMic in one tap without re-scanning the QR code every time:

1. Open AirMic in Android Chrome and accept the local self-signed certificate.
2. Tap Chrome's top-right menu **`⋮`** → **`Add to Home screen`** → choose **`Create shortcut`** (**do not tap "Install app"**) → confirm **Add**.

> **Why choose "Create shortcut" instead of "Install app"?**  
> Because AirMic runs privately on your LAN with a local self-signed HTTPS certificate (no need to install custom root CAs on Android). Android Chrome blocks full PWA/WebAPK "Install app" on self-signed origins and shows *"Unable to install this app"*. Selecting **`Create shortcut`** succeeds 100% of the time and places the official AirMic icon right on your home screen.

---

## Speaker Output Guard (Why Your PC Speakers Stay Safe)

A common frustration with virtual audio cables is losing sound on your physical speakers when Windows unexpectedly switches the **Default Playback Device** to `CABLE Input`. AirMic prevents this on two levels:

1. **Direct Device Streaming**: Uses `winmm.dll` (`waveOutOpen`) with the virtual cable's explicit device ID—AirMic **never modifies** your Windows default playback device, so music, videos, and games continue playing through your speakers or headset uninterrupted.
2. **Real-Time Core Audio Guard**: `AudioOutputGuard` performs read-only Core Audio COM checks every few seconds:
   - **Safe (Green)**: Displays your active physical speaker name and touches nothing.
   - **Hijacked Warning (Amber/Red)**: If Windows or a driver ever switches default playback to a virtual cable, AirMic highlights an alert and reveals a one-click **Restore Physical Speaker** button (also available in the system tray menu).

---

## Project Structure

```text
.
├── src/
│   ├── Program.cs                  # Entry point, single-instance activation, --smoke-test / --screenshot
│   ├── Shared/
│   │   └── Contracts.cs            # Shared interfaces & DTOs (namespace AirMic)
│   ├── Audio/
│   │   ├── JitterBuffer.cs         # Thread-safe 48kHz ring buffer, gain clipping, 4ms de-pop ramps
│   │   ├── WaveOutBridge.cs        # Direct winmm.dll playback thread targeting virtual mic cable
│   │   ├── AudioOutputGuard.cs     # Read-only Core Audio COM speaker guard & 1-click restore
│   │   └── MicCaptureMonitor.cs    # Event-driven WASAPI capture monitor for Win+H auto-trigger
│   ├── Server/
│   │   ├── CertHelper.cs           # Primary LAN IP detection & admin-free self-signed cert cache
│   │   └── MicHttpsServer.cs       # TcpListener + SslStream local HTTPS & RFC 6455 WebSocket server
│   └── UI/
│       ├── Localization.cs         # Forced zh-TW default & instant zh-TW / en-US live switching
│       ├── ConfigStore.cs          # Persistent config.json storage
│       ├── QrCodeGenerator.cs      # Pure C# 5.0 ISO/IEC 18004 QR Code encoder
│       └── MainForm.cs             # Minimalist dark WinForms UI & system tray icon
├── mobile-web/                     # Android Chrome client assets
│   ├── index.html / style.css / app.js / pcm-processor.js / manifest.json / sw.js
│   └── icons/                      # Unified app icons (SVG / 192 / 512 / maskable)
├── scripts/
│   ├── build.ps1                   # Zero-SDK csc.exe build script with embedded .ico generation
│   └── generate-cert.ps1           # Admin-free CurrentUser cert generator (with OpenSSL fallback)
├── tests/
│   ├── RunTests.cs                 # 9 automated unit & end-to-end tests (strict C# 5.0)
│   └── run-tests.ps1               # Automated test runner script
├── docs/
│   ├── ui-preview.png              # Desktop UI screenshot (Traditional Chinese)
│   └── ui-preview-en.png           # Desktop UI screenshot (English)
├── README.md                       # English documentation (default)
├── README.zh-TW.md                 # Traditional Chinese documentation
└── .gitignore                      # Ignores build artifacts, local certs (*.pfx), and config.json
```

---

## Building & Automated Tests

### Build Executable
```powershell
powershell -ExecutionPolicy Bypass -File scripts\build.ps1
```

### Run All 9 Automated Tests
```powershell
powershell -ExecutionPolicy Bypass -File tests\run-tests.ps1
```

Test coverage:
1. `Localization_DefaultZhTwOnEnUsAndSwitching`: Forces thread culture to `en-US` and verifies default UI language remains `zh-TW` (`AirMic 隨身麥克風`) with live switching to `en-US` (`AirMic`) and back.
2. `JitterBuffer_PushPullUnderrunOverflowGainMuteRms`: 48 kHz Int16 PCM push/pull, underrun silence fill, 240 ms overflow latency cap, gain saturation clipping, mute, and smoothed RMS meter.
3. `JitterBuffer_MuteToUnmuteClearsOldBufferAndFadesIn`: Verifies unmuting clears stale audio frames and applies a strictly monotonic 4 ms (192-sample) fade-in ramp.
4. `MicCaptureMonitor_TriggerRulesAndReadOnlyDeviceCheck`: Verifies `Off`, `VoiceTypingOnly` allowlist (`TextInputHost`, `VoiceAccess`, `InputApp`), `AnyCaptureApp` blocklist (`SystemSettings`, `rundll32`, `mmc`, `audiodg`, `AirMic`), and read-only `CABLE Output` attachment.
5. `QrCodeGenerator_GeneratesValidSquareBitmap`: Verifies valid non-empty square QR bitmap with white quiet zone.
6. `MicHttpsServer_EndToEndHttpsAndRfc6455WebSocket`: Self-signed HTTPS `GET /`, RFC 6455 `/ws` handshake, JSON `ping`→`pong`, control `0x9`→`0xA`, and bit-exact 440 Hz 1920-byte masked binary PCM framing.
7. `MicHttpsServer_PwaAssetsAndPathTraversalDefense`: Verifies `/manifest.json` (`"id": "/"`, PNG icons before SVG, `AirMic` metadata), `/icons/icon-192.png`, `/icons/icon.svg`, `/sw.js`, and path traversal blocking (`403`/`404`).
8. `MicHttpsServer_RemotePttArmedAndReconnectSync`: Verifies `armed` state sync, `SendRemotePtt`, disconnect reset, and automatic `remote_ptt` state replay upon phone reconnect.
9. `AudioOutputGuard_ReadOnlyCheckDetectsVirtualAndDefault`: Read-only verification detecting `VB-Audio Virtual Cable` and current physical default speaker without modifying system settings.

---

## FAQ & Troubleshooting

<details>
<summary><strong>1. Why does Windows Voice Typing (<code>Win + H</code>) output Simplified Chinese instead of Traditional Chinese?</strong></summary>

AirMic transmits raw audio only—speech recognition language is controlled entirely by your active Windows keyboard/input language. To output Traditional Chinese:
1. Open Windows **Settings → Time & language → Language & region**.
2. Click **Add a language**, add **Chinese (Traditional, Taiwan)**, and open its **Language options** to install the **Speech** pack and Traditional Chinese Bopomofo keyboard.
3. Press **`Win + Space`** to switch to **Chinese (Traditional, Taiwan)** before pressing **`Win + H`**.
</details>

<details>
<summary><strong>2. <code>CABLE Input</code> is missing or shows as disabled</strong></summary>

If you previously disabled VB-Audio Virtual Cable in Windows Sound settings to keep speakers working:
1. Press `Win + R`, run `mmsys.cpl`.
2. In the **Playback** tab, right-click empty space → check **Show Disabled Devices** → right-click `CABLE Input (VB-Audio Virtual Cable)` → **Enable** (**do not** set it as Default Device; keep your physical speakers as default).
3. In the **Recording** tab, enable `CABLE Output (VB-Audio Virtual Cable)` and set it as Default Device.
4. Click the refresh icon next to **Virtual Mic Output** in AirMic.
</details>

<details>
<summary><strong>3. Phone cannot reach the URL after scanning the QR code</strong></summary>

- Make sure your phone and PC are on the same Wi-Fi subnet (disable guest Wi-Fi / AP isolation).
- Verify Windows Defender Firewall allows `AirMic.exe` on Private networks (default port `8443`).
</details>

<details>
<summary><strong>4. The level meter moves on PC, but apps or <code>Win + H</code> receive no audio</strong></summary>

- Confirm Windows **Settings → System → Sound → Input** is set to `CABLE Output (VB-Audio Virtual Cable)` and is not muted.
- For apps with independent audio settings (Discord, Teams, OBS), manually select `CABLE Output` as the microphone input.
</details>
