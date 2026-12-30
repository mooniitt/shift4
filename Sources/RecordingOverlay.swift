import AppKit
import QuartzCore
import SwiftUI

/// 极简精致的苹果原生风格胶囊按钮（支持自绘双层录屏红点 / 停止方块 / 取消按钮、绝对垂直居中、悬停与按压动效）
@MainActor
final class PillActionButton: NSView {
    enum Style {
        case record
        case stop
        case cancel
    }

    private let style: Style
    private let onTap: () -> Void

    private let backgroundView = NSVisualEffectView()
    private let tintOverlay = CALayer()
    private let borderLayer = CALayer()
    private let titleLabel = NSTextField(labelWithString: "")
    private let iconRingLayer = CALayer()
    private let iconCoreLayer = CALayer()

    private var isHovered = false
    private var isPressed = false
    private var isEnabled = true

    init(style: Style, title: String, onTap: @escaping () -> Void) {
        self.style = style
        self.onTap = onTap
        let size: NSSize = (style == .record) ? NSSize(width: 84, height: 30) : NSSize(width: 66, height: 24)
        super.init(frame: NSRect(origin: .zero, size: size))
        setupUI(title: title, size: size)
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) {
        fatalError("init(coder:) has not been implemented")
    }

    override var intrinsicContentSize: NSSize {
        frame.size
    }

    private func setupUI(title: String, size: NSSize) {
        wantsLayer = true
        let radius = size.height / 2

        switch style {
        case .record:
            layer?.shadowColor = NSColor.black.cgColor
            layer?.shadowOpacity = 0.30
            layer?.shadowRadius = 10
            layer?.shadowOffset = CGSize(width: 0, height: -3)

            backgroundView.frame = bounds
            backgroundView.autoresizingMask = [.width, .height]
            backgroundView.material = .hudWindow
            backgroundView.blendingMode = .withinWindow
            backgroundView.state = .active
            backgroundView.appearance = NSAppearance(named: .darkAqua)
            backgroundView.wantsLayer = true
            backgroundView.layer?.cornerRadius = radius
            backgroundView.layer?.masksToBounds = true
            addSubview(backgroundView)

            tintOverlay.frame = bounds
            tintOverlay.cornerRadius = radius
            tintOverlay.backgroundColor = NSColor(srgbRed: 0.10, green: 0.10, blue: 0.12, alpha: 0.52).cgColor
            backgroundView.layer?.addSublayer(tintOverlay)

            borderLayer.frame = bounds
            borderLayer.cornerRadius = radius
            borderLayer.borderWidth = 0.75
            borderLayer.borderColor = NSColor.white.withAlphaComponent(0.22).cgColor
            backgroundView.layer?.addSublayer(borderLayer)

        case .stop:
            tintOverlay.frame = bounds
            tintOverlay.cornerRadius = radius
            tintOverlay.backgroundColor = NSColor(srgbRed: 1.0, green: 0.231, blue: 0.188, alpha: 0.96).cgColor
            layer?.addSublayer(tintOverlay)

        case .cancel:
            tintOverlay.frame = bounds
            tintOverlay.cornerRadius = radius
            tintOverlay.backgroundColor = NSColor.white.withAlphaComponent(0.16).cgColor
            layer?.addSublayer(tintOverlay)

            borderLayer.frame = bounds
            borderLayer.cornerRadius = radius
            borderLayer.borderWidth = 0.75
            borderLayer.borderColor = NSColor.white.withAlphaComponent(0.18).cgColor
            layer?.addSublayer(borderLayer)
        }

        titleLabel.stringValue = title
        titleLabel.font = NSFont.systemFont(ofSize: style == .record ? 12.5 : 12, weight: .medium)
        titleLabel.textColor = .white
        titleLabel.lineBreakMode = .byClipping

        var arrangedViews: [NSView] = []
        if style != .cancel {
            // 图标容器（14x14，完全居中）
            let iconHost = NSView(frame: NSRect(x: 0, y: 0, width: 14, height: 14))
            iconHost.wantsLayer = true
            iconHost.translatesAutoresizingMaskIntoConstraints = false
            NSLayoutConstraint.activate([
                iconHost.widthAnchor.constraint(equalToConstant: 14),
                iconHost.heightAnchor.constraint(equalToConstant: 14)
            ])

            if style == .record {
                // 双层录屏红点（外层微光环 + 内层饱满红点）
                iconRingLayer.frame = CGRect(x: 0, y: 0, width: 14, height: 14)
                iconRingLayer.cornerRadius = 7
                iconRingLayer.backgroundColor = NSColor(srgbRed: 1.0, green: 0.231, blue: 0.188, alpha: 0.28).cgColor
                iconHost.layer?.addSublayer(iconRingLayer)

                iconCoreLayer.frame = CGRect(x: 3, y: 3, width: 8, height: 8)
                iconCoreLayer.cornerRadius = 4
                iconCoreLayer.backgroundColor = NSColor(srgbRed: 1.0, green: 0.231, blue: 0.188, alpha: 1.0).cgColor
                iconHost.layer?.addSublayer(iconCoreLayer)
            } else {
                // 圆角方形停止图标
                iconCoreLayer.frame = CGRect(x: 3, y: 3, width: 8, height: 8)
                iconCoreLayer.cornerRadius = 2
                iconCoreLayer.backgroundColor = NSColor.white.cgColor
                iconHost.layer?.addSublayer(iconCoreLayer)
            }
            arrangedViews.append(iconHost)
        }
        arrangedViews.append(titleLabel)

        let stack = NSStackView(views: arrangedViews)
        stack.orientation = .horizontal
        stack.alignment = .centerY
        stack.spacing = style == .record ? 6 : 5
        stack.translatesAutoresizingMaskIntoConstraints = false

        let host: NSView = (style == .record) ? backgroundView : self
        host.addSubview(stack)
        NSLayoutConstraint.activate([
            stack.centerXAnchor.constraint(equalTo: host.centerXAnchor, constant: style == .record ? -1 : 0),
            stack.centerYAnchor.constraint(equalTo: host.centerYAnchor)
        ])
    }

