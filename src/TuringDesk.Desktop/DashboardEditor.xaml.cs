// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace TuringDesk.Desktop;

internal partial class DashboardEditor : Window
{
    private readonly List<(Button Button, Metric Metric)> options = [];
    private readonly string[] cards;
    private int slot;

    public DashboardLayout Result { get; private set; }

    public DashboardEditor(DashboardLayout layout)
    {
        Result = layout;
        cards = (string[])layout.Cards.Clone();
        InitializeComponent();
        TitleInput.Text = layout.Title;
        foreach (var metric in Metrics.All)
        {
            var button = new Button { Content = metric.Label, Margin = new Thickness(0, 0, 7, 7) };
            button.Click += (_, _) =>
            {
                cards[slot] = metric.Id;
                Feedback.Text = "";
                RefreshChoices();
            };
            Choices.Children.Add(button);
            options.Add((button, metric));
        }
        SlotOne.IsChecked = true;
        RefreshChoices();
    }

    private void SlotChanged(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string index } && int.TryParse(index, out var value))
        {
            slot = value;
            RefreshChoices();
        }
    }

    private void RefreshChoices()
    {
        RadioButton[] slots = [SlotOne, SlotTwo, SlotThree];
        for (var i = 0; i < slots.Length; i++)
            slots[i].Content = $"{i + 1} · {Metrics.Get(cards[i]).Label}";
        foreach (var (button, metric) in options)
            button.Style = (Style)FindResource(metric.Id == cards[slot] ? "Primary" : typeof(Button));
    }

    private DashboardLayout Current() => new(TitleInput.Text.Trim(), (string[])cards.Clone());

    private void CopyPrompt(object sender, RoutedEventArgs e) => Copy(Current().Prompt(), "提示词已复制。");
    private void CopyJson(object sender, RoutedEventArgs e) => Copy(Current().ToJson(), "布局 JSON 已复制。");

    private void Copy(string text, string confirmation)
    {
        try
        {
            Clipboard.SetText(text);
            Feedback.Text = confirmation;
        }
        catch (ExternalException)
        {
            Feedback.Text = "剪贴板忙，请重试。";
        }
    }

    private void ImportJson(object sender, RoutedEventArgs e)
    {
        try
        {
            var layout = DashboardLayout.Parse(Clipboard.GetText());
            TitleInput.Text = layout.Title;
            layout.Cards.CopyTo(cards, 0);
            RefreshChoices();
            Feedback.Text = "布局已导入。确认后将应用到副屏。";
        }
        catch (FormatException error)
        {
            Feedback.Text = error.Message;
        }
        catch (JsonException)
        {
            Feedback.Text = "没有读到有效 JSON，请复制 AI 返回的完整布局。";
        }
        catch (ExternalException)
        {
            Feedback.Text = "剪贴板忙，请重试。";
        }
    }

    private void Apply(object sender, RoutedEventArgs e)
    {
        var layout = Current();
        if (!layout.IsValid)
        {
            Feedback.Text = "请输入 1–24 字符的标题。";
            return;
        }
        Result = layout;
        DialogResult = true;
    }

    private void TitleDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }
}
