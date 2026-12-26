using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Monitoring
{
    internal sealed class DesktopPanel : Form
    {
        private Point? drag;
        private PanelProfile profile;
        private Rectangle activeArea;
        private string activeMonitor;
        private bool hasSurface;
        private Size compactSize;
        private Appearance lastAppearance;
        private List<PanelRow> lastLayout;
        private Color[] lastColors;
        private readonly PanelColumnSizer columns = new();
        private readonly PanelButton positionButton = new(PanelButtonKind.Lock);
        private readonly PanelButton extremaButton = new(PanelButtonKind.Extrema);
        private readonly PanelButton resetButton = new(PanelButtonKind.Reset);
        private readonly List<(string Group, Rectangle Bounds)> disclosureRows = new();
        public event Action<string, Placement> MovedByUser;
        public event Action<string> DetailsToggled;
        public event Action PositionLockToggled;
        public event Action ExtremaToggled;
        public event Action StatisticsReset;

        public DesktopPanel()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            positionButton.Clicked += () => PositionLockToggled?.Invoke();
            extremaButton.Clicked += () => ExtremaToggled?.Invoke();
            resetButton.Clicked += () => StatisticsReset?.Invoke();
        }

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                parameters.ExStyle |= 0x80000 | 0x08000000 | 0x80;
                if (profile == null || profile.Locked) parameters.ExStyle |= 0x20;
                return parameters;
            }
        }

        public bool Render(PanelProfile nextProfile, Screen screen, IReadOnlyDictionary<string, Reading> readings,
            MetricHistory metricHistory = null, ThresholdAlerts alerts = null,
            IReadOnlyDictionary<string, string> fanAliases = null, DesktopLocation desktopLocation = null)
        {
            profile = nextProfile;
            activeArea = screen.WorkingArea;
            activeMonitor = screen.DeviceName;
            var now = DateTime.UtcNow;
            var layout = PanelRows.Create(profile, readings, now, metricHistory, alerts,
                measureExpanded: true, fanAliases: fanAliases);
            if (layout.Count == 0) { Hide(); return false; }
            float scale = Math.Clamp(DeviceDpi / 96f, 1, 3);
            var location = desktopLocation ?? new DesktopLocation(activeMonitor, profile.X, profile.Y);
            var appearance = new Appearance(activeArea, activeMonitor, location, scale, profile.FontFamily,
                profile.FontSize, profile.FontWeight, profile.Opacity, profile.Locked, profile.ShowExtrema, OverlayColors.For(profile).Text);
            if (Visible && hasSurface && appearance == lastAppearance && SameLayout(layout)) return false;
            lastAppearance = appearance;
            lastLayout = layout;
            lastColors = layout.Select(row => OverlayColors.ForRow(profile, row)).ToArray();
            var rows = new List<PanelRow>(layout);
            int padding = (int)(12 * scale);
            string family = OverlayFonts.Resolve(profile.FontFamily);
            using var font = OverlayFonts.Create(family, profile.FontSize * scale);
            using var headerFont = OverlayFonts.Create(family, (profile.FontSize - 1) * scale);
            int buttonSize = (int)(23 * scale);
            int gap = (int)(8 * scale);
            int coreIndent = (int)(12 * scale);
            var columnWidths = columns.Measure(rows, font, coreIndent);
            int valueWidth = columnWidths.Value + (int)(4 * scale);
            int toolbarWidth = 4 * buttonSize + 3 * (int)(5 * scale);
            int compactWidth = Math.Min(activeArea.Width,
                2 * padding + Math.Max(toolbarWidth, columnWidths.Label + gap + valueWidth));
            int reservedWidth = Math.Min(activeArea.Width - compactWidth, (int)((16 + profile.FontSize * 10) * scale));
            int statsWidth = profile.ShowExtrema ? reservedWidth : 0;
            int width = compactWidth + statsWidth;
            int rowHeight = (int)((profile.FontSize + 6) * scale);
            int chartHeight = (int)((profile.FontSize * .65f + 5) * scale);
            var buttonOffset = new Point(compactWidth - padding - buttonSize, (int)(5 * scale));
            var extremaOffset = new Point(buttonOffset.X - buttonSize - (int)(5 * scale), buttonOffset.Y);
            var resetOffset = new Point(extremaOffset.X - buttonSize - (int)(5 * scale), buttonOffset.Y);
            int headerTop = buttonOffset.Y + buttonSize + (int)(5 * scale);
            int expandedTop = headerTop + rowHeight;
            int top = profile.ShowExtrema ? expandedTop : headerTop;
            int RowHeight(PanelRow row) => row.Chart == null ? rowHeight : chartHeight;
            int expandedHeight = expandedTop + padding;
            foreach (var row in rows) expandedHeight += RowHeight(row);
            compactSize = new Size(compactWidth,
                Math.Min(activeArea.Height, headerTop + padding + layout.Count(row => row.Compact) * rowHeight));
            if (!profile.ShowExtrema) rows.RemoveAll(row => !row.Compact);
            int contentHeight = 0;
            foreach (var row in rows) contentHeight += RowHeight(row);
            int availableHeight = Math.Max(0, activeArea.Height - top - padding);
            // Prefer selected summaries and main curves over core detail.
            while (contentHeight > availableHeight && rows.Count > 0)
            {
                int removable = rows.FindLastIndex(row => row.Key.Contains('/'));
                if (removable < 0) removable = rows.FindLastIndex(row => row.Chart != null && profile.Items.Contains(row.Key));
                if (removable < 0) removable = rows.FindLastIndex(row => row.Chart != null);
                if (removable < 0) removable = rows.Count - 1;
                contentHeight -= RowHeight(rows[removable]);
                rows.RemoveAt(removable);
            }
            disclosureRows.Clear();
            int height = top + padding + contentHeight;
            var expandedSize = new Size(compactWidth + reservedWidth, Math.Min(activeArea.Height, expandedHeight));
            var shownSize = new Size(width, height);
            using var image = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(image))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                int alpha = profile.Opacity * 255 / 100;
                using var background = new SolidBrush(Color.FromArgb(alpha, OverlayColors.Background));
                using var rounded = Rounded(width, height, Math.Min((int)(15 * scale), padding));
                g.FillPath(background, rounded);
                if (alpha > 0)
                {
                    using var rim = new Pen(Color.FromArgb(alpha / 3, 178, 194, 225));
                    g.DrawPath(rim, rounded);
                }
                if (!profile.Locked)
                {
                    using var grip = new SolidBrush(Color.FromArgb(220, OverlayColors.Background));
                    var area = new RectangleF(padding, buttonOffset.Y, buttonSize, buttonSize);
                    g.FillEllipse(grip, area);
                    DrawMoveGrip(g, area);
                }

                using var left = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
                using var right = new StringFormat(left) { Alignment = StringAlignment.Far };
                var numberColor = appearance.Text;
                float outlineWidth = Math.Max(1.8f, profile.FontSize * .17f) * scale;
                using var numberInk = new SolidBrush(numberColor);
                using var numberOutline = new Pen(OverlayColors.Contour(numberColor), outlineWidth) { LineJoin = LineJoin.Round };
                using var rule = new Pen(Color.FromArgb(70, numberColor));
                float valueRight = compactWidth - padding;
                float halfStats = statsWidth / 2f;
                RectangleF StatColumn(float y, int column) =>
                    new(valueRight + halfStats * column + padding / 2f, y, Math.Max(0, halfStats - padding / 2f), rowHeight);
                if (profile.ShowExtrema)
                {
                    OverlayText.Draw(g, "当前值", headerFont, numberInk, numberOutline,
                        new RectangleF(padding, headerTop, valueRight - padding, rowHeight), right, profile.FontWeight);
                    if (statsWidth > padding)
                    {
                        OverlayText.Draw(g, "最大值", headerFont, numberInk, numberOutline, StatColumn(headerTop, 0), right, profile.FontWeight);
                        OverlayText.Draw(g, "最小值", headerFont, numberInk, numberOutline, StatColumn(headerTop, 1), right, profile.FontWeight);
                    }
                    g.DrawLine(rule, padding, top - 2 * scale, width - padding, top - 2 * scale);
                }
                float y = top;
                Span<PointF> points = stackalloc PointF[MetricHistory.SampleCount];
                foreach (var row in rows)
                {
                    var color = OverlayColors.ForRow(profile, row);
                    if (!row.Detail && PanelRows.IsGroup(row.Key))
                        disclosureRows.Add((row.Key, new Rectangle(padding, (int)y, compactWidth - 2 * padding, rowHeight)));
                    if (row.Chart != null)
                    {
                        using var stroke = new Pen(color, 1.6f * scale);
                        using var edge = new Pen(OverlayColors.Contour(color), 3.2f * scale);
                        var samples = MetricHistory.Normalize(row.Chart, row.Key);
                        using var baseline = new Pen(Color.FromArgb(130, color), scale);
                        float bottom = y + chartHeight - 3 * scale;
                        g.DrawLine(baseline, padding, bottom, compactWidth - padding, bottom);
                        using var curve = new GraphicsPath();
                        int count = 0;
                        float spacing = (compactWidth - 2f * padding) / Math.Max(1, samples.Length - 1);
                        float amplitude = chartHeight - 5 * scale;
                        for (int sample = 0; sample <= samples.Length; ++sample)
                        {
                            if (sample < samples.Length && double.IsFinite(samples[sample]))
                            {
                                points[count++] = new PointF(padding + sample * spacing,
                                    bottom - (float)samples[sample] * amplitude);
                                continue;
                            }
                            if (count > 1)
                            {
                                curve.StartFigure();
                                curve.AddLines(points[..count]);
                            }
                            count = 0;
                        }
                        if (curve.PointCount > 0)
                        {
                            edge.LineJoin = stroke.LineJoin = LineJoin.Round;
                            g.DrawPath(edge, curve);
                            g.DrawPath(stroke, curve);
                        }
                        y += chartHeight;
                        continue;
                    }
                    int labelX = padding + (row.Detail ? coreIndent : 0);
                    float valueLeft = Math.Max(labelX, valueRight - valueWidth);
                    var valueArea = new RectangleF(valueLeft, y, Math.Max(0, valueRight - valueLeft), rowHeight);
                    float labelRight = row.Value.Length > 0 ? valueLeft - gap : valueRight;
                    var labelArea = new RectangleF(labelX, y, Math.Max(0, labelRight - labelX), rowHeight);
                    using var rowInk = new SolidBrush(color);
                    using var outline = new Pen(OverlayColors.Contour(color), outlineWidth) { LineJoin = LineJoin.Round };
                    if (labelArea.Width > 0) OverlayText.Draw(g, row.Label, font, rowInk, outline, labelArea, left, profile.FontWeight);
                    if (valueArea.Width > 0) OverlayText.Draw(g, row.Value, font, rowInk, outline, valueArea, right, profile.FontWeight);
                    if (statsWidth > padding)
                    {
                        OverlayText.Draw(g, row.Maximum, font, rowInk, outline, StatColumn(y, 0), right, profile.FontWeight);
                        OverlayText.Draw(g, row.Minimum, font, rowInk, outline, StatColumn(y, 1), right, profile.FontWeight);
                    }
                    y += rowHeight;
                }
            }
            var handle = Handle;
            Point position = drag.HasValue && GetWindowRect(handle, out var rectangle) ? rectangle.Bounds.Location
                : location.Locate(activeArea, compactSize, expandedSize, shownSize);
            long style = GetWindowLongPtr(handle, -20).ToInt64();
            long desired = profile.Locked ? style | 0x20 : style & ~0x20;
            if (style != desired) SetWindowLongPtr(handle, -20, new IntPtr(desired));
            var destination = new NativePoint(position.X, position.Y);
            hasSurface = LayerBitmap(handle, image, destination);
            if (!hasSurface) { Hide(); return false; }
            if (!Visible) Show();
            positionButton.Render(this, position, buttonOffset, buttonSize, profile.Locked);
            extremaButton.Render(this, position, extremaOffset, buttonSize, !profile.ShowExtrema);
            resetButton.Render(this, position, resetOffset, buttonSize);
            return true;
        }

        private bool SameLayout(List<PanelRow> layout)
        {
            if (layout.Count != lastLayout?.Count) return false;
            for (int i = 0; i < layout.Count; i++)
            {
                var row = layout[i];
                var previous = lastLayout[i];
                if (OverlayColors.ForRow(profile, row) != lastColors[i]) return false;
                if (row == previous) continue;
                if (row.Chart == null || previous.Chart == null || row.Key != previous.Key || row.Alert != previous.Alert
                    || !row.Chart.AsSpan().SequenceEqual(previous.Chart)) return false;
            }
            return true;
        }

        private readonly record struct Appearance(Rectangle Area, string Monitor, DesktopLocation Location, float Scale,
            string Family, int Size, int Weight, int Opacity, bool Locked, bool Expanded, Color Text);

        private static void DrawMoveGrip(Graphics graphics, RectangleF area)
        {
            var transform = graphics.Save();
            graphics.TranslateTransform(area.X + area.Width / 2, area.Y + area.Height / 2);
            float tip = area.Width * .29f;
            float wing = area.Width * .11f;
            using var stroke = new Pen(Color.FromArgb(220, 227, 238), area.Width * .065f)
            {
                StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round
            };
            var head = new[] { new PointF(-wing, -tip + wing), new PointF(0, -tip), new PointF(wing, -tip + wing) };
            for (int direction = 0; direction < 4; direction++)
            {
                graphics.DrawLine(stroke, 0, 0, 0, -tip);
                graphics.DrawLines(stroke, head);
                graphics.RotateTransform(90);
            }
            graphics.Restore(transform);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (hasSurface && !profile.Locked && e.Button == MouseButtons.Left)
            {
                foreach (var row in disclosureRows)
                {
                    if (!row.Bounds.Contains(e.Location)) continue;
                    DetailsToggled?.Invoke(row.Group);
                    return;
                }
                drag = e.Location;
                Capture = true;
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (drag.HasValue)
            {
                var cursor = Cursor.Position;
                var position = new Point(cursor.X - drag.Value.X, cursor.Y - drag.Value.Y);
                MoveLayer(Handle, position);
                positionButton.MoveWith(position);
                extremaButton.MoveWith(position);
                resetButton.MoveWith(position);
            }
            base.OnMouseMove(e);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible)
            {
                if (!positionButton.IsDisposed) positionButton.Hide();
                if (!extremaButton.IsDisposed) extremaButton.Hide();
                if (!resetButton.IsDisposed) resetButton.Hide();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                positionButton.Dispose();
                extremaButton.Dispose();
                resetButton.Dispose();
            }
            base.Dispose(disposing);
        }

        private enum PanelButtonKind { Lock, Extrema, Reset }

        // Owned controls stay clickable when the layered monitor is in pass-through mode.
        private sealed class PanelButton : Form
        {
            private Point relative;
            private Point layerPosition;
            private int layerSize;
            private bool layerClosed;
            private bool pressed;
            private readonly PanelButtonKind kind;
            public event Action Clicked;

            public PanelButton(PanelButtonKind kind)
            {
                this.kind = kind;
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
                TopMost = true;
                Cursor = Cursors.Hand;
                AccessibleRole = AccessibleRole.PushButton;
            }

            protected override bool ShowWithoutActivation => true;

            protected override CreateParams CreateParams
            {
                get
                {
                    var parameters = base.CreateParams;
                    parameters.ExStyle |= 0x80000 | 0x08000000 | 0x80;
                    return parameters;
                }
            }

            public void Render(DesktopPanel owner, Point position, Point offset, int size, bool closed = false)
            {
                relative = offset;
                var target = new Point(position.X + relative.X, position.Y + relative.Y);
                if (Visible && size == layerSize && closed == layerClosed)
                {
                    MoveWith(position);
                    return;
                }
                string caption = kind switch
                {
                    PanelButtonKind.Extrema => closed ? "展开详情" : "收起详情",
                    PanelButtonKind.Reset => "重置统计",
                    _ => closed ? "解锁位置" : "锁定位置"
                };
                if (Text != caption) Text = AccessibleName = caption;
                using var image = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
                using (var graphics = Graphics.FromImage(image))
                {
                    graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    using var background = new SolidBrush(Color.FromArgb(225, OverlayColors.Background));
                    using var contour = new Pen(Color.FromArgb(95, 240, 243, 250));
                    using var path = Rounded(size - 1, size - 1, Math.Max(2, size / 4));
                    graphics.FillPath(background, path);
                    graphics.DrawPath(contour, path);

                    using var glyph = new Pen(closed && kind == PanelButtonKind.Lock ? Color.FromArgb(123, 182, 255) : Color.FromArgb(240, 243, 250),
                        Math.Max(1.4f, size / 16f))
                    { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
                    if (kind == PanelButtonKind.Reset)
                    {
                        ResetGlyph.Draw(graphics, glyph.Color, new RectangleF(size * .20f, size * .20f, size * .60f, size * .60f));
                    }
                    else if (kind == PanelButtonKind.Extrema)
                    {
                        float tip = size * (closed ? .60f : .40f);
                        float tail = size - tip;
                        graphics.DrawLine(glyph, tail, size * .29f, tip, size * .5f);
                        graphics.DrawLine(glyph, tip, size * .5f, tail, size * .71f);
                    }
                    else
                    {
                        var latch = new RectangleF(size * .29f, size * .47f, size * .42f, size * .27f);
                        graphics.DrawRectangle(glyph, latch.X, latch.Y, latch.Width, latch.Height);
                        float left = size * (closed ? .36f : .45f);
                        graphics.DrawArc(glyph, left, size * .25f, size * .27f, size * .30f, 180, 180);
                        graphics.DrawLine(glyph, left, size * .40f, left, size * (closed ? .47f : .43f));
                        graphics.DrawLine(glyph, left + size * .27f, size * .40f, left + size * .27f, size * .47f);
                    }
                }
                if (!LayerBitmap(Handle, image, new NativePoint(target.X, target.Y))) return;
                layerPosition = target;
                layerSize = size;
                layerClosed = closed;
                if (!Visible) Show(owner);
            }

            public void MoveWith(Point origin)
            {
                var target = new Point(origin.X + relative.X, origin.Y + relative.Y);
                if (target == layerPosition) return;
                if (MoveLayer(Handle, target)) layerPosition = target;
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) pressed = ClientRectangle.Contains(e.Location);
                base.OnMouseDown(e);
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                bool clicked = pressed && e.Button == MouseButtons.Left && ClientRectangle.Contains(e.Location);
                pressed = false;
                base.OnMouseUp(e);
                if (clicked) Clicked?.Invoke();
            }

            protected override void OnMouseCaptureChanged(EventArgs e)
            {
                if (!Capture) pressed = false;
                base.OnMouseCaptureChanged(e);
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (drag.HasValue)
            {
                drag = null;
                Capture = false;
                if (GetWindowRect(Handle, out var rectangle))
                {
                    var bounds = rectangle.Bounds;
                    var screen = Screen.FromRectangle(bounds);
                    var area = screen.WorkingArea;
                    var landing = Placement.Confine(area, bounds.Size, bounds.Location);
                    MovedByUser?.Invoke(screen.DeviceName, Placement.FromLocation(area, compactSize, landing));
                }
            }
            base.OnMouseUp(e);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (drag.HasValue && !Capture)
            {
                drag = null;
                lastAppearance = default;
            }
            base.OnMouseCaptureChanged(e);
        }

        private static GraphicsPath Rounded(int width, int height, int radius)
        {
            int diameter = 2 * radius;
            var path = new GraphicsPath();
            path.AddArc(0, 0, diameter, diameter, 180, 90);
            path.AddArc(width - diameter, 0, diameter, diameter, 270, 90);
            path.AddArc(width - diameter, height - diameter, diameter, diameter, 0, 90);
            path.AddArc(0, height - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }

        private static bool LayerBitmap(IntPtr window, Bitmap bitmap, NativePoint destination)
        {
            IntPtr desktop = GetDC(IntPtr.Zero);
            IntPtr compatible = CreateCompatibleDC(desktop);
            var info = new BitmapHeader { Size = 40, Width = bitmap.Width, Height = -bitmap.Height, Planes = 1, Bits = 32 };
            IntPtr pixels;
            IntPtr native = CreateDIBSection(compatible, ref info, 0, out pixels, IntPtr.Zero, 0);
            try
            {
                if (native == IntPtr.Zero || compatible == IntPtr.Zero) return false;
                var data = bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    var row = new byte[bitmap.Width * 4];
                    for (int y = 0; y < bitmap.Height; y++)
                    {
                        Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                        Marshal.Copy(row, 0, IntPtr.Add(pixels, y * row.Length), row.Length);
                    }
                }
                finally { bitmap.UnlockBits(data); }
                var old = SelectObject(compatible, native);
                try
                {
                    var size = new NativePoint(bitmap.Width, bitmap.Height);
                    var origin = new NativePoint();
                    var blend = new Blend { Alpha = 255, Format = 1 };
                    return UpdateLayeredWindow(window, desktop, ref destination, ref size, compatible, ref origin, 0, ref blend, 2);
                }
                finally { SelectObject(compatible, old); }
            }
            finally
            {
                if (native != IntPtr.Zero) DeleteObject(native);
                if (compatible != IntPtr.Zero) DeleteDC(compatible);
                if (desktop != IntPtr.Zero) ReleaseDC(IntPtr.Zero, desktop);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left, Top, Right, Bottom;
            public Rectangle Bounds => Rectangle.FromLTRB(Left, Top, Right, Bottom);
        }
        private static bool MoveLayer(IntPtr window, Point position) =>
            SetWindowPos(window, IntPtr.Zero, position.X, position.Y, 0, 0, 0x0015); // No size, Z-order or activation change.

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X, Y;
            public NativePoint(int x, int y) { X = x; Y = y; }
        }
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct Blend { public byte Operation, Flags, Alpha, Format; }
        [StructLayout(LayoutKind.Sequential)]
        private struct BitmapHeader
        {
            public uint Size;
            public int Width, Height;
            public ushort Planes, Bits;
            public uint Compression, DataSize;
            public int XPixelsPerMeter, YPixelsPerMeter;
            public uint Colors, ImportantColors;
        }
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out NativeRect rectangle);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y,
            int width, int height, uint flags);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);
        [DllImport("user32.dll")] private static extern bool UpdateLayeredWindow(IntPtr window, IntPtr desktop, ref NativePoint destination,
            ref NativePoint size, IntPtr source, ref NativePoint origin, uint key, ref Blend blend, uint flags);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapHeader header, uint usage, out IntPtr data, IntPtr section, uint offset);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr item);
    }
}
