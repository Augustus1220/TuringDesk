// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TuringDesk.Desktop;

internal sealed record SavedTemplate(string Name, CanvasLayout Layout)
{
    [JsonIgnore]
    public string Resolution => $"{Layout.Width} × {Layout.Height}";
}

internal static class UserTemplates
{
    private static readonly string DirectoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TuringDesk", "Templates");

    internal static IReadOnlyList<SavedTemplate> Load(string? directory = null)
    {
        directory ??= DirectoryPath;
        if (!Directory.Exists(directory))
            return [];

        var templates = new List<SavedTemplate>();
        foreach (var path in Directory.EnumerateFiles(directory, "*.json"))
        {
            try
            {
                if (new FileInfo(path).Length > 3_200_000) continue;
                var record = JsonSerializer.Deserialize<SavedTemplate>(File.ReadAllText(path));
                if (record?.Layout is { IsValid: true } && ValidName(record.Name))
                    templates.Add(record);
            }
            catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
            {
                // Keep the rest of the library usable when an individual file is unavailable.
            }
        }
        return templates.OrderBy(template => template.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    internal static SavedTemplate Save(string name, CanvasLayout layout, string? directory = null)
    {
        directory ??= DirectoryPath;
        name = name.Trim();
        if (!ValidName(name))
            throw new FormatException("请输入 1 至 64 个字符的模板名称。");
        if (!layout.IsValid)
            throw new FormatException("当前布局包含无效组件。");
        if (Load(directory).Any(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new FormatException("此模板名称已存在。");

        var record = new SavedTemplate(name, layout);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".json");
        var staging = path + ".tmp";
        try
        {
            File.WriteAllText(staging, JsonSerializer.Serialize(record));
            File.Move(staging, path);
        }
        finally
        {
            File.Delete(staging);
        }
        return record;
    }

    private static bool ValidName(string? name) => name is { Length: > 0 and <= 64 } &&
        !string.IsNullOrWhiteSpace(name) && !name.Any(char.IsControl);
}
