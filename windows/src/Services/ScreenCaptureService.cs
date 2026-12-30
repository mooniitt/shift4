using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Shift4.Native;

namespace Shift4.Services;

internal readonly struct WindowCandidate
{
    public IntPtr Hwnd { get; }
    /// <summary>完整视觉窗口（剔除阴影边）在当前显示器覆盖层中的局部 DIP 坐标。</summary>
    public Rect FullRectDip { get; }
    /// <summary>裁剪到当前显示器可见边界内的局部 DIP 坐标。</summary>
    public Rect VisibleRectDip { get; }
    /// <summary>GetWindowRect 原始物理像素边界（与 PrintWindow 输出画布一致）。</summary>
    public Win32.RECT WindowRectPhys { get; }
    /// <summary>DWMWA_EXTENDED_FRAME_BOUNDS 视觉真实物理像素边界。</summary>
    public Win32.RECT ExtendedBoundsPhys { get; }

    public WindowCandidate(
        IntPtr hwnd,
        Rect fullRectDip,
        Rect visibleRectDip,
        Win32.RECT windowRectPhys,
        Win32.RECT extendedBoundsPhys)
    {
        Hwnd = hwnd;
        FullRectDip = fullRectDip;
        VisibleRectDip = visibleRectDip;
        WindowRectPhys = windowRectPhys;
        ExtendedBoundsPhys = extendedBoundsPhys;
    }
}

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
    /// 按 Z-order（从前到后）枚举目标显示器上的可见应用窗口候选，精准剔除 Win10/11 阴影边与 UWP 挂起窗，
    /// 并保留句柄与物理边界以支持穿透遮挡捕获。
    /// </summary>
    public static IReadOnlyList<WindowCandidate> GetVisibleWindowCandidates(MonitorDisplayInfo monitor)
    {
        var results = new List<WindowCandidate>();
        uint selfPid = (uint)Environment.ProcessId;
        var classBuf = new StringBuilder(128);
        Win32.RECT monBounds = monitor.MonitorBounds;

        Win32.EnumWindows((hwnd, _) =>
        {
            if (!Win32.IsWindowVisible(hwnd) || Win32.IsIconic(hwnd))
            {
                return true;
            }

            Win32.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == selfPid)
            {
                return true;
            }

            int exStyle = Win32.GetWindowLong(hwnd, Win32.GWL_EXSTYLE);
            if ((exStyle & Win32.WS_EX_TOOLWINDOW) != 0)
            {
                return true;
            }

            // 过滤被 DWM 隐藏的 UWP / 其他虚拟桌面挂起窗口
            if (Win32.DwmGetWindowAttribute(hwnd, Win32.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            {
                return true;
            }

            classBuf.Clear();
            int len = Win32.GetClassName(hwnd, classBuf, classBuf.Capacity);
            if (len > 0)
            {
                string cls = classBuf.ToString();
                if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
                {
                    return true;
                }
            }

            if (!Win32.GetWindowRect(hwnd, out Win32.RECT rawRect))
            {
                return true;
            }

            Win32.RECT extRect;
            int dwmHr = Win32.DwmGetWindowAttribute(
                hwnd,
                Win32.DWMWA_EXTENDED_FRAME_BOUNDS,
                out extRect,
                Marshal.SizeOf<Win32.RECT>());
            if (dwmHr != 0)
            {
                extRect = rawRect;
            }

            if (extRect.Width < 40 || extRect.Height < 40)
            {
                return true;
            }

            int left = Math.Max(extRect.Left, monBounds.Left);
            int top = Math.Max(extRect.Top, monBounds.Top);
            int right = Math.Min(extRect.Right, monBounds.Right);
            int bottom = Math.Min(extRect.Bottom, monBounds.Bottom);
            int clippedW = right - left;
            int clippedH = bottom - top;
            if (clippedW < 24 || clippedH < 24)
            {
                return true;
            }

            var fullDip = new Rect(
                (extRect.Left - monBounds.Left) / monitor.ScaleX,
                (extRect.Top - monBounds.Top) / monitor.ScaleY,
                extRect.Width / monitor.ScaleX,
                extRect.Height / monitor.ScaleY);

            var visibleDip = new Rect(
                (left - monBounds.Left) / monitor.ScaleX,
                (top - monBounds.Top) / monitor.ScaleY,
                clippedW / monitor.ScaleX,
                clippedH / monitor.ScaleY);

            results.Add(new WindowCandidate(hwnd, fullDip, visibleDip, rawRect, extRect));
            return true;
        }, IntPtr.Zero);

        return results;
    }

    /// <summary>
    /// 使用 PrintWindow(PW_RENDERFULLCONTENT) 穿透前方遮挡窗口，独立抓取目标应用窗口并精确裁去阴影边。
    /// 若窗口不可捕获则返回 null，调用方回退至屏幕定格底图。
    /// </summary>
    public static BitmapSource? CaptureWindow(WindowCandidate candidate)
    {
        if (!Win32.IsWindow(candidate.Hwnd) || !Win32.IsWindowVisible(candidate.Hwnd) || Win32.IsIconic(candidate.Hwnd))
        {
            return null;
        }

        int rawW = candidate.WindowRectPhys.Width;
        int rawH = candidate.WindowRectPhys.Height;
        int extW = candidate.ExtendedBoundsPhys.Width;
        int extH = candidate.ExtendedBoundsPhys.Height;
        if (rawW <= 0 || rawH <= 0 || extW <= 0 || extH <= 0)
        {
            return null;
        }

        IntPtr screenDc = Win32.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return null;

        IntPtr rawDc = IntPtr.Zero;
        IntPtr rawBmp = IntPtr.Zero;
        IntPtr rawOld = IntPtr.Zero;

        IntPtr cropDc = IntPtr.Zero;
        IntPtr cropBmp = IntPtr.Zero;
        IntPtr cropOld = IntPtr.Zero;

        try
        {
            rawDc = Win32.CreateCompatibleDC(screenDc);
            rawBmp = Win32.CreateCompatibleBitmap(screenDc, rawW, rawH);
            if (rawDc == IntPtr.Zero || rawBmp == IntPtr.Zero) return null;
            rawOld = Win32.SelectObject(rawDc, rawBmp);

            bool ok = Win32.PrintWindow(candidate.Hwnd, rawDc, Win32.PW_RENDERFULLCONTENT);
            if (!ok)
            {
                return null;
            }

            int srcX = Math.Clamp(candidate.ExtendedBoundsPhys.Left - candidate.WindowRectPhys.Left, 0, Math.Max(0, rawW - 1));
            int srcY = Math.Clamp(candidate.ExtendedBoundsPhys.Top - candidate.WindowRectPhys.Top, 0, Math.Max(0, rawH - 1));
            int copyW = Math.Clamp(extW, 1, rawW - srcX);
            int copyH = Math.Clamp(extH, 1, rawH - srcY);

            IntPtr finalBmp;
            if (srcX == 0 && srcY == 0 && copyW == rawW && copyH == rawH)
            {
                finalBmp = rawBmp;
            }
            else
            {
                cropDc = Win32.CreateCompatibleDC(screenDc);
                cropBmp = Win32.CreateCompatibleBitmap(screenDc, copyW, copyH);
                if (cropDc == IntPtr.Zero || cropBmp == IntPtr.Zero) return null;
                cropOld = Win32.SelectObject(cropDc, cropBmp);
                Win32.BitBlt(cropDc, 0, 0, copyW, copyH, rawDc, srcX, srcY, Win32.SRCCOPY);
                finalBmp = cropBmp;
            }

            BitmapSource source = Imaging.CreateBitmapSourceFromHBitmap(
                finalBmp,
                IntPtr.Zero,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (cropOld != IntPtr.Zero && cropDc != IntPtr.Zero) Win32.SelectObject(cropDc, cropOld);
            if (cropBmp != IntPtr.Zero) Win32.DeleteObject(cropBmp);
            if (cropDc != IntPtr.Zero) Win32.DeleteDC(cropDc);

            if (rawOld != IntPtr.Zero && rawDc != IntPtr.Zero) Win32.SelectObject(rawDc, rawOld);
            if (rawBmp != IntPtr.Zero) Win32.DeleteObject(rawBmp);
            if (rawDc != IntPtr.Zero) Win32.DeleteDC(rawDc);

            Win32.ReleaseDC(IntPtr.Zero, screenDc);
        }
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