    func setTitle(_ text: String, enabled: Bool) {
        self.isEnabled = enabled
        titleLabel.stringValue = text
        alphaValue = enabled ? 1.0 : 0.72
    }

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        for area in trackingAreas {
            removeTrackingArea(area)
        }
        let area = NSTrackingArea(
            rect: bounds,
            options: [.mouseEnteredAndExited, .activeAlways, .inVisibleRect],
            owner: self,
            userInfo: nil
        )
        addTrackingArea(area)
    }

    override func mouseEntered(with event: NSEvent) {
        guard isEnabled else { return }
        isHovered = true
        NSCursor.pointingHand.set()
        updateVisualState()
    }

    override func mouseExited(with event: NSEvent) {
        isHovered = false
        isPressed = false
        updateVisualState()
    }

    override func mouseDown(with event: NSEvent) {
        guard isEnabled else { return }
        isPressed = true
        updateVisualState()
    }

    override func mouseUp(with event: NSEvent) {
        guard isEnabled else { return }
        let loc = convert(event.locationInWindow, from: nil)
        let wasPressed = isPressed
        isPressed = false
        updateVisualState()
        if wasPressed && bounds.contains(loc) {
            onTap()
        }
    }

    private func updateVisualState() {
        CATransaction.begin()
        CATransaction.setAnimationDuration(0.12)

        switch style {
        case .record:
            if isPressed {
                tintOverlay.backgroundColor = NSColor(srgbRed: 0.22, green: 0.22, blue: 0.26, alpha: 0.72).cgColor
                borderLayer.borderColor = NSColor.white.withAlphaComponent(0.36).cgColor
                iconRingLayer.backgroundColor = NSColor(srgbRed: 1.0, green: 0.231, blue: 0.188, alpha: 0.45).cgColor
            } else if isHovered {
                tintOverlay.backgroundColor = NSColor(srgbRed: 0.18, green: 0.18, blue: 0.22, alpha: 0.64).cgColor
                borderLayer.borderColor = NSColor.white.withAlphaComponent(0.34).cgColor
                iconRingLayer.backgroundColor = NSColor(srgbRed: 1.0, green: 0.231, blue: 0.188, alpha: 0.42).cgColor
            } else {
                tintOverlay.backgroundColor = NSColor(srgbRed: 0.10, green: 0.10, blue: 0.12, alpha: 0.52).cgColor
                borderLayer.borderColor = NSColor.white.withAlphaComponent(0.22).cgColor
                iconRingLayer.backgroundColor = NSColor(srgbRed: 1.0, green: 0.231, blue: 0.188, alpha: 0.28).cgColor
            }
        case .stop:
            if isPressed {
                tintOverlay.backgroundColor = NSColor(srgbRed: 0.82, green: 0.15, blue: 0.12, alpha: 1.0).cgColor
            } else if isHovered {
                tintOverlay.backgroundColor = NSColor(srgbRed: 1.0, green: 0.31, blue: 0.26, alpha: 1.0).cgColor
            } else {
                tintOverlay.backgroundColor = NSColor(srgbRed: 1.0, green: 0.231, blue: 0.188, alpha: 0.96).cgColor
            }
        case .cancel:
            if isPressed {
                tintOverlay.backgroundColor = NSColor.white.withAlphaComponent(0.30).cgColor
                borderLayer.borderColor = NSColor.white.withAlphaComponent(0.32).cgColor
            } else if isHovered {
                tintOverlay.backgroundColor = NSColor.white.withAlphaComponent(0.24).cgColor
                borderLayer.borderColor = NSColor.white.withAlphaComponent(0.28).cgColor
            } else {
                tintOverlay.backgroundColor = NSColor.white.withAlphaComponent(0.16).cgColor
                borderLayer.borderColor = NSColor.white.withAlphaComponent(0.18).cgColor
            }
        }

        CATransaction.commit()
    }
}

