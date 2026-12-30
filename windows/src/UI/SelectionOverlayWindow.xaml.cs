using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Shift4.Geometry;
using Shift4.Native;
using Shift4.Services;

namespace Shift4.UI;

internal sealed partial class SelectionOverlayWindow : Window
{
    private enum OverlayMode
    {
        Selecting,
        Annotating
    }

    private enum Corner
    {
        TopLeft,
        TopRight,
        BottomLeft,
        BottomRight
    }

    private enum DragKind
    {
        None,
        Moving,
        Resizing
    }

    private enum BorderVisualState
    {
        Normal,
        WindowHover,
        DragHover,
        OutsideReady
    }

    private static readonly Color OutsideReadyGreen = Color.FromArgb(245, 0x30, 0xD1, 0x58);
    private static readonly Color WindowHoverBlue = Color.FromArgb(245, 0x0A, 0x84, 0xFF);
    private static readonly Color NormalInnerWhite = Color.FromArgb(242, 255, 255, 255);
    private static readonly Color NormalOuterBlack = Color.FromArgb(107, 0, 0, 0);
    private static readonly Color WindowHoverOuterBlack = Color.FromArgb(97, 0, 0, 0);
    private static readonly Color HoverOuterBlack = Color.FromArgb(143, 0, 0, 0);
    private static readonly Color OutsideOuterBlack = Color.FromArgb(115, 0, 0, 0);

    private readonly MonitorDisplayInfo _monitor;
    private readonly BitmapSource _capturedImage;
    private readonly IReadOnlyList<WindowCandidate> _windowCandidates;
    private readonly Action<BitmapSource, Win32.RECT> _onComplete;
    private readonly Action<Win32.RECT, WindowRecordingTarget?> _onStartRecording;
    private readonly Action _onCancel;

    private readonly Dictionary<Corner, Path> _cornerHandles;
    private readonly PillActionButton _recordButton;

    private OverlayMode _mode = OverlayMode.Selecting;
    private Rect _selectionRect = Rect.Empty;

    // 框选与窗口自动吸附状态
    private Point? _selectStart;
    private Point? _selectCurrent;
    private bool _isDraggingSelection;
    private bool _hasPassedDragThreshold;
    private WindowCandidate? _hoveredWindow;
    private WindowCandidate? _pressedWindow;

    // 单窗口穿透遮挡状态
    private WindowCandidate? _lockedWindow;
    private BitmapSource? _isolatedWindowImage;

    // 选区平移 / 四角缩放状态
    private DragKind _dragKind = DragKind.None;
    private Point _moveStartPoint;
    private Rect _moveOriginRect;
    private Corner _resizeCorner;
    private Point _resizeAnchor;
    private BorderVisualState _borderState = BorderVisualState.Normal;
    private Corner? _hoveredCorner;

    // 箭头标注状态
    private readonly List<ArrowAnnotation> _arrows = new();
    private readonly List<Path> _arrowPaths = new();
    private Path? _activeArrowPath;
    private Point? _activeArrowStart;
    private Point? _activeArrowEnd;

    private bool _isClosingOrFinished;

    internal SelectionOverlayWindow(
        MonitorDisplayInfo monitor,
        BitmapSource capturedImage,
        IReadOnlyList<WindowCandidate> windowCandidates,
        Action<BitmapSource, Win32.RECT> onComplete,
        Action<Win32.RECT, WindowRecordingTarget?> onStartRecording,
        Action onCancel)
    {
        InitializeComponent();

        _monitor = monitor;
        _capturedImage = capturedImage;
        _windowCandidates = windowCandidates;
        _onComplete = onComplete;
        _onStartRecording = onStartRecording;
        _onCancel = onCancel;

        Width = monitor.DipWidth;
        Height = monitor.DipHeight;
        BackgroundImage.Source = capturedImage;

        var handleShadow = new DropShadowEffect
        {
            Color = Colors.Black,
            BlurRadius = 5,
            ShadowDepth = 0,
            Opacity = 0.50
        };
        handleShadow.Freeze();

        _cornerHandles = new Dictionary<Corner, Path>
        {
            [Corner.TopLeft] = TopLeftHandle,
            [Corner.TopRight] = TopRightHandle,
            [Corner.BottomLeft] = BottomLeftHandle,
            [Corner.BottomRight] = BottomRightHandle
        };
        foreach (Path handle in _cornerHandles.Values)
        {
            handle.Effect = handleShadow;
        }

        _recordButton = new PillActionButton(PillButtonStyle.Record, "录屏", OnRecordButtonClicked)
        {
            Visibility = Visibility.Collapsed
        };
        ControlsCanvas.Children.Add(_recordButton);

        ApplyBorderStyle(BorderVisualState.Normal);

        SourceInitialized += OnSourceInitialized;
        Loaded += (_, _) =>
        {
            UpdateOverlay(null, showBadge: false, showHandles: false);
            Cursor = Cursors.Cross;
            Focus();
            Keyboard.Focus(this);
            RefreshInitialHover();
        };

        RootGrid.MouseMove += OnRootMouseMove;
        RootGrid.MouseLeftButtonDown += OnRootMouseLeftButtonDown;
        RootGrid.MouseLeftButtonUp += OnRootMouseLeftButtonUp;
        RootGrid.MouseRightButtonDown += (_, e) =>
        {
            e.Handled = true;
            TriggerCancel();
        };
        PreviewKeyDown += OnOverlayKeyDown;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        Win32.ApplyOverlayWindowStyles(hwnd, clickThrough: false, noActivate: false);
        Win32.SetWindowPos(
            hwnd,
            Win32.HWND_TOPMOST,
            _monitor.MonitorBounds.Left,
            _monitor.MonitorBounds.Top,
            _monitor.MonitorBounds.Width,
            _monitor.MonitorBounds.Height,
            Win32.SWP_SHOWWINDOW);
        Win32.SetForegroundWindow(hwnd);
    }

