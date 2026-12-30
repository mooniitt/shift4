using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace Shift4.UI;

internal enum PillButtonStyle
{
    Record,
    Stop,
    Cancel
}

/// <summary>
/// 与 macOS 端风格一致的极简胶囊按钮（支持录屏双层红点 / 停止方块 / 取消样式，带悬停与按压状态反馈）。
/// </summary>
internal sealed class PillActionButton : Border
{
    private readonly PillButtonStyle _style;
    private readonly Action _onTap;
    private readonly TextBlock _titleLabel;
    private readonly Ellipse? _iconRing;

    private bool _isHovered;
    private bool _isPressed;
    private bool _isButtonEnabled = true;

    public PillActionButton(PillButtonStyle style, string title, Action onTap)
    {
        _style = style;
        _onTap = onTap;

        Width = style == PillButtonStyle.Record ? 84 : 66;
        Height = style == PillButtonStyle.Record ? 30 : 24;
        CornerRadius = new CornerRadius(Height / 2.0);
        Cursor = Cursors.Hand;
        SnapsToDevicePixels = true;

        if (style == PillButtonStyle.Record)
        {
            BorderThickness = new Thickness(0.75);
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 12,
                ShadowDepth = 3,
                Direction = 270,
                Opacity = 0.34
            };
        }
        else if (style == PillButtonStyle.Cancel)
        {
            BorderThickness = new Thickness(0.75);
        }

        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        if (style != PillButtonStyle.Cancel)
        {
            var iconGrid = new Grid
            {
                Width = 14,
                Height = 14,
                Margin = new Thickness(0, 0, style == PillButtonStyle.Record ? 6 : 5, 0),
                VerticalAlignment = VerticalAlignment.Center
            };

            if (style == PillButtonStyle.Record)
            {
                _iconRing = new Ellipse
                {
                    Width = 14,
                    Height = 14,
                    Fill = new SolidColorBrush(Color.FromArgb(72, 0xFF, 0x3B, 0x30))
                };
                var core = new Ellipse
                {
                    Width = 8,
                    Height = 8,
                    Fill = new SolidColorBrush(Color.FromRgb(0xFF, 0x3B, 0x30)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                iconGrid.Children.Add(_iconRing);
                iconGrid.Children.Add(core);
            }
            else
            {
                var stopSquare = new Rectangle
                {
                    Width = 8,
                    Height = 8,
                    RadiusX = 2,
                    RadiusY = 2,
                    Fill = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                iconGrid.Children.Add(stopSquare);
            }

            panel.Children.Add(iconGrid);
        }

        _titleLabel = new TextBlock
        {
            Text = title,
            FontFamily = new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI"),
            FontSize = style == PillButtonStyle.Record ? 12.5 : 12.0,
            FontWeight = FontWeights.Medium,
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center
        };
        panel.Children.Add(_titleLabel);

        Child = panel;
        UpdateVisualState();

        MouseEnter += (_, _) =>
        {
            if (!_isButtonEnabled) return;
            _isHovered = true;
            UpdateVisualState();
        };
        MouseLeave += (_, _) =>
        {
            _isHovered = false;
            _isPressed = false;
            UpdateVisualState();
        };
        MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (!_isButtonEnabled) return;
            _isPressed = true;
            CaptureMouse();
            UpdateVisualState();
        };
        MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            bool wasPressed = _isPressed;
            _isPressed = false;
            if (IsMouseCaptured) ReleaseMouseCapture();
            UpdateVisualState();

            if (_isButtonEnabled && wasPressed)
            {
                Point pt = e.GetPosition(this);
                if (pt.X >= 0 && pt.Y >= 0 && pt.X <= ActualWidth && pt.Y <= ActualHeight)
                {
                    _onTap();
                }
            }
        };
    }

    public void SetTitle(string text, bool enabled)
    {
        _isButtonEnabled = enabled;
        _titleLabel.Text = text;
        Opacity = enabled ? 1.0 : 0.72;
        Cursor = enabled ? Cursors.Hand : Cursors.Arrow;
        if (!enabled)
        {
            _isHovered = false;
            _isPressed = false;
            UpdateVisualState();
        }
    }

