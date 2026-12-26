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
        id == "game-fps" && GameFps is double fps
            ? new SensorReading(fps, PresentMonFramerate.Source, GameFpsProcess ?? "")
            : External?.Readings.TryGetValue(id, out var reading) == true ? reading : null;
}

internal sealed class Telemetry : IDisposable
{
    private (long Idle, long Total)? previousCpu;
    private readonly Dictionary<string, (long Down, long Up)> previousNetwork = [];
    private readonly ExternalSensors external = new();
    private readonly PresentMonFramerate framerate = new();
    private long previousSample;
    private bool gpuChecked;
    private bool nvmlOpen;
    private nint gpu;

    public Sample Read(bool preferHwInfo = false)
    {
        var sensors = external.Read(preferHwInfo);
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
        var hwGpu = sensors.Readings.FirstOrDefault(pair => pair.Key.StartsWith("gpu-", StringComparison.Ordinal) &&
            pair.Value.Source == ExternalSensors.HwInfo).Value;
        var needsNvml = (load is null || temperature is null || coreClock is null || memoryClock is null ||
            vramUsed is null || vramTotal is null || watts is null) &&
            (hwGpu.Channel is null || hwGpu.Channel.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase));
        if (needsNvml && !gpuChecked)
        {
            gpuChecked = true;
            try
            {
                nvmlOpen = nvmlInit_v2() == 0;
                if (nvmlOpen && nvmlDeviceGetHandleByIndex_v2(0, out gpu) != 0)
                    gpu = 0;
            }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                gpu = 0;
            }
        }
        if (needsNvml && gpu != 0)
        {
            try
            {
                if (load is null && nvmlDeviceGetUtilizationRates(gpu, out var rates) == 0)
                    load = rates.Gpu;
                if (temperature is null && nvmlDeviceGetTemperature(gpu, 0, out var degrees) == 0)
                    temperature = degrees;
                if (coreClock is null && nvmlDeviceGetClockInfo(gpu, 0, out var graphicsMhz) == 0)
                    coreClock = graphicsMhz;
                if (memoryClock is null && nvmlDeviceGetClockInfo(gpu, 2, out var memoryMhz) == 0)
                    memoryClock = memoryMhz;
                if ((vramUsed is null || vramTotal is null) && nvmlDeviceGetMemoryInfo(gpu, out var vram) == 0)
                {
                    vramUsed ??= vram.Used;
                    vramTotal ??= vram.Total;
                }
                if (watts is null && nvmlDeviceGetPowerUsage(gpu, out var milliwatts) == 0)
                    watts = milliwatts / 1000.0;
            }
            catch (EntryPointNotFoundException)
            {
                gpu = 0;
            }
        }
        var (download, upload) = NetworkRates();
        var frames = framerate.Read();
        return new(DateTime.Now, Reading("cpu-load") ?? cpu, load, temperature, Reading("memory-usage") ?? ram, download, upload,
            coreClock, memoryClock, vramUsed, vramTotal, watts,
            Reading("memory-used") ?? (ram.HasValue ? memory.TotalPhysical - memory.AvailablePhysical : null),
            Reading("memory-total") ?? (ram.HasValue ? memory.TotalPhysical : null), sensors, frames?.Fps, frames?.ProcessName);
    }

    public void Dispose()
    {
        framerate.Dispose();
        external.Dispose();
        if (nvmlOpen)
        {
            _ = nvmlShutdown();
            nvmlOpen = false;
        }
    }

    public void PauseFps() => framerate.Pause();

    public void StopFps() => framerate.Dispose();

    private (double? Down, double? Up) NetworkRates()
    {
        var now = Stopwatch.GetTimestamp();
        var elapsed = previousSample == 0 ? 0 : Stopwatch.GetElapsedTime(previousSample, now).TotalSeconds;
        long down = 0, up = 0;
        var seen = new HashSet<string>();
        var comparable = false;
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up ||
                nic.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211
                    or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.FastEthernetT))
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
                seen.Add(nic.Id);
            }
            catch (NetworkInformationException)
            {
                // The adapter may disconnect during enumeration.
            }
        }
        var removed = new List<string>();
        foreach (var id in previousNetwork.Keys)
            if (!seen.Contains(id))
                removed.Add(id);
        foreach (var id in removed)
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

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuRates { public uint Gpu, Memory; }

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuMemory { public ulong Total, Free, Used; }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus memory);

    [DllImport("nvml.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlInit_v2();
    [DllImport("nvml.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out nint device);
    [DllImport("nvml.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlDeviceGetUtilizationRates(nint device, out GpuRates rates);
    [DllImport("nvml.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlDeviceGetTemperature(nint device, uint sensor, out uint value);
    [DllImport("nvml.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlDeviceGetClockInfo(nint device, uint clockDomain, out uint value);
    [DllImport("nvml.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlDeviceGetMemoryInfo(nint device, out GpuMemory memory);
    [DllImport("nvml.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlDeviceGetPowerUsage(nint device, out uint milliwatts);
    [DllImport("nvml.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlShutdown();
}
