using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Shift4.Native;

namespace Shift4.Services;

/// <summary>
/// 轻量全局低级鼠标监听（WH_MOUSE_LL），用于录屏期间检测鼠标进出选区及点击框外快捷停止。
/// 不阻断原始鼠标消息，保证底层目标应用操作零延迟。
/// </summary>
internal sealed class GlobalMouseHook : IDisposable
{
    private readonly Win32.LowLevelMouseProc _hookProc;
    private IntPtr _hookHandle;
    private bool _disposed;

    public event Action<int, int>? MouseMoved;
    public event Action<int, int>? LeftButtonDown;

    public GlobalMouseHook()
    {
        _hookProc = HookCallback;
    }

    public void Start()
    {
        if (_disposed || _hookHandle != IntPtr.Zero) return;

        using Process currentProcess = Process.GetCurrentProcess();
        using ProcessModule? mainModule = currentProcess.MainModule;
        IntPtr moduleHandle = Win32.GetModuleHandle(mainModule?.ModuleName);
        _hookHandle = Win32.SetWindowsHookEx(Win32.WH_MOUSE_LL, _hookProc, moduleHandle, 0);
    }

    public void Stop()
    {
        if (_hookHandle != IntPtr.Zero)
        {
            Win32.UnhookWindowsHookEx(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = wParam.ToInt32();
            if (msg == Win32.WM_MOUSEMOVE || msg == Win32.WM_LBUTTONDOWN)
            {
                var data = Marshal.PtrToStructure<Win32.MSLLHOOKSTRUCT>(lParam);
                if (msg == Win32.WM_MOUSEMOVE)
                {
                    MouseMoved?.Invoke(data.pt.X, data.pt.Y);
                }
                else
                {
                    LeftButtonDown?.Invoke(data.pt.X, data.pt.Y);
                }
            }
        }
        return Win32.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed) return;
        Stop();
        _disposed = true;
    }
}
