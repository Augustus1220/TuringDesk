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
    private static readonly Typeface Face = new(new FontFamily("Segoe UI"), FontStyles.Normal,
        FontWeights.SemiBold, FontStretches.Normal);

    public static RenderTargetBitmap Render(CanvasLayout layout, Sample sample, IReadOnlyList<Sample> history,
        bool light, BitmapSource? picture)
    {
        var palette = light ? MonochromeTheme.Light : MonochromeTheme.Dark;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var bounds = new Rect(0, 0, layout.Width, layout.Height);
            dc.DrawRectangle(BrushOr(layout.Background, palette["Background"]), null, bounds);
            if (picture is not null)
                dc.DrawImage(picture, bounds);
            foreach (var widget in layout.Widgets)
            {
                var rect = new Rect(widget.X, widget.Y, widget.Width, widget.Height);
                dc.PushClip(new RectangleGeometry(rect));
                DrawWidget(dc, rect, widget, palette, sample, history);
                dc.Pop();
            }
        }
        var frame = new RenderTargetBitmap(layout.Width, layout.Height, 96, 96, PixelFormats.Pbgra32);
        frame.Render(visual);
        frame.Freeze();
        return frame;
    }

    private static void DrawWidget(DrawingContext dc, Rect rect, CanvasWidget widget,
        IReadOnlyDictionary<string, SolidColorBrush> palette, Sample sample, IReadOnlyList<Sample> history)
    {
        var ink = BrushOr(widget.Color, palette["Text"]);
        var metric = Metrics.Get(widget.Metric);
        var current = metric.Format(sample);
        var title = string.IsNullOrEmpty(widget.Text) ? metric.ScreenLabel : widget.Text;
        var width = Math.Max(1, rect.Width - 20);
        var ratio = Metrics.Number(widget.Metric, sample) is double number ? Normalize(number, widget) : 0;
        var frame = new Pen(palette["Line"], 1);
        if (widget.Kind == WidgetKind.Background)
        {
            dc.DrawRoundedRectangle(BrushOr(widget.Color, palette["Raised"]), null, rect, 10, 10);
            return;
        }
        if (widget.Kind is WidgetKind.Text or WidgetKind.Number)
        {
            Write(dc, widget.Kind == WidgetKind.Text ? widget.Text : current,
                rect.X + 5, rect.Y + 2, widget.Font, Math.Max(1, rect.Width - 10), ink);
            return;
        }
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
            dc.DrawRoundedRectangle(palette["Line"], null, bar, 2.5, 2.5);
            if (ratio > 0)
                dc.DrawRoundedRectangle(ink, null, new(bar.X, bar.Y, bar.Width * ratio, bar.Height), 2.5, 2.5);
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
                if (age is < 0 or > 60 || Metrics.Number(widget.Metric, point) is not double value)
                {
                    last = null;
                    continue;
                }
                var pos = new Point(graph.Right - graph.Width * age / 60,
                    graph.Bottom - graph.Height * Normalize(value, widget));
                if (last is Point from)
                    dc.DrawLine(pen, from, pos);
                else
                    dc.DrawEllipse(ink, null, pos, 1.5, 1.5);
                last = pos;
            }
        }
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

    private static Brush BrushOr(string hex, Brush fallback) => string.IsNullOrEmpty(hex)
        ? fallback : new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));

    private static void Write(DrawingContext dc, string value, double x, double y, double size,
        double width, Brush brush, bool centered = false)
    {
        var text = new FormattedText(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            Face, Math.Max(1, size), brush, 1)
        {
            MaxTextWidth = Math.Max(1, width), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis,
            TextAlignment = centered ? TextAlignment.Center : TextAlignment.Left
        };
        dc.DrawText(text, new(x, y));
    }
}
