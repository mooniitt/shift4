using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Shift4.Native;

namespace Shift4.Services;

internal static class ScreenCaptureService
{
    public static MonitorDisplayInfo GetMonitorAtCursor()
    {
        Win32.GetCursorPos(out Win32.POINT pt);
        return GetMonitorForPoint(pt);
    }

    public static MonitorDisplayInfo GetMonitorForPoint(Win32.POINT pt)
    {
        IntPtr hMonitor = Win32.MonitorFromPoint(pt, Win32.MONITOR_DEFAULTTONEAREST);
        var info = new Win32.MONITORINFO
        {
            cbSize = Marshal.SizeOf<Win32.MONITORINFO>()
        };

        if (!Win32.GetMonitorInfo(hMonitor, ref info))
        {
            // 兜底主屏
            int w = (int)Math.Round(SystemParameters.PrimaryScreenWidth);
            int h = (int)Math.Round(SystemParameters.PrimaryScreenHeight);
            var rect = new Win32.RECT { Left = 0, Top = 0, Right = Math.Max(1, w), Bottom = Math.Max(1, h) };
            return new MonitorDisplayInfo(rect, rect, 1.0, 1.0);
        }

        double scaleX = 1.0;
        double scaleY = 1.0;
        try
        {
            if (Win32.GetDpiForMonitor(hMonitor, Win32.MDT_EFFECTIVE_DPI, out uint dpiX, out uint dpiY) == 0)
            {
                scaleX = dpiX / 96.0;
                scaleY = dpiY / 96.0;
            }
        }
        catch
        {
            // 兼容极少数无 shcore.dll 场景
        }

        return new MonitorDisplayInfo(info.rcMonitor, info.rcWork, scaleX, scaleY);
    }

    /// <summary>
    /// 按物理像素瞬时定格指定显示器画面，返回冻结的 WPF BitmapSource。
    /// </summary>
    public static BitmapSource CaptureMonitor(MonitorDisplayInfo monitor)
    {
        int width = monitor.MonitorBounds.Width;
        int height = monitor.MonitorBounds.Height;
        if (width <= 0 || height <= 0)
        {
            throw new InvalidOperationException("未找到有效显示器区域。");
        }

        IntPtr screenDc = Win32.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
        {
            throw new InvalidOperationException("无法获取屏幕设备上下文。");
        }

        IntPtr memDc = IntPtr.Zero;
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr oldObj = IntPtr.Zero;

        try
        {
            memDc = Win32.CreateCompatibleDC(screenDc);
            hBitmap = Win32.CreateCompatibleBitmap(screenDc, width, height);
            if (memDc == IntPtr.Zero || hBitmap == IntPtr.Zero)
            {
                throw new InvalidOperationException("无法创建截屏位图缓冲。");
            }

            oldObj = Win32.SelectObject(memDc, hBitmap);
            bool copied = Win32.BitBlt(
                memDc,
                0,
                0,
                width,
                height,
                screenDc,
                monitor.MonitorBounds.Left,
                monitor.MonitorBounds.Top,
                Win32.SRCCOPY | Win32.CAPTUREBLT);

            if (!copied)
            {
                throw new InvalidOperationException("截屏 BitBlt 失败。");
            }

            BitmapSource source = Imaging.CreateBitmapSourceFromHBitmap(
                hBitmap,
                IntPtr.Zero,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        finally
        {
            if (oldObj != IntPtr.Zero && memDc != IntPtr.Zero)
            {
                Win32.SelectObject(memDc, oldObj);
            }
            if (hBitmap != IntPtr.Zero)
            {
                Win32.DeleteObject(hBitmap);
            }
            if (memDc != IntPtr.Zero)
            {
                Win32.DeleteDC(memDc);
            }
            Win32.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }
}
