// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace TuringDesk.Desktop;

internal readonly record struct SensorReading(double Value, string Source, string Channel);

internal sealed record ExternalSample(IReadOnlyDictionary<string, SensorReading> Readings,
    bool LibreConnected, bool AfterburnerConnected, bool HwInfoConnected = false);

internal sealed class ExternalSensors : IDisposable
{
    public const string Libre = "LibreHardwareMonitor";
    public const string Afterburner = "MSI Afterburner";
    public const string HwInfo = "HWiNFO";
    public const string CpuVoltageSources = Libre + " / " + Afterburner + " / " + HwInfo;
    public const string DimmSources = Libre + " / " + HwInfo;
    private static readonly Uri LibreEndpoint = new("http://127.0.0.1:8085/data.json");
    private static readonly HttpClient LibreHttp = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseProxy = false
    })
    {
        Timeout = TimeSpan.FromMilliseconds(500),
        MaxResponseContentBufferSize = 1024 * 1024
    };

    private DateTimeOffset retryLibre;
    private DateTimeOffset retryAfterburner;
    private DateTimeOffset retryHwInfo;
    private readonly DirectHardware direct = new();

    public ExternalSample Read(bool preferHwInfo)
    {
        var readings = new Dictionary<string, SensorReading>();
        var hwInfo = false;
        if (preferHwInfo)
            hwInfo = TryReadHwInfo(readings);

        var dimmsMissing = Missing(readings, "dimm-1-temperature", "dimm-2-temperature");
        var cpuMissing = Missing(readings, "cpu-temperature", "cpu-clock", "cpu-package-power", "cpu-voltage");
        direct.Read(readings, dimmsMissing, cpuMissing);
        var now = DateTimeOffset.UtcNow;
        var libre = false;
        var afterburner = false;
        if (now >= retryLibre && (!preferHwInfo || Missing(readings, "cpu-temperature", "cpu-clock",
                "cpu-package-power", "cpu-voltage", "gpu-voltage", "dimm-1-temperature", "dimm-2-temperature")))
        {
            libre = TryReadLibre(readings);
            if (!libre) retryLibre = now.AddSeconds(10);
        }
        if (now >= retryAfterburner && (!preferHwInfo || Missing(readings, "cpu-temperature", "cpu-clock",
                "cpu-package-power", "cpu-voltage", "gpu-voltage")))
        {
            afterburner = TryReadAfterburner(readings, now);
            if (!afterburner) retryAfterburner = now.AddSeconds(5);
        }
        if (!preferHwInfo && now >= retryHwInfo)
        {
            var alternateReadings = new Dictionary<string, SensorReading>();
            hwInfo = TryReadHwInfo(alternateReadings);
            foreach (var id in new[] { "cpu-temperature", "cpu-clock", "cpu-package-power", "cpu-voltage",
                         "dimm-1-temperature", "dimm-2-temperature" })
                if (alternateReadings.TryGetValue(id, out var reading))
                    readings.TryAdd(id, reading);
            if (!hwInfo) retryHwInfo = now.AddSeconds(10);
        }
        return new(readings, libre, afterburner, hwInfo);
    }

    private static bool Missing(Dictionary<string, SensorReading> readings, params string[] ids) =>
        ids.Any(id => !readings.ContainsKey(id));

    public void Dispose() => direct.Dispose();

    private static bool TryReadLibre(Dictionary<string, SensorReading> readings)
    {
        try
        {
            using var json = JsonDocument.Parse(LibreHttp.GetByteArrayAsync(LibreEndpoint).GetAwaiter().GetResult());
            return ReadLibre(json.RootElement, readings);
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException)
        {
            return false;
        }
    }

    internal static bool ReadLibre(JsonElement root, Dictionary<string, SensorReading> readings)
    {
        var hasSensors = false;
        var priorities = new Dictionary<string, int>();
        var read = new Dictionary<string, SensorReading>();
        var dimms = new SortedDictionary<int, SensorReading?>();
        foreach (var node in LibreNodes(root))
        {
            var hardwareParts = StringProperty(node, "HardwareId")?.Split('/');
            if (hardwareParts is ["", "memory", "dimm", var slot] && TryDimmSlot(slot, out var hardwareSlot))
                dimms.TryAdd(hardwareSlot, null);

            var id = StringProperty(node, "SensorId");
            var name = StringProperty(node, "Text");
            if (id is null || name is null)
                continue;
            hasSensors = true;
            var parts = id.Split('/');
            if (parts is ["", "memory", "dimm", var dimm, "temperature", "0"] && TryDimmSlot(dimm, out var sensorSlot))
            {
                dimms.TryAdd(sensorSlot, null);
                if (TryLibreValue(node, "°C", out var temperature) && temperature is >= -40 and <= 125)
                    dimms[sensorSlot] = new(temperature, Libre, name);
                continue;
            }
            var motherboardVcore = parts.Length >= 5 && parts[1] == "lpc" &&
                parts[^2] == "voltage" && IsMotherboardVcore(name);
            if (!motherboardVcore && parts is not ["", _, "0", _, _])
                continue;
            var metric = motherboardVcore ? ("cpu-voltage", "V", 2) : parts[1] is "amdcpu" or "intelcpu"
                ? LibreCpuMetric(parts[^2], name) : (parts[1], parts[^2], name) switch
            {
                ("gpu-nvidia", "voltage", "GPU Core") => ("gpu-voltage", "V", 0),
                ("gpu-amd" or "gpu-intel", "voltage", "GPU Core") => ("gpu-voltage", "V", 1),
                _ => default
            };
            if (metric.Item1 is not { } key || !TryLibreValue(node, metric.Item2!, out var value) ||
                !Plausible(key, value) || priorities.TryGetValue(key, out var priority) && priority <= metric.Item3)
                continue;
            priorities[key] = metric.Item3;
            read[key] = new(value, Libre, name);
        }
        AddDimmReadings(dimms.Values, read);
        foreach (var (key, reading) in read)
            readings.TryAdd(key, reading);
        return hasSensors;
    }

    internal static (string? Id, string? Unit, int Priority) LibreCpuMetric(string type, string name) =>
        (type, name) switch
        {
            ("temperature", "CPU Package" or "Core (Tctl/Tdie)") => ("cpu-temperature", "°C", 0),
            ("temperature", "Core (Tdie)" or "Core Average") => ("cpu-temperature", "°C", 1),
            ("temperature", "Core (Tctl)") => ("cpu-temperature", "°C", 2),
            ("clock", "Cores (Average)" or "Core Average") => ("cpu-clock", "MHz", 0),
            ("clock", "Cores (Average Effective)") => ("cpu-clock", "MHz", 1),
            ("clock", "Core #1" or "CPU Core #1") => ("cpu-clock", "MHz", 2),
            ("power", "Package" or "CPU Package") => ("cpu-package-power", "W", 0),
            ("voltage", _) when IsCpuCoreVoltage(name) => ("cpu-voltage", "V", 0),
            _ => default
        };

    internal static bool IsCpuCoreVoltage(string label) => label.Trim().ToUpperInvariant() is
        "CPU CORE" or "CPU CORE VOLTAGE" or "CPU VOLTAGE" or "CORE (SVI2 TFN)" or "CORE (SVI3 TFN)" or
        "CPU CORE VOLTAGE (SVI2 TFN)" or "CPU CORE VOLTAGE (SVI3 TFN)" or
        "CPU VDDCR_VDD VOLTAGE (SVI3 TFN)" or "VDDCR_VDD VOLTAGE (SVI3 TFN)" or
        "CPU VDDCR_VDD 电压 (SVI3 TFN)" or "VDDCR_VDD 电压 (SVI3 TFN)";

    internal static bool IsMotherboardVcore(string label) => label.Trim().ToUpperInvariant() is
        "VCORE" or "CPU VCORE" or "CPU CORE VOLTAGE";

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

    private static bool TryDimmSlot(string slot, out int number) =>
        int.TryParse(slot, NumberStyles.None, CultureInfo.InvariantCulture, out number);

    private static IEnumerable<JsonElement> LibreNodes(JsonElement node)
    {
        if (node.ValueKind != JsonValueKind.Object)
            yield break;
        yield return node;
        if (!node.TryGetProperty("Children", out var children) || children.ValueKind != JsonValueKind.Array)
            yield break;
        foreach (var child in children.EnumerateArray())
        foreach (var descendant in LibreNodes(child))
            yield return descendant;
    }

    private static string? StringProperty(JsonElement node, string key) =>
        node.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool TryLibreValue(JsonElement node, string unit, out double value)
    {
        if (node.TryGetProperty("RawValue", out var raw))
        {
            if (raw.ValueKind == JsonValueKind.Number && raw.TryGetDouble(out value))
                return true;
            if (raw.ValueKind == JsonValueKind.String && TryDisplayValue(raw.GetString(), unit, out value))
                return true;
        }
        return TryDisplayValue(StringProperty(node, "Value"), unit, out value);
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

    private static bool TryReadHwInfo(Dictionary<string, SensorReading> readings)
    {
        const string path = @"Software\HWiNFO64\VSB";
        try
        {
            using var user = Registry.CurrentUser.OpenSubKey(path);
            using var machine = Registry.LocalMachine.OpenSubKey(path);
            if (user is null && machine is null) return false;
            var started = HwInfoProcessStart();
            return started is not null && (ReadRecentHwInfo(user, started.Value, readings) ||
                ReadRecentHwInfo(machine, started.Value, readings));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    internal static DateTime? HwInfoProcessStart()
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
                name is "SPD HUB TEMPERATURE" or "DIMM TEMPERATURE")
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
                    "GPU CORE LOAD" or "GPU USAGE" => ("gpu-load", "%", 0),
                    "GPU TEMPERATURE" => ("gpu-temperature", "°C", 0),
                    "GPU CLOCK" or "GPU CORE CLOCK" => ("gpu-clock", "MHz", 0),
                    "GPU MEMORY CLOCK" => ("gpu-memory-clock", "MHz", 0),
                    "GPU POWER" or "TOTAL GPU POWER" => ("gpu-power", "W", 0),
                    "GPU CORE VOLTAGE" or "GPU VOLTAGE" => ("gpu-voltage", "V", 0),
                    "GPU MEMORY ALLOCATED" or "GPU MEMORY USED" => ("gpu-vram-used", "capacity", 0),
                    "GPU D3D MEMORY DEDICATED" => ("gpu-vram-used", "capacity", 1),
                    "GPU MEMORY TOTAL" or "TOTAL GPU MEMORY" or "GPU MEMORY SIZE" => ("gpu-vram-total", "capacity", 0),
                    _ => metric
                };
                if (!gpus.TryGetValue(group, out var gpuReadings))
                    gpus.Add(group, gpuReadings = []);
                target = gpuReadings;
            }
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
            foreach (var pair in gpu)
                values.Add(pair.Key, pair.Value);

        foreach (var (id, sample) in values)
            readings.TryAdd(id, sample.Reading);
        AddDimmReadings(dimms.OrderBy(pair => HwInfoGroupIndex(pair.Key)).Select(pair => pair.Value), readings);
        return values.Count != 0 || dimms.Values.Any(reading => reading.HasValue);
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
        if (unit == "capacity")
        {
            if (display is null) return false;
            if (TryHwInfoValue(display, null, "MB", out value) || TryHwInfoValue(display, null, "MiB", out value))
                value *= 1024 * 1024;
            else if (TryHwInfoValue(display, null, "GB", out value) || TryHwInfoValue(display, null, "GiB", out value))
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
        "cpu-load" or "gpu-load" or "memory-usage" => value is >= 0 and <= 100,
        "gpu-temperature" => value is >= -40 and <= 150,
        "gpu-clock" or "gpu-memory-clock" => value is >= 0 and <= 30000,
        "gpu-vram-used" or "memory-used" => value is >= 0 and <= 1L << 50,
        "gpu-vram-total" or "memory-total" => value is > 0 and <= 1L << 50,
        _ => Plausible(id, value)
    };

    private static bool TryReadAfterburner(Dictionary<string, SensorReading> readings, DateTimeOffset now)
    {
        try
        {
            using var memory = MemoryMappedFile.OpenExisting("MAHMSharedMemory", MemoryMappedFileRights.Read);
            using var view = memory.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            return ReadAfterburner(view, readings, now.ToUnixTimeSeconds());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // MAHM 2.x monitoring layout from the MSI Afterburner SDK. Strings occupy five MAX_PATH fields.
    internal static bool ReadAfterburner(MemoryMappedViewAccessor view, Dictionary<string, SensorReading> readings,
        long unixTime)
    {
        const uint signature = 0x4D41484D;
        const int fieldSize = 260;
        const int dataOffset = 5 * fieldSize;
        const int gpuOffset = dataOffset + 16;
        const int sourceOffset = gpuOffset + 4;
        if (view.Capacity < 32 || view.ReadUInt32(0) != signature || (view.ReadUInt32(4) >> 16) != 2)
            return false;
        var headerSize = view.ReadUInt32(8);
        var count = view.ReadUInt32(12);
        var entrySize = view.ReadUInt32(16);
        var time = view.ReadUInt32(20);
        if (headerSize < 32 || entrySize < sourceOffset + 4 || count > 4096 ||
            headerSize > view.Capacity || count > (view.Capacity - headerSize) / entrySize ||
            unixTime - time is < -5 or > 60)
            return false;

        var read = new Dictionary<string, SensorReading>();
        var buffer = new byte[fieldSize];
        for (var i = 0; i < count; i++)
        {
            var offset = headerSize + (long)i * entrySize;
            var source = view.ReadUInt32(offset + sourceOffset);
            var channel = view.ReadUInt32(offset + gpuOffset);
            var name = ReadString(offset);
            var id = (source, channel) switch
            {
                (0x40, 0) => "gpu-voltage",
                (0x80, uint.MaxValue) => "cpu-temperature",
                (0xA0, uint.MaxValue) => "cpu-clock",
                (0x100, uint.MaxValue) => "cpu-package-power",
                _ when channel == uint.MaxValue && IsCpuCoreVoltage(name) => "cpu-voltage",
                _ => null
            };
            if (id is null || readings.ContainsKey(id) || read.ContainsKey(id))
                continue;
            var unit = ReadString(offset + fieldSize);
            double value = view.ReadSingle(offset + dataOffset);
            var validUnit = id switch
            {
                "gpu-voltage" or "cpu-voltage" => unit is "V" or "mV",
                "cpu-temperature" => unit is "C" or "°C",
                "cpu-clock" => unit == "MHz",
                _ => unit == "W" && (name.Equals("CPU power", StringComparison.OrdinalIgnoreCase) ||
                                      name.Equals("CPU package power", StringComparison.OrdinalIgnoreCase))
            };
            if (unit == "mV")
                value /= 1000;
            if (validUnit && Plausible(id, value))
                read.Add(id, new(value, Afterburner, name));
        }

        if (view.ReadUInt32(0) != signature || view.ReadUInt32(20) != time)
            return false;
        foreach (var (id, reading) in read)
            readings.TryAdd(id, reading);
        return true;

        string ReadString(long offset)
        {
            view.ReadArray(offset, buffer, 0, buffer.Length);
            var end = Array.IndexOf(buffer, (byte)0);
            return Encoding.Latin1.GetString(buffer, 0, end < 0 ? buffer.Length : end).Trim();
        }
    }

    internal static bool Plausible(string id, double value) => id switch
    {
        "cpu-temperature" => value is >= -40 and <= 150,
        "cpu-clock" => value is > 0 and <= 15000,
        "cpu-voltage" or "gpu-voltage" => value is > 0 and <= 5,
        _ => value is >= 0 and <= 2000
    };
}
