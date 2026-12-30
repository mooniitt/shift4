using System;
using System.Windows;
using System.Windows.Media;

namespace Shift4.Geometry;

internal struct ArrowAnnotation
{
    /// <summary>相对于选区左上角的逻辑 DIP 坐标。</summary>
    public Point Start;
    public Point End;

    public ArrowAnnotation(Point start, Point end)
    {
        Start = start;
        End = end;
    }
}

internal static class ArrowGeometry
{
    public static readonly Color DefaultColor = Color.FromRgb(0xFF, 0x3B, 0x30); // #FF3B30
    public static readonly SolidColorBrush DefaultBrush = CreateFrozenBrush(DefaultColor);

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// 构造与 macOS 端一致的渐粗实心箭头矢量，预览层与高分辨率最终合成共用，保证所见即所得。
    /// </summary>
    public static StreamGeometry? MakePath(Point start, Point end, double scale = 1.0)
    {
        double dx = end.X - start.X;
        double dy = end.Y - start.Y;
        double length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 4.0 * scale)
        {
            return null;
        }

        double ux = dx / length;
        double uy = dy / length;
        double nx = -uy;
        double ny = ux;

        double headLength = Math.Min(Math.Max(15.0 * scale, length * 0.28), 32.0 * scale);
        double headHalfWidth = headLength * 0.44;
        double neckOffset = headLength * 0.80;
        double neckHalfWidth = Math.Max(2.2 * scale, headHalfWidth * 0.36);
        double tailHalfWidth = Math.Max(1.0 * scale, headHalfWidth * 0.13);

        var neckCenter = new Point(end.X - ux * neckOffset, end.Y - uy * neckOffset);
        var wingCenter = new Point(end.X - ux * headLength, end.Y - uy * headLength);

        var pTailLeft = new Point(start.X + nx * tailHalfWidth, start.Y + ny * tailHalfWidth);
        var pTailRight = new Point(start.X - nx * tailHalfWidth, start.Y - ny * tailHalfWidth);
        var pNeckLeft = new Point(neckCenter.X + nx * neckHalfWidth, neckCenter.Y + ny * neckHalfWidth);
        var pNeckRight = new Point(neckCenter.X - nx * neckHalfWidth, neckCenter.Y - ny * neckHalfWidth);
        var pWingLeft = new Point(wingCenter.X + nx * headHalfWidth, wingCenter.Y + ny * headHalfWidth);
        var pWingRight = new Point(wingCenter.X - nx * headHalfWidth, wingCenter.Y - ny * headHalfWidth);

        var geometry = new StreamGeometry();
        using (StreamGeometryContext ctx = geometry.Open())
        {
            ctx.BeginFigure(pTailLeft, isFilled: true, isClosed: true);
            ctx.LineTo(pNeckLeft, isStroked: false, isSmoothJoin: false);
            ctx.LineTo(pWingLeft, isStroked: false, isSmoothJoin: false);
            ctx.LineTo(end, isStroked: false, isSmoothJoin: false);
            ctx.LineTo(pWingRight, isStroked: false, isSmoothJoin: false);
            ctx.LineTo(pNeckRight, isStroked: false, isSmoothJoin: false);
            ctx.LineTo(pTailRight, isStroked: false, isSmoothJoin: false);
        }

        geometry.Freeze();
        return geometry;
    }
}