@MainActor
private final class CircleCloseButton: NSView {
    private let onTap: () -> Void
    private let bgLayer = CALayer()
    private let borderLayer = CALayer()
    private let crossLayer = CAShapeLayer()

    private var isHovered = false
    private var isPressed = false
    private var isEnabled = true

    init(diameter: CGFloat = 24, onTap: @escaping () -> Void) {
        self.onTap = onTap
        super.init(frame: NSRect(origin: .zero, size: NSSize(width: diameter, height: diameter)))
        setupUI(diameter: diameter)
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) {
        fatalError("init(coder:) has not been implemented")
    }

    override var intrinsicContentSize: NSSize {
        frame.size
    }

    private func setupUI(diameter: CGFloat) {
        wantsLayer = true
        toolTip = "取消录屏（不保存）"
        let radius = diameter / 2

        bgLayer.frame = bounds
        bgLayer.cornerRadius = radius
        bgLayer.backgroundColor = NSColor.white.withAlphaComponent(0.16).cgColor
        layer?.addSublayer(bgLayer)

        borderLayer.frame = bounds
        borderLayer.cornerRadius = radius
        borderLayer.borderWidth = 0.75
        borderLayer.borderColor = NSColor.white.withAlphaComponent(0.18).cgColor
        layer?.addSublayer(borderLayer)

        let arm: CGFloat = 3.8
        let cx = bounds.midX
        let cy = bounds.midY
        let path = CGMutablePath()
        path.move(to: CGPoint(x: cx - arm, y: cy - arm))
        path.addLine(to: CGPoint(x: cx + arm, y: cy + arm))
        path.move(to: CGPoint(x: cx + arm, y: cy - arm))
        path.addLine(to: CGPoint(x: cx - arm, y: cy + arm))

        crossLayer.frame = bounds
        crossLayer.path = path
        crossLayer.strokeColor = NSColor.white.withAlphaComponent(0.92).cgColor
        crossLayer.lineWidth = 1.6
        crossLayer.lineCap = .round
        layer?.addSublayer(crossLayer)
    }

