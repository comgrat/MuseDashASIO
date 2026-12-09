using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using MuseDashASIO.Shared;

namespace MuseDashASIO {
    public unsafe sealed class MainForm : Form {
        private readonly AppConfig _cfg;
        private readonly string _ringName = RingConstants.MappingName + "_" + Guid.NewGuid().ToString("N");
        private readonly SharedAudioRing _ring;
        private readonly AsioEngine _asio;
        private readonly bool _autoLaunch;
        private float _dpiScale = 1.0f;

        // Hero & Deck Custom Controls
        private HeroBannerPanel _heroBanner;
        private ToolTip _toolTip;

        // Card 1: ASIO Controls
        private NeonComboBox _cmbDrivers;
        private NeonButton _btnRefresh;
        private NeonButton _btnControlPanel;
        private NeonComboBox _cmbSampleRate;
        private NeonComboBox _cmbChannels;
        private LatencySegmentControl _segLatency;
        private NeonButton _btnToggleAsio;
        private NeonButton _btnTestTone;

        // Card 2: Game Launch Controls
        private DarkInputBox _boxGamePath;
        private TextBox _txtGamePath;
        private NeonButton _btnBrowse;
        private DarkInputBox _boxLaunchArgs;
        private TextBox _txtLaunchArgs;
        private NeonToggleSwitch _chkSteamAppId;
        private NeonToggleSwitch _chkMinimizeOnLaunch;
        private NeonButton _btnLaunchGame;

        // Card 3: Log Controls
        private NeonButton _btnClearLog;
        private DarkInputBox _boxLog;
        private TextBox _txtLog;

        // Card 4: Live Monitor & Mixer
        private SpinningVinylDeck _vinylDeck;
        private SignalModeBadge _signalBadge;
        private Label _lblDeckFormat;
        private Label _lblDeckBuffer;
        private Label _lblDeckPeak;
        private SegmentedVuMeter _vuMeter;
        private NeonVolumeSlider _sliderVolume;
        private Label _lblVolumeVal;
        private NeonToggleSwitch _chkMute;
        private NeonToggleSwitch _chkSoftClip;
        private NeonButton _btnResetUnderrun;

        // Card 5: Telemetry
        private StatTile _tileTotalLat;
        private StatTile _tileDriverLat;
        private StatTile _tileCallbacks;
        private StatTile _tileErrors;
        private BufferGaugeBar _bufferGauge;
        private Label _lblStatAsio;
        private Label _lblStatGame;

        private System.Windows.Forms.Timer _uiTimer;
        private bool _launching;
        private bool _resettingAsio;
        private Process _gameProcess;
        private string _lastHookMsg = string.Empty;

        private static readonly int[] SampleRateChoices = new int[] { 0, 44100, 48000, 88200, 96000, 192000 };

        public MainForm(bool autoLaunch) {
            _autoLaunch = autoLaunch;
            _cfg = AppConfig.Load();
            _ring = SharedAudioRing.CreateOrOpen(true, _ringName);
            _asio = new AsioEngine();
            _asio.LogMessage += OnEngineLog;
            _asio.ResetRequested += OnAsioResetRequested;

            DetectDpiScale();
            InitializeUi();
            ApplyConfigToRing();
            RefreshDrivers(true);

            _uiTimer = new System.Windows.Forms.Timer();
            _uiTimer.Interval = 40; // 25 Hz smooth VU, vinyl spin & telemetry
            _uiTimer.Tick += OnUiTimerTick;
            _uiTimer.Start();

            AppendLog("MuseDash ASIO 独立桥接器已就绪，无需修改任何游戏原文件。");
            if (!string.IsNullOrEmpty(_cfg.GameExePath)) {
                AppendLog("已自动检测到游戏路径: " + _cfg.GameExePath);
            }
        }

        private void DetectDpiScale() {
            try {
                using (Graphics g = CreateGraphics()) {
                    _dpiScale = Math.Max(1.0f, g.DpiX / 96.0f);
                }
            } catch {
                _dpiScale = 1.0f;
            }
        }

        private int S(int px) {
            return (int)Math.Round(px * _dpiScale);
        }

        private Rectangle SR(int x, int y, int w, int h) {
            return new Rectangle(S(x), S(y), S(w), S(h));
        }

        protected override void OnHandleCreated(EventArgs e) {
            base.OnHandleCreated(e);
            UiTheme.ApplyDarkTitleBar(Handle);
        }

        protected override void OnShown(EventArgs e) {
            FitToWorkingArea(Screen.FromControl(this).WorkingArea);
            base.OnShown(e);
            if (_autoLaunch) {
                BeginInvoke((Action)delegate { LaunchMuseDashWithAsio(); });
            }
        }

        private void FitToWorkingArea(Rectangle workingArea) {
            Size content = AutoScrollMinSize;
            Size chrome = SizeFromClientSize(Size.Empty);
            int maxWidth = Math.Max(1, workingArea.Width - chrome.Width);
            int maxHeight = Math.Max(1, workingArea.Height - chrome.Height);
            int width = content.Width;
            int height = content.Height;
            if (height > maxHeight) width += SystemInformation.VerticalScrollBarWidth;
            if (width > maxWidth) height += SystemInformation.HorizontalScrollBarHeight;

            // WinForms can enlarge the outer window when ClientSize is set with scroll bars visible.
            Size = new Size(Math.Min(width, maxWidth) + chrome.Width, Math.Min(height, maxHeight) + chrome.Height);
            Location = new Point(workingArea.Left + (workingArea.Width - Width) / 2,
                workingArea.Top + (workingArea.Height - Height) / 2);
        }

