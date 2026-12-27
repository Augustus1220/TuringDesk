// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using LibreHardwareMonitor.Hardware;

namespace TuringDesk.Desktop;

internal sealed class DirectHardware : IDisposable
{
    private Computer? computer;
    private DateTime retryAt;

    public void Read(Dictionary<string, SensorReading> readings, bool dimm, bool cpu)
    {
        try
        {
            if (!dimm && !cpu)
            {
                Dispose();
                return;
            }
            if (computer is null)
            {
                if (DateTime.UtcNow < retryAt) return;
                var instance = new Computer { IsCpuEnabled = cpu, IsMemoryEnabled = dimm };
                try { instance.Open(); }
                catch { instance.Close(); throw; }
                computer = instance;
            }
            computer.IsCpuEnabled = cpu;
            computer.IsMemoryEnabled = dimm;
            var dimms = new SortedDictionary<int, SensorReading?>();
            foreach (var hardware in computer.Hardware)
            {
                hardware.Update();
                var parts = hardware.Identifier.ToString().Split('/');
                if (dimm && parts is ["", "memory", "dimm", var slot] && int.TryParse(slot, out var index))
                {
                    var sensor = hardware.Sensors.FirstOrDefault(item =>
                        item.SensorType == SensorType.Temperature && item.Identifier.ToString().EndsWith("/temperature/0", StringComparison.Ordinal));
                    var value = sensor?.Value;
                    dimms[index] = value is >= -40 and <= 125
                        ? new SensorReading(value.Value, "内置 LibreHardwareMonitor", sensor!.Name) : null;
                }
                if (cpu && hardware.HardwareType == HardwareType.Cpu)
                    AddCpuReadings(hardware.Sensors.Select(sensor => (sensor.SensorType, sensor.Name, sensor.Value)), readings);
            }
            var position = 0;
            foreach (var sensor in dimms.Values)
            {
                if (++position > 2) break;
                if (sensor is { } value) readings.TryAdd($"dimm-{position}-temperature", value);
            }
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            try { computer?.Close(); } catch (Exception closeError) { Debug.WriteLine(closeError); }
            computer = null;
            retryAt = DateTime.UtcNow.AddMinutes(1);
        }
    }

    internal static void AddCpuReadings(IEnumerable<(SensorType Type, string Name, float? Value)> sensors,
        Dictionary<string, SensorReading> readings)
    {
        var selected = new Dictionary<string, (int Priority, SensorReading Reading)>();
        foreach (var (type, name, raw) in sensors)
        {
            var metric = ExternalSensors.LibreCpuMetric(type.ToString().ToLowerInvariant(), name);
            if (metric.Id is not { } id || raw is not float value || value == 0 || !ExternalSensors.Plausible(id, value) ||
                (selected.TryGetValue(id, out var existing) && existing.Priority <= metric.Priority)) continue;
            selected[id] = (metric.Priority, new(value, "内置 LibreHardwareMonitor", name));
        }
        foreach (var (id, sample) in selected)
            readings.TryAdd(id, sample.Reading);
    }

    public void Dispose()
    {
        computer?.Close();
        computer = null;
    }
}
