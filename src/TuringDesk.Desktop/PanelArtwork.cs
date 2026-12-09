// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TuringDesk.Protocol;

namespace TuringDesk.Desktop;

internal sealed class PanelArtwork
{
    public static readonly PanelArtwork Light = new(MonochromeTheme.Light);
    public static readonly PanelArtwork Dark = new(MonochromeTheme.Dark);
    private readonly Brush Background, Surface, Accent, Secondary, Text, Muted;
    private readonly Brush FpsFill, FpsInk;
    private readonly Pen Line, CpuLine, GpuLine;
    private static readonly Typeface Regular = new("Segoe UI");
    private static readonly Typeface Bold = new(new FontFamily("Segoe UI"), FontStyles.Normal,
        FontWeights.SemiBold, FontStretches.Normal);

    private PanelArtwork(IReadOnlyDictionary<string, SolidColorBrush> palette)
    {
        Background = palette["Background"];
        Surface = palette["Surface"];
        Accent = palette["Accent"];
        Secondary = Muted = palette["Muted"];
        Text = palette["Text"];
        var light = ReferenceEquals(palette, MonochromeTheme.Light);
        FpsFill = FrozenBrush(light ? "#E1EDF1" : "#192B34");
        FpsInk = FrozenBrush(light ? "#1D4857" : "#BFEAF0");
        Line = Stroke(palette["Line"], 1);
        CpuLine = Stroke(Accent, 2.5);
        GpuLine = Stroke(Secondary, 2.5);
    }

    public RenderTargetBitmap Render(PanelOrientation orientation, Sample data, IReadOnlyList<Sample> history,
        DashboardLayout layout)
    {
        var landscape = orientation is PanelOrientation.Landscape or PanelOrientation.ReverseLandscape;
        var (width, height) = landscape ? (800, 480) : (480, 800);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Background, null, new(0, 0, width, height));
            dc.DrawEllipse(Accent, null, new(30, 38), 4, 4);
            Label(dc, layout.Title, 43, 21, 24, Text, true, maxWidth: width - 150);
            Label(dc, data.Time == default ? "—" : data.Time.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                width - 24, 27, 16, Muted, alignRight: true);
            dc.DrawLine(Line, new(25, 68), new(width - 25, 68));
            if (landscape)
            {
                Chart(dc, new(24, 85, 370, 244), "CPU", data.Cpu, null, Accent, CpuLine, history, false);
                Chart(dc, new(406, 85, 370, 244), "GPU", data.Gpu, data.GpuTemperature, Secondary, GpuLine, history, true, data);
                Card(dc, new(24, 343, 241, 111), layout, 0, data);
                Card(dc, new(279, 343, 241, 111), layout, 1, data);
                Card(dc, new(534, 343, 242, 111), layout, 2, data);
            }
            else
            {
                Chart(dc, new(24, 85, 432, 224), "CPU", data.Cpu, null, Accent, CpuLine, history, false);
                Chart(dc, new(24, 325, 432, 224), "GPU", data.Gpu, data.GpuTemperature, Secondary, GpuLine, history, true, data);
                Card(dc, new(24, 565, 432, 96), layout, 0, data);
                Card(dc, new(24, 674, 209, 98), layout, 1, data);
                Card(dc, new(247, 674, 209, 98), layout, 2, data);
            }
        }
        var frame = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        frame.Render(visual);
        frame.Freeze();
        return frame;
    }

    private void Chart(DrawingContext dc, Rect rect, string title, double? value, double? temperature,
        Brush color, Pen pen, IReadOnlyList<Sample> history, bool gpu, Sample data = default)
    {
        dc.DrawRoundedRectangle(Surface, Line, rect, 18, 18);
        Label(dc, title, rect.Left + 20, rect.Top + 12, 18, color, true);
        if (gpu)
        {
            var right = rect.Right - 19;
            dc.DrawRoundedRectangle(FpsFill, null, new Rect(right - 114, rect.Top + 10, 114, 37), 9, 9);
            Label(dc, Metrics.Get("game-fps").Format(data), right - 43, rect.Top + 10, 26, FpsInk, true, alignRight: true);
            Label(dc, "FPS", right - 9, rect.Top + 19, 14, FpsInk, true, alignRight: true);
        }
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

    private static Brush FrozenBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    private void Card(DrawingContext dc, Rect rect, DashboardLayout layout, int slot, Sample sample)
    {
        var metric = Metrics.Get(layout.Cards[slot]);
        dc.DrawRoundedRectangle(Surface, Line, rect, 14, 14);
        Label(dc, metric.ScreenLabel, rect.Left + 16, rect.Top + 13, 15, slot == 0 ? Accent : Muted, true);
        Label(dc, metric.Format(sample), rect.Left + 16, rect.Top + 35, 26, Text, true);
    }

    private static string Percent(double? value) => value is double number ? $"{number:0}%" : "—";

    private static void Label(DrawingContext dc, string text, double x, double y, double size, Brush brush,
        bool bold = false, bool alignRight = false, double? maxWidth = null)
    {
        var label = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            bold ? Bold : Regular, size, brush, 1);
        if (maxWidth is double width)
        {
            label.MaxTextWidth = width;
            label.MaxLineCount = 1;
            label.Trimming = TextTrimming.CharacterEllipsis;
        }
        dc.DrawText(label, new(x - (alignRight ? label.Width : 0), y));
    }

    private static Pen Stroke(Brush brush, double thickness)
    {
        var pen = new Pen(brush, thickness);
        pen.Freeze();
        return pen;
    }
}