        private void InitializeUi() {
            AutoScaleMode = AutoScaleMode.None;
            AutoScroll = true;
            DoubleBuffered = true;
            Text = "MuseDash ASIO — 独立低延迟 ASIO 音频桥接器";
            AutoScrollMinSize = new Size(S(840), S(688));
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = UiTheme.BgWindow;
            ForeColor = UiTheme.TextPrimary;
            Font = new Font("Microsoft YaHei UI", 9.0f, FontStyle.Regular);
            ClientSize = AutoScrollMinSize;

            try {
                Icon appIco = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (appIco != null) Icon = appIco;
            } catch { }

            _toolTip = new ToolTip {
                AutoPopDelay = 6000,
                InitialDelay = 400,
                ReshowDelay = 200,
                ShowAlways = true
            };

            // =========================================================================
            // TOP HERO BANNER (840 x 184 — exact 2:1 ratio with 1680x368 Nano Banana art)
            // =========================================================================
            _heroBanner = new HeroBannerPanel(_dpiScale) {
                Bounds = SR(0, 0, 840, 184)
            };
            Controls.Add(_heroBanner);

            // =========================================================================
            // LEFT COLUMN (x = 16, w = 474)
            // =========================================================================

            // --- Card 1: ASIO Driver & Hardware Clock ---
            GlassCard cardAsio = new GlassCard("ASIO 驱动与硬件时钟", "ASIO ENGINE", UiTheme.Cyan, _dpiScale) {
                Bounds = SR(16, 196, 474, 192)
            };
            Controls.Add(cardAsio);

            cardAsio.Controls.Add(MakeFieldLabel("ASIO 驱动", 14, 42, 68, 28));
            _cmbDrivers = new NeonComboBox(_dpiScale) {
                Bounds = SR(84, 42, 224, 28),
                Font = new Font("Microsoft YaHei UI", 8.8f)
            };
            _cmbDrivers.SelectedIndexChanged += OnDriverSelectionChanged;
            cardAsio.Controls.Add(_cmbDrivers);

            _btnRefresh = MakeButton("刷新", 314, 42, 54, 28, NeonButtonStyle.Secondary);
            _btnRefresh.Click += delegate { RefreshDrivers(false); };
            _toolTip.SetToolTip(_btnRefresh, "重新扫描系统 64 位 ASIO 驱动列表");
            cardAsio.Controls.Add(_btnRefresh);

            _btnControlPanel = MakeButton("控制面板", 374, 42, 86, 28, NeonButtonStyle.Secondary);
            _btnControlPanel.Click += OnControlPanelClick;
            _toolTip.SetToolTip(_btnControlPanel, "打开所选 ASIO 驱动原生控制面板调整缓冲区大小");
            cardAsio.Controls.Add(_btnControlPanel);

            cardAsio.Controls.Add(MakeFieldLabel("采样率", 14, 80, 48, 28));
            _cmbSampleRate = new NeonComboBox(_dpiScale) {
                Bounds = SR(64, 80, 156, 28),
                Font = new Font("Microsoft YaHei UI", 8.6f)
            };
            _cmbSampleRate.Items.Add("自动 (跟随驱动)");
            _cmbSampleRate.Items.Add("44100 Hz");
            _cmbSampleRate.Items.Add("48000 Hz");
            _cmbSampleRate.Items.Add("88200 Hz");
            _cmbSampleRate.Items.Add("96000 Hz");
            _cmbSampleRate.Items.Add("192000 Hz");
            int srIdx = Array.IndexOf(SampleRateChoices, _cfg.RequestedSampleRate);
            _cmbSampleRate.SelectedIndex = (srIdx >= 0) ? srIdx : 0;
            cardAsio.Controls.Add(_cmbSampleRate);

            cardAsio.Controls.Add(MakeFieldLabel("声道", 228, 80, 36, 28));
            _cmbChannels = new NeonComboBox(_dpiScale) {
                Bounds = SR(266, 80, 194, 28),
                Font = new Font("Microsoft YaHei UI", 8.6f)
            };
            _cmbChannels.Items.Add(new AsioChannelPair { FirstChannelIndex = 0, DisplayName = "Ch 1-2 (默认立体声)" });
            _cmbChannels.SelectedIndex = 0;
            cardAsio.Controls.Add(_cmbChannels);

            cardAsio.Controls.Add(MakeFieldLabel("延迟档位", 14, 118, 66, 28));
            _segLatency = new LatencySegmentControl(_dpiScale) {
                Bounds = SR(84, 118, 376, 28),
                AccessibleName = "延迟档位",
                SelectedIndex = (int)_cfg.Latency
            };
            _toolTip.SetToolTip(_segLatency, "极低: 最小环形预缓冲适合音游竞技 | 推荐: 低延迟与稳定兼顾 | 稳定: 更高抗断音余量");
            cardAsio.Controls.Add(_segLatency);

            _btnToggleAsio = MakeButton("启动 ASIO 引擎", 14, 154, 218, 30, NeonButtonStyle.AccentCyan);
            _btnToggleAsio.Click += OnToggleAsioClick;
            cardAsio.Controls.Add(_btnToggleAsio);

            _btnTestTone = MakeButton("测试音 (440Hz)", 242, 154, 218, 30, NeonButtonStyle.Secondary);
            _btnTestTone.Click += OnTestToneClick;
            cardAsio.Controls.Add(_btnTestTone);

            // --- Card 2: Muse Dash Game Launch ---
            GlassCard cardGame = new GlassCard("Muse Dash 游戏直通启动", "LAUNCH BRIDGE", UiTheme.Pink, _dpiScale) {
                Bounds = SR(16, 400, 474, 154)
            };
            Controls.Add(cardGame);

            cardGame.Controls.Add(MakeFieldLabel("游戏路径", 14, 40, 66, 26));
            _boxGamePath = new DarkInputBox(_dpiScale, false) {
                Bounds = SR(82, 40, 310, 26)
            };
            _txtGamePath = _boxGamePath.InnerTextBox;
            _txtGamePath.Font = new Font("Microsoft YaHei UI", 8.6f);
            _txtGamePath.Text = _cfg.GameExePath;
            cardGame.Controls.Add(_boxGamePath);

            _btnBrowse = MakeButton("浏览...", 398, 40, 62, 26, NeonButtonStyle.Secondary);
            _btnBrowse.Click += OnBrowseGameClick;
            cardGame.Controls.Add(_btnBrowse);

            cardGame.Controls.Add(MakeFieldLabel("启动参数", 14, 74, 66, 26));
            _boxLaunchArgs = new DarkInputBox(_dpiScale, false) {
                Bounds = SR(82, 74, 134, 26)
            };
            _txtLaunchArgs = _boxLaunchArgs.InnerTextBox;
            _txtLaunchArgs.Font = new Font("Microsoft YaHei UI", 8.5f);
            _txtLaunchArgs.Text = _cfg.LaunchArgs;
            cardGame.Controls.Add(_boxLaunchArgs);

            _chkSteamAppId = new NeonToggleSwitch(_dpiScale) {
                Text = "Steam AppID",
                Checked = _cfg.InjectSteamAppId,
                ActiveColor = UiTheme.Cyan,
                Bounds = SR(224, 74, 124, 26)
            };
            _toolTip.SetToolTip(_chkSteamAppId, "向游戏传递 SteamAppId=774171 以保持成就、云存档与 DLC 正常");
            cardGame.Controls.Add(_chkSteamAppId);

            _chkMinimizeOnLaunch = new NeonToggleSwitch(_dpiScale) {
                Text = "启动最小化",
                Checked = _cfg.MinimizeOnGameLaunch,
                ActiveColor = UiTheme.Pink,
                Bounds = SR(354, 74, 108, 26)
            };
            cardGame.Controls.Add(_chkMinimizeOnLaunch);

            _btnLaunchGame = MakeButton("▶  启动 MUSE DASH  ·  通过 ASIO 输出音频", 14, 108, 446, 36, NeonButtonStyle.PrimaryHero);
            _btnLaunchGame.Font = new Font("Microsoft YaHei UI", 10.0f, FontStyle.Bold);
            _btnLaunchGame.Click += delegate { LaunchMuseDashWithAsio(); };
            cardGame.Controls.Add(_btnLaunchGame);

            // --- Card 3: Console Log ---
            GlassCard cardLog = new GlassCard("运行日志", "CONSOLE", UiTheme.Yellow, _dpiScale) {
                Bounds = SR(16, 566, 474, 108)
            };
            Controls.Add(cardLog);

            _btnClearLog = MakeButton("清空", 362, 6, 42, 20, NeonButtonStyle.Secondary);
            _btnClearLog.Font = new Font("Microsoft YaHei UI", 7.6f, FontStyle.Regular);
            _btnClearLog.Click += delegate { _txtLog.Clear(); };
            cardLog.Controls.Add(_btnClearLog);

            _boxLog = new DarkInputBox(_dpiScale, true) {
                Bounds = SR(12, 35, 450, 64)
            };
            _txtLog = _boxLog.InnerTextBox;
            _txtLog.Font = new Font("Consolas", 8.2f);
            _txtLog.ForeColor = Color.FromArgb(186, 198, 232);
            cardLog.Controls.Add(_boxLog);

            // =========================================================================
            // RIGHT COLUMN (x = 504, w = 320)
            // =========================================================================

            // --- Card 4: Live Monitor, Vinyl Deck & Mixer ---
            GlassCard cardMon = new GlassCard("实时监听与混音台", "MIXER & VU", UiTheme.Pink, _dpiScale) {
                Bounds = SR(504, 196, 320, 248)
            };
            Controls.Add(cardMon);

            _vinylDeck = new SpinningVinylDeck(_dpiScale) {
                Bounds = SR(14, 38, 86, 86)
            };
            cardMon.Controls.Add(_vinylDeck);

            _signalBadge = new SignalModeBadge(_dpiScale) {
                Bounds = SR(110, 40, 108, 22)
            };
            cardMon.Controls.Add(_signalBadge);

            _lblDeckFormat = new Label {
                Text = "ASIO 未启动",
                Font = new Font("Consolas", 9.0f, FontStyle.Bold),
                ForeColor = UiTheme.TextPrimary,
                BackColor = UiTheme.CardMid,
                Bounds = SR(110, 66, 198, 18),
                AutoEllipsis = true
            };
            cardMon.Controls.Add(_lblDeckFormat);

            _lblDeckBuffer = new Label {
                Text = "缓冲: -- | 等待硬件时钟",
                Font = new Font("Microsoft YaHei UI", 8.0f),
                ForeColor = UiTheme.TextMuted,
                BackColor = UiTheme.CardMid,
                Bounds = SR(110, 86, 198, 18),
                AutoEllipsis = true
            };
            cardMon.Controls.Add(_lblDeckBuffer);

            _lblDeckPeak = new Label {
                Text = "PEAK  L -∞ dB   R -∞ dB",
                Font = new Font("Consolas", 7.8f, FontStyle.Bold),
                ForeColor = UiTheme.CyanSoft,
                BackColor = UiTheme.CardMid,
                Bounds = SR(110, 106, 198, 16)
            };
            cardMon.Controls.Add(_lblDeckPeak);

            _vuMeter = new SegmentedVuMeter(_dpiScale) {
                Bounds = SR(14, 132, 292, 44)
            };
            cardMon.Controls.Add(_vuMeter);

            cardMon.Controls.Add(MakeFieldLabel("主音量", 14, 183, 46, 22));
            _sliderVolume = new NeonVolumeSlider(_dpiScale) {
                Bounds = SR(62, 180, 192, 26),
                AccessibleName = "主音量",
                Minimum = 0,
                Maximum = 100,
                Value = Math.Max(0, Math.Min(100, (int)Math.Round(_cfg.MasterVolume * 100)))
            };
            _sliderVolume.ValueChanged += OnMixerControlChanged;
            cardMon.Controls.Add(_sliderVolume);

            _lblVolumeVal = new Label {
                Text = _sliderVolume.Value + "%",
                Font = new Font("Consolas", 9.5f, FontStyle.Bold),
                ForeColor = UiTheme.Cyan,
                BackColor = UiTheme.CardMid,
                TextAlign = ContentAlignment.MiddleRight,
                Bounds = SR(256, 183, 50, 20)
            };
            cardMon.Controls.Add(_lblVolumeVal);

            _chkMute = new NeonToggleSwitch(_dpiScale) {
                Text = "静音",
                ActiveColor = UiTheme.Pink,
                Bounds = SR(14, 214, 78, 24)
            };
            _chkMute.CheckedChanged += OnMixerControlChanged;
            cardMon.Controls.Add(_chkMute);

            _chkSoftClip = new NeonToggleSwitch(_dpiScale) {
                Text = "防削波限幅",
                Checked = _cfg.SoftClip,
                ActiveColor = UiTheme.Cyan,
                Bounds = SR(96, 214, 124, 24)
            };
            _chkSoftClip.CheckedChanged += OnMixerControlChanged;
            cardMon.Controls.Add(_chkSoftClip);

            _btnResetUnderrun = MakeButton("清零断音", 228, 214, 78, 24, NeonButtonStyle.Secondary);
            _btnResetUnderrun.Font = new Font("Microsoft YaHei UI", 8.0f, FontStyle.Bold);
            _btnResetUnderrun.Click += delegate {
                if (_ring.IsValid) Interlocked.Exchange(ref _ring.Header->UnderrunCount, 0);
            };
            cardMon.Controls.Add(_btnResetUnderrun);

            // --- Card 5: Sync & Latency Telemetry ---
            GlassCard cardTel = new GlassCard("同步与延迟遥测", "TELEMETRY", UiTheme.Cyan, _dpiScale) {
                Bounds = SR(504, 456, 320, 218)
            };
            Controls.Add(cardTel);

            _tileTotalLat = new StatTile("预估总延迟", _dpiScale) { Bounds = SR(14, 38, 142, 42) };
            _tileDriverLat = new StatTile("驱动延迟", _dpiScale) { Bounds = SR(164, 38, 142, 42) };
            _tileCallbacks = new StatTile("FMOD / ASIO 回调", _dpiScale) { Bounds = SR(14, 86, 142, 42) };
            _tileErrors = new StatTile("断音 / 溢出", _dpiScale) { Bounds = SR(164, 86, 142, 42) };
            cardTel.Controls.Add(_tileTotalLat);
            cardTel.Controls.Add(_tileDriverLat);
            cardTel.Controls.Add(_tileCallbacks);
            cardTel.Controls.Add(_tileErrors);

            _bufferGauge = new BufferGaugeBar(_dpiScale) {
                Bounds = SR(14, 134, 292, 30)
            };
            cardTel.Controls.Add(_bufferGauge);

            Panel pnlStatusStrip = new Panel {
                Bounds = SR(14, 169, 292, 41),
                BackColor = UiTheme.TileBg
            };
            pnlStatusStrip.Paint += delegate(object s, PaintEventArgs pe) {
                pe.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                pe.Graphics.Clear(UiTheme.CardMid);
                RectangleF rr = new RectangleF(0.5f, 0.5f, pnlStatusStrip.Width - 1.5f, pnlStatusStrip.Height - 1.5f);
                using (System.Drawing.Drawing2D.GraphicsPath rp = UiTheme.CreateRoundedRect(rr, S(7)))
                using (SolidBrush bg = new SolidBrush(UiTheme.TileBg))
                using (Pen bp = new Pen(Color.FromArgb(46, 40, 84), 1f)) {
                    pe.Graphics.FillPath(bg, rp);
                    pe.Graphics.DrawPath(bp, rp);
                }
            };
            cardTel.Controls.Add(pnlStatusStrip);

            _lblStatAsio = new Label {
                Text = "● ASIO: 未启动 (等待驱动初始化)",
                Font = new Font("Microsoft YaHei UI", 7.8f),
                ForeColor = UiTheme.TextSecondary,
                BackColor = UiTheme.TileBg,
                Bounds = SR(8, 4, 276, 16),
                AutoEllipsis = true
            };
            pnlStatusStrip.Controls.Add(_lblStatAsio);

            _lblStatGame = new Label {
                Text = "● 游戏: 等待 Muse Dash 启动...",
                Font = new Font("Microsoft YaHei UI", 7.8f),
                ForeColor = UiTheme.TextMuted,
                BackColor = UiTheme.TileBg,
                Bounds = SR(8, 21, 276, 16),
                AutoEllipsis = true
            };
            pnlStatusStrip.Controls.Add(_lblStatGame);
        }

