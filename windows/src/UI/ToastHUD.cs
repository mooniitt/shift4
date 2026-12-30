using System;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using Shift4.Native;
using Shift4.Services;

namespace Shift4.UI;

/// <summary>
/// 轻量无焦点鼠标穿透 Toast HUD，与 macOS 端样式与动效一致。
/// </summary>
internal sealed class ToastHUD
{
    public static ToastHUD Shared { get; } = new();

    private Window? _currentWindow;
    private DispatcherTimer? _dismissTimer;

    private ToastHUD() { }

    public void Show(
        string message,
        MonitorDisplayInfo? monitor = null,
        Win32.RECT? anchorPhysicalRect = null,
        bool playSound = true)
    {
        _dismissTimer?.Stop();
        _dismissTimer = null;

        if (_currentWindow != null)
        {
            try { _currentWindow.Close(); } catch { }
            _currentWindow = null;
        }

        if (playSound)
        {
            try { SystemSounds.Asterisk.Play(); } catch { }
        }

        MonitorDisplayInfo targetMonitor = monitor ?? ScreenCaptureService.GetMonitorAtCursor();

        var label = new TextBlock
        {
            Text = message,
            FontFamily = new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI"),
            FontSize = 13,
            FontWeight = FontWeights.Medium,
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center
        };
        label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

        double hudWidth = Math.Max(176, Math.Ceiling(label.DesiredSize.Width) + 58);
        const double hudHeight = 42;
        const double shadowMargin = 14;

        var checkIcon = CreateCheckmarkIcon();

        var stack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        stack.Children.Add(checkIcon);
        stack.Children.Add(label);

        var card = new Border
        {
            Width = hudWidth,
            Height = hudHeight,
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(Color.FromArgb(228, 28, 28, 32)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(52, 255, 255, 255)),
            BorderThickness = new Thickness(0.75),
            Child = stack,
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 14,
                ShadowDepth = 3,
                Direction = 270,
                Opacity = 0.38
            }
        };

        var rootGrid = new Grid
        {
            Background = Brushes.Transparent,
            Margin = new Thickness(shadowMargin)
        };
        rootGrid.Children.Add(card);

        double totalDipW = hudWidth + shadowMargin * 2;
        double totalDipH = hudHeight + shadowMargin * 2;

        int physW = (int)Math.Round(totalDipW * targetMonitor.ScaleX);
        int physH = (int)Math.Round(totalDipH * targetMonitor.ScaleY);
        int cardPhysW = (int)Math.Round(hudWidth * targetMonitor.ScaleX);
        int cardPhysH = (int)Math.Round(hudHeight * targetMonitor.ScaleY);
        int marginPhys = (int)Math.Round(12 * targetMonitor.ScaleX);
        int shadowPhys = (int)Math.Round(shadowMargin * targetMonitor.ScaleX);

        Win32.RECT work = targetMonitor.WorkBounds;
        int cardX;
        int cardY;

        if (anchorPhysicalRect.HasValue)
        {
            Win32.RECT a = anchorPhysicalRect.Value;
            cardX = a.Left + (a.Width - cardPhysW) / 2;
            cardY = a.Top + (a.Height - cardPhysH) / 2;
            cardX = Math.Clamp(cardX, work.Left + marginPhys, Math.Max(work.Left + marginPhys, work.Right - cardPhysW - marginPhys));
            cardY = Math.Clamp(cardY, work.Top + marginPhys, Math.Max(work.Top + marginPhys, work.Bottom - cardPhysH - marginPhys));
        }
        else
        {
            cardX = work.Left + (work.Width - cardPhysW) / 2;
            cardY = work.Bottom - cardPhysH - (int)Math.Round(96 * targetMonitor.ScaleY);
        }

        int winX = cardX - shadowPhys;
        int winY = cardY - shadowPhys;

        var window = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            Topmost = true,
            ShowInTaskbar = false,
            ShowActivated = false,
            ResizeMode = ResizeMode.NoResize,
            IsHitTestVisible = false,
            Opacity = 0,
            Width = totalDipW,
            Height = totalDipH,
            Content = rootGrid
        };

        window.SourceInitialized += (_, _) =>
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            Win32.ApplyOverlayWindowStyles(hwnd, clickThrough: true, noActivate: true);
            Win32.ExcludeWindowFromCapture(hwnd);
            Win32.SetWindowPos(
                hwnd,
                Win32.HWND_TOPMOST,
                winX,
                winY,
                physW,
                physH,
                Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
        };

        _currentWindow = window;
        window.Show();

        var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150));
        window.BeginAnimation(UIElement.OpacityProperty, fadeIn);

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1400) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(250));
            fadeOut.Completed += (_, _) =>
            {
                try { window.Close(); } catch { }
                if (ReferenceEquals(_currentWindow, window))
                {
                    _currentWindow = null;
                }
            };
            window.BeginAnimation(UIElement.OpacityProperty, fadeOut);
        };
        _dismissTimer = timer;
        timer.Start();
    }

    private static UIElement CreateCheckmarkIcon()
    {
        var grid = new Grid
        {
            Width = 16,
            Height = 16,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center
        };

        grid.Children.Add(new Ellipse
        {
            Width = 16,
            Height = 16,
            Fill = new SolidColorBrush(Color.FromRgb(0x30, 0xD1, 0x58))
        });

        var checkGeo = new StreamGeometry();
        using (StreamGeometryContext ctx = checkGeo.Open())
        {
            ctx.BeginFigure(new Point(4.4, 8.2), false, false);
            ctx.LineTo(new Point(6.9, 10.7), true, false);
            ctx.LineTo(new Point(11.6, 5.5), true, false);
        }
        checkGeo.Freeze();

        grid.Children.Add(new Path
        {
            Data = checkGeo,
            Stroke = Brushes.White,
            StrokeThickness = 1.9,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        });

        return grid;
    }
}
