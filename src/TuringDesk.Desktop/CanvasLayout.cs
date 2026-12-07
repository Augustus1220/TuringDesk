// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TuringDesk.Desktop;

internal enum WidgetKind { Card, Progress, Gauge, Line, Number, Text, Background, Meter, Icon }

internal sealed record CanvasWidget(WidgetKind Kind, int X, int Y, int Width, int Height,
    string Metric = "cpu-load", string Text = "", string Color = "", int Font = 28,
    double Minimum = 0, double Maximum = 100,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool ColorByValue = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool AlignRight = false);

internal sealed record CanvasLayout(int Width, int Height, CanvasWidget[] Widgets,
    string Background = "", string? Picture = null, int Version = 2)
{
    public const int MaxWidgets = 64;

    private static readonly JsonSerializerOptions Format = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
        WriteIndented = true,
        MaxDepth = 12
    };

    public bool Fits(int width, int height) => Width == width && Height == height && IsValid;

    [JsonIgnore]
    public bool IsValid => Version == 2 && (Width, Height) is (480, 800) or (800, 480) &&
                           ValidColor(Background) && (Picture is null || Picture.Length <= 3_000_000) &&
                           Widgets is { Length: <= MaxWidgets } && Widgets.All(w => w is not null && ValidWidget(w, Width, Height));

    private static bool ValidWidget(CanvasWidget w, int width, int height) =>
        Enum.IsDefined(w.Kind) && w.Width >= 16 && w.Height >= 16 &&
        w.Width <= width && w.Height <= height && w.X >= 0 && w.Y >= 0 &&
        w.X <= width - w.Width && w.Y <= height - w.Height &&
        w.Font is >= 8 and <= 96 && w.Text is { Length: <= 96 } && !w.Text.Any(char.IsControl) &&
        (w.Kind != WidgetKind.Icon || IsIcon(w.Text)) &&
        Metrics.IsKnown(w.Metric) && ValidColor(w.Color) && double.IsFinite(w.Minimum) &&
        double.IsFinite(w.Maximum) && double.IsFinite(w.Maximum - w.Minimum) && w.Maximum > w.Minimum;

    public static bool ValidColor(string? value) =>
        value is "" || value is { Length: 7 } && value[0] == '#' && value.Skip(1).All(Uri.IsHexDigit);

    public static bool IsIcon(string name) => name is "cpu" or "gpu" or "memory";

    public string ToJson() => JsonSerializer.Serialize(this, Format);

    public static CanvasLayout Parse(string json, int width, int height)
    {
        if (json.Length > 3_100_000)
            throw new FormatException("布局内容过长。");
        json = json.Trim();
        if (json.StartsWith("```", StringComparison.Ordinal) && json.EndsWith("```", StringComparison.Ordinal) &&
            json.IndexOf('\n') is var newline && newline >= 0 && newline < json.Length - 3)
            json = json[(newline + 1)..^3].Trim();
        var layout = JsonSerializer.Deserialize<CanvasLayout>(json, Format);
        if (layout?.Fits(width, height) != true)
            throw new FormatException($"布局必须为 {width}×{height}、版本 2、最多 {MaxWidgets} 个合法组件。");
        return layout;
    }

    public static CanvasLayout FromQuick(int width, int height, DashboardLayout quick)
    {
        var portrait = width < height;
        var widgets = new List<CanvasWidget>
        {
            new(WidgetKind.Text, 22, 16, width - 44, 49, Text: quick.Title, Font: 26),
            new(WidgetKind.Line, 22, 82, portrait ? 436 : 372, portrait ? 228 : 244, "cpu-load"),
            new(WidgetKind.Line, portrait ? 22 : 406, portrait ? 324 : 82,
                portrait ? 436 : 372, portrait ? 228 : 244, "gpu-load")
        };
        if (portrait)
        {
            widgets.Add(new(WidgetKind.Card, 22, 566, 436, 94, quick.Cards[0]));
            widgets.Add(new(WidgetKind.Card, 22, 674, 210, 104, quick.Cards[1]));
            widgets.Add(new(WidgetKind.Card, 248, 674, 210, 104, quick.Cards[2]));
        }
        else
        {
            for (var i = 0; i < 3; i++)
                widgets.Add(new(WidgetKind.Card, 22 + i * 254, 340, 242, 116, quick.Cards[i]));
        }
        return new(width, height, [.. widgets]);
    }
}
