// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TuringDesk.Desktop;

internal static class CanvasArtwork
{
    private static readonly Typeface Face = new(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal,
        FontWeights.SemiBold, FontStretches.Normal);
    private static readonly (Color Low, Color High) DarkLoad =
        (Color.FromRgb(143, 189, 252), Color.FromRgb(129, 220, 183));
    private static readonly (Color Low, Color High) LightLoad =
        (Color.FromRgb(45, 96, 165), Color.FromRgb(23, 109, 78));
    private static readonly (Color Low, Color High) DarkTemperature =
        (Color.FromRgb(182, 206, 221), Color.FromRgb(221, 193, 183));
    private static readonly (Color Low, Color High) LightTemperature =
        (Color.FromRgb(73, 96, 117), Color.FromRgb(119, 92, 87));
    private static readonly Brush DarkTrack = FrozenBrush(Color.FromRgb(42, 51, 64));
    private static readonly Brush LightTrack = FrozenBrush(Color.FromRgb(218, 225, 232));

    public static RenderTargetBitmap Render(CanvasLayout layout, Sample sample, IReadOnlyList<Sample> history,
        bool light, BitmapSource? picture)
    {
        var palette = light ? MonochromeTheme.Light : MonochromeTheme.Dark;
        var background = BrushOr(layout.Background, palette["Background"]);
        var rgb = background.Color;
        var lightBackground = 0.2126 * rgb.R + 0.7152 * rgb.G + 0.0722 * rgb.B >= 150;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var bounds = new Rect(0, 0, layout.Width, layout.Height);
            dc.DrawRectangle(background, null, bounds);
            if (picture is not null)
                dc.DrawImage(picture, bounds);
            foreach (var widget in layout.Widgets)
            {
                var rect = new Rect(widget.X, widget.Y, widget.Width, widget.Height);
                dc.PushClip(new RectangleGeometry(rect));
                DrawWidget(dc, rect, widget, palette, sample, history, lightBackground);
                dc.Pop();
            }
        }
        var frame = new RenderTargetBitmap(layout.Width, layout.Height, 96, 96, PixelFormats.Pbgra32);
        frame.Render(visual);
        frame.Freeze();
        return frame;
    }

    private static void DrawWidget(DrawingContext dc, Rect rect, CanvasWidget widget,
        IReadOnlyDictionary<string, SolidColorBrush> palette, Sample sample, IReadOnlyList<Sample> history,
        bool lightBackground)
    {
        var ink = BrushOr(widget.Color, palette["Text"]);
        if (widget.Kind == WidgetKind.Background)
        {
            dc.DrawRoundedRectangle(BrushOr(widget.Color, palette["Raised"]), null, rect, 10, 10);
            return;
        }
        if (widget.Kind == WidgetKind.Text)
        {
            Write(dc, widget.Text, rect.X + 5, rect.Y + 2, widget.Font, Math.Max(1, rect.Width - 10), ink,
                right: widget.AlignRight);
            return;
        }
        if (widget.Kind == WidgetKind.Icon)
        {
            DrawHardwareIcon(dc, rect, widget.Text, ink);
            return;
        }
        var ratio = 0.0;
        if (Metrics.Number(widget.Metric, sample) is double number && double.IsFinite(number))
        {
            ratio = Normalize(number, widget);
            if (widget.ColorByValue)
            {
                var lightInkSurface = widget.Kind is WidgetKind.Number or WidgetKind.Meter
                    ? lightBackground : ReferenceEquals(palette, MonochromeTheme.Light);
                var temperature = widget.Metric.EndsWith("-temperature", StringComparison.Ordinal);
                ink = ReadingBrush(ratio, lightInkSurface, temperature);
            }
        }
        if (widget.Kind == WidgetKind.Meter)
        {
            var height = Math.Min(14, rect.Height * 0.7);
            var bar = new Rect(rect.X, rect.Y + (rect.Height - height) / 2, rect.Width, height);
            DrawMeter(dc, bar, lightBackground ? LightTrack : DarkTrack, ink, ratio);
            return;
        }

        var metric = Metrics.Get(widget.Metric);
        var current = metric.Format(sample);
        if (widget.Kind == WidgetKind.Number)
        {
            Write(dc, current,
                rect.X + 5, rect.Y + 2, widget.Font, Math.Max(1, rect.Width - 10), ink, right: widget.AlignRight);
            return;
        }
        var title = string.IsNullOrEmpty(widget.Text) ? metric.ScreenLabel : widget.Text;
        var width = Math.Max(1, rect.Width - 20);
        var frame = new Pen(palette["Line"], 1);
        dc.DrawRoundedRectangle(palette["Surface"], frame, rect, 12, 12);
        Write(dc, title, rect.X + 10, rect.Y + 7, 13, width, palette["Muted"]);
        var contentTop = rect.Y + 27;
        if (widget.Kind == WidgetKind.Gauge)
        {
            var radius = Math.Max(1, Math.Min(rect.Width - 16, rect.Height - 35) * 0.42);
            var centre = new Point(rect.X + rect.Width / 2, contentTop + Math.Max(0, rect.Height - 30) / 2);
            var radiusPen = new Pen(palette["Line"], 5);
            dc.DrawEllipse(null, radiusPen, centre, radius, radius);
            if (ratio >= 1)
                dc.DrawEllipse(null, new Pen(ink, 5), centre, radius, radius);
            else if (ratio > 0)
            {
                var angle = ratio * Math.PI * 2 - Math.PI / 2;
                var geometry = new StreamGeometry();
                using (var ctx = geometry.Open())
                {
                    ctx.BeginFigure(new(centre.X, centre.Y - radius), false, false);
                    ctx.ArcTo(new(centre.X + Math.Cos(angle) * radius, centre.Y + Math.Sin(angle) * radius),
                        new(radius, radius), 0, ratio > 0.5, SweepDirection.Clockwise, true, false);
                }
                dc.DrawGeometry(null, new Pen(ink, 5), geometry);
            }
            var font = Math.Min(widget.Font, radius / 2 + 6);
            Write(dc, current, centre.X - radius, centre.Y - font * 0.6, font, radius * 2, ink, centered: true);
            return;
        }
        Write(dc, current, rect.X + 10, contentTop, widget.Font, width, ink);
        if (widget.Kind == WidgetKind.Progress && rect.Height >= 48)
        {
            var bar = new Rect(rect.X + 10, rect.Bottom - 14, width, 5);
            DrawMeter(dc, bar, palette["Line"], ink, ratio);
        }
        if (widget.Kind == WidgetKind.Line && rect.Height > widget.Font + 52)
        {
            var graph = new Rect(rect.X + 10, contentTop + widget.Font + 10,
                width, rect.Height - widget.Font - 45);
            for (var row = 0; row < 3; row++)
            {
                var y = graph.Y + graph.Height * row / 2;
                dc.DrawLine(frame, new(graph.X, y), new(graph.Right, y));
            }
            var pen = new Pen(ink, 2);
            Point? last = null;
            foreach (var point in history)
            {
                var age = (sample.Time - point.Time).TotalSeconds;
                if (age is < 0 or > 60 || Metrics.Number(widget.Metric, point) is not double pointValue)
                {
                    last = null;
                    continue;
                }
                var pos = new Point(graph.Right - graph.Width * age / 60,
                    graph.Bottom - graph.Height * Normalize(pointValue, widget));
                if (last is Point from)
                    dc.DrawLine(pen, from, pos);
                else
                    dc.DrawEllipse(ink, null, pos, 1.5, 1.5);
                last = pos;
            }
        }
    }

    private static void DrawMeter(DrawingContext dc, Rect track, Brush trackBrush, Brush fillBrush, double ratio)
    {
        var radius = track.Height / 2;
        dc.DrawRoundedRectangle(trackBrush, null, track, radius, radius);
        if (ratio > 0)
            dc.DrawRoundedRectangle(fillBrush, null, new(track.X, track.Y, track.Width * ratio, track.Height),
                radius, radius);
    }

    private static SolidColorBrush ReadingBrush(double ratio, bool light, bool temperature)
    {
        var (from, to) = (light, temperature) switch
        {
            (true, true) => LightTemperature,
            (true, false) => LightLoad,
            (false, true) => DarkTemperature,
            _ => DarkLoad
        };
        byte Mix(byte start, byte end) => (byte)Math.Round(start + (end - start) * ratio);
        return new SolidColorBrush(Color.FromRgb(Mix(from.R, to.R), Mix(from.G, to.G), Mix(from.B, to.B)));
    }

    private static SolidColorBrush FrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public static BitmapSource? DecodePicture(string? picture)
    {
        if (picture is null)
            return null;
        var bytes = Convert.FromBase64String(picture);
        if (!bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) || bytes.Length < 24)
            throw new FormatException("底图必须使用内嵌 PNG。");
        var width = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16));
        var height = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20));
        if (width is < 1 or > 800 || height is < 1 or > 800)
            throw new FormatException("底图尺寸不能超过 800 × 800。");
        using var stream = new MemoryStream(bytes);
        return BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
    }

    public static string EncodePicture(string file, int width, int height)
    {
        if (new FileInfo(file).Length > 12_000_000)
            throw new FormatException("请选择小于 12 MB 的图片。");
        using var stream = File.OpenRead(file);
        var source = new BitmapImage();
        source.BeginInit();
        source.StreamSource = stream;
        source.DecodePixelWidth = width;
        source.DecodePixelHeight = height;
        source.CacheOption = BitmapCacheOption.OnLoad;
        source.EndInit();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var buffer = new MemoryStream();
        encoder.Save(buffer);
        return Convert.ToBase64String(buffer.ToArray());
    }

    private static double Normalize(double value, CanvasWidget widget) =>
        Math.Clamp((value - widget.Minimum) / (widget.Maximum - widget.Minimum), 0, 1);

    private static void DrawHardwareIcon(DrawingContext dc, Rect rect, string icon, SolidColorBrush ink)
    {
        const int size = 48;
        var scale = Math.Min(rect.Width, rect.Height) / size;
        dc.PushTransform(new TranslateTransform(rect.X + (rect.Width - size * scale) / 2,
            rect.Y + (rect.Height - size * scale) / 2));
        dc.PushTransform(new ScaleTransform(scale, scale));
        var colour = ink.Color;
        var background = new SolidColorBrush(Color.FromArgb(45, colour.R, colour.G, colour.B));
        dc.DrawRoundedRectangle(background, null, new Rect(0, 0, size, size), 10, 10);
        var outline = new Pen(ink, 1.5);
        if (icon == "cpu")
        {
            dc.DrawRoundedRectangle(null, outline, new Rect(13, 13, 22, 22), 4, 4);
            dc.DrawRoundedRectangle(null, outline, new Rect(19, 19, 10, 10), 2, 2);
            for (var pin = 17; pin <= 31; pin += 7)
            {
                dc.DrawLine(outline, new Point(pin, 8), new Point(pin, 13));
                dc.DrawLine(outline, new Point(pin, 35), new Point(pin, 40));
                dc.DrawLine(outline, new Point(8, pin), new Point(13, pin));
                dc.DrawLine(outline, new Point(35, pin), new Point(40, pin));
            }
        }
        else if (icon == "gpu")
        {
            dc.DrawRoundedRectangle(null, outline, new Rect(8, 13, 33, 21), 4, 4);
            dc.DrawLine(outline, new Point(5, 11), new Point(5, 36));
            dc.DrawEllipse(null, outline, new Point(17, 23.5), 5, 5);
            dc.DrawEllipse(null, outline, new Point(31, 23.5), 5, 5);
            dc.DrawLine(outline, new Point(14, 26), new Point(20, 21));
            dc.DrawLine(outline, new Point(28, 26), new Point(34, 21));
            dc.DrawLine(outline, new Point(12, 37), new Point(27, 37));
        }
        else
        {
            for (var row = 12; row <= 26; row += 14)
            {
                dc.DrawRoundedRectangle(null, outline, new Rect(6, row, 36, 10), 2, 2);
                for (var chip = 11; chip <= 31; chip += 10)
                    dc.DrawRoundedRectangle(ink, null, new Rect(chip, row + 2, 6, 6), 1, 1);
            }
        }
        dc.Pop();
        dc.Pop();
    }

    private static SolidColorBrush BrushOr(string hex, SolidColorBrush fallback) => string.IsNullOrEmpty(hex)
        ? fallback : new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));

    private static void Write(DrawingContext dc, string value, double x, double y, double size,
        double width, Brush brush, bool centered = false, bool right = false)
    {
        var text = new FormattedText(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            Face, Math.Max(1, size), brush, 1)
        {
            MaxTextWidth = Math.Max(1, width), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis,
            TextAlignment = centered ? TextAlignment.Center : right ? TextAlignment.Right : TextAlignment.Left
        };
        dc.DrawText(text, new(x, y));
    }
}
