// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Security.Cryptography;

namespace TuringDesk.Desktop;

internal static class LoginStartup
{
    private const int FileNotFound = unchecked((int)0x80070002);
    private const int LogonTrigger = 9;
    private const int InteractiveToken = 3;
    private const int HighestRunLevel = 1;
    private const int CreateOrUpdate = 6;

    public static bool IsEnabled()
    {
        using var identity = WindowsIdentity.GetCurrent();
        dynamic scheduler = OpenScheduler();
        dynamic folder = scheduler.GetFolder("\\");
        try { return (bool)folder.GetTask(TaskName(identity)).Enabled; }
        catch (COMException error) when (error.HResult == FileNotFound) { return false; }
    }

    public static bool StartHwInfo()
    {
        if (ExternalSensors.HwInfoProcessStart() is not null)
            return true;
        dynamic scheduler = OpenScheduler();
        dynamic folder = scheduler.GetFolder("\\");
        try
        {
            dynamic task = folder.GetTask("HWiNFO");
            if (!(bool)task.Enabled) return false;
            _ = task.Run(null);
            return true;
        }
        catch (Exception error) when (error is FileNotFoundException || error is COMException { HResult: FileNotFound }) { }

        // Only launch a separately installed copy under Program Files, never a path from user settings.
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "TuringDesk", "HWiNFO");
        var executable = Path.Combine(directory, "HWiNFO64.exe");
        if (!File.Exists(executable)) return false;
        using var process = Process.Start(new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory,
            UseShellExecute = true, Verb = "runas"
        });
        return process is not null;
    }

    public static bool RefreshIfEnabled()
    {
        using var identity = WindowsIdentity.GetCurrent();
        dynamic scheduler = OpenScheduler();
        dynamic folder = scheduler.GetFolder("\\");
        dynamic task;
        try { task = folder.GetTask(TaskName(identity)); }
        catch (COMException error) when (error.HResult == FileNotFound) { return false; }
        if (!(bool)task.Enabled)
            return false;

        string registeredExe = task.Definition.Actions.Item(1).Path;
        var runningDll = Path.Combine(AppContext.BaseDirectory, "TuringDesk.dll");
        var registeredDll = Path.ChangeExtension(registeredExe, ".dll");
        if (!runningDll.Equals(registeredDll, StringComparison.OrdinalIgnoreCase) &&
            IsNewerBuild(runningDll, registeredDll))
            SetEnabled(true);
        return true;
    }

    private static bool IsNewerBuild(string source, string installed)
    {
        if (!File.Exists(installed)) return true;
        var sourceVersion = FileVersionInfo.GetVersionInfo(source);
        var installedVersion = FileVersionInfo.GetVersionInfo(installed);
        var current = new Version(sourceVersion.FileMajorPart, sourceVersion.FileMinorPart,
            sourceVersion.FileBuildPart, sourceVersion.FilePrivatePart);
        var previous = new Version(installedVersion.FileMajorPart, installedVersion.FileMinorPart,
            installedVersion.FileBuildPart, installedVersion.FilePrivatePart);
        return current > previous || current == previous &&
            File.GetLastWriteTimeUtc(source) > File.GetLastWriteTimeUtc(installed);
    }

    public static void SetEnabled(bool enabled)
    {
        using var identity = WindowsIdentity.GetCurrent();
        dynamic scheduler = OpenScheduler();
        dynamic folder = scheduler.GetFolder("\\");
        var name = TaskName(identity);
        if (!enabled)
        {
            try { folder.DeleteTask(name, 0); }
            catch (COMException error) when (error.HResult == FileNotFound) { }
            return;
        }
        var principal = new WindowsPrincipal(identity);
        if (!principal.IsInRole(WindowsBuiltInRole.Administrator))
            throw new UnauthorizedAccessException("需要以管理员身份打开 TuringDesk。");

        var exe = InstallStartupCopy();
        var sid = identity.User!.Value;
        dynamic task = scheduler.NewTask(0);
        task.RegistrationInfo.Description = "Start TuringDesk when this user signs in to Windows.";
        task.Principal.UserId = sid;
        task.Principal.LogonType = InteractiveToken;
        task.Principal.RunLevel = HighestRunLevel;
        task.Settings.DisallowStartIfOnBatteries = false;
        task.Settings.StopIfGoingOnBatteries = false;
        task.Settings.ExecutionTimeLimit = "PT0S";
        dynamic trigger = task.Triggers.Create(LogonTrigger);
        trigger.UserId = sid;
        trigger.Delay = "PT5S";
        dynamic action = task.Actions.Create(0);
        action.Path = exe;
        action.Arguments = "--startup";
        action.WorkingDirectory = Path.GetDirectoryName(exe);
        _ = folder.RegisterTaskDefinition(name, task, CreateOrUpdate, sid, null, InteractiveToken, null);
    }

    private static string TaskName(WindowsIdentity identity) => "TuringDesk-" + identity.User!.Value;

    private static dynamic OpenScheduler()
    {
        var type = Type.GetTypeFromProgID("Schedule.Service") ?? throw new InvalidOperationException("任务计划程序不可用。");
        dynamic scheduler = Activator.CreateInstance(type)!;
        scheduler.Connect();
        return scheduler;
    }

    private static string InstallStartupCopy()
    {
        // A highest-privilege scheduled task must not execute files from the portable workspace.
        var product = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "TuringDesk");
        var startup = Path.Combine(product, "Startup");
        var source = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar);
        using var binary = File.OpenRead(Path.Combine(source, "TuringDesk.dll"));
        var build = Convert.ToHexString(SHA256.HashData(binary)).ToLowerInvariant();
        var target = Path.Combine(startup, build);
        foreach (var directory in new[] { product, startup, target })
        {
            Directory.CreateDirectory(directory);
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("启动目录不能是链接。");
        }
        var exe = Path.Combine(target, "TuringDesk.exe");
        if (source.Equals(target, StringComparison.OrdinalIgnoreCase))
            return exe;
        foreach (var file in new[] { "TuringDesk.exe", "TuringDesk.dll", "TuringDesk.deps.json",
            "TuringDesk.runtimeconfig.json", "TuringDesk.Protocol.dll", "System.IO.Ports.dll",
            "PresentMon.exe", "PresentMon.LICENSE.txt" })
            CopyFile(source, target, file);
        foreach (var library in Directory.EnumerateFiles(source, "*.dll"))
            CopyFile(source, target, Path.GetFileName(library));
        var runtime = Path.Combine(source, "runtimes");
        if (Directory.Exists(runtime))
        {
            foreach (var library in Directory.EnumerateFiles(runtime, "*.dll", SearchOption.AllDirectories))
                CopyFile(source, target, Path.GetRelativePath(source, library));
        }
        return exe;
    }

    private static void CopyFile(string source, string target, string file)
    {
        var destination = Path.Combine(target, file);
        var directory = Path.GetDirectoryName(destination)!;
        Directory.CreateDirectory(directory);
        for (var current = directory; current.Length > target.Length; current = Path.GetDirectoryName(current)!)
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("启动目录不能是链接。");
        var staged = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.Copy(Path.Combine(source, file), staged);
        File.Move(staged, destination, overwrite: true);
    }
}
