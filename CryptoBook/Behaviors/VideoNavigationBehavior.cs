using CryptoBook.Interfaces;

using FlyleafLib.Controls.WPF;

using Microsoft.Xaml.Behaviors;

using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace CryptoBook.Behaviors
{
    /// <summary>
    /// Routes player shortcuts from Flyleaf's native render windows.
    /// </summary>
    public sealed class VideoNavigationBehavior: Behavior<FlyleafHost>
    {
        private Window? _owner;
        private Window? _surface;
        private Window? _overlay;

        public static readonly DependencyProperty ViewModelProperty =
            DependencyProperty.Register(
                nameof(ViewModel),
                typeof(IMediaPlayerViewModel),
                typeof(VideoNavigationBehavior));

        public IMediaPlayerViewModel? ViewModel
        {
            get => (IMediaPlayerViewModel?)GetValue(ViewModelProperty);
            set => SetValue(ViewModelProperty, value);
        }

        protected override void OnAttached()
        {
            base.OnAttached();
            AssociatedObject.Loaded += OnLoaded;
            AssociatedObject.Unloaded += OnUnloaded;
            AssociatedObject.PreviewKeyDown += OnPreviewKeyDown;
            AssociatedObject.SurfaceCreated += OnFlyleafWindowCreated;
            AssociatedObject.OverlayCreated += OnFlyleafWindowCreated;
        }

        protected override void OnDetaching()
        {
            AssociatedObject.Loaded -= OnLoaded;
            AssociatedObject.Unloaded -= OnUnloaded;
            AssociatedObject.PreviewKeyDown -= OnPreviewKeyDown;
            AssociatedObject.SurfaceCreated -= OnFlyleafWindowCreated;
            AssociatedObject.OverlayCreated -= OnFlyleafWindowCreated;
            DetachWindows();
            base.OnDetaching();
        }

        private void OnLoaded(object sender, RoutedEventArgs args)
        {
            _owner = Window.GetWindow(AssociatedObject);
            if(_owner is not null)
                _owner.PreviewKeyDown += OnOwnerPreviewKeyDown;
            AttachFlyleafWindows();
        }

        private void OnUnloaded(object sender, RoutedEventArgs args) =>
            DetachWindows();

        private void OnFlyleafWindowCreated(object? sender, EventArgs args) =>
            AttachFlyleafWindows();

        private void AttachFlyleafWindows()
        {
            AttachWindow(ref _surface, AssociatedObject.Surface);

            var overlay = ReferenceEquals(
                AssociatedObject.Overlay,
                AssociatedObject.Surface)
                ? null
                : AssociatedObject.Overlay;
            AttachWindow(ref _overlay, overlay);
        }

        private void DetachWindows()
        {
            if(_owner is not null)
            {
                _owner.PreviewKeyDown -= OnOwnerPreviewKeyDown;
                _owner = null;
            }
            AttachWindow(ref _surface, null);
            AttachWindow(ref _overlay, null);
        }

        private void AttachWindow(ref Window? current, Window? replacement)
        {
            if(ReferenceEquals(current, replacement))
                return;

            if(current is not null)
            {
                current.PreviewKeyDown -= OnPreviewKeyDown;
                current.Activated -= OnPlayerWindowActivated;
                current.Deactivated -= OnPlayerWindowDeactivated;
            }

            current = replacement;
            if(current is not null)
            {
                current.PreviewKeyDown += OnPreviewKeyDown;
                current.Activated += OnPlayerWindowActivated;
                current.Deactivated += OnPlayerWindowDeactivated;
            }
        }

        private void OnPlayerWindowActivated(object? sender, EventArgs args) =>
            ExecuteFocusCommand(activated: true);

        private void OnPlayerWindowDeactivated(object? sender, EventArgs args)
        {
            AssociatedObject.Dispatcher.BeginInvoke(
                DispatcherPriority.Input,
                new Action(() =>
                {
                    if(!IsAnyPlayerWindowActive())
                        ExecuteFocusCommand(activated: false);
                }));
        }

        private bool IsAnyPlayerWindowActive() =>
            Window.GetWindow(AssociatedObject)?.IsActive == true ||
            AssociatedObject.Surface?.IsActive == true ||
            AssociatedObject.Overlay?.IsActive == true;

        private void ExecuteFocusCommand(bool activated)
        {
            IMediaPlayerViewModel? viewModel = ResolveViewModel();
            if(viewModel is null)
                return;

            var command = activated
                ? viewModel.ActivatedCommand
                : viewModel.DeactivatedCommand;
            if(command.CanExecute(null))
                command.Execute(null);
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs args)
        {
            var key = args.Key == Key.System ? args.SystemKey : args.Key;
            if(HandleShortcut(key, args.KeyboardDevice.Modifiers))
                args.Handled = true;
        }

        private void OnOwnerPreviewKeyDown(object sender, KeyEventArgs args)
        {
            if(args.Key == Key.Escape)
                OnPreviewKeyDown(sender, args);
        }

        internal bool HandleShortcut(Key key, ModifierKeys modifiers)
        {
            if(key == Key.Escape && modifiers == ModifierKeys.None &&
               AssociatedObject is { IsFullScreen: true } host)
            {
                host.IsFullScreen = false;
                return true;
            }

            return modifiers switch
            {
                ModifierKeys.None => key switch
                {
                    Key.Left => ExecuteSeek(backward: true),
                    Key.Right => ExecuteSeek(backward: false),
                    _ => false
                },
                ModifierKeys.Alt => key switch
                {
                    Key.Left => ExecuteNavigation(previous: true),
                    Key.Right => ExecuteNavigation(previous: false),
                    _ => false
                },
                _ => false
            };
        }

        private bool ExecuteSeek(bool backward)
        {
            IMediaPlayerViewModel? viewModel = ResolveViewModel();
            if(viewModel is null || !viewModel.VideoService.IsMediaLoaded)
                return false;

            if(backward)
                viewModel.VideoService.FrameBackward();
            else
                viewModel.VideoService.FrameForward();
            return true;
        }

        private bool ExecuteNavigation(bool previous)
        {
            IMediaPlayerViewModel? viewModel = ResolveViewModel();
            if(viewModel is null)
                return false;

            var command = previous
                ? viewModel.PreviousVideoCommand
                : viewModel.NextVideoCommand;
            if(!command.CanExecute(null))
                return false;

            command.Execute(null);
            return true;
        }

        private IMediaPlayerViewModel? ResolveViewModel() =>
            ViewModel ??
            Window.GetWindow(AssociatedObject)?.DataContext as
                IMediaPlayerViewModel;
    }
}
