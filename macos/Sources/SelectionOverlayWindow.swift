import AppKit
import QuartzCore

@MainActor
final class SelectionOverlayWindow: NSWindow {
    private var selectionView: SelectionOverlayView!

    init(
        screen: NSScreen,
        capturedImage: CGImage,
        windowCandidates: [WindowCandidate],
        onComplete: @escaping (CGImage, NSRect) -> Void,
        onStartRecording: @escaping (NSRect, WindowRecordingTarget?) -> Void,
        onCancel: @escaping () -> Void
    ) {
        super.init(
            contentRect: screen.frame,
            styleMask: [.borderless],
            backing: .buffered,
            defer: false
        )

        self.level = .screenSaver
        self.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary]
        self.backgroundColor = .clear
        self.isOpaque = false
        self.hasShadow = false
        self.ignoresMouseEvents = false
        self.acceptsMouseMovedEvents = true

        let view = SelectionOverlayView(
            frame: NSRect(origin: .zero, size: screen.frame.size),
            screen: screen,
            capturedImage: capturedImage,
            windowCandidates: windowCandidates,
            onComplete: onComplete,
            onStartRecording: onStartRecording,
            onCancel: onCancel
        )
        self.selectionView = view
        self.contentView = view
        self.setFrame(screen.frame, display: true)
    }

    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { true }

    func show() {
        NSApp.activate(ignoringOtherApps: true)
        makeKeyAndOrderFront(nil)
        makeFirstResponder(selectionView)
        NSCursor.crosshair.set()
        selectionView.refreshInitialHover()
    }
}

@MainActor
private final class SelectionOverlayView: NSView {
    private enum Mode {
        case selecting
        case annotating(NSRect)
    }

    private enum Corner: CaseIterable {
        case topLeft
        case topRight
        case bottomLeft
        case bottomRight

        func point(in rect: NSRect) -> NSPoint {
            switch self {
            case .topLeft: return NSPoint(x: rect.minX, y: rect.maxY)
            case .topRight: return NSPoint(x: rect.maxX, y: rect.maxY)
            case .bottomLeft: return NSPoint(x: rect.minX, y: rect.minY)
            case .bottomRight: return NSPoint(x: rect.maxX, y: rect.minY)
            }
        }

        func anchor(in rect: NSRect) -> NSPoint {
            switch self {
            case .topLeft: return NSPoint(x: rect.maxX, y: rect.minY)
            case .topRight: return NSPoint(x: rect.minX, y: rect.minY)
            case .bottomLeft: return NSPoint(x: rect.maxX, y: rect.maxY)
            case .bottomRight: return NSPoint(x: rect.minX, y: rect.maxY)
            }
        }

        func resizedRect(to point: NSPoint, anchor: NSPoint, in bounds: NSRect, minSize: CGFloat = 24) -> NSRect {
            let x: CGFloat
            let y: CGFloat
            switch self {
            case .topLeft:
                x = min(max(point.x, bounds.minX), anchor.x - minSize)
                y = max(min(point.y, bounds.maxY), anchor.y + minSize)
            case .topRight:
                x = max(min(point.x, bounds.maxX), anchor.x + minSize)
                y = max(min(point.y, bounds.maxY), anchor.y + minSize)
            case .bottomLeft:
                x = min(max(point.x, bounds.minX), anchor.x - minSize)
                y = min(max(point.y, bounds.minY), anchor.y - minSize)
            case .bottomRight:
                x = max(min(point.x, bounds.maxX), anchor.x + minSize)
                y = min(max(point.y, bounds.minY), anchor.y - minSize)
            }
            return NSRect(
                x: min(x, anchor.x),
                y: min(y, anchor.y),
                width: abs(x - anchor.x),
                height: abs(y - anchor.y)
            )
        }

        func makeCurvePath(arm: CGFloat, radius: CGFloat) -> CGPath {
            let r = min(radius, arm * 0.48)
            let path = CGMutablePath()
            switch self {
            case .topLeft:
                path.move(to: CGPoint(x: 0, y: -arm))
                path.addArc(tangent1End: CGPoint(x: 0, y: 0), tangent2End: CGPoint(x: arm, y: 0), radius: r)
                path.addLine(to: CGPoint(x: arm, y: 0))
            case .topRight:
                path.move(to: CGPoint(x: -arm, y: 0))
                path.addArc(tangent1End: CGPoint(x: 0, y: 0), tangent2End: CGPoint(x: 0, y: -arm), radius: r)
                path.addLine(to: CGPoint(x: 0, y: -arm))
            case .bottomLeft:
                path.move(to: CGPoint(x: 0, y: arm))
                path.addArc(tangent1End: CGPoint(x: 0, y: 0), tangent2End: CGPoint(x: arm, y: 0), radius: r)
                path.addLine(to: CGPoint(x: arm, y: 0))
            case .bottomRight:
                path.move(to: CGPoint(x: -arm, y: 0))
                path.addArc(tangent1End: CGPoint(x: 0, y: 0), tangent2End: CGPoint(x: 0, y: arm), radius: r)
                path.addLine(to: CGPoint(x: 0, y: arm))
            }
            return path
        }

