// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;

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
        var target = Path.Combine(product, "Startup");
        foreach (var directory in new[] { product, target })
        {
            Directory.CreateDirectory(directory);
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("启动目录不能是链接。");
        }
        var source = Path.GetFullPath(AppContext.BaseDirectory);
        var exe = Path.Combine(target, "TuringDesk.exe");
        if (source.TrimEnd(Path.DirectorySeparatorChar).Equals(target, StringComparison.OrdinalIgnoreCase))
            return exe;
        foreach (var file in new[] { "TuringDesk.exe", "TuringDesk.dll", "TuringDesk.deps.json",
            "TuringDesk.runtimeconfig.json", "TuringDesk.Protocol.dll", "System.IO.Ports.dll" })
            CopyFile(source, target, file);
        var runtime = Path.Combine(source, "runtimes", "win", "lib");
        if (Directory.Exists(runtime))
        {
            foreach (var folder in Directory.EnumerateDirectories(runtime))
                CopyFile(source, target, Path.Combine("runtimes", "win", "lib", Path.GetFileName(folder), "System.IO.Ports.dll"));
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
