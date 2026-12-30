using System;
using System.Windows.Interop;
using Shift4.Native;

namespace Shift4.Services;

internal sealed class HotKeyManager : IDisposable
{
    private const int HotKeyId = 0x5346;
    private readonly Action _onTrigger;
    private readonly HwndSource _hwndSource;
    private bool _disposed;

    public bool IsEnabled { get; private set; }

    public HotKeyManager(Action onTrigger)
    {
        _onTrigger = onTrigger;

        var parameters = new HwndSourceParameters("Shift4HotKeySink")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0
        };
        _hwndSource = new HwndSource(parameters);
        _hwndSource.AddHook(WndProc);
    }

    public bool Register()
    {
        if (_disposed) return false;
        if (IsEnabled) return true;

        bool ok = Win32.RegisterHotKey(
            _hwndSource.Handle,
            HotKeyId,
            Win32.MOD_SHIFT | Win32.MOD_NOREPEAT,
            Win32.VK_4);

        IsEnabled = ok;
        return ok;
    }

    public void Unregister()
    {
        if (_disposed || !IsEnabled) return;
        Win32.UnregisterHotKey(_hwndSource.Handle, HotKeyId);
        IsEnabled = false;
    }

    public bool Toggle()
    {
        if (IsEnabled)
        {
            Unregister();
        }
        else
        {
            Register();
        }
        return IsEnabled;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32.WM_HOTKEY && wParam.ToInt32() == HotKeyId)
        {
            handled = true;
            _onTrigger();
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        Unregister();
        _hwndSource.RemoveHook(WndProc);
        _hwndSource.Dispose();
        _disposed = true;
    }
}
