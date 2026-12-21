using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Crescent.UI.Controls.Toasts;

namespace Crescent.UI.Controls.Toolbar
{
    public class NotificationsButton : CrescentButton
    {
        private StackPanel toastStack;

        public NotificationsButton() : base(ButtonStyle.Transparent)
        {
            using Stream stream = AssetLoader.Open(new Uri("avares://Crescent.UI/Assets/Icons/notifications.png"));
            Image image = new()
            {
                Source = new Bitmap(stream)
            };

            Width = 24;
            Height = 24;
            Content = image;
            RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
            toastStack = new()
            {
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };

            MiddleClickScrollViewer scrollViewer = new()
            {
                Content = toastStack,
                Width = 320,
                MaxHeight = 400,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };

            Flyout flyout = new()
            {
                Placement = PlacementMode.BottomEdgeAlignedRight,
                Content = scrollViewer
            };
            
            flyout.Opening += (_, _) => PopulateToasts();
            Flyout = flyout;
        }

        private void PopulateToasts()
        {
            toastStack.Children.Clear();
            if (ToastManager.toastHistory.Count == 0)
            {
                toastStack.Children.Add(new TextBlock
                {
                    Text = "No notifications",
                    Foreground = Brushes.Gray,
                    FontSize = 12,
                    Margin = new(8)
                });
                return;
            }

            for (int i = ToastManager.toastHistory.Count - 1; i >= 0; i--)
            {
                ToastData toastData = ToastManager.toastHistory[i];
                Border border = new()
                {
                    Background = Colors.MainGradient,
                    CornerRadius = new(8),
                    Padding = new(10, 8),
                    ClipToBounds = true
                };

                StackPanel stackPanel = new()
                {
                    Spacing = 2
                };
                
                stackPanel.Children.Add(new TextBlock
                {
                    Text = toastData.name,
                    FontWeight = FontWeight.SemiBold,
                    FontSize = 14,
                    TextWrapping = TextWrapping.Wrap
                });

                stackPanel.Children.Add(new TextBlock
                {
                    Text = toastData.text,
                    FontWeight = FontWeight.Regular,
                    FontSize = 12,
                    Foreground = Brushes.LightGray,
                    TextWrapping = TextWrapping.Wrap
                });

                border.Child = stackPanel;
                toastStack.Children.Add(border);
            }
        }
    }
}