// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace TuringDesk.Desktop;

internal partial class CanvasEditor : Window
{
    private sealed record Row(int Index, string Label);
    private readonly int width, height;
    private readonly CanvasLayout defaultDesign;
    private readonly bool light;
    private readonly Func<(Sample Current, IReadOnlyList<Sample> History)> readings;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private List<CanvasWidget> widgets;
    private string background;
    private string? picture;
    private BitmapSource? decodedPicture;
    private Dictionary<int, CanvasWidget>? dragStart;
    private Point origin;
    private bool resize, loading;
    private long lastRender;
    public CanvasLayout Result { get; private set; }

    public CanvasEditor(CanvasLayout design, CanvasLayout reset, bool light,
        Func<(Sample Current, IReadOnlyList<Sample> History)> readings, bool selectLast = false)
    {
        Result = design;
        defaultDesign = reset;
        this.light = light;
        this.readings = readings;
        (width, height) = (design.Width, design.Height);
        widgets = [.. design.Widgets];
        background = design.Background;
        picture = design.Picture;
        InitializeComponent();
        CanvasDescription.Text = $"{width} × {height} px · 左上角 (0, 0)";
        HitCanvas.Width = CanvasImage.Width = Outline.Width = width;
        HitCanvas.Height = CanvasImage.Height = Outline.Height = height;
        CanvasColor.Text = background;
        MetricBox.ItemsSource = Metrics.All;
        if (picture is not null)
        {
            try { decodedPicture = CanvasArtwork.DecodePicture(picture); }
            catch (Exception error) when (error is FormatException or NotSupportedException or IOException or ArgumentException) { picture = null; }
        }
        Reload(selectLast ? [widgets.Count - 1] : []);
        timer.Tick += (_, _) => Draw();
        Loaded += (_, _) => timer.Start();
        Closed += (_, _) => timer.Stop();
    }

    private CanvasLayout Current() => new(width, height, [.. widgets], background, picture);
    private int[] Selected() => Elements.SelectedItems.Cast<Row>().Select(row => row.Index).Order().ToArray();

    private static string KindName(WidgetKind kind) => kind switch
    {
        WidgetKind.Card => "卡片", WidgetKind.Progress => "进度条", WidgetKind.Gauge => "圆形统计",
        WidgetKind.Line => "折线", WidgetKind.Number => "数字", WidgetKind.Text => "文字",
        WidgetKind.Meter => "细进度条", WidgetKind.Icon => "硬件图标", _ => "背景块"
    };

