import AppKit

@MainActor
final class ToastHUD {
    static let shared = ToastHUD()

    private var panel: NSPanel?
    private var dismissWorkItem: DispatchWorkItem?

    private init() {}

    func show(
        message: String,
        on screen: NSScreen? = NSScreen.main,
        anchorRect: NSRect? = nil,
        playSound: Bool = true
    ) {
        dismissWorkItem?.cancel()
        panel?.orderOut(nil)

        if playSound {
            NSSound(named: NSSound.Name("Pop"))?.play()
        }

        let targetScreen = screen ?? NSScreen.main ?? NSScreen.screens.first

        let label = NSTextField(labelWithString: message)
        label.font = NSFont.systemFont(ofSize: 13, weight: .medium)
        label.textColor = .labelColor
        label.sizeToFit()

        let hudWidth = max(176, ceil(label.frame.width) + 56)
        let hudHeight: CGFloat = 42

        let origin: NSPoint
        if let anchorRect {
            var x = anchorRect.midX - hudWidth / 2
            var y = anchorRect.midY - hudHeight / 2
            if let bounds = targetScreen?.visibleFrame {
                let margin: CGFloat = 12
                x = min(max(x, bounds.minX + margin), bounds.maxX - hudWidth - margin)
                y = min(max(y, bounds.minY + margin), bounds.maxY - hudHeight - margin)
            }
            origin = NSPoint(x: x, y: y)
        } else if let frame = targetScreen?.visibleFrame {
            origin = NSPoint(
                x: frame.midX - hudWidth / 2,
                y: frame.minY + 96
            )
        } else {
            origin = NSPoint(x: 400, y: 120)
        }

        let panel = NSPanel(
            contentRect: NSRect(origin: origin, size: NSSize(width: hudWidth, height: hudHeight)),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )
        panel.level = .statusBar
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .ignoresCycle]
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = true
        panel.ignoresMouseEvents = true
        panel.alphaValue = 0

        let effectView = NSVisualEffectView(frame: NSRect(origin: .zero, size: NSSize(width: hudWidth, height: hudHeight)))
        effectView.material = .hudWindow
        effectView.blendingMode = .behindWindow
        effectView.state = .active
        effectView.wantsLayer = true
        effectView.layer?.cornerRadius = 12
        effectView.layer?.masksToBounds = true

        let stack = NSStackView()
        stack.orientation = .horizontal
        stack.alignment = .centerY
        stack.spacing = 7
        stack.translatesAutoresizingMaskIntoConstraints = false

        if let iconImage = NSImage(systemSymbolName: "checkmark.circle.fill", accessibilityDescription: nil) {
            let config = NSImage.SymbolConfiguration(pointSize: 15, weight: .semibold)
            let imageView = NSImageView(image: iconImage.withSymbolConfiguration(config) ?? iconImage)
            imageView.contentTintColor = .systemGreen
            stack.addArrangedSubview(imageView)
        }

        stack.addArrangedSubview(label)

        effectView.addSubview(stack)
        NSLayoutConstraint.activate([
            stack.centerXAnchor.constraint(equalTo: effectView.centerXAnchor),
            stack.centerYAnchor.constraint(equalTo: effectView.centerYAnchor)
        ])

        panel.contentView = effectView
        panel.orderFrontRegardless()
        self.panel = panel

        NSAnimationContext.runAnimationGroup { context in
            context.duration = 0.15
            panel.animator().alphaValue = 1.0
        }

        let workItem = DispatchWorkItem { [weak self, weak panel] in
            guard let panel else { return }
            NSAnimationContext.runAnimationGroup({ context in
                context.duration = 0.25
                panel.animator().alphaValue = 0.0
            }, completionHandler: {
                Task { @MainActor in
                    panel.orderOut(nil)
                    if self?.panel === panel {
                        self?.panel = nil
                    }
                }
            })
        }
        dismissWorkItem = workItem
        DispatchQueue.main.asyncAfter(deadline: .now() + 1.4, execute: workItem)
    }
}
