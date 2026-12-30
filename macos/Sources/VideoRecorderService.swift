import AVFoundation
import AppKit
import CoreGraphics
import CoreMedia
import CoreVideo
import ScreenCaptureKit

enum VideoRecorderError: LocalizedError {
    case displayNotFound
    case noPermission
    case writerSetupFailed
    case noFramesCaptured
    case finalizeFailed

    var errorDescription: String? {
        switch self {
        case .displayNotFound:
            return "未找到目标显示器"
        case .noPermission:
            return "缺少屏幕录制权限"
        case .writerSetupFailed:
            return "无法初始化视频编码器"
        case .noFramesCaptured:
            return "录制时间过短，未捕获到画面"
        case .finalizeFailed:
            return "视频保存失败"
        }
    }
}

private final class VideoStreamWriter: NSObject, SCStreamOutput, @unchecked Sendable {
    private let writeQueue = DispatchQueue(label: "com.shift4.video.writer", qos: .userInitiated)
    private let outputURL: URL
    private let assetWriter: AVAssetWriter
    private let videoInput: AVAssetWriterInput
    private let pixelBufferAdaptor: AVAssetWriterInputPixelBufferAdaptor

    private var sessionStarted = false
    private var firstPTS: CMTime = .invalid
    private var lastPTS: CMTime = .invalid
    private var writtenFrameCount = 0
    private var isStopped = false

    init(outputURL: URL, width: Int, height: Int) throws {
        self.outputURL = outputURL
        try? FileManager.default.removeItem(at: outputURL)

        let writer = try AVAssetWriter(outputURL: outputURL, fileType: .mp4)

        // 根据像素量自适应高质量码率（2Mbps ~ 16Mbps），保证文字锐利清晰
        let estimatedBitRate = min(max(width * height * 6, 2_000_000), 16_000_000)
        let videoSettings: [String: Any] = [
            AVVideoCodecKey: AVVideoCodecType.h264,
            AVVideoWidthKey: width,
            AVVideoHeightKey: height,
            AVVideoCompressionPropertiesKey: [
                AVVideoAverageBitRateKey: estimatedBitRate,
                AVVideoProfileLevelKey: AVVideoProfileLevelH264HighAutoLevel,
                AVVideoMaxKeyFrameIntervalKey: 60
            ]
        ]

        let input = AVAssetWriterInput(mediaType: .video, outputSettings: videoSettings)
        input.expectsMediaDataInRealTime = true

        let sourcePixelBufferAttributes: [String: Any] = [
            kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_32BGRA,
            kCVPixelBufferWidthKey as String: width,
            kCVPixelBufferHeightKey as String: height
        ]
        let adaptor = AVAssetWriterInputPixelBufferAdaptor(
            assetWriterInput: input,
            sourcePixelBufferAttributes: sourcePixelBufferAttributes
        )

        guard writer.canAdd(input) else {
            throw VideoRecorderError.writerSetupFailed
        }
        writer.add(input)

        guard writer.startWriting() else {
            throw VideoRecorderError.writerSetupFailed
        }

        self.assetWriter = writer
        self.videoInput = input
        self.pixelBufferAdaptor = adaptor
        super.init()
    }

    func stream(
        _ stream: SCStream,
        didOutputSampleBuffer sampleBuffer: CMSampleBuffer,
        of type: SCStreamOutputType
    ) {
        guard type == .screen, CMSampleBufferIsValid(sampleBuffer) else { return }

        // 仅写入完整有效帧，过滤 SCStream 空闲/空白状态帧
        if let attachments = CMSampleBufferGetSampleAttachmentsArray(sampleBuffer, createIfNecessary: false) as? [[SCStreamFrameInfo: Any]],
           let statusRaw = attachments.first?[.status] as? Int,
           let status = SCFrameStatus(rawValue: statusRaw),
           status != .complete {
            return
        }

        guard let pixelBuffer = CMSampleBufferGetImageBuffer(sampleBuffer) else { return }
        let pts = CMSampleBufferGetPresentationTimeStamp(sampleBuffer)
        guard pts.isValid else { return }

        writeQueue.sync {
            guard !isStopped, assetWriter.status == .writing else { return }

            if !sessionStarted {
                firstPTS = pts
                assetWriter.startSession(atSourceTime: .zero)
                sessionStarted = true
            }

            let relativePTS = CMTimeSubtract(pts, firstPTS)
            guard relativePTS >= .zero else { return }
            if lastPTS.isValid, relativePTS <= lastPTS { return }

            if videoInput.isReadyForMoreMediaData {
                if pixelBufferAdaptor.append(pixelBuffer, withPresentationTime: relativePTS) {
                    lastPTS = relativePTS
                    writtenFrameCount += 1
                }
            }
        }
    }

    func finish() async throws -> URL {
        let shouldFinish: Bool = writeQueue.sync {
            if isStopped { return false }
            isStopped = true
            return sessionStarted && writtenFrameCount > 0 && assetWriter.status == .writing
        }

        guard shouldFinish else {
            assetWriter.cancelWriting()
            try? FileManager.default.removeItem(at: outputURL)
            throw VideoRecorderError.noFramesCaptured
        }

        videoInput.markAsFinished()
        await assetWriter.finishWriting()

        if assetWriter.status == .completed {
            return outputURL
        } else {
            try? FileManager.default.removeItem(at: outputURL)
            throw VideoRecorderError.finalizeFailed
        }
    }

    func cancel() {
        writeQueue.sync {
            guard !isStopped else { return }
            isStopped = true
            if assetWriter.status == .writing {
                assetWriter.cancelWriting()
            }
        }
        try? FileManager.default.removeItem(at: outputURL)
    }
}

