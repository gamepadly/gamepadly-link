using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Windows.Forms;

namespace GamepadlyLink
{
    internal sealed class ConsentDialogViewState
    {
        public bool IsZh;
        public string Origin;
        public OriginClass OriginKind;
        public int RemainingSeconds;
        public bool ButtonsArmed;
    }

    internal static class OriginConsentRenderer
    {
        public const float LogicalWidth = 384f;

        private static readonly Color BgWhite = Color.FromArgb(255, 255, 255);
        private static readonly Color BgSubtle = Color.FromArgb(242, 242, 247);
        private static readonly Color BorderHairline = Color.FromArgb(229, 229, 234);
        private static readonly Color InkPrimary = Color.FromArgb(28, 28, 30);
        private static readonly Color InkSecondary = Color.FromArgb(110, 110, 115);
        private static readonly Color InkMuted = Color.FromArgb(142, 142, 147);
        private static readonly Color BrandBlue = Color.FromArgb(0, 122, 255);
        private static readonly Color BrandBlueHover = Color.FromArgb(0, 102, 214);
        private static readonly Color BrandBlueDisabled = Color.FromArgb(128, 188, 255);
        private static readonly Color GreenSoft = Color.FromArgb(232, 248, 238);
        private static readonly Color GreenInk = Color.FromArgb(26, 127, 55);
        private static readonly Color AmberSoft = Color.FromArgb(255, 244, 229);
        private static readonly Color AmberInk = Color.FromArgb(154, 91, 0);
        private static readonly Color HoverSoft = Color.FromArgb(242, 242, 247);
        private static readonly Color QuitHoverBg = Color.FromArgb(255, 236, 235);
        private static readonly Color QuitHoverInk = Color.FromArgb(215, 0, 21);

        private static string T(bool isZh, string zh, string en)
        {
            return isZh ? zh : en;
        }

        private static string UiFontFamily(bool isZh)
        {
            return isZh ? "Microsoft YaHei UI" : "Segoe UI";
        }

        public static float MeasureLogicalHeight(Graphics g, string origin)
        {
            float originBoxHeight = MeasureOriginTextHeight(g, origin, 1.0f);
            float cardHeight = 32f + originBoxHeight + 12f;
            if (cardHeight < 64f) cardHeight = 64f;
            if (cardHeight > 168f) cardHeight = 168f;
            // Header (64) + cardHeight + gap (12) + scope (36) + gap (14) + buttons (36) + bottom (18)
            return 64f + cardHeight + 12f + 36f + 14f + 36f + 18f;
        }

        private static float MeasureOriginTextHeight(Graphics g, string origin, float scale)
        {
            string text = string.IsNullOrEmpty(origin) ? "" : origin;
            using (var fOrigin = new Font("Consolas", 12.5f * scale, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var sfWrap = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Near, Trimming = StringTrimming.None })
            {
                float maxW = 324f * scale;
                SizeF sz = g.MeasureString(text, fOrigin, (int)Math.Ceiling(maxW), sfWrap);
                return Math.Max(18f, sz.Height / scale);
            }
        }