        private Label MakeFieldLabel(string text, int x, int y, int w, int h) {
            return new Label {
                Text = text,
                Font = new Font("Microsoft YaHei UI", 8.6f, FontStyle.Regular),
                ForeColor = UiTheme.TextMuted,
                BackColor = UiTheme.CardMid,
                Bounds = SR(x, y, w, h),
                TextAlign = ContentAlignment.MiddleLeft
            };
        }

        private NeonButton MakeButton(string text, int x, int y, int w, int h, NeonButtonStyle style) {
            return new NeonButton(_dpiScale) {
                Text = text,
                Bounds = SR(x, y, w, h),
                ButtonStyle = style
            };
        }

        private void AppendLog(string msg) {
            if (IsDisposed) return;
            if (InvokeRequired) {
                try { BeginInvoke((Action<string>)AppendLog, msg); } catch { }
                return;
            }
            string line = string.Format("[{0:HH:mm:ss}] {1}", DateTime.Now, msg);
            if (_txtLog.TextLength > 0) _txtLog.AppendText(Environment.NewLine);
            _txtLog.AppendText(line);
            _txtLog.SelectionStart = _txtLog.TextLength;
            _txtLog.ScrollToCaret();
        }

        private void OnEngineLog(string msg) {
            AppendLog(msg);
        }

