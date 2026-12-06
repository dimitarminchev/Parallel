using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Parallel.Client.Linux.Views;

/// <summary>Small modal dialogs in the app's style (Avalonia has no built-in message box).</summary>
public static class Dialogs
{
    /// <summary>Shows a message. Returns true if the primary button was chosen.</summary>
    public static async Task<bool> ShowAsync(Window owner, string title, string message, string primary = "OK", string? secondary = null)
    {
        var buttons = new List<(string, object?)> { (primary, true) };
        if (secondary != null) buttons.Add((secondary, false));
        return await ShowCoreAsync(owner, title, message, null, buttons) is true;
    }

    /// <summary>Lets the user pick one of <paramref name="options"/>. Returns its index, or -1 for Cancel.</summary>
    public static async Task<int> ChooseAsync(Window owner, string title, IReadOnlyList<string> options)
    {
        var list = new ListBox
        {
            ItemsSource = options,
            SelectedIndex = 0,
            MaxHeight = 260,
            Background = Palette.Input,
        };
        var result = await ShowCoreAsync(owner, title, null, list, [("Share", "ok"), ("Cancel", null)]);
        return result is "ok" ? list.SelectedIndex : -1;
    }

    private static Task<object?> ShowCoreAsync(Window owner, string title, string? message, Control? extra, IReadOnlyList<(string Text, object? Result)> buttons)
    {
        var dialog = new Window
        {
            Title = title,
            Width = 460,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Palette.Panel,
            Icon = owner.Icon,
        };

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right };
        for (int i = 0; i < buttons.Count; i++)
        {
            var (text, result) = buttons[i];
            var button = new Button
            {
                Content = text,
                MinWidth = 96,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Background = i == 0 ? Palette.Accent : Palette.Control,
                Foreground = Brushes.White,
                IsDefault = i == 0,
                IsCancel = i == buttons.Count - 1 && buttons.Count > 1,
            };
            button.Click += (_, _) => dialog.Close(result);
            row.Children.Add(button);
        }

        var content = new StackPanel { Margin = new Thickness(24, 20), Spacing = 16 };
        content.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeight.Bold, Foreground = Palette.Text });
        if (message != null)
            content.Children.Add(new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Foreground = Palette.Text, FontSize = 14 });
        if (extra != null) content.Children.Add(extra);
        content.Children.Add(row);
        dialog.Content = content;
        return dialog.ShowDialog<object?>(owner);
    }
}
