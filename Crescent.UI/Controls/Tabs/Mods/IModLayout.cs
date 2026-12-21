using Avalonia;
using Avalonia.Controls;
using Crescent.Plugins;
using Crescent.UI.Controls.Tabs.Elements;

namespace Crescent.UI.Controls.Tabs
{
    public interface IModLayout
    {
        public ModGridType GridType { get; }
        public double EstimatedHeight { get; }
        public Thickness Margin { get; }

        public bool CanShowThumbnail(bool hasImage);

        public Panel GetMod(RenderedMod mod);
        public Panel GetContainer();

        public void ReplaceUpdateControl(RenderedMod mod, Control oldControl, Control newControl);
    }
}