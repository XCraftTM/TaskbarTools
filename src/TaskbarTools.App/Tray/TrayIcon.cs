using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using TaskbarTools.Core.Diagnostics;
using static TaskbarTools.App.Native.NativeMethods;

namespace TaskbarTools.App.Tray;

/// <summary>An entry in the tray context menu.</summary>
public sealed record TrayMenuItem(string Text, Action? OnClick, bool IsSeparator = false, bool IsEnabled = true, bool IsChecked = false)
{
    public static TrayMenuItem Separator { get; } = new(string.Empty, null, IsSeparator: true);
}

/// <summary>
/// Lightweight tray icon via Shell_NotifyIcon, without an extra package.
/// Uses a hidden top-level window (not HWND_MESSAGE), because only top-level windows receive the
/// "TaskbarCreated" broadcast message. This makes the icon reappear after an Explorer restart.
/// Must be created on the UI thread (whose message loop services the window).
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private const string WindowClassName = "TaskbarTools.TrayWindow";
    private const uint CallbackMessage = WM_APP + 1;
    private const int SM_CXSMICON = 49;
    private const uint WM_CLOSE = 0x0010;
    private const uint WM_QUERYENDSESSION = 0x0011;
    private const uint WM_ENDSESSION = 0x0016;

    private readonly DispatcherQueue _dispatcher;
    private readonly WndProc _wndProc; // Keep a reference, otherwise the GC collects the delegate.
    private readonly uint _taskbarCreatedMessage;
    private readonly nint _hInstance;
    private readonly nint _hwnd;
    private readonly nint _hIcon;
    private readonly Func<IReadOnlyList<TrayMenuItem>> _menuFactory;
    private string _tooltip;
    private bool _menuOpen;
    private bool _inWindowProc;
    private bool _disposed;

    /// <summary>Windows asks the app to close (sign-out, shutdown, installer via Restart Manager).</summary>
    public event Action? ExitRequested;

    public TrayIcon(string iconPath, string tooltip, Func<IReadOnlyList<TrayMenuItem>> menuFactory)
    {
        _dispatcher = DispatcherQueue.GetForCurrentThread() ?? throw new InvalidOperationException("TrayIcon must be created on the UI thread.");
        _tooltip = tooltip;
        _menuFactory = menuFactory;
        _wndProc = WindowProc;
        _hInstance = GetModuleHandle(null);
        _taskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");

        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = _hInstance,
            lpszClassName = WindowClassName,
        };
        RegisterClassEx(ref wc);

        // Invisible top-level window (without WS_VISIBLE).
        _hwnd = CreateWindowEx(0, WindowClassName, "TaskbarTools Tray", 0, 0, 0, 0, 0, 0, 0, _hInstance, 0);
        if (_hwnd == 0) throw new InvalidOperationException($"Could not create the tray window (error {Marshal.GetLastWin32Error()}).");

        var size = GetSystemMetrics(SM_CXSMICON);
        _hIcon = LoadImage(0, iconPath, IMAGE_ICON, size, size, LR_LOADFROMFILE);
        if (_hIcon == 0) Log.Warn($"Could not load the tray icon: {iconPath}");

        AddIcon();
    }

    /// <summary>Tooltip shown when hovering the icon (max. 127 characters).</summary>
    public string Tooltip
    {
        get => _tooltip;
        set
        {
            _tooltip = value;
            var data = CreateData(NIF_TIP | NIF_SHOWTIP);
            Shell_NotifyIcon(NIM_MODIFY, ref data);
        }
    }

    /// <summary>Shows a Windows notification (balloon/toast) at the tray icon.</summary>
    public void ShowNotification(string title, string text)
    {
        const int NIF_INFO = 0x10;
        const uint NIIF_INFO = 0x1;
        var data = CreateData(NIF_INFO);
        data.szInfoTitle = title.Length > 63 ? title[..63] : title;
        data.szInfo = text.Length > 255 ? text[..255] : text;
        data.dwInfoFlags = NIIF_INFO;
        if (!Shell_NotifyIcon(NIM_MODIFY, ref data)) Log.Warn("Could not show notification.");
    }

    private void AddIcon()
    {
        var data = CreateData(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
        if (!Shell_NotifyIcon(NIM_ADD, ref data)) Log.Warn("Shell_NotifyIcon(NIM_ADD) failed.");
    }

    private NOTIFYICONDATA CreateData(int flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _hwnd,
        uID = 1,
        uFlags = (uint)flags,
        uCallbackMessage = CallbackMessage,
        hIcon = _hIcon,
        szTip = _tooltip.Length > 127 ? _tooltip[..127] : _tooltip,
        szInfo = string.Empty,
        szInfoTitle = string.Empty,
    };

    private nint WindowProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        var wasInWindowProc = _inWindowProc;
        _inWindowProc = true;
        try
        {
            if (msg == CallbackMessage)
            {
                var mouseMessage = (int)lParam;
                if (mouseMessage is WM_RBUTTONUP or WM_LBUTTONUP) ShowMenu();
                return 0;
            }

            if (msg == _taskbarCreatedMessage)
            {
                Log.Info("Explorer restarted – re-adding the tray icon.");
                AddIcon();
                return 0;
            }

            // Sign-out, shutdown or Restart Manager (installers) asks the app to close.
            switch (msg)
            {
                case WM_QUERYENDSESSION:
                    return 1;
                case WM_ENDSESSION when wParam != 0:
                    Log.Info("Session ending (WM_ENDSESSION).");
                    // Enqueue so Shutdown/Application.Exit never runs synchronously inside WndProc.
                    _dispatcher.TryEnqueue(() => ExitRequested?.Invoke());
                    return 0;
                case WM_CLOSE:
                    Log.Info("Close requested (WM_CLOSE).");
                    _dispatcher.TryEnqueue(() => ExitRequested?.Invoke());
                    return 0;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Error in the tray window", ex);
        }
        finally
        {
            _inWindowProc = wasInWindowProc;
        }

        return DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private void ShowMenu()
    {
        if (_menuOpen || _disposed) return;
        _menuOpen = true;
        Action? selectedAction = null;
        var menu = CreatePopupMenu();
        try
        {
            var items = _menuFactory();
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item.IsSeparator)
                {
                    AppendMenu(menu, MF_SEPARATOR, 0, null);
                    continue;
                }

                var flags = MF_STRING;
                if (!item.IsEnabled) flags |= MF_GRAYED;
                if (item.IsChecked) flags |= MF_CHECKED;
                AppendMenu(menu, flags, (nuint)(i + 1), item.Text);
            }

            GetCursorPos(out var pt);
            // Without SetForegroundWindow the menu doesn't close when clicking elsewhere (known Win32 behavior).
            SetForegroundWindow(_hwnd);
            var command = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_BOTTOMALIGN, pt.X, pt.Y, _hwnd, 0);
            PostMessage(_hwnd, WM_NULL, 0, 0);

            if (command > 0 && command <= items.Count) selectedAction = items[(int)command - 1].OnClick;
        }
        finally
        {
            DestroyMenu(menu);
            _menuOpen = false;
        }

        // Dispatch after WindowProc unwinds so actions like Shutdown() -> DestroyWindow / Application.Exit()
        // never run re-entrantly on top of the Win32 WndProc frame (which caused 0xc0000005 in coreclr.dll).
        if (selectedAction is not null)
        {
            _dispatcher.TryEnqueue(() =>
            {
                try
                {
                    selectedAction();
                }
                catch (Exception ex)
                {
                    Log.Error("Tray menu action failed", ex);
                }
            });
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        var data = CreateData(0);
        Shell_NotifyIcon(NIM_DELETE, ref data);
        if (_hIcon != 0) DestroyIcon(_hIcon);
        if (!_inWindowProc)
        {
            DestroyWindow(_hwnd);
            UnregisterClass(WindowClassName, _hInstance);
        }
    }
}