        var cursor: NSCursor {
            if #available(macOS 15.0, *) {
                switch self {
                case .topLeft: return .frameResize(position: .topLeft, directions: .all)
                case .topRight: return .frameResize(position: .topRight, directions: .all)
                case .bottomLeft: return .frameResize(position: .bottomLeft, directions: .all)
                case .bottomRight: return .frameResize(position: .bottomRight, directions: .all)
                }
            }
            switch self {
            case .topLeft, .bottomRight: return Self.nwseFallbackCursor
            case .topRight, .bottomLeft: return Self.neswFallbackCursor
            }
        }

        private static let nwseFallbackCursor = makeDiagonalCursor(angleDegrees: -45)
        private static let neswFallbackCursor = makeDiagonalCursor(angleDegrees: 45)

        private static func makeDiagonalCursor(angleDegrees: CGFloat) -> NSCursor {
            let side: CGFloat = 18
            let image = NSImage(size: NSSize(width: side, height: side), flipped: false) { rect in
                guard let ctx = NSGraphicsContext.current?.cgContext else { return false }
                ctx.translateBy(x: rect.midX, y: rect.midY)
                ctx.rotate(by: angleDegrees * .pi / 180)

                let path = CGMutablePath()
                // 双向水平箭头（旋转后即 45° / -45° 斜向双向缩放光标）
                path.move(to: CGPoint(x: -7.2, y: 0))
                path.addLine(to: CGPoint(x: -3.6, y: 3.4))
                path.addLine(to: CGPoint(x: -3.6, y: 1.2))
                path.addLine(to: CGPoint(x: 3.6, y: 1.2))
                path.addLine(to: CGPoint(x: 3.6, y: 3.4))
                path.addLine(to: CGPoint(x: 7.2, y: 0))
                path.addLine(to: CGPoint(x: 3.6, y: -3.4))
                path.addLine(to: CGPoint(x: 3.6, y: -1.2))
                path.addLine(to: CGPoint(x: -3.6, y: -1.2))
                path.addLine(to: CGPoint(x: -3.6, y: -3.4))
                path.closeSubpath()

                ctx.setLineJoin(.round)
                ctx.setStrokeColor(NSColor.white.cgColor)
                ctx.setLineWidth(2.2)
                ctx.addPath(path)
                ctx.strokePath()

                ctx.setFillColor(NSColor.black.cgColor)
                ctx.addPath(path)
                ctx.fillPath()
                return true
            }
            return NSCursor(image: image, hotSpot: NSPoint(x: side / 2, y: side / 2))
        }
    }

    private enum SelectionDragMode {
        case moving(startPoint: NSPoint, originRect: NSRect)
        case resizing(corner: Corner, anchorPoint: NSPoint)
    }

    private enum BorderVisualState {
        case normal
        case windowHover
        case dragHover
        case outsideReady
    }

    private let targetScreen: NSScreen
    private let capturedImage: CGImage
    private let windowCandidates: [WindowCandidate]
    private let onComplete: (CGImage, NSRect) -> Void
    private let onStartRecording: (NSRect, WindowRecordingTarget?) -> Void
    private let onCancel: () -> Void

    // 纯 GPU CALayer 分层，避免任何全屏 CPU 重绘
    private let imageLayer = CALayer()
    private let dimLayer = CAShapeLayer()
    private let isolatedWindowClipLayer = CALayer()
    private let isolatedWindowImageLayer = CALayer()
    private let annotationContainerLayer = CALayer()
    private let outerBorderLayer = CAShapeLayer()
    private let innerBorderLayer = CAShapeLayer()
    private var cornerHandleLayers: [Corner: CAShapeLayer] = [:]

    private let sizeBadge = NSView()
    private let sizeLabel = NSTextField(labelWithString: "")

    // 选区上方极简“录屏”胶囊按钮（仅在框选完成后显示）
    private var recordButton: PillActionButton!

    private var mode: Mode = .selecting

    // 框选与窗口自动吸附状态
    private var startPoint: NSPoint?
    private var currentPoint: NSPoint?
    private var isDraggingSelection = false
    private var hasPassedDragThreshold = false
    private var hoveredWindow: WindowCandidate?
    private var pressedWindow: WindowCandidate?

    // 单窗口穿透遮挡状态（选中应用窗口后实时加载无遮挡独立图像）
    private var lockedWindow: WindowCandidate?
    private var isolatedWindowImage: CGImage?
    private var isolatedImageTask: Task<CGImage?, Never>?
    private var isCommitting = false

    // 选区边框拖动 / 四角缩放状态
    private var dragMode: SelectionDragMode?
    private var borderVisualState: BorderVisualState = .normal
    private var hoveredCorner: Corner?

    // 箭头标注状态
    private var arrows: [ArrowAnnotation] = []
    private var arrowLayers: [CAShapeLayer] = []
    private var activeArrowLayer: CAShapeLayer?
    private var activeArrowStart: CGPoint?
    private var activeArrowEnd: CGPoint?

    init(
        frame: NSRect,
        screen: NSScreen,
        capturedImage: CGImage,
        windowCandidates: [WindowCandidate],
        onComplete: @escaping (CGImage, NSRect) -> Void,
        onStartRecording: @escaping (NSRect, WindowRecordingTarget?) -> Void,
        onCancel: @escaping () -> Void
    ) {
        self.targetScreen = screen
        self.capturedImage = capturedImage
        self.windowCandidates = windowCandidates
        self.onComplete = onComplete
        self.onStartRecording = onStartRecording
        self.onCancel = onCancel
        super.init(frame: frame)
        setupLayers()
        setupSizeBadge()
        setupRecordButton()
        updateOverlay(for: nil)
    }

    func refreshInitialHover() {
        guard case .selecting = mode, let window else { return }
        let locInWindow = window.convertPoint(fromScreen: NSEvent.mouseLocation)
        let loc = convert(locInWindow, from: nil)
        if bounds.contains(loc) {
            updateWindowHover(at: loc, force: true)
        }
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) {
        fatalError("init(coder:) has not been implemented")
    }

    override var acceptsFirstResponder: Bool { true }

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        for area in trackingAreas {
            removeTrackingArea(area)
        }
        let area = NSTrackingArea(
            rect: bounds,
            options: [.mouseMoved, .activeAlways, .inVisibleRect],
            owner: self,
            userInfo: nil
        )
        addTrackingArea(area)
    }

    private func setupLayers() {
        wantsLayer = true
        guard let rootLayer = self.layer else { return }

        // 1. 静态定格底图：一次性上传至 GPU 纹理，拖拽过程零重绘
        imageLayer.frame = bounds
        imageLayer.contents = capturedImage
        imageLayer.contentsGravity = .resize
        rootLayer.addSublayer(imageLayer)

        // 2. 暗色遮罩层（evenOdd 挖空选区）
        dimLayer.frame = bounds
        dimLayer.fillRule = .evenOdd
        dimLayer.fillColor = NSColor.black.withAlphaComponent(0.38).cgColor
        rootLayer.addSublayer(dimLayer)

        // 2.5 独立窗口穿透预览层（仅在吸附并锁定应用窗口时展示，穿透前方遮挡窗口）
        isolatedWindowClipLayer.masksToBounds = true
        isolatedWindowClipLayer.isHidden = true
        isolatedWindowImageLayer.contentsGravity = .resize
        isolatedWindowClipLayer.addSublayer(isolatedWindowImageLayer)
        rootLayer.addSublayer(isolatedWindowClipLayer)

        // 3. 箭头标注容器层（裁剪在选区范围内）
        annotationContainerLayer.masksToBounds = true
        rootLayer.addSublayer(annotationContainerLayer)

        // 4. 选区外圈暗虚线描边（与内圈共用路径确保虚线段精准对齐）
        outerBorderLayer.frame = bounds
        outerBorderLayer.fillColor = nil
        outerBorderLayer.strokeColor = NSColor.black.withAlphaComponent(0.42).cgColor
        outerBorderLayer.lineWidth = 3.0
        outerBorderLayer.lineDashPattern = [6, 4]
        outerBorderLayer.lineCap = .round
        rootLayer.addSublayer(outerBorderLayer)

        // 5. 选区内圈亮白/绿虚线描边
        innerBorderLayer.frame = bounds
        innerBorderLayer.fillColor = nil
        innerBorderLayer.strokeColor = NSColor.white.withAlphaComponent(0.95).cgColor
        innerBorderLayer.lineWidth = 1.5
        innerBorderLayer.lineDashPattern = [6, 4]
        innerBorderLayer.lineCap = .round
        rootLayer.addSublayer(innerBorderLayer)

        // 6. 选区四角加粗圆弧曲线手柄（仅在框选完成态展示）
        for corner in Corner.allCases {
            let handle = CAShapeLayer()
            handle.bounds = .zero
            handle.fillColor = nil
            handle.strokeColor = NSColor.white.cgColor
            handle.lineWidth = 3.6
            handle.lineCap = .round
            handle.lineJoin = .round
            handle.shadowColor = NSColor.black.cgColor
            handle.shadowOpacity = 0.50
            handle.shadowRadius = 2.5
            handle.shadowOffset = .zero
            handle.isHidden = true
            rootLayer.addSublayer(handle)
            cornerHandleLayers[corner] = handle
        }
    }

    private func setupSizeBadge() {
        sizeBadge.wantsLayer = true
        sizeBadge.layer?.backgroundColor = NSColor.black.withAlphaComponent(0.75).cgColor
        sizeBadge.layer?.cornerRadius = 5
        sizeBadge.isHidden = true

        sizeLabel.font = NSFont.monospacedDigitSystemFont(ofSize: 12, weight: .medium)
        sizeLabel.textColor = .white
        sizeLabel.alignment = .center
        sizeBadge.addSubview(sizeLabel)

        addSubview(sizeBadge)
    }

    private func setupRecordButton() {
        let button = PillActionButton(style: .record, title: "录屏") { [weak self] in
            self?.recordButtonClicked()
        }
        button.isHidden = true
        self.recordButton = button
        addSubview(button)
    }

    private func positionRecordButton(for rect: NSRect) {
        let btnSize = recordButton.frame.size
        let margin: CGFloat = 10
        var x = rect.midX - btnSize.width / 2
        x = min(max(x, bounds.minX + 8), bounds.maxX - btnSize.width - 8)

        var y = rect.maxY + margin
        if y + btnSize.height > bounds.maxY - 8 {
            // 选区紧贴屏幕顶部时，放置于选区内部上方居中
            y = max(rect.maxY - btnSize.height - margin, bounds.minY + 8)
        }

        recordButton.frame = NSRect(origin: NSPoint(x: x, y: y), size: btnSize)
        recordButton.isHidden = false
    }

    private func recordButtonClicked() {
        guard case .annotating(let rect) = mode, !isCommitting else { return }
        let globalRect = window?.convertToScreen(rect) ?? rect
        var target: WindowRecordingTarget?
        if let locked = lockedWindow, isRectWithinWindow(rect, window: locked) {
            let full = locked.fullRect
            let isWholeWindow =
                abs(rect.minX - full.minX) <= 2 &&
                abs(rect.minY - full.minY) <= 2 &&
                abs(rect.width - full.width) <= 2 &&
                abs(rect.height - full.height) <= 2
            let relRect: CGRect? = isWholeWindow ? nil : CGRect(
                x: max(0, rect.minX - full.minX),
                y: max(0, full.maxY - rect.maxY),
                width: rect.width,
                height: rect.height
            )
            target = WindowRecordingTarget(windowID: locked.windowID, relativeSourceRect: relRect)
        }
        onStartRecording(globalRect, target)
    }

    private var currentSelectionRect: NSRect? {
        guard let start = startPoint, let current = currentPoint else { return nil }
        let x = min(start.x, current.x)
        let y = min(start.y, current.y)
        let w = abs(current.x - start.x)
        let h = abs(current.y - start.y)
        return NSRect(x: x, y: y, width: w, height: h).intersection(bounds)
    }

    private func updateOverlay(for rect: NSRect?, showBadge: Bool = true, showHandles: Bool = false) {
        CATransaction.begin()
        CATransaction.setDisableActions(true)

        let dimPath = CGMutablePath()
        dimPath.addRect(bounds)

        if let rect, rect.width >= 1, rect.height >= 1 {
            dimPath.addRect(rect)
            let borderPath = CGPath(rect: rect, transform: nil)
            outerBorderLayer.path = borderPath
            innerBorderLayer.path = borderPath
            let cornerArm = min(14, min(rect.width, rect.height) * 0.35)
            let cornerRadius = min(5.0, cornerArm * 0.45)
            for (corner, handle) in cornerHandleLayers {
                handle.isHidden = !showHandles
                if showHandles {
                    handle.position = corner.point(in: rect)
                    handle.path = corner.makeCurvePath(arm: cornerArm, radius: cornerRadius)
                }
            }
            if showBadge {
                updateSizeBadge(for: rect)
            } else {
                sizeBadge.isHidden = true
            }
        } else {
            outerBorderLayer.path = nil
            innerBorderLayer.path = nil
            for handle in cornerHandleLayers.values {
                handle.isHidden = true
            }
            sizeBadge.isHidden = true
        }

        dimLayer.path = dimPath
        CATransaction.commit()
    }

    private func updateSizeBadge(for rect: NSRect) {
        sizeLabel.stringValue = "\(Int(round(rect.width))) × \(Int(round(rect.height)))"
        sizeLabel.sizeToFit()

        let paddingH: CGFloat = 8
        let paddingV: CGFloat = 4
        let badgeSize = NSSize(
            width: sizeLabel.frame.width + paddingH * 2,
            height: sizeLabel.frame.height + paddingV * 2
        )

        var badgeOrigin = NSPoint(x: rect.minX, y: rect.maxY + 6)
        if badgeOrigin.y + badgeSize.height > bounds.maxY - 6 {
            badgeOrigin.y = max(rect.maxY - badgeSize.height - 6, 6)
        }
        if badgeOrigin.x + badgeSize.width > bounds.maxX - 6 {
            badgeOrigin.x = bounds.maxX - badgeSize.width - 6
        }

        sizeBadge.frame = NSRect(origin: badgeOrigin, size: badgeSize)
        sizeLabel.frame = NSRect(origin: NSPoint(x: paddingH, y: paddingV), size: sizeLabel.frame.size)
        sizeBadge.isHidden = false
    }

    private func makeArrowShapeLayer() -> CAShapeLayer {
        let layer = CAShapeLayer()
        layer.fillColor = ArrowGeometry.defaultColor
        layer.shadowColor = NSColor.black.cgColor
        layer.shadowOpacity = 0.35
        layer.shadowOffset = CGSize(width: 0, height: -1)
        layer.shadowRadius = 2.0
        return layer
    }

    private func hitTestCorner(at point: NSPoint, in rect: NSRect) -> Corner? {
        if !recordButton.isHidden, recordButton.frame.contains(point) {
            return nil
        }
        let hitRadius: CGFloat = 14
        var bestCorner: Corner?
        var bestDist = hitRadius
        for corner in Corner.allCases {
            let cornerPt = corner.point(in: rect)
            let dist = hypot(point.x - cornerPt.x, point.y - cornerPt.y)
            if dist <= bestDist {
                bestDist = dist
                bestCorner = corner
            }
        }
        return bestCorner
    }

    private func isPointOnBorder(_ point: NSPoint, of rect: NSRect) -> Bool {
        if !recordButton.isHidden, recordButton.frame.contains(point) {
            return false
        }
        let outerMargin: CGFloat = 8
        let innerMargin = min(8, rect.width * 0.25, rect.height * 0.25)
        let outerRect = rect.insetBy(dx: -outerMargin, dy: -outerMargin)
        let innerRect = rect.insetBy(dx: innerMargin, dy: innerMargin)
        return outerRect.contains(point) && !innerRect.contains(point)
    }

    private func updateHoveredCorner(_ corner: Corner?) {
        guard corner != hoveredCorner else { return }
        hoveredCorner = corner
        CATransaction.begin()
        CATransaction.setAnimationDuration(0.12)
        for (c, handle) in cornerHandleLayers {
            let active = (c == corner)
            handle.lineWidth = active ? 4.8 : 3.6
        }
        CATransaction.commit()
    }

    private func shiftAnnotations(dx: CGFloat, dy: CGFloat, containerBounds: CGRect) {
        guard !arrows.isEmpty else { return }
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        for i in arrows.indices {
            let old = arrows[i]
            let updated = ArrowAnnotation(
                start: CGPoint(x: old.start.x + dx, y: old.start.y + dy),
                end: CGPoint(x: old.end.x + dx, y: old.end.y + dy)
            )
            arrows[i] = updated
            if i < arrowLayers.count {
                arrowLayers[i].frame = containerBounds
                arrowLayers[i].path = ArrowGeometry.makePath(from: updated.start, to: updated.end, scale: 1.0)
            }
        }
        CATransaction.commit()
    }

    private static let outsideReadyGreen = NSColor(srgbRed: 0.188, green: 0.820, blue: 0.345, alpha: 0.96).cgColor
    private static let windowHoverBlue = NSColor(srgbRed: 0.039, green: 0.518, blue: 1.0, alpha: 0.96).cgColor
    private static let defaultDashPattern: [NSNumber] = [6, 4]

    private func hitTestWindow(at point: NSPoint) -> WindowCandidate? {
        windowCandidates.first(where: { $0.visibleRect.contains(point) })
    }

    private func isRectWithinWindow(_ rect: NSRect, window: WindowCandidate) -> Bool {
        window.fullRect.insetBy(dx: -2, dy: -2).contains(rect)
    }

    private func clearLockedWindow() {
        lockedWindow = nil
        isolatedWindowImage = nil
        isolatedImageTask?.cancel()
        isolatedImageTask = nil
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        isolatedWindowImageLayer.contents = nil
        isolatedWindowClipLayer.isHidden = true
        CATransaction.commit()
    }

    private func updateIsolatedWindowLayer(for rect: NSRect) {
        guard let locked = lockedWindow, let img = isolatedWindowImage else {
            CATransaction.begin()
            CATransaction.setDisableActions(true)
            isolatedWindowClipLayer.isHidden = true
            CATransaction.commit()
            return
        }

        let full = locked.fullRect
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        isolatedWindowClipLayer.frame = rect
        isolatedWindowImageLayer.contents = img
        isolatedWindowImageLayer.frame = NSRect(
            x: full.minX - rect.minX,
            y: full.minY - rect.minY,
            width: full.width,
            height: full.height
        )
        isolatedWindowClipLayer.isHidden = false
        CATransaction.commit()
    }

    private func updateWindowHover(at point: NSPoint, force: Bool = false) {
        guard case .selecting = mode, !isDraggingSelection else { return }
        let hit = hitTestWindow(at: point)
        if !force, hit == hoveredWindow { return }
        hoveredWindow = hit

        if let hit {
            updateBorderVisualState(.windowHover)
            updateOverlay(for: hit.visibleRect, showBadge: true, showHandles: false)
        } else {
            updateBorderVisualState(.normal)
            updateOverlay(for: nil, showBadge: false, showHandles: false)
        }
    }

    private func enterAnnotatingMode(rect: NSRect, cursorPoint: NSPoint, windowCandidate: WindowCandidate? = nil) {
        hoveredWindow = nil
        pressedWindow = nil
        hasPassedDragThreshold = false
        clearLockedWindow()

        mode = .annotating(rect)
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        annotationContainerLayer.frame = rect
        CATransaction.commit()
        updateBorderVisualState(.normal)
        updateOverlay(for: rect, showBadge: false, showHandles: true)
        positionRecordButton(for: rect)
        updateCursor(at: cursorPoint)

        if let candidate = windowCandidate {
            lockedWindow = candidate
            let screen = targetScreen
            let task = Task<CGImage?, Never> {
                try? await ScreenCaptureService.captureWindow(windowID: candidate.windowID, on: screen)
            }
            isolatedImageTask = task
            Task { @MainActor [weak self] in
                let img = await task.value
                guard let self,
                      self.lockedWindow == candidate,
                      case .annotating(let currentRect) = self.mode,
                      let img else { return }
                self.isolatedWindowImage = img
                self.updateIsolatedWindowLayer(for: currentRect)
            }
        }
    }

    private func updateBorderVisualState(_ state: BorderVisualState) {
        guard state != borderVisualState else { return }
        borderVisualState = state
        CATransaction.begin()
        CATransaction.setAnimationDuration(0.14)
        switch state {
        case .normal:
            innerBorderLayer.lineDashPattern = Self.defaultDashPattern
            outerBorderLayer.lineDashPattern = Self.defaultDashPattern
            innerBorderLayer.lineWidth = 1.5
            innerBorderLayer.strokeColor = NSColor.white.withAlphaComponent(0.95).cgColor
            outerBorderLayer.lineWidth = 3.0
            outerBorderLayer.strokeColor = NSColor.black.withAlphaComponent(0.42).cgColor
            for handle in cornerHandleLayers.values {
                handle.strokeColor = NSColor.white.cgColor
            }
        case .windowHover:
            innerBorderLayer.lineDashPattern = nil
            outerBorderLayer.lineDashPattern = nil
            innerBorderLayer.lineWidth = 2.0
            innerBorderLayer.strokeColor = Self.windowHoverBlue
            outerBorderLayer.lineWidth = 3.8
            outerBorderLayer.strokeColor = NSColor.black.withAlphaComponent(0.38).cgColor
            for handle in cornerHandleLayers.values {
                handle.strokeColor = NSColor.white.cgColor
            }
        case .dragHover:
            innerBorderLayer.lineDashPattern = Self.defaultDashPattern
            outerBorderLayer.lineDashPattern = Self.defaultDashPattern
            innerBorderLayer.lineWidth = 2.0
            innerBorderLayer.strokeColor = NSColor.white.cgColor
            outerBorderLayer.lineWidth = 3.8
            outerBorderLayer.strokeColor = NSColor.black.withAlphaComponent(0.56).cgColor
            for handle in cornerHandleLayers.values {
                handle.strokeColor = NSColor.white.cgColor
            }
        case .outsideReady:
            innerBorderLayer.lineDashPattern = Self.defaultDashPattern
            outerBorderLayer.lineDashPattern = Self.defaultDashPattern
            innerBorderLayer.lineWidth = 2.0
            innerBorderLayer.strokeColor = Self.outsideReadyGreen
            outerBorderLayer.lineWidth = 3.8
            outerBorderLayer.strokeColor = NSColor.black.withAlphaComponent(0.45).cgColor
            for handle in cornerHandleLayers.values {
                handle.strokeColor = Self.outsideReadyGreen
            }
        }
        CATransaction.commit()
    }

    private func updateCursor(at point: NSPoint) {
        switch mode {
        case .selecting:
            updateWindowHover(at: point)
            updateHoveredCorner(nil)
            NSCursor.crosshair.set()
        case .annotating(let rect):
            if let dragMode {
                switch dragMode {
                case .moving:
                    updateBorderVisualState(.dragHover)
                    updateHoveredCorner(nil)
                    NSCursor.closedHand.set()
                case .resizing(let corner, _):
                    updateBorderVisualState(.normal)
                    updateHoveredCorner(corner)
                    corner.cursor.set()
                }
            } else if !recordButton.isHidden, recordButton.frame.contains(point) {
                updateBorderVisualState(.normal)
                updateHoveredCorner(nil)
                NSCursor.pointingHand.set()
            } else if let corner = hitTestCorner(at: point, in: rect) {
                updateBorderVisualState(.normal)
                updateHoveredCorner(corner)
                corner.cursor.set()
            } else if isPointOnBorder(point, of: rect) {
                updateBorderVisualState(.dragHover)
                updateHoveredCorner(nil)
                NSCursor.openHand.set()
            } else if rect.contains(point) {
                updateBorderVisualState(.normal)
                updateHoveredCorner(nil)
                NSCursor.crosshair.set()
            } else {
                // 鼠标位于外层空白区：框选变绿提示点击即可保存/复制
                updateBorderVisualState(.outsideReady)
                updateHoveredCorner(nil)
                NSCursor.arrow.set()
            }
        }
    }

    override func mouseMoved(with event: NSEvent) {
        let loc = convert(event.locationInWindow, from: nil)
        updateCursor(at: loc)
    }

    override func mouseDown(with event: NSEvent) {
        guard !isCommitting else { return }
        let loc = convert(event.locationInWindow, from: nil)

        switch mode {
        case .selecting:
            let hitWindow = hoveredWindow ?? hitTestWindow(at: loc)
            if event.clickCount == 2, hitWindow == nil {
                isDraggingSelection = false
                let fullScreenRect = window?.frame ?? bounds
                onComplete(capturedImage, fullScreenRect)
                return
            }
            startPoint = loc
            currentPoint = loc
            pressedWindow = hitWindow
            hasPassedDragThreshold = false
            isDraggingSelection = true
            if hitWindow == nil {
                updateBorderVisualState(.normal)
                updateOverlay(for: currentSelectionRect, showBadge: true)
            }

        case .annotating(let rect):
            // 保护录制按钮区域，避免触发框外复制
            if !recordButton.isHidden, recordButton.frame.contains(loc) {
                return
            }

            // 命中四个角 → 拖拽缩放宽高（以对角为锚点）
            if let corner = hitTestCorner(at: loc, in: rect) {
                dragMode = .resizing(corner: corner, anchorPoint: corner.anchor(in: rect))
                recordButton.isHidden = true
                updateBorderVisualState(.normal)
                updateHoveredCorner(corner)
                updateOverlay(for: rect, showBadge: true, showHandles: true)
                corner.cursor.set()
                return
            }

            // 选中选区边框 → 拖动平移整个选区（保持宽高与内部标注不变）
            if isPointOnBorder(loc, of: rect) {
                dragMode = .moving(startPoint: loc, originRect: rect)
                updateBorderVisualState(.dragHover)
                updateHoveredCorner(nil)
                NSCursor.closedHand.set()
                return
            }

            // 框外点击 → 立即确认并复制到剪贴板
            guard rect.contains(loc) else {
                commitAndComplete(rect: rect)
                return
            }

            // 框内双击 → 同样快捷确认并复制
            if event.clickCount == 2 {
                commitAndComplete(rect: rect)
                return
            }

            // 框内点击拖拽 → 开始绘制新箭头
            let localStart = CGPoint(x: loc.x - rect.minX, y: loc.y - rect.minY)
            let layer = makeArrowShapeLayer()
            layer.frame = annotationContainerLayer.bounds
            annotationContainerLayer.addSublayer(layer)

            activeArrowLayer = layer
            activeArrowStart = localStart
            activeArrowEnd = localStart
        }
    }

    override func mouseDragged(with event: NSEvent) {
        guard !isCommitting else { return }
        let loc = convert(event.locationInWindow, from: nil)

        switch mode {
        case .selecting:
            guard isDraggingSelection, let start = startPoint else { return }
            if !hasPassedDragThreshold {
                if hypot(loc.x - start.x, loc.y - start.y) >= 4 {
                    hasPassedDragThreshold = true
                    hoveredWindow = nil
                    updateBorderVisualState(.normal)
                } else {
                    return
                }
            }
            currentPoint = loc
            updateOverlay(for: currentSelectionRect, showBadge: true)

        case .annotating(let rect):
            if let dragMode {
                switch dragMode {
                case .moving(let start, let originRect):
                    let dx = loc.x - start.x
                    let dy = loc.y - start.y
                    let clampedX = min(max(originRect.minX + dx, bounds.minX), bounds.maxX - originRect.width)
                    let clampedY = min(max(originRect.minY + dy, bounds.minY), bounds.maxY - originRect.height)
                    let movedRect = NSRect(origin: NSPoint(x: clampedX, y: clampedY), size: originRect.size)

                    mode = .annotating(movedRect)
                    if let locked = lockedWindow {
                        if isRectWithinWindow(movedRect, window: locked) {
                            updateIsolatedWindowLayer(for: movedRect)
                        } else {
                            clearLockedWindow()
                        }
                    }
                    CATransaction.begin()
                    CATransaction.setDisableActions(true)
                    annotationContainerLayer.frame = movedRect
                    CATransaction.commit()
                    updateOverlay(for: movedRect, showBadge: false, showHandles: true)
                    positionRecordButton(for: movedRect)
                    return

                case .resizing(let corner, let anchor):
                    let resizedRect = corner.resizedRect(to: loc, anchor: anchor, in: bounds)
                    let dx = rect.minX - resizedRect.minX
                    let dy = rect.minY - resizedRect.minY

                    mode = .annotating(resizedRect)
                    if let locked = lockedWindow {
                        if isRectWithinWindow(resizedRect, window: locked) {
                            updateIsolatedWindowLayer(for: resizedRect)
                        } else {
                            clearLockedWindow()
                        }
                    }
                    CATransaction.begin()
                    CATransaction.setDisableActions(true)
                    annotationContainerLayer.frame = resizedRect
                    CATransaction.commit()

                    if dx != 0 || dy != 0 {
                        shiftAnnotations(dx: dx, dy: dy, containerBounds: annotationContainerLayer.bounds)
                    }
                    updateOverlay(for: resizedRect, showBadge: true, showHandles: true)
                    return
                }
            }

            guard let layer = activeArrowLayer, let start = activeArrowStart else { return }
            let clampedX = min(max(loc.x, rect.minX), rect.maxX) - rect.minX
            let clampedY = min(max(loc.y, rect.minY), rect.maxY) - rect.minY
            let localEnd = CGPoint(x: clampedX, y: clampedY)
            activeArrowEnd = localEnd

            CATransaction.begin()
            CATransaction.setDisableActions(true)
            layer.path = ArrowGeometry.makePath(from: start, to: localEnd, scale: 1.0)
            CATransaction.commit()
        }
    }

    override func mouseUp(with event: NSEvent) {
        guard !isCommitting else { return }
        let loc = convert(event.locationInWindow, from: nil)

        switch mode {
        case .selecting:
            guard isDraggingSelection else { return }
            isDraggingSelection = false

            if !hasPassedDragThreshold {
                let clickedWindow = pressedWindow
                startPoint = nil
                currentPoint = nil
                pressedWindow = nil
                if let candidate = clickedWindow {
                    enterAnnotatingMode(rect: candidate.visibleRect, cursorPoint: loc, windowCandidate: candidate)
                } else {
                    updateWindowHover(at: loc, force: true)
                }
                return
            }

            currentPoint = loc
            pressedWindow = nil
            hasPassedDragThreshold = false

            guard let rect = currentSelectionRect, rect.width >= 4, rect.height >= 4 else {
                // 未拖出有效选区时保留在截屏态，以便识别随后的快速双击或重新拖拽
                startPoint = nil
                currentPoint = nil
                updateWindowHover(at: loc, force: true)
                return
            }

            // 框选完成，进入标注/确认态，并在选区正上方展示极简“录屏”按钮与四角控制柄
            enterAnnotatingMode(rect: rect, cursorPoint: loc, windowCandidate: nil)

        case .annotating(let rect):
            if let currentDrag = dragMode {
                dragMode = nil
                if case .resizing = currentDrag {
                    updateOverlay(for: rect, showBadge: false, showHandles: true)
                    positionRecordButton(for: rect)
                }
                updateCursor(at: loc)
                return
            }

            guard let layer = activeArrowLayer, let start = activeArrowStart, let end = activeArrowEnd else { return }
            activeArrowLayer = nil
            activeArrowStart = nil
            activeArrowEnd = nil

            if hypot(end.x - start.x, end.y - start.y) >= 6 {
                arrows.append(ArrowAnnotation(start: start, end: end))
                arrowLayers.append(layer)
            } else {
                layer.removeFromSuperlayer()
            }
        }
    }

    override func rightMouseDown(with event: NSEvent) {
        onCancel()
    }

    override func keyDown(with event: NSEvent) {
        // ESC 取消
        if event.keyCode == 53 {
            onCancel()
            return
        }

        if case .annotating(let rect) = mode {
            // Enter (36) / Numpad Enter (76) / Space (49) 快捷复制完成
            if event.keyCode == 36 || event.keyCode == 76 || event.keyCode == 49 {
                commitAndComplete(rect: rect)
                return
            }

            // Cmd + Z 撤销最后一条箭头
            if event.modifierFlags.contains(.command),
               event.charactersIgnoringModifiers?.lowercased() == "z" {
                undoLastArrow()
                return
            }
        }
    }

    private func undoLastArrow() {
        guard !arrows.isEmpty, let lastLayer = arrowLayers.popLast() else { return }
        arrows.removeLast()
        lastLayer.removeFromSuperlayer()
    }

    private func commitAndComplete(rect: NSRect) {
        guard !isCommitting else { return }
        isCommitting = true

        if let locked = lockedWindow, isRectWithinWindow(rect, window: locked) {
            if let img = isolatedWindowImage {
                finalizeCommit(rect: rect, lockedWindow: locked, isolatedImage: img)
                return
            }
            if let pendingTask = isolatedImageTask {
                Task { @MainActor [weak self] in
                    let img = await pendingTask.value
                    self?.finalizeCommit(rect: rect, lockedWindow: locked, isolatedImage: img)
                }
                return
            }
        }

        finalizeCommit(rect: rect, lockedWindow: nil, isolatedImage: nil)
    }

    private func finalizeCommit(rect: NSRect, lockedWindow: WindowCandidate?, isolatedImage: CGImage?) {
        let cropped: CGImage?
        if let locked = lockedWindow, let isolated = isolatedImage {
            let full = locked.fullRect
            let scaleX = CGFloat(isolated.width) / max(full.width, 1)
            let scaleY = CGFloat(isolated.height) / max(full.height, 1)
            let cropRect = CGRect(
                x: (rect.minX - full.minX) * scaleX,
                y: (full.maxY - rect.maxY) * scaleY,
                width: rect.width * scaleX,
                height: rect.height * scaleY
            ).integral
            let imgBounds = CGRect(x: 0, y: 0, width: isolated.width, height: isolated.height)
            let clamped = cropRect.intersection(imgBounds)
            cropped = clamped.isEmpty ? nil : isolated.cropping(to: clamped)
        } else {
            let scaleX = CGFloat(capturedImage.width) / bounds.width
            let scaleY = CGFloat(capturedImage.height) / bounds.height
            let cropRect = CGRect(
                x: rect.minX * scaleX,
                y: (bounds.height - rect.maxY) * scaleY,
                width: rect.width * scaleX,
                height: rect.height * scaleY
            ).integral

            let imageBounds = CGRect(x: 0, y: 0, width: capturedImage.width, height: capturedImage.height)
            let clampedRect = cropRect.intersection(imageBounds)
            cropped = clampedRect.isEmpty ? nil : capturedImage.cropping(to: clampedRect)
        }

        guard let cropped else {
            onCancel()
            return
        }

        let globalRect = window?.convertToScreen(rect) ?? rect

        guard !arrows.isEmpty else {
            onComplete(cropped, globalRect)
            return
        }

        // 在 Retina 原图分辨率下高清合成所有箭头矢量
        let finalImage = renderArrows(onto: cropped, logicalRect: rect) ?? cropped
        onComplete(finalImage, globalRect)
    }

    private func renderArrows(onto baseImage: CGImage, logicalRect: NSRect) -> CGImage? {
        let width = baseImage.width
        let height = baseImage.height
        let colorSpace = baseImage.colorSpace ?? CGColorSpaceCreateDeviceRGB()

        guard let ctx = CGContext(
            data: nil,
            width: width,
            height: height,
            bitsPerComponent: 8,
            bytesPerRow: 0,
            space: colorSpace,
            bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
        ) else {
            return nil
        }

        ctx.setAllowsAntialiasing(true)
        ctx.setShouldAntialias(true)
        ctx.draw(baseImage, in: CGRect(x: 0, y: 0, width: width, height: height))

        let scaleX = CGFloat(width) / logicalRect.width
        let scaleY = CGFloat(height) / logicalRect.height
        let uniformScale = (scaleX + scaleY) * 0.5

        ctx.setFillColor(ArrowGeometry.defaultColor)
        ctx.setShadow(
            offset: CGSize(width: 0, height: -1 * uniformScale),
            blur: 2.0 * uniformScale,
            color: CGColor(red: 0, green: 0, blue: 0, alpha: 0.35)
        )

        for arrow in arrows {
            let scaledStart = CGPoint(x: arrow.start.x * scaleX, y: arrow.start.y * scaleY)
            let scaledEnd = CGPoint(x: arrow.end.x * scaleX, y: arrow.end.y * scaleY)
            if let path = ArrowGeometry.makePath(from: scaledStart, to: scaledEnd, scale: uniformScale) {
                ctx.addPath(path)
                ctx.fillPath()
            }
        }

        return ctx.makeImage()
    }
}
