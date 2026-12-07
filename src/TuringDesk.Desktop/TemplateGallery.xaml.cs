// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace TuringDesk.Desktop;

internal partial class TemplateGallery : Window
{
    private readonly (CanvasLayout Dark, CanvasLayout Light) templates = CanvasTemplates.Portrait;
    private readonly Func<(Sample Current, IReadOnlyList<Sample> History)> readings;
    private readonly (BitmapSource? Dark, BitmapSource? Light) pictures;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private DateTime? lastSample;

    public CanvasLayout SelectedLayout => LightChoice.IsChecked == true ? templates.Light : templates.Dark;

    public TemplateGallery(Func<(Sample Current, IReadOnlyList<Sample> History)> readings,
        bool preferLight, bool editing = false, bool switchOrientation = false)
    {
        this.readings = readings;
        pictures = (CanvasArtwork.DecodePicture(templates.Dark.Picture), CanvasArtwork.DecodePicture(templates.Light.Picture));
        InitializeComponent();
        var selected = preferLight ? LightChoice : DarkChoice;
        selected.IsChecked = true;
        if (editing)
            ConfirmButton.Content = "载入画布";
        if (switchOrientation)
            Subtitle.Text += " · 应用后切换为竖屏";
        timer.Tick += (_, _) => Refresh();
        Loaded += (_, _) => { selected.Focus(); Refresh(); timer.Start(); };
        Closed += (_, _) => timer.Stop();
    }

    private void Refresh()
    {
        var (sample, history) = readings();
        if (sample.Time == lastSample)
            return;
        lastSample = sample.Time;
        DarkPreview.Source = CanvasArtwork.Render(templates.Dark, sample, history, false, pictures.Dark);
        LightPreview.Source = CanvasArtwork.Render(templates.Light, sample, history, true, pictures.Light);
    }

    private void MoveWindow(object sender, MouseButtonEventArgs e) => DragMove();
    private void Confirm(object sender, RoutedEventArgs e) => DialogResult = true;
}