        private void RefreshDrivers(bool isInitial) {
            string prevName = (_cmbDrivers.SelectedItem is AsioDriverInfo)
                ? ((AsioDriverInfo)_cmbDrivers.SelectedItem).Name
                : _cfg.AsioDriverName;

            var drivers = AsioEngine.EnumerateDrivers();
            _cmbDrivers.Items.Clear();
            foreach (var d in drivers) _cmbDrivers.Items.Add(d);

            if (drivers.Count == 0) {
                AppendLog("未在系统中检测到 64 位 ASIO 驱动 (HKLM\\SOFTWARE\\ASIO)。请先安装声卡/DAC 的 ASIO 驱动或 FlexASIO。");
                return;
            }

            int pick = 0;
            if (!string.IsNullOrEmpty(prevName)) {
                for (int i = 0; i < drivers.Count; i++) {
                    if (string.Equals(drivers[i].Name, prevName, StringComparison.OrdinalIgnoreCase)) {
                        pick = i;
                        break;
                    }
                }
            } else {
                for (int i = 0; i < drivers.Count; i++) {
                    if (drivers[i].Name.IndexOf("Realtek", StringComparison.OrdinalIgnoreCase) < 0) {
                        pick = i;
                        break;
                    }
                }
            }

            _cmbDrivers.SelectedIndex = pick;
            if (!isInitial) AppendLog("已刷新 ASIO 驱动列表，共检测到 " + drivers.Count + " 个驱动。");
        }

