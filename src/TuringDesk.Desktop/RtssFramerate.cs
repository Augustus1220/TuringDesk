// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;

namespace TuringDesk.Desktop;

internal static class RtssFramerate
{
    public const string Source = "RTSS";
    private const uint Signature = 0x52545353; // 'RTSS' in the SDK header.

    internal static double? Read()
    {
        var window = GetForegroundWindow();
        if (window == 0 || GetWindowThreadProcessId(window, out var processId) == 0 ||
            processId == Environment.ProcessId)
            return null;

        try
        {
            using var memory = MemoryMappedFile.OpenExisting("RTSSSharedMemoryV2", MemoryMappedFileRights.Read);
            using var view = memory.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            var fps = Read(view, processId, GetTickCount());
            return GetForegroundWindow() == window ? fps : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // The array offset and stride are advertised by each RTSS v2 mapping.
    internal static double? Read(MemoryMappedViewAccessor view, uint processId, uint now)
    {
        const int headerSize = 20, entryPrefixSize = 280;
        if (processId == 0 || view.Capacity < headerSize || view.ReadUInt32(0) != Signature ||
            view.ReadUInt32(4) >> 16 != 2)
            return null;

        var stride = view.ReadUInt32(8);
        var start = view.ReadUInt32(12);
        var count = view.ReadUInt32(16);
        if (start < headerSize || stride < entryPrefixSize || start > view.Capacity ||
            count > (view.Capacity - start) / stride)
            return null;

        for (long index = 0; index < count; index++)
        {
            var entry = start + index * stride;
            if (view.ReadUInt32(entry) != processId)
                continue;
            var end = view.ReadUInt32(entry + 272);
            var begin = view.ReadUInt32(entry + 268);
            var frames = view.ReadUInt32(entry + 276);
            var elapsed = unchecked(end - begin);
            if (begin == 0 || frames == 0 || elapsed is 0 or > 10_000 ||
                unchecked(now - end) > 5_000 || view.ReadUInt32(entry + 272) != end ||
                view.ReadUInt32(entry) != processId || view.ReadUInt32(0) != Signature)
                continue;

            var fps = 1000.0 * frames / elapsed;
            if (fps <= 9999)
                return fps;
        }
        return null;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetTickCount();
}