        public static List<TrayPopoverRenderer.HitTarget> Render(
            Graphics g,
            ConsentDialogViewState st,
            float scale,
            float logicalHeight,
            string hoveredId,
            bool forPreviewExport)
        {
            var hits = new List<TrayPopoverRenderer.HitTarget>();

            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = forPreviewExport
                ? TextRenderingHint.AntiAliasGridFit
                : TextRenderingHint.ClearTypeGridFit;

            float s = scale;
            Func<float, float> sx = (v) => v * s;
            Func<float, float> sy = (v) => v * s;
            Func<float, float> sw = (v) => v * s;
            Func<float, float, float, float, RectangleF> rect = (x, y, w, h) => new RectangleF(sx(x), sy(y), sw(w), sw(h));

            RectangleF rootRect = rect(0, 0, LogicalWidth, logicalHeight);
            using (var bgBrush = new SolidBrush(BgWhite)) g.FillRectangle(bgBrush, rootRect);

            string fontFam = UiFontFamily(st.IsZh);
            using (var fTitle = new Font(fontFam, 14f * s, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var fSub = new Font(fontFam, 11.5f * s, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var fLabel = new Font(fontFam, 10.5f * s, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var fBadge = new Font(fontFam, 10.5f * s, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var fOrigin = new Font("Consolas", 12.5f * s, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var fScope = new Font(fontFam, 11.5f * s, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var fBtn = new Font(fontFam, 12f * s, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var fBtnReg = new Font(fontFam, 12f * s, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var sfLeft = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            using (var sfCenter = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            using (var sfWrap = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Near, Trimming = StringTrimming.None })
            {
                // 1. Header (draggable)
                hits.Add(new TrayPopoverRenderer.HitTarget { Id = "drag_header", Rect = rect(0, 0, LogicalWidth - 44f, 60f), HandCursor = false });

                TrayPopoverRenderer.DrawBrandAppIcon(g, rect(18, 16, 32, 32), sw(7.5f));

                using (var bInk = new SolidBrush(InkPrimary))
                {
                    g.DrawString(
                        T(st.IsZh, "允许此网站连接手柄触觉？", "Allow Site to Access Haptics?"),
                        fTitle,
                        bInk,
                        rect(58, 14, 280, 20),
                        sfLeft
                    );
                }

                string countdownText = string.Format(
                    T(st.IsZh, "Gamepadly Link · {0} 秒后自动关闭", "Gamepadly Link · Auto-closes in {0}s"),
                    Math.Max(0, st.RemainingSeconds)
                );
                using (var bSec = new SolidBrush(InkSecondary))
                {
                    g.DrawString(countdownText, fSub, bSec, rect(58, 35, 280, 16), sfLeft);
                }

                RectangleF closeRect = rect(342, 18, 24, 24);
                hits.Add(new TrayPopoverRenderer.HitTarget { Id = "dismiss", Rect = closeRect, HandCursor = true });
                if (hoveredId == "dismiss")
                {
                    using (var bHov = new SolidBrush(HoverSoft)) g.FillEllipse(bHov, closeRect);
                }
                TrayPopoverRenderer.DrawCloseGlyph(g, closeRect, hoveredId == "dismiss" ? InkPrimary : InkMuted, s);

                // 2. Full-Origin card (no truncation so host/TLD can never be spoofed)
                float cardH = logicalHeight - (64f + 12f + 36f + 14f + 36f + 18f);
                RectangleF cardRect = rect(18, 64, 348, cardH);
                TrayPopoverRenderer.FillRoundedRect(g, cardRect, sw(12), BgSubtle);
                TrayPopoverRenderer.DrawRoundedRect(g, cardRect, sw(12), BorderHairline, Math.Max(1f, s));

                using (var bMuted = new SolidBrush(InkMuted))
                {
                    g.DrawString(
                        T(st.IsZh, "请求来源 (ORIGIN)", "REQUESTING ORIGIN"),
                        fLabel,
                        bMuted,
                        rect(30, 72, 180, 16),
                        sfLeft
                    );
                }

                bool isLocal = st.OriginKind == OriginClass.LocalLoopback;
                string badgeText = isLocal
                    ? T(st.IsZh, "本地开发 HTTP", "Local Dev HTTP")
                    : "HTTPS";
                Color badgeBg = isLocal ? AmberSoft : GreenSoft;
                Color badgeInk = isLocal ? AmberInk : GreenInk;

                SizeF badgeSz = g.MeasureString(badgeText, fBadge, new SizeF(10000f, 1000f), sfCenter);
                float badgeW = badgeSz.Width + sw(14);
                RectangleF badgeRect = new RectangleF(sx(354) - badgeW, sy(71), badgeW, sw(18));
                TrayPopoverRenderer.FillRoundedRect(g, badgeRect, sw(9), badgeBg);
                using (var bBadge = new SolidBrush(badgeInk))
                {
                    g.DrawString(badgeText, fBadge, bBadge, badgeRect, sfCenter);
                }

                RectangleF originTextRect = rect(30, 94, 324, Math.Max(20f, cardH - 36f));
                using (var bInk = new SolidBrush(InkPrimary))
                {
                    g.DrawString(st.Origin ?? "", fOrigin, bInk, originTextRect, sfWrap);
                }

                // 3. Scope note
                float scopeY = 64f + cardH + 12f;
                using (var bSec = new SolidBrush(InkSecondary))
                {
                    g.DrawString(
                        T(st.IsZh,
                          "允许后该网站可读取音频设备列表，并向 DualSense 发送 4 声道触觉与扬声器音频。随时可在托盘面板撤销。",
                          "Allows this site to list audio devices and stream DualSense 4ch haptics & speaker audio. Revoke anytime in tray."),
                        fScope,
                        bSec,
                        rect(18, scopeY, 348, 36),
                        sfWrap
                    );
                }

                // 4. Three action buttons (Deny | Allow Once | Always Allow)
                float btnY = scopeY + 36f + 14f;
                RectangleF denyRect = rect(18, btnY, 94, 36);
                RectangleF onceRect = rect(120, btnY, 112, 36);
                RectangleF rememberRect = rect(240, btnY, 126, 36);

                hits.Add(new TrayPopoverRenderer.HitTarget { Id = "deny", Rect = denyRect, HandCursor = true });
                hits.Add(new TrayPopoverRenderer.HitTarget { Id = "allow_once", Rect = onceRect, HandCursor = st.ButtonsArmed });
                hits.Add(new TrayPopoverRenderer.HitTarget { Id = "allow_remember", Rect = rememberRect, HandCursor = st.ButtonsArmed });

                bool denyHover = hoveredId == "deny";
                TrayPopoverRenderer.FillRoundedRect(g, denyRect, sw(10), denyHover ? QuitHoverBg : BgSubtle);
                TrayPopoverRenderer.DrawRoundedRect(g, denyRect, sw(10), denyHover ? Color.FromArgb(255, 196, 194) : BorderHairline, Math.Max(1f, s));
                using (var bDeny = new SolidBrush(denyHover ? QuitHoverInk : InkPrimary))
                {
                    g.DrawString(T(st.IsZh, "拒绝", "Deny"), fBtnReg, bDeny, denyRect, sfCenter);
                }

                bool onceHover = st.ButtonsArmed && hoveredId == "allow_once";
                TrayPopoverRenderer.FillRoundedRect(g, onceRect, sw(10), onceHover ? HoverSoft : BgWhite);
                TrayPopoverRenderer.DrawRoundedRect(g, onceRect, sw(10), BorderHairline, Math.Max(1f, s));
                using (var bOnce = new SolidBrush(st.ButtonsArmed ? InkPrimary : InkMuted))
                {
                    g.DrawString(T(st.IsZh, "仅本次", "Allow Once"), fBtnReg, bOnce, onceRect, sfCenter);
                }

                bool remHover = st.ButtonsArmed && hoveredId == "allow_remember";
                Color remBg = !st.ButtonsArmed ? BrandBlueDisabled : (remHover ? BrandBlueHover : BrandBlue);
                TrayPopoverRenderer.FillRoundedRect(g, rememberRect, sw(10), remBg);
                using (var bWhite = new SolidBrush(Color.White))
                {
                    g.DrawString(T(st.IsZh, "始终允许", "Always Allow"), fBtn, bWhite, rememberRect, sfCenter);
                }
            }

            if (!forPreviewExport)
            {
                using (var p = new Pen(BorderHairline, 1f))
                {
                    g.DrawRectangle(p, 0, 0, rootRect.Width - 1f, rootRect.Height - 1f);
                }
            }

            return hits;
        }

        public static void RenderPreviewPng(string outputPath, bool isZh, string sampleOrigin)
        {
            const float scale = 2.0f;
            string origin = string.IsNullOrWhiteSpace(sampleOrigin) ? "https://gamepadly.github.io" : sampleOrigin.Trim();
            OriginClass kind = origin.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                ? OriginClass.LocalLoopback
                : OriginClass.ThirdPartyHttps;

            float logicalH;
            using (var tmpBmp = new Bitmap(8, 8))
            using (var tmpG = Graphics.FromImage(tmpBmp))
            {
                logicalH = MeasureLogicalHeight(tmpG, origin);
            }

            int w = (int)Math.Round(LogicalWidth * scale);
            int h = (int)Math.Round(logicalH * scale);

            var st = new ConsentDialogViewState
            {
                IsZh = isZh,
                Origin = origin,
                OriginKind = kind,
                RemainingSeconds = 45,
                ButtonsArmed = true
            };

            string dir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(BgWhite);
                Render(g, st, scale, logicalH, null, true);
                bmp.Save(outputPath, ImageFormat.Png);
            }
        }
    }

    /// <summary>
    /// Apple-style borderless tray confirmation prompt for protocol/v1.1 third-party Origin requests.
    /// Guards against clickjacking and accidental Enter/Space acceptance via a 350ms arming delay
    /// and disabled keyboard confirmation keys.
    /// </summary>
    internal sealed class OriginConsentDialog : Form
    {
        private const int WM_NCLBUTTONDOWN = 0x00A1;
        private const int HTCAPTION = 2;
        private const int ARM_DELAY_MS = 350;
        private const int TIMEOUT_SECONDS = 45;

        private readonly string _origin;
        private readonly OriginClass _originKind;
        private readonly Func<bool> _isZhGetter;
        private readonly Func<bool> _isClientDisconnected;
        private readonly System.Windows.Forms.Timer _tickTimer;

        private List<TrayPopoverRenderer.HitTarget> _hits = new List<TrayPopoverRenderer.HitTarget>();
        private string _hoveredId;
        private float _scale = 1f;
        private float _logicalHeight = 250f;
        private int _shownTick;
        private DateTime _deadlineUtc;
        private bool _decisionMade;

        public OriginConsentDecision Decision { get; private set; }

        public OriginConsentDialog(
            string normalizedOrigin,
            OriginClass originKind,
            Func<bool> isZhGetter,
            Func<bool> isClientDisconnected)
        {
            _origin = normalizedOrigin ?? "";
            _originKind = originKind;
            _isZhGetter = isZhGetter;
            _isClientDisconnected = isClientDisconnected;
            Decision = OriginConsentDecision.TimedOutOrDismissed;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            Text = "Gamepadly Link";
            BackColor = Color.White;

            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true
            );
            DoubleBuffered = true;

            UpdateMetrics();

            _tickTimer = new System.Windows.Forms.Timer { Interval = 150 };
            _tickTimer.Tick += OnTimerTick;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                try
                {
                    if (Environment.OSVersion.Version.Build < 22000)
                    {
                        cp.ClassStyle |= 0x00020000;
                    }
                }
                catch { }
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            NativeWin32.ApplyWin11RoundedWindow(Handle);
        }

        private void UpdateMetrics()
        {
            try
            {
                using (Graphics g = CreateGraphics())
                {
                    _scale = Math.Max(1f, g.DpiX / 96f);
                    _logicalHeight = OriginConsentRenderer.MeasureLogicalHeight(g, _origin);
                }
            }
            catch
            {
                _scale = 1f;
                _logicalHeight = 250f;
            }

            ClientSize = new Size(
                (int)Math.Round(OriginConsentRenderer.LogicalWidth * _scale),
                (int)Math.Round(_logicalHeight * _scale)
            );
        }

        public void ShowNearTray()
        {
            UpdateMetrics();
            Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            int margin = (int)Math.Round(14f * _scale);
            int x = wa.Right - Width - margin;
            int y = wa.Bottom - Height - margin;
            if (x < wa.Left + margin) x = wa.Left + margin;
            if (y < wa.Top + margin) y = wa.Top + margin;

            Location = new Point(x, y);
            _shownTick = Environment.TickCount;
            _deadlineUtc = DateTime.UtcNow.AddSeconds(TIMEOUT_SECONDS);
            _decisionMade = false;
            _hoveredId = null;

            Show();
            NativeWin32.ApplyWin11RoundedWindow(Handle);
            BringToFront();
            _tickTimer.Start();
            Invalidate();
        }

        private bool AreAllowButtonsArmed()
        {
            return unchecked(Environment.TickCount - _shownTick) >= ARM_DELAY_MS;
        }

        private int GetRemainingSeconds()
        {
            double sec = (_deadlineUtc - DateTime.UtcNow).TotalSeconds;
            if (sec <= 0.0) return 0;
            return (int)Math.Ceiling(sec);
        }

        private void FinishWith(OriginConsentDecision decision)
        {
            if (_decisionMade) return;
            _decisionMade = true;
            Decision = decision;
            _tickTimer.Stop();
            Close();
        }

        private void OnTimerTick(object sender, EventArgs e)
        {
            if (_decisionMade) return;

            if (_isClientDisconnected != null)
            {
                try
                {
                    if (_isClientDisconnected())
                    {
                        FinishWith(OriginConsentDecision.ClientDisconnected);
                        return;
                    }
                }
                catch { }
            }

            if (DateTime.UtcNow >= _deadlineUtc)
            {
                FinishWith(OriginConsentDecision.TimedOutOrDismissed);
                return;
            }

            Invalidate();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                FinishWith(OriginConsentDecision.TimedOutOrDismissed);
                return true;
            }
            // Strictly prevent accidental keyboard confirmation (Enter/Space) when prompt pops up
            if (keyData == Keys.Enter || keyData == Keys.Return || keyData == Keys.Space)
            {
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var st = new ConsentDialogViewState
            {
                IsZh = _isZhGetter != null && _isZhGetter(),
                Origin = _origin,
                OriginKind = _originKind,
                RemainingSeconds = GetRemainingSeconds(),
                ButtonsArmed = AreAllowButtonsArmed()
            };
            _hits = OriginConsentRenderer.Render(e.Graphics, st, _scale, _logicalHeight, _hoveredId, false);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            TrayPopoverRenderer.HitTarget hit = FindHit(e.Location);
            string nextHover = (hit != null && hit.HandCursor) ? hit.Id : null;
            Cursor = (hit != null && hit.HandCursor) ? Cursors.Hand : Cursors.Default;
            if (nextHover != _hoveredId)
            {
                _hoveredId = nextHover;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            Cursor = Cursors.Default;
            if (_hoveredId != null)
            {
                _hoveredId = null;
                Invalidate();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;

            TrayPopoverRenderer.HitTarget hit = FindHit(e.Location);
            if (hit == null) return;

            if (hit.Id == "drag_header")
            {
                NativeWin32.ReleaseCapture();
                NativeWin32.SendMessage(Handle, WM_NCLBUTTONDOWN, new IntPtr(HTCAPTION), IntPtr.Zero);
                return;
            }

            if (hit.Id == "dismiss")
            {
                FinishWith(OriginConsentDecision.TimedOutOrDismissed);
                return;
            }

            if (hit.Id == "deny")
            {
                FinishWith(OriginConsentDecision.Denied);
                return;
            }

            if (!AreAllowButtonsArmed())
            {
                return;
            }

            if (hit.Id == "allow_once")
            {
                FinishWith(OriginConsentDecision.AllowOnce);
            }
            else if (hit.Id == "allow_remember")
            {
                FinishWith(OriginConsentDecision.AllowRemember);
            }
        }

        private TrayPopoverRenderer.HitTarget FindHit(Point pt)
        {
            for (int i = _hits.Count - 1; i >= 0; i--)
            {
                if (_hits[i].Rect.Contains(pt.X, pt.Y))
                {
                    return _hits[i];
                }
            }
            return null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _tickTimer.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
