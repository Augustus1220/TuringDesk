// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.IO;
using System.Linq;

namespace TuringDesk.Desktop;

internal static class CanvasTemplates
{
    private static readonly Lazy<(CanvasLayout Dark, CanvasLayout Light)> PortraitLayouts =
        new(() => (ReadPortrait("dark"), ReadPortrait("light")));

    public static (CanvasLayout Dark, CanvasLayout Light) Portrait => PortraitLayouts.Value;

    public static CanvasLayout? UpdateSavedPortrait(CanvasLayout? saved)
    {
        if (saved is not { Width: 480, Height: 800, Widgets: not null })
            return saved;
        var (dark, light) = Portrait;
        var current = saved.Background == dark.Background ? dark : light;
        // The FPS badge adds three widgets to the original layout. Match the whole original before upgrading.
        return saved.Version == current.Version && saved.Background == current.Background &&
               saved.Picture == current.Picture && saved.Widgets.Length == current.Widgets.Length - 3 &&
               current.Widgets.Take(saved.Widgets.Length).SequenceEqual(saved.Widgets)
            ? current : saved;
    }

    private static CanvasLayout ReadPortrait(string mode)
    {
        var resource = $"TuringDesk.Templates.7800x3d-4070-ti-super-{mode}.json";
        using var stream = typeof(CanvasTemplates).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Missing built-in layout: {resource}");
        using var reader = new StreamReader(stream);
        return CanvasLayout.Parse(reader.ReadToEnd(), 480, 800);
    }
}
