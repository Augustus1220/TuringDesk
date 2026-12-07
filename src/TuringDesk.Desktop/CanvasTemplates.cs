// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.IO;

namespace TuringDesk.Desktop;

internal static class CanvasTemplates
{
    private static readonly Lazy<(CanvasLayout Dark, CanvasLayout Light)> PortraitLayouts =
        new(() => (ReadPortrait("dark"), ReadPortrait("light")));

    public static (CanvasLayout Dark, CanvasLayout Light) Portrait => PortraitLayouts.Value;

    private static CanvasLayout ReadPortrait(string mode)
    {
        var resource = $"TuringDesk.Templates.7800x3d-4070-ti-super-{mode}.json";
        using var stream = typeof(CanvasTemplates).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Missing built-in layout: {resource}");
        using var reader = new StreamReader(stream);
        return CanvasLayout.Parse(reader.ReadToEnd(), 480, 800);
    }
}
