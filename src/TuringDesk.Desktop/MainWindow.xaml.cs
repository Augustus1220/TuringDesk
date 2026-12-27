// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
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
    private BitmapSource? portraitPicture, landscapePicture, startupPicture;
    private StartupTemplate? startupTemplate;
    private Sample latest;
    private CancellationTokenSource? transferCancellation;
    private Task? transfer;
    private Task<string?>? frameWrite;
    private Task<bool>? panelStop;
    private Task? sampling;
    private Task? poweringOff;
    private long retryAt;
    private int failures;
    private bool ready;
    private bool wantedOn;
    private bool online;
    private bool shuttingDown;
    private bool canClose;
    private bool monitoringStarted, startupUpdating;
    private bool fpsPaused;
    private bool hwInfoLaunchRequested;
    private bool? lightMode;

    public MainWindow() : this(false) { }

    internal MainWindow(bool startup)
    {
        settings = Preferences.Load();
        layout = settings.Layout is { IsValid: true } configured ? configured : DashboardLayout.Default;
        settings = settings with
        {
            PortraitCanvas = settings.PortraitCanvas?.Fits(480, 800) == true ? settings.PortraitCanvas : null,
            LandscapeCanvas = settings.LandscapeCanvas?.Fits(800, 480) == true ? settings.LandscapeCanvas : null
        };
        portraitPicture = ReadPicture(settings.PortraitCanvas);
        landscapePicture = ReadPicture(settings.LandscapeCanvas);
        startupTemplate = startup ? settings.PinnedTemplate : null;
        startupPicture = ReadPicture(startupTemplate?.Canvas);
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

        var orientation = DisplayOrientation switch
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
        SilentLogin.IsChecked = settings.SilentLogin;
        PreferHwInfo.IsChecked = settings.PreferHwInfo;
        var appearance = settings.Appearance switch
        {
            AppearanceMode.Light => LightTheme,
            AppearanceMode.Dark => DarkTheme,
            _ => SystemTheme,
        };
        appearance.IsChecked = true;
        ready = true;
        RefreshStartupTemplateControls();
        UpdateHwInfoNote();

        timer.Tick += (_, _) => StartSample();
        saveTimer.Tick += (_, _) => SavePreferences();
        Loaded += (_, _) =>
        {
            FitHeightToWorkArea();
            StartMonitoring();
        };
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized)
                HideToTray();
        };
        SourceInitialized += (_, _) => (PresentationSource.FromVisual(this) as HwndSource)?.AddHook(SystemSettingsChanged);
        Closing += CloseWindow;
    }

    internal void StartMonitoring()
    {
        if (monitoringStarted) return;
        monitoringStarted = true;
        DrawAndQueue();
        timer.Start();
        StartSample();
        if (settings.AutoWake) StartDisplay();
        _ = CheckStartupAsync();
        if (settings.PreferHwInfo) _ = StartHwInfoAsync();
    }

    private void StartSample()
    {
        if (shuttingDown || sampling is { IsCompleted: false })
            return;
        if (!IsVisible && !wantedOn)
        {
            if (!fpsPaused)
            {
                fpsPaused = true;
                sampling = Task.Run(telemetry.PauseFps);
            }
            return;
        }
        fpsPaused = false;
        if (settings.Appearance == AppearanceMode.System)
            ApplyTheme();
        sampling = SampleAsync();
    }

    private async Task SampleAsync()
    {
        try
        {
            var preferHwInfo = settings.PreferHwInfo;
            var result = await Task.Run(() => telemetry.Read(preferHwInfo));
            if (shuttingDown)
                return;
            latest = result;
            UpdateHwInfoNote();
            history.Add(latest);
            history.RemoveAll(previous => (latest.Time - previous.Time).TotalSeconds > 60);
            SensorStatus.Text = $"实时传感器 · {Metrics.All.Count(metric => Metrics.Number(metric.Id, latest).HasValue)} / {Metrics.All.Count}";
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
        var custom = ActiveCanvas;
        var picture = startupTemplate is not null ? startupPicture : IsLandscape ? landscapePicture : portraitPicture;
        var frame = custom is null
            ? (lightMode == true ? PanelArtwork.Light : PanelArtwork.Dark).Render(DisplayOrientation, latest, history, layout)
            : CanvasArtwork.Render(custom, latest, history, lightMode == true, picture);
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
        transfer = SendAsync(settings with { Orientation = DisplayOrientation });
    }

    private readonly bool verifyPanel = Environment.GetCommandLineArgs().Contains("--verify-panel");
    private int verifiedStage;

    private void CaptureVerification(string? port, Sample sample)
    {
        var complete = sample.Sensor("cpu-voltage") != null && sample.Sensor("cpu-temperature") != null &&
            sample.Sensor("cpu-package-power") != null && sample.Sensor("cpu-clock") != null;
        var stage = complete ? (sample.GameFps.HasValue ? 3 : 2) : 1;
        if (stage <= verifiedStage || port is null) return;
        verifiedStage = stage;
        try
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TuringDesk");
            var encoder = new PngBitmapEncoder();
            var bitmap = BitmapSource.Create(IsLandscape ? 800 : 480, IsLandscape ? 480 : 800,
                96, 96, PixelFormats.Bgra32, null, output, (IsLandscape ? 800 : 480) * 4);
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(folder, $"panel-check-{stage}.png"));
            encoder.Save(file);
        }
        catch (Exception error) { Debug.WriteLine(error); }
    }

    private async Task SendAsync(Preferences request)
    {
        using var cancellation = new CancellationTokenSource();
        transferCancellation = cancellation;
        var sentSample = latest;
        try
        {
            frameWrite = Task.Run(() =>
            {
                panel.Configure(request.Orientation, request.Brightness);
                panel.Present(output, cancellation.Token);
                return panel.ConnectedPort;
            });
            var port = await frameWrite;
            if (wantedOn && !shuttingDown)
            {
                if (verifyPanel) CaptureVerification(port, sentSample);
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
        panelStop = null;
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
        var stopped = StopPanel();
        SetStatus(wasOnline ? "正在关闭副屏" : "正在停止连接", "正在释放串口。");
        WakeButton.IsEnabled = OffButton.IsEnabled = false;
        try
        {
            var closed = await stopped;
            if (!shuttingDown)
                SetStatus(closed ? "副屏已关闭" : "副屏未连接",
                    closed ? "需要时可以再次开启。" : "已停止自动连接。");
        }
        catch (Exception error) when (error is IOException or TimeoutException or UnauthorizedAccessException)
        {
            if (!shuttingDown)
                SetStatus("副屏已断开", "无法确认副屏是否关屏。");
            Debug.WriteLine(error);
        }
    }

    private Task<bool> StopPanel()
    {
        wantedOn = online = false;
        transferCancellation?.Cancel();
        var pending = frameWrite;
        // Windows can wait for this task during shutdown without pumping the UI dispatcher.
        return panelStop ??= Task.Run(async () =>
        {
            if (pending is not null)
            {
                try { await pending.ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                catch (Exception error) { Debug.WriteLine(error); }
            }
            var connected = panel.ConnectedPort is not null;
            panel.PowerOff();
            return connected;
        });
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
        startupTemplate = null;
        RefreshStartupTemplateControls();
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

    private async Task CheckStartupAsync()
    {
        startupUpdating = true;
        LoginLaunch.IsEnabled = false;
        try
        {
            LoginLaunch.IsChecked = await Task.Run(LoginStartup.IsEnabled);
            if (LoginLaunch.IsChecked == true)
                await Task.Run(LoginStartup.RefreshIfEnabled);
        }
        catch (Exception error) { StartupNote.Text = "暂时无法读取 Windows 自启状态。"; Debug.WriteLine(error); }
        finally { startupUpdating = false; LoginLaunch.IsEnabled = true; }
    }

    private async void LoginLaunchChanged(object sender, RoutedEventArgs e)
    {
        if (!ready || startupUpdating) return;
        var enabled = LoginLaunch.IsChecked == true;
        startupUpdating = true;
        LoginLaunch.IsEnabled = false;
        try
        {
            await Task.Run(() => LoginStartup.SetEnabled(enabled));
            StartupNote.Text = enabled ? "当前用户下次登录 Windows 时启动。" : "登录自启已关闭。";
        }
        catch (Exception error)
        {
            LoginLaunch.IsChecked = !enabled;
            StartupNote.Text = "无法更改 Windows 自启，请确认管理员权限并重试。";
            Debug.WriteLine(error);
        }
        finally { LoginLaunch.IsEnabled = true; startupUpdating = false; }
    }

    private void SilentLoginChanged(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        settings = settings with { SilentLogin = SilentLogin.IsChecked == true };
        ScheduleSave();
    }

    private async void HwInfoChanged(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        settings = settings with { PreferHwInfo = PreferHwInfo.IsChecked == true };
        ScheduleSave();
        UpdateHwInfoNote();
        if (settings.PreferHwInfo) await StartHwInfoAsync();
    }

    private async Task StartHwInfoAsync()
    {
        PreferHwInfo.IsEnabled = false;
        try { hwInfoLaunchRequested = await Task.Run(LoginStartup.StartHwInfo); }
        catch (Exception error) { Debug.WriteLine(error); hwInfoLaunchRequested = false; }
        finally
        {
            PreferHwInfo.IsEnabled = true;
            UpdateHwInfoNote();
        }
    }

    private void UpdateHwInfoNote()
    {
        var message = !settings.PreferHwInfo ? "启用后优先读取 HWiNFO 导出的数据。"
            : latest.External?.HwInfoConnected == true ? "HWiNFO 已连接。缺少的指标会使用其他来源。"
            : hwInfoLaunchRequested ? "已请求启动。若没有读数，请检查 HWiNFO 的小工具导出。"
            : "暂用其他来源。在 HWiNFO 中启用自动启动和小工具导出。";
        if (HwInfoNote.Text != message) HwInfoNote.Text = message;
    }

    private void RefreshStartupTemplateControls()
    {
        var pinned = settings.PinnedTemplate is not null;
        PinStartup.IsEnabled = ActiveCanvas is not null;
        ClearStartup.IsEnabled = pinned;
        StartupTemplateNote.Text = pinned ? "开机模板已固定，临时切换布局不会更改它。"
            : ActiveCanvas is not null ? "开机模板跟随上次布局，可固定当前模板。"
            : "应用内置或自定义模板后，即可固定为开机模板。";
    }

    private void PinStartupClick(object sender, RoutedEventArgs e)
    {
        if (ActiveCanvas is not { } canvas) return;
        SetPinnedTemplate(new StartupTemplate(DisplayOrientation, canvas));
    }

    private void ClearStartupClick(object sender, RoutedEventArgs e) => SetPinnedTemplate(null);

    private void SetPinnedTemplate(StartupTemplate? template)
    {
        var previous = settings;
        settings = settings with { PinnedTemplate = template };
        if (TrySavePreferences())
            RefreshStartupTemplateControls();
        else
        {
            settings = previous;
            StartupTemplateNote.Text = "开机模板保存失败，请重试。";
        }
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
        // The quick editor selects the classic layout for the active screen direction.
        var horizontal = IsLandscape;
        settings = settings with { Orientation = DisplayOrientation, Layout = layout };
        startupTemplate = null;
        settings = horizontal ? settings with { LandscapeQuick = true } : settings with { PortraitQuick = true };
        RefreshStartupTemplateControls();
        ScheduleSave();
        DrawAndQueue();
    }

    private void BrowseSensors(object sender, RoutedEventArgs e)
    {
        var (_, design, _) = CurrentCanvas();
        var browser = new SensorBrowser(() => latest, design.Widgets.Length < CanvasLayout.MaxWidgets) { Owner = this };
        if (browser.ShowDialog() == true && browser.SelectedMetric is { } metric)
            OpenCanvas(metric);
    }

    private void EditCanvas(object sender, RoutedEventArgs e) => OpenCanvas();

    private PanelOrientation DisplayOrientation => startupTemplate?.Orientation ?? settings.Orientation;

    private bool IsLandscape => DisplayOrientation is PanelOrientation.Landscape or PanelOrientation.ReverseLandscape;

    private CanvasLayout? ActiveCanvas => startupTemplate?.Canvas ?? (IsLandscape
        ? settings.LandscapeQuick ? null : settings.LandscapeCanvas
        : settings.PortraitQuick ? null : settings.PortraitCanvas);

    private void BrowseTemplates(object sender, RoutedEventArgs e)
    {
        var gallery = new TemplateGallery(() => (latest, history), lightMode == true, ActiveCanvas)
            { Owner = this };
        if (gallery.ShowDialog() != true || gallery.SelectedLayout is not { } selected)
            return;
        var horizontal = selected.Width > selected.Height;
        if (gallery.PinSelected)
        {
            var orientation = horizontal == IsLandscape ? DisplayOrientation :
                horizontal ? PanelOrientation.Landscape : PanelOrientation.Portrait;
            SetPinnedTemplate(new StartupTemplate(orientation, selected));
        }
        else ApplyCanvas(selected, horizontal);
    }

    private (bool Horizontal, CanvasLayout Design, CanvasLayout Preset) CurrentCanvas()
    {
        var horizontal = IsLandscape;
        var preset = CanvasLayout.FromQuick(horizontal ? 800 : 480, horizontal ? 480 : 800, layout);
        var design = startupTemplate?.Canvas ?? (horizontal ? settings.LandscapeCanvas : settings.PortraitCanvas) ?? preset;
        return (horizontal, design, preset);
    }

    private void OpenCanvas(string? sensor = null)
    {
        var (horizontal, design, preset) = CurrentCanvas();
        if (sensor is not null)
        {
            var card = new CanvasWidget(WidgetKind.Card, (design.Width - 198) / 2, (design.Height - 96) / 2,
                198, 96, Metric: sensor, Maximum: Metrics.Scale(sensor));
            design = design with { Widgets = [.. design.Widgets, card] };
        }
        var editor = new CanvasEditor(design, preset, lightMode == true, () => (latest, history),
            selectLast: sensor is not null) { Owner = this };
        if (editor.ShowDialog() == true)
            ApplyCanvas(editor.Result, horizontal);
    }

    private void ApplyCanvas(CanvasLayout design, bool horizontal)
    {
        settings = settings with { Orientation = DisplayOrientation };
        startupTemplate = null;
        if (horizontal)
        {
            settings = settings with { LandscapeCanvas = design, LandscapeQuick = false };
            landscapePicture = ReadPicture(design);
            if (!IsLandscape)
            {
                Landscape.IsChecked = true;
                return;
            }
        }
        else
        {
            settings = settings with { PortraitCanvas = design, PortraitQuick = false };
            portraitPicture = ReadPicture(design);
            if (IsLandscape)
            {
                Portrait.IsChecked = true;
                return;
            }
        }
        RefreshStartupTemplateControls();
        ScheduleSave();
        DrawAndQueue();
    }

    private static BitmapSource? ReadPicture(CanvasLayout? design)
    {
        try { return CanvasArtwork.DecodePicture(design?.Picture); }
        catch (Exception error) when (error is FormatException or NotSupportedException or IOException or ArgumentException)
        { Debug.WriteLine(error); return null; }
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

    private void SavePreferences() => TrySavePreferences();

    private bool TrySavePreferences()
    {
        saveTimer.Stop();
        try
        {
            settings.Save();
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine(error);
            return false;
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
        FitHeightToWorkArea();
        Activate();
        ApplyTheme();
        DrawAndQueue();
        StartSample();
    }

    private void FitHeightToWorkArea()
    {
        if (WindowState != WindowState.Normal ||
            PresentationSource.FromVisual(this) is not HwndSource { CompositionTarget: { } target } source)
            return;

        var workArea = Forms.Screen.FromHandle(source.Handle).WorkingArea;
        var fromDevice = target.TransformFromDevice;
        var top = fromDevice.Transform(new Point(workArea.Left, workArea.Top)).Y;
        var bottom = fromDevice.Transform(new Point(workArea.Left, workArea.Bottom)).Y;
        var availableHeight = bottom - top;
        if (availableHeight <= 0)
            return;

        MinHeight = Math.Min(480, availableHeight);
        if (Height > availableHeight)
            Height = availableHeight;
        if (double.IsFinite(Top))
            Top = Math.Clamp(Top, top, Math.Max(top, bottom - Height));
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

    private Task<bool> BeginShutdown()
    {
        if (shuttingDown)
            return panelStop!;
        shuttingDown = true;
        timer.Stop();
        var stopped = StopPanel();
        SavePreferences();
        return stopped;
    }

    internal void EndWindowsSession()
    {
        var stopped = BeginShutdown();
        canClose = true;
        try { _ = Task.WhenAll(stopped, Task.Run(telemetry.StopFps)).Wait(TimeSpan.FromSeconds(3)); }
        catch (AggregateException error) { Debug.WriteLine(error); }
    }

    private async void CloseWindow(object? sender, CancelEventArgs e)
    {
        if (canClose)
            return;
        e.Cancel = true;
        if (shuttingDown)
            return;
        var stopped = BeginShutdown();
        try
        {
            await Task.WhenAll(stopped, sampling ?? Task.CompletedTask);
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
        }
        finally
        {
            panel.Dispose();
            try { telemetry.Dispose(); }
            catch (Exception error) { Debug.WriteLine(error); }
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
