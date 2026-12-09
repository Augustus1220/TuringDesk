// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using TuringDesk.Protocol;

namespace TuringDesk.Desktop;

internal sealed record StartupTemplate(PanelOrientation Orientation, CanvasLayout? Canvas)
{
    [JsonIgnore]
    public bool IsValid => Orientation switch
    {
        PanelOrientation.Portrait or PanelOrientation.ReversePortrait => Canvas?.Fits(480, 800) == true,
        PanelOrientation.Landscape or PanelOrientation.ReverseLandscape => Canvas?.Fits(800, 480) == true,
        _ => false
    };
}

internal sealed record Preferences(PanelOrientation Orientation = PanelOrientation.Portrait,
    int Brightness = 20, bool AutoWake = false, AppearanceMode Appearance = AppearanceMode.System,
    DashboardLayout? Layout = null, CanvasLayout? PortraitCanvas = null, CanvasLayout? LandscapeCanvas = null,
    bool SilentLogin = false, bool PortraitQuick = false, bool LandscapeQuick = false,
    StartupTemplate? PinnedTemplate = null, bool PreferHwInfo = false)
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TuringDesk", "desktop-settings.json");

    public static Preferences Load()
    {
        try
        {
            var value = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(SettingsPath));
            if (value is not null && Enum.IsDefined(value.Orientation))
                return value with
                {
                    Brightness = Math.Clamp(value.Brightness, 0, 100),
                    Appearance = Enum.IsDefined(value.Appearance) ? value.Appearance : AppearanceMode.System,
                    PortraitCanvas = CanvasTemplates.UpdateSavedPortrait(value.PortraitCanvas),
                    PinnedTemplate = value.PinnedTemplate is { IsValid: true } pinned
                        ? pinned with { Canvas = CanvasTemplates.UpdateSavedPortrait(pinned.Canvas) } : null
                };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            // The window can still run with defaults.
        }
        return new();
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        var staging = SettingsPath + ".tmp";
        File.WriteAllText(staging, JsonSerializer.Serialize(this));
        File.Move(staging, SettingsPath, overwrite: true);
    }
}