    private void UpdateVisualState()
    {
        switch (_style)
        {
            case PillButtonStyle.Record:
                if (_isPressed)
                {
                    Background = new SolidColorBrush(Color.FromArgb(228, 46, 46, 54));
                    BorderBrush = new SolidColorBrush(Color.FromArgb(92, 255, 255, 255));
                    if (_iconRing != null) _iconRing.Fill = new SolidColorBrush(Color.FromArgb(115, 0xFF, 0x3B, 0x30));
                }
                else if (_isHovered)
                {
                    Background = new SolidColorBrush(Color.FromArgb(214, 38, 38, 46));
                    BorderBrush = new SolidColorBrush(Color.FromArgb(86, 255, 255, 255));
                    if (_iconRing != null) _iconRing.Fill = new SolidColorBrush(Color.FromArgb(108, 0xFF, 0x3B, 0x30));
                }
                else
                {
                    Background = new SolidColorBrush(Color.FromArgb(196, 26, 26, 31));
                    BorderBrush = new SolidColorBrush(Color.FromArgb(56, 255, 255, 255));
                    if (_iconRing != null) _iconRing.Fill = new SolidColorBrush(Color.FromArgb(72, 0xFF, 0x3B, 0x30));
                }
                break;

            case PillButtonStyle.Stop:
                if (_isPressed)
                {
                    Background = new SolidColorBrush(Color.FromArgb(255, 209, 38, 31));
                }
                else if (_isHovered)
                {
                    Background = new SolidColorBrush(Color.FromArgb(255, 255, 79, 66));
                }
                else
                {
                    Background = new SolidColorBrush(Color.FromArgb(245, 255, 59, 48));
                }
                break;

            case PillButtonStyle.Cancel:
                if (_isPressed)
                {
                    Background = new SolidColorBrush(Color.FromArgb(76, 255, 255, 255));
                    BorderBrush = new SolidColorBrush(Color.FromArgb(82, 255, 255, 255));
                }
                else if (_isHovered)
                {
                    Background = new SolidColorBrush(Color.FromArgb(62, 255, 255, 255));
                    BorderBrush = new SolidColorBrush(Color.FromArgb(72, 255, 255, 255));
                }
                else
                {
                    Background = new SolidColorBrush(Color.FromArgb(41, 255, 255, 255));
                    BorderBrush = new SolidColorBrush(Color.FromArgb(46, 255, 255, 255));
                }
                break;
        }
    }
}

/// <summary>
/// 录制控制条右侧圆形关闭按钮（取消录制不保存）。
/// </summary>
internal sealed class CircleCloseButton : Border
{
    private readonly Action _onTap;
    private bool _isHovered;
    private bool _isPressed;
    private bool _isButtonEnabled = true;

    public CircleCloseButton(double diameter, Action onTap)
    {
        _onTap = onTap;
        Width = diameter;
        Height = diameter;
        CornerRadius = new CornerRadius(diameter / 2.0);
        BorderThickness = new Thickness(0.75);
        Cursor = Cursors.Hand;
        ToolTip = "取消录屏（不保存）";
        SnapsToDevicePixels = true;

        double arm = 3.8;
        double c = diameter / 2.0;
        var crossGeo = new StreamGeometry();
        using (StreamGeometryContext ctx = crossGeo.Open())
        {
            ctx.BeginFigure(new Point(c - arm, c - arm), false, false);
            ctx.LineTo(new Point(c + arm, c + arm), true, false);
            ctx.BeginFigure(new Point(c + arm, c - arm), false, false);
            ctx.LineTo(new Point(c - arm, c + arm), true, false);
        }
        crossGeo.Freeze();

        Child = new Path
        {
            Data = crossGeo,
            Stroke = new SolidColorBrush(Color.FromArgb(235, 255, 255, 255)),
            StrokeThickness = 1.6,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        };

        UpdateVisualState();

        MouseEnter += (_, _) =>
        {
            if (!_isButtonEnabled) return;
            _isHovered = true;
            UpdateVisualState();
        };
        MouseLeave += (_, _) =>
        {
            _isHovered = false;
            _isPressed = false;
            UpdateVisualState();
        };
        MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (!_isButtonEnabled) return;
            _isPressed = true;
            CaptureMouse();
            UpdateVisualState();
        };
        MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            bool wasPressed = _isPressed;
            _isPressed = false;
            if (IsMouseCaptured) ReleaseMouseCapture();
            UpdateVisualState();

            if (_isButtonEnabled && wasPressed)
            {
                Point pt = e.GetPosition(this);
                if (pt.X >= 0 && pt.Y >= 0 && pt.X <= ActualWidth && pt.Y <= ActualHeight)
                {
                    _onTap();
                }
            }
        };
    }

    public void SetEnabled(bool enabled)
    {
        _isButtonEnabled = enabled;
        Opacity = enabled ? 1.0 : 0.45;
        Cursor = enabled ? Cursors.Hand : Cursors.Arrow;
        if (!enabled)
        {
            _isHovered = false;
            _isPressed = false;
            UpdateVisualState();
        }
    }

    private void UpdateVisualState()
    {
        if (_isPressed)
        {
            Background = new SolidColorBrush(Color.FromArgb(76, 255, 255, 255));
            BorderBrush = new SolidColorBrush(Color.FromArgb(82, 255, 255, 255));
        }
        else if (_isHovered)
        {
            Background = new SolidColorBrush(Color.FromArgb(62, 255, 255, 255));
            BorderBrush = new SolidColorBrush(Color.FromArgb(72, 255, 255, 255));
        }
        else
        {
            Background = new SolidColorBrush(Color.FromArgb(41, 255, 255, 255));
            BorderBrush = new SolidColorBrush(Color.FromArgb(46, 255, 255, 255));
        }
    }
}
