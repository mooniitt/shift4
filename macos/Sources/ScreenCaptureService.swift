import AppKit
import CoreGraphics
import ScreenCaptureKit

enum ScreenCaptureError: LocalizedError {
    case displayNotFound
    case noPermission

    var errorDescription: String? {
        switch self {
        case .displayNotFound:
            return "未找到当前鼠标所在的显示器。"
        case .noPermission:
            return "缺少屏幕录制权限，请在系统设置中授权 Shift4。"
        }
    }
}

@MainActor
enum ScreenCaptureService {
    private static var cachedDisplays: [CGDirectDisplayID: SCDisplay] = [:]

    static func hasPermission() -> Bool {
        CGPreflightScreenCaptureAccess()
    }

    @discardableResult
    static func requestPermission() -> Bool {
        CGRequestScreenCaptureAccess()
    }

    static func invalidateCache() {
        cachedDisplays.removeAll()
    }

    /// 启动时后台预热显示器列表，消除首次截屏的枚举延迟
    static func warmup() {
        guard hasPermission() else { return }
        Task { @MainActor in
            _ = try? await refreshDisplayCache()
        }
    }

    private static func refreshDisplayCache() async throws -> [CGDirectDisplayID: SCDisplay] {
        let content = try await SCShareableContent.excludingDesktopWindows(true, onScreenWindowsOnly: true)
        var map: [CGDirectDisplayID: SCDisplay] = [:]
        for display in content.displays {
            map[display.displayID] = display
        }
        cachedDisplays = map
        return map
    }

    static func captureScreen(_ screen: NSScreen) async throws -> CGImage {
        guard hasPermission() else {
            requestPermission()
            throw ScreenCaptureError.noPermission
        }

        guard let screenNumber = screen.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? CGDirectDisplayID else {
            throw ScreenCaptureError.displayNotFound
        }

        let scDisplay: SCDisplay
        if let cached = cachedDisplays[screenNumber] {
            scDisplay = cached
        } else {
            let map = try await refreshDisplayCache()
            guard let found = map[screenNumber] else {
                throw ScreenCaptureError.displayNotFound
            }
            scDisplay = found
        }

        do {
            return try await capture(display: scDisplay, screen: screen)
        } catch {
            // 若缓存的 SCDisplay 失效（如刚拔插外接屏），刷新缓存重试一次
            let map = try await refreshDisplayCache()
            guard let freshDisplay = map[screenNumber] else {
                throw ScreenCaptureError.displayNotFound
            }
            return try await capture(display: freshDisplay, screen: screen)
        }
    }

    private static func capture(display: SCDisplay, screen: NSScreen) async throws -> CGImage {
        let filter = SCContentFilter(display: display, excludingWindows: [])
        let config = SCStreamConfiguration()
        config.width = Int(screen.frame.width * screen.backingScaleFactor)
        config.height = Int(screen.frame.height * screen.backingScaleFactor)
        config.scalesToFit = true
        config.showsCursor = false
        config.pixelFormat = kCVPixelFormatType_32BGRA
        config.captureResolution = .best

        return try await SCScreenshotManager.captureImage(contentFilter: filter, configuration: config)
    }
}