    private Rect BoundsRect => new(0, 0, ActualWidth > 0 ? ActualWidth : _monitor.DipWidth, ActualHeight > 0 ? ActualHeight : _monitor.DipHeight);

    private Rect? CurrentDraggingSelectionRect
    {
        get
        {
            if (!_selectStart.HasValue || !_selectCurrent.HasValue) return null;
            double x = Math.Min(_selectStart.Value.X, _selectCurrent.Value.X);
            double y = Math.Min(_selectStart.Value.Y, _selectCurrent.Value.Y);
            double w = Math.Abs(_selectCurrent.Value.X - _selectStart.Value.X);
            double h = Math.Abs(_selectCurrent.Value.Y - _selectStart.Value.Y);
            Rect r = new(x, y, w, h);
            r.Intersect(BoundsRect);
            return r.IsEmpty ? null : r;
        }
    }

    private Rect RecordButtonRect =>
        _recordButton.Visibility == Visibility.Visible
            ? new Rect(Canvas.GetLeft(_recordButton), Canvas.GetTop(_recordButton), _recordButton.Width, _recordButton.Height)
            : Rect.Empty;

    private void OnRecordButtonClicked()
    {
        if (_isClosingOrFinished || _mode != OverlayMode.Annotating) return;
        _isClosingOrFinished = true;
        Win32.RECT physRect = _monitor.DipRectToPhysicalScreenRect(_selectionRect);

        WindowRecordingTarget? target = null;
        if (_lockedWindow.HasValue && IsRectWithinWindow(_selectionRect, _lockedWindow.Value))
        {
            WindowCandidate locked = _lockedWindow.Value;
            int offsetX = physRect.Left - locked.ExtendedBoundsPhys.Left;
            int offsetY = physRect.Top - locked.ExtendedBoundsPhys.Top;
            target = new WindowRecordingTarget(locked.Hwnd, offsetX, offsetY);
        }

        _onStartRecording(physRect, target);
    }

    private void TriggerCancel()
    {
        if (_isClosingOrFinished) return;
        _isClosingOrFinished = true;
        _onCancel();
    }

    private void PositionRecordButton(Rect rect)
    {
        const double margin = 10;
        Rect bounds = BoundsRect;
        double btnW = _recordButton.Width;
        double btnH = _recordButton.Height;

        double x = rect.Left + (rect.Width - btnW) / 2.0;
        x = Math.Clamp(x, bounds.Left + 8, Math.Max(bounds.Left + 8, bounds.Right - btnW - 8));

        // 优先置于选区正上方；选区紧贴屏幕顶部时放置于选区内部上方居中
        double y = rect.Top - btnH - margin;
        if (y < bounds.Top + 8)
        {
            y = Math.Min(rect.Top + margin, Math.Max(bounds.Top + 8, bounds.Bottom - btnH - 8));
        }

        Canvas.SetLeft(_recordButton, x);
        Canvas.SetTop(_recordButton, y);
        _recordButton.Visibility = Visibility.Visible;
    }

