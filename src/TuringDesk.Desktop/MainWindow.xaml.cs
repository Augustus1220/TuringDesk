// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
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
    private DashboardLayout layout;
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
    private bool? lightMode;

    public MainWindow()
    {
        settings = Preferences.Load();
        layout = settings.Layout is { IsValid: true } configured ? configured : DashboardLayout.Default;
        ApplyTheme();
        InitializeComponent();
        using (var iconStream = Application.GetResourceStream(new Uri("Assets/TuringDesk.ico", UriKind.Relative)).Stream)
        {
            using var trayIcon = new Drawing.Icon(iconStream, 32, 32);
            icon = (Drawing.Icon)trayIcon.Clone();
        }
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
        var appearance = settings.Appearance switch
        {
            AppearanceMode.Light => LightTheme,
            AppearanceMode.Dark => DarkTheme,
            _ => SystemTheme,
        };
        appearance.IsChecked = true;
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
        SourceInitialized += (_, _) => (PresentationSource.FromVisual(this) as HwndSource)?.AddHook(SystemSettingsChanged);
        Closing += CloseWindow;
    }

    private void StartSample()
    {
        if (shuttingDown || (!IsVisible && !wantedOn) || sampling is { IsCompleted: false })
            return;
        if (settings.Appearance == AppearanceMode.System)
            ApplyTheme();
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
        var frame = (lightMode == true ? PanelArtwork.Light : PanelArtwork.Dark)
            .Render(settings.Orientation, latest, history, layout);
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
                SetStatus("副屏已开启", $"{port} · 正在刷新监控画面");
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
                SetStatus("等待副屏重新连接", detail);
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
        SetStatus("正在唤醒副屏", "设备休眠时，自动识别可能需要十几秒。");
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
        SetStatus(wasOnline ? "正在关闭副屏" : "正在停止连接", "正在释放串口。");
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
                closed ? "需要时可以再次开启。" : "已停止自动连接。");
        }
        catch (Exception error) when (error is IOException or TimeoutException or UnauthorizedAccessException)
        {
            SetStatus("副屏已断开", "无法确认副屏是否关屏。");
            Debug.WriteLine(error);
        }
    }

    private void SetStatus(string status, string detail)
    {
        PanelStatus.Text = status;
        PanelDetail.Text = detail;
        StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, online ? "Success" : "Muted");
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

    private void ThemeChanged(object sender, RoutedEventArgs e)
    {
        if (!ready || sender is not RadioButton { Tag: string tag } ||
            !Enum.TryParse<AppearanceMode>(tag, out var mode))
            return;
        settings = settings with { Appearance = mode };
        ScheduleSave();
        if (ApplyTheme())
            DrawAndQueue();
    }

    private void EditDashboard(object sender, RoutedEventArgs e)
    {
        var editor = new DashboardEditor(layout) { Owner = this };
        if (editor.ShowDialog() != true)
            return;
        layout = editor.Result;
        settings = settings with { Layout = layout };
        ScheduleSave();
        DrawAndQueue();
    }

    private bool ApplyTheme()
    {
        var light = MonochromeTheme.IsLight(settings.Appearance);
        if (lightMode == light)
            return false;
        lightMode = light;
        foreach (var (role, brush) in light ? MonochromeTheme.Light : MonochromeTheme.Dark)
            Application.Current.Resources[role] = brush;
        return true;
    }

    private nint SystemSettingsChanged(nint window, int message, nint parameter, nint data, ref bool handled)
    {
        if (message == 0x001A && settings.Appearance == AppearanceMode.System && ApplyTheme())
            DrawAndQueue();
        return 0;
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
        ApplyTheme();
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

}
