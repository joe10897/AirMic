using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PortableMic
{
    public class MainForm : Form
    {
        private const string UiFontName = "Microsoft JhengHei UI";

        private static readonly Color ColorBg = Color.FromArgb(18, 20, 26);
        private static readonly Color ColorCard = Color.FromArgb(27, 31, 41);
        private static readonly Color ColorCardBorder = Color.FromArgb(44, 51, 68);
        private static readonly Color ColorCardWarnBg = Color.FromArgb(46, 28, 24);
        private static readonly Color ColorCardWarnBorder = Color.FromArgb(239, 68, 68);
        private static readonly Color ColorAccent = Color.FromArgb(59, 130, 246);
        private static readonly Color ColorAccentHover = Color.FromArgb(79, 148, 255);
        private static readonly Color ColorGreen = Color.FromArgb(34, 197, 94);
        private static readonly Color ColorGreenBg = Color.FromArgb(20, 51, 34);
        private static readonly Color ColorAmber = Color.FromArgb(245, 158, 11);
        private static readonly Color ColorAmberBg = Color.FromArgb(51, 37, 16);
        private static readonly Color ColorSky = Color.FromArgb(56, 189, 248);
        private static readonly Color ColorSkyBg = Color.FromArgb(18, 43, 62);
        private static readonly Color ColorRed = Color.FromArgb(239, 68, 68);
        private static readonly Color ColorRedBg = Color.FromArgb(56, 23, 27);
        private static readonly Color ColorTextPrimary = Color.FromArgb(243, 244, 246);
        private static readonly Color ColorTextSecondary = Color.FromArgb(156, 163, 175);
        private static readonly Color ColorTextMuted = Color.FromArgb(115, 124, 142);
        private static readonly Color ColorSurfaceDark = Color.FromArgb(19, 22, 30);

        private readonly ConfigStore _configStore;
        private readonly AppConfig _config;
        private readonly IAudioBridge _audioBridge;
        private readonly IAudioOutputGuard _audioGuard;
        private readonly IMicServer _micServer;
        private readonly IMicCaptureMonitor _captureMonitor;
        private readonly string _webRootPath;
        private readonly string _certPath;
        private readonly bool _skipBackgroundStart;

        private bool _allowExit;
        private bool _shownMinimizeTip;
        private bool _isLoadingDevices;
        private bool _isUpdatingAutoUi;
        private bool _serverError;
        private string _serverErrorText;
        private ClientStatusInfo _clientStatus;
        private GuardStatus _lastGuardStatus;
        private MicActivityInfo _lastMicActivity;
        private AutoTriggerMode _lastActiveScope;
        private bool _remotePttRequested;
        private string _remotePttReason;
        private string _restoreFeedback;
        private bool _restoreFeedbackIsError;
        private DateTime _copyFeedbackUntil;
        private List<AudioDeviceInfo> _devices;

        // Top bar
        private PictureBox _emblemBox;
        private Label _titleLabel;
        private Label _subtitleLabel;
        private LanguageToggleControl _langToggle;

        // Connection card
        private RoundedPanel _connCard;
        private Label _connTitleLabel;
        private StatusPillControl _statusPill;
        private RoundedPanel _qrFrame;
        private PictureBox _qrPictureBox;
        private Label _urlLabel;
        private RoundedButton _copyUrlButton;
        private Label _httpsTipLabel;

        // Mic control card
        private RoundedPanel _micCard;
        private Label _micTitleLabel;
        private Label _micStateLabel;
        private VuMeterControl _vuMeter;
        private RoundedButton _muteButton;
        private Label _gainCaptionLabel;
        private Label _gainValueLabel;
        private DarkGainSlider _gainSlider;
        private Label _outputDeviceLabel;
        private ComboBox _deviceComboBox;
        private RoundedButton _refreshDevicesButton;
        private CheckBox _autoTriggerCheck;
        private ScopeToggleControl _autoScopeToggle;

        // Audio Output Guard card
        private RoundedPanel _guardCard;
        private Label _guardTitleLabel;
        private Label _guardStatusLabel;
        private Label _guardDetailLabel;
        private RoundedButton _restoreSpeakerButton;

        // Footer
        private CheckBox _minimizeToTrayCheck;

        // Tray
        private NotifyIcon _trayIcon;
        private ContextMenuStrip _trayMenu;
        private ToolStripMenuItem _trayShowItem;
        private ToolStripMenuItem _trayMuteItem;
        private ToolStripMenuItem _trayAutoTriggerItem;
        private ToolStripMenuItem _trayRestoreItem;
        private ToolStripMenuItem _trayExitItem;
        private Icon _appIcon;
        private IntPtr _appIconHandle;

        // Timers & tooltips
        private Timer _vuTimer;
        private Timer _guardTimer;
        private ToolTip _toolTip;

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool DestroyIcon(IntPtr handle);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private void ApplyDarkTitleBar()
        {
            try
            {
                int useDark = 1;
                // DWMWA_USE_IMMERSIVE_DARK_MODE = 20 (Win10 2004+ / Win11), fallback 19 (older Win10)
                if (DwmSetWindowAttribute(this.Handle, 20, ref useDark, Marshal.SizeOf(typeof(int))) != 0)
                {
                    DwmSetWindowAttribute(this.Handle, 19, ref useDark, Marshal.SizeOf(typeof(int)));
                }
            }
            catch
            {
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyDarkTitleBar();
        }

        public MainForm(
            ConfigStore configStore,
            AppConfig config,
            IAudioBridge audioBridge,
            IAudioOutputGuard audioGuard,
            IMicServer micServer,
            string webRootPath,
            string certPath,
            bool skipBackgroundStart)
            : this(configStore, config, audioBridge, audioGuard, micServer, null, webRootPath, certPath, skipBackgroundStart)
        {
        }

        public MainForm(
            ConfigStore configStore,
            AppConfig config,
            IAudioBridge audioBridge,
            IAudioOutputGuard audioGuard,
            IMicServer micServer,
            IMicCaptureMonitor captureMonitor,
            string webRootPath,
            string certPath,
            bool skipBackgroundStart)
        {
            _configStore = configStore;
            _config = config ?? ConfigStore.CreateDefault();
            _audioBridge = audioBridge;
            _audioGuard = audioGuard;
            _micServer = micServer;
            _captureMonitor = captureMonitor;
            _webRootPath = webRootPath;
            _certPath = certPath;
            _skipBackgroundStart = skipBackgroundStart;

            _clientStatus = new ClientStatusInfo();
            _devices = new List<AudioDeviceInfo>();
            _copyFeedbackUntil = DateTime.MinValue;
            _serverErrorText = string.Empty;
            _restoreFeedback = string.Empty;
            _remotePttReason = "Win+H";

            AutoTriggerMode configuredMode = GetConfiguredAutoTriggerMode();
            _lastActiveScope = configuredMode == AutoTriggerMode.AnyCaptureApp
                ? AutoTriggerMode.AnyCaptureApp
                : AutoTriggerMode.VoiceTypingOnly;

            Localization.SetLanguage(_config.Language);
            Localization.LanguageChanged += OnLanguageChanged;

            InitializeIcons();
            InitializeLayout();
            InitializeTray();
            ApplyLocalization();
            WireEvents();
            StartTimers();
        }

        private void InitializeIcons()
        {
            _appIcon = LoadUnifiedAppIcon(out _appIconHandle);
            if (_appIcon != null)
            {
                this.Icon = _appIcon;
            }
        }

        private Bitmap LoadUnifiedEmblemBitmap(int size)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(_webRootPath))
                {
                    string pngPath = System.IO.Path.Combine(System.IO.Path.Combine(_webRootPath, "icons"), "icon-192.png");
                    if (System.IO.File.Exists(pngPath))
                    {
                        using (Image src = Image.FromFile(pngPath))
                        {
                            Bitmap resized = new Bitmap(size, size, PixelFormat.Format32bppArgb);
                            using (Graphics g = Graphics.FromImage(resized))
                            {
                                g.SmoothingMode = SmoothingMode.AntiAlias;
                                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                                g.DrawImage(src, 0, 0, size, size);
                            }
                            return resized;
                        }
                    }
                }
            }
            catch
            {
            }
            return CreateMicrophoneBitmap(size, ColorAccent, Color.White);
        }

        private Icon LoadUnifiedAppIcon(out IntPtr iconHandle)
        {
            iconHandle = IntPtr.Zero;
            try
            {
                using (Bitmap bmp = LoadUnifiedEmblemBitmap(32))
                {
                    iconHandle = bmp.GetHicon();
                    return Icon.FromHandle(iconHandle);
                }
            }
            catch
            {
                return CreateMicrophoneIcon(ColorAccent, Color.White, out iconHandle);
            }
        }

        private void InitializeLayout()
        {
            this.SuspendLayout();

            this.Text = Localization.Get("AppTitle");
            this.BackColor = ColorBg;
            this.ForeColor = ColorTextPrimary;
            this.Font = new Font(UiFontName, 9F, FontStyle.Regular);
            this.FormBorderStyle = FormBorderStyle.FixedSingle;
            this.MaximizeBox = false;
            this.StartPosition = FormStartPosition.CenterScreen;
            this.DoubleBuffered = true;

            _toolTip = new ToolTip();
            _toolTip.InitialDelay = 250;
            _toolTip.AutoPopDelay = 5000;

            // --- TOP BAR ---
            _emblemBox = new PictureBox();
            _emblemBox.Location = new Point(16, 15);
            _emblemBox.Size = new Size(30, 30);
            _emblemBox.SizeMode = PictureBoxSizeMode.Zoom;
            _emblemBox.BackColor = Color.Transparent;
            _emblemBox.Image = LoadUnifiedEmblemBitmap(32);
            this.Controls.Add(_emblemBox);

            _titleLabel = new Label();
            _titleLabel.Location = new Point(52, 11);
            _titleLabel.Size = new Size(195, 24);
            _titleLabel.Font = new Font(UiFontName, 12.5F, FontStyle.Bold);
            _titleLabel.ForeColor = ColorTextPrimary;
            _titleLabel.BackColor = Color.Transparent;
            this.Controls.Add(_titleLabel);

            _subtitleLabel = new Label();
            _subtitleLabel.Location = new Point(53, 35);
            _subtitleLabel.Size = new Size(195, 16);
            _subtitleLabel.Font = new Font(UiFontName, 8F, FontStyle.Regular);
            _subtitleLabel.ForeColor = ColorTextMuted;
            _subtitleLabel.BackColor = Color.Transparent;
            this.Controls.Add(_subtitleLabel);

            _langToggle = new LanguageToggleControl();
            _langToggle.Location = new Point(268, 16);
            _langToggle.Size = new Size(92, 28);
            _langToggle.Font = new Font(UiFontName, 8.5F, FontStyle.Bold);
            _langToggle.LanguageSelected += OnLanguageToggleClicked;
            this.Controls.Add(_langToggle);

            // --- CARD 1: CONNECTION CARD ---
            _connCard = new RoundedPanel();
            _connCard.Location = new Point(16, 60);
            _connCard.Size = new Size(344, 266);
            _connCard.FillColor = ColorCard;
            _connCard.BorderColor = ColorCardBorder;
            _connCard.CornerRadius = 12;
            this.Controls.Add(_connCard);

            _connTitleLabel = new Label();
            _connTitleLabel.Location = new Point(14, 12);
            _connTitleLabel.Size = new Size(106, 20);
            _connTitleLabel.Font = new Font(UiFontName, 9.5F, FontStyle.Bold);
            _connTitleLabel.ForeColor = ColorTextPrimary;
            _connTitleLabel.BackColor = Color.Transparent;
            _connCard.Controls.Add(_connTitleLabel);

            _statusPill = new StatusPillControl();
            _statusPill.Location = new Point(122, 10);
            _statusPill.Size = new Size(208, 24);
            _statusPill.Font = new Font(UiFontName, 8F, FontStyle.Bold);
            _connCard.Controls.Add(_statusPill);

            _qrFrame = new RoundedPanel();
            _qrFrame.Location = new Point(96, 42);
            _qrFrame.Size = new Size(152, 152);
            _qrFrame.FillColor = Color.White;
            _qrFrame.BorderColor = Color.FromArgb(225, 229, 238);
            _qrFrame.CornerRadius = 10;
            _connCard.Controls.Add(_qrFrame);

            _qrPictureBox = new PictureBox();
            _qrPictureBox.Location = new Point(6, 6);
            _qrPictureBox.Size = new Size(140, 140);
            _qrPictureBox.SizeMode = PictureBoxSizeMode.Zoom;
            _qrPictureBox.BackColor = Color.White;
            _qrFrame.Controls.Add(_qrPictureBox);

            _urlLabel = new Label();
            _urlLabel.Location = new Point(14, 204);
            _urlLabel.Size = new Size(236, 28);
            _urlLabel.Font = new Font("Consolas", 9F, FontStyle.Regular);
            _urlLabel.ForeColor = Color.FromArgb(147, 197, 253);
            _urlLabel.BackColor = ColorSurfaceDark;
            _urlLabel.TextAlign = ContentAlignment.MiddleCenter;
            _urlLabel.Cursor = Cursors.Hand;
            _urlLabel.Click += OnCopyUrlClicked;
            _connCard.Controls.Add(_urlLabel);

            _copyUrlButton = new RoundedButton();
            _copyUrlButton.Location = new Point(256, 204);
            _copyUrlButton.Size = new Size(74, 28);
            _copyUrlButton.Font = new Font(UiFontName, 8.2F, FontStyle.Bold);
            _copyUrlButton.FillColor = Color.FromArgb(37, 45, 61);
            _copyUrlButton.HoverColor = Color.FromArgb(51, 62, 84);
            _copyUrlButton.ForeColor = ColorTextPrimary;
            _copyUrlButton.CornerRadius = 7;
            _copyUrlButton.Click += OnCopyUrlClicked;
            _connCard.Controls.Add(_copyUrlButton);

            _httpsTipLabel = new Label();
            _httpsTipLabel.Location = new Point(14, 239);
            _httpsTipLabel.Size = new Size(316, 18);
            _httpsTipLabel.Font = new Font(UiFontName, 8F, FontStyle.Regular);
            _httpsTipLabel.ForeColor = Color.FromArgb(226, 180, 95);
            _httpsTipLabel.BackColor = Color.Transparent;
            _httpsTipLabel.TextAlign = ContentAlignment.MiddleCenter;
            _connCard.Controls.Add(_httpsTipLabel);

            // --- CARD 2: MIC CONTROL CARD ---
            _micCard = new RoundedPanel();
            _micCard.Location = new Point(16, 336);
            _micCard.Size = new Size(344, 188);
            _micCard.FillColor = ColorCard;
            _micCard.BorderColor = ColorCardBorder;
            _micCard.CornerRadius = 12;
            this.Controls.Add(_micCard);

            _micTitleLabel = new Label();
            _micTitleLabel.Location = new Point(14, 11);
            _micTitleLabel.Size = new Size(160, 20);
            _micTitleLabel.Font = new Font(UiFontName, 9.5F, FontStyle.Bold);
            _micTitleLabel.ForeColor = ColorTextPrimary;
            _micTitleLabel.BackColor = Color.Transparent;
            _micCard.Controls.Add(_micTitleLabel);

            _micStateLabel = new Label();
            _micStateLabel.Location = new Point(200, 11);
            _micStateLabel.Size = new Size(130, 20);
            _micStateLabel.Font = new Font(UiFontName, 8.5F, FontStyle.Bold);
            _micStateLabel.ForeColor = ColorGreen;
            _micStateLabel.BackColor = Color.Transparent;
            _micStateLabel.TextAlign = ContentAlignment.MiddleRight;
            _micCard.Controls.Add(_micStateLabel);

            _vuMeter = new VuMeterControl();
            _vuMeter.Location = new Point(14, 36);
            _vuMeter.Size = new Size(316, 14);
            _micCard.Controls.Add(_vuMeter);

            _muteButton = new RoundedButton();
            _muteButton.Location = new Point(14, 60);
            _muteButton.Size = new Size(98, 32);
            _muteButton.Font = new Font(UiFontName, 9F, FontStyle.Bold);
            _muteButton.FillColor = Color.FromArgb(37, 45, 61);
            _muteButton.HoverColor = Color.FromArgb(51, 62, 84);
            _muteButton.ForeColor = ColorTextPrimary;
            _muteButton.CornerRadius = 8;
            _muteButton.Click += OnMuteToggleClicked;
            _micCard.Controls.Add(_muteButton);

            _gainCaptionLabel = new Label();
            _gainCaptionLabel.Location = new Point(122, 56);
            _gainCaptionLabel.Size = new Size(120, 16);
            _gainCaptionLabel.Font = new Font(UiFontName, 8F, FontStyle.Regular);
            _gainCaptionLabel.ForeColor = ColorTextSecondary;
            _gainCaptionLabel.BackColor = Color.Transparent;
            _micCard.Controls.Add(_gainCaptionLabel);

            _gainValueLabel = new Label();
            _gainValueLabel.Location = new Point(268, 56);
            _gainValueLabel.Size = new Size(62, 16);
            _gainValueLabel.Font = new Font(UiFontName, 8.2F, FontStyle.Bold);
            _gainValueLabel.ForeColor = ColorTextPrimary;
            _gainValueLabel.BackColor = Color.Transparent;
            _gainValueLabel.TextAlign = ContentAlignment.MiddleRight;
            _micCard.Controls.Add(_gainValueLabel);

            _gainSlider = new DarkGainSlider();
            _gainSlider.Location = new Point(122, 74);
            _gainSlider.Size = new Size(208, 20);
            _gainSlider.MinPercent = 50;
            _gainSlider.MaxPercent = 200;
            _gainSlider.ValuePercent = (int)Math.Round(_config.Gain * 100f);
            _gainSlider.ValueChanged += OnGainSliderChanged;
            _micCard.Controls.Add(_gainSlider);

            _outputDeviceLabel = new Label();
            _outputDeviceLabel.Location = new Point(14, 100);
            _outputDeviceLabel.Size = new Size(260, 16);
            _outputDeviceLabel.Font = new Font(UiFontName, 8F, FontStyle.Regular);
            _outputDeviceLabel.ForeColor = ColorTextSecondary;
            _outputDeviceLabel.BackColor = Color.Transparent;
            _micCard.Controls.Add(_outputDeviceLabel);

            _deviceComboBox = new ComboBox();
            _deviceComboBox.Location = new Point(14, 118);
            _deviceComboBox.Size = new Size(282, 26);
            _deviceComboBox.Font = new Font(UiFontName, 8.5F, FontStyle.Regular);
            _deviceComboBox.DropDownStyle = ComboBoxStyle.DropDownList;
            _deviceComboBox.FlatStyle = FlatStyle.Flat;
            _deviceComboBox.BackColor = ColorSurfaceDark;
            _deviceComboBox.ForeColor = ColorTextPrimary;
            _deviceComboBox.SelectedIndexChanged += OnDeviceSelected;
            _micCard.Controls.Add(_deviceComboBox);

            _refreshDevicesButton = new RoundedButton();
            _refreshDevicesButton.Location = new Point(302, 118);
            _refreshDevicesButton.Size = new Size(28, 25);
            _refreshDevicesButton.Font = new Font(UiFontName, 9.5F, FontStyle.Bold);
            _refreshDevicesButton.Text = "↻";
            _refreshDevicesButton.FillColor = Color.FromArgb(37, 45, 61);
            _refreshDevicesButton.HoverColor = Color.FromArgb(51, 62, 84);
            _refreshDevicesButton.ForeColor = ColorTextPrimary;
            _refreshDevicesButton.CornerRadius = 6;
            _refreshDevicesButton.Click += OnRefreshDevicesClicked;
            _micCard.Controls.Add(_refreshDevicesButton);

            _autoTriggerCheck = new CheckBox();
            _autoTriggerCheck.Location = new Point(14, 154);
            _autoTriggerCheck.Size = new Size(158, 22);
            _autoTriggerCheck.Font = new Font(UiFontName, 8.2F, FontStyle.Regular);
            _autoTriggerCheck.ForeColor = ColorTextPrimary;
            _autoTriggerCheck.BackColor = Color.Transparent;
            _autoTriggerCheck.Checked = GetConfiguredAutoTriggerMode() != AutoTriggerMode.Off;
            _autoTriggerCheck.CheckedChanged += OnAutoTriggerCheckChanged;
            _micCard.Controls.Add(_autoTriggerCheck);

            _autoScopeToggle = new ScopeToggleControl();
            _autoScopeToggle.Location = new Point(176, 152);
            _autoScopeToggle.Size = new Size(154, 24);
            _autoScopeToggle.Font = new Font(UiFontName, 7.8F, FontStyle.Bold);
            _autoScopeToggle.IsVoiceTypingOnly = _lastActiveScope != AutoTriggerMode.AnyCaptureApp;
            _autoScopeToggle.IsInteractive = _autoTriggerCheck.Checked;
            _autoScopeToggle.ScopeSelected += OnAutoScopeSelected;
            _micCard.Controls.Add(_autoScopeToggle);

            // --- CARD 3: AUDIO OUTPUT GUARD CARD ---
            _guardCard = new RoundedPanel();
            _guardCard.Location = new Point(16, 534);
            _guardCard.Size = new Size(344, 106);
            _guardCard.FillColor = ColorCard;
            _guardCard.BorderColor = ColorCardBorder;
            _guardCard.CornerRadius = 12;
            this.Controls.Add(_guardCard);

            _guardTitleLabel = new Label();
            _guardTitleLabel.Location = new Point(14, 10);
            _guardTitleLabel.Size = new Size(316, 20);
            _guardTitleLabel.Font = new Font(UiFontName, 9.5F, FontStyle.Bold);
            _guardTitleLabel.ForeColor = ColorTextPrimary;
            _guardTitleLabel.BackColor = Color.Transparent;
            _guardCard.Controls.Add(_guardTitleLabel);

            _guardStatusLabel = new Label();
            _guardStatusLabel.Location = new Point(14, 34);
            _guardStatusLabel.Size = new Size(316, 22);
            _guardStatusLabel.Font = new Font(UiFontName, 8.8F, FontStyle.Bold);
            _guardStatusLabel.ForeColor = ColorGreen;
            _guardStatusLabel.BackColor = Color.Transparent;
            _guardStatusLabel.AutoEllipsis = true;
            _guardCard.Controls.Add(_guardStatusLabel);

            _guardDetailLabel = new Label();
            _guardDetailLabel.Location = new Point(14, 62);
            _guardDetailLabel.Size = new Size(316, 30);
            _guardDetailLabel.Font = new Font(UiFontName, 8F, FontStyle.Regular);
            _guardDetailLabel.ForeColor = ColorTextSecondary;
            _guardDetailLabel.BackColor = Color.Transparent;
            _guardDetailLabel.AutoEllipsis = true;
            _guardCard.Controls.Add(_guardDetailLabel);

            _restoreSpeakerButton = new RoundedButton();
            _restoreSpeakerButton.Location = new Point(14, 62);
            _restoreSpeakerButton.Size = new Size(316, 32);
            _restoreSpeakerButton.Font = new Font(UiFontName, 9F, FontStyle.Bold);
            _restoreSpeakerButton.FillColor = ColorRed;
            _restoreSpeakerButton.HoverColor = Color.FromArgb(248, 92, 92);
            _restoreSpeakerButton.ForeColor = Color.White;
            _restoreSpeakerButton.CornerRadius = 8;
            _restoreSpeakerButton.Visible = false;
            _restoreSpeakerButton.Click += OnRestoreSpeakerClicked;
            _guardCard.Controls.Add(_restoreSpeakerButton);

            // --- FOOTER ---
            _minimizeToTrayCheck = new CheckBox();
            _minimizeToTrayCheck.Location = new Point(18, 648);
            _minimizeToTrayCheck.Size = new Size(340, 22);
            _minimizeToTrayCheck.Font = new Font(UiFontName, 8.5F, FontStyle.Regular);
            _minimizeToTrayCheck.ForeColor = ColorTextSecondary;
            _minimizeToTrayCheck.BackColor = Color.Transparent;
            _minimizeToTrayCheck.Checked = _config.MinimizeToTray;
            _minimizeToTrayCheck.CheckedChanged += OnMinimizeToTrayChanged;
            this.Controls.Add(_minimizeToTrayCheck);

            this.AutoScaleDimensions = new SizeF(96F, 96F);
            this.AutoScaleMode = AutoScaleMode.Dpi;
            this.ClientSize = new Size(376, 680);

            this.ResumeLayout(false);
        }

        private void InitializeTray()
        {
            _trayMenu = new ContextMenuStrip();
            _trayMenu.Font = new Font(UiFontName, 9F, FontStyle.Regular);

            _trayShowItem = new ToolStripMenuItem();
            _trayShowItem.Click += OnTrayShowClicked;

            _trayMuteItem = new ToolStripMenuItem();
            _trayMuteItem.Click += OnMuteToggleClicked;

            _trayAutoTriggerItem = new ToolStripMenuItem();
            _trayAutoTriggerItem.Click += OnTrayAutoTriggerToggleClicked;

            _trayRestoreItem = new ToolStripMenuItem();
            _trayRestoreItem.Click += OnRestoreSpeakerClicked;

            _trayExitItem = new ToolStripMenuItem();
            _trayExitItem.Click += OnTrayExitClicked;

            _trayMenu.Items.Add(_trayShowItem);
            _trayMenu.Items.Add(_trayMuteItem);
            _trayMenu.Items.Add(_trayAutoTriggerItem);
            _trayMenu.Items.Add(_trayRestoreItem);
            _trayMenu.Items.Add(new ToolStripSeparator());
            _trayMenu.Items.Add(_trayExitItem);

            _trayIcon = new NotifyIcon();
            _trayIcon.Icon = _appIcon;
            _trayIcon.ContextMenuStrip = _trayMenu;
            _trayIcon.Visible = !_skipBackgroundStart;
            _trayIcon.DoubleClick += OnTrayShowClicked;
        }

        private void WireEvents()
        {
            this.Load += OnFormLoad;
            this.FormClosing += OnFormClosing;

            if (_micServer != null)
            {
                _micServer.ClientStatusChanged += OnClientStatusChanged;
            }
            if (_captureMonitor != null)
            {
                _captureMonitor.CaptureActivityChanged += OnCaptureActivityChanged;
            }
        }

        private void StartTimers()
        {
            _vuTimer = new Timer();
            _vuTimer.Interval = 35;
            _vuTimer.Tick += OnVuTimerTick;
            _vuTimer.Start();

            _guardTimer = new Timer();
            _guardTimer.Interval = 3000;
            _guardTimer.Tick += OnGuardTimerTick;
            _guardTimer.Start();
        }

        private void OnFormLoad(object sender, EventArgs e)
        {
            if (_audioBridge != null)
            {
                _audioBridge.Gain = _config.Gain;
            }
            UpdateGainLabel();
            RefreshOutputDevices(true);
            RefreshGuardStatus();
            StartServerSafe();
            StartCaptureMonitorSafe();
            UpdateConnectionVisuals();
            UpdateMicVisuals();
            UpdateGuardVisuals();
            UpdateTrayTooltip();
        }

        private void StartCaptureMonitorSafe()
        {
            if (_captureMonitor == null || _skipBackgroundStart)
            {
                return;
            }
            try
            {
                _captureMonitor.Mode = GetConfiguredAutoTriggerMode();
                _captureMonitor.Start();
            }
            catch
            {
            }
        }

        private void StartServerSafe()
        {
            if (_micServer == null)
            {
                string fallbackUrl = string.Format("https://127.0.0.1:{0}", _config.Port);
                SetServerUrlVisual(fallbackUrl);
                return;
            }

            if (_skipBackgroundStart)
            {
                string previewIp = "192.168.1.100";
                try
                {
                    string lanIp = CertHelper.GetPrimaryLanIp();
                    if (!string.IsNullOrWhiteSpace(lanIp))
                    {
                        previewIp = lanIp;
                    }
                }
                catch
                {
                }
                SetServerUrlVisual(string.Format("https://{0}:{1}", previewIp, _config.Port));
                return;
            }

            try
            {
                _serverError = false;
                _serverErrorText = string.Empty;
                if (!_micServer.IsRunning)
                {
                    _micServer.Start(_config.Port, _webRootPath, _certPath);
                }
                string url = _micServer.ServerUrl;
                if (string.IsNullOrWhiteSpace(url))
                {
                    string ip = string.IsNullOrWhiteSpace(_micServer.LocalIp) ? "127.0.0.1" : _micServer.LocalIp;
                    int port = _micServer.Port > 0 ? _micServer.Port : _config.Port;
                    url = string.Format("https://{0}:{1}", ip, port);
                }
                SetServerUrlVisual(url);
            }
            catch (Exception ex)
            {
                _serverError = true;
                _serverErrorText = ex.Message;
                string fallbackIp = "127.0.0.1";
                try
                {
                    string detected = CertHelper.GetPrimaryLanIp();
                    if (!string.IsNullOrWhiteSpace(detected))
                    {
                        fallbackIp = detected;
                    }
                }
                catch
                {
                }
                SetServerUrlVisual(string.Format("https://{0}:{1}", fallbackIp, _config.Port));
            }
        }

        private void SetServerUrlVisual(string url)
        {
            _urlLabel.Text = url;
            _toolTip.SetToolTip(_urlLabel, url);

            try
            {
                int qrTargetSize = Math.Max(140, Math.Min(_qrPictureBox.Width, _qrPictureBox.Height));
                Bitmap qrBmp = QrCodeGenerator.GenerateBitmap(url, qrTargetSize);
                Image oldImage = _qrPictureBox.Image;
                _qrPictureBox.Image = qrBmp;
                if (oldImage != null)
                {
                    oldImage.Dispose();
                }
            }
            catch
            {
                // Keep empty frame if URL exceeds QR capacity
            }
        }

        private void RefreshOutputDevices(bool autoStart)
        {
            if (_audioBridge == null)
            {
                return;
            }

            _isLoadingDevices = true;
            try
            {
                List<AudioDeviceInfo> listed = _audioBridge.ListOutputDevices() ?? new List<AudioDeviceInfo>();
                _devices = new List<AudioDeviceInfo>();
                _deviceComboBox.Items.Clear();

                if (listed.Count == 0)
                {
                    AudioDeviceInfo emptyPlaceholder = new AudioDeviceInfo();
                    emptyPlaceholder.WaveOutId = -1;
                    emptyPlaceholder.Name = Localization.Get("NoVirtualDevice");
                    _devices.Add(emptyPlaceholder);
                    _deviceComboBox.Items.Add(emptyPlaceholder);
                    _deviceComboBox.SelectedIndex = 0;
                    _deviceComboBox.Enabled = false;
                    if (_audioBridge.IsRunning)
                    {
                        _audioBridge.Stop();
                    }
                    return;
                }

                bool hasActiveVirtual = false;
                for (int i = 0; i < listed.Count; i++)
                {
                    if (listed[i] != null && listed[i].IsVirtual)
                    {
                        hasActiveVirtual = true;
                        break;
                    }
                }

                if (!hasActiveVirtual)
                {
                    // Insert safe placeholder first so we NEVER auto-route phone mic to a physical speaker
                    AudioDeviceInfo placeholder = new AudioDeviceInfo();
                    placeholder.WaveOutId = -1;
                    placeholder.IsVirtual = false;
                    placeholder.Name = Localization.Get("NoActiveVirtualDevice");
                    _devices.Add(placeholder);
                    _deviceComboBox.Items.Add(placeholder);
                }

                int preferredVirtualIndex = -1;
                int firstVirtualIndex = -1;

                for (int i = 0; i < listed.Count; i++)
                {
                    AudioDeviceInfo dev = listed[i];
                    if (dev == null)
                    {
                        continue;
                    }
                    int listIdx = _devices.Count;
                    _devices.Add(dev);
                    _deviceComboBox.Items.Add(dev);

                    if (dev.IsVirtual)
                    {
                        if (firstVirtualIndex < 0)
                        {
                            firstVirtualIndex = listIdx;
                        }
                        if (!string.IsNullOrWhiteSpace(_config.TargetVirtualDeviceName) &&
                            string.Equals(dev.Name, _config.TargetVirtualDeviceName, StringComparison.OrdinalIgnoreCase))
                        {
                            preferredVirtualIndex = listIdx;
                        }
                    }
                }

                _deviceComboBox.Enabled = true;

                if (hasActiveVirtual)
                {
                    int chosenIndex = preferredVirtualIndex >= 0 ? preferredVirtualIndex : firstVirtualIndex;
                    _deviceComboBox.SelectedIndex = chosenIndex;

                    if (autoStart && chosenIndex >= 0 && chosenIndex < _devices.Count)
                    {
                        StartSelectedAudioDevice(_devices[chosenIndex]);
                    }
                }
                else
                {
                    // Keep placeholder selected and audio bridge stopped until user enables VB-Cable or explicitly chooses
                    _deviceComboBox.SelectedIndex = 0;
                    if (_audioBridge.IsRunning)
                    {
                        _audioBridge.Stop();
                    }
                }
            }
            catch
            {
            }
            finally
            {
                _isLoadingDevices = false;
            }
        }

        private void StartSelectedAudioDevice(AudioDeviceInfo device)
        {
            if (_audioBridge == null)
            {
                return;
            }

            if (device == null || device.WaveOutId < 0)
            {
                try
                {
                    if (_audioBridge.IsRunning)
                    {
                        _audioBridge.Stop();
                    }
                }
                catch
                {
                }
                UpdateMicVisuals();
                return;
            }

            try
            {
                _audioBridge.Start(device.WaveOutId);
                _audioBridge.Gain = _config.Gain;
                if (device.IsVirtual)
                {
                    _config.TargetVirtualDeviceName = device.Name;
                    if (_configStore != null)
                    {
                        _configStore.Save(_config);
                    }
                }
                NotifyServerStatus();
            }
            catch
            {
            }
            UpdateMicVisuals();
        }

        private void RefreshGuardStatus()
        {
            if (_audioGuard == null)
            {
                return;
            }

            try
            {
                GuardStatus status = _audioGuard.CheckStatus(_config.PreferredPhysicalSpeakerId);
                _lastGuardStatus = status;

                if (status != null && status.IsSafe && !string.IsNullOrWhiteSpace(status.CurrentDefaultId))
                {
                    if (string.IsNullOrWhiteSpace(_config.PreferredPhysicalSpeakerId))
                    {
                        _config.PreferredPhysicalSpeakerId = status.CurrentDefaultId;
                        if (_configStore != null)
                        {
                            _configStore.Save(_config);
                        }
                    }
                }

                UpdateGuardVisuals();
            }
            catch
            {
            }
        }

        private void ApplyLocalization()
        {
            this.Text = Localization.Get("AppTitle");
            _titleLabel.Text = Localization.Get("AppTitle");
            _subtitleLabel.Text = Localization.Get("AppSubtitle");
            _langToggle.IsTraditionalChinese = Localization.IsTraditionalChinese;
            _toolTip.SetToolTip(_langToggle, Localization.Get("LangSwitchTooltip"));

            _connTitleLabel.Text = Localization.Get("SectionConnection");
            _httpsTipLabel.Text = Localization.Get("HttpsTip");
            UpdateCopyButtonText();

            _micTitleLabel.Text = Localization.Get("SectionMic");
            _gainCaptionLabel.Text = Localization.Get("GainLabel");
            _outputDeviceLabel.Text = Localization.Get("OutputDeviceLabel");
            _toolTip.SetToolTip(_refreshDevicesButton, Localization.Get("RefreshTooltip"));
            _autoTriggerCheck.Text = Localization.Get("AutoTriggerCheck");
            _toolTip.SetToolTip(_autoTriggerCheck, Localization.Get("AutoTriggerTooltip"));
            _autoScopeToggle.SetLabels(Localization.Get("AutoScopeWinH"), Localization.Get("AutoScopeAll"));
            _toolTip.SetToolTip(_autoScopeToggle, Localization.Get("AutoScopeTooltip"));
            RefreshDevicePlaceholderText();

            _guardTitleLabel.Text = Localization.Get("SectionGuard");
            _restoreSpeakerButton.Text = Localization.Get("RestoreSpeakerBtn");

            _minimizeToTrayCheck.Text = Localization.Get("MinimizeToTray");

            if (_trayShowItem != null)
            {
                _trayShowItem.Text = Localization.Get("TrayShow");
                _trayRestoreItem.Text = Localization.Get("TrayRestoreSpeaker");
                _trayExitItem.Text = Localization.Get("TrayExit");
            }

            UpdateConnectionVisuals();
            UpdateMicVisuals();
            UpdateGuardVisuals();
            UpdateTrayTooltip();
        }

        private void RefreshDevicePlaceholderText()
        {
            if (_devices == null || _devices.Count == 0 || _deviceComboBox == null || _deviceComboBox.Items.Count == 0)
            {
                return;
            }
            AudioDeviceInfo first = _devices[0];
            if (first != null && first.WaveOutId < 0)
            {
                first.Name = _devices.Count == 1
                    ? Localization.Get("NoVirtualDevice")
                    : Localization.Get("NoActiveVirtualDevice");
                bool prev = _isLoadingDevices;
                _isLoadingDevices = true;
                try
                {
                    int selected = _deviceComboBox.SelectedIndex;
                    _deviceComboBox.Items[0] = first;
                    _deviceComboBox.SelectedIndex = selected;
                }
                finally
                {
                    _isLoadingDevices = prev;
                }
            }
        }

        private void UpdateCopyButtonText()
        {
            bool copiedRecently = DateTime.UtcNow < _copyFeedbackUntil;
            _copyUrlButton.Text = copiedRecently
                ? Localization.Get("UrlCopied")
                : Localization.Get("CopyUrl");
            _copyUrlButton.FillColor = copiedRecently
                ? ColorGreenBg
                : Color.FromArgb(37, 45, 61);
            _copyUrlButton.ForeColor = copiedRecently
                ? ColorGreen
                : ColorTextPrimary;
        }

        private void UpdateConnectionVisuals()
        {
            if (_serverError)
            {
                _statusPill.SetState(Localization.Get("StatusServerError"), ColorRed, ColorRedBg);
                _toolTip.SetToolTip(_statusPill, _serverErrorText);
                return;
            }

            if (_clientStatus != null && _clientStatus.IsConnected)
            {
                int ms = _clientStatus.LatencyMs < 0 ? 0 : _clientStatus.LatencyMs;
                bool pcMuted = _audioBridge != null && _audioBridge.Muted;
                string text;

                if (_remotePttRequested && !pcMuted)
                {
                    if (!_clientStatus.ClientArmed)
                    {
                        text = Localization.Get("StatusTapPhoneToArm");
                        _statusPill.SetState(text, ColorAmber, ColorAmberBg);
                    }
                    else
                    {
                        string reason = string.IsNullOrWhiteSpace(_remotePttReason) ? "Win+H" : _remotePttReason;
                        if (string.Equals(reason, "Win+H", StringComparison.OrdinalIgnoreCase))
                        {
                            text = Localization.Format("StatusAutoPttWinH", ms);
                        }
                        else
                        {
                            text = Localization.Format("StatusAutoPttApp", reason, ms);
                        }
                        _statusPill.SetState(text, ColorGreen, ColorGreenBg);
                    }
                }
                else if (_clientStatus.ClientMuted)
                {
                    text = Localization.Format("StatusConnectedMuted", ms);
                    _statusPill.SetState(text, ColorSky, ColorSkyBg);
                }
                else
                {
                    text = Localization.Format("StatusConnectedLatency", ms);
                    _statusPill.SetState(text, ColorGreen, ColorGreenBg);
                }

                string tip = string.IsNullOrWhiteSpace(_clientStatus.DeviceName)
                    ? text
                    : Localization.Format("StatusConnectedDetail", _clientStatus.DeviceName, ms);
                _toolTip.SetToolTip(_statusPill, tip);
            }
            else
            {
                _statusPill.SetState(Localization.Get("StatusWaiting"), ColorAmber, ColorAmberBg);
                _toolTip.SetToolTip(_statusPill, Localization.Get("StatusWaiting"));
            }
        }

        private void UpdateMicVisuals()
        {
            bool pcMuted = _audioBridge != null && _audioBridge.Muted;
            bool connected = _clientStatus != null && _clientStatus.IsConnected;
            bool clientMuted = connected && _clientStatus.ClientMuted;
            bool autoEnabled = GetConfiguredAutoTriggerMode() != AutoTriggerMode.Off;

            if (pcMuted)
            {
                _micStateLabel.Text = "● " + Localization.Get("MicMuted");
                _micStateLabel.ForeColor = ColorRed;
                _muteButton.Text = Localization.Get("UnmuteBtn");
                _muteButton.FillColor = ColorRed;
                _muteButton.HoverColor = Color.FromArgb(248, 92, 92);
                _muteButton.ForeColor = Color.White;
            }
            else if (connected && _remotePttRequested && !_clientStatus.ClientArmed)
            {
                _micStateLabel.Text = "● " + Localization.Get("MicTapPhoneToArm");
                _micStateLabel.ForeColor = ColorAmber;
                _muteButton.Text = Localization.Get("MuteBtn");
                _muteButton.FillColor = Color.FromArgb(37, 45, 61);
                _muteButton.HoverColor = Color.FromArgb(51, 62, 84);
                _muteButton.ForeColor = ColorTextPrimary;
            }
            else if (connected && _remotePttRequested && _clientStatus.ClientArmed)
            {
                _micStateLabel.Text = "● " + Localization.Get("MicAutoLive");
                _micStateLabel.ForeColor = ColorGreen;
                _muteButton.Text = Localization.Get("MuteBtn");
                _muteButton.FillColor = Color.FromArgb(37, 45, 61);
                _muteButton.HoverColor = Color.FromArgb(51, 62, 84);
                _muteButton.ForeColor = ColorTextPrimary;
            }
            else if (connected && !clientMuted)
            {
                _micStateLabel.Text = "● " + Localization.Get("MicLive");
                _micStateLabel.ForeColor = ColorGreen;
                _muteButton.Text = Localization.Get("MuteBtn");
                _muteButton.FillColor = Color.FromArgb(37, 45, 61);
                _muteButton.HoverColor = Color.FromArgb(51, 62, 84);
                _muteButton.ForeColor = ColorTextPrimary;
            }
            else if (connected && clientMuted)
            {
                _micStateLabel.Text = "● " + Localization.Get("MicPttStandby");
                _micStateLabel.ForeColor = ColorSky;
                _muteButton.Text = Localization.Get("MuteBtn");
                _muteButton.FillColor = Color.FromArgb(37, 45, 61);
                _muteButton.HoverColor = Color.FromArgb(51, 62, 84);
                _muteButton.ForeColor = ColorTextPrimary;
            }
            else
            {
                _micStateLabel.Text = "● " + Localization.Get("MicStandby");
                _micStateLabel.ForeColor = ColorTextSecondary;
                _muteButton.Text = Localization.Get("MuteBtn");
                _muteButton.FillColor = Color.FromArgb(37, 45, 61);
                _muteButton.HoverColor = Color.FromArgb(51, 62, 84);
                _muteButton.ForeColor = ColorTextPrimary;
            }

            if (_trayMuteItem != null)
            {
                _trayMuteItem.Text = pcMuted ? Localization.Get("TrayUnmute") : Localization.Get("TrayMute");
            }
            if (_trayAutoTriggerItem != null)
            {
                _trayAutoTriggerItem.Text = autoEnabled
                    ? Localization.Get("TrayAutoTriggerOn")
                    : Localization.Get("TrayAutoTriggerOff");
            }
        }

        private void UpdateGuardVisuals()
        {
            if (_lastGuardStatus == null)
            {
                _guardCard.FillColor = ColorCard;
                _guardCard.BorderColor = ColorCardBorder;
                _guardStatusLabel.ForeColor = ColorTextSecondary;
                _guardStatusLabel.Text = Localization.Get("GuardChecking");
                _guardDetailLabel.Visible = true;
                _guardDetailLabel.Text = string.Empty;
                _restoreSpeakerButton.Visible = false;
                return;
            }

            if (_lastGuardStatus.IsSafe)
            {
                _guardCard.FillColor = ColorCard;
                _guardCard.BorderColor = ColorCardBorder;
                _guardStatusLabel.ForeColor = ColorGreen;

                string speakerName = string.IsNullOrWhiteSpace(_lastGuardStatus.CurrentDefaultName)
                    ? Localization.Get("GuardNoPhysical")
                    : Localization.Format("GuardSafe", _lastGuardStatus.CurrentDefaultName);
                _guardStatusLabel.Text = "✓ " + speakerName;
                _toolTip.SetToolTip(_guardStatusLabel, speakerName);

                _restoreSpeakerButton.Visible = false;
                _guardDetailLabel.Visible = true;

                if (!string.IsNullOrWhiteSpace(_restoreFeedback))
                {
                    _guardDetailLabel.ForeColor = _restoreFeedbackIsError ? ColorRed : ColorGreen;
                    _guardDetailLabel.Text = _restoreFeedback;
                    _toolTip.SetToolTip(_guardDetailLabel, _restoreFeedback);
                }
                else if (!_lastGuardStatus.HasVirtualMicDriver)
                {
                    _guardDetailLabel.ForeColor = ColorAmber;
                    string hint = Localization.Get("GuardNoDriverHint");
                    _guardDetailLabel.Text = hint;
                    _toolTip.SetToolTip(_guardDetailLabel, hint);
                }
                else if (!string.IsNullOrWhiteSpace(_lastGuardStatus.VirtualTargetName) &&
                    (_lastGuardStatus.VirtualTargetName.IndexOf("已停用", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     _lastGuardStatus.VirtualTargetName.IndexOf("disabled", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    _guardDetailLabel.ForeColor = ColorAmber;
                    string hint = Localization.Get("GuardDriverDisabledHint");
                    _guardDetailLabel.Text = hint;
                    _toolTip.SetToolTip(_guardDetailLabel, hint + " (" + _lastGuardStatus.VirtualTargetName + ")");
                }
                else if (GetConfiguredAutoTriggerMode() != AutoTriggerMode.Off &&
                    _captureMonitor != null && _captureMonitor.IsRunning && !_captureMonitor.CaptureDeviceReady)
                {
                    _guardDetailLabel.ForeColor = ColorAmber;
                    string hint = Localization.Get("CaptureNotReadyHint");
                    _guardDetailLabel.Text = hint;
                    _toolTip.SetToolTip(_guardDetailLabel, hint);
                }
                else if (!string.IsNullOrWhiteSpace(_lastGuardStatus.VirtualTargetName))
                {
                    _guardDetailLabel.ForeColor = ColorTextMuted;
                    string info = string.Format("{0}: {1}",
                        Localization.Get("OutputDeviceLabel"),
                        _lastGuardStatus.VirtualTargetName);
                    _guardDetailLabel.Text = info;
                    _toolTip.SetToolTip(_guardDetailLabel, info);
                }
                else
                {
                    _guardDetailLabel.Text = string.Empty;
                }
            }
            else
            {
                _guardCard.FillColor = ColorCardWarnBg;
                _guardCard.BorderColor = ColorCardWarnBorder;
                _guardStatusLabel.ForeColor = ColorAmber;

                string badName = string.IsNullOrWhiteSpace(_lastGuardStatus.CurrentDefaultName)
                    ? "Virtual Audio"
                    : _lastGuardStatus.CurrentDefaultName;
                string warningText = Localization.Format("GuardHijacked", badName);
                _guardStatusLabel.Text = "⚠ " + warningText;
                _toolTip.SetToolTip(_guardStatusLabel, warningText);

                _guardDetailLabel.Visible = false;
                _restoreSpeakerButton.Visible = true;
            }
        }

        private void UpdateGainLabel()
        {
            _gainValueLabel.Text = string.Format("{0}%", _gainSlider.ValuePercent);
        }

        private void UpdateTrayTooltip()
        {
            if (_trayIcon == null)
            {
                return;
            }

            string tip;
            if (_audioBridge != null && _audioBridge.Muted)
            {
                tip = Localization.Get("TrayTooltipMuted");
            }
            else if (_clientStatus != null && _clientStatus.IsConnected)
            {
                tip = Localization.Format("TrayTooltipConnected", _clientStatus.LatencyMs);
            }
            else
            {
                tip = Localization.Get("TrayTooltipWaiting");
            }

            // NotifyIcon.Text maximum is 63 characters in WinForms
            if (tip.Length > 63)
            {
                tip = tip.Substring(0, 63);
            }
            _trayIcon.Text = tip;
        }

        private void NotifyServerStatus()
        {
            if (_micServer == null || !_micServer.IsRunning)
            {
                return;
            }
            try
            {
                bool muted = _audioBridge != null && _audioBridge.Muted;
                string target = _audioBridge != null ? (_audioBridge.ActiveDeviceName ?? string.Empty) : string.Empty;
                _micServer.SendStatus(muted, target);
            }
            catch
            {
            }
        }

        // --- EVENT HANDLERS ---

        private void OnLanguageChanged()
        {
            if (this.IsDisposed)
            {
                return;
            }
            if (this.InvokeRequired)
            {
                this.BeginInvoke(new Action(ApplyLocalization));
            }
            else
            {
                ApplyLocalization();
            }
        }

        private void OnLanguageToggleClicked(string langCode)
        {
            Localization.SetLanguage(langCode);
            _config.Language = Localization.CurrentLanguage;
            if (_configStore != null)
            {
                _configStore.Save(_config);
            }
        }

        private void OnCopyUrlClicked(object sender, EventArgs e)
        {
            string url = _urlLabel.Text;
            if (string.IsNullOrWhiteSpace(url))
            {
                return;
            }

            try
            {
                Clipboard.SetText(url);
                _copyFeedbackUntil = DateTime.UtcNow.AddSeconds(2.0);
                UpdateCopyButtonText();
            }
            catch
            {
            }
        }

        private void OnMuteToggleClicked(object sender, EventArgs e)
        {
            if (_audioBridge == null)
            {
                return;
            }
            _audioBridge.Muted = !_audioBridge.Muted;

            // PC manual mute is the highest privacy override over auto-trigger
            if (_audioBridge.Muted)
            {
                if (_remotePttRequested)
                {
                    _remotePttRequested = false;
                    SendRemotePttSafe(false, _remotePttReason);
                }
            }
            else if (_lastMicActivity != null && _lastMicActivity.IsActive && GetConfiguredAutoTriggerMode() != AutoTriggerMode.Off)
            {
                ApplyCaptureActivityOnUi(_lastMicActivity);
            }

            UpdateConnectionVisuals();
            UpdateMicVisuals();
            UpdateTrayTooltip();
            NotifyServerStatus();
        }

        private AutoTriggerMode GetConfiguredAutoTriggerMode()
        {
            if (_config == null)
            {
                return AutoTriggerMode.VoiceTypingOnly;
            }
            if (_config.AutoTriggerMode == (int)AutoTriggerMode.Off)
            {
                return AutoTriggerMode.Off;
            }
            if (_config.AutoTriggerMode == (int)AutoTriggerMode.AnyCaptureApp)
            {
                return AutoTriggerMode.AnyCaptureApp;
            }
            return AutoTriggerMode.VoiceTypingOnly;
        }

        private void ApplyAutoTriggerMode(AutoTriggerMode mode)
        {
            if (mode != AutoTriggerMode.Off)
            {
                _lastActiveScope = mode;
            }

            _config.AutoTriggerMode = (int)mode;
            if (_configStore != null)
            {
                _configStore.Save(_config);
            }

            _isUpdatingAutoUi = true;
            try
            {
                bool enabled = mode != AutoTriggerMode.Off;
                _autoTriggerCheck.Checked = enabled;
                _autoScopeToggle.IsInteractive = enabled;
                _autoScopeToggle.IsVoiceTypingOnly = _lastActiveScope != AutoTriggerMode.AnyCaptureApp;
            }
            finally
            {
                _isUpdatingAutoUi = false;
            }

            if (_captureMonitor != null)
            {
                try
                {
                    _captureMonitor.Mode = mode;
                    if (mode == AutoTriggerMode.Off)
                    {
                        if (_remotePttRequested)
                        {
                            _remotePttRequested = false;
                            SendRemotePttSafe(false, _remotePttReason);
                        }
                    }
                    else if (!_skipBackgroundStart && !_captureMonitor.IsRunning)
                    {
                        _captureMonitor.Start();
                    }
                    else if (!_skipBackgroundStart)
                    {
                        _captureMonitor.RefreshNow();
                    }
                }
                catch
                {
                }
            }
            else if (mode == AutoTriggerMode.Off && _remotePttRequested)
            {
                _remotePttRequested = false;
                SendRemotePttSafe(false, _remotePttReason);
            }

            UpdateConnectionVisuals();
            UpdateMicVisuals();
            UpdateGuardVisuals();
        }

        private void OnAutoTriggerCheckChanged(object sender, EventArgs e)
        {
            if (_isUpdatingAutoUi)
            {
                return;
            }
            AutoTriggerMode target = _autoTriggerCheck.Checked
                ? _lastActiveScope
                : AutoTriggerMode.Off;
            ApplyAutoTriggerMode(target);
        }

        private void OnAutoScopeSelected(bool voiceTypingOnly)
        {
            AutoTriggerMode scope = voiceTypingOnly
                ? AutoTriggerMode.VoiceTypingOnly
                : AutoTriggerMode.AnyCaptureApp;
            _lastActiveScope = scope;
            if (_autoTriggerCheck.Checked)
            {
                ApplyAutoTriggerMode(scope);
            }
            else
            {
                _autoScopeToggle.IsVoiceTypingOnly = voiceTypingOnly;
            }
        }

        private void OnTrayAutoTriggerToggleClicked(object sender, EventArgs e)
        {
            bool currentlyEnabled = GetConfiguredAutoTriggerMode() != AutoTriggerMode.Off;
            ApplyAutoTriggerMode(currentlyEnabled ? AutoTriggerMode.Off : _lastActiveScope);
        }

        private void OnCaptureActivityChanged(MicActivityInfo info)
        {
            if (this.IsDisposed)
            {
                return;
            }
            MicActivityInfo snapshot = info ?? new MicActivityInfo();
            if (this.InvokeRequired)
            {
                try
                {
                    this.BeginInvoke(new Action(delegate()
                    {
                        ApplyCaptureActivityOnUi(snapshot);
                    }));
                }
                catch
                {
                }
            }
            else
            {
                ApplyCaptureActivityOnUi(snapshot);
            }
        }

        private void ApplyCaptureActivityOnUi(MicActivityInfo info)
        {
            _lastMicActivity = info;
            AutoTriggerMode mode = GetConfiguredAutoTriggerMode();
            bool shouldActivate = info != null && info.IsActive && mode != AutoTriggerMode.Off;
            string reason = FormatCaptureReason(info);
            _remotePttReason = reason;

            bool pcMuted = _audioBridge != null && _audioBridge.Muted;

            if (shouldActivate && !pcMuted)
            {
                bool wasRequested = _remotePttRequested;
                _remotePttRequested = true;

                if (_audioBridge != null && _clientStatus != null && _clientStatus.IsConnected && _clientStatus.ClientArmed && !wasRequested)
                {
                    try { _audioBridge.ResetForNewUtterance(); } catch { }
                }

                SendRemotePttSafe(true, reason);
            }
            else
            {
                if (_remotePttRequested)
                {
                    _remotePttRequested = false;
                    SendRemotePttSafe(false, reason);
                }
            }

            UpdateConnectionVisuals();
            UpdateMicVisuals();
            UpdateGuardVisuals();
            UpdateTrayTooltip();
        }

        private void SendRemotePttSafe(bool active, string reason)
        {
            if (_micServer == null || !_micServer.IsRunning)
            {
                return;
            }
            try
            {
                _micServer.SendRemotePtt(active, reason ?? "Win+H");
            }
            catch
            {
            }
        }

        private static string FormatCaptureReason(MicActivityInfo info)
        {
            if (info == null || string.IsNullOrWhiteSpace(info.ProcessName))
            {
                return "Win+H";
            }
            string name = info.ProcessName.Trim();
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                name = name.Substring(0, name.Length - 4);
            }
            if (string.Equals(name, "TextInputHost", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "VoiceAccess", StringComparison.OrdinalIgnoreCase) ||
                name.IndexOf("TextInput", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "Win+H";
            }
            if (string.Equals(name, "msedge", StringComparison.OrdinalIgnoreCase))
            {
                return "Edge";
            }
            if (string.Equals(name, "chrome", StringComparison.OrdinalIgnoreCase))
            {
                return "Chrome";
            }
            return name;
        }

        private void OnGainSliderChanged(int percent)
        {
            float gain = percent / 100.0f;
            _config.Gain = gain;
            if (_audioBridge != null)
            {
                _audioBridge.Gain = gain;
            }
            UpdateGainLabel();
            if (_configStore != null)
            {
                _configStore.Save(_config);
            }
        }

        private void OnDeviceSelected(object sender, EventArgs e)
        {
            if (_isLoadingDevices)
            {
                return;
            }
            int idx = _deviceComboBox.SelectedIndex;
            if (idx >= 0 && idx < _devices.Count)
            {
                StartSelectedAudioDevice(_devices[idx]);
            }
        }

        private void OnRefreshDevicesClicked(object sender, EventArgs e)
        {
            _restoreFeedback = string.Empty;
            _restoreFeedbackIsError = false;
            RefreshOutputDevices(true);
            RefreshGuardStatus();
            if (_captureMonitor != null && _captureMonitor.IsRunning)
            {
                try { _captureMonitor.RefreshNow(); } catch { }
            }
        }

        private void OnRestoreSpeakerClicked(object sender, EventArgs e)
        {
            if (_audioGuard == null)
            {
                return;
            }

            string restoredName;
            string error;
            bool ok = _audioGuard.RestorePhysicalDefaultOutput(_config.PreferredPhysicalSpeakerId, out restoredName, out error);
            if (ok)
            {
                _restoreFeedbackIsError = false;
                _restoreFeedback = Localization.Format("RestoreSuccess", restoredName ?? string.Empty);
            }
            else
            {
                _restoreFeedbackIsError = true;
                _restoreFeedback = Localization.Format("RestoreFailed", error ?? string.Empty);
            }

            RefreshGuardStatus();
        }

        private void OnMinimizeToTrayChanged(object sender, EventArgs e)
        {
            _config.MinimizeToTray = _minimizeToTrayCheck.Checked;
            if (_configStore != null)
            {
                _configStore.Save(_config);
            }
        }

        private void OnClientStatusChanged(ClientStatusInfo info)
        {
            if (this.IsDisposed)
            {
                return;
            }
            ClientStatusInfo snapshot = info ?? new ClientStatusInfo();
            if (this.InvokeRequired)
            {
                try
                {
                    this.BeginInvoke(new Action(delegate()
                    {
                        ApplyClientStatusOnUi(snapshot);
                    }));
                }
                catch
                {
                }
            }
            else
            {
                ApplyClientStatusOnUi(snapshot);
            }
        }

        private void ApplyClientStatusOnUi(ClientStatusInfo snapshot)
        {
            bool wasArmed = _clientStatus != null && _clientStatus.ClientArmed;
            _clientStatus = snapshot;

            // If user tapped phone to arm while Win+H is already requesting audio, immediately clear buffer and start cleanly
            if (!wasArmed && snapshot.IsConnected && snapshot.ClientArmed && _remotePttRequested &&
                !(_audioBridge != null && _audioBridge.Muted))
            {
                if (_audioBridge != null)
                {
                    try { _audioBridge.ResetForNewUtterance(); } catch { }
                }
                SendRemotePttSafe(true, _remotePttReason);
            }

            UpdateConnectionVisuals();
            UpdateMicVisuals();
            UpdateTrayTooltip();
        }

        private void OnVuTimerTick(object sender, EventArgs e)
        {
            if (_copyFeedbackUntil != DateTime.MinValue && DateTime.UtcNow >= _copyFeedbackUntil)
            {
                _copyFeedbackUntil = DateTime.MinValue;
                UpdateCopyButtonText();
            }

            float level = 0f;
            if (_audioBridge != null && !_audioBridge.Muted)
            {
                level = _audioBridge.CurrentLevel;
            }
            _vuMeter.SetLevel(level);
        }

        private void OnGuardTimerTick(object sender, EventArgs e)
        {
            RefreshGuardStatus();
        }

        private void OnTrayShowClicked(object sender, EventArgs e)
        {
            RestoreFromTray();
        }

        public void RestoreFromTray()
        {
            if (this.IsDisposed)
            {
                return;
            }
            if (this.InvokeRequired)
            {
                try
                {
                    this.BeginInvoke(new Action(RestoreFromTray));
                }
                catch
                {
                }
                return;
            }

            this.Show();
            if (this.WindowState == FormWindowState.Minimized)
            {
                this.WindowState = FormWindowState.Normal;
            }
            this.ShowInTaskbar = true;
            bool wasTopMost = this.TopMost;
            this.TopMost = true;
            this.Activate();
            this.TopMost = wasTopMost;
        }

        private void OnTrayExitClicked(object sender, EventArgs e)
        {
            _allowExit = true;
            this.Close();
        }

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            if (!_allowExit && e.CloseReason == CloseReason.UserClosing && _config.MinimizeToTray && !_skipBackgroundStart)
            {
                e.Cancel = true;
                this.Hide();
                if (!_shownMinimizeTip && _trayIcon != null && _trayIcon.Visible)
                {
                    _shownMinimizeTip = true;
                    _trayIcon.ShowBalloonTip(
                        2500,
                        Localization.Get("TrayMinimizedTitle"),
                        Localization.Get("TrayMinimizedBody"),
                        ToolTipIcon.Info);
                }
                return;
            }

            CleanupResources();
        }

        public void ForceExitForAutomation()
        {
            _allowExit = true;
            this.Close();
        }

        private void CleanupResources()
        {
            Localization.LanguageChanged -= OnLanguageChanged;

            if (_captureMonitor != null)
            {
                _captureMonitor.CaptureActivityChanged -= OnCaptureActivityChanged;
                try { _captureMonitor.Stop(); } catch { }
            }

            if (_micServer != null)
            {
                _micServer.ClientStatusChanged -= OnClientStatusChanged;
            }

            if (_vuTimer != null)
            {
                _vuTimer.Stop();
                _vuTimer.Dispose();
                _vuTimer = null;
            }

            if (_guardTimer != null)
            {
                _guardTimer.Stop();
                _guardTimer.Dispose();
                _guardTimer = null;
            }

            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }

            if (_trayMenu != null)
            {
                _trayMenu.Dispose();
                _trayMenu = null;
            }

            if (_toolTip != null)
            {
                _toolTip.Dispose();
                _toolTip = null;
            }

            if (_qrPictureBox != null && _qrPictureBox.Image != null)
            {
                _qrPictureBox.Image.Dispose();
                _qrPictureBox.Image = null;
            }

            if (_emblemBox != null && _emblemBox.Image != null)
            {
                _emblemBox.Image.Dispose();
                _emblemBox.Image = null;
            }

            if (_appIcon != null)
            {
                _appIcon.Dispose();
                _appIcon = null;
            }

            if (_appIconHandle != IntPtr.Zero)
            {
                DestroyIcon(_appIconHandle);
                _appIconHandle = IntPtr.Zero;
            }
        }

        // --- PROGRAMMATIC ICON DRAWING ---

        private static Bitmap CreateMicrophoneBitmap(int size, Color bgCircle, Color micColor)
        {
            Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);

                float pad = size * 0.04f;
                RectangleF bgRect = new RectangleF(pad, pad, size - pad * 2f, size - pad * 2f);
                float radius = size * 0.24f;

                using (GraphicsPath bgPath = CreateRoundedRectPath(bgRect, radius))
                using (LinearGradientBrush grad = new LinearGradientBrush(
                    bgRect,
                    Color.FromArgb(29, 78, 216),
                    Color.FromArgb(6, 182, 212),
                    LinearGradientMode.ForwardDiagonal))
                {
                    g.FillPath(grad, bgPath);

                    // Subtle top-left glossy rim
                    using (Pen rimPen = new Pen(Color.FromArgb(55, 255, 255, 255), Math.Max(1f, size * 0.03f)))
                    {
                        g.DrawPath(rimPen, bgPath);
                    }
                }

                float cx = size * 0.5f;
                float capW = size * 0.24f;
                float capH = size * 0.36f;
                float capX = cx - capW * 0.5f;
                float capY = size * 0.19f;

                using (SolidBrush micBrush = new SolidBrush(micColor))
                using (GraphicsPath capsule = CreateRoundedRectPath(new RectangleF(capX, capY, capW, capH), capW * 0.5f))
                {
                    g.FillPath(micBrush, capsule);
                }

                float arcW = size * 0.44f;
                float arcH = size * 0.35f;
                float arcX = cx - arcW * 0.5f;
                float arcY = size * 0.30f;
                float stroke = Math.Max(1.6f, size * 0.072f);

                using (Pen pen = new Pen(micColor, stroke))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    g.DrawArc(pen, arcX, arcY, arcW, arcH, 8, 164);
                    float stemTop = arcY + arcH;
                    float stemBottom = size * 0.80f;
                    g.DrawLine(pen, cx, stemTop, cx, stemBottom);
                    g.DrawLine(pen, cx - size * 0.15f, stemBottom, cx + size * 0.15f, stemBottom);
                }
            }
            return bmp;
        }

        private static Icon CreateMicrophoneIcon(Color bgCircle, Color micColor, out IntPtr iconHandle)
        {
            iconHandle = IntPtr.Zero;
            try
            {
                using (Bitmap bmp = CreateMicrophoneBitmap(32, bgCircle, micColor))
                {
                    iconHandle = bmp.GetHicon();
                    return Icon.FromHandle(iconHandle);
                }
            }
            catch
            {
                return SystemIcons.Application;
            }
        }

        internal static GraphicsPath CreateRoundedRectPath(RectangleF bounds, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float d = radius * 2f;
            if (d <= 0.1f)
            {
                path.AddRectangle(bounds);
                return path;
            }
            if (d > bounds.Width) d = bounds.Width;
            if (d > bounds.Height) d = bounds.Height;

            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    // --- CUSTOM MINIMALIST DARK CONTROLS ---

    internal class RoundedPanel : Panel
    {
        public Color FillColor { get; set; }
        public Color BorderColor { get; set; }
        public int CornerRadius { get; set; }

        public RoundedPanel()
        {
            FillColor = Color.FromArgb(27, 31, 41);
            BorderColor = Color.FromArgb(44, 51, 68);
            CornerRadius = 12;
            this.DoubleBuffered = true;
            this.SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            this.BackColor = Color.Transparent;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF rect = new RectangleF(0.5f, 0.5f, this.Width - 1.5f, this.Height - 1.5f);

            using (GraphicsPath path = MainForm.CreateRoundedRectPath(rect, CornerRadius))
            using (SolidBrush fill = new SolidBrush(FillColor))
            using (Pen border = new Pen(BorderColor, 1f))
            {
                e.Graphics.FillPath(fill, path);
                e.Graphics.DrawPath(border, path);
            }
        }
    }

    internal class RoundedButton : Control
    {
        private bool _hovered;
        private bool _pressed;

        public Color FillColor { get; set; }
        public Color HoverColor { get; set; }
        public int CornerRadius { get; set; }

        public RoundedButton()
        {
            FillColor = Color.FromArgb(59, 130, 246);
            HoverColor = Color.FromArgb(79, 148, 255);
            CornerRadius = 8;
            this.Cursor = Cursors.Hand;
            this.DoubleBuffered = true;
            this.SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            this.BackColor = Color.Transparent;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hovered = true;
            this.Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hovered = false;
            _pressed = false;
            this.Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                _pressed = true;
                this.Invalidate();
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            _pressed = false;
            this.Invalidate();
            base.OnMouseUp(e);
        }

        protected override void OnTextChanged(EventArgs e)
        {
            this.Invalidate();
            base.OnTextChanged(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Color bg = _hovered ? HoverColor : FillColor;
            if (_pressed)
            {
                bg = ControlPaint.Dark(bg, 0.08f);
            }

            RectangleF rect = new RectangleF(0.5f, 0.5f, this.Width - 1.5f, this.Height - 1.5f);
            using (GraphicsPath path = MainForm.CreateRoundedRectPath(rect, CornerRadius))
            using (SolidBrush brush = new SolidBrush(bg))
            {
                e.Graphics.FillPath(brush, path);
            }

            TextRenderer.DrawText(
                e.Graphics,
                this.Text ?? string.Empty,
                this.Font,
                this.ClientRectangle,
                this.ForeColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }

    internal class LanguageToggleControl : Control
    {
        private bool _isTraditionalChinese = true;
        private bool _hovered;

        public event Action<string> LanguageSelected;

        public bool IsTraditionalChinese
        {
            get { return _isTraditionalChinese; }
            set
            {
                if (_isTraditionalChinese != value)
                {
                    _isTraditionalChinese = value;
                    this.Invalidate();
                }
            }
        }

        public LanguageToggleControl()
        {
            this.Cursor = Cursors.Hand;
            this.DoubleBuffered = true;
            this.SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            this.BackColor = Color.Transparent;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hovered = true;
            this.Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hovered = false;
            this.Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                bool clickedLeft = e.X < (this.Width / 2);
                string nextLang;
                if (clickedLeft && !_isTraditionalChinese)
                {
                    nextLang = Localization.LangZhTw;
                }
                else if (!clickedLeft && _isTraditionalChinese)
                {
                    nextLang = Localization.LangEnUs;
                }
                else
                {
                    nextLang = _isTraditionalChinese ? Localization.LangEnUs : Localization.LangZhTw;
                }

                Action<string> handler = LanguageSelected;
                if (handler != null)
                {
                    handler(nextLang);
                }
            }
            base.OnMouseClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            RectangleF outer = new RectangleF(0.5f, 0.5f, this.Width - 1.5f, this.Height - 1.5f);
            Color borderColor = _hovered ? Color.FromArgb(75, 90, 120) : Color.FromArgb(44, 51, 68);

            using (GraphicsPath outerPath = MainForm.CreateRoundedRectPath(outer, 8f))
            using (SolidBrush bg = new SolidBrush(Color.FromArgb(24, 28, 38)))
            using (Pen border = new Pen(borderColor, 1f))
            {
                e.Graphics.FillPath(bg, outerPath);
                e.Graphics.DrawPath(border, outerPath);
            }

            float halfW = (this.Width - 6f) / 2f;
            RectangleF pillRect = _isTraditionalChinese
                ? new RectangleF(3f, 3f, halfW, this.Height - 6f)
                : new RectangleF(3f + halfW, 3f, halfW, this.Height - 6f);

            using (GraphicsPath pillPath = MainForm.CreateRoundedRectPath(pillRect, 6f))
            using (SolidBrush activeBrush = new SolidBrush(Color.FromArgb(59, 130, 246)))
            {
                e.Graphics.FillPath(activeBrush, pillPath);
            }

            Rectangle leftRect = new Rectangle(3, 2, (this.Width - 6) / 2, this.Height - 4);
            Rectangle rightRect = new Rectangle(3 + (this.Width - 6) / 2, 2, (this.Width - 6) / 2, this.Height - 4);

            TextRenderer.DrawText(
                e.Graphics,
                Localization.Get("LangZhShort"),
                this.Font,
                leftRect,
                _isTraditionalChinese ? Color.White : Color.FromArgb(148, 163, 184),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

            TextRenderer.DrawText(
                e.Graphics,
                Localization.Get("LangEnShort"),
                this.Font,
                rightRect,
                !_isTraditionalChinese ? Color.White : Color.FromArgb(148, 163, 184),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    internal class StatusPillControl : Control
    {
        private string _labelText = string.Empty;
        private Color _dotColor = Color.FromArgb(245, 158, 11);
        private Color _bgColor = Color.FromArgb(51, 37, 16);

        public StatusPillControl()
        {
            this.DoubleBuffered = true;
            this.SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            this.BackColor = Color.Transparent;
        }

        public void SetState(string text, Color dotColor, Color bgColor)
        {
            _labelText = text ?? string.Empty;
            _dotColor = dotColor;
            _bgColor = bgColor;
            this.Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            RectangleF rect = new RectangleF(0.5f, 0.5f, this.Width - 1.5f, this.Height - 1.5f);
            using (GraphicsPath path = MainForm.CreateRoundedRectPath(rect, this.Height * 0.45f))
            using (SolidBrush bg = new SolidBrush(_bgColor))
            {
                e.Graphics.FillPath(bg, path);
            }

            float dotSize = 7f;
            float dotX = 10f;
            float dotY = (this.Height - dotSize) * 0.5f;
            using (SolidBrush dot = new SolidBrush(_dotColor))
            {
                e.Graphics.FillEllipse(dot, dotX, dotY, dotSize, dotSize);
            }

            Rectangle textRect = new Rectangle(22, 0, this.Width - 28, this.Height);
            TextRenderer.DrawText(
                e.Graphics,
                _labelText,
                this.Font,
                textRect,
                _dotColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }

    internal class VuMeterControl : Control
    {
        private float _displayLevel;
        private float _peakLevel;

        public VuMeterControl()
        {
            this.DoubleBuffered = true;
            this.SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            this.BackColor = Color.Transparent;
        }

        public void SetLevel(float targetLevel)
        {
            if (float.IsNaN(targetLevel) || targetLevel < 0f) targetLevel = 0f;
            if (targetLevel > 1f) targetLevel = 1f;

            // Boost low-to-medium voice levels visually using square-root curve
            float curved = (float)Math.Sqrt(targetLevel);

            if (curved > _displayLevel)
            {
                _displayLevel = _displayLevel * 0.35f + curved * 0.65f;
            }
            else
            {
                _displayLevel = _displayLevel * 0.80f + curved * 0.20f;
            }

            if (_displayLevel < 0.004f)
            {
                _displayLevel = 0f;
            }

            if (_displayLevel > _peakLevel)
            {
                _peakLevel = _displayLevel;
            }
            else
            {
                _peakLevel = Math.Max(0f, _peakLevel - 0.015f);
            }

            this.Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

            float radius = this.Height * 0.45f;
            RectangleF bgRect = new RectangleF(0f, 1f, this.Width - 1f, this.Height - 2f);

            using (GraphicsPath bgPath = MainForm.CreateRoundedRectPath(bgRect, radius))
            using (SolidBrush bgBrush = new SolidBrush(Color.FromArgb(16, 19, 26)))
            {
                e.Graphics.FillPath(bgBrush, bgPath);

                float fillW = bgRect.Width * _displayLevel;
                if (fillW > 2f)
                {
                    e.Graphics.SetClip(bgPath);
                    using (LinearGradientBrush grad = new LinearGradientBrush(
                        bgRect,
                        Color.FromArgb(34, 197, 94),
                        Color.FromArgb(239, 68, 68),
                        LinearGradientMode.Horizontal))
                    {
                        ColorBlend blend = new ColorBlend();
                        blend.Positions = new float[] { 0.0f, 0.65f, 0.88f, 1.0f };
                        blend.Colors = new Color[]
                        {
                            Color.FromArgb(34, 197, 94),
                            Color.FromArgb(52, 211, 153),
                            Color.FromArgb(245, 158, 11),
                            Color.FromArgb(239, 68, 68)
                        };
                        grad.InterpolationColors = blend;
                        e.Graphics.FillRectangle(grad, bgRect.X, bgRect.Y, fillW, bgRect.Height);
                    }
                    e.Graphics.ResetClip();
                }

                if (_peakLevel > 0.02f)
                {
                    float px = bgRect.X + bgRect.Width * _peakLevel;
                    if (px > bgRect.Right - 3f) px = bgRect.Right - 3f;
                    using (SolidBrush peakBrush = new SolidBrush(Color.FromArgb(220, 243, 244, 246)))
                    {
                        e.Graphics.FillRectangle(peakBrush, px, bgRect.Y + 2f, 2.5f, bgRect.Height - 4f);
                    }
                }
            }
        }
    }

    internal class DarkGainSlider : Control
    {
        private int _minPercent = 50;
        private int _maxPercent = 200;
        private int _valuePercent = 100;
        private bool _dragging;

        public event Action<int> ValueChanged;

        public int MinPercent
        {
            get { return _minPercent; }
            set { _minPercent = value; this.Invalidate(); }
        }

        public int MaxPercent
        {
            get { return _maxPercent; }
            set { _maxPercent = value; this.Invalidate(); }
        }

        public int ValuePercent
        {
            get { return _valuePercent; }
            set
            {
                int clamped = Math.Max(_minPercent, Math.Min(_maxPercent, value));
                if (_valuePercent != clamped)
                {
                    _valuePercent = clamped;
                    this.Invalidate();
                }
            }
        }

        public DarkGainSlider()
        {
            this.Cursor = Cursors.Hand;
            this.DoubleBuffered = true;
            this.SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            this.BackColor = Color.Transparent;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                _dragging = true;
                UpdateFromX(e.X);
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_dragging)
            {
                UpdateFromX(e.X);
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            _dragging = false;
            base.OnMouseUp(e);
        }

        private void UpdateFromX(int x)
        {
            float pad = 8f;
            float trackW = Math.Max(1f, this.Width - pad * 2f);
            float ratio = (x - pad) / trackW;
            if (ratio < 0f) ratio = 0f;
            if (ratio > 1f) ratio = 1f;

            int raw = _minPercent + (int)Math.Round(ratio * (_maxPercent - _minPercent));
            // Snap gently to multiples of 5% for clean readout
            int snapped = ((raw + 2) / 5) * 5;
            snapped = Math.Max(_minPercent, Math.Min(_maxPercent, snapped));

            if (_valuePercent != snapped)
            {
                _valuePercent = snapped;
                this.Invalidate();
                Action<int> handler = ValueChanged;
                if (handler != null)
                {
                    handler(_valuePercent);
                }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

            float pad = 8f;
            float trackH = 5f;
            float cy = this.Height * 0.5f;
            float trackW = Math.Max(1f, this.Width - pad * 2f);
            float ratio = (_maxPercent > _minPercent)
                ? (float)(_valuePercent - _minPercent) / (float)(_maxPercent - _minPercent)
                : 0f;

            RectangleF trackRect = new RectangleF(pad, cy - trackH * 0.5f, trackW, trackH);
            using (GraphicsPath trackPath = MainForm.CreateRoundedRectPath(trackRect, trackH * 0.5f))
            using (SolidBrush trackBrush = new SolidBrush(Color.FromArgb(44, 51, 68)))
            {
                e.Graphics.FillPath(trackBrush, trackPath);
            }

            float activeW = trackW * ratio;
            if (activeW > 1f)
            {
                RectangleF activeRect = new RectangleF(pad, cy - trackH * 0.5f, activeW, trackH);
                using (GraphicsPath activePath = MainForm.CreateRoundedRectPath(activeRect, trackH * 0.5f))
                using (SolidBrush activeBrush = new SolidBrush(Color.FromArgb(59, 130, 246)))
                {
                    e.Graphics.FillPath(activeBrush, activePath);
                }
            }

            float thumbSize = 13f;
            float thumbX = pad + activeW - thumbSize * 0.5f;
            float thumbY = cy - thumbSize * 0.5f;
            using (SolidBrush thumbBrush = new SolidBrush(Color.FromArgb(243, 244, 246)))
            using (Pen thumbRing = new Pen(Color.FromArgb(59, 130, 246), 2f))
            {
                e.Graphics.FillEllipse(thumbBrush, thumbX, thumbY, thumbSize, thumbSize);
                e.Graphics.DrawEllipse(thumbRing, thumbX, thumbY, thumbSize, thumbSize);
            }
        }
    }

    internal class ScopeToggleControl : Control
    {
        private bool _isVoiceTypingOnly = true;
        private bool _isInteractive = true;
        private bool _hovered;
        private string _leftLabel = "僅 Win+H";
        private string _rightLabel = "全部程式";

        public event Action<bool> ScopeSelected;

        public bool IsVoiceTypingOnly
        {
            get { return _isVoiceTypingOnly; }
            set
            {
                if (_isVoiceTypingOnly != value)
                {
                    _isVoiceTypingOnly = value;
                    this.Invalidate();
                }
            }
        }

        public bool IsInteractive
        {
            get { return _isInteractive; }
            set
            {
                if (_isInteractive != value)
                {
                    _isInteractive = value;
                    this.Cursor = value ? Cursors.Hand : Cursors.Default;
                    this.Invalidate();
                }
            }
        }

        public ScopeToggleControl()
        {
            this.Cursor = Cursors.Hand;
            this.DoubleBuffered = true;
            this.SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            this.BackColor = Color.Transparent;
        }

        public void SetLabels(string leftLabel, string rightLabel)
        {
            _leftLabel = leftLabel ?? string.Empty;
            _rightLabel = rightLabel ?? string.Empty;
            this.Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            if (_isInteractive)
            {
                _hovered = true;
                this.Invalidate();
            }
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hovered = false;
            this.Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (_isInteractive && e.Button == MouseButtons.Left)
            {
                bool clickedLeft = e.X < (this.Width / 2);
                bool nextVoiceOnly;
                if (clickedLeft && !_isVoiceTypingOnly)
                {
                    nextVoiceOnly = true;
                }
                else if (!clickedLeft && _isVoiceTypingOnly)
                {
                    nextVoiceOnly = false;
                }
                else
                {
                    nextVoiceOnly = !_isVoiceTypingOnly;
                }

                Action<bool> handler = ScopeSelected;
                if (handler != null)
                {
                    handler(nextVoiceOnly);
                }
            }
            base.OnMouseClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            RectangleF outer = new RectangleF(0.5f, 0.5f, this.Width - 1.5f, this.Height - 1.5f);
            Color borderColor = (_isInteractive && _hovered)
                ? Color.FromArgb(75, 90, 120)
                : Color.FromArgb(44, 51, 68);
            Color bgColor = _isInteractive
                ? Color.FromArgb(19, 22, 30)
                : Color.FromArgb(22, 25, 33);

            using (GraphicsPath outerPath = MainForm.CreateRoundedRectPath(outer, 7f))
            using (SolidBrush bg = new SolidBrush(bgColor))
            using (Pen border = new Pen(borderColor, 1f))
            {
                e.Graphics.FillPath(bg, outerPath);
                e.Graphics.DrawPath(border, outerPath);
            }

            float halfW = (this.Width - 4f) / 2f;
            RectangleF pillRect = _isVoiceTypingOnly
                ? new RectangleF(2f, 2f, halfW, this.Height - 4f)
                : new RectangleF(2f + halfW, 2f, halfW, this.Height - 4f);

            Color pillColor = _isInteractive
                ? Color.FromArgb(37, 99, 235)
                : Color.FromArgb(42, 48, 62);

            using (GraphicsPath pillPath = MainForm.CreateRoundedRectPath(pillRect, 5f))
            using (SolidBrush activeBrush = new SolidBrush(pillColor))
            {
                e.Graphics.FillPath(activeBrush, pillPath);
            }

            Rectangle leftRect = new Rectangle(2, 1, (this.Width - 4) / 2, this.Height - 2);
            Rectangle rightRect = new Rectangle(2 + (this.Width - 4) / 2, 1, (this.Width - 4) / 2, this.Height - 2);

            Color activeText = _isInteractive ? Color.White : Color.FromArgb(100, 110, 130);
            Color inactiveText = _isInteractive ? Color.FromArgb(148, 163, 184) : Color.FromArgb(78, 86, 102);

            TextRenderer.DrawText(
                e.Graphics,
                _leftLabel,
                this.Font,
                leftRect,
                _isVoiceTypingOnly ? activeText : inactiveText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

            TextRenderer.DrawText(
                e.Graphics,
                _rightLabel,
                this.Font,
                rightRect,
                !_isVoiceTypingOnly ? activeText : inactiveText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }
}
