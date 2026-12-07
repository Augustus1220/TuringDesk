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

    public void Read(Dictionary<string, SensorReading> readings, bool dimm, bool cpuVoltage)
    {
        try
        {
            if (!dimm && !cpuVoltage)
            {
                Dispose();
                return;
            }
            if (computer is null)
            {
                if (DateTime.UtcNow < retryAt) return;
                var instance = new Computer { IsCpuEnabled = cpuVoltage, IsMemoryEnabled = dimm };
                try { instance.Open(); }
                catch { instance.Close(); throw; }
                computer = instance;
            }
            computer.IsCpuEnabled = cpuVoltage;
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
                if (cpuVoltage && hardware.HardwareType == HardwareType.Cpu)
                {
                    foreach (var sensor in hardware.Sensors)
                    {
                        if (sensor.SensorType != SensorType.Voltage || sensor.Value is not float value ||
                            value <= 0 || value > 5 || !ExternalSensors.IsCpuCoreVoltage(sensor.Name))
                            continue;
                        readings.TryAdd("cpu-voltage", new(value, "内置 LibreHardwareMonitor", sensor.Name));
                    }
                }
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

    public void Dispose()
    {
        computer?.Close();
        computer = null;
        computer = null;
    }
}