    func setEnabled(_ enabled: Bool) {
        self.isEnabled = enabled
        alphaValue = enabled ? 1.0 : 0.45
    }

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        for area in trackingAreas {
            removeTrackingArea(area)
        }
        let area = NSTrackingArea(
            rect: bounds,
            options: [.mouseEnteredAndExited, .activeAlways, .inVisibleRect],
            owner: self,
            userInfo: nil
        )
        addTrackingArea(area)
    }

    override func mouseEntered(with event: NSEvent) {
        guard isEnabled else { return }
        isHovered = true
        NSCursor.pointingHand.set()
        updateVisualState()
    }

    override func mouseExited(with event: NSEvent) {
        isHovered = false
        isPressed = false
        updateVisualState()
    }

    override func mouseDown(with event: NSEvent) {
        guard isEnabled else { return }
        isPressed = true
        updateVisualState()
    }

    override func mouseUp(with event: NSEvent) {
        guard isEnabled else { return }
        let loc = convert(event.locationInWindow, from: nil)
        let wasPressed = isPressed
        isPressed = false
        updateVisualState()
        if wasPressed && bounds.contains(loc) {
            onTap()
        }
    }

    private func updateVisualState() {
        CATransaction.begin()
        CATransaction.setAnimationDuration(0.12)
        if isPressed {
            bgLayer.backgroundColor = NSColor.white.withAlphaComponent(0.30).cgColor
            borderLayer.borderColor = NSColor.white.withAlphaComponent(0.32).cgColor
        } else if isHovered {
            bgLayer.backgroundColor = NSColor.white.withAlphaComponent(0.24).cgColor
            borderLayer.borderColor = NSColor.white.withAlphaComponent(0.28).cgColor
        } else {
            bgLayer.backgroundColor = NSColor.white.withAlphaComponent(0.16).cgColor
            borderLayer.borderColor = NSColor.white.withAlphaComponent(0.18).cgColor
        }
        CATransaction.commit()
    }
}

@MainActor
final class RecordingOverlayController {
    private static let countdownBarWidth: CGFloat = 158
    private static let recordingBarWidth: CGFloat = 188
    private static let barHeight: CGFloat = 36

    private let recordingRect: NSRect
    private let screenVisibleFrame: NSRect
    private let borderWindow: NSPanel
    private let borderView: RecordingBorderView
    private let controlWindow: NSPanel
    private let controlEffectView: NSVisualEffectView
    private let countdownWindow: NSPanel
    private let countdownView: CountdownBadgeView
    private let timerLabel: NSTextField
    private let dotView: NSView
    private let cancelButton: PillActionButton
    private let stopButton: PillActionButton
    private let recordingCancelButton: CircleCloseButton
    private let onStop: () -> Void
    private let onCancel: () -> Void

    private var timer: Timer?
    private var countdownTimer: Timer?
    private var globalMouseMonitor: Any?
    private var localMouseMonitor: Any?
    private var remainingSeconds = 0
    private var startTime: Date = Date()
    private var blinkState = true
    private var isRecordingActive = false

    init(
        rect: NSRect,
        screen: NSScreen,
        onStop: @escaping () -> Void,
        onCancel: @escaping () -> Void
    ) {
        self.recordingRect = rect
        self.screenVisibleFrame = screen.visibleFrame
        self.onStop = onStop
        self.onCancel = onCancel

        // 1. 选区边缘穿透虚线框（外扩 3pt，不遮挡选区画面且鼠标完全穿透）
        let borderThickness: CGFloat = 2
        let borderFrame = rect.insetBy(dx: -borderThickness - 1, dy: -borderThickness - 1)
        let borderPanel = NSPanel(
            contentRect: borderFrame,
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )
        borderPanel.level = .statusBar
        borderPanel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .ignoresCycle]
        borderPanel.isOpaque = false
        borderPanel.backgroundColor = .clear
        borderPanel.hasShadow = false
        borderPanel.ignoresMouseEvents = true

        let borderView = RecordingBorderView(frame: NSRect(origin: .zero, size: borderFrame.size), lineWidth: borderThickness)
        borderPanel.contentView = borderView
        self.borderView = borderView
        self.borderWindow = borderPanel

