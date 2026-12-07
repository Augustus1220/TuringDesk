// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TuringDesk.Protocol;

namespace TuringDesk.Desktop;

internal static class PanelArtwork
{
    private static readonly Brush Background = Brush("#10181C");
    private static readonly Brush Surface = Brush("#1B282C");
    private static readonly Brush Accent = Brush("#9BE6C6");
    private static readonly Brush Secondary = Brush("#ABCAF8");
    private static readonly Brush Text = Brush("#F0F6F3");
    private static readonly Brush Muted = Brush("#A9BABB");
    private static readonly Pen Line = Stroke(Brush("#384D51"), 1);
    private static readonly Pen CpuLine = Stroke(Accent, 2.5);
    private static readonly Pen GpuLine = Stroke(Secondary, 2.5);
    private static readonly Typeface Regular = new("Segoe UI");
    private static readonly Typeface Bold = new(new FontFamily("Segoe UI"), FontStyles.Normal,
        FontWeights.SemiBold, FontStretches.Normal);

    public static RenderTargetBitmap Render(PanelOrientation orientation, Sample data, IReadOnlyList<Sample> history)
    {
        var landscape = orientation is PanelOrientation.Landscape or PanelOrientation.ReverseLandscape;
        var (width, height) = landscape ? (800, 480) : (480, 800);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Background, null, new(0, 0, width, height));
            dc.DrawEllipse(Accent, null, new(30, 38), 4, 4);
            Label(dc, "TURINGDESK", 43, 21, 24, Text, true);
            Label(dc, data.Time == default ? "—" : data.Time.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                width - 24, 27, 16, Muted, alignRight: true);
            dc.DrawLine(Line, new(25, 68), new(width - 25, 68));
            if (landscape)
            {
                Chart(dc, new(24, 85, 370, 244), "CPU", data.Cpu, null, Accent, CpuLine, history, false);
                Chart(dc, new(406, 85, 370, 244), "GPU", data.Gpu, data.GpuTemperature, Secondary, GpuLine, history, true);
                Metric(dc, new(24, 343, 241, 111), "MEMORY", Percent(data.Memory), Accent);
                Metric(dc, new(279, 343, 241, 111), "DOWNLOAD", Rate(data.Download), Muted);
                Metric(dc, new(534, 343, 242, 111), "UPLOAD", Rate(data.Upload), Muted);
            }
            else
            {
                Chart(dc, new(24, 85, 432, 224), "CPU", data.Cpu, null, Accent, CpuLine, history, false);
                Chart(dc, new(24, 325, 432, 224), "GPU", data.Gpu, data.GpuTemperature, Secondary, GpuLine, history, true);
                Metric(dc, new(24, 565, 432, 96), "MEMORY", Percent(data.Memory), Accent);
                Metric(dc, new(24, 674, 209, 98), "DOWNLOAD", Rate(data.Download), Muted);
                Metric(dc, new(247, 674, 209, 98), "UPLOAD", Rate(data.Upload), Muted);
            }
        }
        var frame = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        frame.Render(visual);
        frame.Freeze();
        return frame;
    }

    private static void Chart(DrawingContext dc, Rect rect, string title, double? value, double? temperature,
        Brush color, Pen pen, IReadOnlyList<Sample> history, bool gpu)
    {
        dc.DrawRoundedRectangle(Surface, Line, rect, 18, 18);
        Label(dc, title, rect.Left + 20, rect.Top + 12, 18, color, true);
        Label(dc, Percent(value), rect.Left + 19, rect.Top + 38, 43, Text, true);
        if (temperature is double degrees)
            Label(dc, $"{degrees:0} °C", rect.Right - 20, rect.Top + 53, 24, Text, true, alignRight: true);
        var graph = new Rect(rect.Left + 20, rect.Top + 111, rect.Width - 40, rect.Height - 146);
        foreach (var fraction in new[] { 0.0, 0.5, 1.0 })
        {
            var y = graph.Top + graph.Height * fraction;
            dc.DrawLine(Line, new(graph.Left, y), new(graph.Right, y));
        }
        if (history.Count != 0)
        {
            var end = history[^1].Time;
            Point? previous = null;
            DateTime previousTime = default;
            foreach (var sample in history)
            {
                var age = (end - sample.Time).TotalSeconds;
                if (age is < 0 or > 60)
                    continue;
                var reading = gpu ? sample.Gpu : sample.Cpu;
                if (reading is not double load)
                {
                    previous = null;
                    continue;
                }
                var point = new Point(graph.Right - graph.Width * age / 60,
                    graph.Bottom - graph.Height * Math.Clamp(load, 0, 100) / 100);
                if (previous is Point start && (sample.Time - previousTime).TotalSeconds <= 5)
                    dc.DrawLine(pen, start, point);
                else
                    dc.DrawEllipse(color, null, point, 2, 2);
                previous = point;
                previousTime = sample.Time;
            }
        }
        Label(dc, "60 S", graph.Left, rect.Bottom - 26, 12, Muted);
        Label(dc, "0–100%", graph.Right, rect.Bottom - 26, 12, Muted, alignRight: true);
    }

    private static void Metric(DrawingContext dc, Rect rect, string title, string value, Brush accent)
    {
        dc.DrawRoundedRectangle(Surface, Line, rect, 14, 14);
        Label(dc, title, rect.Left + 16, rect.Top + 13, 15, accent, true);
        Label(dc, value, rect.Left + 16, rect.Top + 35, 26, Text, true);
    }

    private static string Percent(double? value) => value is double number ? $"{number:0}%" : "—";

    private static string Rate(double? value) => value switch
    {
        null => "—",
        >= 1024 * 1024 * 1024 => $"{value / (1024 * 1024 * 1024):0.0} GB/s",
        >= 1024 * 1024 => $"{value / (1024 * 1024):0.0} MB/s",
        >= 1024 => $"{value / 1024:0.0} KB/s",
        _ => $"{value:0} B/s",
    };

    private static void Label(DrawingContext dc, string text, double x, double y, double size, Brush brush,
        bool bold = false, bool alignRight = false)
    {
        var label = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            bold ? Bold : Regular, size, brush, 1);
        dc.DrawText(label, new(x - (alignRight ? label.Width : 0), y));
    }

    private static Brush Brush(string value)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
        brush.Freeze();
        return brush;
    }

    private static Pen Stroke(Brush brush, double thickness)
    {
        var pen = new Pen(brush, thickness);
        pen.Freeze();
        return pen;
    }
}
