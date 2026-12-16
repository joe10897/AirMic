<div align="center">
  <img src="mobile-web/icons/icon-192.png" alt="AirMic App Icon" width="96" height="96" />
  <h1>AirMic 隨身麥克風</h1>
  <p><strong>將你的 Android 手機透過區域網路 Wi-Fi，瞬間變成低延遲 Windows 無線麥克風</strong></p>
  <p>免安裝手機 App ・ <code>Win + H</code> 自動聯動開麥 ・ 48kHz PCM 串流 ・ 內建實體音響保護</p>

  <p>
    <a href="README.md">English</a> | <strong>繁體中文</strong>
  </p>

  <p>
    <img src="https://img.shields.io/badge/OS-Windows%2010%2F11-0078D6?style=flat-square&logo=windows" alt="Windows 10/11" />
    <img src="https://img.shields.io/badge/Mobile-Android%20Chrome-34A853?style=flat-square&logo=googlechrome&logoColor=white" alt="Android Chrome" />
    <img src="https://img.shields.io/badge/.NET%20Framework-4.x%20%E9%9B%B6%E7%9B%B8%E4%BE%9D-512BD4?style=flat-square" alt=".NET Framework 4.x 零相依" />
    <img src="https://img.shields.io/badge/Audio-48kHz%2016--bit%20PCM-0EA5E9?style=flat-square" alt="48kHz PCM" />
    <img src="https://img.shields.io/badge/UI-%E7%B9%81%E9%AB%94%E4%B8%AD%E6%96%87%20%2F%20English-1F2937?style=flat-square" alt="繁體中文 / English" />
  </p>
</div>

<p align="center">
  <img src="docs/ui-preview.png" alt="AirMic 桌面介面" width="380" />
</p>

---

## 核心亮點

- **免安裝手機 App，可放上 Android 桌面**：直接以 Android Chrome 掃描電腦畫面上的 QR Code 即可開始收音，並可透過「加到主畫面 → 建立捷徑」把正式麥克風圖示放到手機桌面。
- **`Win + H` 自動聯動手機收音（免碰手機）**：透過 Windows WASAPI 事件驅動即時監聽 `CABLE Output` 錄音工作階段，電腦按下 `Win + H` 自動喚醒手機開麥（端對端啟播約 70–90 ms 不吃字）、說完自動切回靜音待機，搭配手機 **OLED 純黑「桌上暗屏待機」**省電又防烙印。
- **長按說話（Push-to-Talk）＋ 連續收音**：支援像對講機一樣按住說話（內建預熱與 150 ms 尾音保護、切換 4 ms 平滑淡入/淡出消除爆音），也可一鍵切換「連續收音」應對通話與會議。
- **高音質低延遲語音串流**：以 `AudioWorklet` 擷取並線性重取樣至標準 48 kHz / 16-bit 單聲道 PCM，預設開啟**語音降噪**、**自動增益**與**回音消除**，透過區域網路加密 WebSocket（`TCP_NODELAY`）直寫 Windows 抗抖動緩衝區（Jitter Buffer）與虛擬音源線。
- **內建「音響保護」機制，絕不劫持實體喇叭**：直寫指定 `waveOut` 虛擬裝置，永不更動 Windows 預設播放裝置；並透過 Core Audio COM 即時監控，若驅動或系統意外切走預設喇叭，提供**一鍵恢復實體音響**。
- **強制繁體中文預設 & 零外部相依建置**：即使在英文版 Windows 上仍預設清晰繁體中文介面（支援即時切換 `繁中 / EN`），直接以 Windows 內建 `csc.exe` 編譯為單一 `AirMic.exe`，無須安裝 .NET SDK 或 Visual Studio。

---

## 系統架構圖