        // 2. 选区上方悬浮控制条（倒计时期间显示“取消”，录屏后无缝切换为计时 +“停止”+ 圆形“✕”取消）
        let barWidth = Self.countdownBarWidth
        let barHeight = Self.barHeight
        let barOrigin = Self.computeControlOrigin(for: rect, in: screen.visibleFrame, size: NSSize(width: barWidth, height: barHeight))

        let controlPanel = NSPanel(
            contentRect: NSRect(origin: barOrigin, size: NSSize(width: barWidth, height: barHeight)),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )
        controlPanel.level = .statusBar
        controlPanel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .ignoresCycle]
        controlPanel.isOpaque = false
        controlPanel.backgroundColor = .clear
        controlPanel.hasShadow = true

        let effectView = NSVisualEffectView(frame: NSRect(origin: .zero, size: NSSize(width: barWidth, height: barHeight)))
        effectView.autoresizingMask = [.width, .height]
        effectView.material = .hudWindow
        effectView.blendingMode = .behindWindow
        effectView.state = .active
        effectView.appearance = NSAppearance(named: .darkAqua)
        effectView.wantsLayer = true
        effectView.layer?.cornerRadius = barHeight / 2
        effectView.layer?.masksToBounds = true
        effectView.layer?.backgroundColor = NSColor(srgbRed: 0.10, green: 0.10, blue: 0.12, alpha: 0.52).cgColor
        effectView.layer?.borderWidth = 0.75
        effectView.layer?.borderColor = NSColor.white.withAlphaComponent(0.22).cgColor
        self.controlEffectView = effectView

        let dot = NSView()
        dot.wantsLayer = true
        dot.layer?.backgroundColor = NSColor(srgbRed: 1.0, green: 0.231, blue: 0.188, alpha: 1.0).cgColor
        dot.layer?.cornerRadius = 4
        dot.translatesAutoresizingMaskIntoConstraints = false
        NSLayoutConstraint.activate([
            dot.widthAnchor.constraint(equalToConstant: 8),
            dot.heightAnchor.constraint(equalToConstant: 8)
        ])
        self.dotView = dot

        let timeLabel = NSTextField(labelWithString: "00:00")
        timeLabel.font = NSFont.monospacedDigitSystemFont(ofSize: 13, weight: .semibold)
        timeLabel.textColor = .white
        self.timerLabel = timeLabel

        var cancelAction: (() -> Void)?
        let cancelBtn = PillActionButton(style: .cancel, title: "取消") {
            cancelAction?()
        }
        cancelBtn.translatesAutoresizingMaskIntoConstraints = false
        NSLayoutConstraint.activate([
            cancelBtn.widthAnchor.constraint(equalToConstant: 66),
            cancelBtn.heightAnchor.constraint(equalToConstant: 24)
        ])
        cancelBtn.isHidden = true
        self.cancelButton = cancelBtn

        var stopAction: (() -> Void)?
        let button = PillActionButton(style: .stop, title: "停止") {
            stopAction?()
        }
        button.translatesAutoresizingMaskIntoConstraints = false
        NSLayoutConstraint.activate([
            button.widthAnchor.constraint(equalToConstant: 66),
            button.heightAnchor.constraint(equalToConstant: 24)
        ])
        self.stopButton = button

        let closeBtn = CircleCloseButton(diameter: 24) {
            cancelAction?()
        }
        closeBtn.translatesAutoresizingMaskIntoConstraints = false
        NSLayoutConstraint.activate([
            closeBtn.widthAnchor.constraint(equalToConstant: 24),
            closeBtn.heightAnchor.constraint(equalToConstant: 24)
        ])
        closeBtn.isHidden = true
        self.recordingCancelButton = closeBtn

        let stack = NSStackView(views: [dot, timeLabel, cancelBtn, button, closeBtn])
        stack.orientation = .horizontal
        stack.alignment = .centerY
        stack.spacing = 8
        stack.setCustomSpacing(6, after: button)
        stack.translatesAutoresizingMaskIntoConstraints = false

        effectView.addSubview(stack)
        NSLayoutConstraint.activate([
            stack.centerXAnchor.constraint(equalTo: effectView.centerXAnchor, constant: 1),
            stack.centerYAnchor.constraint(equalTo: effectView.centerYAnchor)
        ])

        controlPanel.contentView = effectView
        self.controlWindow = controlPanel

        // 3. 选区中央倒计时浮窗（鼠标穿透，不阻挡用户操作目标窗口）
        let badgeSide: CGFloat = 104
        let badgeSize = NSSize(width: badgeSide, height: badgeSide)
        let badgeOrigin = Self.computeCountdownOrigin(for: rect, in: screen.visibleFrame, size: badgeSize)
        let countdownPanel = NSPanel(
            contentRect: NSRect(origin: badgeOrigin, size: badgeSize),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )
        countdownPanel.level = .statusBar
        countdownPanel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .ignoresCycle]
        countdownPanel.isOpaque = false
        countdownPanel.backgroundColor = .clear
        countdownPanel.hasShadow = true
        countdownPanel.ignoresMouseEvents = true

        let badgeView = CountdownBadgeView(frame: NSRect(origin: .zero, size: badgeSize))
        countdownPanel.contentView = badgeView
        self.countdownView = badgeView
        self.countdownWindow = countdownPanel

        cancelAction = { [weak self] in
            self?.onCancel()
        }
        stopAction = { [weak self] in
            self?.onStop()
        }
    }

    func startCountdown(seconds: Int = 3, onFinish: @escaping () -> Void) {
        stopTimers()
        isRecordingActive = false
        remainingSeconds = max(1, seconds)

        dotView.alphaValue = 1.0
        dotView.layer?.backgroundColor = NSColor(srgbRed: 1.0, green: 0.624, blue: 0.039, alpha: 1.0).cgColor
        timerLabel.stringValue = "准备 \(remainingSeconds)"
        cancelButton.isHidden = false
        stopButton.isHidden = true
        recordingCancelButton.isHidden = true
        updateControlBarWidth(Self.countdownBarWidth)

        countdownWindow.alphaValue = 0.0
        countdownView.update(number: remainingSeconds, animated: false)

        borderWindow.orderFrontRegardless()
        controlWindow.orderFrontRegardless()
        countdownWindow.orderFrontRegardless()
        startMouseMonitoring()

        NSAnimationContext.runAnimationGroup { ctx in
            ctx.duration = 0.16
            countdownWindow.animator().alphaValue = 1.0
        }

        countdownTimer = Timer.scheduledTimer(withTimeInterval: 1.0, repeats: true) { [weak self] _ in
            Task { @MainActor [weak self] in
                guard let self else { return }
                self.remainingSeconds -= 1
                if self.remainingSeconds > 0 {
                    self.timerLabel.stringValue = "准备 \(self.remainingSeconds)"
                    self.countdownView.update(number: self.remainingSeconds, animated: true)
                } else {
                    self.countdownTimer?.invalidate()
                    self.countdownTimer = nil
                    self.countdownWindow.orderOut(nil)
                    onFinish()
                }
            }
        }
    }

    func beginRecording() {
        stopTimers()
        countdownWindow.orderOut(nil)

        isRecordingActive = true
        startTime = Date()
        blinkState = true
        dotView.alphaValue = 1.0
        dotView.layer?.backgroundColor = NSColor(srgbRed: 1.0, green: 0.231, blue: 0.188, alpha: 1.0).cgColor
        timerLabel.stringValue = "00:00"
        cancelButton.isHidden = true
        stopButton.isHidden = false
        recordingCancelButton.isHidden = false
        recordingCancelButton.setEnabled(true)
        updateControlBarWidth(Self.recordingBarWidth)

        borderWindow.orderFrontRegardless()
        controlWindow.orderFrontRegardless()
        startMouseMonitoring()

        timer = Timer.scheduledTimer(withTimeInterval: 0.5, repeats: true) { [weak self] _ in
            Task { @MainActor [weak self] in
                self?.tick()
            }
        }
    }

    func setFinalizing() {
        isRecordingActive = false
        stopTimers()
        stopButton.setTitle("保存中", enabled: false)
        recordingCancelButton.setEnabled(false)
    }

    private func updateControlBarWidth(_ width: CGFloat) {
        let size = NSSize(width: width, height: Self.barHeight)
        let origin = Self.computeControlOrigin(for: recordingRect, in: screenVisibleFrame, size: size)
        controlWindow.setFrame(NSRect(origin: origin, size: size), display: true)
        controlEffectView.frame = NSRect(origin: .zero, size: size)
    }

    func close() {
        isRecordingActive = false
        stopTimers()
        stopMouseMonitoring()
        countdownWindow.orderOut(nil)
        borderWindow.orderOut(nil)
        controlWindow.orderOut(nil)
    }

    private func startMouseMonitoring() {
        updateBorderColorForCurrentMouse(animated: false)
        guard globalMouseMonitor == nil, localMouseMonitor == nil else { return }

        let mask: NSEvent.EventTypeMask = [
            .mouseMoved,
            .leftMouseDragged,
            .rightMouseDragged,
            .otherMouseDragged,
            .leftMouseDown
        ]
        globalMouseMonitor = NSEvent.addGlobalMonitorForEvents(matching: mask) { [weak self] event in
            let isLeftDown = (event.type == .leftMouseDown)
            Task { @MainActor [weak self] in
                guard let self else { return }
                if isLeftDown {
                    self.handleOutsideMouseDown()
                } else {
                    self.updateBorderColorForCurrentMouse(animated: true)
                }
            }
        }
        localMouseMonitor = NSEvent.addLocalMonitorForEvents(matching: mask) { [weak self] event in
            let isLeftDown = (event.type == .leftMouseDown)
            Task { @MainActor [weak self] in
                guard let self else { return }
                if isLeftDown {
                    self.handleOutsideMouseDown()
                } else {
                    self.updateBorderColorForCurrentMouse(animated: true)
                }
            }
            return event
        }
    }

    private func stopMouseMonitoring() {
        if let monitor = globalMouseMonitor {
            NSEvent.removeMonitor(monitor)
            globalMouseMonitor = nil
        }
        if let monitor = localMouseMonitor {
            NSEvent.removeMonitor(monitor)
            localMouseMonitor = nil
        }
    }

    private func isPointInOutsideSaveArea(_ point: NSPoint) -> Bool {
        guard !recordingRect.contains(point) else { return false }
        guard !controlWindow.frame.contains(point) else { return false }
        let isInsideOwnInteractiveWindow = NSApp.windows.contains {
            $0.isVisible && !$0.ignoresMouseEvents && $0.frame.contains(point)
        }
        return !isInsideOwnInteractiveWindow
    }

    private func handleOutsideMouseDown() {
        guard isRecordingActive else { return }
        guard isPointInOutsideSaveArea(NSEvent.mouseLocation) else { return }
        onStop()
    }

    private func updateBorderColorForCurrentMouse(animated: Bool) {
        let isOutside = isPointInOutsideSaveArea(NSEvent.mouseLocation)
        borderView.setOutside(isOutside, animated: animated)
    }

    private func stopTimers() {
        countdownTimer?.invalidate()
        countdownTimer = nil
        timer?.invalidate()
        timer = nil
    }

    private func tick() {
        let elapsed = max(0, Int(Date().timeIntervalSince(startTime)))
        let minutes = elapsed / 60
        let seconds = elapsed % 60
        timerLabel.stringValue = String(format: "%02d:%02d", minutes, seconds)

        blinkState.toggle()
        NSAnimationContext.runAnimationGroup { ctx in
            ctx.duration = 0.25
            dotView.animator().alphaValue = blinkState ? 1.0 : 0.30
        }
    }

    private static func computeControlOrigin(for rect: NSRect, in visibleFrame: NSRect, size: NSSize) -> NSPoint {
        let margin: CGFloat = 10
        var x = rect.midX - size.width / 2
        x = min(max(x, visibleFrame.minX + 8), visibleFrame.maxX - size.width - 8)

        // 优先放在选区正上方
        var y = rect.maxY + margin
        if y + size.height > visibleFrame.maxY - 4 {
            let belowY = rect.minY - size.height - margin
            if belowY >= visibleFrame.minY + 4 {
                y = belowY
            } else {
                y = visibleFrame.maxY - size.height - 12
            }
        }
        return NSPoint(x: x, y: y)
    }

    private static func computeCountdownOrigin(for rect: NSRect, in visibleFrame: NSRect, size: NSSize) -> NSPoint {
        let margin: CGFloat = 12
        var x = rect.midX - size.width / 2
        var y = rect.midY - size.height / 2
        x = min(max(x, visibleFrame.minX + margin), visibleFrame.maxX - size.width - margin)
        y = min(max(y, visibleFrame.minY + margin), visibleFrame.maxY - size.height - margin)
        return NSPoint(x: x, y: y)
    }
}

