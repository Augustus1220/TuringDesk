// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.MemoryMappedFiles;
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

    public ExternalSample Read()
    {
        var readings = new Dictionary<string, SensorReading>();
        direct.Read(readings);
        var now = DateTimeOffset.UtcNow;
        var libre = now >= retryLibre && TryReadLibre(readings);
        var afterburner = now >= retryAfterburner && TryReadAfterburner(readings, now);
        var hwInfo = now >= retryHwInfo && TryReadHwInfo(readings);
        if (!libre && now >= retryLibre) retryLibre = now.AddSeconds(10);
        if (!afterburner && now >= retryAfterburner) retryAfterburner = now.AddSeconds(5);
        if (!hwInfo && now >= retryHwInfo) retryHwInfo = now.AddSeconds(10);
        return new(readings, libre, afterburner, hwInfo);
    }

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
            var metric = motherboardVcore ? ("cpu-voltage", "V", 2) : (parts[1], parts[^2], name) switch
            {
                ("amdcpu" or "intelcpu", "temperature", "CPU Package" or "Core (Tctl/Tdie)") => ("cpu-temperature", "°C", 0),
                ("amdcpu" or "intelcpu", "temperature", "Core (Tdie)" or "Core Average") => ("cpu-temperature", "°C", 1),
                ("amdcpu" or "intelcpu", "clock", "Cores (Average)" or "Core Average") => ("cpu-clock", "MHz", 0),
                ("amdcpu" or "intelcpu", "clock", "Core #1" or "CPU Core #1") => ("cpu-clock", "MHz", 1),
                ("amdcpu" or "intelcpu", "power", "Package" or "CPU Package") => ("cpu-package-power", "W", 0),
                ("amdcpu" or "intelcpu", "voltage", _) when IsCpuCoreVoltage(name) => ("cpu-voltage", "V", 0),
                ("gpu-nvidia", "voltage", "GPU Core") => ("gpu-voltage", "V", 0),
                ("gpu-amd" or "gpu-intel", "voltage", "GPU Core") => ("gpu-voltage", "V", 1),
                _ => default
            };
            if (metric.Item1 is not { } key || !TryLibreValue(node, metric.Item2!, out var value) ||
                !Plausible(key, value) || priorities.TryGetValue(key, out var priority) && priority <= metric.Item3)
                continue;
            priorities[key] = metric.Item3;
            readings[key] = new(value, Libre, name);
        }
        AddDimmReadings(dimms.Values, readings);
        return hasSensors;
    }

    internal static bool IsCpuCoreVoltage(string label) => label.Trim().ToUpperInvariant() is
        "CPU CORE" or "CPU CORE VOLTAGE" or "CPU VOLTAGE" or "CORE (SVI2 TFN)" or "CORE (SVI3 TFN)" or
        "CPU CORE VOLTAGE (SVI2 TFN)" or "CPU CORE VOLTAGE (SVI3 TFN)" or
        "CPU VDDCR_VDD VOLTAGE (SVI3 TFN)" or "VDDCR_VDD VOLTAGE (SVI3 TFN)";

    private static bool IsMotherboardVcore(string label) => label.Trim().ToUpperInvariant() is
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
            var processes = Process.GetProcessesByName("HWiNFO64");
            try
            {
                if (processes.Length == 0) return false;
                var userRead = ReadRecentHwInfo(user, readings);
                var machineRead = ReadRecentHwInfo(machine, readings);
                return userRead || machineRead;
            }
            finally
            {
                foreach (var process in processes) process.Dispose();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    private static bool ReadRecentHwInfo(RegistryKey? key, Dictionary<string, SensorReading> readings)
    {
        if (key is null || RegQueryInfoKey(key.Handle, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, out var lastWrite) != 0)
            return false;
        var age = DateTime.UtcNow.ToFileTimeUtc() - lastWrite;
        return age >= 0 && age <= TimeSpan.FromMinutes(2).Ticks &&
            ReadHwInfo(key.GetValueNames(), name => key.GetValue(name) as string, readings);
    }

    [DllImport("advapi32.dll", EntryPoint = "RegQueryInfoKeyW")]
    private static extern int RegQueryInfoKey(SafeRegistryHandle key, nint className, nint classLength,
        nint reserved, nint subkeys, nint maxSubkeyLength, nint maxClassLength, nint values,
        nint maxValueNameLength, nint maxValueLength, nint securityDescriptor, out long lastWrite);

    internal static bool ReadHwInfo(IEnumerable<string> names, Func<string, string?> get,
        Dictionary<string, SensorReading> readings)
    {
        var found = false;
        var dimms = new SortedDictionary<string, SensorReading?>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in names)
        {
            if (!key.StartsWith("Sensor", StringComparison.OrdinalIgnoreCase) ||
                !int.TryParse(key.AsSpan(6), NumberStyles.None, CultureInfo.InvariantCulture, out _))
                continue;
            var index = key[6..];
            var group = get(key);
            var label = get("Label" + index);
            if (string.IsNullOrWhiteSpace(group) || string.IsNullOrWhiteSpace(label))
                continue;
            found = true;
            var display = get("Value" + index);
            var description = $"{group} · {label}";
            if (group.StartsWith("CPU [#", StringComparison.OrdinalIgnoreCase) && IsCpuCoreVoltage(label) &&
                TryDisplayValue(display, "V", out var voltage) && Plausible("cpu-voltage", voltage))
                readings.TryAdd("cpu-voltage", new(voltage, HwInfo, description));

            if (group.Contains("DIMM", StringComparison.OrdinalIgnoreCase) &&
                (label.Equals("SPD Hub Temperature", StringComparison.OrdinalIgnoreCase) ||
                 label.Equals("DIMM Temperature", StringComparison.OrdinalIgnoreCase)) &&
                TryDisplayValue(display, "°C", out var temperature) && temperature is >= -40 and <= 125)
                dimms.TryAdd(group, new SensorReading(temperature, HwInfo, description));
        }
        var existingDimms = (readings.ContainsKey("dimm-1-temperature") ? 1 : 0) +
                            (readings.ContainsKey("dimm-2-temperature") ? 1 : 0);
        if (Math.Min(dimms.Count, 2) > existingDimms)
            AddDimmReadings(dimms.Values, readings);
        return found;
    }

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

    private static bool Plausible(string id, double value) => id switch
    {
        "cpu-temperature" => value is >= -40 and <= 150,
        "cpu-clock" => value is > 0 and <= 15000,
        "cpu-voltage" or "gpu-voltage" => value is > 0 and <= 5,
        _ => value is >= 0 and <= 2000
    };
}
