using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Crescent.UI.Controls
{
    public class CrescentMenuItem : MenuItem
    {
        public event Action? onClick;

        protected override void OnClick(RoutedEventArgs evt)
        {
            base.OnClick(evt);
            onClick?.Invoke();
        }
    }
}