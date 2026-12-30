using System;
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
/// 录制期悬浮覆盖层控制器（与 macOS 端 1:1 对齐）：
/// 1. 选区外扩穿透红/绿虚线框（鼠标完全穿透 + WDA_EXCLUDEFROMCAPTURE 排除录屏）
/// 2. 选区上方悬浮控制条（倒计时态：准备 N + 取消；录制态：闪烁红点 + mm:ss + 停止 + ✕取消）
/// 3. 选区中央 104×104 圆形倒计时徽章（鼠标穿透）
/// 4. 全局鼠标钩子：移出选区边框变绿，录制中点击框外即停
/// </summary>
internal sealed class RecordingOverlayController
{
    private const double CountdownBarWidth = 158;
    private const double RecordingBarWidth = 188;
    private const double BarHeight = 36;
    private const double BorderLineWidth = 2.0;
    private const double ControlShadowMargin = 10;

    private static readonly Color InsideRedColor = Color.FromArgb(235, 0xFF, 0x3B, 0x30);
    private static readonly Color OutsideGreenColor = Color.FromArgb(235, 0x30, 0xD1, 0x58);
    private static readonly Color CountdownOrangeColor = Color.FromRgb(0xFF, 0x9F, 0x0A);
    private static readonly Color RecordingRedColor = Color.FromRgb(0xFF, 0x3B, 0x30);

    private readonly Win32.RECT _recordingPhysRect;
    private readonly MonitorDisplayInfo _monitor;
    private readonly Action _onStop;
    private readonly Action _onCancel;

    private readonly Window _borderWindow;
    private readonly Rectangle _borderRectShape;

    private readonly Window _controlWindow;
    private readonly Border _controlCard;
    private readonly Ellipse _dotEllipse;
    private readonly TextBlock _timerLabel;
    private readonly PillActionButton _cancelButton;
    private readonly PillActionButton _stopButton;
    private readonly CircleCloseButton _recordingCancelButton;
    private Win32.RECT _controlPhysBounds;

    private readonly Window _countdownWindow;
    private readonly TextBlock _countdownNumberLabel;
    private readonly ScaleTransform _countdownScale;

    private readonly GlobalMouseHook _mouseHook;
    private DispatcherTimer? _countdownTimer;
    private DispatcherTimer? _recordingTimer;

    private int _remainingSeconds;
    private DateTime _recordingStartTime;
    private bool _blinkState = true;
    private bool _isRecordingActive;
    private bool _isOutsideBorder;
    private bool _isClosed;

    public RecordingOverlayController(
        Win32.RECT recordingPhysRect,
        MonitorDisplayInfo monitor,
        Action onStop,
        Action onCancel)
    {
        _recordingPhysRect = recordingPhysRect;
        _monitor = monitor;
        _onStop = onStop;
        _onCancel = onCancel;

        // 1. 选区外扩 3 DIP 穿透虚线框
        int expandPhys = (int)Math.Round((BorderLineWidth + 1.0) * monitor.ScaleX);
        Win32.RECT borderPhys = recordingPhysRect.Inflate(expandPhys, expandPhys);
        double borderDipW = borderPhys.Width / monitor.ScaleX;
        double borderDipH = borderPhys.Height / monitor.ScaleY;

        _borderRectShape = new Rectangle
        {
            Stroke = new SolidColorBrush(InsideRedColor),
            StrokeThickness = BorderLineWidth,
            // 线宽 2.0 对应 [6, 4] 虚线视觉
            StrokeDashArray = new DoubleCollection { 3.0, 2.0 },
            StrokeDashCap = PenLineCap.Round,
            Margin = new Thickness(BorderLineWidth / 2.0)
        };

        _borderWindow = CreateOverlayWindow(borderDipW, borderDipH, _borderRectShape, borderPhys, clickThrough: true);

        // 2. 悬浮控制条窗口
        _dotEllipse = new Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = new SolidColorBrush(RecordingRedColor),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };

        _timerLabel = new TextBlock
        {
            Text = "00:00",
            FontFamily = new FontFamily("Consolas, Segoe UI Variable Text, Segoe UI"),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };

        _cancelButton = new PillActionButton(PillButtonStyle.Cancel, "取消", () => _onCancel())
        {
            Visibility = Visibility.Collapsed
        };

        _stopButton = new PillActionButton(PillButtonStyle.Stop, "停止", () => _onStop())
        {
            Visibility = Visibility.Collapsed
        };

        _recordingCancelButton = new CircleCloseButton(24, () => _onCancel())
        {
            Margin = new Thickness(6, 0, 0, 0),
            Visibility = Visibility.Collapsed
        };

