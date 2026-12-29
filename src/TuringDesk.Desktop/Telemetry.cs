// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace TuringDesk.Desktop;

internal readonly record struct Sample(DateTime Time, double? Cpu, double? Gpu,
    double? GpuTemperature, double? Memory, double? Download, double? Upload,
    double? GpuClock, double? GpuMemoryClock, double? GpuVramUsed, double? GpuVramTotal,
    double? GpuPower, double? RamUsed, double? RamTotal, ExternalSample? External = null,
    double? GameFps = null, string? GameFpsProcess = null)
{
    public SensorReading? Sensor(string id) =>
        External?.Readings.TryGetValue(id, out var reading) == true ? reading
            : null;
}

internal sealed class Telemetry
{
    private (long Idle, long Total)? previousCpu;
    private readonly Dictionary<string, (long Down, long Up)> previousNetwork = [];
    private readonly HashSet<string> seenNetwork = [];
    private readonly List<string> removedNetwork = [];
    private List<NetworkInterface> networkInterfaces = [];
    private long networkInterfacesAt;
    private readonly ExternalSensors external = new();
    private long previousSample;

    public Sample Read()
    {
        var sensors = external.ReadHwInfoOnly();
        double? Reading(string id) => sensors.Readings.TryGetValue(id, out var reading) ? reading.Value : null;

        double? cpu = null;
        if (GetSystemTimes(out var idle, out var kernel, out var user))
        {
            var total = kernel + user;
            if (previousCpu is { } old && total > old.Total)
                cpu = Math.Clamp(100.0 * (1 - (double)(idle - old.Idle) / (total - old.Total)), 0, 100);
            previousCpu = (idle, total);
        }
        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        double? ram = GlobalMemoryStatusEx(ref memory) ? memory.Load : null;

        double? load = Reading("gpu-load"), temperature = Reading("gpu-temperature");
        double? coreClock = Reading("gpu-clock"), memoryClock = Reading("gpu-memory-clock");
        double? vramUsed = Reading("gpu-vram-used"), vramTotal = Reading("gpu-vram-total"), watts = Reading("gpu-power");
        var (download, upload) = NetworkRates();
        var hwFps = sensors.Readings.TryGetValue("game-fps", out var fpsReading) ? fpsReading : (SensorReading?)null;
        return new(DateTime.Now, Reading("cpu-load") ?? cpu, load, temperature, Reading("memory-usage") ?? ram,
            Reading("download") ?? download, Reading("upload") ?? upload,
            coreClock, memoryClock, vramUsed, vramTotal, watts,
            Reading("memory-used") ?? (ram.HasValue ? memory.TotalPhysical - memory.AvailablePhysical : null),
            Reading("memory-total") ?? (ram.HasValue ? memory.TotalPhysical : null), sensors,
            hwFps?.Value, hwFps?.Channel);
    }
    private (double? Down, double? Up) NetworkRates()
    {
        var now = Stopwatch.GetTimestamp();
        var elapsed = previousSample == 0 ? 0 : Stopwatch.GetElapsedTime(previousSample, now).TotalSeconds;
        // Enumerating every adapter (including virtual ones) each round is
        // the costly part; the counters themselves are read live. Refresh
        // the adapter list periodically so new or removed adapters and
        // status changes are picked up within a few samples.
        if (networkInterfacesAt == 0 ||
            Stopwatch.GetElapsedTime(networkInterfacesAt, now) >= TimeSpan.FromSeconds(10))
        {
            networkInterfaces = NetworkInterface.GetAllNetworkInterfaces()
                .Where(nic => nic.NetworkInterfaceType is NetworkInterfaceType.Ethernet
                    or NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.GigabitEthernet
                    or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.FastEthernetT)
                .ToList();
            networkInterfacesAt = now;
        }
        long down = 0, up = 0;
        var comparable = false;
        seenNetwork.Clear();
        foreach (var nic in networkInterfaces)
        {
            if (nic.OperationalStatus != OperationalStatus.Up)
                continue;
            try
            {
                var counters = nic.GetIPStatistics();
                if (previousNetwork.TryGetValue(nic.Id, out var last))
                {
                    down += Math.Max(0, counters.BytesReceived - last.Down);
                    up += Math.Max(0, counters.BytesSent - last.Up);
                    comparable = true;
                }
                previousNetwork[nic.Id] = (counters.BytesReceived, counters.BytesSent);
                seenNetwork.Add(nic.Id);
            }
            catch (NetworkInformationException)
            {
                // The adapter may disconnect during enumeration.
            }
        }
        removedNetwork.Clear();
        foreach (var id in previousNetwork.Keys)
            if (!seenNetwork.Contains(id))
                removedNetwork.Add(id);
        foreach (var id in removedNetwork)
            previousNetwork.Remove(id);
        previousSample = now;
        return elapsed > 0 && comparable ? (down / elapsed, up / elapsed) : (null, null);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile,
            TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus memory);
}