        private void OnDriverSelectionChanged(object sender, EventArgs e) {
            if (_asio.IsRunning) {
                StopAsioUi();
            }
            if (_asio.IsDriverLoaded) _asio.CloseDriver();
            _cmbChannels.Items.Clear();
            var driver = _cmbDrivers.SelectedItem as AsioDriverInfo;
            int offset = driver != null && string.Equals(driver.Name, _cfg.AsioDriverName, StringComparison.OrdinalIgnoreCase)
                ? _cfg.OutputChannelOffset : 0;
            _cmbChannels.Items.Add(new AsioChannelPair {
                FirstChannelIndex = offset,
                DisplayName = string.Format("Ch {0}-{1}", offset + 1, offset + 2)
            });
            _cmbChannels.SelectedIndex = 0;
        }

        private bool EnsureDriverOpened() {
            var info = _cmbDrivers.SelectedItem as AsioDriverInfo;
            if (info == null) {
                MessageBox.Show(this, "请先选择一个可用的 ASIO 驱动。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            if (_asio.IsDriverLoaded) return true;

            try {
                var pairs = _asio.OpenDriver(info, Handle);
                int prevCh = (_cmbChannels.SelectedItem is AsioChannelPair)
                    ? ((AsioChannelPair)_cmbChannels.SelectedItem).FirstChannelIndex
                    : _cfg.OutputChannelOffset;

                _cmbChannels.Items.Clear();
                foreach (var p in pairs) _cmbChannels.Items.Add(p);
                int pick = 0;
                for (int i = 0; i < pairs.Count; i++) {
                    if (pairs[i].FirstChannelIndex == prevCh) { pick = i; break; }
                }
                if (_cmbChannels.Items.Count > 0) _cmbChannels.SelectedIndex = pick;
                return true;
            } catch (Exception ex) {
                AppendLog("错误: " + ex.Message);
                MessageBox.Show(this, ex.Message, "ASIO 驱动打开失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        private bool StartAsioUi() {
            if (!EnsureDriverOpened()) return false;
            try {
                int reqSr = (_cmbSampleRate.SelectedIndex >= 0 && _cmbSampleRate.SelectedIndex < SampleRateChoices.Length)
                    ? SampleRateChoices[_cmbSampleRate.SelectedIndex] : 0;
                int chOffset = (_cmbChannels.SelectedItem is AsioChannelPair)
                    ? ((AsioChannelPair)_cmbChannels.SelectedItem).FirstChannelIndex : 0;
                LatencyProfile lp = (LatencyProfile)Math.Max(0, Math.Min(2, _segLatency.SelectedIndex));

                ApplyConfigToRing();
                _asio.Start(reqSr, chOffset, lp, _ring);
                SaveCurrentConfig();
                UpdateAsioButtons();
                return true;
            } catch (Exception ex) {
                AppendLog("启动 ASIO 失败: " + ex.Message);
                MessageBox.Show(this, ex.Message, "ASIO 启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                UpdateAsioButtons();
                return false;
            }
        }

        private void StopAsioUi() {
            _asio.TestToneEnabled = false;
            _asio.Stop();
            AppendLog("ASIO 引擎已停止。");
            UpdateAsioButtons();
        }

        private void UpdateAsioButtons() {
            if (_asio.IsRunning) {
                _btnToggleAsio.Text = "停止 ASIO 引擎";
                _btnToggleAsio.ButtonStyle = NeonButtonStyle.AccentWarn;
                _btnTestTone.Text = _asio.TestToneEnabled ? "■  停止测试音" : "测试音 (440Hz)";
                _btnTestTone.ButtonStyle = _asio.TestToneEnabled ? NeonButtonStyle.AccentPinkOutline : NeonButtonStyle.Secondary;
            } else {
                _btnToggleAsio.Text = "启动 ASIO 引擎";
                _btnToggleAsio.ButtonStyle = NeonButtonStyle.AccentCyan;
                _btnTestTone.Text = "测试音 (440Hz)";
                _btnTestTone.ButtonStyle = NeonButtonStyle.Secondary;
            }
        }

        private void OnToggleAsioClick(object sender, EventArgs e) {
            if (_asio.IsRunning) StopAsioUi();
            else StartAsioUi();
        }

        private void OnTestToneClick(object sender, EventArgs e) {
            if (!_asio.IsRunning) {
                if (!StartAsioUi()) return;
            }
            _asio.TestToneEnabled = !_asio.TestToneEnabled;
            AppendLog(_asio.TestToneEnabled ? "正在通过 ASIO 输出 440Hz 立体声测试音..." : "已停止测试音。");
            UpdateAsioButtons();
        }

        private void OnControlPanelClick(object sender, EventArgs e) {
            if (!EnsureDriverOpened()) return;
            try {
                _asio.OpenControlPanel();
            } catch (Exception ex) {
                AppendLog("打开 ASIO 控制面板失败: " + ex.Message);
                MessageBox.Show(this, ex.Message, "无法打开控制面板", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void OnAsioResetRequested() {
            if (IsDisposed) return;
            try {
                BeginInvoke((Action)delegate {
                    if (_resettingAsio) return;
                    _resettingAsio = true;
                    try {
                        AppendLog("收到 ASIO 驱动重置/缓冲区变更通知，正在自动重启 ASIO 引擎...");
                        bool wasRunning = _asio.IsRunning;
                        _asio.CloseDriver();
                        if (wasRunning) {
                            StartAsioUi();
                        }
                    } finally {
                        _resettingAsio = false;
                    }
                });
            } catch { }
        }

        private void OnBrowseGameClick(object sender, EventArgs e) {
            using (OpenFileDialog ofd = new OpenFileDialog()) {
                ofd.Title = "选择 MuseDash.exe";
                ofd.Filter = "Muse Dash (MuseDash.exe)|MuseDash.exe|可执行文件 (*.exe)|*.exe";
                if (!string.IsNullOrEmpty(_txtGamePath.Text)) {
                    string dir = Path.GetDirectoryName(_txtGamePath.Text);
                    if (Directory.Exists(dir)) ofd.InitialDirectory = dir;
                }
                if (ofd.ShowDialog(this) == DialogResult.OK) {
                    _txtGamePath.Text = ofd.FileName;
                    SaveCurrentConfig();
                }
            }
        }

        private void LaunchMuseDashWithAsio() {
            if (_launching) return;
            if (_gameProcess != null && !_gameProcess.HasExited) {
                MessageBox.Show(this, "请先退出由本桥接器启动的 Muse Dash。", "Muse Dash 已运行",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string exePath = _txtGamePath.Text.Trim();
            if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath)) {
                MessageBox.Show(this, "请先选择正确的 MuseDash.exe 路径。", "路径无效", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            Process[] existing = Process.GetProcessesByName("MuseDash");
            foreach (Process process in existing) process.Dispose();
            if (existing.Length > 0) {
                var res = MessageBox.Show(this,
                    "检测到 MuseDash.exe 已在运行中。为确保音频从启动阶段即接入 ASIO，建议先关闭现有游戏再重新启动。\n是否仍要启动新实例？",
                    "Muse Dash 已运行", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (res != DialogResult.Yes) return;
            }

            if (!_asio.IsRunning) {
                if (!StartAsioUi()) return;
            }
            if (_asio.TestToneEnabled) {
                _asio.TestToneEnabled = false;
                UpdateAsioButtons();
            }

            SaveCurrentConfig();
            _launching = true;
            _btnLaunchGame.Enabled = false;
            _btnLaunchGame.Text = "正在启动并注入 WASAPI→ASIO 桥接...";

            string extraArgs = _txtLaunchArgs.Text;
            bool injectSteam = _chkSteamAppId.Checked;
            bool minAfter = _chkMinimizeOnLaunch.Checked;

            if (_ring.IsValid) {
                var h = _ring.Header;
                h->HookState = RingConstants.StateWaiting;
                Volatile.Write(ref h->StreamActive, 0);
                Volatile.Write(ref h->EventDriven, 0);
                h->ProducerCallbacks = 0;
                Interlocked.Exchange(ref h->UnderrunCount, 0);
                h->OverrunCount = 0;
                h->GameRequestedSampleRate = 0;
                h->GameProcessId = 0;
                h->ActiveWasapiBufferFrames = 0;
                _ring.DiscardQueuedAudio();
            }

            ThreadPool.QueueUserWorkItem(delegate {
                Process game = null;
                Exception failure = null;
                try {
                    LaunchResult lr = ProcessInjector.LaunchAndHook(exePath, extraArgs, injectSteam, _ringName, AppendLog);
                    game = Process.GetProcessById(lr.ProcessId);
                } catch (Exception ex) {
                    failure = ex;
                }
                try {
                    BeginInvoke((Action)delegate {
                        if (_gameProcess != null) _gameProcess.Dispose();
                        _gameProcess = game;
                        _launching = false;
                        _btnLaunchGame.Enabled = true;
                        _btnLaunchGame.Text = "▶  启动 MUSE DASH  ·  通过 ASIO 输出音频";
                        if (failure != null) {
                            AppendLog("启动游戏失败: " + failure.Message);
                            MessageBox.Show(this, failure.Message, "启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        } else {
                            AppendLog("Muse Dash 已成功启动 (PID=" + game.Id + ")！请保持本窗口运行以持续通过 ASIO 输出音频。");
                            if (minAfter) WindowState = FormWindowState.Minimized;
                        }
                    });
                } catch (InvalidOperationException) {
                    if (game != null) game.Dispose();
                }
            });
        }

        private void OnMixerControlChanged(object sender, EventArgs e) {
            _lblVolumeVal.Text = _sliderVolume.Value + "%";
            _lblVolumeVal.ForeColor = _chkMute.Checked ? UiTheme.Pink : UiTheme.Cyan;
            ApplyConfigToRing();
        }

        private void ApplyConfigToRing() {
            if (!_ring.IsValid) return;
            var h = _ring.Header;
            h->MasterVolume = _sliderVolume.Value / 100.0f;
            h->Mute = _chkMute.Checked ? 1 : 0;
            h->SoftClip = _chkSoftClip.Checked ? 1 : 0;
        }

        private void SaveCurrentConfig() {
            if (_cmbDrivers.SelectedItem is AsioDriverInfo) {
                _cfg.AsioDriverName = ((AsioDriverInfo)_cmbDrivers.SelectedItem).Name;
            }
            if (_cmbSampleRate.SelectedIndex >= 0 && _cmbSampleRate.SelectedIndex < SampleRateChoices.Length) {
                _cfg.RequestedSampleRate = SampleRateChoices[_cmbSampleRate.SelectedIndex];
            }
            if (_cmbChannels.SelectedItem is AsioChannelPair) {
                _cfg.OutputChannelOffset = ((AsioChannelPair)_cmbChannels.SelectedItem).FirstChannelIndex;
            }
            _cfg.Latency = (LatencyProfile)Math.Max(0, Math.Min(2, _segLatency.SelectedIndex));
            _cfg.MasterVolume = _sliderVolume.Value / 100.0f;
            _cfg.SoftClip = _chkSoftClip.Checked;
            _cfg.GameExePath = _txtGamePath.Text.Trim();
            _cfg.LaunchArgs = _txtLaunchArgs.Text.Trim();
            _cfg.InjectSteamAppId = _chkSteamAppId.Checked;
            _cfg.MinimizeOnGameLaunch = _chkMinimizeOnLaunch.Checked;
            _cfg.Save();
        }

        private static string FormatDb(float linear) {
            if (linear <= 0.00015f) return "-∞";
            double db = 20.0 * Math.Log10(linear);
            if (db < -60.0) return "-∞";
            return db.ToString("0.0");
        }

        private void OnUiTimerTick(object sender, EventArgs e) {
            if (!_ring.IsValid) return;
            SharedRingHeader* h = _ring.Header;
            if (_gameProcess != null && _gameProcess.HasExited) {
                _gameProcess.Dispose();
                _gameProcess = null;
                Volatile.Write(ref h->StreamActive, 0);
                Volatile.Write(ref h->EventDriven, 0);
                Volatile.Write(ref h->HookState, RingConstants.StateStopped);
                _ring.DiscardQueuedAudio();
                _ring.SetMessage("Game process exited");
            }

            bool asioRunning = _asio.IsRunning;
            float pl = asioRunning ? h->PeakL : 0f;
            float pr = asioRunning ? h->PeakR : 0f;
            _vuMeter.PushLevels(pl, pr);

            int hookState = Volatile.Read(ref h->HookState);
            int streamActive = Volatile.Read(ref h->StreamActive);
            int gamePid = h->GameProcessId;
            int gameSr = h->GameRequestedSampleRate;
            int gameCh = h->GameRequestedChannels;
            int activeWasapiBuf = h->ActiveWasapiBufferFrames;
            long writePos = Volatile.Read(ref h->WriteFrameIndex);
            long readPos = SharedAudioRing.GetReadPosition(h);
            long buffered = Math.Max(0, writePos - readPos);
            long prodCb = h->ProducerCallbacks;
            long consCb = h->ConsumerCallbacks;
            long underruns = h->UnderrunCount;
            long overruns = h->OverrunCount;

            string curMsg = _ring.GetMessage();
            if (!string.IsNullOrEmpty(curMsg) && curMsg != _lastHookMsg) {
                _lastHookMsg = curMsg;
                AppendLog("[Hook] " + curMsg);
            }

            int hostRate = Math.Max(1, h->SampleRate);
            double ringMs = buffered * 1000.0 / (gameSr > 0 ? gameSr : hostRate);
            double outLatMs = asioRunning ? (_asio.OutputLatencyFrames * 1000.0 / Math.Max(1, _asio.SampleRate)) : 0.0;
            double totalEstMs = outLatMs + ringMs;
            double bufMs = asioRunning ? (_asio.BufferSize * 1000.0 / Math.Max(1, _asio.SampleRate)) : 0.0;

            // Update Hero Banner & Vinyl Deck visuals
            string badgeText;
            Color badgeColor;
            string quickInfo;
            if (asioRunning && streamActive != 0) {
                badgeText = "ASIO 直通中";
                badgeColor = UiTheme.Green;
                quickInfo = string.Format("{0} Hz · 缓冲 {1} smp · 总延迟 ~{2:F1} ms", _asio.SampleRate, _asio.BufferSize, totalEstMs);
            } else if (asioRunning) {
                badgeText = _asio.TestToneEnabled ? "测试音输出" : "ASIO 已就绪";
                badgeColor = _asio.TestToneEnabled ? UiTheme.PinkBright : UiTheme.Cyan;
                quickInfo = string.Format("{0} · {1} Hz · {2} smp ({3:F2}ms)", _asio.DriverName, _asio.SampleRate, _asio.BufferSize, bufMs);
            } else {
                badgeText = "待机中";
                badgeColor = UiTheme.TextMuted;
                var selDrv = _cmbDrivers.SelectedItem as AsioDriverInfo;
                quickInfo = (selDrv != null)
                    ? ("已选驱动: " + selDrv.Name)
                    : "选择 64 位 ASIO 驱动或直接点击启动游戏";
            }

            _heroBanner.UpdateLiveState(badgeText, badgeColor, asioRunning, quickInfo, pl, pr);
            _vinylDeck.TickVisual(asioRunning, streamActive != 0, _asio.TestToneEnabled, pl, pr);

            // Deck metadata right beside the spinning vinyl
            if (asioRunning && streamActive != 0) {
                bool resample = (gameSr > 0 && gameSr != _asio.SampleRate);
                _signalBadge.SetMode(resample ? "AUTO RESAMPLE" : "1:1 DIRECT", resample ? UiTheme.Yellow : UiTheme.Green);
            } else if (asioRunning && _asio.TestToneEnabled) {
                _signalBadge.SetMode("440Hz TONE", UiTheme.PinkBright);
            } else if (asioRunning) {
                _signalBadge.SetMode("ASIO READY", UiTheme.Cyan);
            } else {
                _signalBadge.SetMode("STANDBY", UiTheme.TextMuted);
            }

            if (asioRunning) {
                SetTextIfChanged(_lblDeckFormat, string.Format("{0} Hz · {1}", _asio.SampleRate, AsioEngine.SampleTypeName(_asio.SampleType)));
                SetTextIfChanged(_lblDeckBuffer, string.Format("缓冲 {0} smp ({1:F2} ms)", _asio.BufferSize, bufMs));
            } else {
                SetTextIfChanged(_lblDeckFormat, "ASIO 引擎未启动");
                SetTextIfChanged(_lblDeckBuffer, "点击启动 ASIO 或直接启动游戏");
            }
            SetTextIfChanged(_lblDeckPeak, string.Format("PEAK  L {0} dB   R {1} dB", FormatDb(pl), FormatDb(pr)));

            // 2x2 KPI Stat Tiles
            if (asioRunning) {
                Color latCol = (totalEstMs < 12.0) ? UiTheme.Green : ((totalEstMs < 24.0) ? UiTheme.Cyan : UiTheme.Yellow);
                _tileTotalLat.SetValue(string.Format("~{0:F1} ms", totalEstMs), latCol);
                _tileDriverLat.SetValue(string.Format("{0:F2} ms", outLatMs), UiTheme.Cyan);
            } else {
                _tileTotalLat.SetValue("--", UiTheme.TextDim);
                _tileDriverLat.SetValue("--", UiTheme.TextDim);
            }

            _tileCallbacks.SetValue(string.Format("{0} / {1}", prodCb, consCb), (prodCb > 0 || consCb > 0) ? UiTheme.TextPrimary : UiTheme.TextMuted);
            Color errCol = (underruns > 0 || overruns > 0) ? UiTheme.PinkBright : (asioRunning ? UiTheme.Green : UiTheme.TextMuted);
            _tileErrors.SetValue(string.Format("{0} / {1}", underruns, overruns), errCol);

            // Buffer fill bar
            long capFrames = Math.Max(1, Math.Max(activeWasapiBuf, h->VirtualWasapiBufferFrames));
            float fillRatio = asioRunning ? Math.Min(1f, (float)buffered / (float)capFrames) : 0f;
            Color gaugeColor = (fillRatio > 0.85f) ? UiTheme.Pink : ((fillRatio > 0.15f) ? UiTheme.Green : UiTheme.Cyan);
            _bufferGauge.UpdateBuffer(fillRatio, string.Format("{0} / {1} ({2:F1} ms)", buffered, capFrames, ringMs), gaugeColor);

            // Detailed ASIO & Game status lines
            if (asioRunning) {
                string asioFull = string.Format("● ASIO: {0} ({1}Hz · {2}smp)", _asio.DriverName, _asio.SampleRate, _asio.BufferSize);
                SetTextIfChanged(_lblStatAsio, asioFull);
                _lblStatAsio.ForeColor = UiTheme.CyanSoft;
            } else {
                SetTextIfChanged(_lblStatAsio, "● ASIO: 未启动 (等待驱动初始化)");
                _lblStatAsio.ForeColor = UiTheme.TextMuted;
            }

            string stateText;
            Color gameCol = UiTheme.TextMuted;
            switch (hookState) {
                case RingConstants.StateHookInstalled: stateText = "已注入 IAT Hook，等待音频初始化..."; gameCol = UiTheme.Cyan; break;
                case RingConstants.StateEnumerated: stateText = "FMOD 正在枚举音频设备..."; gameCol = UiTheme.Cyan; break;
                case RingConstants.StateInitialized: stateText = string.Format("FMOD 已初始化 ({0}Hz {1}ch)", gameSr, gameCh); gameCol = UiTheme.Cyan; break;
                case RingConstants.StatePlaying:
                    if (asioRunning && gameSr > 0 && gameSr != _asio.SampleRate) {
                        stateText = string.Format("正在播放 ({0}Hz→{1}Hz 自动重采样)", gameSr, _asio.SampleRate);
                        gameCol = UiTheme.Yellow;
                    } else {
                        stateText = string.Format("正在播放 ({0}Hz {1}ch 1:1 直通)", gameSr, gameCh);
                        gameCol = UiTheme.Green;
                    }
                    break;
                case RingConstants.StateStopped: stateText = "游戏音频流已停止"; break;
                case RingConstants.StateError: stateText = "Hook 错误 (0x" + h->LastErrorCode.ToString("X") + ")"; gameCol = UiTheme.PinkBright; break;
                default: stateText = "等待 Muse Dash 启动..."; break;
            }
            string pidPart = (gamePid > 0) ? ("PID " + gamePid + " | ") : string.Empty;
            SetTextIfChanged(_lblStatGame, "● 游戏: " + pidPart + stateText);
            _lblStatGame.ForeColor = gameCol;
        }

        private static void SetTextIfChanged(Control c, string text) {
            if (!string.Equals(c.Text, text, StringComparison.Ordinal)) {
                c.Text = text;
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e) {
            if (_uiTimer != null) {
                _uiTimer.Stop();
                _uiTimer.Dispose();
            }
            SaveCurrentConfig();
            _asio.Dispose();
            if (_gameProcess != null) _gameProcess.Dispose();
            _ring.Dispose();
            if (_toolTip != null) _toolTip.Dispose();
            base.OnFormClosing(e);
        }
    }
}
