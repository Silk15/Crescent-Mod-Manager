using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Crescent.UI.Controls
{
    public class MiddleClickScrollViewer : ScrollViewer
    {
        public static readonly StyledProperty<double> AutoScrollSensitivityProperty = AvaloniaProperty.Register<MiddleClickScrollViewer, double>(nameof(AutoScrollSensitivity), 0.15);
        
        private Point? origin;
        private Vector velocity;
        private DispatcherTimer timer;

        protected override Type StyleKeyOverride => typeof(ScrollViewer);
        
        public double AutoScrollSensitivity
        {
            get => GetValue(AutoScrollSensitivityProperty);
            set => SetValue(AutoScrollSensitivityProperty, value);
        }

        public MiddleClickScrollViewer()
        {
            Background = Avalonia.Media.Brushes.Transparent;
            timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, OnAutoScrollTick);
            AddHandler(PointerPressedEvent, OnMiddlePointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
            AddHandler(PointerMovedEvent, OnMiddlePointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
            AddHandler(PointerReleasedEvent, OnMiddlePointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        }

        private void OnMiddlePointerPressed(object? sender, PointerPressedEventArgs evt)
        {
            if (evt.GetCurrentPoint(this).Properties.IsMiddleButtonPressed)
            {
                origin = evt.GetPosition(this);
                velocity = Vector.Zero;
                evt.Pointer.Capture(this);
                Cursor = new Cursor(StandardCursorType.SizeNorthSouth);
                timer.Start();
                evt.Handled = true;
            }
        }

        private void OnMiddlePointerMoved(object? sender, PointerEventArgs evt)
        {
            if (origin.HasValue)
            {
                Point current = evt.GetPosition(this);
                velocity = (current - origin.Value) * AutoScrollSensitivity;
                evt.Handled = true;
            }
        }

        private void OnMiddlePointerReleased(object? sender, PointerReleasedEventArgs evt)
        {
            if (origin.HasValue && evt.InitialPressMouseButton == MouseButton.Middle)
            {
                StopAutoScroll(evt.Pointer);
                evt.Handled = true;
            }
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs evt)
        {
            base.OnPointerCaptureLost(evt);
            StopAutoScroll(null);
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs evt)
        {
            base.OnDetachedFromVisualTree(evt);
            StopAutoScroll(null);
        }

        private void StopAutoScroll(IPointer? pointer)
        {
            timer.Stop();
            origin = null;
            velocity = Vector.Zero;
            pointer?.Capture(null);
            Cursor = Cursor.Default;
        }

        private void OnAutoScrollTick(object? sender, EventArgs evt)
        {
            if (origin.HasValue && velocity != Vector.Zero)
                Offset = new Vector(Offset.X + velocity.X, Offset.Y + velocity.Y);
        }
    }
}