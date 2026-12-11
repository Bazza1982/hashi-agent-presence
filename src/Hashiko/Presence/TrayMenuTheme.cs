using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Hashiko.Presence;

/// <summary>2026 Obsidian dark renderer and crisp vector 16x16 icon set for ContextMenuStrip.</summary>
internal static class TrayMenuTheme
{
    public static readonly Color SurfaceColor = Color.FromArgb(0x12, 0x16, 0x22);
    public static readonly Color BorderColor = Color.FromArgb(0x2A, 0x35, 0x4C);
    public static readonly Color HoverFill = Color.FromArgb(0x21, 0x2B, 0x40);
    public static readonly Color HoverBorder = Color.FromArgb(0x35, 0x46, 0x66);
    public static readonly Color SeparatorColor = Color.FromArgb(0x23, 0x2C, 0x3F);
    public static readonly Color TextColor = Color.FromArgb(0xF1, 0xF5, 0xFB);
    public static readonly Color MutedTextColor = Color.FromArgb(0x7D, 0x8B, 0xA5);
    public static readonly Color DangerTextColor = Color.FromArgb(0xFC, 0xA5, 0xA5);
    public static readonly Color AccentMint = Color.FromArgb(0x34, 0xD3, 0x99);
    public static readonly Color AccentSky = Color.FromArgb(0x7D, 0xD3, 0xFC);
    public static readonly Color IconDefault = Color.FromArgb(0xC8, 0xD3, 0xE6);

    private static readonly Font MenuFont = new("Segoe UI", 9.5f, FontStyle.Regular, GraphicsUnit.Point);
    private static readonly ObsidianMenuRenderer SharedRenderer = new();
    private static readonly Dictionary<string, Bitmap> IconCache = new(StringComparer.Ordinal);
    private static readonly string[] LeadingEmojiPrefixes =
    [
        "⏸", "▶", "🧸", "🎲", "🔊", "🔇", "🌐", "🔗", "❌", "📞", "🖥", "◧", "🪟", "📟", "☀", "🌙", "🌇", "🌅"
    ];

    public static string CleanLabel(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var trimmed = text.TrimStart();
        foreach (var prefix in LeadingEmojiPrefixes)
        {
            if (trimmed.StartsWith(prefix, StringComparison.Ordinal))
                return trimmed.Substring(prefix.Length).TrimStart('\uFE0F', ' ');
        }
        return text;
    }

    public static void ApplyTo(ContextMenuStrip menu)
    {
        menu.Renderer = SharedRenderer;
        menu.BackColor = SurfaceColor;
        menu.ForeColor = TextColor;
        menu.ShowImageMargin = true;
        menu.ShowCheckMargin = false;
        menu.Padding = new Padding(4, 6, 4, 6);
        menu.Font = MenuFont;
    }

    public static void StyleDropDown(ToolStripMenuItem parent)
    {
        if (parent.DropDown is ToolStripDropDownMenu dd)
        {
            dd.Renderer = SharedRenderer;
            dd.BackColor = SurfaceColor;
            dd.ForeColor = TextColor;
            dd.ShowImageMargin = true;
            dd.ShowCheckMargin = false;
            dd.Padding = new Padding(4, 6, 4, 6);
            dd.Font = MenuFont;
        }
    }

