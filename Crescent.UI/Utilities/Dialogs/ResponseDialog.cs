using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Crescent.UI.Windows;

namespace Crescent.UI.Dialogs
{
    public abstract class ResponseDialog : Dialog
    {
        public string InputText { get; set; } = string.Empty;

        public ResponseDialog(string windowTitle)
        {
            Title = windowTitle;
            Width = 600;
            SizeToContent = SizeToContent.Height;
            Background = Colors.MainGradient;
            CanResize = false;
            WindowDecorations = WindowDecorations.None;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Owner = Application.MainWindow;
            Focusable = true;
            Icon = new WindowIcon(AssetLoader.Open(new Uri(MainWindow.IconUri)));
            ShowInTaskbar = true;
        }

        public static StackPanel GetBasePanel(string promptText) => new()
        {
            Margin = new Thickness(20),
            Spacing = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock
                {
                    Text = promptText,
                    FontWeight = FontWeight.SemiBold,
                    TextWrapping = TextWrapping.Wrap
                }
            }
        };

        public static StackPanel GetButtonPanel() => new()
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Right
        };
    }
}