@MainActor
private final class CountdownState: ObservableObject {
    @Published var value: Int = 3
}

private struct CountdownNumberView: View {
    @ObservedObject var state: CountdownState

    var body: some View {
        Text("\(state.value)")
            .font(.system(size: 58, weight: .semibold).monospacedDigit())
            .foregroundStyle(.white)
            .contentTransition(.numericText(countsDown: true))
            .frame(maxWidth: .infinity, maxHeight: .infinity)
    }
}

@MainActor
private final class CountdownBadgeView: NSView {
    private let effectView = NSVisualEffectView()
    private let state = CountdownState()
    private let hostingView: NSHostingView<CountdownNumberView>

    override init(frame: NSRect) {
        self.hostingView = NSHostingView(rootView: CountdownNumberView(state: state))
        super.init(frame: frame)
        wantsLayer = true

        let radius = min(frame.width, frame.height) / 2
        effectView.frame = bounds
        effectView.autoresizingMask = [.width, .height]
        effectView.material = .hudWindow
        effectView.blendingMode = .behindWindow
        effectView.state = .active
        effectView.appearance = NSAppearance(named: .darkAqua)
        effectView.wantsLayer = true
        effectView.layer?.cornerRadius = radius
        effectView.layer?.masksToBounds = true
        effectView.layer?.backgroundColor = NSColor(srgbRed: 0.10, green: 0.10, blue: 0.12, alpha: 0.56).cgColor
        effectView.layer?.borderWidth = 0.75
        effectView.layer?.borderColor = NSColor.white.withAlphaComponent(0.24).cgColor
        addSubview(effectView)

        hostingView.frame = bounds
        hostingView.autoresizingMask = [.width, .height]
        hostingView.wantsLayer = true
        hostingView.layer?.backgroundColor = NSColor.clear.cgColor
        effectView.addSubview(hostingView)
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) {
        fatalError("init(coder:) has not been implemented")
    }