    private void UpdateOverlay(Rect? rect, bool showBadge, bool showHandles)
    {
        Rect bounds = BoundsRect;

        var dimGeo = new GeometryGroup { FillRule = FillRule.EvenOdd };
        dimGeo.Children.Add(new RectangleGeometry(bounds));

        if (rect.HasValue && rect.Value.Width >= 1 && rect.Value.Height >= 1)
        {
            Rect r = rect.Value;
            dimGeo.Children.Add(new RectangleGeometry(r));

            Canvas.SetLeft(OuterBorderRect, r.Left);
            Canvas.SetTop(OuterBorderRect, r.Top);
            OuterBorderRect.Width = r.Width;
            OuterBorderRect.Height = r.Height;
            OuterBorderRect.Visibility = Visibility.Visible;

            Canvas.SetLeft(InnerBorderRect, r.Left);
            Canvas.SetTop(InnerBorderRect, r.Top);
            InnerBorderRect.Width = r.Width;
            InnerBorderRect.Height = r.Height;
            InnerBorderRect.Visibility = Visibility.Visible;

            double arm = Math.Min(14.0, Math.Min(r.Width, r.Height) * 0.35);
            double radius = Math.Min(5.0, arm * 0.45);
            foreach (var (corner, path) in _cornerHandles)
            {
                if (showHandles)
                {
                    Point pt = GetCornerPoint(corner, r);
                    Canvas.SetLeft(path, pt.X);
                    Canvas.SetTop(path, pt.Y);
                    path.Data = MakeCornerCurveGeometry(corner, arm, radius);
                    path.Visibility = Visibility.Visible;
                }
                else
                {
                    path.Visibility = Visibility.Collapsed;
                }
            }

            if (showBadge)
            {
                UpdateSizeBadge(r);
            }
            else
            {
                SizeBadge.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            OuterBorderRect.Visibility = Visibility.Collapsed;
            InnerBorderRect.Visibility = Visibility.Collapsed;
            foreach (Path path in _cornerHandles.Values)
            {
                path.Visibility = Visibility.Collapsed;
            }
            SizeBadge.Visibility = Visibility.Collapsed;
        }

        dimGeo.Freeze();
        DimOverlayPath.Data = dimGeo;
    }

    private void UpdateSizeBadge(Rect rect)
    {
        SizeLabel.Text = $"{(int)Math.Round(rect.Width)} × {(int)Math.Round(rect.Height)}";
        SizeBadge.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Size badgeSize = SizeBadge.DesiredSize;
        Rect bounds = BoundsRect;

        double x = rect.Left;
        double y = rect.Top - badgeSize.Height - 6;
        if (y < bounds.Top + 6)
        {
            y = Math.Min(rect.Top + 6, Math.Max(6, bounds.Bottom - badgeSize.Height - 6));
        }
        if (x + badgeSize.Width > bounds.Right - 6)
        {
            x = Math.Max(6, bounds.Right - badgeSize.Width - 6);
        }

        Canvas.SetLeft(SizeBadge, x);
        Canvas.SetTop(SizeBadge, y);
        SizeBadge.Visibility = Visibility.Visible;
    }

    private static Point GetCornerPoint(Corner corner, Rect r) => corner switch
    {
        Corner.TopLeft => new Point(r.Left, r.Top),
        Corner.TopRight => new Point(r.Right, r.Top),
        Corner.BottomLeft => new Point(r.Left, r.Bottom),
        Corner.BottomRight => new Point(r.Right, r.Bottom),
        _ => new Point(r.Left, r.Top)
    };

    private static Point GetCornerAnchor(Corner corner, Rect r) => corner switch
    {
        Corner.TopLeft => new Point(r.Right, r.Bottom),
        Corner.TopRight => new Point(r.Left, r.Bottom),
        Corner.BottomLeft => new Point(r.Right, r.Top),
        Corner.BottomRight => new Point(r.Left, r.Top),
        _ => new Point(r.Right, r.Bottom)
    };

    private static Rect ComputeResizedRect(Corner corner, Point pt, Point anchor, Rect bounds, double minSize = 24.0)
    {
        double x;
        double y;
        switch (corner)
        {
            case Corner.TopLeft:
                x = Math.Min(Math.Max(pt.X, bounds.Left), anchor.X - minSize);
                y = Math.Min(Math.Max(pt.Y, bounds.Top), anchor.Y - minSize);
                break;
            case Corner.TopRight:
                x = Math.Max(Math.Min(pt.X, bounds.Right), anchor.X + minSize);
                y = Math.Min(Math.Max(pt.Y, bounds.Top), anchor.Y - minSize);
                break;
            case Corner.BottomLeft:
                x = Math.Min(Math.Max(pt.X, bounds.Left), anchor.X - minSize);
                y = Math.Max(Math.Min(pt.Y, bounds.Bottom), anchor.Y + minSize);
                break;
            case Corner.BottomRight:
            default:
                x = Math.Max(Math.Min(pt.X, bounds.Right), anchor.X + minSize);
                y = Math.Max(Math.Min(pt.Y, bounds.Bottom), anchor.Y + minSize);
                break;
        }
        return new Rect(Math.Min(x, anchor.X), Math.Min(y, anchor.Y), Math.Abs(x - anchor.X), Math.Abs(y - anchor.Y));
    }

    private static StreamGeometry MakeCornerCurveGeometry(Corner corner, double arm, double radius)
    {
        double r = Math.Min(radius, arm * 0.48);
        var geo = new StreamGeometry();
        using (StreamGeometryContext ctx = geo.Open())
        {
            switch (corner)
            {
                case Corner.TopLeft:
                    ctx.BeginFigure(new Point(0, arm), false, false);
                    ctx.LineTo(new Point(0, r), true, true);
                    ctx.QuadraticBezierTo(new Point(0, 0), new Point(r, 0), true, true);
                    ctx.LineTo(new Point(arm, 0), true, true);
                    break;
                case Corner.TopRight:
                    ctx.BeginFigure(new Point(-arm, 0), false, false);
                    ctx.LineTo(new Point(-r, 0), true, true);
                    ctx.QuadraticBezierTo(new Point(0, 0), new Point(0, r), true, true);
                    ctx.LineTo(new Point(0, arm), true, true);
                    break;
                case Corner.BottomLeft:
                    ctx.BeginFigure(new Point(0, -arm), false, false);
                    ctx.LineTo(new Point(0, -r), true, true);
                    ctx.QuadraticBezierTo(new Point(0, 0), new Point(r, 0), true, true);
                    ctx.LineTo(new Point(arm, 0), true, true);
                    break;
                case Corner.BottomRight:
                    ctx.BeginFigure(new Point(-arm, 0), false, false);
                    ctx.LineTo(new Point(-r, 0), true, true);
                    ctx.QuadraticBezierTo(new Point(0, 0), new Point(0, -r), true, true);
                    ctx.LineTo(new Point(0, -arm), true, true);
                    break;
            }
        }
        geo.Freeze();
        return geo;
    }

    private static Cursor GetCornerCursor(Corner corner) => corner switch
    {
        Corner.TopLeft or Corner.BottomRight => Cursors.SizeNWSE,
        _ => Cursors.SizeNESW
    };

    private Corner? HitTestCorner(Point pt, Rect rect)
    {
        if (!RecordButtonRect.IsEmpty && RecordButtonRect.Contains(pt)) return null;

        const double hitRadius = 14.0;
        Corner? best = null;
        double bestDist = hitRadius;
        foreach (Corner corner in Enum.GetValues<Corner>())
        {
            Point c = GetCornerPoint(corner, rect);
            double dist = Math.Sqrt((pt.X - c.X) * (pt.X - c.X) + (pt.Y - c.Y) * (pt.Y - c.Y));
            if (dist <= bestDist)
            {
                bestDist = dist;
                best = corner;
            }
        }
        return best;
    }

    private bool IsPointOnBorder(Point pt, Rect rect)
    {
        if (!RecordButtonRect.IsEmpty && RecordButtonRect.Contains(pt)) return false;

        const double outerMargin = 8.0;
        double innerMargin = Math.Min(8.0, Math.Min(rect.Width * 0.25, rect.Height * 0.25));
        Rect outer = new(rect.Left - outerMargin, rect.Top - outerMargin, rect.Width + outerMargin * 2, rect.Height + outerMargin * 2);
        Rect inner = new(rect.Left + innerMargin, rect.Top + innerMargin, Math.Max(0, rect.Width - innerMargin * 2), Math.Max(0, rect.Height - innerMargin * 2));
        return outer.Contains(pt) && !inner.Contains(pt);
    }

    private void UpdateHoveredCorner(Corner? corner)
    {
        if (_hoveredCorner == corner) return;
        _hoveredCorner = corner;
        foreach (var (c, handle) in _cornerHandles)
        {
            handle.StrokeThickness = (c == corner) ? 4.8 : 3.6;
        }
    }

    private void UpdateBorderVisualState(BorderVisualState state)
    {
        if (_borderState == state) return;
        _borderState = state;
        ApplyBorderStyle(state);
    }

    private void RefreshInitialHover()
    {
        if (_mode != OverlayMode.Selecting) return;
        if (!Win32.GetCursorPos(out Win32.POINT pt)) return;

        var loc = new Point(
            (pt.X - _monitor.MonitorBounds.Left) / _monitor.ScaleX,
            (pt.Y - _monitor.MonitorBounds.Top) / _monitor.ScaleY);
        if (BoundsRect.Contains(loc))
        {
            UpdateWindowHover(loc, force: true);
        }
    }

    private WindowCandidate? HitTestWindow(Point pt)
    {
        for (int i = 0; i < _windowCandidates.Count; i++)
        {
            if (_windowCandidates[i].VisibleRectDip.Contains(pt))
            {
                return _windowCandidates[i];
            }
        }
        return null;
    }

    private static bool IsRectWithinWindow(Rect rect, WindowCandidate candidate)
    {
        Rect full = candidate.FullRectDip;
        const double tol = 2.0;
        return rect.Left >= full.Left - tol
            && rect.Top >= full.Top - tol
            && rect.Right <= full.Right + tol
            && rect.Bottom <= full.Bottom + tol;
    }

    private void ClearLockedWindow()
    {
        _lockedWindow = null;
        _isolatedWindowImage = null;
        IsolatedWindowImage.Source = null;
        IsolatedWindowClipCanvas.Visibility = Visibility.Collapsed;
    }

    private void UpdateIsolatedWindowPreview(Rect rect)
    {
        if (!_lockedWindow.HasValue || _isolatedWindowImage == null)
        {
            IsolatedWindowClipCanvas.Visibility = Visibility.Collapsed;
            return;
        }

        Rect full = _lockedWindow.Value.FullRectDip;
        Canvas.SetLeft(IsolatedWindowClipCanvas, rect.Left);
        Canvas.SetTop(IsolatedWindowClipCanvas, rect.Top);
        IsolatedWindowClipCanvas.Width = rect.Width;
        IsolatedWindowClipCanvas.Height = rect.Height;

        IsolatedWindowImage.Source = _isolatedWindowImage;
        Canvas.SetLeft(IsolatedWindowImage, full.Left - rect.Left);
        Canvas.SetTop(IsolatedWindowImage, full.Top - rect.Top);
        IsolatedWindowImage.Width = full.Width;
        IsolatedWindowImage.Height = full.Height;
        IsolatedWindowClipCanvas.Visibility = Visibility.Visible;
    }

    private void UpdateWindowHover(Point pt, bool force = false)
    {
        if (_mode != OverlayMode.Selecting || _isDraggingSelection) return;
        WindowCandidate? hit = HitTestWindow(pt);
        if (!force && hit?.Hwnd == _hoveredWindow?.Hwnd) return;
        _hoveredWindow = hit;

        if (hit.HasValue)
        {
            UpdateBorderVisualState(BorderVisualState.WindowHover);
            UpdateOverlay(hit.Value.VisibleRectDip, showBadge: true, showHandles: false);
        }
        else
        {
            UpdateBorderVisualState(BorderVisualState.Normal);
            UpdateOverlay(null, showBadge: false, showHandles: false);
        }
    }

    private void EnterAnnotatingMode(Rect rect, Point cursorPoint, WindowCandidate? windowCandidate = null)
    {
        _hoveredWindow = null;
        _pressedWindow = null;
        _hasPassedDragThreshold = false;
        ClearLockedWindow();

        _selectionRect = rect;
        _mode = OverlayMode.Annotating;
        SyncAnnotationContainer(rect);
        UpdateBorderVisualState(BorderVisualState.Normal);
        UpdateOverlay(rect, showBadge: false, showHandles: true);
        PositionRecordButton(rect);
        UpdateCursorAndHoverState(cursorPoint);

        if (windowCandidate.HasValue)
        {
            BitmapSource? isolated = ScreenCaptureService.CaptureWindow(windowCandidate.Value);
            if (isolated != null)
            {
                _lockedWindow = windowCandidate.Value;
                _isolatedWindowImage = isolated;
                UpdateIsolatedWindowPreview(rect);
            }
        }
    }

    private void ApplyBorderStyle(BorderVisualState state)
    {
        double outerW;
        double innerW;
        Color outerColor;
        Color innerColor;
        Color handleColor;
        bool dashed = true;

        switch (state)
        {
            case BorderVisualState.WindowHover:
                outerW = 3.8;
                innerW = 2.0;
                outerColor = WindowHoverOuterBlack;
                innerColor = WindowHoverBlue;
                handleColor = Colors.White;
                dashed = false;
                break;
            case BorderVisualState.DragHover:
                outerW = 3.8;
                innerW = 2.0;
                outerColor = HoverOuterBlack;
                innerColor = Colors.White;
                handleColor = Colors.White;
                break;
            case BorderVisualState.OutsideReady:
                outerW = 3.8;
                innerW = 2.0;
                outerColor = OutsideOuterBlack;
                innerColor = OutsideReadyGreen;
                handleColor = OutsideReadyGreen;
                break;
            case BorderVisualState.Normal:
            default:
                outerW = 3.0;
                innerW = 1.5;
                outerColor = NormalOuterBlack;
                innerColor = NormalInnerWhite;
                handleColor = Colors.White;
                break;
        }

        // WPF StrokeDashArray 单位为线宽倍数；按 6/w 与 4/w 换算以保证内外圈虚线段像素级精准对齐
        OuterBorderRect.StrokeThickness = outerW;
        OuterBorderRect.Stroke = new SolidColorBrush(outerColor);
        OuterBorderRect.StrokeDashArray = dashed ? new DoubleCollection { 6.0 / outerW, 4.0 / outerW } : new DoubleCollection();

        InnerBorderRect.StrokeThickness = innerW;
        InnerBorderRect.Stroke = new SolidColorBrush(innerColor);
        InnerBorderRect.StrokeDashArray = dashed ? new DoubleCollection { 6.0 / innerW, 4.0 / innerW } : new DoubleCollection();

        var handleBrush = new SolidColorBrush(handleColor);
        foreach (Path handle in _cornerHandles.Values)
        {
            handle.Stroke = handleBrush;
        }
    }

    private void UpdateCursorAndHoverState(Point pt)
    {
        if (_mode == OverlayMode.Selecting)
        {
            UpdateWindowHover(pt);
            UpdateHoveredCorner(null);
            Cursor = Cursors.Cross;
            return;
        }

        if (_dragKind == DragKind.Moving)
        {
            UpdateBorderVisualState(BorderVisualState.DragHover);
            UpdateHoveredCorner(null);
            Cursor = Cursors.SizeAll;
            return;
        }

        if (_dragKind == DragKind.Resizing)
        {
            UpdateBorderVisualState(BorderVisualState.Normal);
            UpdateHoveredCorner(_resizeCorner);
            Cursor = GetCornerCursor(_resizeCorner);
            return;
        }

        if (!RecordButtonRect.IsEmpty && RecordButtonRect.Contains(pt))
        {
            UpdateBorderVisualState(BorderVisualState.Normal);
            UpdateHoveredCorner(null);
            Cursor = Cursors.Hand;
        }
        else if (HitTestCorner(pt, _selectionRect) is Corner corner)
        {
            UpdateBorderVisualState(BorderVisualState.Normal);
            UpdateHoveredCorner(corner);
            Cursor = GetCornerCursor(corner);
        }
        else if (IsPointOnBorder(pt, _selectionRect))
        {
            UpdateBorderVisualState(BorderVisualState.DragHover);
            UpdateHoveredCorner(null);
            Cursor = Cursors.SizeAll;
        }
        else if (_selectionRect.Contains(pt))
        {
            UpdateBorderVisualState(BorderVisualState.Normal);
            UpdateHoveredCorner(null);
            Cursor = Cursors.Cross;
        }
        else
        {
            // 鼠标位于外层空白区：框选变绿提示点击即可保存/复制
            UpdateBorderVisualState(BorderVisualState.OutsideReady);
            UpdateHoveredCorner(null);
            Cursor = Cursors.Arrow;
        }
    }

    private void SyncAnnotationContainer(Rect rect)
    {
        Canvas.SetLeft(AnnotationClipCanvas, rect.Left);
        Canvas.SetTop(AnnotationClipCanvas, rect.Top);
        AnnotationClipCanvas.Width = rect.Width;
        AnnotationClipCanvas.Height = rect.Height;
    }

    private void ShiftAnnotations(double dx, double dy)
    {
        for (int i = 0; i < _arrows.Count; i++)
        {
            ArrowAnnotation old = _arrows[i];
            var updated = new ArrowAnnotation(
                new Point(old.Start.X + dx, old.Start.Y + dy),
                new Point(old.End.X + dx, old.End.Y + dy));
            _arrows[i] = updated;
            if (i < _arrowPaths.Count)
            {
                _arrowPaths[i].Data = ArrowGeometry.MakePath(updated.Start, updated.End, 1.0);
            }
        }
    }

    private static Path CreateArrowPathElement()
    {
        var shadow = new DropShadowEffect
        {
            Color = Colors.Black,
            BlurRadius = 4,
            ShadowDepth = 1.5,
            Direction = 270,
            Opacity = 0.35
        };
        shadow.Freeze();

        return new Path
        {
            Fill = ArrowGeometry.DefaultBrush,
            Effect = shadow,
            IsHitTestVisible = false
        };
    }

    private void OnRootMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_isClosingOrFinished) return;
        Point loc = e.GetPosition(RootGrid);

