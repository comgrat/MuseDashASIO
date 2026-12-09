using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using MuseDashASIO.Shared;

namespace MuseDashASIO {
    public sealed class StereoVuMeter : Control {
        private float _levelL;
        private float _levelR;
        private float _peakHoldL;
        private float _peakHoldR;
        private int _holdTicksL;
        private int _holdTicksR;

        public StereoVuMeter() {
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            BackColor = Color.FromArgb(20, 22, 31);
        }

        public void PushLevels(float rawL, float rawR) {
            float nl = ToMeterScale(rawL);
            float nr = ToMeterScale(rawR);

            _levelL = (nl > _levelL) ? nl : (_levelL * 0.80f + nl * 0.20f);
            _levelR = (nr > _levelR) ? nr : (_levelR * 0.80f + nr * 0.20f);
            if (_levelL < 0.002f) _levelL = 0f;
            if (_levelR < 0.002f) _levelR = 0f;

            if (_levelL >= _peakHoldL) { _peakHoldL = _levelL; _holdTicksL = 24; }
            else if (_holdTicksL > 0) _holdTicksL--;
            else _peakHoldL = Math.Max(0f, _peakHoldL - 0.03f);

            if (_levelR >= _peakHoldR) { _peakHoldR = _levelR; _holdTicksR = 24; }
            else if (_holdTicksR > 0) _holdTicksR--;
            else _peakHoldR = Math.Max(0f, _peakHoldR - 0.03f);

            Invalidate();
        }

        private static float ToMeterScale(float linear) {
            if (linear <= 0.0001f) return 0f;
            double db = 20.0 * Math.Log10(linear); // -60dB .. 0dB
            double norm = (db + 60.0) / 60.0;
            if (norm < 0.0) norm = 0.0;
            if (norm > 1.0) norm = 1.0;
            return (float)norm;
        }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);

            int padLeft = 22;
            int padRight = 8;
            int w = Math.Max(10, Width - padLeft - padRight);
            int barH = Math.Max(6, (Height - 10) / 2);