    private void Reload(int[] selected)
    {
        loading = true;
        var rows = widgets.Select((widget, i) => new Row(i,
            $"{i + 1:D2}  {KindName(widget.Kind)} · {(string.IsNullOrEmpty(widget.Text) ? Metrics.Get(widget.Metric).Label : widget.Text)}"))
            .ToArray();
        Elements.ItemsSource = rows;
        foreach (var index in selected)
            Elements.SelectedItems.Add(rows[index]);
        loading = false;
        Inspect();
        Draw();
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!loading) { Inspect(); Draw(); }
    }

    private void Inspect()
    {
        var selected = Selected();
        Inspector.Visibility = selected.Length == 1 ? Visibility.Visible : Visibility.Collapsed;
        InspectorTitle.Text = selected.Length switch
        {
            0 => "选择组件查看属性",
            1 => "组件属性",
            _ => $"已选 {selected.Length} 个组件"
        };
        if (selected.Length != 1)
            return;
        var widget = widgets[selected[0]];
        loading = true;
        SetBounds(widget);
        TextValue.Text = widget.Text;
        TextLabel.Text = widget.Kind == WidgetKind.Icon ? "图标（cpu、gpu 或 memory）" : "文字 / 标签";
        FontValue.Text = widget.Font.ToString(CultureInfo.CurrentCulture);
        MinValue.Text = widget.Minimum.ToString(CultureInfo.CurrentCulture);
        MaxValue.Text = widget.Maximum.ToString(CultureInfo.CurrentCulture);
        ColorValue.Text = widget.Color;
        ColorByReading.Visibility = widget.Kind is WidgetKind.Text or WidgetKind.Background or WidgetKind.Icon
            ? Visibility.Collapsed : Visibility.Visible;
        ColorByReading.IsChecked = widget.ColorByValue;
        RightAligned.Visibility = widget.Kind is WidgetKind.Text or WidgetKind.Number ? Visibility.Visible : Visibility.Collapsed;
        RightAligned.IsChecked = widget.AlignRight;
        MetricBox.SelectedItem = Metrics.Get(widget.Metric);
        MetricBox.ScrollIntoView(MetricBox.SelectedItem);
        loading = false;
    }

    private void SetBounds(CanvasWidget w)
    {
        XValue.Text = w.X.ToString(); YValue.Text = w.Y.ToString();
        WValue.Text = w.Width.ToString(); HValue.Text = w.Height.ToString();
    }

    private void Draw()
    {
        lastRender = Stopwatch.GetTimestamp();
        var (sample, history) = readings();
        CanvasImage.Source = CanvasArtwork.Render(Current(), sample, history, light, decodedPicture);
        Outline.Children.Clear();
        var color = (Brush)FindResource("Action");
        var selected = Selected();
        foreach (var i in selected)
        {
            var w = widgets[i];
            var box = new Border { Width = w.Width, Height = w.Height, BorderBrush = color, BorderThickness = new(2) };
            Canvas.SetLeft(box, w.X); Canvas.SetTop(box, w.Y);
            Outline.Children.Add(box);
            if (selected.Length == 1)
            {
                var grip = new Rectangle { Width = 10, Height = 10, Fill = color };
                Canvas.SetLeft(grip, w.X + w.Width - 10); Canvas.SetTop(grip, w.Y + w.Height - 10);
                Outline.Children.Add(grip);
            }
        }
    }

    private void AddClick(object sender, RoutedEventArgs e)
    {
        if (widgets.Count >= CanvasLayout.MaxWidgets) { Feedback.Text = $"每张画布最多 {CanvasLayout.MaxWidgets} 个组件。"; return; }
        var kind = Enum.Parse<WidgetKind>((string)((Button)sender).Tag);
        var (w, h) = kind switch
        {
            WidgetKind.Gauge => (152, 160), WidgetKind.Progress => (202, 86), WidgetKind.Line => (235, 154),
            WidgetKind.Text or WidgetKind.Number => (200, 60), WidgetKind.Meter => (240, 18),
            WidgetKind.Icon => (44, 44), _ => (198, 96)
        };
        var insert = new CanvasWidget(kind, (width - w) / 2, (height - h) / 2, w, h,
            Text: kind == WidgetKind.Text ? "自定义文字" : kind == WidgetKind.Icon ? "cpu" : "",
            ColorByValue: kind == WidgetKind.Meter);
        widgets.Add(insert);
        Reload([widgets.Count - 1]);
        Feedback.Text = "可拖动组件，也可在右侧输入坐标。";
    }

    private void DeleteClick(object sender, RoutedEventArgs e)
    {
        foreach (var index in Selected().Reverse()) widgets.RemoveAt(index);
        Reload([]);
    }

    private void LayerClick(object sender, RoutedEventArgs e)
    {
        var selection = Selected();
        if (selection.Length != 1) { Feedback.Text = "请选择一个组件调整图层。"; return; }
        var from = selection[0];
        var to = Math.Clamp(from + int.Parse((string)((Button)sender).Tag), 0, widgets.Count - 1);
        (widgets[from], widgets[to]) = (widgets[to], widgets[from]);
        Reload([to]);
    }

    private CanvasWidget Fit(CanvasWidget w)
    {
        var sizeX = Math.Clamp(w.Width, 16, width);
        var sizeY = Math.Clamp(w.Height, 16, height);
        return w with { Width = sizeX, Height = sizeY, X = Math.Clamp(w.X, 0, width - sizeX), Y = Math.Clamp(w.Y, 0, height - sizeY) };
    }

    private void AlignClick(object sender, RoutedEventArgs e)
    {
        var selection = Selected();
        if (selection.Length < 2) { Feedback.Text = "按住 Ctrl 多选两个或更多组件。"; return; }
        var chosen = selection.Select(i => widgets[i]).ToArray();
        var left = chosen.Min(w => w.X); var top = chosen.Min(w => w.Y);
        var right = chosen.Max(w => w.X + w.Width); var bottom = chosen.Max(w => w.Y + w.Height);
        var action = (string)((Button)sender).Tag;
        if (action is "xspace" or "yspace")
        {
            if (selection.Length < 3) { Feedback.Text = "等距需要至少三个组件。"; return; }
            var horizontal = action == "xspace";
            var ordered = selection.OrderBy(i => horizontal ? widgets[i].X : widgets[i].Y);
            var available = horizontal ? right - left : bottom - top;
            var occupied = chosen.Sum(w => horizontal ? w.Width : w.Height);
            if (occupied > available) { Feedback.Text = "间距不足，先拉开两端组件。"; return; }
            var gap = (double)(available - occupied) / (selection.Length - 1);
            double cursor = horizontal ? left : top;
            foreach (var i in ordered)
            {
                var w = widgets[i];
                var next = (int)Math.Round(cursor);
                widgets[i] = horizontal ? w with { X = next } : w with { Y = next };
                cursor += (horizontal ? w.Width : w.Height) + gap;
            }
            Reload(selection);
            Feedback.Text = "组件已等距排列。";
            return;
        }
        foreach (var i in selection)
        {
            var w = widgets[i];
            widgets[i] = Fit(action switch
            {
                "left" => w with { X = left }, "right" => w with { X = right - w.Width },
                "xcenter" => w with { X = (left + right - w.Width) / 2 },
                "top" => w with { Y = top }, "bottom" => w with { Y = bottom - w.Height },
                "ycenter" => w with { Y = (top + bottom - w.Height) / 2 },
                "width" => w with { Width = chosen[0].Width }, _ => w with { Height = chosen[0].Height }
            });
        }
        Reload(selection);
        Feedback.Text = "选中组件已对齐。";
    }

    private void BeginDrag(object sender, MouseButtonEventArgs e)
    {
        origin = e.GetPosition(HitCanvas);
        var selection = Selected().ToList();
        var hit = widgets.FindLastIndex(w => new Rect(w.X, w.Y, w.Width, w.Height).Contains(origin));
        resize = false;
        if (selection.Count == 1)
        {
            var w = widgets[selection[0]];
            resize = Math.Abs(w.X + w.Width - origin.X) < 12 && Math.Abs(w.Y + w.Height - origin.Y) < 12;
            if (resize) hit = selection[0];
        }
        if (hit < 0) { Reload([]); return; }
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            if (!selection.Remove(hit)) selection.Add(hit);
            Reload([.. selection]);
            return;
        }
        if (!selection.Contains(hit)) { selection = [hit]; Reload([hit]); }
        dragStart = selection.ToDictionary(i => i, i => widgets[i]);
        HitCanvas.CaptureMouse();
        e.Handled = true;
    }

    private void Drag(object sender, MouseEventArgs e)
    {
        if (dragStart is null || e.LeftButton != MouseButtonState.Pressed) return;
        var delta = e.GetPosition(HitCanvas) - origin;
        var step = Snap.IsChecked == true ? 8 : 1;
        var dx = (int)Math.Round(delta.X / step) * step;
        var dy = (int)Math.Round(delta.Y / step) * step;
        if (!resize)
        {
            dx = Math.Clamp(dx, -dragStart.Values.Min(w => w.X), width - dragStart.Values.Max(w => w.X + w.Width));
            dy = Math.Clamp(dy, -dragStart.Values.Min(w => w.Y), height - dragStart.Values.Max(w => w.Y + w.Height));
        }
        foreach (var (i, w) in dragStart)
            widgets[i] = resize ? w with
            {
                Width = Math.Clamp(w.Width + dx, 16, width - w.X),
                Height = Math.Clamp(w.Height + dy, 16, height - w.Y)
            } : w with { X = w.X + dx, Y = w.Y + dy };
        if (dragStart.Count == 1) SetBounds(widgets[dragStart.Keys.First()]);
        if (Stopwatch.GetElapsedTime(lastRender).TotalMilliseconds >= 32) Draw();
    }

    private void EndDrag(object sender, MouseButtonEventArgs e)
    {
        dragStart = null;
        HitCanvas.ReleaseMouseCapture();
        Draw();
    }

    private void CancelDrag(object sender, MouseEventArgs e) { dragStart = null; Draw(); }

    private void MetricChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loading || MetricBox.SelectedItem is not Metric metric || Selected().Length != 1) return;
        var index = Selected()[0];
        if (widgets[index].Metric != metric.Id)
        {
            MinValue.Text = "0";
            MaxValue.Text = Metrics.Scale(metric.Id).ToString(CultureInfo.CurrentCulture);
        }
        Feedback.Text = "点击「更新组件属性」确认指标和量程。";
    }

    private bool TryUpdate()
    {
        var selected = Selected();
        if (selected.Length != 1) return true;
        var color = ColorValue.Text.Trim();
        if (!int.TryParse(XValue.Text, out var x) || !int.TryParse(YValue.Text, out var y) ||
            !int.TryParse(WValue.Text, out var w) || !int.TryParse(HValue.Text, out var h) ||
            !int.TryParse(FontValue.Text, out var font) || font is < 8 or > 96 ||
            !double.TryParse(MinValue.Text, out var min) || !double.TryParse(MaxValue.Text, out var max) ||
            !double.IsFinite(min) || !double.IsFinite(max - min) || max <= min || !CanvasLayout.ValidColor(color) ||
            TextValue.Text.Any(char.IsControl))
        {
            Feedback.Text = "请检查坐标、8–96 的字号、有效量程和 #RRGGBB 色值。";
            return false;
        }
        var i = selected[0];
        if (widgets[i].Kind == WidgetKind.Icon && !CanvasLayout.IsIcon(TextValue.Text))
        {
            Feedback.Text = "硬件图标可填写 cpu、gpu 或 memory。";
            return false;
        }
        widgets[i] = Fit(widgets[i] with { X = x, Y = y, Width = w, Height = h,
            Metric = (MetricBox.SelectedItem as Metric)?.Id ?? widgets[i].Metric, Font = font,
            Text = TextValue.Text, Color = color, Minimum = min, Maximum = max,
            ColorByValue = ColorByReading.IsChecked == true, AlignRight = RightAligned.IsChecked == true });
        Reload(selected);
        return true;
    }

    private void UpdateClick(object sender, RoutedEventArgs e) { if (TryUpdate()) Feedback.Text = "组件已更新。"; }

    private bool SetBackground()
    {
        var value = CanvasColor.Text.Trim();
        if (!CanvasLayout.ValidColor(value)) { Feedback.Text = "背景色需要 #RRGGBB，留空则跟随主题。"; return false; }
        background = value;
        return true;
    }

    private void UpdateBackground(object sender, RoutedEventArgs e) { if (SetBackground()) Draw(); }
    private void ClearPicture(object sender, RoutedEventArgs e) { decodedPicture = null; picture = null; Draw(); }

    private void PictureClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "图片|*.png;*.jpg;*.jpeg;*.bmp" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var encoded = CanvasArtwork.EncodePicture(dialog.FileName, width, height);
            var image = CanvasArtwork.DecodePicture(encoded);
            picture = encoded;
            decodedPicture = image;
            Draw();
        }
        catch (Exception error) when (error is FormatException or IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        { Feedback.Text = "无法读取图片。请选择小于 12 MB 的 PNG、JPG 或 BMP。"; }
    }

    private void ApplyClick(object sender, RoutedEventArgs e)
    {
        if (!TryUpdate() || !SetBackground()) return;
        Result = Current();
        DialogResult = true;
    }

    private void DefaultClick(object sender, RoutedEventArgs e) => Load(defaultDesign);

    private void ChooseTemplate(object sender, RoutedEventArgs e)
    {
        if (!TryUpdate() || !SetBackground()) return;
        var gallery = new TemplateGallery(readings, light, Current(), editing: true) { Owner = this };
        if (gallery.ShowDialog() != true || gallery.SelectedLayout is not { } selected)
            return;
        Load(selected);
        Feedback.Text = "模板已载入，可调整后应用到副屏。";
    }

    private void Load(CanvasLayout design)
    {
        var image = CanvasArtwork.DecodePicture(design.Picture);
        widgets = [.. design.Widgets]; background = design.Background; CanvasColor.Text = background;
        picture = design.Picture; decodedPicture = image;
        Reload([]);
    }

    private void CopyClick(object sender, RoutedEventArgs e)
    {
        if (TryUpdate() && SetBackground()) Copy(Current().ToJson(), "布局已复制，可作为独立方案保存。");
    }

    private void PromptClick(object sender, RoutedEventArgs e)
    {
        if (!TryUpdate() || !SetBackground()) return;
        var ids = string.Join(", ", Metrics.All.Select(metric => metric.Id));
        Copy($"为我的 {width}×{height} 副屏生成 JSON 画布。\n需求：[输入你的布局要求]\n原点左上，坐标和宽高使用整数像素，不超面板边界，宽高至少 16。version 为 2，最多 {CanvasLayout.MaxWidgets} 个组件。kind 可选 card、progress、meter、gauge、line、number、text、background、icon。icon 的 text 填 cpu、gpu 或 memory。meter 是不带文字的细进度条。颜色用 #RRGGBB 或空；minimum 小于 maximum；数值组件可选 colorByValue: true，按量程渐变；picture 设 null。指标 ID：{ids}。只返回 JSON。\n现有模板：\n{(Current() with { Picture = null }).ToJson()}", "AI 提示词已复制。");
    }

    private void Copy(string text, string message)
    {
        try { Clipboard.SetText(text); Feedback.Text = message; }
        catch (ExternalException) { Feedback.Text = "剪贴板忙，请重试。"; }
    }

    private void ImportClick(object sender, RoutedEventArgs e)
    {
        try { Load(CanvasLayout.Parse(Clipboard.GetText(), width, height)); Feedback.Text = "布局已导入，确认后应用。"; }
        catch (FormatException error) { Feedback.Text = error.Message; }
        catch (Exception error) when (error is JsonException or IOException or NotSupportedException or ArgumentException)
        { Feedback.Text = "无法读取布局 JSON 或内嵌底图。"; }
        catch (ExternalException) { Feedback.Text = "剪贴板忙，请重试。"; }
    }

    private void MoveWindow(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }
}
