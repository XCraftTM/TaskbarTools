using Deskband11Lib.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using WinRT.Interop;

namespace TaskbarTools.App.Hosting;

/// <summary>
/// WinUI 3 host on top of <see cref="TaskbarContentHostBase"/> that avoids two issues in
/// <c>Deskband11Lib.WinUI.TaskbarContentHost</c> (v1.6.2):
/// <list type="bullet">
/// <item>
/// Does not allocate a per-window <c>UISettings</c> subscription that would leak the closed
/// <see cref="Window"/>, XAML tree and DirectComposition backdrop whenever a window is rebuilt
/// (theme changes are already managed centrally by <see cref="WidgetManager"/>).
/// </item>
/// <item>
/// Does not restore the border/titlebar (<c>OverlappedPresenter.SetBorderAndTitleBar(true, true)</c>)
/// on detach, since widget windows are always closed and never restored to desktop windows – avoiding
/// the native <c>0xc0000409 / E_ACCESSDENIED</c> fail-fast in <c>Microsoft.UI.Windowing.Core.dll</c>.
/// </item>
/// </list>
/// </summary>
public sealed class WinUITaskbarHost : TaskbarContentHostBase
{
    private readonly FrameworkElement _contentElement;

    public WinUITaskbarHost(Window window, FrameworkElement contentElement, TaskbarContentHostOptions options)
        : base(new PlatformAdapter(window, contentElement, options), options)
    {
        _contentElement = contentElement;
        _contentElement.SizeChanged += OnContentElementSizeChanged;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _contentElement.SizeChanged -= OnContentElementSizeChanged;
        base.Dispose(disposing);
    }

    private void OnContentElementSizeChanged(object sender, SizeChangedEventArgs e) => NotifyContentSizeChanged();

    private sealed class PlatformAdapter(Window window, FrameworkElement contentElement, TaskbarContentHostOptions options)
        : ITaskbarHostPlatformAdapter
    {
        private readonly nint _windowHandle = WindowNative.GetWindowHandle(window);
        private bool _prepared;

        public nint WindowHandle => _windowHandle;

        public double RequestedWidth
        {
            get
            {
                if (options.PreferredWidth > 0) return options.PreferredWidth;
                if (!double.IsNaN(contentElement.Width) && contentElement.Width > 0) return contentElement.Width;
                if (contentElement.ActualWidth > 0) return contentElement.ActualWidth;
                return options.PreferredWidth;
            }
        }

        public double RequestedHeight
        {
            get
            {
                if (options.PreferredHeight > 0) return options.PreferredHeight;
                if (!double.IsNaN(contentElement.Height) && contentElement.Height > 0) return contentElement.Height;
                if (contentElement.ActualHeight > 0) return contentElement.ActualHeight;
                return options.PreferredHeight;
            }
        }

        public void PrepareWindowForChildHosting()
        {
            if (_prepared) return;
            _prepared = true;

            window.ExtendsContentIntoTitleBar = true;
            window.AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
            if (window.AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.SetBorderAndTitleBar(hasBorder: false, hasTitleBar: false);
                presenter.IsResizable = false;
                presenter.IsMaximizable = false;
                presenter.IsMinimizable = false;
            }
        }

        // Widget windows are always destroyed on detach, never restored to bordered desktop windows.
        public void RestoreWindowAfterChildHosting() => _prepared = false;

        public void ApplyContentBounds(double maxWidth, double width, double height)
        {
            contentElement.MaxWidth = maxWidth;
            contentElement.Width = width;
            contentElement.Height = height;
        }

        public void RunOnDispatcher(Action action) => window.DispatcherQueue.TryEnqueue(() => action());

        public ITaskbarHostTimer CreateTimer(TimeSpan interval, Action tick) =>
            new DispatcherHostTimer(window.DispatcherQueue, interval, tick);
    }

    private sealed class DispatcherHostTimer : ITaskbarHostTimer
    {
        private readonly DispatcherQueueTimer _timer;
        private readonly Action _tick;

        public DispatcherHostTimer(DispatcherQueue dispatcher, TimeSpan interval, Action tick)
        {
            _tick = tick;
            _timer = dispatcher.CreateTimer();
            _timer.Interval = interval;
            _timer.Tick += OnTick;
        }

        public bool IsRunning => _timer.IsRunning;

        public TimeSpan Interval
        {
            get => _timer.Interval;
            set => _timer.Interval = value;
        }

        public void Start() => _timer.Start();

        public void Stop() => _timer.Stop();

        public void Dispose()
        {
            _timer.Stop();
            _timer.Tick -= OnTick;
        }

        private void OnTick(DispatcherQueueTimer sender, object args) => _tick();
    }
}