            DrawBar(g, "L", padLeft, 3, w, barH, _levelL, _peakHoldL);
            DrawBar(g, "R", padLeft, 6 + barH, w, barH, _levelR, _peakHoldR);
        }

        private void DrawBar(Graphics g, string label, int x, int y, int w, int h, float val, float hold) {
            using (Brush tb = new SolidBrush(Color.FromArgb(160, 170, 195)))
            using (Font f = new Font("Consolas", 8.5f, FontStyle.Bold)) {
                g.DrawString(label, f, tb, 4, y - 1);
            }

            Rectangle bg = new Rectangle(x, y, w, h);
            using (Brush bb = new SolidBrush(Color.FromArgb(30, 34, 48))) {
                g.FillRectangle(bb, bg);
            }

            int fillW = (int)(w * val);
            if (fillW > 0) {
                Rectangle fillRect = new Rectangle(x, y, fillW, h);
                using (var grad = new LinearGradientBrush(bg, Color.FromArgb(38, 208, 206), Color.FromArgb(255, 61, 129), 0f)) {
                    ColorBlend cb = new ColorBlend();
                    cb.Positions = new float[] { 0.0f, 0.72f, 0.90f, 1.0f };
                    cb.Colors = new Color[] {
                        Color.FromArgb(38, 208, 206),
                        Color.FromArgb(88, 224, 155),
                        Color.FromArgb(255, 190, 61),
                        Color.FromArgb(255, 61, 129)
                    };
                    grad.InterpolationColors = cb;
                    g.FillRectangle(grad, fillRect);
                }
            }

            if (hold > 0.01f) {
                int hx = x + Math.Min(w - 2, (int)(w * hold));
                using (Brush hb = new SolidBrush(Color.FromArgb(245, 248, 255))) {
                    g.FillRectangle(hb, hx, y, 2, h);
                }
            }
        }
    }

    public unsafe sealed class MainForm : Form {
        // Theme Colors
        private static readonly Color ColBg = Color.FromArgb(20, 22, 31);
        private static readonly Color ColCard = Color.FromArgb(29, 33, 47);
        private static readonly Color ColCardBorder = Color.FromArgb(46, 53, 76);
        private static readonly Color ColInputBg = Color.FromArgb(22, 25, 36);
        private static readonly Color ColText = Color.FromArgb(236, 240, 248);
        private static readonly Color ColTextMuted = Color.FromArgb(148, 158, 184);
        private static readonly Color ColPink = Color.FromArgb(255, 61, 129);
        private static readonly Color ColPinkHover = Color.FromArgb(255, 92, 149);
        private static readonly Color ColCyan = Color.FromArgb(38, 208, 206);
        private static readonly Color ColBtnSec = Color.FromArgb(44, 51, 74);
        private static readonly Color ColGreen = Color.FromArgb(62, 213, 152);
        private static readonly Color ColWarn = Color.FromArgb(255, 184, 77);

        private readonly AppConfig _cfg;
        private readonly string _ringName = RingConstants.MappingName + "_" + Guid.NewGuid().ToString("N");
        private readonly SharedAudioRing _ring;
        private readonly AsioEngine _asio;
        private readonly bool _autoLaunch;

        // UI Controls
        private Label _lblBadge;
        private ComboBox _cmbDrivers;
        private Button _btnRefresh;
        private Button _btnControlPanel;
        private ComboBox _cmbSampleRate;
        private ComboBox _cmbChannels;
        private ComboBox _cmbLatency;
        private Button _btnToggleAsio;
        private Button _btnTestTone;

        private TextBox _txtGamePath;
        private Button _btnBrowse;
        private TextBox _txtLaunchArgs;
        private CheckBox _chkSteamAppId;
        private CheckBox _chkMinimizeOnLaunch;
        private Button _btnLaunchGame;

        private StereoVuMeter _vuMeter;
        private TrackBar _trkVolume;
        private Label _lblVolumeVal;
        private CheckBox _chkMute;
        private CheckBox _chkSoftClip;
        private Button _btnResetUnderrun;

        private Label _lblStatAsio;
        private Label _lblStatGame;
        private Label _lblStatBuffer;
        private Label _lblStatCounters;
        private TextBox _txtLog;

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

            InitializeUi();
            ApplyConfigToRing();
            RefreshDrivers(true);

            _uiTimer = new System.Windows.Forms.Timer();
            _uiTimer.Interval = 40; // 25 Hz smooth VU + telemetry
            _uiTimer.Tick += OnUiTimerTick;
            _uiTimer.Start();

            AppendLog("MuseDash ASIO 独立桥接器已就绪。无需修改任何游戏原文件。");
            if (!string.IsNullOrEmpty(_cfg.GameExePath)) {
                AppendLog("已自动检测到游戏路径: " + _cfg.GameExePath);
            }
        }

        protected override void OnShown(EventArgs e) {
            base.OnShown(e);
            if (_autoLaunch) {
                BeginInvoke((Action)delegate { LaunchMuseDashWithAsio(); });
            }
        }

        private void InitializeUi() {
            Text = "MuseDash ASIO — 独立低延迟 ASIO 音频桥接器";
            ClientSize = new Size(680, 740);
            MinimumSize = new Size(660, 720);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = ColBg;
            ForeColor = ColText;
            Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Regular);

            // --- Header ---
            Panel pnlHeader = new Panel {
                Bounds = new Rectangle(0, 0, 680, 66),
                BackColor = Color.FromArgb(24, 27, 39)
            };
            pnlHeader.Paint += delegate(object s, PaintEventArgs pe) {
                using (Pen p = new Pen(ColCardBorder, 1)) {
                    pe.Graphics.DrawLine(p, 0, pnlHeader.Height - 1, pnlHeader.Width, pnlHeader.Height - 1);
                }
            };
            Controls.Add(pnlHeader);

            Label lblTitle = new Label {
                Text = "MuseDash ASIO",
                Font = new Font("Microsoft YaHei UI", 15f, FontStyle.Bold),
                ForeColor = ColText,
                AutoSize = true,
                Location = new Point(18, 10)
            };
            pnlHeader.Controls.Add(lblTitle);

            Label lblSub = new Label {
                Text = "Unity FMOD WASAPI → 原生 ASIO 零修改独立直通应用",
                Font = new Font("Microsoft YaHei UI", 8.5f),
                ForeColor = ColTextMuted,
                AutoSize = true,
                Location = new Point(20, 40)
            };
            pnlHeader.Controls.Add(lblSub);

            _lblBadge = new Label {
                Text = "● 待机中",
                Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold),
                ForeColor = ColTextMuted,
                BackColor = Color.FromArgb(35, 40, 58),
                TextAlign = ContentAlignment.MiddleCenter,
                Bounds = new Rectangle(522, 18, 140, 30)
            };
            pnlHeader.Controls.Add(_lblBadge);

            int y = 78;

            // --- Card 1: ASIO Settings ---
            Panel cardAsio = CreateCard("1. ASIO 驱动与输出配置", 16, y, 648, 152);
            Controls.Add(cardAsio);

            cardAsio.Controls.Add(MakeLabel("ASIO 驱动:", 14, 38, 76));
            _cmbDrivers = MakeCombo(94, 34, 336);
            _cmbDrivers.SelectedIndexChanged += OnDriverSelectionChanged;
            cardAsio.Controls.Add(_cmbDrivers);

            _btnRefresh = MakeSecondaryButton("刷新", 438, 33, 74, 28);
            _btnRefresh.Click += delegate { RefreshDrivers(false); };
            cardAsio.Controls.Add(_btnRefresh);

            _btnControlPanel = MakeSecondaryButton("驱动控制面板", 520, 33, 114, 28);
            _btnControlPanel.Click += OnControlPanelClick;
            cardAsio.Controls.Add(_btnControlPanel);

            cardAsio.Controls.Add(MakeLabel("采样率:", 14, 76, 76));
            _cmbSampleRate = MakeCombo(94, 72, 180);
            _cmbSampleRate.Items.Add("自动 (跟随驱动当前)");
            _cmbSampleRate.Items.Add("44100 Hz");
            _cmbSampleRate.Items.Add("48000 Hz");
            _cmbSampleRate.Items.Add("88200 Hz");
            _cmbSampleRate.Items.Add("96000 Hz");
            _cmbSampleRate.Items.Add("192000 Hz");
            int srIdx = Array.IndexOf(SampleRateChoices, _cfg.RequestedSampleRate);
            _cmbSampleRate.SelectedIndex = (srIdx >= 0) ? srIdx : 0;
            cardAsio.Controls.Add(_cmbSampleRate);

            cardAsio.Controls.Add(MakeLabel("输出声道:", 290, 76, 74));
            _cmbChannels = MakeCombo(366, 72, 268);
            _cmbChannels.Items.Add(new AsioChannelPair { FirstChannelIndex = 0, DisplayName = "Ch 1-2 (默认立体声)" });
            _cmbChannels.SelectedIndex = 0;
            cardAsio.Controls.Add(_cmbChannels);

            cardAsio.Controls.Add(MakeLabel("延迟档位:", 14, 114, 76));
            _cmbLatency = MakeCombo(94, 110, 210);
            _cmbLatency.Items.Add("极低延迟 (Ultra-Low)");
            _cmbLatency.Items.Add("低延迟 (Low - 推荐)");
            _cmbLatency.Items.Add("稳定模式 (Safe)");
            _cmbLatency.SelectedIndex = (int)_cfg.Latency;
            cardAsio.Controls.Add(_cmbLatency);

            _btnToggleAsio = MakeSecondaryButton("启动 ASIO 引擎", 320, 108, 152, 30);
            _btnToggleAsio.ForeColor = ColCyan;
            _btnToggleAsio.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
            _btnToggleAsio.Click += OnToggleAsioClick;
            cardAsio.Controls.Add(_btnToggleAsio);

            _btnTestTone = MakeSecondaryButton("测试音 (440Hz)", 482, 108, 152, 30);
            _btnTestTone.Click += OnTestToneClick;
            cardAsio.Controls.Add(_btnTestTone);

            y += 164;

            // --- Card 2: Game Launch ---
            Panel cardGame = CreateCard("2. Muse Dash 游戏启动与音频劫持", 16, y, 648, 148);
            Controls.Add(cardGame);

            cardGame.Controls.Add(MakeLabel("游戏路径:", 14, 38, 76));
            _txtGamePath = new TextBox {
                Bounds = new Rectangle(94, 35, 444, 26),
                BackColor = ColInputBg,
                ForeColor = ColText,
                BorderStyle = BorderStyle.FixedSingle,
                Text = _cfg.GameExePath
            };
            cardGame.Controls.Add(_txtGamePath);

            _btnBrowse = MakeSecondaryButton("浏览...", 546, 33, 88, 28);
            _btnBrowse.Click += OnBrowseGameClick;
            cardGame.Controls.Add(_btnBrowse);

            cardGame.Controls.Add(MakeLabel("启动参数:", 14, 74, 76));
            _txtLaunchArgs = new TextBox {
                Bounds = new Rectangle(94, 71, 210, 26),
                BackColor = ColInputBg,
                ForeColor = ColText,
                BorderStyle = BorderStyle.FixedSingle,
                Text = _cfg.LaunchArgs
            };
            cardGame.Controls.Add(_txtLaunchArgs);

            _chkSteamAppId = new CheckBox {
                Text = "传递 Steam AppID (774171)",
                Checked = _cfg.InjectSteamAppId,
                ForeColor = ColText,
                AutoSize = true,
                Location = new Point(316, 74)
            };
            cardGame.Controls.Add(_chkSteamAppId);

            _chkMinimizeOnLaunch = new CheckBox {
                Text = "启动后最小化",
                Checked = _cfg.MinimizeOnGameLaunch,
                ForeColor = ColTextMuted,
                AutoSize = true,
                Location = new Point(522, 74)
            };
            cardGame.Controls.Add(_chkMinimizeOnLaunch);

            _btnLaunchGame = new Button {
                Text = "▶  启动 Muse Dash (通过 ASIO 输出音频)",
                Bounds = new Rectangle(14, 104, 620, 34),
                FlatStyle = FlatStyle.Flat,
                BackColor = ColPink,
                ForeColor = Color.White,
                Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            _btnLaunchGame.FlatAppearance.BorderSize = 0;
            _btnLaunchGame.FlatAppearance.MouseOverBackColor = ColPinkHover;
            _btnLaunchGame.Click += delegate { LaunchMuseDashWithAsio(); };
            cardGame.Controls.Add(_btnLaunchGame);

            y += 160;

            // --- Card 3: Live Monitor & Mixer ---
            Panel cardMon = CreateCard("3. 实时监听、混音控制与延迟遥测", 16, y, 648, 178);
            Controls.Add(cardMon);

            _vuMeter = new StereoVuMeter {
                Bounds = new Rectangle(14, 34, 620, 36)
            };
            cardMon.Controls.Add(_vuMeter);

            cardMon.Controls.Add(MakeLabel("主音量:", 14, 80, 56));
            _trkVolume = new TrackBar {
                Bounds = new Rectangle(72, 74, 220, 32),
                Minimum = 0,
                Maximum = 100,
                TickStyle = TickStyle.None,
                Value = Math.Max(0, Math.Min(100, (int)Math.Round(_cfg.MasterVolume * 100))),
                BackColor = ColCard
            };
            _trkVolume.Scroll += OnMixerControlChanged;
            cardMon.Controls.Add(_trkVolume);

            _lblVolumeVal = new Label {
                Text = _trkVolume.Value + "%",
                ForeColor = ColCyan,
                Font = new Font("Consolas", 9.5f, FontStyle.Bold),
                Bounds = new Rectangle(296, 80, 44, 20)
            };
            cardMon.Controls.Add(_lblVolumeVal);

            _chkMute = new CheckBox {
                Text = "静音",
                ForeColor = ColText,
                AutoSize = true,
                Location = new Point(346, 80)
            };
            _chkMute.CheckedChanged += OnMixerControlChanged;
            cardMon.Controls.Add(_chkMute);

            _chkSoftClip = new CheckBox {
                Text = "防削波软限幅",
                Checked = _cfg.SoftClip,
                ForeColor = ColText,
                AutoSize = true,
                Location = new Point(414, 80)
            };
            _chkSoftClip.CheckedChanged += OnMixerControlChanged;
            cardMon.Controls.Add(_chkSoftClip);

            _btnResetUnderrun = MakeSecondaryButton("清零断音", 548, 76, 86, 26);
            _btnResetUnderrun.Click += delegate {
                if (_ring.IsValid) Interlocked.Exchange(ref _ring.Header->UnderrunCount, 0);
            };
            cardMon.Controls.Add(_btnResetUnderrun);

            _lblStatAsio = MakeTelemetryLabel("ASIO 状态: 未启动", 14, 114, 620);
            _lblStatGame = MakeTelemetryLabel("游戏连接: 等待 Muse Dash 启动...", 14, 134, 620);
            _lblStatBuffer = MakeTelemetryLabel("缓冲/延迟: --", 14, 154, 330);
            _lblStatCounters = MakeTelemetryLabel("回调: 0 / 0 | 断音: 0", 350, 154, 284);
            cardMon.Controls.Add(_lblStatAsio);
            cardMon.Controls.Add(_lblStatGame);
            cardMon.Controls.Add(_lblStatBuffer);
            cardMon.Controls.Add(_lblStatCounters);

            y += 190;

            // --- Card 4: Log ---
            Panel cardLog = CreateCard("4. 运行日志", 16, y, 648, 136);
            Controls.Add(cardLog);

            _txtLog = new TextBox {
                Bounds = new Rectangle(12, 30, 624, 96),
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = ColInputBg,
                ForeColor = Color.FromArgb(186, 198, 224),
                BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Consolas", 8.5f)
            };
            cardLog.Controls.Add(_txtLog);
        }

        private Panel CreateCard(string title, int x, int y, int w, int h) {
            Panel p = new Panel {
                Bounds = new Rectangle(x, y, w, h),
                BackColor = ColCard
            };
            p.Paint += delegate(object s, PaintEventArgs pe) {
                using (Pen pen = new Pen(ColCardBorder, 1)) {
                    pe.Graphics.DrawRectangle(pen, 0, 0, p.Width - 1, p.Height - 1);
                }
            };
            Label lbl = new Label {
                Text = title,
                Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold),
                ForeColor = ColCyan,
                AutoSize = true,
                Location = new Point(12, 8)
            };
            p.Controls.Add(lbl);
            return p;
        }

        private Label MakeLabel(string text, int x, int y, int w) {
            return new Label {
                Text = text,
                ForeColor = ColTextMuted,
                Bounds = new Rectangle(x, y, w, 20),
                TextAlign = ContentAlignment.MiddleLeft
            };
        }

        private Label MakeTelemetryLabel(string text, int x, int y, int w) {
            return new Label {
                Text = text,
                ForeColor = Color.FromArgb(205, 214, 236),
                Font = new Font("Consolas", 8.8f),
                Bounds = new Rectangle(x, y, w, 18)
            };
        }

        private ComboBox MakeCombo(int x, int y, int w) {
            return new ComboBox {
                Bounds = new Rectangle(x, y, w, 26),
                DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.Flat,
                BackColor = ColInputBg,
                ForeColor = ColText
            };
        }

        private Button MakeSecondaryButton(string text, int x, int y, int w, int h) {
            Button b = new Button {
                Text = text,
                Bounds = new Rectangle(x, y, w, h),
                FlatStyle = FlatStyle.Flat,
                BackColor = ColBtnSec,
                ForeColor = ColText,
                Cursor = Cursors.Hand
            };
            b.FlatAppearance.BorderColor = ColCardBorder;
            b.FlatAppearance.BorderSize = 1;
            return b;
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
            // 1. Prefer previously saved driver
            if (!string.IsNullOrEmpty(prevName)) {
                for (int i = 0; i < drivers.Count; i++) {
                    if (string.Equals(drivers[i].Name, prevName, StringComparison.OrdinalIgnoreCase)) {
                        pick = i;
                        break;
                    }
                }
            } else {
                // 2. Auto-prefer dedicated USB DAC / external ASIO over onboard Realtek if multiple exist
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
                LatencyProfile lp = (LatencyProfile)Math.Max(0, Math.Min(2, _cmbLatency.SelectedIndex));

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
                _btnToggleAsio.ForeColor = ColWarn;
                _btnTestTone.Text = _asio.TestToneEnabled ? "停止测试音 ■" : "测试音 (440Hz)";
                _btnTestTone.ForeColor = _asio.TestToneEnabled ? ColPink : ColText;
            } else {
                _btnToggleAsio.Text = "启动 ASIO 引擎";
                _btnToggleAsio.ForeColor = ColCyan;
                _btnTestTone.Text = "测试音 (440Hz)";
                _btnTestTone.ForeColor = ColText;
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

            // Warn if MuseDash is already running
            Process[] existing = Process.GetProcessesByName("MuseDash");
            foreach (Process process in existing) process.Dispose();
            if (existing.Length > 0) {
                var res = MessageBox.Show(this,
                    "检测到 MuseDash.exe 已在运行中。为确保音频从启动阶段即接入 ASIO，建议先关闭现有游戏再重新启动。\n是否仍要启动新实例？",
                    "Muse Dash 已运行", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (res != DialogResult.Yes) return;
            }

            // Ensure ASIO is started FIRST so SharedMemory carries exact ASIO sample rate & buffer period!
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

            // Reset stale hook telemetry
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
                        _btnLaunchGame.Text = "▶  启动 Muse Dash (通过 ASIO 输出音频)";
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
            _lblVolumeVal.Text = _trkVolume.Value + "%";
            ApplyConfigToRing();
        }

        private void ApplyConfigToRing() {
            if (!_ring.IsValid) return;
            var h = _ring.Header;
            h->MasterVolume = _trkVolume.Value / 100.0f;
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
            if (_cmbLatency.SelectedIndex >= 0) {
                _cfg.Latency = (LatencyProfile)_cmbLatency.SelectedIndex;
            }
            _cfg.MasterVolume = _trkVolume.Value / 100.0f;
            _cfg.SoftClip = _chkSoftClip.Checked;
            _cfg.GameExePath = _txtGamePath.Text.Trim();
            _cfg.LaunchArgs = _txtLaunchArgs.Text.Trim();
            _cfg.InjectSteamAppId = _chkSteamAppId.Checked;
            _cfg.MinimizeOnGameLaunch = _chkMinimizeOnLaunch.Checked;
            _cfg.Save();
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

            // VU Meter
            float pl = _asio.IsRunning ? h->PeakL : 0f;
            float pr = _asio.IsRunning ? h->PeakR : 0f;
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

            // Detect hook log message updates
            string curMsg = _ring.GetMessage();
            if (!string.IsNullOrEmpty(curMsg) && curMsg != _lastHookMsg) {
                _lastHookMsg = curMsg;
                AppendLog("[Hook] " + curMsg);
            }

            // Status badge
            if (_asio.IsRunning && streamActive != 0) {
                SetTextIfChanged(_lblBadge, "● ASIO 直通中");
                _lblBadge.ForeColor = ColGreen;
            } else if (_asio.IsRunning) {
                SetTextIfChanged(_lblBadge, _asio.TestToneEnabled ? "● 测试音输出" : "● ASIO 已就绪");
                _lblBadge.ForeColor = ColCyan;
            } else {
                SetTextIfChanged(_lblBadge, "● 待机中");
                _lblBadge.ForeColor = ColTextMuted;
            }

            // Telemetry Line 1: ASIO
            if (_asio.IsRunning) {
                double bufMs = _asio.BufferSize * 1000.0 / Math.Max(1, _asio.SampleRate);
                double outLatMs = _asio.OutputLatencyFrames * 1000.0 / Math.Max(1, _asio.SampleRate);
                SetTextIfChanged(_lblStatAsio, string.Format(
                    "ASIO: {0} | {1}Hz | 缓冲 {2} ({3:F2}ms) | 驱动延迟 {4:F2}ms | {5}",
                    _asio.DriverName, _asio.SampleRate, _asio.BufferSize, bufMs, outLatMs, AsioEngine.SampleTypeName(_asio.SampleType)));
            } else {
                SetTextIfChanged(_lblStatAsio, "ASIO 状态: 未启动 (选择驱动后点击启动，或直接点击下方启动游戏)");
            }

            // Telemetry Line 2: Game Hook
            string stateText;
            switch (hookState) {
                case RingConstants.StateHookInstalled: stateText = "已注入 IAT Hook，等待游戏初始化音频..."; break;
                case RingConstants.StateEnumerated: stateText = "FMOD 正在枚举音频设备..."; break;
                case RingConstants.StateInitialized: stateText = string.Format("FMOD 已初始化 ({0}Hz {1}ch)", gameSr, gameCh); break;
                case RingConstants.StatePlaying:
                    if (_asio.IsRunning && gameSr > 0 && gameSr != _asio.SampleRate) {
                        stateText = string.Format("正在播放 ({0}Hz→{1}Hz 自动重采样)", gameSr, _asio.SampleRate);
                    } else {
                        stateText = string.Format("正在播放 ({0}Hz {1}ch 1:1 直通)", gameSr, gameCh);
                    }
                    break;
                case RingConstants.StateStopped: stateText = "游戏音频流已停止"; break;
                case RingConstants.StateError: stateText = "Hook 错误 (0x" + h->LastErrorCode.ToString("X") + ")"; break;
                default: stateText = "等待 Muse Dash 启动..."; break;
            }
            string pidPart = (gamePid > 0) ? ("PID " + gamePid + " | ") : string.Empty;
            SetTextIfChanged(_lblStatGame, "游戏: " + pidPart + stateText);

            // Telemetry Line 3: Buffer & Total Latency
            int hostRate = Math.Max(1, h->SampleRate);
            double ringMs = buffered * 1000.0 / (gameSr > 0 ? gameSr : hostRate);
            double totalEstMs = (_asio.IsRunning ? (_asio.OutputLatencyFrames * 1000.0 / hostRate) : 0.0) + ringMs;
            SetTextIfChanged(_lblStatBuffer, string.Format(
                "缓冲: {0}/{1} ({2:F1}ms) | 预估总延迟 ~{3:F1}ms",
                buffered, Math.Max(activeWasapiBuf, h->VirtualWasapiBufferFrames), ringMs, totalEstMs));

            // Telemetry Line 4: Counters
            SetTextIfChanged(_lblStatCounters, string.Format(
                "FMOD:{0} ASIO:{1} 断音:{2} 溢出:{3}", prodCb, consCb, underruns, h->OverrunCount));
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
            base.OnFormClosing(e);
        }
    }
}
