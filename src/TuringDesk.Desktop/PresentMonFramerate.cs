// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace TuringDesk.Desktop;

internal sealed record GameFramerate(uint ProcessId, string ProcessName, double Fps, int FrameCount, bool GameLibrary);

internal sealed class PresentMonFramerate(string? session = null) : IDisposable
{
    public const string Source = "PresentMon (ETW)";
    private readonly object gate = new();
    private readonly string executable = Path.Combine(AppContext.BaseDirectory, "PresentMon.exe");
    private readonly string sessionName = session ?? $"TuringDesk-FPS-{GetCurrentSession()}";
    private Process? capture;
    private PresentMonSamples? samples;
    private uint target;
    private long retryAt;
    private bool disposed;

    public GameFramerate? Read()
    {
        var processId = ForegroundProcess();
        lock (gate)
        {
            if (disposed) return null;
            if (capture is null || capture.HasExited)
            {
                Stop();
                if (Environment.TickCount64 >= retryAt)
                {
                    retryAt = Environment.TickCount64 + 10_000;
                    Start();
                }
                return null;
            }

            var frames = samples!.Take(Stopwatch.GetTimestamp());
            var candidates = new List<GameFramerate>();
            foreach (var frame in frames)
            {
                if (frame.ProcessId == (uint)Environment.ProcessId) continue;
                try
                {
                    using var process = Process.GetProcessById((int)frame.ProcessId);
                    var gameLibrary = IsGameLibrary(process);
                    if (gameLibrary || frame.ProcessId == processId || frame.ProcessId == target)
                        candidates.Add(new(frame.ProcessId, process.ProcessName + ".exe", frame.Fps, frame.FrameCount, gameLibrary));
                }
                catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception)
                { Debug.WriteLine(error); }
            }
            var reading = Select(candidates, processId, target);
            target = reading?.ProcessId ?? (target != 0 && IsRunning(target) ? target : 0);
            return reading;
        }
    }

    internal static GameFramerate? Select(IReadOnlyList<GameFramerate> candidates, uint foreground, uint previous)
    {
        var foregroundReading = candidates.FirstOrDefault(frame => frame.ProcessId == foreground);
        if (foregroundReading is { GameLibrary: true }) return foregroundReading;
        var previousReading = candidates.FirstOrDefault(frame => frame.ProcessId == previous);
        if (previousReading is { GameLibrary: true }) return previousReading;
        return candidates.Where(frame => frame.GameLibrary).OrderByDescending(frame => frame.FrameCount).FirstOrDefault()
            ?? foregroundReading ?? previousReading;
    }

    private static bool IsRunning(uint pid)
    {
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return !process.HasExited;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception) { return false; }
    }

    private static bool IsGameLibrary(Process process)
    {
        try
        {
            var path = process.MainModule?.FileName;
            if (path is null) return false;
            return path.Contains(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase) ||
                   path.Contains(@"\XboxGames\", StringComparison.OrdinalIgnoreCase) ||
                   path.Contains(@"\GOG Games\", StringComparison.OrdinalIgnoreCase) ||
                   (path.Contains(@"\Epic Games\", StringComparison.OrdinalIgnoreCase) &&
                    !path.Contains(@"\Epic Games\Launcher\", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException)
        { return false; }
    }

    private void Start()
    {
        if (!File.Exists(executable)) return;
        var readings = new PresentMonSamples();
        var process = CreateProcess("--output_stdout", "--no_console_stats", "--v1_metrics", "--qpc_time", "--no_track_display",
            "--no_track_gpu", "--no_track_input", "--stop_existing_session");
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is { } line) readings.Add(line, Stopwatch.GetTimestamp());
        };
        process.ErrorDataReceived += (_, e) => { if (e.Data is { } line) Debug.WriteLine(line); };
        try
        {
            if (!process.Start()) { process.Dispose(); return; }
            capture = process;
            samples = readings;
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or IOException)
        {
            Debug.WriteLine(error);
            if (capture is not null) Stop();
            else process.Dispose();
        }
    }

    private Process CreateProcess(params string[] arguments)
    {
        var info = new ProcessStartInfo(executable)
        {
            WorkingDirectory = AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        info.ArgumentList.Add("--session_name");
        info.ArgumentList.Add(sessionName);
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        return new Process { StartInfo = info };
    }

    private void Stop()
    {
        var process = capture;
        capture = null;
        samples = null;
        if (process is null) return;
        try
        {
            if (!process.HasExited)
            {
                // Ask PresentMon to end only TuringDesk's own ETW session.
                using var stop = CreateProcess("--terminate_existing_session");
                stop.OutputDataReceived += (_, _) => { };
                stop.ErrorDataReceived += (_, _) => { };
                if (stop.Start())
                {
                    stop.BeginOutputReadLine();
                    stop.BeginErrorReadLine();
                    if (!stop.WaitForExit(750)) stop.Kill();
                }
                if (!process.WaitForExit(750)) process.Kill();
            }
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or IOException)
        {
            Debug.WriteLine(error);
            try { if (!process.HasExited) process.Kill(); }
            catch (Exception killError) when (killError is Win32Exception or InvalidOperationException)
            { Debug.WriteLine(killError); }
        }
        finally { process.Dispose(); }
    }

    public void Pause()
    {
        lock (gate)
        {
            Stop();
            target = 0;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            Stop();
        }
    }

    private static uint ForegroundProcess()
    {
        var window = GetForegroundWindow();
        if (window == 0 || GetWindowThreadProcessId(window, out var pid) == 0 ||
            pid == (uint)Environment.ProcessId) return 0;
        var shellWindow = GetShellWindow();
        return shellWindow != 0 && GetWindowThreadProcessId(shellWindow, out var shell) != 0 &&
            pid == shell ? 0 : pid;
    }

    private static int GetCurrentSession()
    {
        using var self = Process.GetCurrentProcess();
        return self.SessionId;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetShellWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
}

// PresentMon v1 CSV records a present interval and absolute QPC timestamp per swap chain.
internal sealed record PresentMonProcessReading(uint ProcessId, double Fps, int FrameCount);

internal sealed class PresentMonSamples
{
    private readonly object gate = new();
    private readonly Dictionary<(uint ProcessId, ulong Chain), (int Count, double Milliseconds, long Last)> chains = new();
    private int pidColumn = -1, chainColumn, intervalColumn, qpcColumn;

    public void Add(string line, long now)
    {
        if (line.StartsWith("Application,", StringComparison.Ordinal))
        {
            var names = line.Split(',');
            pidColumn = Array.IndexOf(names, "ProcessID");
            chainColumn = Array.IndexOf(names, "SwapChainAddress");
            intervalColumn = Array.FindIndex(names, name => name.Equals("msBetweenPresents", StringComparison.OrdinalIgnoreCase));
            qpcColumn = Array.IndexOf(names, "QPCTime");
            return;
        }
        if (pidColumn < 0 || chainColumn < 0 || intervalColumn < 0 || qpcColumn < 0) return;
        uint pid = 0;
        ulong chain = 0;
        double interval = 0;
        long timestamp = 0;
        var row = line.AsSpan();
        int column = 0;
        foreach (var range in row.Split(','))
        {
            var field = row[range];
            if (column == pidColumn) _ = uint.TryParse(field, out pid);
            else if (column == chainColumn && field.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                _ = ulong.TryParse(field[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out chain);
            else if (column == intervalColumn)
                _ = double.TryParse(field, NumberStyles.Float, CultureInfo.InvariantCulture, out interval);
            else if (column == qpcColumn)
                _ = long.TryParse(field, out timestamp);
            column++;
        }
        if (pid == 0 || chain == 0 || interval is < 0.1 or > 5000 || !double.IsFinite(interval) ||
            !IsFresh(timestamp, now)) return;
        lock (gate)
        {
            var key = (pid, chain);
            chains.TryGetValue(key, out var previous);
            chains[key] = IsFresh(previous.Last, timestamp)
                ? (previous.Count + 1, previous.Milliseconds + interval, timestamp)
                : (1, interval, timestamp);
        }
    }

    public IReadOnlyList<PresentMonProcessReading> Take(long now)
    {
        lock (gate)
        {
            var best = new Dictionary<uint, PresentMonProcessReading>();
            foreach (var (key, chain) in chains)
                if (IsFresh(chain.Last, now) &&
                    (!best.TryGetValue(key.ProcessId, out var previous) || chain.Count > previous.FrameCount))
                    best[key.ProcessId] = new(key.ProcessId, 1000 * chain.Count / chain.Milliseconds, chain.Count);
            chains.Clear();
            return best.Values.ToArray();
        }
    }

    private static bool IsFresh(long timestamp, long now) =>
        timestamp > 0 && timestamp <= now && now - timestamp <= 5 * Stopwatch.Frequency;
}
