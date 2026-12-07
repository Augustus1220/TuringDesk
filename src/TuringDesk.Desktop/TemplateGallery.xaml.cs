// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace TuringDesk.Desktop;

internal partial class TemplateGallery : Window
{
    private readonly Func<(Sample Current, IReadOnlyList<Sample> History)> readings;
    private readonly CanvasLayout? current;
    private readonly bool light;
    private readonly bool editing;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private CanvasLayout? selected;
    private BitmapSource? picture;
    private DateTime? lastSample;

    public CanvasLayout? SelectedLayout => selected;
    public bool PinSelected { get; private set; }

    public TemplateGallery(Func<(Sample Current, IReadOnlyList<Sample> History)> readings,
        bool preferLight, CanvasLayout? current, bool editing = false)
    {
        this.readings = readings;
        this.current = current;
        this.editing = editing;
        light = preferLight;
        InitializeComponent();
        if (editing)
        {
            ConfirmButton.Content = "载入画布";
            PinButton.Visibility = Visibility.Collapsed;
        }
        SaveControls.Visibility = current is { IsValid: true } ? Visibility.Visible : Visibility.Collapsed;
        var templates = CanvasTemplates.Portrait;
        AddChoice(new("黑色 · 竖屏", templates.Dark));
        AddChoice(new("白色 · 竖屏", templates.Light));
        try
        {
            foreach (var item in UserTemplates.Load()) AddChoice(item);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Feedback.Text = "暂时无法读取已保存的模板。";
        }
        Choices.SelectedIndex = preferLight && Choices.Items.Count > 1 && !editing ? 1 : 0;
        timer.Tick += (_, _) => Refresh();
        Loaded += (_, _) => { Choices.Focus(); timer.Start(); };
        Closed += (_, _) => timer.Stop();
    }

    private void AddChoice(SavedTemplate item)
    {
        if (!editing || item.Layout.Fits(current!.Width, current.Height))
            Choices.Items.Add(item);
    }

    private void SelectTemplate(object sender, SelectionChangedEventArgs e)
    {
        selected = (Choices.SelectedItem as SavedTemplate)?.Layout;
        ConfirmButton.IsEnabled = PinButton.IsEnabled = selected is not null;
        picture = null;
        Preview.Source = null;
        lastSample = null;
        if (selected is not { } canvas)
        {
            if (Feedback.Text.Length == 0) Feedback.Text = "此方向还没有已保存的模板。";
            return;
        }
        try { picture = CanvasArtwork.DecodePicture(canvas.Picture); }
        catch (Exception error) when (error is FormatException or IOException or NotSupportedException or ArgumentException)
        {
            Feedback.Text = "模板底图无法读取，已显示其余组件。";
        }
        Refresh();
    }

    private void SaveCurrent(object sender, RoutedEventArgs e)
    {
        if (current is null) return;
        try
        {
            var record = UserTemplates.Save(TemplateName.Text, current);
            AddChoice(record);
            Choices.SelectedItem = record;
            Choices.ScrollIntoView(record);
            TemplateName.Clear();
            Feedback.Text = $"已保存「{record.Name}」。";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException)
        {
            Feedback.Text = error is FormatException ? error.Message : "无法保存模板，请检查本地存储权限。";
        }
    }

    private void Refresh()
    {
        if (selected is not { } canvas) return;
        var (sample, history) = readings();
        if (sample.Time == lastSample) return;
        lastSample = sample.Time;
        Preview.Source = CanvasArtwork.Render(canvas, sample, history, light, picture);
    }

    private void MoveWindow(object sender, MouseButtonEventArgs e) => DragMove();
    private void Confirm(object sender, RoutedEventArgs e) => DialogResult = true;
    private void Pin(object sender, RoutedEventArgs e) { PinSelected = true; DialogResult = true; }
}