    func update(number: Int, animated: Bool) {
        if animated {
            withAnimation(.smooth(duration: 0.36)) {
                state.value = number
            }
        } else {
            state.value = number
        }
    }
}

private final class RecordingBorderView: NSView {
    private static let insideColor = NSColor(srgbRed: 1.0, green: 0.231, blue: 0.188, alpha: 0.92).cgColor
    private static let outsideColor = NSColor(srgbRed: 0.188, green: 0.820, blue: 0.345, alpha: 0.92).cgColor

    private let shapeLayer = CAShapeLayer()
    private var isOutside = false

    init(frame: NSRect, lineWidth: CGFloat) {
        super.init(frame: frame)
        wantsLayer = true

        shapeLayer.frame = bounds
        shapeLayer.path = CGPath(rect: bounds.insetBy(dx: lineWidth / 2, dy: lineWidth / 2), transform: nil)
        shapeLayer.fillColor = nil
        shapeLayer.strokeColor = Self.insideColor
        shapeLayer.lineWidth = lineWidth
        shapeLayer.lineDashPattern = [6, 4]
        layer?.addSublayer(shapeLayer)
    }

    func setOutside(_ outside: Bool, animated: Bool) {
        guard outside != isOutside else { return }
        isOutside = outside

        CATransaction.begin()
        CATransaction.setDisableActions(!animated)
        if animated {
            CATransaction.setAnimationDuration(0.15)
        }
        shapeLayer.strokeColor = outside ? Self.outsideColor : Self.insideColor
        CATransaction.commit()
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) {
        fatalError("init(coder:) has not been implemented")
    }
}