```mermaid
flowchart LR
    Phone["Android Chrome\nAudioWorklet (48kHz PCM)\nOLED 暗屏待機 / 長按說話"]
    Server["AirMic 本地伺服器\nTcpListener + SslStream\nHTTPS & RFC 6455 /ws"]
    Bridge["JitterBuffer + WaveOutBridge\n40ms 預緩衝 & 4ms 防爆音淡入淡出"]
    VIn["VB-Audio Virtual Cable\nCABLE Input (播放端點)"]
    VOut["VB-Audio Virtual Cable\nCABLE Output (錄音端點)"]
    Apps["Windows 語音輸入 (Win + H)\nEdge / Antigravity / 通訊軟體"]
    Monitor["MicCaptureMonitor\nWASAPI 事件驅動 (1-5ms)"]
    Guard["AudioOutputGuard\n唯讀監控與一鍵恢復"]
    Speaker["實體音響 / 耳機\n保持為系統預設播放"]

    Phone -- "LAN WSS 二進位 PCM" --> Server
    Server -- "48kHz Int16 PCM" --> Bridge
    Bridge -- "winmm waveOut 直寫" --> VIn
    VIn -- "虛擬音訊通道" --> VOut
    VOut -- "系統麥克風輸入" --> Apps
    VOut -. "偵測 Active/Inactive" .-> Monitor
    Monitor -. "remote_ptt 開關麥" .-> Server
    Server -. "WSS JSON 聯動通知" .-> Phone
    Guard -. "保護預設輸出不被劫持" .-> Speaker
```

---

## 事前準備與環境需求

