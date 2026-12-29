// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace TuringDesk.Desktop;

internal readonly record struct SensorReading(double Value, string Source, string Channel);

internal sealed record ExternalSample(IReadOnlyDictionary<string, SensorReading> Readings,
    bool HwInfoConnected);

internal sealed class ExternalSensors
{
    public const string HwInfo = "HWiNFO";
    private DateTime? hwInfoStarted;
    private DateTimeOffset hwInfoCheckedAt;
    public ExternalSample ReadHwInfoOnly()
    {
        var readings = new Dictionary<string, SensorReading>();
        var now = DateTimeOffset.UtcNow;
        var connected = TryReadHwInfo(readings, now);
        return new(readings, connected);
    }

    internal static bool IsCpuCoreVoltage(string label) => label.Trim().ToUpperInvariant() is
        "CPU CORE" or "CPU CORE VOLTAGE" or "CPU VOLTAGE" or "CORE (SVI2 TFN)" or "CORE (SVI3 TFN)" or
        "CPU CORE VOLTAGE (SVI2 TFN)" or "CPU CORE VOLTAGE (SVI3 TFN)" or
        "CPU VDDCR_VDD VOLTAGE (SVI3 TFN)" or "VDDCR_VDD VOLTAGE (SVI3 TFN)" or
        "CPU VDDCR_VDD 电压 (SVI3 TFN)" or "VDDCR_VDD 电压 (SVI3 TFN)";

    private static void AddDimmReadings(IEnumerable<SensorReading?> slots, Dictionary<string, SensorReading> readings)
    {
        var index = 0;
        foreach (var reading in slots)
        {
            if (++index > 2)
                break;
            if (reading is { } value)
                readings[$"dimm-{index}-temperature"] = value;
        }
    }

