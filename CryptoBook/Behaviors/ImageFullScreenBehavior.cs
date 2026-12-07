using Microsoft.Xaml.Behaviors;

using System.Windows;
using System.Windows.Input;

using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace CryptoBook.Behaviors
{
    public sealed class ImageFullScreenBehavior: Behavior<FrameworkElement>
    {
        private Window? _window;
        private (WindowState State, WindowStyle Style, ResizeMode ResizeMode) _windowed;

        public static readonly DependencyProperty ToolbarProperty =
            DependencyProperty.Register(nameof(Toolbar), typeof(FrameworkElement),
                typeof(ImageFullScreenBehavior));

        public FrameworkElement? Toolbar
        {
            get => (FrameworkElement?)GetValue(ToolbarProperty);
            set => SetValue(ToolbarProperty, value);
        }

        protected override void OnAttached()
        {
            base.OnAttached();
            AssociatedObject.PreviewMouseLeftButtonDown += OnImageMouseDown;
            AssociatedObject.IsVisibleChanged += OnImageVisibilityChanged;
        }

        protected override void OnDetaching()
        {
            AssociatedObject.PreviewMouseLeftButtonDown -= OnImageMouseDown;
            AssociatedObject.IsVisibleChanged -= OnImageVisibilityChanged;
            LeaveFullScreen();
            base.OnDetaching();
        }

        private void OnImageMouseDown(object sender, MouseButtonEventArgs e)
        {
            if(e.ClickCount != 2 || Window.GetWindow(AssociatedObject) is not { } window)
                return;

            e.Handled = true;
            if(_window is null)
                EnterFullScreen(window);
            else
                LeaveFullScreen();
        }

        private void OnWindowKeyDown(object sender, KeyEventArgs e)
        {
            if(e.Key != Key.Escape || e.KeyboardDevice.Modifiers != ModifierKeys.None)
                return;

            e.Handled = true;
            LeaveFullScreen();
        }

        private void OnImageVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if(e.NewValue is false && _window?.IsVisible == true)
                LeaveFullScreen();
        }

        private void EnterFullScreen(Window window)
        {
            _window = window;
            _windowed = (window.WindowState, window.WindowStyle, window.ResizeMode);
            window.PreviewKeyDown += OnWindowKeyDown;
            window.Closed += OnWindowClosed;
            window.WindowState = WindowState.Normal;
            window.WindowStyle = WindowStyle.None;
            window.ResizeMode = ResizeMode.NoResize;
            window.WindowState = WindowState.Maximized;
            Toolbar?.SetCurrentValue(UIElement.VisibilityProperty, Visibility.Collapsed);
        }

        private void OnWindowClosed(object? sender, EventArgs e) => LeaveFullScreen(restore: false);

        private void LeaveFullScreen(bool restore = true)
        {
            if(_window is not { } window)
                return;

            _window = null;
            window.PreviewKeyDown -= OnWindowKeyDown;
            window.Closed -= OnWindowClosed;
            if(!restore)
                return;

            window.WindowState = WindowState.Normal;
            window.WindowStyle = _windowed.Style;
            window.ResizeMode = _windowed.ResizeMode;
            window.WindowState = _windowed.State;
            Toolbar?.SetCurrentValue(UIElement.VisibilityProperty, Visibility.Visible);
        }
    }
}
