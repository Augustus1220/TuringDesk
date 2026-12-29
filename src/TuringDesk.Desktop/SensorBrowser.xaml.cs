// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace TuringDesk.Desktop;

internal partial class SensorBrowser : Window
{
    private readonly Row[] rows = Metrics.All.Select(metric => new Row(metric)).ToArray();
    private readonly Func<Sample> latest;
    private readonly bool canAdd;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private DateTime? lastSampleTime;
    public string? SelectedMetric { get; private set; }

    public SensorBrowser(Func<Sample> latest, bool canAdd)
    {
        this.latest = latest;
        this.canAdd = canAdd;
        InitializeComponent();
        Refresh();
        Filter();
        timer.Tick += (_, _) => Refresh();
        Loaded += (_, _) => { Query.Focus(); timer.Start(); };
        Closed += (_, _) => timer.Stop();
    }

    private void Refresh()
    {
        var sample = latest();
        if (sample.Time == lastSampleTime)
            return;
        lastSampleTime = sample.Time;
        foreach (var row in rows)
            row.Update(sample);
        Sources.Text = $"HWiNFO · {Status(sample.External?.HwInfoConnected)}";
        Summary.Text = canAdd ? $"{rows.Count(row => row.Value != "—")} / {rows.Length} 项有读数"
                              : $"当前画布已满（最多 {CanvasLayout.MaxWidgets} 个组件）";
    }

    private static string Status(bool? available) => available == true ? "已连接" : "未连接";

    private void DragHeader(object sender, MouseButtonEventArgs e) => DragMove();

    private void FilterChanged(object sender, TextChangedEventArgs e)
    {
        if (SensorList is not null)
            Filter();
    }

    private void Filter()
    {
        var query = Query.Text.Trim();
        var matches = rows.Where(row => row.Matches(query)).ToArray();
        var selected = SensorList.SelectedItem;
        SensorList.ItemsSource = matches;
        SensorList.SelectedItem = selected;
        NoResults.Visibility = matches.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (AddButton is not null)
            AddButton.IsEnabled = canAdd && SensorList.SelectedItem is Row;
    }

    private void AddToCanvas(object sender, RoutedEventArgs e)
    {
        if (!canAdd || SensorList.SelectedItem is not Row row)
            return;
        SelectedMetric = row.Id;
        DialogResult = true;
    }

    private sealed class Row(Metric metric) : INotifyPropertyChanged
    {
        public string Id => metric.Id;
        public string Label => metric.Label;
        public string Value { get; private set; } = "—";
        public string Source { get; private set; } = metric.Provider;
        public string Details { get; private set; } = metric.Provider;

        public event PropertyChangedEventHandler? PropertyChanged;

        public bool Matches(string query) => Id.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            Label.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            Source.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            metric.Provider.Contains(query, StringComparison.OrdinalIgnoreCase);

        public void Update(Sample sample)
        {
            var reading = sample.Sensor(Id switch
            {
                "cpu-clock-ghz" => "cpu-clock",
                "gpu-clock-ghz" => "gpu-clock",
                _ => Id
            });
            var value = metric.Format(sample);
            var hint = value == "—" ? MissingSensorHint() : null;
            var source = reading?.Source ?? (hint is null ? metric.Provider : "缺少数据");
            var details = reading is { Channel.Length: > 0 } data ? $"{source} · {data.Channel}" : hint ?? source;
            var displaySource = Id == "game-fps"
                ? reading is { Channel.Length: > 0 } game
                    ? $"{source} · {game.Channel}"
                    : "HWiNFO · 等待游戏帧"
                : source;
            if ((Value, Source, Details) == (value, displaySource, details))
                return;
            (Value, Source, Details) = (value, displaySource, details);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }

        private string MissingSensorHint() => Id == "game-fps"
            ? "在 HWiNFO 中导出游戏进程的帧率 Presented (avg)，桌面进程 dwm.exe 已过滤。"
            : "请检查 HWiNFO 小工具是否导出该指标。";
    }
}
