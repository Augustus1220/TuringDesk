// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace TuringDesk.Desktop;

internal sealed record Metric(string Id, string Label, string ScreenLabel, Func<Sample, string> Format,
    string Provider = "Windows");

internal static class Metrics
{
    private const double BytesPerCapacityUnit = 1024 * 1024 * 1024;

    public static readonly IReadOnlyList<Metric> All =
    [
        new("memory-usage", "内存使用率", "MEMORY LOAD", s => Unit(s.Memory, "%")),
        new("memory-used", "内存已用", "RAM USED", s => Capacity(s.RamUsed)),
        new("memory-total", "内存容量", "RAM TOTAL", s => Capacity(s.RamTotal)),
        External("dimm-1-temperature", "内存条 1 温度", "DIMM 1 TEMP", " °C", "0.0", ExternalSensors.HwInfo),
        External("dimm-2-temperature", "内存条 2 温度", "DIMM 2 TEMP", " °C", "0.0", ExternalSensors.HwInfo),
        new("download", "下载速度", "DOWNLOAD", s => Rate(s.Download)),
        new("upload", "上传速度", "UPLOAD", s => Rate(s.Upload)),
        new("game-fps", "游戏帧率 (FPS)", "FPS", s => Unit(s.GameFps, ""),
            ExternalSensors.HwInfo),
        new("cpu-load", "CPU 负载", "CPU LOAD", s => Unit(s.Cpu, "%")),
        External("cpu-temperature", "CPU 温度", "CPU TEMP", " °C", "0.0"),
        External("cpu-clock", "CPU 频率", "CPU CLOCK", " MHz"),
        External("cpu-voltage", "CPU 核心电压", "CPU VOLTAGE", " V", "0.000", ExternalSensors.HwInfo),
        External("cpu-package-power", "CPU 封装功耗", "CPU PACKAGE", " W", "0.0"),
        new("gpu-load", "GPU 负载", "GPU LOAD", s => Unit(s.Gpu, "%"), ExternalSensors.HwInfo),
        new("gpu-temperature", "GPU 温度", "GPU TEMP", s => Unit(s.GpuTemperature, " °C"), ExternalSensors.HwInfo),
        new("gpu-clock", "GPU 核心频率", "GPU CLOCK", s => Unit(s.GpuClock, " MHz"), ExternalSensors.HwInfo),
        new("gpu-memory-clock", "显存频率", "MEMORY CLOCK", s => Unit(s.GpuMemoryClock, " MHz"), ExternalSensors.HwInfo),
        new("gpu-vram-used", "显存已用", "VRAM USED", s => Capacity(s.GpuVramUsed), ExternalSensors.HwInfo),
        new("gpu-vram-total", "显存容量", "VRAM TOTAL", s => Capacity(s.GpuVramTotal), ExternalSensors.HwInfo),
        new("gpu-vram-percent", "显存使用率", "VRAM LOAD", s => Unit(VramPercent(s), "%"), ExternalSensors.HwInfo),
        new("gpu-vram-summary", "显存已用 / 总量", "VRAM USED", s =>
            s.GpuVramUsed.HasValue && s.GpuVramTotal is > 0
                ? $"{s.GpuVramUsed / BytesPerCapacityUnit:0.#} / {s.GpuVramTotal / BytesPerCapacityUnit:0.#} GB" : "—", ExternalSensors.HwInfo),
        new("cpu-clock-ghz", "CPU 频率 GHz", "CPU CLOCK", s => Unit(s.Sensor("cpu-clock")?.Value / 1000, " GHz", "0.00"), ExternalSensors.HwInfo),
        new("gpu-clock-ghz", "GPU 频率 GHz", "GPU CLOCK", s => Unit(s.GpuClock / 1000, " GHz", "0.00"), ExternalSensors.HwInfo),
        new("gpu-power", "GPU 功耗", "GPU POWER", s => Unit(s.GpuPower, " W", "0.0"), ExternalSensors.HwInfo),
        External("gpu-voltage", "GPU 核心电压", "GPU VOLTAGE", " V", "0.000"),
    ];
    private static readonly IReadOnlyDictionary<string, Metric> ById = All.ToDictionary(m => m.Id);

    public static Metric Get(string id) => ById[id];
    public static bool IsKnown(string? id) => id is not null && ById.ContainsKey(id);

    public static double? Number(string id, Sample sample) => id switch
    {
        "cpu-load" => sample.Cpu, "gpu-load" => sample.Gpu, "gpu-temperature" => sample.GpuTemperature,
        "memory-usage" => sample.Memory, "memory-used" => sample.RamUsed / BytesPerCapacityUnit,
        "memory-total" => sample.RamTotal / BytesPerCapacityUnit,
        "download" => sample.Download / 1048576.0, "upload" => sample.Upload / 1048576.0,
        "game-fps" => sample.GameFps,
        "gpu-clock" => sample.GpuClock, "gpu-memory-clock" => sample.GpuMemoryClock,
        "gpu-vram-used" => sample.GpuVramUsed / BytesPerCapacityUnit, "gpu-vram-total" => sample.GpuVramTotal / BytesPerCapacityUnit,
        "gpu-vram-percent" => VramPercent(sample), "cpu-clock-ghz" => sample.Sensor("cpu-clock")?.Value / 1000,
        "gpu-clock-ghz" => sample.GpuClock / 1000, "gpu-power" => sample.GpuPower, _ => sample.Sensor(id)?.Value
    };

