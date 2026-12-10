using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MuseDashASIO {
    internal static class UiTheme {
        public static readonly Color BgWindow      = Color.FromArgb(18, 15, 34);    // #120F22
        public static readonly Color CardTop       = Color.FromArgb(29, 25, 56);    // #1D1938
        public static readonly Color CardBottom    = Color.FromArgb(24, 20, 47);    // #18142F
        public static readonly Color CardMid       = Color.FromArgb(26, 22, 51);    // #1A1633
        public static readonly Color CardBorder    = Color.FromArgb(54, 46, 96);    // #362E60
        public static readonly Color CardSheen     = Color.FromArgb(72, 118, 108, 190);
        public static readonly Color TileBg        = Color.FromArgb(17, 14, 34);    // #110E22
        public static readonly Color InputBg       = Color.FromArgb(16, 13, 32);    // #100D20
        public static readonly Color InputBorder   = Color.FromArgb(62, 54, 110);   // #3E366E

        public static readonly Color TextPrimary   = Color.FromArgb(244, 246, 255); // #F4F6FF
        public static readonly Color TextSecondary = Color.FromArgb(196, 194, 226); // #C4C2E2
        public static readonly Color TextMuted     = Color.FromArgb(148, 142, 186); // #948EBA
        public static readonly Color TextDim       = Color.FromArgb(106, 100, 146); // #6A6492

        public static readonly Color Pink          = Color.FromArgb(255, 46, 136);  // #FF2E88
        public static readonly Color PinkBright    = Color.FromArgb(255, 92, 166);  // #FF5CA6
        public static readonly Color PinkDeep      = Color.FromArgb(204, 24, 114);  // #CC1872
        public static readonly Color Cyan          = Color.FromArgb(0, 229, 255);   // #00E5FF
        public static readonly Color CyanSoft      = Color.FromArgb(56, 212, 236);  // #38D4EC
        public static readonly Color Yellow        = Color.FromArgb(255, 212, 59);  // #FFD43B
        public static readonly Color Green         = Color.FromArgb(56, 232, 165);  // #38E8A5
        public static readonly Color Warn          = Color.FromArgb(255, 186, 66);  // #FFBA42
        public static readonly Color BtnSecBg      = Color.FromArgb(39, 34, 74);    // #27224A
        public static readonly Color BtnSecHover   = Color.FromArgb(52, 45, 98);    // #342D62

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hwnd, string pszSubAppName, string pszSubIdList);

        public static void ApplyDarkScrollbar(IntPtr hwnd) {
            if (hwnd == IntPtr.Zero) return;
            try {
                SetWindowTheme(hwnd, "DarkMode_Explorer", null);
            } catch { }
        }

        public static void ApplyDarkTitleBar(IntPtr hwnd) {
            if (hwnd == IntPtr.Zero) return;
            try {
                int dark = 1;
                // Windows 11 & Win10 20H1+
                if (DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int)) != 0) {
                    // Older Win10 1903/1909 fallback
                    DwmSetWindowAttribute(hwnd, 19, ref dark, sizeof(int));
                }
                // Windows 11 exact caption color matching banner top (#131024 -> COLORREF 0x00241013)
                int captionColor = 0x00241013;
                DwmSetWindowAttribute(hwnd, 35, ref captionColor, sizeof(int));
                // Windows 11 caption text color (#F4F6FF -> COLORREF 0x00FFF6F4)
                int textColor = 0x00FFF6F4;
                DwmSetWindowAttribute(hwnd, 36, ref textColor, sizeof(int));
                // Windows 11 subtle violet window border (#362E60 -> COLORREF 0x00602E36)
                int borderColor = 0x00602E36;
                DwmSetWindowAttribute(hwnd, 34, ref borderColor, sizeof(int));
            } catch { }
        }

        public static Bitmap LoadEmbeddedBitmap(string resourceName) {
            try {
                Assembly asm = Assembly.GetExecutingAssembly();
                using (Stream s = asm.GetManifestResourceStream(resourceName)) {
                    if (s == null) return null;
                    using (Image img = Image.FromStream(s)) {
                        return new Bitmap(img);
                    }
                }
            } catch {
                return null;
            }
        }

        public static GraphicsPath CreateRoundedRect(RectangleF rect, float radius) {
            GraphicsPath path = new GraphicsPath();
            float maxR = Math.Min(rect.Width, rect.Height) * 0.5f;
            float r = Math.Max(0.5f, Math.Min(radius, maxR));
            float d = r * 2f;
            path.AddArc(rect.X, rect.Y, d, d, 180f, 90f);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270f, 90f);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0f, 90f);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90f, 90f);
            path.CloseFigure();
            return path;
        }

        public static GraphicsPath CreateSlantedAccent(float x, float y, float w, float h, float skew) {
            GraphicsPath path = new GraphicsPath();
            path.AddPolygon(new PointF[] {
                new PointF(x + skew, y),
                new PointF(x + skew + w, y),
                new PointF(x + w, y + h),
                new PointF(x, y + h)
            });
            return path;
        }
    }

    public sealed class HeroBannerPanel : Control {
        private readonly float _scale;
        private Bitmap _bannerBmp;
        private Bitmap _iconBmp;

        private string _statusText = "待机中";
        private Color _statusColor = UiTheme.TextMuted;
        private bool _statusActive;
        private string _quickInfoText = "准备就绪 · 点击启动游戏即自动连接 ASIO";
        private readonly float[] _bars = new float[28];
        private float _phase;
        private float _pulse;

        public HeroBannerPanel(float scale) {
            _scale = scale;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = UiTheme.BgWindow;
            _bannerBmp = UiTheme.LoadEmbeddedBitmap("MuseDashASIO.Assets.banner_hero.jpg");
            _iconBmp = UiTheme.LoadEmbeddedBitmap("MuseDashASIO.Assets.app_icon.png");
        }

        public void UpdateLiveState(string statusText, Color statusColor, bool isActive, string quickInfo, float peakL, float peakR) {
            _statusText = statusText ?? string.Empty;
            _statusColor = statusColor;
            _statusActive = isActive;
            _quickInfoText = quickInfo ?? string.Empty;

            _phase += isActive ? 0.24f : 0.08f;
            if (_phase > 6283f) _phase -= 6283f;
            _pulse = 0.55f + 0.45f * (float)Math.Sin(_phase * 1.15f);

            float energy = Math.Min(1f, Math.Max(peakL, peakR) * 1.15f);
            for (int i = 0; i < _bars.Length; i++) {
                float pos = i / (float)(_bars.Length - 1);
                float env = (float)Math.Sin(pos * Math.PI);
                float wave = 0.5f + 0.5f * (float)Math.Sin(_phase * 1.6f + i * 0.58f);
                float wave2 = 0.5f + 0.5f * (float)Math.Cos(_phase * 2.3f - i * 0.41f);
                float target;
                if (isActive && energy > 0.015f) {
                    float stereoMix = (i < _bars.Length / 2) ? peakL : peakR;
                    float localEnergy = Math.Min(1f, (stereoMix * 0.7f + energy * 0.55f));
                    target = (0.12f + 0.88f * localEnergy * (0.45f + 0.55f * wave * wave2)) * (0.45f + 0.55f * env);
                } else if (isActive) {
                    target = (0.18f + 0.24f * wave) * (0.45f + 0.55f * env);
                } else {
                    target = (0.16f + 0.24f * wave * (0.65f + 0.35f * wave2)) * (0.38f + 0.62f * env);
                }
                _bars[i] = (target > _bars[i]) ? (_bars[i] * 0.35f + target * 0.65f) : (_bars[i] * 0.80f + target * 0.20f);
            }
            Invalidate();
        }

        private float S(float v) { return v * _scale; }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            // 1. Background Hero Art
            if (_bannerBmp != null) {
                g.DrawImage(_bannerBmp, new Rectangle(0, 0, Width, Height));
            } else {
                using (LinearGradientBrush bg = new LinearGradientBrush(
                    new Point(0, 0), new Point(Width, Height),
                    Color.FromArgb(20, 16, 40), Color.FromArgb(30, 20, 56))) {
                    g.FillRectangle(bg, 0, 0, Width, Height);
                }
            }

            // 2. App Icon with rounded-square neon aura halo
            float iconX = S(20f);
            float iconY = S(22f);
            float iconSz = S(56f);
            if (_iconBmp != null) {
                RectangleF haloRect = new RectangleF(iconX - S(3.5f), iconY - S(3.5f), iconSz + S(7f), iconSz + S(7f));
                using (GraphicsPath hp = UiTheme.CreateRoundedRect(haloRect, S(15f)))
                using (LinearGradientBrush hb = new LinearGradientBrush(
                    haloRect, Color.FromArgb(65, UiTheme.Cyan), Color.FromArgb(65, UiTheme.Pink), 45f)) {
                    g.FillPath(hb, hp);
                }
                g.DrawImage(_iconBmp, iconX, iconY, iconSz, iconSz);
            }

            // 3. Brand Title: "MUSE DASH" + "ASIO" + Pill Tag
            float textX = S(88f);
            using (Font fBrand = new Font("Segoe UI", 19.5f, FontStyle.Bold))
            using (Font fTag = new Font("Segoe UI", 7.5f, FontStyle.Bold))
            using (Font fSub = new Font("Microsoft YaHei UI", 8.8f, FontStyle.Regular)) {
                string part1 = "MUSE DASH";
                string part2 = "ASIO";
                SizeF sz1 = g.MeasureString(part1, fBrand, 1000, StringFormat.GenericTypographic);
                SizeF sz2 = g.MeasureString(part2, fBrand, 1000, StringFormat.GenericTypographic);

                // Subtle drop shadow for razor-sharp contrast over hero stage
                using (SolidBrush sh = new SolidBrush(Color.FromArgb(145, 8, 6, 18)))
                using (SolidBrush bWhite = new SolidBrush(UiTheme.TextPrimary)) {
                    g.DrawString(part1, fBrand, sh, textX + S(1.5f), S(21.5f), StringFormat.GenericTypographic);
                    g.DrawString(part1, fBrand, bWhite, textX, S(20f), StringFormat.GenericTypographic);
                }

                float x2 = textX + sz1.Width + S(8f);
                RectangleF gradRect = new RectangleF(x2, S(20f), Math.Max(S(60f), sz2.Width + S(4f)), sz2.Height);
                using (SolidBrush sh = new SolidBrush(Color.FromArgb(145, 8, 6, 18)))
                using (LinearGradientBrush bAsio = new LinearGradientBrush(gradRect, Color.FromArgb(0, 240, 255), Color.FromArgb(120, 248, 255), 25f)) {
                    ColorBlend cb = new ColorBlend();
                    cb.Positions = new float[] { 0f, 0.55f, 1f };
                    cb.Colors = new Color[] {
                        Color.FromArgb(0, 234, 255),
                        Color.FromArgb(122, 244, 255),
                        Color.FromArgb(255, 118, 188)
                    };
                    bAsio.InterpolationColors = cb;
                    g.DrawString(part2, fBrand, sh, x2 + S(1.5f), S(21.5f), StringFormat.GenericTypographic);
                    g.DrawString(part2, fBrand, bAsio, x2, S(20f), StringFormat.GenericTypographic);
                }

                // Slanted Muse Dash tag badge next to ASIO
                float tagX = x2 + sz2.Width + S(12f);
                float tagY = S(27.5f);
                float tagW = S(96f);
                float tagH = S(18f);
                using (GraphicsPath tp = UiTheme.CreateSlantedAccent(tagX, tagY, tagW, tagH, S(5f)))
                using (LinearGradientBrush tb = new LinearGradientBrush(
                    new RectangleF(tagX, tagY, tagW + S(5f), tagH),
                    Color.FromArgb(215, UiTheme.Pink), Color.FromArgb(200, 148, 42, 232), 0f))
                using (SolidBrush tw = new SolidBrush(Color.White)) {
                    g.FillPath(tb, tp);
                    using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center }) {
                        g.DrawString("DIRECT BRIDGE", fTag, tw, new RectangleF(tagX + S(2f), tagY, tagW, tagH), sf);
                    }
                }

                // Subtitle
                using (SolidBrush subBrush = new SolidBrush(UiTheme.TextSecondary)) {
                    g.DrawString("Unity FMOD WASAPI → 原生 64 位 ASIO 零修改低延迟直通", fSub, subBrush, textX + S(1f), S(56f));
                }
            }

            // 4. Status Pill + Quick Info Pill
            float pillY = S(98f);
            float pillH = S(28f);
            float statusW = S(132f);
            RectangleF statusRect = new RectangleF(S(20f), pillY, statusW, pillH);
            using (GraphicsPath sp = UiTheme.CreateRoundedRect(statusRect, S(14f)))
            using (SolidBrush sBg = new SolidBrush(Color.FromArgb(215, 18, 15, 36)))
            using (Pen sPen = new Pen(Color.FromArgb(_statusActive ? 185 : 95, _statusColor), S(1.2f))) {
                g.FillPath(sBg, sp);
                g.DrawPath(sPen, sp);
            }

            // Pulsing live dot
            float dotSz = S(8f);
            float dotX = S(32f);
            float dotY = pillY + (pillH - dotSz) * 0.5f;
            if (_statusActive) {
                int haloAlpha = (int)(35 + 85 * _pulse);
                float haloEx = S(3.5f) * _pulse;
                using (SolidBrush hb = new SolidBrush(Color.FromArgb(haloAlpha, _statusColor))) {
                    g.FillEllipse(hb, dotX - haloEx, dotY - haloEx, dotSz + haloEx * 2f, dotSz + haloEx * 2f);
                }
            }
            using (SolidBrush db = new SolidBrush(_statusColor)) {
                g.FillEllipse(db, dotX, dotY, dotSz, dotSz);
            }
            using (Font fSt = new Font("Microsoft YaHei UI", 8.8f, FontStyle.Bold))
            using (SolidBrush sb = new SolidBrush(_statusActive ? _statusColor : UiTheme.TextSecondary)) {
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center }) {
                    g.DrawString(_statusText, fSt, sb, new RectangleF(S(46f), pillY, statusW - S(30f), pillH), sf);
                }
            }

            // Quick info pill
            float qX = S(160f);
            float qW = S(296f);
            RectangleF qRect = new RectangleF(qX, pillY, qW, pillH);
            using (GraphicsPath qp = UiTheme.CreateRoundedRect(qRect, S(14f)))
            using (SolidBrush qBg = new SolidBrush(Color.FromArgb(190, 18, 15, 36)))
            using (Pen qPen = new Pen(Color.FromArgb(95, 96, 86, 160), S(1f))) {
                g.FillPath(qBg, qp);
                g.DrawPath(qPen, qp);
            }
            using (Font fQ = new Font("Microsoft YaHei UI", 8.2f, FontStyle.Regular))
            using (SolidBrush qb = new SolidBrush(UiTheme.TextSecondary)) {
                using (StringFormat sf = new StringFormat {
                        Alignment = StringAlignment.Near,
                        LineAlignment = StringAlignment.Center,
                        Trimming = StringTrimming.EllipsisCharacter,
                        FormatFlags = StringFormatFlags.NoWrap
                }) {
                    g.DrawString(_quickInfoText, fQ, qb, new RectangleF(qX + S(12f), pillY, qW - S(20f), pillH), sf);
                }
            }

            // 5. Audio-Reactive Bottom Equalizer Strip (left/center stage)
            float eqX = S(22f);
            float eqBottom = Height - S(12f);
            float eqMaxH = S(28f);
            float barW = S(7.5f);
            float barGap = S(5.2f);
            for (int i = 0; i < _bars.Length; i++) {
                float bh = Math.Max(S(3.5f), _bars[i] * eqMaxH);
                float bx = eqX + i * (barW + barGap);
                float by = eqBottom - bh;
                float ratio = i / (float)(_bars.Length - 1);
                Color c = Blend3(UiTheme.Cyan, UiTheme.Pink, UiTheme.Yellow, ratio);
                int alpha = _statusActive ? 225 : 155;
                RectangleF br = new RectangleF(bx, by, barW, bh);
                using (GraphicsPath bp = UiTheme.CreateRoundedRect(br, S(2.5f)))
                using (SolidBrush bb = new SolidBrush(Color.FromArgb(alpha, c))) {
                    g.FillPath(bb, bp);
                }
                // Crisp bright cap on top of each eq bar
                using (SolidBrush cap = new SolidBrush(Color.FromArgb(_statusActive ? 230 : 140, 255, 255, 255))) {
                    g.FillRectangle(cap, bx + S(1f), by, barW - S(2f), S(1.6f));
                }
            }

            // 6. Bottom Neon Accent Divider Hairline
            RectangleF lineRect = new RectangleF(0, Height - S(2.2f), Width, S(2.2f));
            using (LinearGradientBrush lb = new LinearGradientBrush(
                new PointF(0, 0), new PointF(Width, 0), UiTheme.Cyan, UiTheme.Pink)) {
                ColorBlend cb = new ColorBlend();
                cb.Positions = new float[] { 0f, 0.48f, 0.82f, 1f };
                cb.Colors = new Color[] {
                    Color.FromArgb(200, UiTheme.Cyan),
                    Color.FromArgb(230, UiTheme.Pink),
                    Color.FromArgb(210, UiTheme.Yellow),
                    Color.FromArgb(80, UiTheme.Cyan)
                };
                lb.InterpolationColors = cb;
                g.FillRectangle(lb, lineRect);
            }
        }

        private static Color Blend3(Color a, Color b, Color c, float t) {
            if (t < 0.6f) {
                float u = t / 0.6f;
                return LerpColor(a, b, u);
            }
            return LerpColor(b, c, (t - 0.6f) / 0.4f);
        }

        private static Color LerpColor(Color a, Color b, float t) {
            t = Math.Max(0f, Math.Min(1f, t));
            return Color.FromArgb(
                (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t),
                (int)(a.B + (b.B - a.B) * t));
        }

        protected override void Dispose(bool disposing) {
            if (disposing) {
                if (_bannerBmp != null) { _bannerBmp.Dispose(); _bannerBmp = null; }
                if (_iconBmp != null) { _iconBmp.Dispose(); _iconBmp = null; }
            }
            base.Dispose(disposing);
        }
    }

    public sealed class GlassCard : Panel {
        private readonly float _scale;
        public string TitleText;
        public string TagText;
        public Color AccentColor;

        public GlassCard(string title, string tag, Color accent, float scale) {
            TitleText = title;
            TagText = tag;
            AccentColor = accent;
            _scale = scale;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = UiTheme.CardMid;
        }

        private float S(float v) { return v * _scale; }

        protected override void OnPaintBackground(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(UiTheme.BgWindow);

            RectangleF rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            float rad = S(11f);
            using (GraphicsPath path = UiTheme.CreateRoundedRect(rect, rad)) {
                using (LinearGradientBrush bg = new LinearGradientBrush(
                    new PointF(0, 0), new PointF(0, Height),
                    UiTheme.CardTop, UiTheme.CardBottom)) {
                    g.FillPath(bg, path);
                }

                // Subtle top specular inner glow line
                using (Pen sheen = new Pen(UiTheme.CardSheen, S(1f))) {
                    g.DrawLine(sheen, S(14f), S(1.5f), Width - S(14f), S(1.5f));
                }

                using (Pen border = new Pen(UiTheme.CardBorder, S(1f))) {
                    g.DrawPath(border, path);
                }
            }

            // Muse Dash slanted neon accent stripe
            using (GraphicsPath accentBar = UiTheme.CreateSlantedAccent(S(12f), S(10f), S(4.5f), S(14f), S(3f)))
            using (SolidBrush ab = new SolidBrush(AccentColor)) {
                g.FillPath(ab, accentBar);
            }

            // Card Title
            using (Font fTitle = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold))
            using (SolidBrush tb = new SolidBrush(UiTheme.TextPrimary)) {
                g.DrawString(TitleText, fTitle, tb, S(23f), S(8.5f));
            }

            // Right subtle tag
            if (!string.IsNullOrEmpty(TagText)) {
                using (Font fTag = new Font("Segoe UI", 7.2f, FontStyle.Bold))
                using (SolidBrush tagBrush = new SolidBrush(Color.FromArgb(145, AccentColor))) {
                    using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Near }) {
                        g.DrawString(TagText, fTag, tagBrush, new RectangleF(S(140f), S(11f), Width - S(154f), S(16f)), sf);
                    }
                }
            }

            // Subtle header underline
            using (Pen sep = new Pen(Color.FromArgb(42, 130, 120, 210), S(1f))) {
                g.DrawLine(sep, S(12f), S(31f), Width - S(12f), S(31f));
            }
        }
    }

    public enum NeonButtonStyle {
        Secondary,
        AccentCyan,
        AccentWarn,
        AccentPinkOutline,
        PrimaryHero
    }

    public sealed class NeonButton : Control {
        private readonly float _scale;
        private NeonButtonStyle _style = NeonButtonStyle.Secondary;
        private bool _hovered;
        private bool _pressed;

        public NeonButtonStyle ButtonStyle {
            get { return _style; }
            set {
                if (_style != value) {
                    _style = value;
                    Invalidate();
                }
            }
        }

        public NeonButton(float scale) {
            _scale = scale;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.Selectable, true);
            Cursor = Cursors.Hand;
            Font = new Font("Microsoft YaHei UI", 8.8f, FontStyle.Bold);
            BackColor = UiTheme.CardBottom;
            ForeColor = UiTheme.TextPrimary;
        }

        private float S(float v) { return v * _scale; }

        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) {
            if (e.Button == MouseButtons.Left) { _pressed = true; Focus(); Invalidate(); }
            base.OnMouseDown(e);
        }
        protected override void OnMouseUp(MouseEventArgs e) {
            if (_pressed) { _pressed = false; Invalidate(); }
            base.OnMouseUp(e);
        }
        protected override bool IsInputKey(Keys keyData) {
            return (keyData & Keys.KeyCode) == Keys.Enter || base.IsInputKey(keyData);
        }

        protected override void OnKeyUp(KeyEventArgs e) {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) {
                OnClick(EventArgs.Empty);
                e.Handled = true;
            }
            base.OnKeyUp(e);
        }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Color parentBg = (Parent != null) ? Parent.BackColor : UiTheme.CardBottom;
            g.Clear(parentBg);

            float inset = _pressed ? S(1.2f) : S(0.6f);
            RectangleF rect = new RectangleF(inset, inset, Width - inset * 2f - 1f, Height - inset * 2f - 1f);
            float radius = (_style == NeonButtonStyle.PrimaryHero) ? S(10f) : S(7f);

            using (GraphicsPath path = UiTheme.CreateRoundedRect(rect, radius)) {
                if (!Enabled) {
                    using (SolidBrush db = new SolidBrush(Color.FromArgb(40, 36, 66)))
                    using (Pen dp = new Pen(Color.FromArgb(65, 58, 100), S(1f))) {
                        g.FillPath(db, path);
                        g.DrawPath(dp, path);
                    }
                    DrawLabel(g, rect, UiTheme.TextDim, false);
                    return;
                }

                if (_style == NeonButtonStyle.PrimaryHero) {
                    Color c1 = _hovered ? Color.FromArgb(255, 76, 158) : UiTheme.Pink;
                    Color c2 = _hovered ? Color.FromArgb(228, 38, 146) : UiTheme.PinkDeep;
                    if (_pressed) { c1 = Color.FromArgb(220, 32, 118); c2 = Color.FromArgb(172, 18, 98); }

                    using (LinearGradientBrush lgb = new LinearGradientBrush(rect, c1, c2, 12f)) {
                        g.FillPath(lgb, path);
                    }

                    // Subtle glossy upper sheen & Muse Dash diagonal speed stripes
                    g.SetClip(path);
                    using (SolidBrush sheen = new SolidBrush(Color.FromArgb(_hovered ? 42 : 28, 255, 255, 255))) {
                        g.FillRectangle(sheen, rect.X, rect.Y, rect.Width, rect.Height * 0.44f);
                    }
                    using (GraphicsPath stripe1 = UiTheme.CreateSlantedAccent(rect.Right - S(58f), rect.Y - S(2f), S(14f), rect.Height + S(4f), S(16f)))
                    using (GraphicsPath stripe2 = UiTheme.CreateSlantedAccent(rect.Right - S(34f), rect.Y - S(2f), S(7f), rect.Height + S(4f), S(16f)))
                    using (SolidBrush sb = new SolidBrush(Color.FromArgb(30, 255, 255, 255))) {
                        g.FillPath(sb, stripe1);
                        g.FillPath(sb, stripe2);
                    }
                    g.ResetClip();

                    using (Pen bp = new Pen(Color.FromArgb(_hovered ? 220 : 140, 255, 165, 212), S(1.2f))) {
                        g.DrawPath(bp, path);
                    }
                    DrawLabel(g, rect, Color.White, true);
                } else {
                    Color fill;
                    Color border;
                    Color txt;
                    switch (_style) {
                        case NeonButtonStyle.AccentCyan:
                            fill = _pressed ? Color.FromArgb(24, 62, 86) : (_hovered ? Color.FromArgb(24, 72, 98) : Color.FromArgb(20, 52, 74));
                            border = _hovered ? UiTheme.Cyan : Color.FromArgb(165, UiTheme.Cyan);
                            txt = UiTheme.Cyan;
                            break;
                        case NeonButtonStyle.AccentWarn:
                            fill = _pressed ? Color.FromArgb(72, 52, 24) : (_hovered ? Color.FromArgb(84, 60, 26) : Color.FromArgb(62, 44, 24));
                            border = _hovered ? UiTheme.Yellow : Color.FromArgb(180, UiTheme.Warn);
                            txt = UiTheme.Yellow;
                            break;
                        case NeonButtonStyle.AccentPinkOutline:
                            fill = _pressed ? Color.FromArgb(76, 24, 58) : (_hovered ? Color.FromArgb(92, 28, 68) : Color.FromArgb(68, 22, 54));
                            border = _hovered ? UiTheme.PinkBright : UiTheme.Pink;
                            txt = UiTheme.PinkBright;
                            break;
                        default:
                            fill = _pressed ? Color.FromArgb(32, 27, 60) : (_hovered ? UiTheme.BtnSecHover : UiTheme.BtnSecBg);
                            border = _hovered ? Color.FromArgb(145, UiTheme.Cyan) : Color.FromArgb(78, 68, 134);
                            txt = UiTheme.TextPrimary;
                            break;
                    }

                    using (SolidBrush fb = new SolidBrush(fill))
                    using (Pen bp = new Pen(border, S(1.1f))) {
                        g.FillPath(fb, path);
                        g.DrawPath(bp, path);
                    }
                    DrawLabel(g, rect, txt, false);
                }
            }
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -3, -3));
        }

        private void DrawLabel(Graphics g, RectangleF rect, Color color, bool shadow) {
            using (StringFormat sf = new StringFormat {
                    Alignment = StringAlignment.Center,
                    LineAlignment = StringAlignment.Center,
                    Trimming = StringTrimming.EllipsisCharacter,
                    FormatFlags = StringFormatFlags.NoWrap
            }) {
                if (shadow) {
                    RectangleF shRect = new RectangleF(rect.X, rect.Y + S(1.2f), rect.Width, rect.Height);
                    using (SolidBrush sb = new SolidBrush(Color.FromArgb(110, 40, 4, 30))) {
                        g.DrawString(Text, Font, sb, shRect, sf);
                    }
                }
                using (SolidBrush tb = new SolidBrush(color)) {
                    g.DrawString(Text, Font, tb, rect, sf);
                }
            }
        }
    }

    public sealed class NeonComboBox : ComboBox {
        private const int WM_PAINT = 0x000F;
        private readonly float _scale;
        private bool _hovered;

        public NeonComboBox(float scale) {
            _scale = scale;
            DropDownStyle = ComboBoxStyle.DropDownList;
            DrawMode = DrawMode.OwnerDrawFixed;
            FlatStyle = FlatStyle.Flat;
            BackColor = UiTheme.InputBg;
            ForeColor = UiTheme.TextPrimary;
            ItemHeight = (int)Math.Round(22f * scale);
        }

        protected override void OnHandleCreated(EventArgs e) {
            base.OnHandleCreated(e);
            UiTheme.ApplyDarkScrollbar(Handle);
        }

        private float S(float v) { return v * _scale; }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnDrawItem(DrawItemEventArgs e) {
            if (e.Index < 0) return;
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
            Color bg = selected ? Color.FromArgb(58, 34, 96) : Color.FromArgb(20, 17, 40);
            using (SolidBrush bb = new SolidBrush(bg)) {
                g.FillRectangle(bb, e.Bounds);
            }
            if (selected) {
                using (SolidBrush ab = new SolidBrush(UiTheme.Cyan)) {
                    g.FillRectangle(ab, e.Bounds.X, e.Bounds.Y + 2, S(3f), e.Bounds.Height - 4);
                }
            }
            string txt = GetItemText(Items[e.Index]);
            using (SolidBrush tb = new SolidBrush(selected ? Color.White : UiTheme.TextPrimary)) {
                using (StringFormat sf = new StringFormat {
                        Alignment = StringAlignment.Near,
                        LineAlignment = StringAlignment.Center,
                        Trimming = StringTrimming.EllipsisCharacter,
                        FormatFlags = StringFormatFlags.NoWrap
                }) {
                    RectangleF tr = new RectangleF(e.Bounds.X + S(8f), e.Bounds.Y, e.Bounds.Width - S(12f), e.Bounds.Height);
                    g.DrawString(txt, Font, tb, tr, sf);
                }
            }
        }

        protected override void WndProc(ref Message m) {
            base.WndProc(ref m);
            if (m.Msg == WM_PAINT) {
                using (Graphics g = Graphics.FromHwnd(Handle)) {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

                    Color parentBg = (Parent != null) ? Parent.BackColor : UiTheme.CardBottom;
                    g.Clear(parentBg);

                    RectangleF rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
                    using (GraphicsPath path = UiTheme.CreateRoundedRect(rect, S(6f)))
                    using (SolidBrush bg = new SolidBrush(UiTheme.InputBg))
                    using (Pen border = new Pen((Focused || _hovered || DroppedDown) ? UiTheme.Cyan : UiTheme.InputBorder, S(1.1f))) {
                        g.FillPath(bg, path);
                        g.DrawPath(border, path);
                    }

                    string text = (SelectedItem != null) ? GetItemText(SelectedItem) : string.Empty;
                    RectangleF textRect = new RectangleF(S(9f), 0, Math.Max(S(10f), Width - S(30f)), Height);
                    using (SolidBrush tb = new SolidBrush(Enabled ? UiTheme.TextPrimary : UiTheme.TextDim)) {
                        using (StringFormat sf = new StringFormat {
                                Alignment = StringAlignment.Near,
                                LineAlignment = StringAlignment.Center,
                                Trimming = StringTrimming.EllipsisCharacter,
                                FormatFlags = StringFormatFlags.NoWrap
                        }) {
                            g.DrawString(text, Font, tb, textRect, sf);
                        }
                    }

                    // Sleek vector chevron arrow
                    float cx = Width - S(14f);
                    float cy = Height * 0.5f;
                    float aw = S(4.2f);
                    float ah = S(2.6f);
                    using (Pen ap = new Pen((_hovered || DroppedDown) ? UiTheme.PinkBright : UiTheme.CyanSoft, S(1.7f))) {
                        ap.StartCap = LineCap.Round;
                        ap.EndCap = LineCap.Round;
                        ap.LineJoin = LineJoin.Round;
                        g.DrawLines(ap, new PointF[] {
                            new PointF(cx - aw, cy - ah),
                            new PointF(cx, cy + ah),
                            new PointF(cx + aw, cy - ah)
                        });
                    }
                }
            }
        }
    }

    public sealed class LatencySegmentControl : Control {
        private readonly float _scale;
        private readonly string[] _labels = new string[] { "极低 Ultra-Low", "推荐 Low", "稳定 Safe" };
        private readonly Color[] _accents = new Color[] { UiTheme.Pink, UiTheme.Cyan, UiTheme.Green };
        private int _selectedIndex = 1;
        private int _hoverIndex = -1;

        public event EventHandler SelectedIndexChanged;

        public int SelectedIndex {
            get { return _selectedIndex; }
            set {
                int clamped = Math.Max(0, Math.Min(_labels.Length - 1, value));
                if (_selectedIndex != clamped) {
                    _selectedIndex = clamped;
                    Invalidate();
                    if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
                }
            }
        }

        public LatencySegmentControl(float scale) {
            _scale = scale;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            Font = new Font("Microsoft YaHei UI", 8.4f, FontStyle.Bold);
            BackColor = UiTheme.CardBottom;
            GotFocus += delegate { Invalidate(); };
            LostFocus += delegate { Invalidate(); };
        }

        private float S(float v) { return v * _scale; }

        private int HitIndex(int x) {
            int segW = Math.Max(1, Width / _labels.Length);
            return Math.Max(0, Math.Min(_labels.Length - 1, x / segW));
        }

        protected override void OnMouseMove(MouseEventArgs e) {
            int idx = HitIndex(e.X);
            if (idx != _hoverIndex) { _hoverIndex = idx; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) {
            if (_hoverIndex != -1) { _hoverIndex = -1; Invalidate(); }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e) {
            if (e.Button == MouseButtons.Left) {
                Focus();
                SelectedIndex = HitIndex(e.X);
            }
            base.OnMouseDown(e);
        }

        protected override bool IsInputKey(Keys keyData) {
            Keys key = keyData & Keys.KeyCode;
            return key == Keys.Left || key == Keys.Right || base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e) {
            if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Right) {
                SelectedIndex += e.KeyCode == Keys.Left ? -1 : 1;
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Parent != null ? Parent.BackColor : UiTheme.CardBottom);

            RectangleF outer = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (GraphicsPath op = UiTheme.CreateRoundedRect(outer, S(7f)))
            using (SolidBrush bg = new SolidBrush(UiTheme.InputBg))
            using (Pen bp = new Pen(Focused && ShowFocusCues ? UiTheme.Cyan : UiTheme.InputBorder, S(1f))) {
                g.FillPath(bg, op);
                g.DrawPath(bp, op);
            }

            float pad = S(2.5f);
            float segW = (Width - pad * 2f) / _labels.Length;
            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center }) {

                for (int i = 0; i < _labels.Length; i++) {
                    RectangleF sr = new RectangleF(pad + i * segW + S(1f), pad, segW - S(2f), Height - pad * 2f - 0.5f);
                    bool active = (i == _selectedIndex);
                    bool hover = (i == _hoverIndex);
                    Color accent = _accents[i];

                    if (active) {
                        using (GraphicsPath sp = UiTheme.CreateRoundedRect(sr, S(5.5f)))
                        using (SolidBrush fill = new SolidBrush(Color.FromArgb(44, accent)))
                        using (Pen pen = new Pen(accent, S(1.2f))) {
                            g.FillPath(fill, sp);
                            g.DrawPath(pen, sp);
                        }
                    } else if (hover) {
                        using (GraphicsPath sp = UiTheme.CreateRoundedRect(sr, S(5.5f)))
                        using (SolidBrush fill = new SolidBrush(Color.FromArgb(30, 140, 130, 210))) {
                            g.FillPath(fill, sp);
                        }
                    }

                    Color txtColor = active ? accent : (hover ? UiTheme.TextPrimary : UiTheme.TextMuted);
                    using (SolidBrush tb = new SolidBrush(txtColor)) {
                        g.DrawString(_labels[i], Font, tb, sr, sf);
                    }
                }
            }
        }
    }

    public sealed class NeonToggleSwitch : Control {
        private readonly float _scale;
        private bool _checked;
        private bool _hovered;
        public Color ActiveColor = UiTheme.Cyan;

        public event EventHandler CheckedChanged;

        public bool Checked {
            get { return _checked; }
            set {
                if (_checked != value) {
                    _checked = value;
                    Invalidate();
                    if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
                }
            }
        }

        public NeonToggleSwitch(float scale) {
            _scale = scale;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            Font = new Font("Microsoft YaHei UI", 8.6f, FontStyle.Regular);
            BackColor = UiTheme.CardBottom;
            ForeColor = UiTheme.TextPrimary;
            GotFocus += delegate { Invalidate(); };
            LostFocus += delegate { Invalidate(); };
        }

        private float S(float v) { return v * _scale; }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) {
            if (e.Button == MouseButtons.Left) {
                Focus();
                Checked = !Checked;
            }
            base.OnMouseDown(e);
        }

        protected override void OnKeyUp(KeyEventArgs e) {
            if (e.KeyCode == Keys.Space) {
                Checked = !Checked;
                e.Handled = true;
            }
            base.OnKeyUp(e);
        }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Parent != null ? Parent.BackColor : UiTheme.CardBottom);

            float trackW = S(32f);
            float trackH = S(17f);
            float trackY = (Height - trackH) * 0.5f;
            RectangleF tr = new RectangleF(S(1f), trackY, trackW, trackH);

            using (GraphicsPath tp = UiTheme.CreateRoundedRect(tr, trackH * 0.5f)) {
                Color trackFill = _checked ? Color.FromArgb(62, ActiveColor) : Color.FromArgb(26, 22, 50);
                Color trackBorder = _checked ? ActiveColor : (_hovered ? UiTheme.TextMuted : UiTheme.InputBorder);
                using (SolidBrush tb = new SolidBrush(trackFill))
                using (Pen tpPen = new Pen(trackBorder, S(1.2f))) {
                    g.FillPath(tb, tp);
                    g.DrawPath(tpPen, tp);
                }
            }

            float knobSz = trackH - S(5f);
            float knobX = _checked ? (tr.Right - knobSz - S(2.5f)) : (tr.X + S(2.5f));
            float knobY = trackY + S(2.5f);
            using (SolidBrush kb = new SolidBrush(_checked ? ActiveColor : UiTheme.TextMuted)) {
                g.FillEllipse(kb, knobX, knobY, knobSz, knobSz);
            }

            using (SolidBrush txtB = new SolidBrush(_checked ? UiTheme.TextPrimary : (_hovered ? UiTheme.TextSecondary : UiTheme.TextMuted))) {
                using (StringFormat sf = new StringFormat {
                        Alignment = StringAlignment.Near,
                        LineAlignment = StringAlignment.Center,
                        Trimming = StringTrimming.EllipsisCharacter,
                        FormatFlags = StringFormatFlags.NoWrap
                }) {
                    RectangleF lr = new RectangleF(trackW + S(8f), 0, Math.Max(S(10f), Width - trackW - S(8f)), Height);
                    g.DrawString(Text, Font, txtB, lr, sf);
                }
            }
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -2, -2));
        }
    }

    public sealed class NeonVolumeSlider : Control {
        private readonly float _scale;
        private int _minimum = 0;
        private int _maximum = 100;
        private int _value = 100;
        private bool _dragging;
        private bool _hovered;

        public event EventHandler ValueChanged;

        public int Minimum { get { return _minimum; } set { _minimum = value; Invalidate(); } }
        public int Maximum { get { return _maximum; } set { _maximum = value; Invalidate(); } }
        public int Value {
            get { return _value; }
            set {
                int v = Math.Max(_minimum, Math.Min(_maximum, value));
                if (_value != v) {
                    _value = v;
                    Invalidate();
                    if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
                }
            }
        }

        public NeonVolumeSlider(float scale) {
            _scale = scale;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            BackColor = UiTheme.CardBottom;
            GotFocus += delegate { Invalidate(); };
            LostFocus += delegate { Invalidate(); };
        }

        private float S(float v) { return v * _scale; }

        private void UpdateFromMouse(int mx) {
            float pad = S(9f);
            float trackW = Math.Max(1f, Width - pad * 2f);
            float t = (mx - pad) / trackW;
            t = Math.Max(0f, Math.Min(1f, t));
            Value = _minimum + (int)Math.Round(t * (_maximum - _minimum));
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) {
            if (e.Button == MouseButtons.Left) {
                Focus();
                _dragging = true;
                Capture = true;
                UpdateFromMouse(e.X);
            }
            base.OnMouseDown(e);
        }
        protected override void OnMouseMove(MouseEventArgs e) {
            if (_dragging) UpdateFromMouse(e.X);
            base.OnMouseMove(e);
        }
        protected override void OnMouseUp(MouseEventArgs e) {
            if (e.Button == MouseButtons.Left && _dragging) {
                Capture = false;
            }
            base.OnMouseUp(e);
        }
        protected override void OnMouseCaptureChanged(EventArgs e) {
            if (_dragging && !Capture) {
                _dragging = false;
                Invalidate();
            }
            base.OnMouseCaptureChanged(e);
        }

        protected override bool IsInputKey(Keys keyData) {
            switch (keyData & Keys.KeyCode) {
                case Keys.Left:
                case Keys.Right:
                case Keys.Up:
                case Keys.Down:
                case Keys.Home:
                case Keys.End:
                case Keys.PageUp:
                case Keys.PageDown:
                    return true;
                default:
                    return base.IsInputKey(keyData);
            }
        }

        protected override void OnKeyDown(KeyEventArgs e) {
            switch (e.KeyCode) {
                case Keys.Left:
                case Keys.Down: Value--; break;
                case Keys.Right:
                case Keys.Up: Value++; break;
                case Keys.Home: Value = _minimum; break;
                case Keys.End: Value = _maximum; break;
                case Keys.PageUp: Value += 5; break;
                case Keys.PageDown: Value -= 5; break;
                default: base.OnKeyDown(e); return;
            }
            e.Handled = true;
            base.OnKeyDown(e);
        }
        protected override void OnMouseWheel(MouseEventArgs e) {
            int delta = (e.Delta > 0) ? 5 : -5;
            Value = _value + delta;
            base.OnMouseWheel(e);
        }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : UiTheme.CardBottom);

            float pad = S(9f);
            float trackH = S(6.5f);
            float trackY = (Height - trackH) * 0.5f;
            float trackW = Math.Max(S(10f), Width - pad * 2f);
            RectangleF trackRect = new RectangleF(pad, trackY, trackW, trackH);

            using (GraphicsPath tp = UiTheme.CreateRoundedRect(trackRect, trackH * 0.5f))
            using (SolidBrush bg = new SolidBrush(UiTheme.InputBg))
            using (Pen bp = new Pen(Focused && ShowFocusCues ? UiTheme.Cyan : UiTheme.InputBorder, S(0.8f))) {
                g.FillPath(bg, tp);
                g.DrawPath(bp, tp);
            }

            float norm = (_maximum > _minimum) ? (float)(_value - _minimum) / (_maximum - _minimum) : 0f;
            float fillW = Math.Max(0f, trackW * norm);
            if (fillW > 1f) {
                RectangleF fillRect = new RectangleF(pad, trackY, fillW, trackH);
                using (GraphicsPath fp = UiTheme.CreateRoundedRect(fillRect, trackH * 0.5f))
                using (LinearGradientBrush grad = new LinearGradientBrush(trackRect, UiTheme.Cyan, UiTheme.Pink, 0f)) {
                    g.FillPath(grad, fp);
                }
            }

            float knobX = pad + fillW;
            float knobY = Height * 0.5f;
            float knobR = S(_dragging ? 7.2f : (_hovered ? 6.8f : 6.0f));

            if (_hovered || _dragging) {
                float haloR = knobR + S(3.5f);
                using (SolidBrush hb = new SolidBrush(Color.FromArgb(65, UiTheme.Pink))) {
                    g.FillEllipse(hb, knobX - haloR, knobY - haloR, haloR * 2f, haloR * 2f);
                }
            }
            using (SolidBrush outerB = new SolidBrush(Color.White))
            using (Pen rimPen = new Pen(UiTheme.Pink, S(2f))) {
                g.FillEllipse(outerB, knobX - knobR, knobY - knobR, knobR * 2f, knobR * 2f);
                g.DrawEllipse(rimPen, knobX - knobR, knobY - knobR, knobR * 2f, knobR * 2f);
            }
        }
    }

    public sealed class SpinningVinylDeck : Control {
        private readonly float _scale;
        private Bitmap _vinylBmp;
        private float _angle;
        private float _velocity;
        private float _energy;

        public SpinningVinylDeck(float scale) {
            _scale = scale;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = UiTheme.CardTop;
            _vinylBmp = UiTheme.LoadEmbeddedBitmap("MuseDashASIO.Assets.vinyl_disc.png");
        }

        private float S(float v) { return v * _scale; }

        public void TickVisual(bool asioRunning, bool streaming, bool testTone, float peakL, float peakR) {
            float targetVel;
            if (asioRunning && (streaming || testTone)) {
                targetVel = 4.6f; // lively rhythm-deck spin
            } else if (asioRunning) {
                targetVel = 0.65f; // gentle standby spin
            } else {
                targetVel = 0f;
            }

            _velocity = _velocity * 0.88f + targetVel * 0.12f;
            if (Math.Abs(_velocity) < 0.02f && targetVel == 0f) _velocity = 0f;

            float rawEnergy = asioRunning ? Math.Min(1f, Math.Max(peakL, peakR)) : 0f;
            _energy = (rawEnergy > _energy) ? (_energy * 0.35f + rawEnergy * 0.65f) : (_energy * 0.84f + rawEnergy * 0.16f);

            if (_velocity > 0.01f || _energy > 0.01f) {
                _angle = (_angle + _velocity) % 360f;
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Parent != null ? Parent.BackColor : UiTheme.CardTop);

            float pad = S(5f);
            float sz = Math.Min(Width, Height) - pad * 2f;
            float cx = Width * 0.5f;
            float cy = Height * 0.5f;

            // Audio-reactive subtle neon glow ring behind the vinyl
            int glowA = 28 + (int)(110 * _energy);
            float glowEx = S(3.5f) + S(2.5f) * _energy;
            using (Pen gp = new Pen(Color.FromArgb(glowA, _energy > 0.45f ? UiTheme.Pink : UiTheme.Cyan), S(2.2f))) {
                g.DrawEllipse(gp, cx - sz * 0.5f - glowEx * 0.5f, cy - sz * 0.5f - glowEx * 0.5f, sz + glowEx, sz + glowEx);
            }

            if (_vinylBmp != null) {
                GraphicsState st = g.Save();
                g.TranslateTransform(cx, cy);
                g.RotateTransform(_angle);
                g.DrawImage(_vinylBmp, -sz * 0.5f, -sz * 0.5f, sz, sz);
                g.Restore(st);
            } else {
                using (SolidBrush fb = new SolidBrush(Color.FromArgb(30, 26, 56)))
                using (Pen fp = new Pen(UiTheme.Pink, S(2f))) {
                    g.FillEllipse(fb, cx - sz * 0.5f, cy - sz * 0.5f, sz, sz);
                    g.DrawEllipse(fp, cx - sz * 0.5f, cy - sz * 0.5f, sz, sz);
                }
            }
        }

        protected override void Dispose(bool disposing) {
            if (disposing && _vinylBmp != null) {
                _vinylBmp.Dispose();
                _vinylBmp = null;
            }
            base.Dispose(disposing);
        }
    }

    public sealed class SegmentedVuMeter : Control {
        private readonly float _scale;
        private float _levelL;
        private float _levelR;
        private float _peakHoldL;
        private float _peakHoldR;
        private int _holdTicksL;
        private int _holdTicksR;

        public SegmentedVuMeter(float scale) {
            _scale = scale;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = UiTheme.TileBg;
        }

        private float S(float v) { return v * _scale; }

        public void PushLevels(float rawL, float rawR) {
            float nl = ToMeterScale(rawL);
            float nr = ToMeterScale(rawR);

            _levelL = (nl > _levelL) ? nl : (_levelL * 0.78f + nl * 0.22f);
            _levelR = (nr > _levelR) ? nr : (_levelR * 0.78f + nr * 0.22f);
            if (_levelL < 0.002f) _levelL = 0f;
            if (_levelR < 0.002f) _levelR = 0f;

            if (_levelL >= _peakHoldL) { _peakHoldL = _levelL; _holdTicksL = 24; }
            else if (_holdTicksL > 0) _holdTicksL--;
            else _peakHoldL = Math.Max(0f, _peakHoldL - 0.032f);

            if (_levelR >= _peakHoldR) { _peakHoldR = _levelR; _holdTicksR = 24; }
            else if (_holdTicksR > 0) _holdTicksR--;
            else _peakHoldR = Math.Max(0f, _peakHoldR - 0.032f);

            Invalidate();
        }

        private static float ToMeterScale(float linear) {
            if (linear <= 0.0001f) return 0f;
            double db = 20.0 * Math.Log10(linear);
            double norm = (db + 60.0) / 60.0;
            if (norm < 0.0) norm = 0.0;
            if (norm > 1.0) norm = 1.0;
            return (float)norm;
        }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Parent != null ? Parent.BackColor : UiTheme.CardBottom);

            RectangleF outer = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (GraphicsPath op = UiTheme.CreateRoundedRect(outer, S(8f)))
            using (SolidBrush bg = new SolidBrush(UiTheme.TileBg))
            using (Pen bp = new Pen(Color.FromArgb(48, 42, 86), S(1f))) {
                g.FillPath(bg, op);
                g.DrawPath(bp, op);
            }

            float padLeft = S(24f);
            float padRight = S(8f);
            float barAreaW = Math.Max(S(20f), Width - padLeft - padRight);
            float barH = S(10f);

            DrawLedRow(g, "L", padLeft, S(6f), barAreaW, barH, _levelL, _peakHoldL);
            DrawLedRow(g, "R", padLeft, S(19f), barAreaW, barH, _levelR, _peakHoldR);

            // Subtle dB scale labels
            using (Font fDb = new Font("Consolas", 6.8f, FontStyle.Regular))
            using (SolidBrush dbBrush = new SolidBrush(UiTheme.TextDim)) {
                DrawScaleMark(g, fDb, dbBrush, "-48", padLeft + barAreaW * 0.20f, S(31f));
                DrawScaleMark(g, fDb, dbBrush, "-36", padLeft + barAreaW * 0.40f, S(31f));
                DrawScaleMark(g, fDb, dbBrush, "-24", padLeft + barAreaW * 0.60f, S(31f));
                DrawScaleMark(g, fDb, dbBrush, "-12", padLeft + barAreaW * 0.80f, S(31f));
                DrawScaleMark(g, fDb, dbBrush, "-6",  padLeft + barAreaW * 0.90f, S(31f));
                DrawScaleMark(g, fDb, dbBrush, "0dB", padLeft + barAreaW - S(6f), S(31f));
            }
        }

        private void DrawScaleMark(Graphics g, Font f, Brush b, string txt, float cx, float y) {
            SizeF sz = g.MeasureString(txt, f);
            g.DrawString(txt, f, b, cx - sz.Width * 0.5f, y);
        }

        private void DrawLedRow(Graphics g, string label, float x, float y, float w, float h, float val, float hold) {
            using (Font f = new Font("Consolas", 8f, FontStyle.Bold))
            using (SolidBrush tb = new SolidBrush(UiTheme.CyanSoft)) {
                g.DrawString(label, f, tb, S(7f), y - S(1.5f));
            }

            const int segments = 28;
            float gap = S(2.2f);
            float segW = (w - gap * (segments - 1)) / segments;
            int litCount = (int)Math.Round(val * segments);
            int holdIdx = (hold > 0.02f) ? Math.Min(segments - 1, (int)Math.Floor(hold * segments)) : -1;

            for (int i = 0; i < segments; i++) {
                float sx = x + i * (segW + gap);
                float ratio = i / (float)(segments - 1);
                Color litColor;
                if (ratio < 0.58f) litColor = UiTheme.Cyan;
                else if (ratio < 0.78f) litColor = UiTheme.Green;
                else if (ratio < 0.90f) litColor = UiTheme.Yellow;
                else litColor = UiTheme.Pink;

                Color c;
                if (i == holdIdx) {
                    c = Color.FromArgb(250, 250, 255);
                } else if (i < litCount) {
                    c = litColor;
                } else {
                    c = Color.FromArgb(34, 30, 62);
                }

                RectangleF sr = new RectangleF(sx, y, Math.Max(1.5f, segW), h);
                using (GraphicsPath sp = UiTheme.CreateRoundedRect(sr, S(1.8f)))
                using (SolidBrush sb = new SolidBrush(c)) {
                    g.FillPath(sb, sp);
                }
            }
        }
    }

    public sealed class BufferGaugeBar : Control {
        private readonly float _scale;
        private float _ratio;
        private string _rightText = "0 / 0 (0.0 ms)";
        private Color _barColor = UiTheme.Cyan;

        public BufferGaugeBar(float scale) {
            _scale = scale;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = UiTheme.CardMid;
        }

        private float S(float v) { return v * _scale; }

        public void UpdateBuffer(float ratio, string rightText, Color color) {
            float clamped = Math.Max(0f, Math.Min(1f, ratio));
            if (Math.Abs(clamped - _ratio) > 0.005f || _rightText != rightText || _barColor != color) {
                _ratio = clamped;
                _rightText = rightText ?? string.Empty;
                _barColor = color;
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Parent != null ? Parent.BackColor : UiTheme.CardBottom);

            using (Font fLbl = new Font("Microsoft YaHei UI", 8f, FontStyle.Regular))
            using (Font fVal = new Font("Consolas", 8.2f, FontStyle.Bold))
            using (SolidBrush lb = new SolidBrush(UiTheme.TextMuted))
            using (SolidBrush vb = new SolidBrush(_barColor)) {
                g.DrawString("环形缓冲水位", fLbl, lb, 0, S(1f));
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Near }) {
                    g.DrawString(_rightText, fVal, vb, new RectangleF(S(80f), S(1.5f), Width - S(80f), S(16f)), sf);
                }
            }

            RectangleF tr = new RectangleF(0.5f, S(19f), Width - 1.5f, S(8f));
            using (GraphicsPath tp = UiTheme.CreateRoundedRect(tr, S(4f)))
            using (SolidBrush bg = new SolidBrush(UiTheme.InputBg))
            using (Pen bp = new Pen(UiTheme.InputBorder, S(0.8f))) {
                g.FillPath(bg, tp);
                g.DrawPath(bp, tp);
            }

            float fw = Math.Max(0f, (Width - 2f) * _ratio);
            if (fw > S(3f)) {
                RectangleF fr = new RectangleF(0.5f, S(19f), fw, S(8f));
                using (GraphicsPath fp = UiTheme.CreateRoundedRect(fr, S(4f)))
                using (LinearGradientBrush gb = new LinearGradientBrush(tr, UiTheme.Cyan, _barColor, 0f)) {
                    g.FillPath(gb, fp);
                }
            }
        }
    }

    public sealed class StatTile : Control {
        private readonly float _scale;
        private string _caption;
        private string _value = "--";
        private Color _accent = UiTheme.Cyan;

        public StatTile(string caption, float scale) {
            _caption = caption;
            _scale = scale;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = UiTheme.CardMid;
        }

        private float S(float v) { return v * _scale; }

        public void SetValue(string val, Color accent) {
            if (!string.Equals(_value, val, StringComparison.Ordinal) || _accent != accent) {
                _value = val ?? "--";
                _accent = accent;
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Parent != null ? Parent.BackColor : UiTheme.CardBottom);

            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (GraphicsPath p = UiTheme.CreateRoundedRect(r, S(8f)))
            using (SolidBrush bg = new SolidBrush(UiTheme.TileBg))
            using (Pen bp = new Pen(Color.FromArgb(46, 40, 84), S(1f))) {
                g.FillPath(bg, p);
                g.DrawPath(bp, p);
            }

            // Rounded vertical neon indicator pill on left
            using (GraphicsPath ap = UiTheme.CreateRoundedRect(new RectangleF(S(7f), S(8.5f), S(3.0f), Height - S(17f)), S(1.5f)))
            using (SolidBrush ab = new SolidBrush(_accent)) {
                g.FillPath(ab, ap);
            }

            using (Font fCap = new Font("Microsoft YaHei UI", 7.6f, FontStyle.Regular))
            using (Font fVal = new Font("Consolas", 10.5f, FontStyle.Bold))
            using (SolidBrush cb = new SolidBrush(UiTheme.TextMuted))
            using (SolidBrush vb = new SolidBrush(_accent)) {
                using (StringFormat sf = new StringFormat {
                        Trimming = StringTrimming.EllipsisCharacter,
                        FormatFlags = StringFormatFlags.NoWrap
                }) {
                    g.DrawString(_caption, fCap, cb, new RectangleF(S(15f), S(5.0f), Width - S(18f), S(15f)), sf);
                    g.DrawString(_value, fVal, vb, new RectangleF(S(15f), S(20.5f), Width - S(18f), S(20f)), sf);
                }
            }
        }
    }

    public sealed class DarkInputBox : Panel {
        private readonly float _scale;
        public readonly TextBox InnerTextBox;
        private bool _focused;

        public DarkInputBox(float scale, bool multiline) {
            _scale = scale;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = UiTheme.InputBg;

            InnerTextBox = new TextBox {
                BorderStyle = BorderStyle.None,
                BackColor = UiTheme.InputBg,
                ForeColor = UiTheme.TextPrimary,
                Multiline = multiline,
                ReadOnly = multiline,
                ScrollBars = multiline ? ScrollBars.Vertical : ScrollBars.None
            };
            InnerTextBox.GotFocus += delegate { _focused = true; Invalidate(); };
            InnerTextBox.LostFocus += delegate { _focused = false; Invalidate(); };
            InnerTextBox.HandleCreated += delegate { UiTheme.ApplyDarkScrollbar(InnerTextBox.Handle); };
            Controls.Add(InnerTextBox);
        }

        private float S(float v) { return v * _scale; }

        protected override void OnLayout(LayoutEventArgs levent) {
            base.OnLayout(levent);
            if (InnerTextBox != null) {
                int padX = (int)Math.Round(S(8f));
                if (InnerTextBox.Multiline) {
                    int padY = (int)Math.Round(S(6f));
                    InnerTextBox.Bounds = new Rectangle(padX, padY, Math.Max(10, Width - padX * 2), Math.Max(10, Height - padY * 2));
                } else {
                    int th = InnerTextBox.PreferredHeight;
                    int y = Math.Max(2, (Height - th) / 2);
                    InnerTextBox.Bounds = new Rectangle(padX, y, Math.Max(10, Width - padX * 2), th);
                }
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : UiTheme.CardMid);

            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (GraphicsPath p = UiTheme.CreateRoundedRect(r, S(6f)))
            using (SolidBrush bg = new SolidBrush(UiTheme.InputBg))
            using (Pen bp = new Pen(_focused ? UiTheme.Cyan : UiTheme.InputBorder, S(1.1f))) {
                g.FillPath(bg, p);
                g.DrawPath(bp, p);
            }
        }
    }

    public sealed class SignalModeBadge : Control {
        private readonly float _scale;
        private string _label = "STANDBY";
        private Color _accent = UiTheme.TextMuted;

        public SignalModeBadge(float scale) {
            _scale = scale;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = UiTheme.CardMid;
        }

        private float S(float v) { return v * _scale; }

        public void SetMode(string label, Color accent) {
            if (!string.Equals(_label, label, StringComparison.Ordinal) || _accent != accent) {
                _label = label ?? string.Empty;
                _accent = accent;
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Parent != null ? Parent.BackColor : UiTheme.CardMid);

            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (GraphicsPath p = UiTheme.CreateRoundedRect(r, Height * 0.5f))
            using (SolidBrush bg = new SolidBrush(Color.FromArgb(34, _accent)))
            using (Pen bp = new Pen(Color.FromArgb(165, _accent), S(1.1f))) {
                g.FillPath(bg, p);
                g.DrawPath(bp, p);
            }

            float dotSz = S(6f);
            using (SolidBrush db = new SolidBrush(_accent)) {
                g.FillEllipse(db, S(8f), (Height - dotSz) * 0.5f, dotSz, dotSz);
            }

            using (Font f = new Font("Segoe UI", 7.8f, FontStyle.Bold))
            using (SolidBrush tb = new SolidBrush(_accent)) {
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center }) {
                    g.DrawString(_label, f, tb, new RectangleF(S(18f), 0, Width - S(22f), Height), sf);
                }
            }
        }
    }

    public sealed class NeonCollapsibleBar : Control {
        private readonly float _scale;
        private bool _expanded;
        private bool _hovered;
        private string _statusText = string.Empty;
        private Color _statusColor = UiTheme.Green;

        public event EventHandler ExpandedChanged;

        public bool Expanded {
            get { return _expanded; }
            set {
                if (_expanded != value) {
                    _expanded = value;
                    Invalidate();
                    if (ExpandedChanged != null) ExpandedChanged(this, EventArgs.Empty);
                }
            }
        }

        public NeonCollapsibleBar(float scale) {
            _scale = scale;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.Selectable, true);
            Cursor = Cursors.Hand;
            Font = new Font("Microsoft YaHei UI", 8.4f, FontStyle.Bold);
            BackColor = UiTheme.CardMid;
            ForeColor = UiTheme.TextPrimary;
        }

        public void SetStatus(string statusText, Color statusColor) {
            if (!string.Equals(_statusText, statusText, StringComparison.Ordinal) || _statusColor != statusColor) {
                _statusText = statusText ?? string.Empty;
                _statusColor = statusColor;
                Invalidate();
            }
        }

        private float S(float v) { return v * _scale; }

        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs e) {
            if (e.Button == MouseButtons.Left) {
                Focus();
                Expanded = !Expanded;
            }
            base.OnMouseDown(e);
        }

        protected override bool IsInputKey(Keys keyData) {
            Keys k = keyData & Keys.KeyCode;
            return k == Keys.Enter || k == Keys.Space || base.IsInputKey(keyData);
        }

        protected override void OnKeyUp(KeyEventArgs e) {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) {
                Expanded = !Expanded;
                e.Handled = true;
            }
            base.OnKeyUp(e);
        }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Parent != null ? Parent.BackColor : UiTheme.CardMid);

            RectangleF rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Color bgCol = _hovered ? Color.FromArgb(30, 26, 62) : UiTheme.InputBg;
            Color borderCol = (_hovered || _expanded || Focused)
                ? Color.FromArgb(_expanded ? 170 : 135, UiTheme.Cyan)
                : UiTheme.InputBorder;

            using (GraphicsPath p = UiTheme.CreateRoundedRect(rect, S(6.5f)))
            using (SolidBrush bg = new SolidBrush(bgCol))
            using (Pen bp = new Pen(borderCol, S(1.05f))) {
                g.FillPath(bg, p);
                g.DrawPath(bp, p);
            }

            // Vector chevron (right when collapsed, down when expanded)
            float cx = S(13f);
            float cy = Height * 0.5f;
            using (Pen cp = new Pen(_expanded ? UiTheme.Cyan : (_hovered ? UiTheme.PinkBright : UiTheme.CyanSoft), S(1.7f))) {
                cp.StartCap = LineCap.Round;
                cp.EndCap = LineCap.Round;
                cp.LineJoin = LineJoin.Round;
                if (_expanded) {
                    float aw = S(3.8f);
                    float ah = S(2.3f);
                    g.DrawLines(cp, new PointF[] {
                        new PointF(cx - aw, cy - ah),
                        new PointF(cx, cy + ah),
                        new PointF(cx + aw, cy - ah)
                    });
                } else {
                    float aw = S(2.3f);
                    float ah = S(3.8f);
                    g.DrawLines(cp, new PointF[] {
                        new PointF(cx - aw, cy - ah),
                        new PointF(cx + aw, cy),
                        new PointF(cx - aw, cy + ah)
                    });
                }
            }

            float rightPad = S(8f);
            float badgeW = 0f;
            if (!string.IsNullOrEmpty(_statusText)) {
                using (Font fBadge = new Font("Microsoft YaHei UI", 7.6f, FontStyle.Bold)) {
                    SizeF bsz = g.MeasureString(_statusText, fBadge);
                    badgeW = Math.Min(Width * 0.52f, bsz.Width + S(16f));
                    float bh = Height - S(8f);
                    float bx = Width - badgeW - rightPad;
                    float by = (Height - bh) * 0.5f;
                    RectangleF br = new RectangleF(bx, by, badgeW, bh);
                    using (GraphicsPath bp = UiTheme.CreateRoundedRect(br, bh * 0.5f))
                    using (SolidBrush bBg = new SolidBrush(Color.FromArgb(32, _statusColor)))
                    using (Pen bPen = new Pen(Color.FromArgb(130, _statusColor), S(0.95f)))
                    using (SolidBrush bTxt = new SolidBrush(_statusColor))
                    using (StringFormat sf = new StringFormat {
                        Alignment = StringAlignment.Center,
                        LineAlignment = StringAlignment.Center,
                        Trimming = StringTrimming.EllipsisCharacter,
                        FormatFlags = StringFormatFlags.NoWrap
                    }) {
                        g.FillPath(bBg, bp);
                        g.DrawPath(bPen, bp);
                        g.DrawString(_statusText, fBadge, bTxt, br, sf);
                    }
                }
            }

            float textLeft = S(24f);
            float textWidth = Math.Max(S(20f), Width - textLeft - badgeW - rightPad - S(6f));
            using (SolidBrush tb = new SolidBrush(_hovered || _expanded ? UiTheme.TextPrimary : UiTheme.TextSecondary))
            using (StringFormat sf = new StringFormat {
                Alignment = StringAlignment.Near,
                LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter,
                FormatFlags = StringFormatFlags.NoWrap
            }) {
                g.DrawString(Text, Font, tb, new RectangleF(textLeft, 0, textWidth, Height), sf);
            }
        }
    }
}
