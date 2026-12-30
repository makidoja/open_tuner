using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace OpenTuner.Linux.UI
{
    /// <summary>Small themed message boxes.</summary>
    public static class Dialogs
    {
        public static async Task<bool> Confirm(Window owner, string title, string text, string yes = "YES", string no = "NO")
        {
            var dlg = new Window
            {
                Title = title,
                Width = 480, SizeToContent = SizeToContent.Height, CanResize = false,
                Background = LTheme.B(LTheme.Bg),
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Icon = LTheme.AppIcon()
            };
            var msg = LTheme.Label(text, 13);
            msg.TextWrapping = TextWrapping.Wrap;
            var ok = LTheme.Button(yes, true); ok.MinWidth = 110; ok.Height = 34;
            var cancel = LTheme.Button(no); cancel.MinWidth = 100; cancel.Height = 34;
            ok.Click += (s, e) => dlg.Close(true);
            cancel.Click += (s, e) => dlg.Close(false);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right };
            if (!string.IsNullOrEmpty(no)) buttons.Children.Add(cancel);
            buttons.Children.Add(ok);
            var stack = new StackPanel { Spacing = 18, Margin = new Thickness(20) };
            stack.Children.Add(msg); stack.Children.Add(buttons);
            dlg.Content = stack;
            return await dlg.ShowDialog<bool>(owner);
        }
    }
}
