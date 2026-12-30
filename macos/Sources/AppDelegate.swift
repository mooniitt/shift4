import AppKit

@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate {
    private var statusItem: NSStatusItem!
    private var hotKeyManager: HotKeyManager!
    private var toggleHotKeyItem: NSMenuItem!
    private var overlayWindow: SelectionOverlayWindow?
    private var isCapturing = false

    // MP4 视频录制状态
    private enum RecordingState {
        case idle
        case countingDown
        case recording
        case stopping
    }

    private var videoRecorder: VideoRecorderService?
    private var recordingOverlay: RecordingOverlayController?
    private var recordingState: RecordingState = .idle
    private var recordingRect: NSRect = .zero
    private var recordingScreen: NSScreen?
    private var recordingWindowTarget: WindowRecordingTarget?

    func applicationDidFinishLaunching(_ notification: Notification) {
        setupStatusBar()

        hotKeyManager = HotKeyManager { [weak self] in
            self?.triggerCapture()
        }
        hotKeyManager.register()
        updateHotKeyMenuTitle()

        if !ScreenCaptureService.hasPermission() {
            ScreenCaptureService.requestPermission()
        } else {
            ScreenCaptureService.warmup()
        }

        NotificationCenter.default.addObserver(
            forName: NSApplication.didChangeScreenParametersNotification,
            object: nil,
            queue: .main
        ) { _ in
            Task { @MainActor in
                ScreenCaptureService.invalidateCache()
                ScreenCaptureService.warmup()
            }
        }
    }

    private func setupStatusBar() {
        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        updateStatusIcon(state: .idle)

        let menu = NSMenu()

        let captureItem = NSMenuItem(
            title: "框选截屏 / 录屏 (Shift+4)",
            action: #selector(captureMenuClicked),
            keyEquivalent: ""
        )
        captureItem.target = self
        menu.addItem(captureItem)

        menu.addItem(.separator())

        toggleHotKeyItem = NSMenuItem(
            title: "启用快捷键 Shift+4",
            action: #selector(toggleHotKeyClicked),
            keyEquivalent: ""
        )
        toggleHotKeyItem.target = self
        menu.addItem(toggleHotKeyItem)

        let permissionItem = NSMenuItem(
            title: "打开屏幕录制权限设置…",
            action: #selector(openScreenRecordingSettings),
            keyEquivalent: ""
        )
        permissionItem.target = self
        menu.addItem(permissionItem)

        menu.addItem(.separator())

        let quitItem = NSMenuItem(
            title: "退出 Shift4",
            action: #selector(quitClicked),
            keyEquivalent: "q"
        )
        quitItem.target = self
        menu.addItem(quitItem)

        statusItem.menu = menu
    }

    private func updateStatusIcon(state: RecordingState) {
        guard let button = statusItem.button else { return }
        switch state {
        case .countingDown:
            if let image = NSImage(systemSymbolName: "record.circle.fill", accessibilityDescription: "即将开始录制") {
                image.isTemplate = false
                button.image = image
                button.contentTintColor = .systemOrange
            }
            button.toolTip = "Shift4 倒计时中（点击取消或按 Shift+4 取消）"
        case .recording, .stopping:
            if let image = NSImage(systemSymbolName: "record.circle.fill", accessibilityDescription: "正在录制视频") {
                image.isTemplate = false
                button.image = image
                button.contentTintColor = .systemRed
            }
            button.toolTip = "Shift4 正在录制视频（点击停止按钮或按 Shift+4 停止）"
        case .idle:
            if let image = NSImage(systemSymbolName: "camera.viewfinder", accessibilityDescription: "Shift4 截屏") {
                image.isTemplate = true
                button.image = image
                button.contentTintColor = nil
            } else {
                button.title = "S4"
            }
            button.toolTip = "Shift4 极简截屏与录屏 (Shift+4)"
        }
    }

    private func updateHotKeyMenuTitle() {
        toggleHotKeyItem.state = hotKeyManager.isEnabled ? .on : .off
        toggleHotKeyItem.title = hotKeyManager.isEnabled
            ? "快捷键 Shift+4：已启用（点击暂停）"
            : "快捷键 Shift+4：已暂停（点击恢复）"
    }

    @objc private func captureMenuClicked() {
        switch recordingState {
        case .countingDown:
            cancelRecording()
            return
        case .recording:
            stopRecording()
            return
        case .stopping:
            return
        case .idle:
            break
        }
        // 菜单栏点击时稍等 120ms，确保菜单收起后再定格画面
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.12) { [weak self] in
            self?.triggerCapture()
        }
    }

    @objc private func toggleHotKeyClicked() {
        let enabled = hotKeyManager.toggle()
        updateHotKeyMenuTitle()
        ToastHUD.shared.show(
            message: enabled ? "Shift+4 快捷键已恢复" : "Shift+4 快捷键已暂停",
            on: screenAtMouseLocation(),
            playSound: false
        )
    }

    @objc private func openScreenRecordingSettings() {
        if let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_ScreenCapture") {
            NSWorkspace.shared.open(url)
        }
    }

    @objc private func quitClicked() {
        NSApp.terminate(nil)
    }

    private func screenAtMouseLocation() -> NSScreen {
        let mouseLocation = NSEvent.mouseLocation
        return NSScreen.screens.first(where: { NSMouseInRect(mouseLocation, $0.frame, false) })
            ?? NSScreen.main
            ?? NSScreen.screens[0]
    }

    private func triggerCapture() {
        // 倒计时中按 Shift+4 取消录制；正在录制时按 Shift+4 直接停止录制
        switch recordingState {
        case .countingDown:
            cancelRecording()
            return
        case .recording:
            stopRecording()
            return
        case .stopping:
            return
        case .idle:
            break
        }

        if isCapturing {
            cancelCapture()
            return
        }

        let targetScreen = screenAtMouseLocation()
        isCapturing = true

        Task { @MainActor [weak self] in
            guard let self else { return }
            do {
                let windowCandidates = ScreenCaptureService.visibleWindowCandidates(on: targetScreen)
                let capturedImage = try await ScreenCaptureService.captureScreen(targetScreen)
                let overlay = SelectionOverlayWindow(
                    screen: targetScreen,
                    capturedImage: capturedImage,
                    windowCandidates: windowCandidates,
                    onComplete: { [weak self] croppedImage, captureRect in
                        self?.finishCapture(with: croppedImage, in: captureRect, on: targetScreen)
                    },
                    onStartRecording: { [weak self] globalRect, windowTarget in
                        self?.startRecording(in: globalRect, on: targetScreen, windowTarget: windowTarget)
                    },
                    onCancel: { [weak self] in
                        self?.cancelCapture()
                    }
                )
                self.overlayWindow = overlay
                overlay.show()
            } catch ScreenCaptureError.noPermission {
                self.isCapturing = false
                self.showPermissionAlert()
            } catch {
                self.isCapturing = false
                ToastHUD.shared.show(message: "截屏失败，请检查权限", on: targetScreen, playSound: false)
            }
        }
    }

    private func startRecording(in globalRect: NSRect, on screen: NSScreen, windowTarget: WindowRecordingTarget?) {
        closeOverlay()
        guard recordingState == .idle else { return }

        recordingState = .countingDown
        recordingRect = globalRect
        recordingScreen = screen
        recordingWindowTarget = windowTarget
        updateStatusIcon(state: .countingDown)

        let overlay = RecordingOverlayController(
            rect: globalRect,
            screen: screen,
            onStop: { [weak self] in
                self?.stopRecording()
            },
            onCancel: { [weak self] in
                self?.cancelRecording()
            }
        )
        self.recordingOverlay = overlay
        overlay.startCountdown(seconds: 3) { [weak self] in
            self?.beginActualRecording()
        }
    }

    private func cancelRecording() {
        switch recordingState {
        case .countingDown:
            cleanupRecordingUI()
        case .recording:
            let recorder = videoRecorder
            let targetRect = recordingRect
            let targetScreen = recordingScreen ?? screenAtMouseLocation()
            cleanupRecordingUI()

            Task { @MainActor in
                await recorder?.cancelRecording()
                ToastHUD.shared.show(
                    message: "已取消录屏",
                    on: targetScreen,
                    anchorRect: targetRect,
                    playSound: false
                )
            }
        case .idle, .stopping:
            break
        }
    }

    private func beginActualRecording() {
        guard recordingState == .countingDown, let screen = recordingScreen else { return }

        recordingState = .recording
        updateStatusIcon(state: .recording)
        recordingOverlay?.beginRecording()

        let recorder = VideoRecorderService()
        self.videoRecorder = recorder
        let rect = recordingRect
        let windowTarget = recordingWindowTarget

        Task { @MainActor [weak self] in
            guard let self else { return }
            do {
                try await recorder.startRecording(screen: screen, globalRect: rect, windowTarget: windowTarget)
                // 若在异步启动期间用户已停止或取消录制，安全丢弃流与临时文件
                if self.recordingState != .recording || self.videoRecorder !== recorder {
                    await recorder.cancelRecording()
                }
            } catch {
                guard self.videoRecorder === recorder else { return }
                self.cleanupRecordingUI()
                ToastHUD.shared.show(
                    message: "录屏启动失败：\(error.localizedDescription)",
                    on: screen,
                    anchorRect: rect,
                    playSound: false
                )
            }
        }
    }

    private func stopRecording() {
        guard recordingState == .recording else { return }
        recordingState = .stopping
        updateStatusIcon(state: .stopping)
        recordingOverlay?.setFinalizing()

        let recorder = videoRecorder
        let targetRect = recordingRect
        let targetScreen = recordingScreen ?? screenAtMouseLocation()

        Task { @MainActor [weak self] in
            guard let self else { return }
            do {
                guard let recorder else { throw VideoRecorderError.finalizeFailed }
                let videoURL = try await recorder.stopRecording()
                self.cleanupRecordingUI()

                let copied = self.copyFileToClipboard(url: videoURL)
                let msg = copied ? "视频已复制并保存到桌面" : "视频已保存到桌面"
                ToastHUD.shared.show(message: msg, on: targetScreen, anchorRect: targetRect, playSound: true)
            } catch {
                self.cleanupRecordingUI()
                ToastHUD.shared.show(
                    message: error.localizedDescription,
                    on: targetScreen,
                    anchorRect: targetRect,
                    playSound: false
                )
            }
        }
    }

    private func cleanupRecordingUI() {
        recordingOverlay?.close()
        recordingOverlay = nil
        videoRecorder = nil
        recordingScreen = nil
        recordingWindowTarget = nil
        recordingState = .idle
        updateStatusIcon(state: .idle)
    }

    private func finishCapture(with image: CGImage, in captureRect: NSRect, on screen: NSScreen) {
        closeOverlay()
        if copyImageToClipboard(image) {
            ToastHUD.shared.show(message: "已复制到剪贴板", on: screen, anchorRect: captureRect, playSound: true)
        } else {
            ToastHUD.shared.show(message: "写入剪贴板失败", on: screen, anchorRect: captureRect, playSound: false)
        }
    }

    private func cancelCapture() {
        closeOverlay()
    }

    private func closeOverlay() {
        overlayWindow?.orderOut(nil)
        overlayWindow = nil
        isCapturing = false
        NSCursor.arrow.set()
    }

    private func copyImageToClipboard(_ cgImage: CGImage) -> Bool {
        let bitmapRep = NSBitmapImageRep(cgImage: cgImage)
        guard let pngData = bitmapRep.representation(using: .png, properties: [:]) else {
            return false
        }

        let pasteboard = NSPasteboard.general
        pasteboard.clearContents()
        return pasteboard.setData(pngData, forType: .png)
    }

    private func copyFileToClipboard(url: URL) -> Bool {
        let pasteboard = NSPasteboard.general
        pasteboard.clearContents()
        return pasteboard.writeObjects([url as NSURL])
    }

    private func showPermissionAlert() {
        NSApp.activate(ignoringOtherApps: true)
        let alert = NSAlert()
        alert.messageText = "需要“屏幕录制”权限"
        alert.informativeText = "请在「系统设置 → 隐私与安全性 → 屏幕录制」中允许 Shift4，授权后重新触发截屏即可。"
        alert.alertStyle = .informational
        alert.addButton(withTitle: "打开系统设置")
        alert.addButton(withTitle: "稍后")

        if alert.runModal() == .alertFirstButtonReturn {
            openScreenRecordingSettings()
        }
    }
}