    public static Image Icon(string name, Color? strokeOverride = null)
    {
        var color = strokeOverride ?? IconDefault;
        var key = $"{name}:{color.ToArgb():X8}";
        if (IconCache.TryGetValue(key, out var cached)) return cached;

        var bmp = new Bitmap(16, 16, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Color.Transparent);

        using var pen = new Pen(color, 1.45f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        using var thinPen = new Pen(color, 1.25f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        using var fill = new SolidBrush(color);

        switch (name)
        {
            case "sparkle":
                g.FillEllipse(fill, 5.2f, 5.2f, 5.6f, 5.6f);
                g.DrawEllipse(thinPen, 2.5f, 2.5f, 11f, 11f);
                break;

            case "pause":
                g.DrawLine(pen, 5.5f, 3.2f, 5.5f, 12.8f);
                g.DrawLine(pen, 10.5f, 3.2f, 10.5f, 12.8f);
                break;

            case "play":
                g.DrawPolygon(pen, new[] { new PointF(4.8f, 3.0f), new PointF(12.6f, 8.0f), new PointF(4.8f, 13.0f) });
                break;

            case "hangup":
                g.DrawArc(pen, 2.0f, 5.5f, 12.0f, 8.0f, 200, 140);
                g.DrawLine(pen, 2.6f, 9.8f, 5.0f, 9.8f);
                g.DrawLine(pen, 11.0f, 9.8f, 13.4f, 9.8f);
                break;

            case "workbench":
                DrawRoundedRect(g, pen, 2.0f, 2.8f, 12.0f, 10.4f, 2.2f);
                g.DrawLine(thinPen, 2.2f, 6.0f, 13.8f, 6.0f);
                g.FillEllipse(fill, 3.8f, 3.9f, 1.3f, 1.3f);
                g.FillEllipse(fill, 6.0f, 3.9f, 1.3f, 1.3f);
                break;

            case "folder":
                g.DrawLines(pen, new[]
                {
                    new PointF(2.2f, 4.2f), new PointF(6.2f, 4.2f), new PointF(7.6f, 5.8f),
                    new PointF(13.8f, 5.8f), new PointF(13.8f, 12.6f), new PointF(2.2f, 12.6f), new PointF(2.2f, 4.2f)
                });
                break;

            case "mic-off":
                DrawRoundedRect(g, thinPen, 5.8f, 2.4f, 4.4f, 6.8f, 2.1f);
                g.DrawArc(thinPen, 3.8f, 4.6f, 8.4f, 6.6f, 10, 160);
                g.DrawLine(thinPen, 8.0f, 11.4f, 8.0f, 13.8f);
                g.DrawLine(pen, 2.5f, 2.5f, 13.5f, 13.5f);
                break;

            case "layout":
                DrawRoundedRect(g, pen, 2.2f, 2.6f, 11.6f, 10.8f, 2.0f);
                g.DrawLine(thinPen, 7.6f, 2.8f, 7.6f, 13.2f);
                g.DrawLine(thinPen, 7.6f, 8.2f, 13.6f, 8.2f);
                break;

            case "eye":
                g.DrawArc(pen, 1.6f, 4.0f, 12.8f, 8.0f, 195, 150);
                g.DrawArc(pen, 1.6f, 4.0f, 12.8f, 8.0f, 15, 150);
                g.DrawEllipse(thinPen, 6.1f, 6.1f, 3.8f, 3.8f);
                break;

            case "eye-off":
                g.DrawArc(thinPen, 1.8f, 4.2f, 12.4f, 7.6f, 200, 140);
                g.DrawArc(thinPen, 1.8f, 4.2f, 12.4f, 7.6f, 20, 140);
                g.DrawLine(pen, 2.6f, 2.6f, 13.4f, 13.4f);
                break;

            case "resize":
                g.DrawLine(pen, 3.2f, 12.8f, 12.8f, 3.2f);
                g.DrawLines(pen, new[] { new PointF(8.6f, 3.2f), new PointF(12.8f, 3.2f), new PointF(12.8f, 7.4f) });
                g.DrawLines(pen, new[] { new PointF(3.2f, 8.6f), new PointF(3.2f, 12.8f), new PointF(7.4f, 12.8f) });
                break;

            case "monitor":
                DrawRoundedRect(g, pen, 2.0f, 2.5f, 12.0f, 8.2f, 1.8f);
                g.DrawLine(pen, 8.0f, 10.8f, 8.0f, 13.4f);
                g.DrawLine(pen, 5.2f, 13.4f, 10.8f, 13.4f);
                break;

            case "pack":
                g.DrawEllipse(pen, 5.4f, 2.6f, 5.2f, 5.2f);
                g.DrawArc(pen, 2.8f, 9.0f, 10.4f, 7.6f, 195, 150);
                break;

            case "scene":
                g.DrawEllipse(pen, 5.2f, 5.2f, 5.6f, 5.6f);
                g.DrawLine(thinPen, 8.0f, 1.8f, 8.0f, 3.3f);
                g.DrawLine(thinPen, 8.0f, 12.7f, 8.0f, 14.2f);
                g.DrawLine(thinPen, 1.8f, 8.0f, 3.3f, 8.0f);
                g.DrawLine(thinPen, 12.7f, 8.0f, 14.2f, 8.0f);
                g.DrawLine(thinPen, 3.6f, 3.6f, 4.7f, 4.7f);
                g.DrawLine(thinPen, 11.3f, 11.3f, 12.4f, 12.4f);
                g.DrawLine(thinPen, 12.4f, 3.6f, 11.3f, 4.7f);
                g.DrawLine(thinPen, 4.7f, 11.3f, 3.6f, 12.4f);
                break;

            case "pip":
                DrawRoundedRect(g, pen, 2.0f, 2.8f, 12.0f, 10.4f, 2.0f);
                DrawRoundedRect(g, thinPen, 7.6f, 7.4f, 4.8f, 4.0f, 1.0f);
                break;

            case "preview":
                g.DrawEllipse(pen, 2.2f, 2.2f, 11.6f, 11.6f);
                g.DrawPolygon(thinPen, new[] { new PointF(6.5f, 5.4f), new PointF(10.8f, 8.0f), new PointF(6.5f, 10.6f) });
                break;

            case "frequency":
                g.DrawLine(pen, 3.4f, 9.5f, 3.4f, 13.0f);
                g.DrawLine(pen, 6.5f, 5.8f, 6.5f, 13.0f);
                g.DrawLine(pen, 9.6f, 3.0f, 9.6f, 13.0f);
                g.DrawLine(pen, 12.6f, 7.4f, 12.6f, 13.0f);
                break;

            case "volume":
                g.DrawPolygon(thinPen, new[]
                {
                    new PointF(2.2f, 6.0f), new PointF(5.0f, 6.0f), new PointF(8.2f, 3.4f),
                    new PointF(8.2f, 12.6f), new PointF(5.0f, 10.0f), new PointF(2.2f, 10.0f)
                });
                g.DrawArc(thinPen, 8.8f, 5.2f, 3.2f, 5.6f, -55, 110);
                g.DrawArc(thinPen, 9.8f, 3.4f, 4.6f, 9.2f, -55, 110);
                break;

            case "volume-off":
                g.DrawPolygon(thinPen, new[]
                {
                    new PointF(2.2f, 6.0f), new PointF(5.0f, 6.0f), new PointF(8.2f, 3.4f),
                    new PointF(8.2f, 12.6f), new PointF(5.0f, 10.0f), new PointF(2.2f, 10.0f)
                });
                g.DrawLine(pen, 10.2f, 6.0f, 13.8f, 10.0f);
                g.DrawLine(pen, 13.8f, 6.0f, 10.2f, 10.0f);
                break;

            case "audio-out":
                g.DrawArc(pen, 2.8f, 3.0f, 10.4f, 10.4f, 180, 180);
                DrawRoundedRect(g, thinPen, 2.4f, 8.2f, 2.6f, 4.6f, 1.1f);
                DrawRoundedRect(g, thinPen, 11.0f, 8.2f, 2.6f, 4.6f, 1.1f);
                break;

            case "globe":
                g.DrawEllipse(pen, 2.2f, 2.2f, 11.6f, 11.6f);
                g.DrawEllipse(thinPen, 5.4f, 2.2f, 5.2f, 11.6f);
                g.DrawLine(thinPen, 2.4f, 8.0f, 13.6f, 8.0f);
                break;

            case "link":
                g.DrawArc(pen, 2.2f, 5.2f, 6.8f, 5.6f, 90, 180);
                g.DrawArc(pen, 7.0f, 5.2f, 6.8f, 5.6f, 270, 180);
                g.DrawLine(pen, 5.8f, 8.0f, 10.2f, 8.0f);
                break;

            case "power":
                g.DrawArc(pen, 2.8f, 3.4f, 10.4f, 10.4f, -52, 284);
                g.DrawLine(pen, 8.0f, 2.2f, 8.0f, 7.8f);
                break;

            case "scan":
                g.DrawEllipse(pen, 2.6f, 2.6f, 8.2f, 8.2f);
                g.DrawLine(pen, 9.8f, 9.8f, 13.4f, 13.4f);
                break;

            case "settings":
                g.DrawEllipse(pen, 5.4f, 5.4f, 5.2f, 5.2f);
                g.DrawEllipse(thinPen, 2.6f, 2.6f, 10.8f, 10.8f);
                break;

            case "clear":
                g.DrawLine(pen, 4.0f, 4.0f, 12.0f, 12.0f);
                g.DrawLine(pen, 12.0f, 4.0f, 4.0f, 12.0f);
                break;
        }

        IconCache[key] = bmp;
        return bmp;
    }

    private static void DrawRoundedRect(Graphics g, Pen pen, float x, float y, float w, float h, float r)
    {
        var d = r * 2;
        using var path = new GraphicsPath();
        path.AddArc(x, y, d, d, 180, 90);
        path.AddArc(x + w - d, y, d, d, 270, 90);
        path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        path.AddArc(x, y + h - d, d, d, 90, 90);
        path.CloseFigure();
        g.DrawPath(pen, path);
    }

    private sealed class ObsidianColorTable : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => SurfaceColor;
        public override Color ImageMarginGradientBegin => SurfaceColor;
        public override Color ImageMarginGradientMiddle => SurfaceColor;
        public override Color ImageMarginGradientEnd => SurfaceColor;
        public override Color MenuBorder => BorderColor;
        public override Color MenuItemBorder => HoverBorder;
        public override Color MenuItemSelected => HoverFill;
        public override Color MenuItemSelectedGradientBegin => HoverFill;
        public override Color MenuItemSelectedGradientEnd => HoverFill;
        public override Color SeparatorDark => SeparatorColor;
        public override Color SeparatorLight => SeparatorColor;
    }

    private sealed class ObsidianMenuRenderer : ToolStripProfessionalRenderer
    {
        public ObsidianMenuRenderer() : base(new ObsidianColorTable())
        {
            RoundedEdges = true;
        }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using var bg = new SolidBrush(SurfaceColor);
            e.Graphics.FillRectangle(bg, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            var rect = new Rectangle(0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
            using var pen = new Pen(BorderColor, 1f);
            e.Graphics.DrawRectangle(pen, rect);
        }

        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
        {
            using var bg = new SolidBrush(SurfaceColor);
            e.Graphics.FillRectangle(bg, e.AffectedBounds);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new Rectangle(4, 1, e.Item.Width - 8, e.Item.Height - 2);
            using var path = RoundedPath(rect, 7);
            using var fill = new SolidBrush(HoverFill);
            using var border = new Pen(HoverBorder, 1f);
            g.FillPath(fill, path);
            g.DrawPath(border, path);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            var tag = e.Item.Tag as string;
            e.TextColor = !e.Item.Enabled
                ? MutedTextColor
                : tag is "exit" or "hold-release"
                    ? DangerTextColor
                    : TextColor;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            var y = e.Item.Height / 2;
            using var pen = new Pen(SeparatorColor, 1f);
            e.Graphics.DrawLine(pen, 10, y, e.Item.Width - 10, y);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var cx = e.ArrowRectangle.Left + e.ArrowRectangle.Width / 2f;
            var cy = e.ArrowRectangle.Top + e.ArrowRectangle.Height / 2f;
            var color = e.Item?.Enabled == false
                ? MutedTextColor
                : e.Item?.Selected == true ? TextColor : Color.FromArgb(0x8D, 0x9A, 0xB3);
            using var pen = new Pen(color, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawLines(pen, new[]
            {
                new PointF(cx - 2.2f, cy - 3.6f),
                new PointF(cx + 1.8f, cy),
                new PointF(cx - 2.2f, cy + 3.6f)
            });
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = e.ImageRectangle;
            var box = new Rectangle(r.Left + 1, r.Top + 1, Math.Max(14, r.Width - 2), Math.Max(14, r.Height - 2));
            using var path = RoundedPath(box, 5);
            using var bg = new SolidBrush(Color.FromArgb(0x16, 0x33, 0x2B));
            using var border = new Pen(Color.FromArgb(0x28, 0x69, 0x56), 1f);
            g.FillPath(bg, path);
            g.DrawPath(border, path);

            var cx = box.Left + box.Width / 2f;
            var cy = box.Top + box.Height / 2f;
            using var checkPen = new Pen(AccentMint, 1.75f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawLines(checkPen, new[]
            {
                new PointF(cx - 3.6f, cy + 0.1f),
                new PointF(cx - 1.0f, cy + 2.8f),
                new PointF(cx + 3.8f, cy - 2.6f)
            });
        }

        private static GraphicsPath RoundedPath(Rectangle rect, int radius)
        {
            var d = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(rect.Left, rect.Top, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Top, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.Left, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
