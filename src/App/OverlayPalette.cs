using System;
using System.Collections.Generic;
using System.Globalization;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace Monitoring
{
    internal enum OverlayPalette { NightBlue, Light, Mint, Amber, Red, Orange, Indigo, Purple, Yellow }

    internal readonly record struct OverlayColors(Color Text, Color Accent, Color Performance, Color Efficiency)
    {
        public static readonly Color Background = ToColor(0x191b23);
        public static readonly Color Outline = Color.FromArgb(235, 7, 9, 14);
        public static readonly Color Alert = Color.FromArgb(255, 187, 85);

        public static OverlayColors For(OverlayPalette palette) => palette switch
        {
            OverlayPalette.Light => FromRgb(0xcce7ff, 0x86c3ff, 0xb4ccff, 0x9fe9e0),
            OverlayPalette.Mint => FromRgb(0xbcf8e0, 0x82e9d0, 0xb7d5ff, 0x8cf1c8),
            OverlayPalette.Amber => FromRgb(0xffe5b9, 0xffc77d, 0xffd298, 0xb5d5ff),
            OverlayPalette.Red => FromRgb(0xffbcbc, 0xff8585, 0xffafc2, 0xffd3a1),
            OverlayPalette.Orange => FromRgb(0xffd0ac, 0xffab70, 0xffbf93, 0xffe49c),
            OverlayPalette.Yellow => FromRgb(0xfff3a8, 0xffe36b, 0xffeb9a, 0xc8f2b2),
            OverlayPalette.Indigo => FromRgb(0xcbd0ff, 0xa9adff, 0xb9caff, 0xe1bcff),
            OverlayPalette.Purple => FromRgb(0xe7c5ff, 0xd49bff, 0xd3baff, 0xffbfe5),
            _ => FromRgb(0xf0f3fa, 0x7bb6ff, 0x9ac4ff, 0x8de0bd)
        };

        public static OverlayColors For(PanelProfile profile)
        {
            var color = TextFor(profile);
            return new(color, color, Shade(color, 1.12f), Shade(color, .82f));
        }

        public static Color DefaultText(OverlayPalette palette) =>
            palette == OverlayPalette.NightBlue ? Color.Lime : For(palette).Text;

        private static Color TextFor(PanelProfile profile) => Parse(profile.TextColor, DefaultText(profile.Palette));

        public static Color ForRow(PanelProfile profile, string key)
        {
            var color = TextFor(profile);
            if (!profile.UseItemColors || string.IsNullOrEmpty(key)) return color;
            if (profile.ItemColors != null && profile.ItemColors.TryGetValue(key, out var value))
                return Parse(value, color);
            int slash = key.IndexOf('/');
            if (slash > 0 && profile.ItemColors != null && profile.ItemColors.TryGetValue(key[..slash], out value))
                return Parse(value, color);
            return color;
        }

        public static Color ForRow(PanelProfile profile, PanelRow row) =>
            row.Alert ? Alert : ForRow(profile, row.Key);

        public static Color Parse(string hex, Color fallback) => hex?.Length == 7 && hex[0] == '#'
            && int.TryParse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb)
            ? ToColor(rgb) : fallback;

        public static Color Shade(Color color, float factor)
        {
            factor = Math.Min(factor, 255f / Math.Max(1, (int)Math.Max(color.R, Math.Max(color.G, color.B))));
            return Color.FromArgb(Math.Clamp((int)Math.Round(color.R * factor), 0, 255),
                Math.Clamp((int)Math.Round(color.G * factor), 0, 255),
                Math.Clamp((int)Math.Round(color.B * factor), 0, 255));
        }

        public static Color Contour(Color color) => color.R * .2126 + color.G * .7152 + color.B * .0722 < 75
            ? Color.FromArgb(235, 229, 237, 247) : Outline;

        public Color ForCore(char kind) => kind switch { 'P' => Performance, 'E' => Efficiency, _ => Text };

        private static OverlayColors FromRgb(int text, int accent, int performance, int efficiency) =>
            new(ToColor(text), ToColor(accent), ToColor(performance), ToColor(efficiency));

        private static Color ToColor(int rgb) => Color.FromArgb(unchecked((int)0xff000000) | rgb);
    }

    internal static class OverlayFonts
    {
        public static readonly (string Name, string Family)[] Choices =
        {
            ("微软雅黑", "Microsoft YaHei UI"),
            ("等线", "DengXian"),
            ("宋体", "SimSun"),
            ("楷体", "KaiTi")
        };
        private static readonly HashSet<string> Installed = InstalledFamilies();

        public static int ChoiceIndex(string family) => Math.Max(0, Array.FindIndex(Choices, choice =>
            string.Equals(choice.Family, family, StringComparison.OrdinalIgnoreCase) || choice.Name == family));

        public static string Resolve(string requested)
        {
            string family = Choices[ChoiceIndex(requested)].Family;
            if (Installed.Contains(family)) return family;
            return Installed.Contains(Choices[0].Family) ? Choices[0].Family : "Segoe UI";
        }

        public static Font Create(string family, float size)
        {
            using var installed = new FontFamily(family);
            var style = installed.IsStyleAvailable(FontStyle.Regular) ? FontStyle.Regular : FontStyle.Bold;
            return new Font(installed, Math.Max(1, size), style, GraphicsUnit.Pixel);
        }

        private static HashSet<string> InstalledFamilies()
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var family in FontFamily.Families)
                using (family) names.Add(family.GetName(0x0409));
            return names;
        }
    }

    internal static class OverlayText
    {
        public static void Draw(Graphics graphics, string text, Font font, SolidBrush fill, Pen outline,
            RectangleF bounds, StringFormat format, int weight = 400)
        {
            if (string.IsNullOrEmpty(text)) return;
            using var shape = new GraphicsPath();
            float pixels = font.Unit == GraphicsUnit.Pixel ? font.Size : font.SizeInPoints * graphics.DpiY / 72f;
            int step = Math.Clamp((weight - 400) / 100, 0, 3);
            // Vary the extra stroke coverage so the steps remain distinct at small raster sizes.
            float strokeWidth = step == 0 ? 0 : Math.Max(1.5f, pixels * .13f);
            shape.AddString(text, font.FontFamily, (int)font.Style, pixels, bounds, format);
            if (shape.PointCount == 0) return;
            if (format.Alignment == StringAlignment.Far)
            {
                using var alignment = new Matrix();
                alignment.Translate(bounds.Right - shape.GetBounds().Right - strokeWidth / 2f, 0);
                shape.Transform(alignment);
            }
            if (strokeWidth > 0)
            {
                float originalOutline = outline.Width;
                outline.Width = originalOutline + strokeWidth;
                try { graphics.DrawPath(outline, shape); }
                finally { outline.Width = originalOutline; }
                var strokeColor = Color.FromArgb((fill.Color.A * step * 64 + 127) / 255, fill.Color);
                using var weightPen = new Pen(strokeColor, strokeWidth) { LineJoin = LineJoin.Round };
                graphics.DrawPath(weightPen, shape);
            }
            else graphics.DrawPath(outline, shape);
            graphics.FillPath(fill, shape);
        }
    }

    internal static class ResetGlyph
    {
        public static void Draw(Graphics graphics, Color color, RectangleF bounds)
        {
            var saved = graphics.Save();
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.TranslateTransform(bounds.X, bounds.Y);
            graphics.ScaleTransform(bounds.Width / 16f, bounds.Height / 16f);
            using var pen = new Pen(color, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            graphics.DrawArc(pen, 3, 3, 10, 10, 205, -295);
            graphics.DrawLines(pen, new[] { new PointF(3, 2), new PointF(3, 6), new PointF(7, 6) });
            graphics.Restore(saved);
        }
    }
}