struct WindowRecordingTarget {
    let windowID: CGWindowID
    /// 选区相对于该窗口左上角的局部裁剪矩形（单位 pt，nil 表示整窗录制）
    let relativeSourceRect: CGRect?
}

@MainActor
final class VideoRecorderService {
    private var stream: SCStream?
    private var writer: VideoStreamWriter?
    private let sampleQueue = DispatchQueue(label: "com.shift4.video.capture", qos: .userInitiated)

    func startRecording(
        screen: NSScreen,
        globalRect: NSRect,
        windowTarget: WindowRecordingTarget? = nil
    ) async throws {
        guard ScreenCaptureService.hasPermission() else {
            ScreenCaptureService.requestPermission()
            throw VideoRecorderError.noPermission
        }

        let content = try await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: true)
        let backingScale = screen.backingScaleFactor
        let maxDimension: CGFloat = 2560

        let filter: SCContentFilter
        let config = SCStreamConfiguration()
        let outWidth: Int
        let outHeight: Int

        if let target = windowTarget,
           let scWindow = content.windows.first(where: { $0.windowID == target.windowID }) {
            // 独立应用窗口穿透录制：即使录制期间被其他窗口遮挡，画面依然仅保留干净的目标应用
            filter = SCContentFilter(desktopIndependentWindow: scWindow)
            config.ignoreShadowsSingleWindow = true

            let winW = max(2, scWindow.frame.width)
            let winH = max(2, scWindow.frame.height)
            let captureW: CGFloat
            let captureH: CGFloat

            if let rel = target.relativeSourceRect {
                let x = max(0, min(rel.minX, winW - 2))
                let y = max(0, min(rel.minY, winH - 2))
                let w = max(2, min(rel.width, winW - x))
                let h = max(2, min(rel.height, winH - y))
                config.sourceRect = CGRect(x: x, y: y, width: w, height: h)
                captureW = w
                captureH = h
            } else {
                captureW = winW
                captureH = winH
            }

            let rawW = captureW * backingScale
            let rawH = captureH * backingScale
            let scale = min(1.0, maxDimension / max(rawW, rawH, 1))
            outWidth = max(2, (Int(round(rawW * scale)) / 2) * 2)
            outHeight = max(2, (Int(round(rawH * scale)) / 2) * 2)
        } else {
            guard let screenNumber = screen.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? CGDirectDisplayID else {
                throw VideoRecorderError.displayNotFound
            }
            guard let scDisplay = content.displays.first(where: { $0.displayID == screenNumber }) else {
                throw VideoRecorderError.displayNotFound
            }

            // 排除 Shift4 自身窗口，确保录出的视频不含红框与悬浮控制条
            let selfPID = ProcessInfo.processInfo.processIdentifier
            let excludedApps = content.applications.filter { $0.processID == selfPID }
            filter = SCContentFilter(display: scDisplay, excludingApplications: excludedApps, exceptingWindows: [])

            // 将全局屏幕坐标（左下原点）转为当前显示器局部坐标（左上原点）
            let localX = max(0, globalRect.minX - screen.frame.minX)
            let localYBottom = max(0, globalRect.minY - screen.frame.minY)
            let clampedW = min(globalRect.width, screen.frame.width - localX)
            let clampedH = min(globalRect.height, screen.frame.height - localYBottom)
            let sourceY = max(0, screen.frame.height - (localYBottom + clampedH))
            config.sourceRect = CGRect(x: localX, y: sourceY, width: clampedW, height: clampedH)

            let rawW = clampedW * backingScale
            let rawH = clampedH * backingScale
            let scale = min(1.0, maxDimension / max(rawW, rawH, 1))
            outWidth = max(2, (Int(round(rawW * scale)) / 2) * 2)
            outHeight = max(2, (Int(round(rawH * scale)) / 2) * 2)
        }

        config.width = outWidth
        config.height = outHeight
        config.scalesToFit = true
        config.showsCursor = true
        config.capturesAudio = false
        config.pixelFormat = kCVPixelFormatType_32BGRA
        config.minimumFrameInterval = CMTime(value: 1, timescale: 30)
        config.queueDepth = 6

        let outputURL = Self.makeDesktopVideoURL()
        let writer = try VideoStreamWriter(outputURL: outputURL, width: outWidth, height: outHeight)

        let stream = SCStream(filter: filter, configuration: config, delegate: nil)
        try stream.addStreamOutput(writer, type: .screen, sampleHandlerQueue: sampleQueue)
        try await stream.startCapture()

        self.writer = writer
        self.stream = stream
    }

    func stopRecording() async throws -> URL {
        let activeStream = self.stream
        let activeWriter = self.writer
        self.stream = nil
        self.writer = nil

        if let activeStream {
            try? await activeStream.stopCapture()
        }

        guard let activeWriter else {
            throw VideoRecorderError.finalizeFailed
        }
        return try await activeWriter.finish()
    }

    func cancelRecording() async {
        let activeStream = self.stream
        let activeWriter = self.writer
        self.stream = nil
        self.writer = nil

        if let activeStream {
            try? await activeStream.stopCapture()
        }
        activeWriter?.cancel()
    }

    private static func makeDesktopVideoURL() -> URL {
        let desktop = FileManager.default.urls(for: .desktopDirectory, in: .userDomainMask).first
            ?? URL(fileURLWithPath: NSHomeDirectory()).appendingPathComponent("Desktop")
        let formatter = DateFormatter()
        formatter.dateFormat = "yyyyMMdd_HHmmss"
        let filename = "Shift4_\(formatter.string(from: Date())).mp4"
        return desktop.appendingPathComponent(filename)
    }
}
