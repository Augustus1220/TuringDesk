// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace TuringDesk.Desktop;

internal readonly record struct SensorReading(double Value, string Source, string Channel);

internal sealed record ExternalSample(IReadOnlyDictionary<string, SensorReading> Readings,
    bool LibreConnected, bool AfterburnerConnected);

internal sealed class ExternalSensors
{
    public const string Libre = "LibreHardwareMonitor";
    public const string Afterburner = "MSI Afterburner";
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

    public ExternalSample Read()
    {
        var readings = new Dictionary<string, SensorReading>();
        var now = DateTimeOffset.UtcNow;
        var libre = now >= retryLibre && TryReadLibre(readings);
        var afterburner = now >= retryAfterburner && TryReadAfterburner(readings, now);
        if (!libre && now >= retryLibre) retryLibre = now.AddSeconds(10);
        if (!afterburner && now >= retryAfterburner) retryAfterburner = now.AddSeconds(5);
        return new(readings, libre, afterburner);
    }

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
            if (parts is not ["", var hardware, "0", var type, _])
                continue;
            var metric = (hardware, type, name) switch
            {
                ("amdcpu" or "intelcpu", "temperature", "CPU Package" or "Core (Tctl/Tdie)") => ("cpu-temperature", "°C", 0),
                ("amdcpu" or "intelcpu", "temperature", "Core (Tdie)" or "Core Average") => ("cpu-temperature", "°C", 1),
                ("amdcpu" or "intelcpu", "clock", "Cores (Average)" or "Core Average") => ("cpu-clock", "MHz", 0),
                ("amdcpu" or "intelcpu", "clock", "Core #1" or "CPU Core #1") => ("cpu-clock", "MHz", 1),
                ("amdcpu" or "intelcpu", "power", "Package" or "CPU Package") => ("cpu-package-power", "W", 0),
                ("amdcpu" or "intelcpu", "voltage", "CPU Core" or "CPU Core Voltage" or "Core (SVI2 TFN)" or
                    "CPU VDDCR_VDD Voltage (SVI3 TFN)") => ("cpu-voltage", "V", 0),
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
        var index = 0;
        foreach (var reading in dimms.Values)
        {
            if (++index > 2)
                break;
            if (reading is { } value)
                readings[$"dimm-{index}-temperature"] = value;
        }
        return hasSensors;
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
        value = 0;
        if (!node.TryGetProperty("RawValue", out var raw))
            return false;
        if (raw.ValueKind == JsonValueKind.Number)
            return raw.TryGetDouble(out value);
        if (raw.ValueKind != JsonValueKind.String || raw.GetString() is not { } text ||
            !text.EndsWith(unit, StringComparison.OrdinalIgnoreCase))
            return false;
        // v0.9.6 formats the raw value in the provider's culture, followed by the unit.
        var number = text[..^unit.Length].Trim().Replace(',', '.');
        return double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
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
            var id = (source, channel) switch
            {
                (0x40, 0) => "gpu-voltage",
                (0x80, uint.MaxValue) => "cpu-temperature",
                (0xA0, uint.MaxValue) => "cpu-clock",
                (0x100, uint.MaxValue) => "cpu-package-power",
                _ => null
            };
            if (id is null || readings.ContainsKey(id) || read.ContainsKey(id))
                continue;
            var name = ReadString(offset);
            var unit = ReadString(offset + fieldSize);
            double value = view.ReadSingle(offset + dataOffset);
            var validUnit = id switch
            {
                "gpu-voltage" => unit is "V" or "mV",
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
