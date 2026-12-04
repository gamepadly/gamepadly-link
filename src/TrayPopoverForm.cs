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
    internal enum PopoverUpdateState
    {
        Idle,
        Checking,
        UpdateAvailable,
        Downloading
    }

    internal sealed class PopoverViewState
    {
        public bool IsZh;
        public string LanguageMode; // "auto", "zh", "en"
        public bool SyncSystemVolume;
        public bool AutoCheckUpdates;
        public string AppVersion;
        public bool IsDevBuild;

        // Hardware & bridge telemetry
        public bool HasDevice;
        public int Channels;
        public int SampleRate;
        public string DeviceName;
        public bool HasActiveStream;
        public string ActiveStreamOrigin;

        // protocol/v1.1 third-party Origin authorization state
        public List<AuthorizedOriginEntry> AuthorizedOrigins;
        public bool ShowingSitesView;
        public int SitesScrollOffset;

        // Update telemetry
        public PopoverUpdateState UpdateState;
        public string AvailableVersion;
    }

    internal static class TrayPopoverRenderer
    {
        public const float LogicalWidth = 348f;
        public const float LogicalHeight = 450f;
        public const int VisibleSiteRows = 4;

        // Brand palette (matches gamepadly.com Apple iOS Light theme)
        private static readonly Color BgWhite = Color.FromArgb(255, 255, 255);       // #FFFFFF
        private static readonly Color BgSubtle = Color.FromArgb(242, 242, 247);      // #F2F2F7
        private static readonly Color BorderHairline = Color.FromArgb(229, 229, 234);// #E5E5EA
        private static readonly Color InkPrimary = Color.FromArgb(28, 28, 30);       // #1C1C1E
        private static readonly Color InkSecondary = Color.FromArgb(110, 110, 115);  // #6E6E73
        private static readonly Color InkMuted = Color.FromArgb(142, 142, 147);      // #8E8E93
        private static readonly Color BrandBlue = Color.FromArgb(0, 122, 255);       // #007AFF
        private static readonly Color BrandBlueHover = Color.FromArgb(0, 102, 214);  // #0066D6
        private static readonly Color BrandBlueSoft = Color.FromArgb(234, 243, 255); // #EAF3FF
        private static readonly Color BrandBlueSoftHover = Color.FromArgb(218, 234, 255);
        private static readonly Color GreenDot = Color.FromArgb(52, 199, 89);        // #34C759
        private static readonly Color GreenSoft = Color.FromArgb(232, 248, 238);     // #E8F8EE
        private static readonly Color GreenInk = Color.FromArgb(26, 127, 55);        // #1A7F37
        private static readonly Color AmberDot = Color.FromArgb(255, 149, 0);        // #FF9500
        private static readonly Color AmberSoft = Color.FromArgb(255, 244, 229);     // #FFF4E5
        private static readonly Color AmberBorder = Color.FromArgb(255, 214, 153);   // #FFD699
        private static readonly Color AmberInk = Color.FromArgb(154, 91, 0);         // #9A5B00
        private static readonly Color HoverSoft = Color.FromArgb(242, 242, 247);     // #F2F2F7
        private static readonly Color HoverStrong = Color.FromArgb(229, 229, 234);   // #E5E5EA
        private static readonly Color QuitHoverBg = Color.FromArgb(255, 236, 235);   // #FFECEB
        private static readonly Color QuitHoverInk = Color.FromArgb(215, 0, 21);     // #D70015

        public sealed class HitTarget
        {
            public string Id;
            public RectangleF Rect;
            public bool HandCursor;
            public string Tooltip;
        }

        private static string T(PopoverViewState st, string zh, string en)
        {
            return st.IsZh ? zh : en;
        }

        private static string UiFontFamily(bool isZh)
        {
            return isZh ? "Microsoft YaHei UI" : "Segoe UI";
        }

        public static List<HitTarget> Render(
            Graphics g,
            PopoverViewState st,
            float scale,
            float originX,
            float originY,
            string hoveredId,
            bool forPreviewExport)
        {
            if (st.ShowingSitesView)
            {
                return RenderSitesView(g, st, scale, originX, originY, hoveredId, forPreviewExport);
            }
            return RenderMainView(g, st, scale, originX, originY, hoveredId, forPreviewExport);
        }

        private static List<HitTarget> RenderMainView(
            Graphics g,
            PopoverViewState st,
            float scale,
            float originX,
            float originY,
            string hoveredId,
            bool forPreviewExport)
        {
            var hits = new List<HitTarget>();

            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = forPreviewExport
                ? TextRenderingHint.AntiAliasGridFit
                : TextRenderingHint.ClearTypeGridFit;

            float s = scale;
            Func<float, float> sx = (v) => originX + v * s;
            Func<float, float> sy = (v) => originY + v * s;
            Func<float, float> sw = (v) => v * s;
            Func<float, float, float, float, RectangleF> rect = (x, y, w, h) => new RectangleF(sx(x), sy(y), sw(w), sw(h));

            RectangleF rootRect = rect(0, 0, LogicalWidth, LogicalHeight);
            using (var bgBrush = new SolidBrush(BgWhite)) g.FillRectangle(bgBrush, rootRect);

            string fontFam = UiFontFamily(st.IsZh);
            using (var fHeaderTitle = new Font("Segoe UI", 15.5f * s, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var fStatusTitle = new Font(fontFam, 13f * s, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var fBody = new Font(fontFam, 12.5f * s, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var fBtn = new Font(fontFam, 12f * s, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var fBtnRegular = new Font(fontFam, 12f * s, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var fSmall = new Font(fontFam, 11.5f * s, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var fSmallBold = new Font(fontFam, 11.5f * s, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var fMono = new Font("Consolas", 11f * s, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var fMonoBold = new Font("Consolas", 11f * s, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var sfLeft = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            using (var sfCenter = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            {
                // =========================================================================
                // 1. HEADER: Brand Icon + Title + Loopback + Close
                // =========================================================================
                hits.Add(new HitTarget { Id = "drag_header", Rect = rect(0, 0, LogicalWidth - 46f, 64f), HandCursor = false });

                DrawBrandAppIcon(g, rect(18, 16, 36, 36), sw(8.5f));

                RectangleF titleRect = rect(64, 14, 224, 21);
                using (var bInk = new SolidBrush(InkPrimary))
                    g.DrawString(st.IsDevBuild ? "Gamepadly Link [Dev]" : "Gamepadly Link", fHeaderTitle, bInk, titleRect, sfLeft);

                using (var bSec = new SolidBrush(InkSecondary))
                    g.DrawString("127.0.0.1:5178", fMono, bSec, rect(64, 37, 180, 16), sfLeft);

                RectangleF closeRect = rect(304, 21, 26, 26);
                hits.Add(new HitTarget { Id = "close", Rect = closeRect, HandCursor = true });
                if (hoveredId == "close")
                {
                    using (var bHov = new SolidBrush(HoverSoft)) g.FillEllipse(bHov, closeRect);
                }
                DrawCloseGlyph(g, closeRect, hoveredId == "close" ? InkPrimary : InkMuted, s);

                // =========================================================================
                // 2. SINGLE STATUS MODULE (Subtle #F2F2F7 Card — only place showing 4ch)
                // =========================================================================
                RectangleF statusCard = rect(18, 66, 312, 72);
                FillRoundedRect(g, statusCard, sw(12), BgSubtle);

                bool isReady4ch = st.HasDevice && st.Channels >= 4;
                bool isStereo2ch = st.HasDevice && st.Channels > 0 && st.Channels < 4;

                Color dotColor = isReady4ch ? GreenDot : (isStereo2ch ? AmberDot : InkMuted);
                string statusText;
                if (isReady4ch && st.HasActiveStream)
                    statusText = T(st, "DualSense 触觉已连接", "DualSense Active");
                else if (isReady4ch)
                    statusText = T(st, "DualSense 已就绪", "DualSense Ready");
                else if (isStereo2ch)
                    statusText = T(st, "当前仅立体声输出", "Stereo Mode Only");
                else
                    statusText = T(st, "未检测到 DualSense", "No Controller Found");

                using (var bHalo = new SolidBrush(Color.FromArgb(42, dotColor)))
                    g.FillEllipse(bHalo, rect(30, 81, 14, 14));
                using (var bDot = new SolidBrush(dotColor))
                    g.FillEllipse(bDot, rect(33, 84, 8, 8));

                string badgeText = isReady4ch || isStereo2ch
                    ? (st.Channels + "ch · " + FormatKhz(st.SampleRate))
                    : "USB-C";
                Color badgeInk = isReady4ch ? GreenInk : (isStereo2ch ? AmberInk : InkSecondary);

                SizeF badgeSz = g.MeasureString(badgeText, fMonoBold, new SizeF(10000f, 1000f), sfCenter);
                float badgeW = badgeSz.Width + sw(14);
                RectangleF badgeRect = new RectangleF(sx(318) - badgeW, sy(78), badgeW, sw(20));
                FillRoundedRect(g, badgeRect, sw(10), BgWhite);
                using (var bBadgeInk = new SolidBrush(badgeInk))
                    g.DrawString(badgeText, fMonoBold, bBadgeInk, badgeRect, sfCenter);

                RectangleF statusTextRect = new RectangleF(sx(50), sy(78), Math.Max(sw(40), badgeRect.Left - sx(56)), sw(20));
                using (var bInk = new SolidBrush(InkPrimary))
                    g.DrawString(statusText, fStatusTitle, bInk, statusTextRect, sfLeft);

                // Device endpoint name + subtle refresh button
                RectangleF refreshRect = rect(294, 104, 24, 24);
                hits.Add(new HitTarget { Id = "refresh", Rect = refreshRect, HandCursor = true });
                if (hoveredId == "refresh")
                {
                    FillRoundedRect(g, refreshRect, sw(7), HoverStrong);
                }
                DrawRefreshGlyph(g, refreshRect, hoveredId == "refresh" ? BrandBlue : InkSecondary, s);

                string epSub = st.HasDevice && !string.IsNullOrWhiteSpace(st.DeviceName)
                    ? st.DeviceName
                    : T(st, "请通过 USB-C 连接 PS5 手柄", "Connect PS5 DualSense via USB-C");
                RectangleF epRect = new RectangleF(sx(30), sy(107), refreshRect.Left - sx(36), sw(18));
                using (var bSec = new SolidBrush(InkSecondary))
                    g.DrawString(epSub, fSmall, bSec, epRect, sfLeft);

                // =========================================================================
                // 3. TWO CLEAN ACTION BUTTONS (Primary Blue + Secondary Outline)
                // =========================================================================
                RectangleF primaryBtn = rect(18, 150, 151, 36);
                hits.Add(new HitTarget { Id = "open_tester", Rect = primaryBtn, HandCursor = true });
                FillRoundedRect(g, primaryBtn, sw(10), hoveredId == "open_tester" ? BrandBlueHover : BrandBlue);
                using (var bWhite = new SolidBrush(Color.White))
                    g.DrawString(T(st, "打开在线测试台", "Open Web Tester"), fBtn, bWhite, primaryBtn, sfCenter);

                RectangleF secondaryBtn = rect(179, 150, 151, 36);
                hits.Add(new HitTarget { Id = "open_sound", Rect = secondaryBtn, HandCursor = true });
                Color secBg = isStereo2ch
                    ? (hoveredId == "open_sound" ? Color.FromArgb(255, 236, 210) : AmberSoft)
                    : (hoveredId == "open_sound" ? HoverSoft : BgWhite);
                Color secBorder = isStereo2ch ? AmberBorder : BorderHairline;
                Color secInk = isStereo2ch ? AmberInk : InkPrimary;
                FillRoundedRect(g, secondaryBtn, sw(10), secBg);
                DrawRoundedRect(g, secondaryBtn, sw(10), secBorder, Math.Max(1f, s));
                using (var bSecBtn = new SolidBrush(secInk))
                    g.DrawString(T(st, "Windows 声音面板", "Sound Panel"), fBtnRegular, bSecBtn, secondaryBtn, sfCenter);

                // =========================================================================
                // 4. PREFERENCES, AUTHORIZED SITES & UPDATES (Clean aligned 38px rows)
                // =========================================================================
                DrawLine(g, sx(18), sy(200), sx(330), sy(200), BorderHairline, Math.Max(1f, s));

                // Row 1 (y=208): Language Selector
                using (var bInk = new SolidBrush(InkPrimary))
                    g.DrawString(T(st, "界面语言", "Language"), fBody, bInk, rect(18, 208, 130, 36), sfLeft);

                string langDisplay;
                if (string.Equals(st.LanguageMode, AppSettings.LangZh, StringComparison.OrdinalIgnoreCase))
                    langDisplay = "简体中文";
                else if (string.Equals(st.LanguageMode, AppSettings.LangEn, StringComparison.OrdinalIgnoreCase))
                    langDisplay = "English";
                else
                    langDisplay = T(st, "跟随系统", "System");

                SizeF langTextSz = g.MeasureString(langDisplay, fSmall, new SizeF(10000f, 1000f), sfLeft);
                float langBtnW = Math.Max(sw(106), Math.Min(sw(164), langTextSz.Width + sw(36)));
                RectangleF langBtnRect = new RectangleF(sx(330) - langBtnW, sy(212), langBtnW, sw(28));
                hits.Add(new HitTarget { Id = "open_lang_picker", Rect = langBtnRect, HandCursor = true });

                bool langHovered = (hoveredId == "open_lang_picker");
                FillRoundedRect(g, langBtnRect, sw(8), langHovered ? HoverStrong : BgSubtle);
                DrawRoundedRect(g, langBtnRect, sw(8), BorderHairline, Math.Max(1f, s));

                RectangleF langTextRect = new RectangleF(langBtnRect.X + sw(10), langBtnRect.Y, langBtnRect.Width - sw(26), langBtnRect.Height);
                using (var bInk = new SolidBrush(InkPrimary))
                    g.DrawString(langDisplay, fSmall, bInk, langTextRect, sfLeft);

                DrawDropdownChevrons(g, new RectangleF(langBtnRect.Right - sw(18), langBtnRect.Y + sw(6), sw(10), sw(16)), langHovered ? InkPrimary : InkSecondary, s);

                // Row 2 (y=246): Sync Controller Speaker with Windows System Volume
                RectangleF syncRowHit = rect(18, 246, 312, 36);
                hits.Add(new HitTarget { Id = "toggle_sync_volume", Rect = syncRowHit, HandCursor = true });
                using (var bInk = new SolidBrush(InkPrimary))
                    g.DrawString(T(st, "手柄喇叭跟随系统音量", "Sync Speaker with System"), fBody, bInk, rect(18, 246, 260, 36), sfLeft);

                DrawToggleSwitch(g, rect(292, 253, 38, 22), st.SyncSystemVolume, s);

                // Row 3 (y=284): Auto-check on Startup toggle
                RectangleF autoRowHit = rect(18, 284, 312, 36);
                hits.Add(new HitTarget { Id = "toggle_auto_update", Rect = autoRowHit, HandCursor = true });
                using (var bInk = new SolidBrush(InkPrimary))
                    g.DrawString(T(st, "启动时自动检查更新", "Auto-check Updates"), fBody, bInk, rect(18, 284, 236, 36), sfLeft);

                DrawToggleSwitch(g, rect(292, 291, 38, 22), st.AutoCheckUpdates, s);

                // Row 4 (y=322): Authorized Third-Party Sites (protocol/v1.1)
                int siteCount = st.AuthorizedOrigins != null ? st.AuthorizedOrigins.Count : 0;
                RectangleF sitesRowHit = rect(18, 322, 312, 36);
                hits.Add(new HitTarget { Id = "open_sites_view", Rect = sitesRowHit, HandCursor = true });
                using (var bInk = new SolidBrush(InkPrimary))
                    g.DrawString(T(st, "已授权网站", "Authorized Sites"), fBody, bInk, rect(18, 322, 160, 36), sfLeft);

                string sitesBtnText;
                if (siteCount == 0)
                    sitesBtnText = T(st, "仅官方站点", "Official Only");
                else
                    sitesBtnText = string.Format(T(st, "{0} 个第三方", siteCount == 1 ? "{0} site" : "{0} sites"), siteCount);

                Font sitesBtnFont = siteCount > 0 ? fSmallBold : fSmall;
                SizeF sitesTextSz = g.MeasureString(sitesBtnText, sitesBtnFont, new SizeF(10000f, 1000f), sfLeft);
                float sitesBtnW = Math.Max(sw(106), Math.Min(sw(164), sitesTextSz.Width + sw(32)));
                RectangleF sitesBtnRect = new RectangleF(sx(330) - sitesBtnW, sy(326), sitesBtnW, sw(28));

                bool sitesHovered = (hoveredId == "open_sites_view");
                Color sitesBg = siteCount > 0
                    ? (sitesHovered ? BrandBlueSoftHover : BrandBlueSoft)
                    : (sitesHovered ? HoverStrong : BgSubtle);
                Color sitesBorder = siteCount > 0 ? Color.FromArgb(196, 223, 255) : BorderHairline;
                Color sitesInk = siteCount > 0 ? BrandBlue : InkSecondary;

                FillRoundedRect(g, sitesBtnRect, sw(8), sitesBg);
                DrawRoundedRect(g, sitesBtnRect, sw(8), sitesBorder, Math.Max(1f, s));

                RectangleF sitesTextRect = new RectangleF(sitesBtnRect.X + sw(10), sitesBtnRect.Y, sitesBtnRect.Width - sw(24), sitesBtnRect.Height);
                using (var bSites = new SolidBrush(sitesInk))
                    g.DrawString(sitesBtnText, sitesBtnFont, bSites, sitesTextRect, sfLeft);

                DrawRightChevron(g, new RectangleF(sitesBtnRect.Right - sw(16), sitesBtnRect.Y + sw(7), sw(8), sw(14)), sitesInk, s);

                // Row 5 (y=360): Version & Check / Install Update Button
                string verLabel = T(st, "当前版本", "Version");
                SizeF verLabelSz = g.MeasureString(verLabel, fBody, new SizeF(10000f, 1000f), sfLeft);
                using (var bInk = new SolidBrush(InkPrimary))
                    g.DrawString(verLabel, fBody, bInk, rect(18, 360, 96, 36), sfLeft);

                string curVerText = "v" + (st.AppVersion ?? SecurityPolicy.AppVersion);
                using (var bMuted = new SolidBrush(InkMuted))
                    g.DrawString(curVerText, fMono, bMuted, new RectangleF(sx(18) + verLabelSz.Width + sw(6), sy(361), sw(86), sw(34)), sfLeft);

                bool updInteractive = st.UpdateState != PopoverUpdateState.Checking && st.UpdateState != PopoverUpdateState.Downloading;
                string updBtnText;
                Color updBtnBg, updBtnBorder, updBtnInk;
                Font updBtnFont = fSmall;

                if (st.UpdateState == PopoverUpdateState.Checking)
                {
                    updBtnText = T(st, "检查中…", "Checking…");
                    updBtnBg = BgSubtle;
                    updBtnBorder = BorderHairline;
                    updBtnInk = InkMuted;
                }
                else if (st.UpdateState == PopoverUpdateState.Downloading)
                {
                    updBtnText = T(st, "下载中…", "Downloading…");
                    updBtnBg = BrandBlueSoft;
                    updBtnBorder = BrandBlueSoft;
                    updBtnInk = BrandBlue;
                }
                else if (st.UpdateState == PopoverUpdateState.UpdateAvailable && !string.IsNullOrEmpty(st.AvailableVersion))
                {
                    updBtnText = string.Format(T(st, "更新 v{0}", "Update v{0}"), st.AvailableVersion);
                    updBtnBg = (hoveredId == "check_update") ? BrandBlueHover : BrandBlue;
                    updBtnBorder = updBtnBg;
                    updBtnInk = Color.White;
                    updBtnFont = fSmallBold;
                }
                else
                {
                    updBtnText = T(st, "检查更新", "Check Updates");
                    updBtnBg = (hoveredId == "check_update") ? HoverStrong : BgSubtle;
                    updBtnBorder = BorderHairline;
                    updBtnInk = InkPrimary;
                }

                float updBtnW = Math.Max(sw(106), g.MeasureString(updBtnText, updBtnFont, new SizeF(10000f, 1000f), sfCenter).Width + sw(22));
                RectangleF updBtnRect = new RectangleF(sx(330) - updBtnW, sy(364), updBtnW, sw(28));
                if (updInteractive)
                {
                    hits.Add(new HitTarget { Id = "check_update", Rect = updBtnRect, HandCursor = true });
                }
                FillRoundedRect(g, updBtnRect, sw(8), updBtnBg);
                DrawRoundedRect(g, updBtnRect, sw(8), updBtnBorder, Math.Max(1f, s));
                using (var bUpd = new SolidBrush(updBtnInk))
                    g.DrawString(updBtnText, updBtnFont, bUpd, updBtnRect, sfCenter);

                // =========================================================================
                // 5. BOTTOM FOOTER: Single Clean Quit Action
                // =========================================================================
                DrawLine(g, sx(18), sy(404), sx(330), sy(404), BorderHairline, Math.Max(1f, s));

                string quitLabel = T(st, "退出 Gamepadly Link", "Quit Gamepadly Link");
                RectangleF quitRect = rect(18, 412, 312, 28);
                hits.Add(new HitTarget { Id = "quit", Rect = quitRect, HandCursor = true });
                if (hoveredId == "quit")
                {
                    FillRoundedRect(g, quitRect, sw(8), QuitHoverBg);
                }
                using (var bQuit = new SolidBrush(hoveredId == "quit" ? QuitHoverInk : InkSecondary))
                    g.DrawString(quitLabel, fSmall, bQuit, quitRect, sfCenter);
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

        private static List<HitTarget> RenderSitesView(
            Graphics g,
            PopoverViewState st,
            float scale,
            float originX,
            float originY,
            string hoveredId,
            bool forPreviewExport)
        {
            var hits = new List<HitTarget>();

            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = forPreviewExport
                ? TextRenderingHint.AntiAliasGridFit
                : TextRenderingHint.ClearTypeGridFit;

            float s = scale;
            Func<float, float> sx = (v) => originX + v * s;
            Func<float, float> sy = (v) => originY + v * s;
            Func<float, float> sw = (v) => v * s;
            Func<float, float, float, float, RectangleF> rect = (x, y, w, h) => new RectangleF(sx(x), sy(y), sw(w), sw(h));

            RectangleF rootRect = rect(0, 0, LogicalWidth, LogicalHeight);
            using (var bgBrush = new SolidBrush(BgWhite)) g.FillRectangle(bgBrush, rootRect);

            string fontFam = UiFontFamily(st.IsZh);
            using (var fTitle = new Font(fontFam, 14f * s, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var fBack = new Font(fontFam, 12f * s, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var fSmall = new Font(fontFam, 11.5f * s, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var fSmallBold = new Font(fontFam, 11.5f * s, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var fTiny = new Font(fontFam, 10.5f * s, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var fTinyBold = new Font(fontFam, 10.5f * s, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var fMono = new Font("Consolas", 11.5f * s, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var fMonoBold = new Font("Consolas", 11.5f * s, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var sfLeft = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            using (var sfCenter = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            using (var sfWrapCenter = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                // Header
                hits.Add(new HitTarget { Id = "drag_header", Rect = rect(88, 0, LogicalWidth - 134f, 56f), HandCursor = false });

                RectangleF backRect = rect(14, 15, 68, 28);
                hits.Add(new HitTarget { Id = "sites_back", Rect = backRect, HandCursor = true });
                if (hoveredId == "sites_back")
                {
                    FillRoundedRect(g, backRect, sw(8), HoverSoft);
                }
                DrawLeftChevron(g, new RectangleF(backRect.X + sw(8), backRect.Y + sw(7), sw(8), sw(14)), BrandBlue, s);
                using (var bBlue = new SolidBrush(BrandBlue))
                    g.DrawString(T(st, "返回", "Back"), fBack, bBlue, new RectangleF(backRect.X + sw(18), backRect.Y, backRect.Width - sw(20), backRect.Height), sfLeft);

                using (var bInk = new SolidBrush(InkPrimary))
                    g.DrawString(T(st, "已授权网站", "Authorized Sites"), fTitle, bInk, rect(86, 15, 176, 28), sfCenter);

                RectangleF closeRect = rect(304, 16, 26, 26);
                hits.Add(new HitTarget { Id = "close", Rect = closeRect, HandCursor = true });
                if (hoveredId == "close")
                {
                    using (var bHov = new SolidBrush(HoverSoft)) g.FillEllipse(bHov, closeRect);
                }
                DrawCloseGlyph(g, closeRect, hoveredId == "close" ? InkPrimary : InkMuted, s);

                DrawLine(g, sx(18), sy(56), sx(330), sy(56), BorderHairline, Math.Max(1f, s));

                // Built-in Official Site card
                RectangleF officialCard = rect(18, 66, 312, 46);
                FillRoundedRect(g, officialCard, sw(10), BgSubtle);

                string builtInBadge = T(st, "内置官方", "Built-in");
                SizeF biSz = g.MeasureString(builtInBadge, fTinyBold, new SizeF(10000f, 1000f), sfCenter);
                float biW = biSz.Width + sw(14);
                RectangleF biRect = new RectangleF(sx(318) - biW, sy(79), biW, sw(20));
                FillRoundedRect(g, biRect, sw(10), GreenSoft);
                using (var bGreen = new SolidBrush(GreenInk))
                    g.DrawString(builtInBadge, fTinyBold, bGreen, biRect, sfCenter);

                float offTextW = biRect.Left - sx(34);
                using (var bInk = new SolidBrush(InkPrimary))
                    g.DrawString("https://gamepadly.com", fMonoBold, bInk, new RectangleF(sx(28), sy(72), offTextW, sw(17)), sfLeft);
                using (var bSec = new SolidBrush(InkSecondary))
                    g.DrawString(T(st, "官方主站（始终免确认放行）", "Official origin (always trusted)"), fTiny, bSec, new RectangleF(sx(28), sy(91), offTextW, sw(15)), sfLeft);

                // Section label + paging controls if needed
                List<AuthorizedOriginEntry> list = st.AuthorizedOrigins ?? new List<AuthorizedOriginEntry>();
                int total = list.Count;
                int maxOffset = Math.Max(0, total - VisibleSiteRows);
                int offset = Math.Max(0, Math.Min(st.SitesScrollOffset, maxOffset));

                using (var bMuted = new SolidBrush(InkMuted))
                {
                    string secHeader = string.Format(T(st, "第三方授权（{0}）", "Third-Party Access ({0})"), total);
                    g.DrawString(secHeader, fTinyBold, bMuted, rect(18, 122, 200, 18), sfLeft);
                }

                if (total > VisibleSiteRows)
                {
                    int endIdx = Math.Min(total, offset + VisibleSiteRows);
                    string pageLabel = (offset + 1) + "-" + endIdx + " / " + total;
                    using (var bMuted = new SolidBrush(InkMuted))
                        g.DrawString(pageLabel, fTiny, bMuted, rect(216, 122, 68, 18), sfCenter);

                    RectangleF upRect = rect(286, 121, 20, 20);
                    RectangleF dnRect = rect(310, 121, 20, 20);
                    if (offset > 0)
                    {
                        hits.Add(new HitTarget { Id = "sites_scroll_up", Rect = upRect, HandCursor = true });
                        FillRoundedRect(g, upRect, sw(6), hoveredId == "sites_scroll_up" ? HoverStrong : BgSubtle);
                        using (var bInk = new SolidBrush(InkPrimary)) g.DrawString("▲", fTiny, bInk, upRect, sfCenter);
                    }
                    else
                    {
                        FillRoundedRect(g, upRect, sw(6), BgSubtle);
                        using (var bDis = new SolidBrush(BorderHairline)) g.DrawString("▲", fTiny, bDis, upRect, sfCenter);
                    }

                    if (offset < maxOffset)
                    {
                        hits.Add(new HitTarget { Id = "sites_scroll_down", Rect = dnRect, HandCursor = true });
                        FillRoundedRect(g, dnRect, sw(6), hoveredId == "sites_scroll_down" ? HoverStrong : BgSubtle);
                        using (var bInk = new SolidBrush(InkPrimary)) g.DrawString("▼", fTiny, bInk, dnRect, sfCenter);
                    }
                    else
                    {
                        FillRoundedRect(g, dnRect, sw(6), BgSubtle);
                        using (var bDis = new SolidBrush(BorderHairline)) g.DrawString("▼", fTiny, bDis, dnRect, sfCenter);
                    }
                }

                // Site list or empty state
                if (total == 0)
                {
                    RectangleF emptyCard = rect(18, 152, 312, 118);
                    FillRoundedRect(g, emptyCard, sw(12), BgSubtle);
                    using (var bInk = new SolidBrush(InkPrimary))
                        g.DrawString(T(st, "暂无已授权的第三方网站", "No third-party sites authorized"), fSmallBold, bInk, rect(30, 174, 288, 22), sfCenter);
                    using (var bSec = new SolidBrush(InkSecondary))
                        g.DrawString(
                            T(st, "当外部网站或本地开发页面首次请求连接时，\nGamepadly Link 会弹出托盘确认窗。",
                              "When an external site or local dev server requests\naccess, Gamepadly Link will prompt in the tray."),
                            fTiny,
                            bSec,
                            rect(30, 200, 288, 44),
                            sfWrapCenter
                        );
                }
                else
                {
                    float rowY = 148f;
                    const float rowH = 54f;
                    const float rowGap = 6f;

                    int visibleCount = Math.Min(VisibleSiteRows, total - offset);
                    for (int i = 0; i < visibleCount; i++)
                    {
                        AuthorizedOriginEntry entry = list[offset + i];
                        RectangleF rowRect = rect(18, rowY, 312, rowH);
                        FillRoundedRect(g, rowRect, sw(10), BgWhite);
                        DrawRoundedRect(g, rowRect, sw(10), BorderHairline, Math.Max(1f, s));

                        string revokeId = "revoke_origin:" + entry.Origin;
                        RectangleF revokeRect = rect(264, rowY + 14f, 56, 26);
                        hits.Add(new HitTarget { Id = revokeId, Rect = revokeRect, HandCursor = true });

                        bool revHover = (hoveredId == revokeId);
                        FillRoundedRect(g, revokeRect, sw(7), revHover ? QuitHoverBg : BgSubtle);
                        DrawRoundedRect(g, revokeRect, sw(7), revHover ? Color.FromArgb(255, 196, 194) : BorderHairline, Math.Max(1f, s));
                        using (var bRev = new SolidBrush(revHover ? QuitHoverInk : InkPrimary))
                            g.DrawString(T(st, "撤销", "Revoke"), fTinyBold, bRev, revokeRect, sfCenter);

                        // Full origin tooltip target across left side of row
                        RectangleF originRect = new RectangleF(sx(28), sy(rowY + 8f), revokeRect.Left - sx(34), sw(18));
                        hits.Add(new HitTarget { Id = "site_info:" + entry.Origin, Rect = originRect, HandCursor = false, Tooltip = entry.Origin });

                        using (var bInk = new SolidBrush(InkPrimary))
                            g.DrawString(entry.Origin, fMono, bInk, originRect, sfLeft);

                        // Status pills below Origin
                        float pillX = sx(28);
                        float pillY = sy(rowY + 30f);

                        string scopeText = entry.IsRemembered
                            ? T(st, "已记住", "Saved")
                            : T(st, "仅本次", "This session");
                        Color scopeBg = entry.IsRemembered ? BrandBlueSoft : BgSubtle;
                        Color scopeInk = entry.IsRemembered ? BrandBlue : InkSecondary;
                        pillX = DrawMiniPill(g, pillX, pillY, scopeText, fTiny, scopeBg, scopeInk, s) + sw(6);

                        if (entry.IsLocalDev)
                        {
                            pillX = DrawMiniPill(g, pillX, pillY, T(st, "本地开发", "Local Dev"), fTiny, AmberSoft, AmberInk, s) + sw(6);
                        }

                        if (!string.IsNullOrEmpty(st.ActiveStreamOrigin) &&
                            string.Equals(st.ActiveStreamOrigin, entry.Origin, StringComparison.Ordinal))
                        {
                            DrawMiniPill(g, pillX, pillY, T(st, "连接中", "Active"), fTinyBold, GreenSoft, GreenInk, s);
                        }

                        rowY += rowH + rowGap;
                    }
                }

                // Footer
                DrawLine(g, sx(18), sy(404), sx(330), sy(404), BorderHairline, Math.Max(1f, s));

                RectangleF footerRect = rect(18, 412, 312, 28);
                if (total > 0)
                {
                    hits.Add(new HitTarget { Id = "revoke_all_origins", Rect = footerRect, HandCursor = true });
                    if (hoveredId == "revoke_all_origins")
                    {
                        FillRoundedRect(g, footerRect, sw(8), QuitHoverBg);
                    }
                    using (var bRevAll = new SolidBrush(hoveredId == "revoke_all_origins" ? QuitHoverInk : InkSecondary))
                        g.DrawString(T(st, "撤销全部第三方授权", "Revoke All Third-Party Sites"), fSmall, bRevAll, footerRect, sfCenter);
                }
                else
                {
                    hits.Add(new HitTarget { Id = "sites_back", Rect = footerRect, HandCursor = true });
                    if (hoveredId == "sites_back")
                    {
                        FillRoundedRect(g, footerRect, sw(8), HoverSoft);
                    }
                    using (var bBackFooter = new SolidBrush(BrandBlue))
                        g.DrawString(T(st, "返回控制面板", "Back to Control Panel"), fSmall, bBackFooter, footerRect, sfCenter);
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

        private static float DrawMiniPill(Graphics g, float x, float y, string text, Font font, Color bg, Color fg, float s)
        {
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            {
                SizeF sz = g.MeasureString(text, font, new SizeF(10000f, 1000f), sf);
                float w = sz.Width + 10f * s;
                float h = 16f * s;
                RectangleF r = new RectangleF(x, y, w, h);
                FillRoundedRect(g, r, 8f * s, bg);
                using (var b = new SolidBrush(fg)) g.DrawString(text, font, b, r, sf);
                return r.Right;
            }
        }

        private static void DrawToggleSwitch(Graphics g, RectangleF track, bool isOn, float s)
        {
            FillRoundedRect(g, track, 11f * s, isOn ? GreenDot : BorderHairline);
            float knobD = 18f * s;
            float knobX = isOn ? (track.Right - knobD - 2f * s) : (track.Left + 2f * s);
            RectangleF knobRect = new RectangleF(knobX, track.Y + 2f * s, knobD, knobD);
            using (var bKnobShadow = new SolidBrush(Color.FromArgb(24, 0, 0, 0)))
                g.FillEllipse(bKnobShadow, new RectangleF(knobRect.X, knobRect.Y + 1f * s, knobRect.Width, knobRect.Height));
            using (var bWhite = new SolidBrush(Color.White))
                g.FillEllipse(bWhite, knobRect);
        }

        /// <summary>
        /// Renders a crisp edge-to-edge 2x Retina PNG using the exact live GDI+ renderer,
        /// with no baked shadow so web/docs containers apply clean native CSS elevation.
        /// </summary>
        public static void RenderPreviewPng(string outputPath, bool isZh)
        {
            const float scale = 2.0f;
            int panelW = (int)Math.Round(LogicalWidth * scale);
            int panelH = (int)Math.Round(LogicalHeight * scale);

            var showcase = new PopoverViewState
            {
                IsZh = isZh,
                LanguageMode = isZh ? AppSettings.LangZh : AppSettings.LangEn,
                SyncSystemVolume = true,
                AutoCheckUpdates = true,
                AppVersion = SecurityPolicy.AppVersion,
                IsDevBuild = false,
                HasDevice = true,
                Channels = 4,
                SampleRate = 48000,
                DeviceName = "Speakers (DualSense Wireless Controller)",
                HasActiveStream = true,
                ActiveStreamOrigin = "https://gamepadly.com",
                AuthorizedOrigins = new List<AuthorizedOriginEntry>(),
                ShowingSitesView = false,
                SitesScrollOffset = 0,
                UpdateState = PopoverUpdateState.Idle,
                AvailableVersion = ""
            };

            string dir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            using (var bmp = new Bitmap(panelW, panelH, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(BgWhite);
                Render(g, showcase, scale, 0f, 0f, null, true);
                bmp.Save(outputPath, ImageFormat.Png);
            }
        }

        public static void RenderSitesPreviewPng(string outputPath, bool isZh)
        {
            const float scale = 2.0f;
            int panelW = (int)Math.Round(LogicalWidth * scale);
            int panelH = (int)Math.Round(LogicalHeight * scale);

            var showcase = new PopoverViewState
            {
                IsZh = isZh,
                LanguageMode = isZh ? AppSettings.LangZh : AppSettings.LangEn,
                SyncSystemVolume = true,
                AutoCheckUpdates = true,
                AppVersion = SecurityPolicy.AppVersion,
                IsDevBuild = false,
                HasDevice = true,
                Channels = 4,
                SampleRate = 48000,
                DeviceName = "Speakers (DualSense Wireless Controller)",
                HasActiveStream = true,
                ActiveStreamOrigin = "https://gamepadly.github.io",
                AuthorizedOrigins = new List<AuthorizedOriginEntry>
                {
                    new AuthorizedOriginEntry { Origin = "https://gamepadly.github.io", IsRemembered = true, IsLocalDev = false },
                    new AuthorizedOriginEntry { Origin = "http://127.0.0.1:5173", IsRemembered = true, IsLocalDev = true },
                    new AuthorizedOriginEntry { Origin = "https://demo.example.dev", IsRemembered = false, IsLocalDev = false }
                },
                ShowingSitesView = true,
                SitesScrollOffset = 0,
                UpdateState = PopoverUpdateState.Idle,
                AvailableVersion = ""
            };

            string dir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            using (var bmp = new Bitmap(panelW, panelH, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(BgWhite);
                Render(g, showcase, scale, 0f, 0f, null, true);
                bmp.Save(outputPath, ImageFormat.Png);
            }
        }

        private static string FormatKhz(int sampleRate)
        {
            if (sampleRate <= 0) return "48 kHz";
            if (sampleRate % 1000 == 0) return (sampleRate / 1000) + " kHz";
            return (sampleRate / 1000.0).ToString("0.0") + " kHz";
        }

        private static void DrawLine(Graphics g, float x1, float y1, float x2, float y2, Color color, float width)
        {
            using (var p = new Pen(color, width)) g.DrawLine(p, x1, y1, x2, y2);
        }

        internal static void FillRoundedRect(Graphics g, RectangleF r, float radius, Color color)
        {
            using (GraphicsPath path = RoundedRect(r, radius))
            using (var b = new SolidBrush(color))
            {
                g.FillPath(b, path);
            }
        }

        internal static void DrawRoundedRect(Graphics g, RectangleF r, float radius, Color color, float width)
        {
            using (GraphicsPath path = RoundedRect(r, radius))
            using (var p = new Pen(color, width))
            {
                g.DrawPath(p, path);
            }
        }

        private static GraphicsPath RoundedRect(RectangleF r, float radius)
        {
            var path = new GraphicsPath();
            float d = Math.Min(radius * 2f, Math.Min(r.Width, r.Height));
            if (d <= 0.5f)
            {
                path.AddRectangle(r);
                return path;
            }
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        /// <summary>
        /// Draws the official Gamepadly v5.1 blue squircle app icon directly from exact 512x512 coordinates.
        /// </summary>
        internal static void DrawBrandAppIcon(Graphics g, RectangleF dst, float cornerRadius)
        {
            FillRoundedRect(g, dst, cornerRadius, BrandBlue);

            float fx = dst.Width / 512f;
            float fy = dst.Height / 512f;
            Func<float, float, PointF> pt = (x, y) => new PointF(dst.X + x * fx, dst.Y + y * fy);

            using (var body = new GraphicsPath(FillMode.Alternate))
            {
                body.AddPolygon(new[]
                {
                    pt(220, 178), pt(220, 200), pt(264, 200), pt(264, 178),
                    pt(330, 178), pt(330, 200), pt(352, 200), pt(352, 222),
                    pt(374, 222), pt(374, 266), pt(396, 266), pt(396, 376),
                    pt(374, 376), pt(374, 398), pt(308, 398), pt(308, 354),
                    pt(286, 354), pt(286, 332), pt(198, 332), pt(198, 354),
                    pt(176, 354), pt(176, 398), pt(110, 398), pt(110, 376),
                    pt(88, 376), pt(88, 266), pt(110, 266), pt(110, 222),
                    pt(132, 222), pt(132, 200), pt(154, 200), pt(154, 178)
                });
                body.AddPolygon(new[]
                {
                    pt(198, 244), pt(176, 244), pt(176, 266), pt(154, 266),
                    pt(154, 288), pt(176, 288), pt(176, 310), pt(198, 310),
                    pt(198, 288), pt(220, 288), pt(220, 266), pt(198, 266)
                });
                body.AddPolygon(new[]
                {
                    pt(330, 288), pt(330, 266), pt(308, 266), pt(308, 244),
                    pt(286, 244), pt(286, 266), pt(264, 266), pt(264, 288),
                    pt(286, 288), pt(286, 310), pt(308, 310), pt(308, 288)
                });
                body.AddRectangle(new RectangleF(dst.X + 286 * fx, dst.Y + 266 * fy, 22 * fx, 22 * fy));

                using (var bWhite = new SolidBrush(Color.White))
                {
                    g.FillPath(bWhite, body);
                    g.FillRectangle(bWhite, dst.X + 374 * fx, dst.Y + 156 * fy, 22 * fx, 22 * fy);
                    g.FillRectangle(bWhite, dst.X + 396 * fx, dst.Y + 134 * fy, 22 * fx, 22 * fy);
                    g.FillRectangle(bWhite, dst.X + 330 * fx, dst.Y + 112 * fy, 22 * fx, 44 * fy);
                    g.FillRectangle(bWhite, dst.X + 396 * fx, dst.Y + 200 * fy, 44 * fx, 22 * fy);
                }
            }
        }

        private static void DrawDropdownChevrons(Graphics g, RectangleF box, Color color, float s)
        {
            float cx = box.X + box.Width / 2f;
            float cy = box.Y + box.Height / 2f;
            using (var p = new Pen(color, 1.35f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                g.DrawLines(p, new[]
                {
                    new PointF(cx - 2.6f * s, cy - 1.6f * s),
                    new PointF(cx, cy - 4.0f * s),
                    new PointF(cx + 2.6f * s, cy - 1.6f * s)
                });
                g.DrawLines(p, new[]
                {
                    new PointF(cx - 2.6f * s, cy + 1.6f * s),
                    new PointF(cx, cy + 4.0f * s),
                    new PointF(cx + 2.6f * s, cy + 1.6f * s)
                });
            }
        }

        private static void DrawRightChevron(Graphics g, RectangleF box, Color color, float s)
        {
            float cx = box.X + box.Width / 2f;
            float cy = box.Y + box.Height / 2f;
            using (var p = new Pen(color, 1.45f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                g.DrawLines(p, new[]
                {
                    new PointF(cx - 2.0f * s, cy - 3.6f * s),
                    new PointF(cx + 2.0f * s, cy),
                    new PointF(cx - 2.0f * s, cy + 3.6f * s)
                });
            }
        }

        private static void DrawLeftChevron(Graphics g, RectangleF box, Color color, float s)
        {
            float cx = box.X + box.Width / 2f;
            float cy = box.Y + box.Height / 2f;
            using (var p = new Pen(color, 1.65f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                g.DrawLines(p, new[]
                {
                    new PointF(cx + 2.2f * s, cy - 4.0f * s),
                    new PointF(cx - 2.2f * s, cy),
                    new PointF(cx + 2.2f * s, cy + 4.0f * s)
                });
            }
        }

        internal static void DrawCloseGlyph(Graphics g, RectangleF box, Color color, float s)
        {
            float cx = box.X + box.Width / 2f;
            float cy = box.Y + box.Height / 2f;
            float d = 4.2f * s;
            using (var p = new Pen(color, 1.6f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawLine(p, cx - d, cy - d, cx + d, cy + d);
                g.DrawLine(p, cx + d, cy - d, cx - d, cy + d);
            }
        }

        private static void DrawRefreshGlyph(Graphics g, RectangleF box, Color color, float s)
        {
            float cx = box.X + box.Width / 2f;
            float cy = box.Y + box.Height / 2f;
            float r = 4.8f * s;
            using (var p = new Pen(color, 1.45f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                g.DrawArc(p, cx - r, cy - r, r * 2f, r * 2f, -55, 290);
                PointF tip = new PointF(cx + 3.4f * s, cy - 3.9f * s);
                g.DrawLines(p, new[]
                {
                    new PointF(tip.X - 3.0f * s, tip.Y - 0.5f * s),
                    tip,
                    new PointF(tip.X - 0.2f * s, tip.Y + 2.8f * s)
                });
            }
        }
    }

    internal sealed class TrayPopoverForm : Form
    {
        private const int WM_NCLBUTTONDOWN = 0x00A1;
        private const int HTCAPTION = 2;

        private readonly Func<PopoverViewState> _stateProvider;
        private readonly Action<string> _onAction;
        private readonly System.Windows.Forms.Timer _refreshTimer;
        private readonly ToolTip _toolTip;

        private List<TrayPopoverRenderer.HitTarget> _hits = new List<TrayPopoverRenderer.HitTarget>();
        private string _hoveredId;
        private string _lastTooltip;
        private float _scale = 1f;
        private int _lastDeactivateTick;
        private int _suppressAutoHideDepth;
        private bool _showingSitesView;
        private int _sitesScrollOffset;

        public TrayPopoverForm(Func<PopoverViewState> stateProvider, Action<string> onAction)
        {
            _stateProvider = stateProvider;
            _onAction = onAction;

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

            _toolTip = new ToolTip { InitialDelay = 450, ReshowDelay = 150, AutoPopDelay = 6000 };
            _refreshTimer = new System.Windows.Forms.Timer { Interval = 1500 };
            _refreshTimer.Tick += (s, e) =>
            {
                if (Visible) Invalidate();
            };

            UpdateScaledSize();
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

        public void BeginModalDialog() { _suppressAutoHideDepth++; }
        public void EndModalDialog() { if (_suppressAutoHideDepth > 0) _suppressAutoHideDepth--; }

        public void OpenSitesView()
        {
            _showingSitesView = true;
            _sitesScrollOffset = 0;
            _hoveredId = null;
            Invalidate();
        }

        public void CloseSitesView()
        {
            _showingSitesView = false;
            _sitesScrollOffset = 0;
            _hoveredId = null;
            _toolTip.SetToolTip(this, "");
            _lastTooltip = null;
            Invalidate();
        }

        public void UpdateScaledSize()
        {
            try
            {
                using (Graphics g = CreateGraphics())
                {
                    _scale = Math.Max(1f, g.DpiX / 96f);
                }
            }
            catch
            {
                _scale = 1f;
            }
            int w = (int)Math.Round(TrayPopoverRenderer.LogicalWidth * _scale);
            int h = (int)Math.Round(TrayPopoverRenderer.LogicalHeight * _scale);
            if (ClientSize.Width != w || ClientSize.Height != h)
            {
                ClientSize = new Size(w, h);
            }
        }

        public void ToggleFromTray(Point clickScreenPoint)
        {
            if (Visible)
            {
                HidePopover();
                return;
            }
            if (unchecked(Environment.TickCount - _lastDeactivateTick) < 250)
            {
                return;
            }
            ShowAtTrayIcon(clickScreenPoint);
        }

        /// <summary>
        /// Anchors the popover directly above (or beside) the clicked tray icon rather than pinning to the far corner.
        /// </summary>
        public void ShowAtTrayIcon(Point anchorScreenPoint)
        {
            UpdateScaledSize();
            Screen screen = Screen.FromPoint(anchorScreenPoint);
            Rectangle wa = screen.WorkingArea;
            Rectangle bounds = screen.Bounds;
            int gap = (int)Math.Round(10f * _scale);

            int x;
            int y;

            if (wa.Top > bounds.Top && anchorScreenPoint.Y <= wa.Top + gap)
            {
                x = anchorScreenPoint.X - Width / 2;
                y = wa.Top + gap;
            }
            else if (wa.Left > bounds.Left && anchorScreenPoint.X <= wa.Left + gap)
            {
                x = wa.Left + gap;
                y = anchorScreenPoint.Y - Height / 2;
            }
            else if (wa.Right < bounds.Right && anchorScreenPoint.X >= wa.Right - gap)
            {
                x = wa.Right - Width - gap;
                y = anchorScreenPoint.Y - Height / 2;
            }
            else
            {
                x = anchorScreenPoint.X - Width / 2;
                y = wa.Bottom - Height - gap;
            }

            if (x < wa.Left + gap) x = wa.Left + gap;
            if (x + Width > wa.Right - gap) x = wa.Right - Width - gap;
            if (y < wa.Top + gap) y = wa.Top + gap;
            if (y + Height > wa.Bottom - gap) y = wa.Bottom - Height - gap;

            ShowAtLocation(new Point(x, y));
        }

        public void ShowNearTray()
        {
            UpdateScaledSize();
            Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            int margin = (int)Math.Round(12f * _scale);
            int x = wa.Right - Width - margin;
            int y = wa.Bottom - Height - margin;
            if (x < wa.Left + margin) x = wa.Left + margin;
            if (y < wa.Top + margin) y = wa.Top + margin;
            ShowAtLocation(new Point(x, y));
        }

        private void ShowAtLocation(Point location)
        {
            Location = location;
            _hoveredId = null;
            if (!Visible) Show();
            NativeWin32.ApplyWin11RoundedWindow(Handle);
            Activate();
            BringToFront();
            _refreshTimer.Start();
            Invalidate();
        }

        public void HidePopover()
        {
            _refreshTimer.Stop();
            _hoveredId = null;
            _showingSitesView = false;
            _sitesScrollOffset = 0;
            _toolTip.SetToolTip(this, "");
            _lastTooltip = null;
            if (Visible) Hide();
        }

        public void RefreshView()
        {
            if (Visible) Invalidate();
        }

        public Point GetHitAnchorBottomLeft(string id)
        {
            for (int i = 0; i < _hits.Count; i++)
            {
                if (_hits[i].Id == id)
                {
                    return new Point((int)Math.Round(_hits[i].Rect.Left), (int)Math.Round(_hits[i].Rect.Bottom + 4f * _scale));
                }
            }
            return new Point(Width / 2, Height / 2);
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (_suppressAutoHideDepth > 0) return;
            _lastDeactivateTick = Environment.TickCount;
            HidePopover();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                if (_showingSitesView)
                {
                    CloseSitesView();
                }
                else
                {
                    HidePopover();
                }
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (!_showingSitesView) return;
            if (e.Delta > 0)
            {
                ScrollSites(-1);
            }
            else if (e.Delta < 0)
            {
                ScrollSites(1);
            }
        }

        private void ScrollSites(int delta)
        {
            PopoverViewState st = _stateProvider();
            int total = (st != null && st.AuthorizedOrigins != null) ? st.AuthorizedOrigins.Count : 0;
            int maxOffset = Math.Max(0, total - TrayPopoverRenderer.VisibleSiteRows);
            int next = Math.Max(0, Math.Min(_sitesScrollOffset + delta, maxOffset));
            if (next != _sitesScrollOffset)
            {
                _sitesScrollOffset = next;
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            PopoverViewState st = _stateProvider();
            st.ShowingSitesView = _showingSitesView;
            int total = st.AuthorizedOrigins != null ? st.AuthorizedOrigins.Count : 0;
            int maxOffset = Math.Max(0, total - TrayPopoverRenderer.VisibleSiteRows);
            if (_sitesScrollOffset > maxOffset) _sitesScrollOffset = maxOffset;
            st.SitesScrollOffset = _sitesScrollOffset;
            _hits = TrayPopoverRenderer.Render(e.Graphics, st, _scale, 0f, 0f, _hoveredId, false);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            TrayPopoverRenderer.HitTarget hit = FindHit(e.Location);
            string nextHover = (hit != null && hit.HandCursor) ? hit.Id : null;
            Cursor = (hit != null && hit.HandCursor) ? Cursors.Hand : Cursors.Default;

            string tip = (hit != null && !string.IsNullOrEmpty(hit.Tooltip)) ? hit.Tooltip : "";
            if (!string.Equals(tip, _lastTooltip ?? "", StringComparison.Ordinal))
            {
                _lastTooltip = tip;
                _toolTip.SetToolTip(this, tip);
            }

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

            if (hit.Id == "open_sites_view")
            {
                OpenSitesView();
                return;
            }

            if (hit.Id == "sites_back")
            {
                CloseSitesView();
                return;
            }

            if (hit.Id == "sites_scroll_up")
            {
                ScrollSites(-1);
                return;
            }

            if (hit.Id == "sites_scroll_down")
            {
                ScrollSites(1);
                return;
            }

            if (hit.HandCursor)
            {
                _onAction(hit.Id);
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
                _refreshTimer.Dispose();
                _toolTip.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
