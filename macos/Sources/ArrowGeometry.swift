import AppKit
import CoreGraphics

struct ArrowAnnotation {
    /// 相对于选区左下角的逻辑坐标
    var start: CGPoint
    var end: CGPoint
}

enum ArrowGeometry {
    static let defaultColor = CGColor(srgbRed: 1.0, green: 0.231, blue: 0.188, alpha: 1.0) // #FF3B30

    /// 构造渐粗实心箭头路径，预览层与 Retina 最终合成共用，保证所见即所得
    static func makePath(from start: CGPoint, to end: CGPoint, scale: CGFloat = 1.0) -> CGPath? {
        let dx = end.x - start.x
        let dy = end.y - start.y
        let length = hypot(dx, dy)
        guard length >= 4 * scale else { return nil }

        let ux = dx / length
        let uy = dy / length
        let nx = -uy
        let ny = ux

        let headLength = min(max(15 * scale, length * 0.28), 32 * scale)
        let headHalfWidth = headLength * 0.44
        let neckOffset = headLength * 0.80
        let neckHalfWidth = max(2.2 * scale, headHalfWidth * 0.36)
        let tailHalfWidth = max(1.0 * scale, headHalfWidth * 0.13)

        let neckCenter = CGPoint(x: end.x - ux * neckOffset, y: end.y - uy * neckOffset)
        let wingCenter = CGPoint(x: end.x - ux * headLength, y: end.y - uy * headLength)

        let pTailLeft = CGPoint(x: start.x + nx * tailHalfWidth, y: start.y + ny * tailHalfWidth)
        let pTailRight = CGPoint(x: start.x - nx * tailHalfWidth, y: start.y - ny * tailHalfWidth)
        let pNeckLeft = CGPoint(x: neckCenter.x + nx * neckHalfWidth, y: neckCenter.y + ny * neckHalfWidth)
        let pNeckRight = CGPoint(x: neckCenter.x - nx * neckHalfWidth, y: neckCenter.y - ny * neckHalfWidth)
        let pWingLeft = CGPoint(x: wingCenter.x + nx * headHalfWidth, y: wingCenter.y + ny * headHalfWidth)
        let pWingRight = CGPoint(x: wingCenter.x - nx * headHalfWidth, y: wingCenter.y - ny * headHalfWidth)

        let path = CGMutablePath()
        path.move(to: pTailLeft)
        path.addLine(to: pNeckLeft)
        path.addLine(to: pWingLeft)
        path.addLine(to: end)
        path.addLine(to: pWingRight)
        path.addLine(to: pNeckRight)
        path.addLine(to: pTailRight)
        path.closeSubpath()
        return path
    }
}