        if (_mode == OverlayMode.Selecting)
        {
            WindowCandidate? hitWindow = _hoveredWindow ?? HitTestWindow(loc);
            if (e.ClickCount == 2 && !hitWindow.HasValue)
            {
                _isDraggingSelection = false;
                _isClosingOrFinished = true;
                _onComplete(_capturedImage, _monitor.MonitorBounds);
                return;
            }

            _selectStart = loc;
            _selectCurrent = loc;
            _pressedWindow = hitWindow;
            _hasPassedDragThreshold = false;
            _isDraggingSelection = true;
            RootGrid.CaptureMouse();
            if (!hitWindow.HasValue)
            {
                UpdateBorderVisualState(BorderVisualState.Normal);
                UpdateOverlay(CurrentDraggingSelectionRect, showBadge: true, showHandles: false);
            }
            return;
        }

        // Annotating 模式
        if (!RecordButtonRect.IsEmpty && RecordButtonRect.Contains(loc))
        {
            return;
        }

        if (HitTestCorner(loc, _selectionRect) is Corner corner)
        {
            _dragKind = DragKind.Resizing;
            _resizeCorner = corner;
            _resizeAnchor = GetCornerAnchor(corner, _selectionRect);
            _recordButton.Visibility = Visibility.Collapsed;
            RootGrid.CaptureMouse();
            UpdateBorderVisualState(BorderVisualState.Normal);
            UpdateHoveredCorner(corner);
            UpdateOverlay(_selectionRect, showBadge: true, showHandles: true);
            Cursor = GetCornerCursor(corner);
            return;
        }

