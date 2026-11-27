using System.Runtime.InteropServices;
using TaskbarTools.Core.Diagnostics;
using static TaskbarTools.App.Native.NativeMethods;

namespace TaskbarTools.App.Tray;

/// <summary>Ein Eintrag im Tray-Kontextmenü.</summary>
public sealed record TrayMenuItem(string Text, Action? OnClick, bool IsSeparator = false, bool IsEnabled = true, bool IsChecked = false)
{
    public static TrayMenuItem Separator { get; } = new(string.Empty, null, IsSeparator: true);
}

/// <summary>
/// Schlankes Tray-Icon über Shell_NotifyIcon, ohne Zusatzpaket.
/// Nutzt ein verstecktes Top-Level-Fenster (kein HWND_MESSAGE), weil nur Top-Level-Fenster die
/// Broadcast-Nachricht "TaskbarCreated" bekommen. Damit taucht das Icon nach einem Explorer-Neustart wieder auf.
/// Muss auf dem UI-Thread erstellt werden (dessen Nachrichtenschleife bedient das Fenster).
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private const string WindowClassName = "TaskbarTools.TrayWindow";
    private const uint CallbackMessage = WM_APP + 1;
    private const int SM_CXSMICON = 49;

    private readonly WndProc _wndProc; // Referenz halten, sonst sammelt der GC den Delegate ein.
    private readonly uint _taskbarCreatedMessage;
    private readonly nint _hInstance;
    private readonly nint _hwnd;
    private readonly nint _hIcon;
    private readonly Func<IReadOnlyList<TrayMenuItem>> _menuFactory;
    private string _tooltip;
    private bool _disposed;

    public TrayIcon(string iconPath, string tooltip, Func<IReadOnlyList<TrayMenuItem>> menuFactory)
    {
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

        // Unsichtbares Top-Level-Fenster (ohne WS_VISIBLE).
        _hwnd = CreateWindowEx(0, WindowClassName, "TaskbarTools Tray", 0, 0, 0, 0, 0, 0, 0, _hInstance, 0);
        if (_hwnd == 0) throw new InvalidOperationException($"Tray-Fenster konnte nicht erstellt werden (Fehler {Marshal.GetLastWin32Error()}).");

        var size = GetSystemMetrics(SM_CXSMICON);
        _hIcon = LoadImage(0, iconPath, IMAGE_ICON, size, size, LR_LOADFROMFILE);
        if (_hIcon == 0) Log.Warn($"Tray-Icon konnte nicht geladen werden: {iconPath}");

        AddIcon();
    }

    /// <summary>Tooltip beim Überfahren des Icons (max. 127 Zeichen).</summary>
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

    /// <summary>Zeigt eine Windows-Benachrichtigung (Sprechblase/Toast) am Tray-Icon.</summary>
    public void ShowNotification(string title, string text)
    {
        const int NIF_INFO = 0x10;
        const uint NIIF_INFO = 0x1;
        var data = CreateData(NIF_INFO);
        data.szInfoTitle = title.Length > 63 ? title[..63] : title;
        data.szInfo = text.Length > 255 ? text[..255] : text;
        data.dwInfoFlags = NIIF_INFO;
        if (!Shell_NotifyIcon(NIM_MODIFY, ref data)) Log.Warn("Benachrichtigung konnte nicht angezeigt werden.");
    }

    private void AddIcon()
    {
        var data = CreateData(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
        if (!Shell_NotifyIcon(NIM_ADD, ref data)) Log.Warn("Shell_NotifyIcon(NIM_ADD) fehlgeschlagen.");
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
                Log.Info("Explorer neu gestartet – Tray-Icon wird neu hinzugefügt.");
                AddIcon();
                return 0;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Fehler im Tray-Fenster", ex);
        }

        return DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private void ShowMenu()
    {
        var items = _menuFactory();
        var menu = CreatePopupMenu();
        try
        {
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
            // Ohne SetForegroundWindow schließt sich das Menü nicht beim Wegklicken (bekanntes Win32-Verhalten).
            SetForegroundWindow(_hwnd);
            var command = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_BOTTOMALIGN, pt.X, pt.Y, _hwnd, 0);
            PostMessage(_hwnd, WM_NULL, 0, 0);

            if (command > 0 && command <= items.Count) items[(int)command - 1].OnClick?.Invoke();
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        var data = CreateData(0);
        Shell_NotifyIcon(NIM_DELETE, ref data);
        if (_hIcon != 0) DestroyIcon(_hIcon);
        DestroyWindow(_hwnd);
        UnregisterClass(WindowClassName, _hInstance);
    }
}