1. **Windows 電腦**：Windows 10 / 11（64 位元），已安裝 **[VB-Audio Virtual Cable](https://vb-audio.com/Cable/)**（系統中會出現 `CABLE Input` 播放裝置與 `CABLE Output` 錄製裝置）。
2. **Android 手機**：內建 Google Chrome 瀏覽器。
3. **相同區域網路**：電腦與手機連線至同一個 Wi-Fi 區域網路（未開啟 AP 隔離）。

---

## 快速開始

### 1. 編譯建置（無須安裝 .NET SDK）
在專案根目錄開啟 PowerShell 執行：

```powershell
powershell -ExecutionPolicy Bypass -File scripts\build.ps1
```

建置腳本會使用 Windows 內建 .NET Framework 4.x 編譯器（`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`），自動嵌入多解析度正式圖示並輸出至 `dist\AirMic.exe`（同步複製 `dist\mobile-web\` 與 `dist\scripts\generate-cert.ps1`）。

### 2. 啟動桌面程式
雙擊執行 **`dist\AirMic.exe`**：
- 自動偵測區域網路 IP 並於背景建立免管理員權限的本機自簽 HTTPS 憑證（存放於 `dist\certs\airmic.pfx`）。
- 視窗中央顯示專屬連線 **QR Code** 與區域網路網址（例如 `https://192.168.1.29:8443`）。
- 自動選取 `VB-Audio Virtual Cable` 作為虛擬麥克風輸出目標（絕不自動選取實體喇叭，亦不更動系統預設播放）。
- 若 Windows 防火牆跳出警示，請勾選「私人網路」並點選 **允許存取**。

### 3. 手機掃碼與自簽憑證「進階 → 繼續前往」指引
使用 Android 相機或掃碼工具掃描 QR Code 並以 **Chrome** 開啟。  
由於瀏覽器規定**僅在 HTTPS 安全連線下才允許存取麥克風**，而 AirMic 完全在你的區域網路內運行，首次連線會看到本機自簽憑證提示，請依下圖放行：

```text
┌─────────────────────────────────────────┐
│  ▲ 您的連線不是私人連線                   │
│  NET::ERR_CERT_AUTHORITY_INVALID        │
│                                         │
│  [進階]  ◄─── 步驟 1：點選左下角「進階」   │
│                                         │
│  ─────────────────────────────────────  │
│  (展開後於頁面最下方出現連結)             │
│                                         │
│  繼續前往 192.168.x.x (不安全)           │
│       ▲                                 │
│       └────── 步驟 2：點選「繼續前往」     │
└─────────────────────────────────────────┘
```

> **英文介面 Chrome 對照**：點選 **`Advanced`** → 再點選底部的 **`Proceed to 192.168.x.x (unsafe)`**。  
> **安全說明**：所有語音僅於你的手機與電腦間的區域網路加密傳輸，絕不經過任何外部雲端伺服器。

### 4. 在 Windows 設定虛擬麥克風
開啟 Windows **設定 → 系統 → 音效 → 輸入**，將預設輸入裝置選為：
- **`CABLE Output (VB-Audio Virtual Cable)`**

---

## `Win + H` 自動聯動手機收音（免碰手機）

AirMic 內建事件驅動的 **WASAPI 自動聯動**，讓你把手機平放在桌上就能完全免手控進行語音輸入：

### 操作步驟
1. 掃碼連線後，在手機畫面**點一下「啟動待機」**（或輕按一次中央麥克風按鈕），完成瀏覽器麥克風授權與 `AudioWorklet` 預熱（電腦端會自動同步手機已就緒狀態；若未預熱就按 `Win + H`，雙方畫面都會即時提醒先點一下手機）。
2. 點選手機上的 **「桌上暗屏待機」**：畫面切換為 **OLED 純黑（`#000000`）** 大幅省電，微暗狀態字每 60 秒微幅位移防烙印，待機期間零二進位音訊流量；點一下螢幕任意處即可退出暗屏。
3. 在電腦任意文字框按下 **`Win + H`**：
   - Windows 語音輸入啟動 `CABLE Output` 錄音的瞬間（WASAPI 偵測僅 ~1–5 ms），電腦立即透過 WebSocket 通知手機開麥（端對端啟播約 70–90 ms，絕不吃第一個字），電腦狀態膠囊亮起翠綠色 **`Win+H 聯動收音中`**。
   - 說完按 `Esc`、點關閉或靜默逾時自動停止時，手機會立刻自動切回靜音待機！

### 聯動範圍與防誤觸機制
桌面「麥克風控制」卡片下方提供精簡聯動開關（預設開啟）：
- **僅 `Win + H`（預設）**：白名單僅聯動 Windows 語音輸入宿主（`TextInputHost`、`VoiceAccess` 等），**100% 免疫**瀏覽器分頁、通訊軟體或 Windows 音效設定頁誤觸發。
- **全部程式**：只要一般程式（如 Edge、Discord、Zoom、Teams）啟用 `CABLE Output` 錄音即自動喚醒手機，並自動排除系統音效與 Windows 音效設定頁（`SystemSettings`、`rundll32`、`mmc`、`audiodg` 與 `AirMic` 本身）。
- **隱私優先原則**：
  - 電腦端「靜音」按鈕永遠為最高總開關（靜音時即使觸發聯動亦不輸出音訊）。
  - 手機端隨時可點 **「釋放麥克風」** 硬關閉預熱待機，釋放後電腦端絕無法遠端開啟麥克風。

### Antigravity 繁體中文語音輸入技巧
Antigravity 介面內建的麥克風按鈕使用其內建語音辨識，目前容易輸出簡體中文。只要在 **Antigravity 的輸入框裡直接按 `Win + H`**（搭配繁體中文注音鍵盤與 AirMic 自動聯動），即可改走 Windows 繁體中文語音輸入，免碰手機直接輸入流暢繁體中文！

---

## 長按說話（Push-to-Talk）與連續收音

除 `Win + H` 自動聯動外，手機端亦提供兩種手動模式（偏好自動記住於 `localStorage`）：
- **長按說話（預設）**：按住大圓按鈕立即開麥、放開保留 **150 ms 尾音緩衝**再靜音（不切斷最後一字），並已阻擋長按選字與右鍵選單，附震動與光圈脈動回饋；Windows 端切換開麥時自動清空舊緩衝並加上 **4 ms 平滑淡入**消除爆音。
- **連續收音**：點擊一次持續收音，再點一次靜音或停止，適合語音通話與線上會議。

---

## 安裝到 Android 手機桌面（建立捷徑）

免除每次掃碼的麻煩，2 步驟將 AirMic 正式圖示放到 Android 主畫面：

1. 以 Android Chrome 掃碼開啟 AirMic 並放行自簽憑證。
2. 點擊 Chrome 右上角選單 **`⋮`** → 選擇 **「加到主畫面（Add to Home screen）」** → 點選 **「建立捷徑（Create shortcut）」**（**請勿點「安裝應用程式」**）→ 按下新增即可。

> **為什麼要點「建立捷徑」而非「安裝應用程式」？**  
> AirMic 完全運行於本機區域網路並使用本機自簽 HTTPS 憑證（免在手機系統安裝額外 CA 憑證）。Android Chrome 對未受公開 CA 簽發的網址會封鎖「安裝應用程式」並顯示「沒辦法安裝此應用程式」；改選 **「建立捷徑」** 即可 100% 成功並完整套用正式麥克風圖示。

---

## 為何不會影響實體音響？（音響保護機制）

許多人安裝 VB-Audio Virtual Cable 後會遇到「電腦喇叭突然沒聲音」，原因是 Windows 有時會自動將系統**預設播放裝置**切換成虛擬的 `CABLE Input`。AirMic 從兩層面徹底杜絕這個問題：

1. **獨立通道直寫，絕不更動預設喇叭**：使用 `winmm.dll`（`waveOutOpen`）直接以裝置 ID 將語音寫入 `CABLE Input`，完全不修改 Windows 預設播放裝置，音樂、影片與遊戲聲音繼續從你的實體喇叭／耳機播出。
2. **即時「音響保護」監控與一鍵恢復**：內建 `AudioOutputGuard` 透過 Core Audio COM 唯讀監控系統預設輸出：
   - **安全狀態（綠色）**：顯示目前正常運作的實體音響名稱，不做任何系統修改。
   - **異常警示（橘／紅色）**：若系統或驅動意外將預設播放切換到虛擬裝置，立即警示並提供 **「一鍵恢復實體音響」** 按鈕（系統匣右鍵選單亦提供相同功能）。

---

## 專案目錄結構

```text
.
├── src/
│   ├── Program.cs                  # 程式進入點、單一實例喚起、--smoke-test / --screenshot
│   ├── Shared/
│   │   └── Contracts.cs            # 跨模組共享契約（namespace AirMic）
│   ├── Audio/
│   │   ├── JitterBuffer.cs         # 48kHz 環狀抗抖動緩衝、增益截斷、4ms 防爆音淡入淡出
│   │   ├── WaveOutBridge.cs        # winmm.dll 背景直寫虛擬麥克風驅動
│   │   ├── AudioOutputGuard.cs     # Core Audio COM 實體音響保護與一鍵恢復
│   │   └── MicCaptureMonitor.cs    # WASAPI 事件驅動 Win+H / 錄音工作階段自動聯動偵測
│   ├── Server/
│   │   ├── CertHelper.cs           # 區域網路 IP 偵測與免管理員自簽憑證快取管理
│   │   └── MicHttpsServer.cs       # TcpListener + SslStream 本地 HTTPS 與 RFC 6455 WebSocket
│   └── UI/
│       ├── Localization.cs         # 強制預設繁體中文（zh-TW）與即時中英切換
│       ├── ConfigStore.cs          # config.json 讀寫持久化
│       ├── QrCodeGenerator.cs      # 純 C# 5.0 ISO/IEC 18004 QR Code 編碼器
│       └── MainForm.cs             # 深色極簡卡片式 WinForms 介面與系統匣常駐
├── mobile-web/                     # Android Chrome 行動端靜態資源
│   ├── index.html / style.css / app.js / pcm-processor.js / manifest.json / sw.js
│   └── icons/                      # 跨端統一現代麥克風圖示（SVG / 192 / 512 / maskable）
├── scripts/
│   ├── build.ps1                   # 免 SDK 單鍵建置腳本（含 .ico 產生與嵌入）
│   └── generate-cert.ps1           # CurrentUser 免管理員自簽憑證腳本（附 OpenSSL 備援）
├── tests/
│   ├── RunTests.cs                 # 9 項完整自動化單元與端對端測試（嚴格 C# 5.0）
│   └── run-tests.ps1               # 一鍵編譯與執行測試腳本
├── docs/
│   ├── ui-preview.png              # 桌面介面繁體中文實機截圖
│   └── ui-preview-en.png           # 桌面介面英文實機截圖
├── README.md                       # 英文主說明文件
├── README.zh-TW.md                 # 繁體中文說明文件
└── .gitignore                      # 忽略建置產物、本機憑證私鑰（*.pfx）與 config.json
```

---

## 建置與自動化測試

### 建置執行檔
```powershell
powershell -ExecutionPolicy Bypass -File scripts\build.ps1
```

### 執行 9 項自動化測試
```powershell
powershell -ExecutionPolicy Bypass -File tests\run-tests.ps1
```

測試涵蓋範圍：
1. `Localization_DefaultZhTwOnEnUsAndSwitching`：強制在 `en-US` 執行緒文化下驗證預設語言仍為 `zh-TW`（`AirMic 隨身麥克風`）且中英即時切換正常。
2. `JitterBuffer_PushPullUnderrunOverflowGainMuteRms`：48 kHz Int16 PCM 寫讀、Underrun 補零、240 ms 溢位丟棄最舊音框、Gain 飽和截斷、Mute 與 RMS 音量計算。
3. `JitterBuffer_MuteToUnmuteClearsOldBufferAndFadesIn`：靜音切回開麥時清空殘留舊音訊，並套用 4 ms（192 samples）嚴格單調淡入防爆音。
4. `MicCaptureMonitor_TriggerRulesAndReadOnlyDeviceCheck`：驗證 `Off`、`VoiceTypingOnly`（白名單 `TextInputHost`/`VoiceAccess`/`InputApp`）、`AnyCaptureApp`（排除系統設定與 `AirMic` 本身），以及本機唯讀掛載 `CABLE Output`。
5. `QrCodeGenerator_GeneratesValidSquareBitmap`：驗證產生含白邊靜默區的有效正方形 QR Code 點陣圖。
6. `MicHttpsServer_EndToEndHttpsAndRfc6455WebSocket`：本機自簽 HTTPS `GET /` 繁中首頁、RFC 6455 `/ws` 握手、JSON `ping`→`pong`、控制幀 `0x9`→`0xA` 及 440 Hz 1920 B 遮罩二進位 PCM 精確還原。
7. `MicHttpsServer_PwaAssetsAndPathTraversalDefense`：驗證 `/manifest.json`（含 `"id": "/"`、PNG 圖示置前、`AirMic` 名稱）、`/icons/icon-192.png`、`/icons/icon.svg`、`/sw.js` MIME 與路徑遍歷防禦（`403/404`）。
8. `MicHttpsServer_RemotePttArmedAndReconnectSync`：驗證 `armed` 狀態回報、`SendRemotePtt` 下發、斷線重置與手機重連後自動補發目前聯動狀態。
9. `AudioOutputGuard_ReadOnlyCheckDetectsVirtualAndDefault`：唯讀驗證偵測 `VB-Audio Virtual Cable` 與目前實體預設喇叭，且絕不更動系統設定。

---

## 常見問題排解（FAQ）

<details>
<summary><strong>1. 為什麼 Windows 語音輸入（<code>Win + H</code>）會變成簡體中文？如何改為繁體中文？</strong></summary>

AirMic 只傳輸純語音，文字辨識完全由 Windows 語音輸入當下的輸入法語言決定。若系統作用中的鍵盤是簡體中文就會輸出簡體字，請依以下步驟切換為繁體中文：
1. 開啟 Windows **Settings（設定）** → **Time & language（時間與語言）** → **Language & region（語言與地區）**。
2. 點選 **Add a language（新增語言）**，新增 **Chinese (Traditional, Taiwan)／中文（繁體，台灣）**，並務必於其 `Language options` 下載 **Speech（語音）** 套件與繁體中文注音鍵盤。
3. 回到要輸入的視窗，按下 **`Win + Space`** 切換至 **繁體中文（台灣）注音輸入法**。
4. 再按 **`Win + H`** 說話，即可準確輸出繁體中文（於 Antigravity 輸入框內亦同）。
</details>

<details>
<summary><strong>2. 看不到 <code>CABLE Input</code> 或顯示「未啟用虛擬麥克風（已停用）」怎麼辦？</strong></summary>

若過去曾為了避免喇叭無聲而在 Windows 音效設定中手動停用 VB-Audio Virtual Cable，請按 `Win + R` 輸入 `mmsys.cpl` 開啟「聲音」視窗：
- 於 **「播放」** 分頁空白處按右鍵勾選「顯示已停用的裝置」，對 `CABLE Input (VB-Audio Virtual Cable)` 按右鍵 **啟用**（注意：**不要**設為預設裝置，保留原本的實體喇叭為預設裝置）。
- 於 **「錄製」** 分頁對 `CABLE Output (VB-Audio Virtual Cable)` 按右鍵 **啟用** 並設為預設裝置。
- 回到 AirMic 點選「虛擬麥克風輸出」旁的重新整理按鈕即可自動選取。
</details>

<details>
<summary><strong>3. 手機掃碼後網頁打不開或連線逾時？</strong></summary>

- 確認手機與電腦連至同一個 Wi-Fi 網段（部分路由器訪客網路會啟用 AP 隔離，請切回主 Wi-Fi）。
- 確認 Windows 防火牆已允許 `AirMic.exe` 通過私人網路（預設連接埠 `8443`）。
</details>

<details>
<summary><strong>4. 電腦端看得到音量條跳動，但通訊軟體或 <code>Win + H</code> 沒收到聲音？</strong></summary>

- 確認 Windows「設定 → 系統 → 音效 → 輸入」已選擇 `CABLE Output (VB-Audio Virtual Cable)` 且未被靜音。
- 若目標軟體（如 Discord、Teams、OBS）獨立管理麥克風裝置，請於該軟體設定中手動選取 `CABLE Output`。
</details>
