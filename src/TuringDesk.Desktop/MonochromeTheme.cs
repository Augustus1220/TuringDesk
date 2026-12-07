// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace TuringDesk.Desktop;

internal enum AppearanceMode { System, Light, Dark }

internal static class MonochromeTheme
{
    public static readonly IReadOnlyDictionary<string, SolidColorBrush> Light = Create(
        "#FFFFFF", "#FFFFFF", "#F5F5F5", "#E6E6E6", "#111111", "#646464",
        "#111111", "#FFFFFF", "#ECECEC", "#F7F7F7", "#0C0C0C", "#D2D2D2",
        "#2254C8", "#FFFFFF", "#19704D", "#FFFFFF");

    public static readonly IReadOnlyDictionary<string, SolidColorBrush> Dark = Create(
        "#000000", "#0C0C0C", "#171717", "#292929", "#F4F4F4", "#A6A6A6",
        "#F2F2F2", "#111111", "#242424", "#050505", "#111111", "#525252",
        "#AFCBFF", "#11244B", "#A7E0BE", "#112B21");

    public static bool IsLight(AppearanceMode mode)
    {
        if (mode != AppearanceMode.System)
            return mode == AppearanceMode.Light;
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int value ? value != 0 : SystemColors.WindowColor.R >= 128;
    }

    private static IReadOnlyDictionary<string, SolidColorBrush> Create(params string[] values)
    {
        string[] roles = ["Background", "Surface", "Raised", "Line", "Text", "Muted", "Accent",
            "OnAccent", "Selected", "PreviewMat", "Bezel", "BezelLine",
            "Action", "OnAction", "Success", "OnSuccess"];
        var brushes = new Dictionary<string, SolidColorBrush>(roles.Length);
        for (var i = 0; i < roles.Length; i++)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(values[i]));
            brush.Freeze();
            brushes.Add(roles[i], brush);
        }
        return brushes;
    }
}