    private static bool TryDisplayValue(string? text, string unit, out double value)
    {
        value = 0;
        if (text is null) return false;
        text = text.Trim().Replace("℃", "°C", StringComparison.Ordinal);
        var suffix = unit == "V" && text.EndsWith("mV", StringComparison.OrdinalIgnoreCase) ? "mV" : unit;
        if (!text.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            return false;
        var number = text[..^suffix.Length].Trim().Replace(',', '.');
        if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            return false;
        if (suffix == "mV") value /= 1000;
        return true;
    }

    private bool TryReadHwInfo(Dictionary<string, SensorReading> readings, DateTimeOffset now)
    {
        const string path = @"Software\HWiNFO64\VSB";
        try
        {
            using var user = Registry.CurrentUser.OpenSubKey(path);
            using var machine = Registry.LocalMachine.OpenSubKey(path);
            if (user is null && machine is null) return false;
            var started = HwInfoProcessStart(now);
            return started is not null && (ReadRecentHwInfo(user, started.Value, readings) ||
                ReadRecentHwInfo(machine, started.Value, readings));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    // Enumerating every process each round just to date the registry export is
    // wasteful. The export's own write time still has to be fresh, so a cached
    // start time cannot make stale values look current.
    private DateTime? HwInfoProcessStart(DateTimeOffset now)
    {
        var lifetime = hwInfoStarted is null ? TimeSpan.FromSeconds(5) : TimeSpan.FromSeconds(30);
        if (now - hwInfoCheckedAt < lifetime)
            return hwInfoStarted;
        hwInfoCheckedAt = now;
        return hwInfoStarted = FindHwInfoProcessStart();
    }

    internal static DateTime? HwInfoProcessStart() => FindHwInfoProcessStart();

    private static DateTime? FindHwInfoProcessStart()
    {
        using var self = Process.GetCurrentProcess();
        var processes = Process.GetProcessesByName("HWiNFO64");
        try
        {
            foreach (var process in processes)
            {
                try
                {
                    if (process.SessionId == self.SessionId && !process.HasExited)
                        return process.StartTime.ToUniversalTime();
                }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
            return null;
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }

    private static bool ReadRecentHwInfo(RegistryKey? key, DateTime started, Dictionary<string, SensorReading> readings)
    {
        if (key is null || RegQueryInfoKey(key.Handle, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, out var lastWrite) != 0)
            return false;
        var age = DateTime.UtcNow.ToFileTimeUtc() - lastWrite;
        return lastWrite >= started.ToFileTimeUtc() && age >= 0 && age <= TimeSpan.FromSeconds(15).Ticks &&
            ReadHwInfo(key.GetValueNames(), name => key.GetValue(name) as string, readings);
    }

    [DllImport("advapi32.dll", EntryPoint = "RegQueryInfoKeyW")]
    private static extern int RegQueryInfoKey(SafeRegistryHandle key, nint className, nint classLength,
        nint reserved, nint subkeys, nint maxSubkeyLength, nint maxClassLength, nint values,
        nint maxValueNameLength, nint maxValueLength, nint securityDescriptor, out long lastWrite);

    internal static bool ReadHwInfo(IEnumerable<string> names, Func<string, string?> get,
        Dictionary<string, SensorReading> readings)
    {
        var values = new Dictionary<string, (int Priority, SensorReading Reading)>();
        var gpus = new Dictionary<string, Dictionary<string, (int Priority, SensorReading Reading)>>(StringComparer.OrdinalIgnoreCase);
        var dimms = new Dictionary<string, SensorReading?>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in names)
        {
            if (!key.StartsWith("Sensor", StringComparison.OrdinalIgnoreCase) ||
                !int.TryParse(key.AsSpan(6), NumberStyles.None, CultureInfo.InvariantCulture, out _))
                continue;
            var index = key[6..];
            var group = get(key);
            var label = get("Label" + index)?.Trim();
            if (string.IsNullOrWhiteSpace(group) || string.IsNullOrWhiteSpace(label))
                continue;
            var display = get("Value" + index);
            var description = $"{group} · {label}";
            var name = label.ToUpperInvariant();
            if ((group.StartsWith("DDR5 DIMM", StringComparison.OrdinalIgnoreCase) ||
                 group.StartsWith("DDR4 DIMM", StringComparison.OrdinalIgnoreCase) ||
                 group.StartsWith("DIMM", StringComparison.OrdinalIgnoreCase)) &&
                name is "SPD HUB TEMPERATURE" or "DIMM TEMPERATURE" or "SPD HUB 温度" or "DIMM 温度" or "SPD 温度")
            {
                dimms.TryAdd(group, null);
                if (TryDisplayValue(display, "°C", out var temperature) && temperature is >= -40 and <= 125)
                    dimms[group] = new(temperature, HwInfo, description);
                continue;
            }
            var target = values;
            (string? Id, string Unit, int Priority) metric = (null, "", 0);
            if (group.StartsWith("CPU [#", StringComparison.OrdinalIgnoreCase))
                metric = name switch
                {
                    "TOTAL CPU USAGE" or "CPU 总使用率" => ("cpu-load", "%", 0),
                    "CPU (TCTL/TDIE)" => ("cpu-temperature", "°C", 0),
                    "CPU (TCTL/TDIE) 温度" or "CPU 温度" => ("cpu-temperature", "°C", 0),
                    "CPU PACKAGE" => ("cpu-temperature", "°C", 1),
                    "CPU DIE (AVERAGE)" => ("cpu-temperature", "°C", 2),
                    "CPU CCD1 (TDIE)" => ("cpu-temperature", "°C", 3),
                    "AVERAGE EFFECTIVE CLOCK" => ("cpu-clock", "MHz", 0),
                    "平均有效频率" => ("cpu-clock", "MHz", 0),
                    "CORE CLOCKS" => ("cpu-clock", "MHz", 1),
                    "核心频率" => ("cpu-clock", "MHz", 1),
                    "CPU PACKAGE POWER" or "CPU PACKAGE POWER (SMU)" => ("cpu-package-power", "W", 0),
                    "CPU 封装功耗" or "CPU 封装功率" or "CPU 封装功率 (SMU)" => ("cpu-package-power", "W", 0),
                    _ when IsCpuCoreVoltage(label) => ("cpu-voltage", "V", name.Contains("SVI", StringComparison.Ordinal) ? 0 : 1),
                    _ => metric
                };
            else if (group.StartsWith("GPU [#", StringComparison.OrdinalIgnoreCase))
            {
                metric = name switch
                {
                    "GPU CORE LOAD" or "GPU USAGE" or "GPU 核心使用率" or "GPU 使用率" => ("gpu-load", "%", 0),
                    "GPU TEMPERATURE" or "GPU 温度" => ("gpu-temperature", "°C", 0),
                    "GPU CLOCK" or "GPU CORE CLOCK" or "GPU 频率" or "GPU 核心频率" => ("gpu-clock", "MHz", 0),
                    "GPU MEMORY CLOCK" or "显存频率" or "GPU 显存频率" => ("gpu-memory-clock", "MHz", 0),
                    "GPU POWER" or "TOTAL GPU POWER" or "GPU 功率" or "GPU 总功率" or "GPU 功耗" =>
                        ("gpu-power", "W", 0),
                    "GPU 输入 PP 源功率 (总和)" => ("gpu-power", "W", 1),
                    "GPU CORE VOLTAGE" or "GPU VOLTAGE" or "GPU 核心电压" or "GPU 电压" =>
                        ("gpu-voltage", "V", 0),
                    "GPU MEMORY ALLOCATED" or "GPU MEMORY USED" or "分配显存" or "显存已用" or
                        "GPU 显存已用" or "显存已分配" or "GPU 显存已分配" => ("gpu-vram-used", "capacity", 0),
                    "GPU D3D MEMORY DEDICATED" or "GPU D3D 专用显存" => ("gpu-vram-used", "capacity", 1),
                    "GPU MEMORY USAGE" or "显存使用" => ("gpu-vram-percent", "%", 0),
                    "GPU MEMORY AVAILABLE" or "可用显存" => ("gpu-vram-available", "capacity", 0),
                    "GPU MEMORY TOTAL" or "TOTAL GPU MEMORY" or "GPU MEMORY SIZE" or "显存总量" or
                        "GPU 显存总量" or "显存总容量" => ("gpu-vram-total", "capacity", 0),
                    _ => metric
                };
                if (!gpus.TryGetValue(group, out var gpuReadings))
                    gpus.Add(group, gpuReadings = []);
                target = gpuReadings;
            }
            else if (group.StartsWith("PresentMon", StringComparison.OrdinalIgnoreCase) &&
                     !IsDesktopPresenter(group))
                // HWiNFO's integrated PresentMon sensor, named after the
                // process it follows, e.g. "PresentMon [TslGame.exe]". The
                // presented rate matches what games report; the displayed
                // rate can be capped by composition, so it is only a
                // fallback. A zero rate means no game is presenting and is
                // rejected by the plausibility check below.
                metric = name switch
                {
                    "帧率 PRESENTED (AVG)" or "FRAMERATE PRESENTED (AVG)" or
                    "FRAMERATE PRESENTED" or "FRAMERATE (PRESENTED)" or "帧率（已呈现）" or "帧率 (已呈现)" or
                        "已呈现帧率" or "呈现帧率" => ("game-fps", "FPS", 0),
                    "帧率 DISPLAYED (AVG)" or "FRAMERATE DISPLAYED (AVG)" or
                    "FRAMERATE DISPLAYED" or "FRAMERATE (DISPLAYED)" or "帧率（已显示）" or "帧率 (已显示)" or
                        "已显示帧率" or "显示帧率" => ("game-fps", "FPS", 1),
                    _ => metric
                };
            else if (group.StartsWith("Network", StringComparison.OrdinalIgnoreCase) ||
                     group.StartsWith("网络", StringComparison.Ordinal))
                metric = name switch
                {
                    "CURRENT DL RATE" or "当前下载速率" => ("download", "rate", 0),
                    "CURRENT UP RATE" or "当前上传速率" => ("upload", "rate", 0),
                    _ => metric
                };
            else if (group.StartsWith("System", StringComparison.OrdinalIgnoreCase) || group.StartsWith("系统:", StringComparison.Ordinal))
                metric = name switch
                {
                    "PHYSICAL MEMORY LOAD" or "物理内存使用率" => ("memory-usage", "%", 0),
                    "PHYSICAL MEMORY USED" or "已用物理内存" => ("memory-used", "capacity", 0),
                    "TOTAL PHYSICAL MEMORY" => ("memory-total", "capacity", 0),
                    _ => metric
                };

            if (metric.Id is not { } id || !TryHwInfoValue(display, get("ValueRaw" + index), metric.Unit, out var value))
                continue;
            // This GDDR6X card reports the physical clock in HWiNFO and eight times that clock in NVML.
            if (id == "gpu-memory-clock" && group.Contains("RTX 4070 Ti SUPER", StringComparison.OrdinalIgnoreCase))
                value *= 8;
            if (HwInfoPlausible(id, value) && (!target.TryGetValue(id, out var existing) || metric.Priority < existing.Priority))
                target[id] = (metric.Priority, new(value, HwInfo, description));
        }

        // Prefer the NVIDIA adapter used by the existing NVML fallback over an integrated adapter.
        var gpu = gpus.Where(pair => pair.Value.Count != 0)
            .OrderByDescending(pair => pair.Key.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
            .ThenBy(pair => HwInfoGroupIndex(pair.Key)).FirstOrDefault().Value;
        if (gpu is not null)
        {
            // HWiNFO exports allocated and available VRAM but no total;
            // their sum is the card capacity the percentage bar needs.
            if (!gpu.ContainsKey("gpu-vram-total") &&
                gpu.TryGetValue("gpu-vram-used", out var used) && used.Priority == 0 &&
                gpu.TryGetValue("gpu-vram-available", out var available))
                gpu["gpu-vram-total"] = (0, new(used.Reading.Value + available.Reading.Value,
                    HwInfo, used.Reading.Channel + " + " + available.Reading.Channel));
            gpu.Remove("gpu-vram-available");
            foreach (var pair in gpu)
                values.Add(pair.Key, pair.Value);
        }

        foreach (var (id, sample) in values)
            readings.TryAdd(id, sample.Reading);
        AddDimmReadings(dimms.OrderBy(pair => HwInfoGroupIndex(pair.Key)).Select(pair => pair.Value), readings);
        return values.Count != 0 || dimms.Values.Any(reading => reading.HasValue);
    }

    private static bool IsDesktopPresenter(string group)
    {
        var start = group.IndexOf('[');
        var end = group.IndexOf(']');
        if (start < 0 || end <= start) return false;
        return group[(start + 1)..end].Trim().ToUpperInvariant() is
            "DWM.EXE" or "EXPLORER.EXE" or "TURINGDESK.EXE" or "CHATGPT.EXE" or
            "CHROME.EXE" or "MSEDGE.EXE" or "FIREFOX.EXE" or "MSEDGEWEBVIEW2.EXE" or
            "STEAMWEBHELPER.EXE" or "DISCORD.EXE";
    }

    private static int HwInfoGroupIndex(string group)
    {
        var start = group.IndexOf("[#", StringComparison.Ordinal) + 2;
        var end = group.IndexOf(']', start);
        return start >= 2 && end > start && int.TryParse(group.AsSpan(start, end - start), out var index)
            ? index : int.MaxValue;
    }

    private static bool TryHwInfoValue(string? display, string? raw, string unit, out double value)
    {
        value = 0;
        if (unit == "rate")
        {
            if (display is null) return false;
            foreach (var (suffix, scale) in new[] { ("GB/s", 1024.0 * 1024 * 1024), ("MB/s", 1024.0 * 1024),
                         ("KB/s", 1024.0), ("B/s", 1.0) })
                if (TryHwInfoValue(display, null, suffix, out value))
                {
                    value *= scale;
                    return true;
                }
            return false;
        }
        if (unit == "capacity")
        {
            if (display is null) return false;
            if (TryHwInfoValue(display, raw, "MB", out value) || TryHwInfoValue(display, raw, "MiB", out value))
                value *= 1024 * 1024;
            else if (TryHwInfoValue(display, raw, "GB", out value) || TryHwInfoValue(display, raw, "GiB", out value))
                value *= 1024 * 1024 * 1024;
            else return false;
            return true;
        }
        if (display is not null && display.TrimEnd().EndsWith(unit, StringComparison.OrdinalIgnoreCase) &&
            (unit != "V" || !display.TrimEnd().EndsWith("mV", StringComparison.OrdinalIgnoreCase)) &&
            double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            return true;
        if (display is not null)
        {
            display = display.Replace("\u00A0", "", StringComparison.Ordinal).Replace("\u202F", "", StringComparison.Ordinal);
            var comma = display.LastIndexOf(',');
            var dot = display.LastIndexOf('.');
            if (comma >= 0 && dot >= 0)
                display = display.Replace(comma < dot ? "," : ".", "", StringComparison.Ordinal);
            else if (comma >= 0 && unit is "MHz" or "MB" or "MiB" &&
                display.EndsWith(unit, StringComparison.OrdinalIgnoreCase) &&
                display[..^unit.Length].TrimEnd().Length - comma == 4)
                display = display.Replace(",", "", StringComparison.Ordinal);
        }
        return TryDisplayValue(display, unit, out value);
    }

    private static bool HwInfoPlausible(string id, double value) => id switch
    {
        "gpu-vram-percent" or "cpu-load" or "gpu-load" or "memory-usage" => value is >= 0 and <= 100,
        "gpu-temperature" => value is >= -40 and <= 150,
        "gpu-clock" or "gpu-memory-clock" => value is >= 0 and <= 30000,
        "gpu-vram-used" or "gpu-vram-available" or "memory-used" => value is >= 0 and <= 1L << 50,
        "gpu-vram-total" or "memory-total" => value is > 0 and <= 1L << 50,
        // Zero FPS means HWiNFO is not following a presenting game; showing
        // it would look like a frozen game instead of no game.
        "game-fps" => value is > 0 and <= 1000,
        "download" or "upload" => value is >= 0 and <= 1L << 40,
        _ => Plausible(id, value)
    };

    internal static bool Plausible(string id, double value) => id switch
    {
        "cpu-temperature" => value is >= -40 and <= 150,
        "cpu-clock" => value is > 0 and <= 15000,
        "cpu-voltage" or "gpu-voltage" => value is > 0 and <= 5,
        _ => value is >= 0 and <= 2000
    };
}