        if (IsPointOnBorder(loc, _selectionRect))
        {
            _dragKind = DragKind.Moving;
            _moveStartPoint = loc;
            _moveOriginRect = _selectionRect;
            RootGrid.CaptureMouse();
            UpdateBorderVisualState(BorderVisualState.DragHover);
            UpdateHoveredCorner(null);
            Cursor = Cursors.SizeAll;
            return;
        }

        if (!_selectionRect.Contains(loc))
        {
            // 框外点击 → 立即确认并复制到剪贴板
            CommitAndComplete(_selectionRect);
            return;
        }

        if (e.ClickCount == 2)
        {
            // 框内双击 → 快捷确认并复制
            CommitAndComplete(_selectionRect);
            return;
        }

        // 框内拖拽 → 绘制新箭头
        var localStart = new Point(loc.X - _selectionRect.Left, loc.Y - _selectionRect.Top);
        Path arrowPath = CreateArrowPathElement();
        AnnotationClipCanvas.Children.Add(arrowPath);

        _activeArrowPath = arrowPath;
        _activeArrowStart = localStart;
        _activeArrowEnd = localStart;
        RootGrid.CaptureMouse();
    }

    private void OnRootMouseMove(object sender, MouseEventArgs e)
    {
        if (_isClosingOrFinished) return;
        Point loc = e.GetPosition(RootGrid);

        if (_mode == OverlayMode.Selecting)
        {
            if (_isDraggingSelection && e.LeftButton == MouseButtonState.Pressed && _selectStart.HasValue)
            {
                if (!_hasPassedDragThreshold)
                {
                    double dx = loc.X - _selectStart.Value.X;
                    double dy = loc.Y - _selectStart.Value.Y;
                    if (Math.Sqrt(dx * dx + dy * dy) >= 4.0)
                    {
                        _hasPassedDragThreshold = true;
                        _hoveredWindow = null;
                        UpdateBorderVisualState(BorderVisualState.Normal);
                    }
                    else
                    {
                        return;
                    }
                }
                _selectCurrent = loc;
                UpdateOverlay(CurrentDraggingSelectionRect, showBadge: true, showHandles: false);
            }
            else
            {
                UpdateCursorAndHoverState(loc);
            }
            return;
        }

        // Annotating 模式
        if (_dragKind == DragKind.Moving && e.LeftButton == MouseButtonState.Pressed)
        {
            Rect bounds = BoundsRect;
            double dx = loc.X - _moveStartPoint.X;
            double dy = loc.Y - _moveStartPoint.Y;
            double clampedX = Math.Clamp(_moveOriginRect.Left + dx, bounds.Left, Math.Max(bounds.Left, bounds.Right - _moveOriginRect.Width));
            double clampedY = Math.Clamp(_moveOriginRect.Top + dy, bounds.Top, Math.Max(bounds.Top, bounds.Bottom - _moveOriginRect.Height));
            var movedRect = new Rect(clampedX, clampedY, _moveOriginRect.Width, _moveOriginRect.Height);

            _selectionRect = movedRect;
            if (_lockedWindow.HasValue)
            {
                if (IsRectWithinWindow(movedRect, _lockedWindow.Value))
                {
                    UpdateIsolatedWindowPreview(movedRect);
                }
                else
                {
                    ClearLockedWindow();
                }
            }
            SyncAnnotationContainer(movedRect);
            UpdateOverlay(movedRect, showBadge: false, showHandles: true);
            PositionRecordButton(movedRect);
            return;
        }

        if (_dragKind == DragKind.Resizing && e.LeftButton == MouseButtonState.Pressed)
        {
            Rect resized = ComputeResizedRect(_resizeCorner, loc, _resizeAnchor, BoundsRect);
            double dx = _selectionRect.Left - resized.Left;
            double dy = _selectionRect.Top - resized.Top;

            _selectionRect = resized;
            if (_lockedWindow.HasValue)
            {
                if (IsRectWithinWindow(resized, _lockedWindow.Value))
                {
                    UpdateIsolatedWindowPreview(resized);
                }
                else
                {
                    ClearLockedWindow();
                }
            }
            SyncAnnotationContainer(resized);
            if (dx != 0 || dy != 0)
            {
                ShiftAnnotations(dx, dy);
            }
            UpdateOverlay(resized, showBadge: true, showHandles: true);
            return;
        }

        if (_activeArrowPath != null && _activeArrowStart.HasValue && e.LeftButton == MouseButtonState.Pressed)
        {
            double clampedX = Math.Clamp(loc.X, _selectionRect.Left, _selectionRect.Right) - _selectionRect.Left;
            double clampedY = Math.Clamp(loc.Y, _selectionRect.Top, _selectionRect.Bottom) - _selectionRect.Top;
            var localEnd = new Point(clampedX, clampedY);
            _activeArrowEnd = localEnd;
            _activeArrowPath.Data = ArrowGeometry.MakePath(_activeArrowStart.Value, localEnd, 1.0);
            return;
        }

        UpdateCursorAndHoverState(loc);
    }

    private void OnRootMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isClosingOrFinished) return;
        Point loc = e.GetPosition(RootGrid);

        if (RootGrid.IsMouseCaptured)
        {
            RootGrid.ReleaseMouseCapture();
        }

        if (_mode == OverlayMode.Selecting)
        {
            if (!_isDraggingSelection) return;
            _isDraggingSelection = false;

            if (!_hasPassedDragThreshold)
            {
                WindowCandidate? clickedWindow = _pressedWindow;
                _selectStart = null;
                _selectCurrent = null;
                _pressedWindow = null;
                if (clickedWindow.HasValue)
                {
                    EnterAnnotatingMode(clickedWindow.Value.VisibleRectDip, loc, clickedWindow.Value);
                }
                else
                {
                    UpdateWindowHover(loc, force: true);
                }
                return;
            }

            _selectCurrent = loc;
            _pressedWindow = null;
            _hasPassedDragThreshold = false;

            Rect? maybeRect = CurrentDraggingSelectionRect;
            if (!maybeRect.HasValue || maybeRect.Value.Width < 4 || maybeRect.Value.Height < 4)
            {
                _selectStart = null;
                _selectCurrent = null;
                UpdateWindowHover(loc, force: true);
                return;
            }

            EnterAnnotatingMode(maybeRect.Value, loc, windowCandidate: null);
            return;
        }

        // Annotating 模式
        if (_dragKind != DragKind.None)
        {
            DragKind finishedKind = _dragKind;
            _dragKind = DragKind.None;
            if (finishedKind == DragKind.Resizing)
            {
                UpdateOverlay(_selectionRect, showBadge: false, showHandles: true);
                PositionRecordButton(_selectionRect);
            }
            UpdateCursorAndHoverState(loc);
            return;
        }

        if (_activeArrowPath != null && _activeArrowStart.HasValue && _activeArrowEnd.HasValue)
        {
            Path path = _activeArrowPath;
            Point start = _activeArrowStart.Value;
            Point end = _activeArrowEnd.Value;
            _activeArrowPath = null;
            _activeArrowStart = null;
            _activeArrowEnd = null;

            double dist = Math.Sqrt((end.X - start.X) * (end.X - start.X) + (end.Y - start.Y) * (end.Y - start.Y));
            if (dist >= 6.0)
            {
                _arrows.Add(new ArrowAnnotation(start, end));
                _arrowPaths.Add(path);
            }
            else
            {
                AnnotationClipCanvas.Children.Remove(path);
            }
        }
    }

    private void OnOverlayKeyDown(object sender, KeyEventArgs e)
    {
        if (_isClosingOrFinished) return;

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            TriggerCancel();
            return;
        }

        if (_mode == OverlayMode.Annotating)
        {
            if (e.Key == Key.Enter || e.Key == Key.Space)
            {
                e.Handled = true;
                CommitAndComplete(_selectionRect);
                return;
            }

            if (e.Key == Key.Z && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                e.Handled = true;
                UndoLastArrow();
            }
        }
    }

    private void UndoLastArrow()
    {
        if (_arrows.Count == 0 || _arrowPaths.Count == 0) return;
        int lastIndex = _arrowPaths.Count - 1;
        Path lastPath = _arrowPaths[lastIndex];
        _arrows.RemoveAt(_arrows.Count - 1);
        _arrowPaths.RemoveAt(lastIndex);
        AnnotationClipCanvas.Children.Remove(lastPath);
    }

    private void CommitAndComplete(Rect logicalRect)
    {
        if (_isClosingOrFinished) return;
        _isClosingOrFinished = true;

        BitmapSource sourceImage;
        int cropX;
        int cropY;
        int cropW;
        int cropH;

        if (_lockedWindow.HasValue && _isolatedWindowImage != null && IsRectWithinWindow(logicalRect, _lockedWindow.Value))
        {
            Rect full = _lockedWindow.Value.FullRectDip;
            sourceImage = _isolatedWindowImage;
            double scaleX = sourceImage.PixelWidth / Math.Max(full.Width, 1.0);
            double scaleY = sourceImage.PixelHeight / Math.Max(full.Height, 1.0);
            cropX = (int)Math.Floor((logicalRect.Left - full.Left) * scaleX);
            cropY = (int)Math.Floor((logicalRect.Top - full.Top) * scaleY);
            cropW = (int)Math.Ceiling(logicalRect.Width * scaleX);
            cropH = (int)Math.Ceiling(logicalRect.Height * scaleY);
        }
        else
        {
            Rect bounds = BoundsRect;
            sourceImage = _capturedImage;
            double scaleX = sourceImage.PixelWidth / bounds.Width;
            double scaleY = sourceImage.PixelHeight / bounds.Height;
            cropX = (int)Math.Floor(logicalRect.Left * scaleX);
            cropY = (int)Math.Floor(logicalRect.Top * scaleY);
            cropW = (int)Math.Ceiling(logicalRect.Width * scaleX);
            cropH = (int)Math.Ceiling(logicalRect.Height * scaleY);
        }

        cropX = Math.Clamp(cropX, 0, Math.Max(0, sourceImage.PixelWidth - 1));
        cropY = Math.Clamp(cropY, 0, Math.Max(0, sourceImage.PixelHeight - 1));
        cropW = Math.Clamp(cropW, 0, sourceImage.PixelWidth - cropX);
        cropH = Math.Clamp(cropH, 0, sourceImage.PixelHeight - cropY);

        if (cropW <= 0 || cropH <= 0)
        {
            _onCancel();
            return;
        }

        var cropped = new CroppedBitmap(sourceImage, new Int32Rect(cropX, cropY, cropW, cropH));
        cropped.Freeze();

        Win32.RECT physRect = _monitor.DipRectToPhysicalScreenRect(logicalRect);

        if (_arrows.Count == 0)
        {
            _onComplete(cropped, physRect);
            return;
        }

        BitmapSource rendered = RenderArrowsOntoBitmap(cropped, logicalRect);
        _onComplete(rendered, physRect);
    }

    private BitmapSource RenderArrowsOntoBitmap(BitmapSource baseImage, Rect logicalRect)
    {
        int width = baseImage.PixelWidth;
        int height = baseImage.PixelHeight;
        double scaleX = width / logicalRect.Width;
        double scaleY = height / logicalRect.Height;
        double uniformScale = (scaleX + scaleY) * 0.5;

        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
        {
            dc.DrawImage(baseImage, new Rect(0, 0, width, height));

            var shadowBrush = new SolidColorBrush(Color.FromArgb(80, 0, 0, 0));
            shadowBrush.Freeze();

            foreach (ArrowAnnotation arrow in _arrows)
            {
                var scaledStart = new Point(arrow.Start.X * scaleX, arrow.Start.Y * scaleY);
                var scaledEnd = new Point(arrow.End.X * scaleX, arrow.End.Y * scaleY);

                // 轻阴影偏移层（矢量实现，避免位图阴影在高分图上被裁切）
                StreamGeometry? shadowGeo = ArrowGeometry.MakePath(
                    new Point(scaledStart.X, scaledStart.Y + 1.5 * uniformScale),
                    new Point(scaledEnd.X, scaledEnd.Y + 1.5 * uniformScale),
                    uniformScale);
                if (shadowGeo != null)
                {
                    dc.DrawGeometry(shadowBrush, null, shadowGeo);
                }

                StreamGeometry? arrowGeo = ArrowGeometry.MakePath(scaledStart, scaledEnd, uniformScale);
                if (arrowGeo != null)
                {
                    dc.DrawGeometry(ArrowGeometry.DefaultBrush, null, arrowGeo);
                }
            }
        }

        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return rtb;
    }
}