        var controlStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        controlStack.Children.Add(_dotEllipse);
        controlStack.Children.Add(_timerLabel);
        controlStack.Children.Add(_cancelButton);
        controlStack.Children.Add(_stopButton);
        controlStack.Children.Add(_recordingCancelButton);

        _controlCard = new Border
        {
            Width = CountdownBarWidth,
            Height = BarHeight,
            CornerRadius = new CornerRadius(BarHeight / 2.0),
            Background = new SolidColorBrush(Color.FromArgb(214, 24, 24, 29)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(56, 255, 255, 255)),
            BorderThickness = new Thickness(0.75),
            Child = controlStack,
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 12,
                ShadowDepth = 3,
                Direction = 270,
                Opacity = 0.36
            }
        };

        var controlRoot = new Grid
        {
            Background = Brushes.Transparent,
            Margin = new Thickness(ControlShadowMargin)
        };
        controlRoot.Children.Add(_controlCard);

        (Win32.RECT controlWinPhys, Win32.RECT controlCardPhys) = ComputeControlBounds(CountdownBarWidth);
        _controlPhysBounds = controlCardPhys;
        _controlWindow = CreateOverlayWindow(
            CountdownBarWidth + ControlShadowMargin * 2,
            BarHeight + ControlShadowMargin * 2,
            controlRoot,
            controlWinPhys,
            clickThrough: false);

        // 3. 选区中央 104×104 圆形倒计时浮窗
        const double badgeSide = 104;
        const double badgeShadow = 12;
        _countdownScale = new ScaleTransform(1.0, 1.0);
        _countdownNumberLabel = new TextBlock
        {
            Text = "3",
            FontFamily = new FontFamily("Segoe UI Variable Display, Consolas, Segoe UI"),
            FontSize = 54,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = _countdownScale
        };

        var countdownCard = new Border
        {
            Width = badgeSide,
            Height = badgeSide,
            CornerRadius = new CornerRadius(badgeSide / 2.0),
            Background = new SolidColorBrush(Color.FromArgb(204, 24, 24, 29)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(61, 255, 255, 255)),
            BorderThickness = new Thickness(0.75),
            Child = _countdownNumberLabel,
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 14,
                ShadowDepth = 3,
                Direction = 270,
                Opacity = 0.38
            }
        };

        var countdownRoot = new Grid
        {
            Background = Brushes.Transparent,
            Margin = new Thickness(badgeShadow)
        };
        countdownRoot.Children.Add(countdownCard);

        Win32.RECT countdownPhys = ComputeCountdownBounds(badgeSide, badgeShadow);
        _countdownWindow = CreateOverlayWindow(
            badgeSide + badgeShadow * 2,
            badgeSide + badgeShadow * 2,
            countdownRoot,
            countdownPhys,
            clickThrough: true);

        // 4. 全局鼠标钩子
        _mouseHook = new GlobalMouseHook();
        _mouseHook.MouseMoved += OnGlobalMouseMoved;
        _mouseHook.LeftButtonDown += OnGlobalLeftButtonDown;
    }

    public void StartCountdown(int seconds, Action onFinish)
    {
        if (_isClosed) return;
        StopTimers();
        _isRecordingActive = false;
        _remainingSeconds = Math.Max(1, seconds);

        _dotEllipse.Opacity = 1.0;
        _dotEllipse.Fill = new SolidColorBrush(CountdownOrangeColor);
        _timerLabel.Text = $"准备 {_remainingSeconds}";
        _cancelButton.Visibility = Visibility.Visible;
        _stopButton.Visibility = Visibility.Collapsed;
        _recordingCancelButton.Visibility = Visibility.Collapsed;
        UpdateControlBarWidth(CountdownBarWidth);

        _countdownNumberLabel.Text = _remainingSeconds.ToString();
        _countdownWindow.Opacity = 0;

        _borderWindow.Show();
        _controlWindow.Show();
        _countdownWindow.Show();

        var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160));
        _countdownWindow.BeginAnimation(UIElement.OpacityProperty, fadeIn);

        StartMouseMonitoring();

        _countdownTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _countdownTimer.Tick += (_, _) =>
        {
            if (_isClosed) return;
            _remainingSeconds--;
            if (_remainingSeconds > 0)
            {
                _timerLabel.Text = $"准备 {_remainingSeconds}";
                AnimateCountdownNumber(_remainingSeconds);
            }
            else
            {
                _countdownTimer?.Stop();
                _countdownTimer = null;
                _countdownWindow.Hide();
                onFinish();
            }
        };
        _countdownTimer.Start();
    }

    public void BeginRecording()
    {
        if (_isClosed) return;
        StopTimers();
        _countdownWindow.Hide();

        _isRecordingActive = true;
        _recordingStartTime = DateTime.UtcNow;
        _blinkState = true;

        _dotEllipse.Opacity = 1.0;
        _dotEllipse.Fill = new SolidColorBrush(RecordingRedColor);
        _timerLabel.Text = "00:00";
        _cancelButton.Visibility = Visibility.Collapsed;
        _stopButton.Visibility = Visibility.Visible;
        _stopButton.SetTitle("停止", enabled: true);
        _recordingCancelButton.Visibility = Visibility.Visible;
        _recordingCancelButton.SetEnabled(true);
        UpdateControlBarWidth(RecordingBarWidth);

        if (!_borderWindow.IsVisible) _borderWindow.Show();
        if (!_controlWindow.IsVisible) _controlWindow.Show();
        StartMouseMonitoring();

        _recordingTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _recordingTimer.Tick += (_, _) => TickRecordingTimer();
        _recordingTimer.Start();
    }

    public void SetFinalizing()
    {
        _isRecordingActive = false;
        StopTimers();
        _stopButton.SetTitle("保存中", enabled: false);
        _recordingCancelButton.SetEnabled(false);
    }

    public void Close()
    {
        if (_isClosed) return;
        _isClosed = true;
        _isRecordingActive = false;
        StopTimers();
        _mouseHook.Dispose();

        SafeCloseWindow(_countdownWindow);
        SafeCloseWindow(_borderWindow);
        SafeCloseWindow(_controlWindow);
    }

    private void AnimateCountdownNumber(int number)
    {
        _countdownNumberLabel.Text = number.ToString();
        var scaleAnim = new DoubleAnimation(1.22, 1.0, TimeSpan.FromMilliseconds(260))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var fadeAnim = new DoubleAnimation(0.35, 1.0, TimeSpan.FromMilliseconds(220));
        _countdownScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnim);
        _countdownScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnim);
        _countdownNumberLabel.BeginAnimation(UIElement.OpacityProperty, fadeAnim);
    }

    private void TickRecordingTimer()
    {
        if (_isClosed) return;
        TimeSpan elapsed = DateTime.UtcNow - _recordingStartTime;
        int totalSec = Math.Max(0, (int)elapsed.TotalSeconds);
        _timerLabel.Text = $"{totalSec / 60:00}:{totalSec % 60:00}";

        _blinkState = !_blinkState;
        var anim = new DoubleAnimation(_blinkState ? 1.0 : 0.30, TimeSpan.FromMilliseconds(240));
        _dotEllipse.BeginAnimation(UIElement.OpacityProperty, anim);
    }

    private void UpdateControlBarWidth(double cardDipWidth)
    {
        _controlCard.Width = cardDipWidth;
        double totalDipW = cardDipWidth + ControlShadowMargin * 2;
        double totalDipH = BarHeight + ControlShadowMargin * 2;
        _controlWindow.Width = totalDipW;
        _controlWindow.Height = totalDipH;

        (Win32.RECT winPhys, Win32.RECT cardPhys) = ComputeControlBounds(cardDipWidth);
        _controlPhysBounds = cardPhys;

        IntPtr hwnd = new WindowInteropHelper(_controlWindow).Handle;
        if (hwnd != IntPtr.Zero)
        {
            Win32.SetWindowPos(
                hwnd,
                Win32.HWND_TOPMOST,
                winPhys.Left,
                winPhys.Top,
                winPhys.Width,
                winPhys.Height,
                Win32.SWP_NOACTIVATE);
        }
    }

    private void StartMouseMonitoring()
    {
        if (Win32.GetCursorPos(out Win32.POINT pt))
        {
            UpdateBorderColor(IsPointInOutsideSaveArea(pt.X, pt.Y));
        }
        _mouseHook.Start();
    }

    private void OnGlobalMouseMoved(int physX, int physY)
    {
        if (_isClosed) return;
        bool isOutside = IsPointInOutsideSaveArea(physX, physY);
        if (isOutside == _isOutsideBorder) return;

        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (!_isClosed) UpdateBorderColor(isOutside);
        });
    }

    private void OnGlobalLeftButtonDown(int physX, int physY)
    {
        if (_isClosed || !_isRecordingActive) return;
        if (!IsPointInOutsideSaveArea(physX, physY)) return;

        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (!_isClosed && _isRecordingActive)
            {
                _onStop();
            }
        });
    }

    private bool IsPointInOutsideSaveArea(int physX, int physY)
    {
        if (_recordingPhysRect.Contains(physX, physY)) return false;
        if (_controlPhysBounds.Contains(physX, physY)) return false;
        return true;
    }

    private void UpdateBorderColor(bool isOutside)
    {
        _isOutsideBorder = isOutside;
        _borderRectShape.Stroke = new SolidColorBrush(isOutside ? OutsideGreenColor : InsideRedColor);
    }

    private (Win32.RECT WindowPhys, Win32.RECT CardPhys) ComputeControlBounds(double cardDipWidth)
    {
        int cardW = (int)Math.Round(cardDipWidth * _monitor.ScaleX);
        int cardH = (int)Math.Round(BarHeight * _monitor.ScaleY);
        int shadowX = (int)Math.Round(ControlShadowMargin * _monitor.ScaleX);
        int shadowY = (int)Math.Round(ControlShadowMargin * _monitor.ScaleY);
        int margin = (int)Math.Round(10 * _monitor.ScaleY);
        int edgePadX = (int)Math.Round(8 * _monitor.ScaleX);
        int edgePadY = (int)Math.Round(4 * _monitor.ScaleY);

        Win32.RECT work = _monitor.WorkBounds;
        int cardX = _recordingPhysRect.Left + (_recordingPhysRect.Width - cardW) / 2;
        cardX = Math.Clamp(cardX, work.Left + edgePadX, Math.Max(work.Left + edgePadX, work.Right - cardW - edgePadX));

        // 优先放在选区正上方，不够则放下方，再不够则贴工作区顶部内侧
        int cardY = _recordingPhysRect.Top - cardH - margin;
        if (cardY < work.Top + edgePadY)
        {
            int belowY = _recordingPhysRect.Bottom + margin;
            if (belowY + cardH <= work.Bottom - edgePadY)
            {
                cardY = belowY;
            }
            else
            {
                cardY = work.Top + (int)Math.Round(12 * _monitor.ScaleY);
            }
        }

        var cardRect = new Win32.RECT { Left = cardX, Top = cardY, Right = cardX + cardW, Bottom = cardY + cardH };
        var winRect = new Win32.RECT
        {
            Left = cardX - shadowX,
            Top = cardY - shadowY,
            Right = cardX + cardW + shadowX,
            Bottom = cardY + cardH + shadowY
        };
        return (winRect, cardRect);
    }

    private Win32.RECT ComputeCountdownBounds(double badgeDipSide, double shadowDip)
    {
        int cardSide = (int)Math.Round(badgeDipSide * _monitor.ScaleX);
        int shadow = (int)Math.Round(shadowDip * _monitor.ScaleX);
        int margin = (int)Math.Round(12 * _monitor.ScaleX);
        Win32.RECT work = _monitor.WorkBounds;

        int cardX = _recordingPhysRect.Left + (_recordingPhysRect.Width - cardSide) / 2;
        int cardY = _recordingPhysRect.Top + (_recordingPhysRect.Height - cardSide) / 2;
        cardX = Math.Clamp(cardX, work.Left + margin, Math.Max(work.Left + margin, work.Right - cardSide - margin));
        cardY = Math.Clamp(cardY, work.Top + margin, Math.Max(work.Top + margin, work.Bottom - cardSide - margin));

        return new Win32.RECT
        {
            Left = cardX - shadow,
            Top = cardY - shadow,
            Right = cardX + cardSide + shadow,
            Bottom = cardY + cardSide + shadow
        };
    }

    private static Window CreateOverlayWindow(
        double dipWidth,
        double dipHeight,
        UIElement content,
        Win32.RECT physicalBounds,
        bool clickThrough)
    {
        var window = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            Topmost = true,
            ShowInTaskbar = false,
            ShowActivated = false,
            ResizeMode = ResizeMode.NoResize,
            IsHitTestVisible = !clickThrough,
            Width = dipWidth,
            Height = dipHeight,
            Content = content
        };

        window.SourceInitialized += (_, _) =>
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            Win32.ApplyOverlayWindowStyles(hwnd, clickThrough: clickThrough, noActivate: true);
            Win32.ExcludeWindowFromCapture(hwnd);
            Win32.SetWindowPos(
                hwnd,
                Win32.HWND_TOPMOST,
                physicalBounds.Left,
                physicalBounds.Top,
                physicalBounds.Width,
                physicalBounds.Height,
                Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
        };

        return window;
    }

    private void StopTimers()
    {
        _countdownTimer?.Stop();
        _countdownTimer = null;
        _recordingTimer?.Stop();
        _recordingTimer = null;
    }

    private static void SafeCloseWindow(Window window)
    {
        try { window.Close(); } catch { }
    }
}
