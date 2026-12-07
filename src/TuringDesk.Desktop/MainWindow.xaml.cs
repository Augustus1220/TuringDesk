// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TuringDesk.Protocol;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace TuringDesk.Desktop;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly DisplaySession panel = new();
    private readonly Telemetry telemetry = new();
    private readonly List<Sample> history = new(32);
    private readonly byte[] output = new byte[480 * 800 * 4];
    private readonly Forms.NotifyIcon tray;
    private readonly Drawing.Icon icon;
    private Preferences settings;
    private Sample latest;
    private CancellationTokenSource? transferCancellation;
    private Task? transfer;
    private Task? sampling;
    private Task? poweringOff;
    private long retryAt;
    private int failures;
    private bool ready;
    private bool wantedOn;
    private bool online;
    private bool shuttingDown;
    private bool canClose;

    public MainWindow()
    {
        settings = Preferences.Load();
        InitializeComponent();
        icon = CreateTrayIcon();
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("打开控制台", null, (_, _) => Dispatcher.BeginInvoke(ShowConsole));
        menu.Items.Add("退出 TuringDesk", null, (_, _) => Dispatcher.BeginInvoke(Close));
        tray = new() { Icon = icon, Text = "TuringDesk · 副屏控制台", ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += (_, _) => Dispatcher.BeginInvoke(ShowConsole);

        var orientation = settings.Orientation switch
        {
            PanelOrientation.ReversePortrait => ReversePortrait,
            PanelOrientation.Landscape => Landscape,
            PanelOrientation.ReverseLandscape => ReverseLandscape,
            _ => Portrait,
        };
        orientation.IsChecked = true;
        Brightness.Value = settings.Brightness;
        BrightnessValue.Text = $"{settings.Brightness}%";
        AutoWake.IsChecked = settings.AutoWake;
        ready = true;

        timer.Tick += (_, _) => StartSample();
        saveTimer.Tick += (_, _) => SavePreferences();
        Loaded += (_, _) =>
        {
            DrawAndQueue();
            timer.Start();
            StartSample();
            if (settings.AutoWake)
                StartDisplay();
        };
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized)
                HideToTray();
        };
        Closing += CloseWindow;
    }

    private void StartSample()
    {
        if (shuttingDown || (!IsVisible && !wantedOn) || sampling is { IsCompleted: false })
            return;
        sampling = SampleAsync();
    }

    private async Task SampleAsync()
    {
        try
        {
            var result = await Task.Run(telemetry.Read);
            if (shuttingDown)
                return;
            latest = result;
            history.Add(latest);
            history.RemoveAll(previous => (latest.Time - previous.Time).TotalSeconds > 60);
            SensorStatus.Text = latest.Gpu.HasValue ? "Windows · NVIDIA 实时数据" : "Windows 实时数据 · 显卡数据不可用";
            SampleTime.Text = $"更新于 {latest.Time:HH:mm:ss}";
            DrawAndQueue();
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            SensorStatus.Text = "传感器暂不可用，将自动重试";
            latest = default;
            if (!shuttingDown)
                DrawAndQueue();
        }
    }

    private void DrawAndQueue()
    {
        if (shuttingDown)
            return;
        var send = wantedOn && transfer is not { IsCompleted: false } && Stopwatch.GetTimestamp() >= retryAt;
        if (!IsVisible && !send)
            return;
        var frame = PanelArtwork.Render(settings.Orientation, latest, history);
        if (IsVisible)
        {
            PanelPreview.Width = frame.PixelWidth;
            PanelPreview.Height = frame.PixelHeight;
            PanelPreview.Source = frame;
            Resolution.Text = $"{frame.PixelWidth} × {frame.PixelHeight}";
        }
        if (!send)
            return;
        frame.CopyPixels(output, frame.PixelWidth * 4, 0);
        transfer = SendAsync(settings);
    }

    private async Task SendAsync(Preferences request)
    {
        using var cancellation = new CancellationTokenSource();
        transferCancellation = cancellation;
        try
        {
            var port = await Task.Run(() =>
            {
                panel.Configure(request.Orientation, request.Brightness);
                panel.Present(output, cancellation.Token);
                return panel.ConnectedPort;
            });
            if (wantedOn && !shuttingDown)
            {
                online = true;
                failures = 0;
                SetStatus("副屏已开启", $"{port} · 正在刷新监控画面", "#9BE6C6");
            }
        }
        catch (OperationCanceledException)
        {
            // Off and exit wait for the current serial operation before disposing it.
        }
        catch (Exception error) when (error is IOException or TimeoutException or UnauthorizedAccessException or NotSupportedException)
        {
            if (wantedOn && !shuttingDown)
            {
                online = false;
                var seconds = 1 << Math.Min(3, ++failures);
                retryAt = Stopwatch.GetTimestamp() + seconds * Stopwatch.Frequency;
                var detail = error is UnauthorizedAccessException || error.InnerException is UnauthorizedAccessException
                    ? "串口被占用。退出其他副屏程序后会自动重试。"
                    : "检查 USB 连接，副屏恢复后会自动重试。";
                SetStatus("等待副屏重新连接", detail, "#F2CC9D");
                Debug.WriteLine(error);
            }
        }
        finally
        {
            transferCancellation = null;
        }
    }

    private void StartDisplay()
    {
        if (wantedOn || shuttingDown || poweringOff is { IsCompleted: false })
            return;
        wantedOn = true;
        retryAt = failures = 0;
        SetStatus("正在唤醒副屏", "设备休眠时，自动识别可能需要十几秒。", "#F2CC9D");
        DrawAndQueue();
    }

    private void WakePanel(object sender, RoutedEventArgs e) => StartDisplay();

    private void SwitchOff(object sender, RoutedEventArgs e)
    {
        if (wantedOn && poweringOff is not { IsCompleted: false })
            poweringOff = PowerOffAsync();
    }

    private async Task PowerOffAsync()
    {
        var wasOnline = online;
        wantedOn = online = false;
        SetStatus(wasOnline ? "正在关闭副屏" : "正在停止连接", "正在释放串口。", "#A9B9BF");
        WakeButton.IsEnabled = OffButton.IsEnabled = false;
        transferCancellation?.Cancel();
        try
        {
            if (transfer is not null)
                await transfer;
            // The connection might complete between the click and cancellation.
            var closed = await Task.Run(() =>
            {
                if (panel.ConnectedPort is null)
                    return false;
                panel.PowerOff();
                return true;
            });
            SetStatus(closed ? "副屏已关闭" : "副屏未连接",
                closed ? "需要时可以再次开启。" : "已停止自动连接。", "#A9B9BF");
        }
        catch (Exception error) when (error is IOException or TimeoutException or UnauthorizedAccessException)
        {
            SetStatus("副屏已断开", "无法确认副屏是否关屏。", "#F2CC9D");
            Debug.WriteLine(error);
        }
    }

    private void SetStatus(string status, string detail, string color)
    {
        PanelStatus.Text = status;
        PanelDetail.Text = detail;
        StatusDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        WakeButton.IsEnabled = !wantedOn && !shuttingDown;
        OffButton.IsEnabled = wantedOn && !shuttingDown;
        OffButton.Content = wantedOn && !online ? "停止连接" : "关闭副屏";
    }

    private void OrientationChanged(object sender, RoutedEventArgs e)
    {
        if (!ready || sender is not RadioButton { Tag: string tag } ||
            !Enum.TryParse<PanelOrientation>(tag, out var orientation))
            return;
        settings = settings with { Orientation = orientation };
        ScheduleSave();
        DrawAndQueue();
    }

    private void BrightnessChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!ready)
            return;
        var brightness = (int)Math.Round(e.NewValue);
        settings = settings with { Brightness = brightness };
        BrightnessValue.Text = $"{brightness}%";
        ScheduleSave();
    }

    private void AutoWakeChanged(object sender, RoutedEventArgs e)
    {
        if (!ready)
            return;
        settings = settings with { AutoWake = AutoWake.IsChecked == true };
        ScheduleSave();
    }

    private void ScheduleSave()
    {
        saveTimer.Stop();
        saveTimer.Start();
    }

    private void SavePreferences()
    {
        saveTimer.Stop();
        try
        {
            settings.Save();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine(error);
        }
    }

    private void SendToTray(object sender, RoutedEventArgs e) => HideToTray();
    private void ExitApplication(object sender, RoutedEventArgs e) => Close();

    private void HideToTray()
    {
        Hide();
        PanelPreview.Source = null;
    }

    internal void ShowConsole()
    {
        if (shuttingDown)
            return;
        Show();
        WindowState = WindowState.Normal;
        Activate();
        DrawAndQueue();
        StartSample();
    }

    private void TitleDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
            return;
        if (e.ClickCount == 2)
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        else
            DragMove();
    }

    private async void CloseWindow(object? sender, CancelEventArgs e)
    {
        if (canClose)
            return;
        e.Cancel = true;
        if (shuttingDown)
            return;
        shuttingDown = true;
        timer.Stop();
        SavePreferences();
        transferCancellation?.Cancel();
        try
        {
            await Task.WhenAll(sampling ?? Task.CompletedTask, transfer ?? Task.CompletedTask,
                poweringOff ?? Task.CompletedTask);
            await Task.Run(panel.Dispose);
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
        }
        finally
        {
            telemetry.Dispose();
            tray.Visible = false;
            tray.ContextMenuStrip?.Dispose();
            tray.Dispose();
            icon.Dispose();
        }
        canClose = true;
        // The first close event returns before starting a second close.
        _ = Dispatcher.BeginInvoke(Close);
    }

    private static Drawing.Icon CreateTrayIcon()
    {
        using var bitmap = new Drawing.Bitmap(32, 32);
        using var graphics = Drawing.Graphics.FromImage(bitmap);
        graphics.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var fill = new Drawing.SolidBrush(Drawing.Color.FromArgb(155, 230, 198));
        using var stroke = new Drawing.Pen(Drawing.Color.FromArgb(24, 49, 41), 2);
        graphics.FillEllipse(fill, 1, 1, 30, 30);
        graphics.DrawRectangle(stroke, 7, 8, 18, 13);
        graphics.DrawLine(stroke, 16, 21, 16, 25);
        graphics.DrawLine(stroke, 11, 25, 21, 25);
        var handle = bitmap.GetHicon();
        try
        {
            using var source = Drawing.Icon.FromHandle(handle);
            return (Drawing.Icon)source.Clone();
        }
        finally
        {
            _ = DestroyIcon(handle);
        }
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint icon);
}
