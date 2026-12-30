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

    /// 按 Z-order（从前到后）获取目标显示器上可见应用窗口的局部坐标列表（用于悬停自动吸附）
    static func visibleWindowRects(on screen: NSScreen) -> [NSRect] {
        guard let infoList = CGWindowListCopyWindowInfo(
            [.optionOnScreenOnly, .excludeDesktopElements],
            kCGNullWindowID
        ) as? [[String: Any]] else {
            return []
        }

        let selfPID = ProcessInfo.processInfo.processIdentifier
        // Quartz 全局坐标以主屏（screens[0]）左上角为原点、Y 轴向下；AppKit 以主屏左下角为原点、Y 轴向上
        let primaryHeight = NSScreen.screens.first?.frame.height ?? screen.frame.height
        let screenFrame = screen.frame

        var result: [NSRect] = []
        for info in infoList {
            if let ownerPID = info[kCGWindowOwnerPID as String] as? pid_t, ownerPID == selfPID {
                continue
            }
            // 仅保留标准应用窗口层级（排除菜单栏、Dock、桌面与系统覆盖层）
            guard let layer = info[kCGWindowLayer as String] as? Int, layer == 0 else {
                continue
            }
            if let alpha = info[kCGWindowAlpha as String] as? Double, alpha <= 0.01 {
                continue
            }
            guard let boundsDict = info[kCGWindowBounds as String] as? NSDictionary,
                  let cgRect = CGRect(dictionaryRepresentation: boundsDict),
                  cgRect.width >= 40, cgRect.height >= 40 else {
                continue
            }

            let cocoaRect = NSRect(
                x: cgRect.origin.x,
                y: primaryHeight - (cgRect.origin.y + cgRect.size.height),
                width: cgRect.size.width,
                height: cgRect.size.height
            )
            let clipped = cocoaRect.intersection(screenFrame)
            guard !clipped.isEmpty, clipped.width >= 24, clipped.height >= 24 else {
                continue
            }

            let localRect = NSRect(
                x: clipped.minX - screenFrame.minX,
                y: clipped.minY - screenFrame.minY,
                width: clipped.width,
                height: clipped.height
            )
            result.append(localRect)
        }
        return result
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