    private static double? VramPercent(Sample sample) =>
        sample.GpuVramUsed is double used && sample.GpuVramTotal is > 0 ? Math.Clamp(100 * used / sample.GpuVramTotal.Value, 0, 100) : sample.Sensor("gpu-vram-percent")?.Value;

    public static double Scale(string id) => id switch
    {
        "cpu-clock" => 6500, "cpu-package-power" => 250, "cpu-voltage" or "gpu-voltage" => 2,
        "gpu-clock" => 3500, "gpu-memory-clock" => 15000, "gpu-power" => 400,
        "gpu-vram-used" or "gpu-vram-total" => 16,
        "memory-used" or "memory-total" => 32,
        "game-fps" => 240,
        _ => 100
    };

    private static Metric External(string id, string label, string screenLabel, string unit, string format = "0",
        string provider = ExternalSensors.HwInfo) =>
        new(id, label, screenLabel, sample => Unit(sample.Sensor(id)?.Value, unit, format), provider);

    private static string Unit(double? value, string suffix, string format = "0") =>
        value is double number ? number.ToString(format) + suffix : "—";

    private static string Capacity(double? value) => Unit(value / BytesPerCapacityUnit, " GB", "0.#");

    private static string Rate(double? value) => value switch
    {
        null => "—",
        >= 1024 * 1024 * 1024 => Unit(value / (1024 * 1024 * 1024), " GB/s", "0.0"),
        >= 1024 * 1024 => Unit(value / (1024 * 1024), " MB/s", "0.0"),
        >= 1024 => Unit(value / 1024, " KB/s", "0.0"),
        _ => Unit(value, " B/s")
    };
}

internal sealed record DashboardLayout(string Title, string[] Cards)
{
    private const int Version = 1;
    public const int MaxTitle = 24;
    public static DashboardLayout Default => new("TURINGDESK", ["memory-usage", "download", "upload"]);
    public bool IsValid => Title is { Length: > 0 and <= MaxTitle } && !string.IsNullOrWhiteSpace(Title) &&
                           !Title.Any(char.IsControl) && Cards is { Length: 3 } && Cards.All(Metrics.IsKnown);

    public string ToJson() => JsonSerializer.Serialize(new { version = Version, title = Title, cards = Cards },
        new JsonSerializerOptions { WriteIndented = true });

    public static DashboardLayout Parse(string text)
    {
        if (text.Length > 4096)
            throw new FormatException("内容过长。请只复制布局 JSON。");
        text = text.Trim();
        if (text.StartsWith("```", StringComparison.Ordinal) && text.EndsWith("```", StringComparison.Ordinal))
        {
            var firstLine = text.IndexOf('\n');
            if (firstLine >= 0 && firstLine < text.Length - 3)
                text = text[(firstLine + 1)..^3].Trim();
        }
        using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 8 });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 3 ||
            !root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number ||
            !version.TryGetInt32(out var number) || number != Version ||
            !root.TryGetProperty("title", out var title) || title.ValueKind != JsonValueKind.String ||
            !root.TryGetProperty("cards", out var cards) || cards.ValueKind != JsonValueKind.Array ||
            cards.GetArrayLength() != 3 || cards.EnumerateArray().Any(card => card.ValueKind != JsonValueKind.String))
            throw new FormatException("布局需要 version: 1、title 和三个 cards 指标。");
        var layout = new DashboardLayout(title.GetString()!.Trim(), cards.EnumerateArray().Select(card => card.GetString()!).ToArray());
        if (!layout.IsValid)
            throw new FormatException("标题须为 1–24 字符，三个指标都必须来自模板列表。");
        return layout;
    }

    public string Prompt()
    {
        var metrics = string.Join("\n", Metrics.All.Select(metric => $"- {metric.Id}：{metric.Label}"));
        return $"""
请为我的 TuringDesk 5 寸副屏生成布局。上部 CPU/GPU 曲线固定，下方三个卡片可自定义。
我的需求：[例如：排查游戏时显存是否吃紧，优先显示显存已用、显存频率、GPU 功耗]
只输出 JSON，不要其他说明。version 为 1，title 最多 24 字符，cards 必须恰好有三个下列指标 ID。不要添加其他字段、代码、链接或命令。

可用指标：
{metrics}

当前布局（请按需求修改）：
{ToJson()}
""";
    }
}
