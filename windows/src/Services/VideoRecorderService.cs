using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Shift4.Native;

namespace Shift4.Services;

internal sealed class VideoRecorderException : Exception
{
    public VideoRecorderException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

internal readonly struct WindowRecordingTarget
{
    public IntPtr Hwnd { get; }
    /// <summary>选区左边界相对窗口视觉左边界（DWMWA_EXTENDED_FRAME_BOUNDS）的物理像素偏移。</summary>
    public int OffsetFromExtendedLeft { get; }
    /// <summary>选区上边界相对窗口视觉上边界的物理像素偏移。</summary>
    public int OffsetFromExtendedTop { get; }

    public WindowRecordingTarget(IntPtr hwnd, int offsetLeft, int offsetTop)
    {
        Hwnd = hwnd;
        OffsetFromExtendedLeft = Math.Max(0, offsetLeft);
        OffsetFromExtendedTop = Math.Max(0, offsetTop);
    }
}

/// <summary>
/// 零第三方依赖的 30fps H.264 MP4 区域录屏服务：
/// - 支持独立应用窗口穿透遮挡录制（PrintWindow + PW_RENDERFULLCONTENT）及普通屏幕区域录制（BitBlt）
/// - 配合 WDA_EXCLUDEFROMCAPTURE 自动排除 Shift4 自身红框与悬浮控制条
/// - 包含真实鼠标光标绘制，自动限制最高单边 2560px 且强制偶数尺寸
/// </summary>
internal sealed class VideoRecorderService
{
    private const int TargetFps = 30;
    private const long FrameDurationHns = 10_000_000L / TargetFps; // 100ns units (~333333)
    private const int MaxDimension = 2560;

    private Thread? _captureThread;
    private CancellationTokenSource? _cts;
    private TaskCompletionSource<string>? _completionTcs;
    private string? _outputPath;
    private volatile bool _isCancelRequested;

    public void StartRecording(Win32.RECT physicalRect, WindowRecordingTarget? windowTarget = null)
    {
        if (_captureThread != null)
        {
            throw new VideoRecorderException("已有正在进行的录制任务");
        }

        int rawW = physicalRect.Width;
        int rawH = physicalRect.Height;
        if (rawW < 2 || rawH < 2)
        {
            throw new VideoRecorderException("录屏区域过小");
        }

        // 高清输出（最高限制单边 2560px，且 H.264 要求宽高均为偶数）
        double scale = Math.Min(1.0, (double)MaxDimension / Math.Max(rawW, rawH));
        int outWidth = Math.Max(2, ((int)Math.Round(rawW * scale) / 2) * 2);
        int outHeight = Math.Max(2, ((int)Math.Round(rawH * scale) / 2) * 2);

        string outputPath = MakeDesktopVideoPath();
        _outputPath = outputPath;
        _isCancelRequested = false;
        _cts = new CancellationTokenSource();
        _completionTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        var startReady = new ManualResetEventSlim(false);
        Exception? startupError = null;

        _captureThread = new Thread(() =>
        {
            RunCaptureLoop(
                physicalRect,
                windowTarget,
                outWidth,
                outHeight,
                outputPath,
                _cts.Token,
                startReady,
                err => startupError = err);
        })
        {
            Name = "Shift4.VideoCapture",
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal
        };
        _captureThread.SetApartmentState(ApartmentState.MTA);
        _captureThread.Start();

        startReady.Wait();
        startReady.Dispose();

        if (startupError != null)
        {
            CleanupHandles();
            throw startupError is VideoRecorderException vre
                ? vre
                : new VideoRecorderException($"无法初始化视频编码器：{startupError.Message}", startupError);
        }
    }

    public async Task<string> StopRecordingAsync()
    {
        var tcs = _completionTcs;
        var cts = _cts;
        if (tcs == null || cts == null)
        {
            throw new VideoRecorderException("视频保存失败");
        }

        _isCancelRequested = false;
        cts.Cancel();

        try
        {
            return await tcs.Task.ConfigureAwait(false);
        }
        finally
        {
            CleanupHandles();
        }
    }

    public async Task CancelRecordingAsync()
    {
        var tcs = _completionTcs;
        var cts = _cts;
        if (tcs == null || cts == null)
        {
            return;
        }

        _isCancelRequested = true;
        cts.Cancel();

        try
        {
            await tcs.Task.ConfigureAwait(false);
        }
        catch
        {
            // 取消路径忽略异常
        }
        finally
        {
            TryDeleteFile(_outputPath);
            CleanupHandles();
        }
    }

    private void CleanupHandles()
    {
        _cts?.Dispose();
        _cts = null;
        _captureThread = null;
        _completionTcs = null;
        _outputPath = null;
    }

    private void RunCaptureLoop(
        Win32.RECT captureRect,
        WindowRecordingTarget? windowTarget,
        int outWidth,
        int outHeight,
        string outputPath,
        CancellationToken token,
        ManualResetEventSlim startReady,
        Action<Exception> reportStartupError)
    {
        bool mfStarted = false;
        MediaFoundation.IMFSinkWriter? writer = null;
        uint streamIndex = 0;

        IntPtr screenDc = IntPtr.Zero;
        IntPtr memDc = IntPtr.Zero;
        IntPtr dibBitmap = IntPtr.Zero;
        IntPtr oldBitmap = IntPtr.Zero;
        IntPtr dibBits = IntPtr.Zero;

        // 独立窗口穿透捕获复用缓冲
        IntPtr winDc = IntPtr.Zero;
        IntPtr winBmp = IntPtr.Zero;
        IntPtr winOld = IntPtr.Zero;
        int winBufW = 0;
        int winBufH = 0;

        int writtenFrames = 0;

        try
        {
            int hr = MediaFoundation.MFStartup(MediaFoundation.MF_VERSION, MediaFoundation.MFSTARTUP_NOSOCKET);
            MediaFoundation.ThrowIfFailed(hr, "MFStartup");
            mfStarted = true;

            TryDeleteFile(outputPath);
            (writer, streamIndex) = CreateSinkWriterWithFallback(outputPath, outWidth, outHeight);
            MediaFoundation.ThrowIfFailed(writer.BeginWriting(), "BeginWriting");

            screenDc = Win32.GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero)
            {
                throw new VideoRecorderException("无法获取屏幕 DC");
            }

            memDc = Win32.CreateCompatibleDC(screenDc);
            var bmi = new Win32.BITMAPINFO
            {
                bmiHeader = new Win32.BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<Win32.BITMAPINFOHEADER>(),
                    biWidth = outWidth,
                    // 负高度表示 Top-Down DIB，与 MF_MT_DEFAULT_STRIDE = +outWidth*4 完全一致，避免画面倒置
                    biHeight = -outHeight,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = Win32.BI_RGB,
                    biSizeImage = (uint)(outWidth * outHeight * 4)
                }
            };

            dibBitmap = Win32.CreateDIBSection(memDc, ref bmi, Win32.DIB_RGB_COLORS, out dibBits, IntPtr.Zero, 0);
            if (dibBitmap == IntPtr.Zero || dibBits == IntPtr.Zero)
            {
                throw new VideoRecorderException("无法分配录屏帧缓冲区");
            }

            oldBitmap = Win32.SelectObject(memDc, dibBitmap);
            bool needsScaling = (outWidth != captureRect.Width) || (outHeight != captureRect.Height);
            if (needsScaling)
            {
                Win32.SetStretchBltMode(memDc, Win32.HALFTONE);
                Win32.SetBrushOrgEx(memDc, 0, 0, IntPtr.Zero);
            }

            startReady.Set();

            uint frameBytes = (uint)(outWidth * outHeight * 4);
            double frameIntervalMs = 1000.0 / TargetFps;
            var stopwatch = Stopwatch.StartNew();
            long lastTimestampHns = -1;
            int frameIndex = 0;

            while (!token.IsCancellationRequested)
            {
                long elapsedTicks = stopwatch.ElapsedTicks;
                long sampleTimeHns = (long)(elapsedTicks * (10_000_000.0 / Stopwatch.Frequency));
                if (sampleTimeHns <= lastTimestampHns)
                {
                    sampleTimeHns = lastTimestampHns + 10_000; // 保证单调递增（至少 +1ms）
                }

                bool bltOk = false;
                Win32.RECT cursorOriginRect = captureRect;

                if (windowTarget.HasValue &&
                    TryCaptureWindowFrame(
                        windowTarget.Value,
                        screenDc,
                        memDc,
                        captureRect.Width,
                        captureRect.Height,
                        outWidth,
                        outHeight,
                        needsScaling,
                        ref winDc,
                        ref winBmp,
                        ref winOld,
                        ref winBufW,
                        ref winBufH,
                        out Win32.RECT liveWindowCropRect))
                {
                    bltOk = true;
                    cursorOriginRect = liveWindowCropRect;
                }
                else if (needsScaling)
                {
                    bltOk = Win32.StretchBlt(
                        memDc,
                        0,
                        0,
                        outWidth,
                        outHeight,
                        screenDc,
                        captureRect.Left,
                        captureRect.Top,
                        captureRect.Width,
                        captureRect.Height,
                        Win32.SRCCOPY | Win32.CAPTUREBLT);
                }
                else
                {
                    bltOk = Win32.BitBlt(
                        memDc,
                        0,
                        0,
                        outWidth,
                        outHeight,
                        screenDc,
                        captureRect.Left,
                        captureRect.Top,
                        Win32.SRCCOPY | Win32.CAPTUREBLT);
                }

                if (bltOk)
                {
                    DrawCursorOntoDc(memDc, cursorOriginRect, outWidth, outHeight);
                    WriteFrameToSink(writer, streamIndex, dibBits, frameBytes, sampleTimeHns);
                    lastTimestampHns = sampleTimeHns;
                    writtenFrames++;
                }

                frameIndex++;
                double nextTargetMs = frameIndex * frameIntervalMs;
                double remainingMs = nextTargetMs - stopwatch.Elapsed.TotalMilliseconds;
                if (remainingMs > 1.5)
                {
                    int sleepMs = (int)Math.Floor(remainingMs - 1.0);
                    if (sleepMs > 0)
                    {
                        Thread.Sleep(sleepMs);
                    }
                }
                while (!token.IsCancellationRequested && stopwatch.Elapsed.TotalMilliseconds < nextTargetMs)
                {
                    Thread.SpinWait(200);
                }
            }

            if (_isCancelRequested)
            {
                ReleaseCom(ref writer);
                TryDeleteFile(outputPath);
                _completionTcs?.TrySetCanceled();
                return;
            }

            if (writtenFrames <= 0)
            {
                ReleaseCom(ref writer);
                TryDeleteFile(outputPath);
                _completionTcs?.TrySetException(new VideoRecorderException("录制时间过短，未捕获到画面"));
                return;
            }

            int finHr = writer.Finalize();
            ReleaseCom(ref writer);

            if (finHr < 0)
            {
                TryDeleteFile(outputPath);
                _completionTcs?.TrySetException(new VideoRecorderException("视频保存失败"));
                return;
            }

            _completionTcs?.TrySetResult(outputPath);
        }
        catch (Exception ex)
        {
            if (!startReady.IsSet)
            {
                reportStartupError(ex);
                startReady.Set();
            }

            ReleaseCom(ref writer);
            TryDeleteFile(outputPath);
            _completionTcs?.TrySetException(ex is VideoRecorderException ? ex : new VideoRecorderException("视频保存失败", ex));
        }
        finally
        {
            ReleaseCom(ref writer);

            if (winOld != IntPtr.Zero && winDc != IntPtr.Zero)
            {
                Win32.SelectObject(winDc, winOld);
            }
            if (winBmp != IntPtr.Zero)
            {
                Win32.DeleteObject(winBmp);
            }
            if (winDc != IntPtr.Zero)
            {
                Win32.DeleteDC(winDc);
            }

            if (oldBitmap != IntPtr.Zero && memDc != IntPtr.Zero)
            {
                Win32.SelectObject(memDc, oldBitmap);
            }
            if (dibBitmap != IntPtr.Zero)
            {
                Win32.DeleteObject(dibBitmap);
            }
            if (memDc != IntPtr.Zero)
            {
                Win32.DeleteDC(memDc);
            }
            if (screenDc != IntPtr.Zero)
            {
                Win32.ReleaseDC(IntPtr.Zero, screenDc);
            }
            if (mfStarted)
            {
                MediaFoundation.MFShutdown();
            }
        }
    }

    private static bool TryCaptureWindowFrame(
        WindowRecordingTarget target,
        IntPtr screenDc,
        IntPtr targetMemDc,
        int desiredCaptureW,
        int desiredCaptureH,
        int outWidth,
        int outHeight,
        bool needsScaling,
        ref IntPtr winDc,
        ref IntPtr winBmp,
        ref IntPtr winOld,
        ref int winBufW,
        ref int winBufH,
        out Win32.RECT liveWindowCropRect)
    {
        liveWindowCropRect = default;
        if (!Win32.IsWindow(target.Hwnd) || !Win32.IsWindowVisible(target.Hwnd) || Win32.IsIconic(target.Hwnd))
        {
            return false;
        }
        if (!Win32.GetWindowRect(target.Hwnd, out Win32.RECT rawRect))
        {
            return false;
        }

        int rawW = rawRect.Width;
        int rawH = rawRect.Height;
        if (rawW <= 0 || rawH <= 0) return false;

        Win32.RECT extRect;
        if (Win32.DwmGetWindowAttribute(target.Hwnd, Win32.DWMWA_EXTENDED_FRAME_BOUNDS, out extRect, Marshal.SizeOf<Win32.RECT>()) != 0)
        {
            extRect = rawRect;
        }

        if (winDc == IntPtr.Zero)
        {
            winDc = Win32.CreateCompatibleDC(screenDc);
            if (winDc == IntPtr.Zero) return false;
        }

        if (winBmp == IntPtr.Zero || winBufW != rawW || winBufH != rawH)
        {
            if (winOld != IntPtr.Zero)
            {
                Win32.SelectObject(winDc, winOld);
                winOld = IntPtr.Zero;
            }
            if (winBmp != IntPtr.Zero)
            {
                Win32.DeleteObject(winBmp);
                winBmp = IntPtr.Zero;
            }
            winBmp = Win32.CreateCompatibleBitmap(screenDc, rawW, rawH);
            if (winBmp == IntPtr.Zero) return false;
            winOld = Win32.SelectObject(winDc, winBmp);
            winBufW = rawW;
            winBufH = rawH;
        }

        if (!Win32.PrintWindow(target.Hwnd, winDc, Win32.PW_RENDERFULLCONTENT))
        {
            return false;
        }

        int srcX = Math.Clamp((extRect.Left - rawRect.Left) + target.OffsetFromExtendedLeft, 0, Math.Max(0, rawW - 1));
        int srcY = Math.Clamp((extRect.Top - rawRect.Top) + target.OffsetFromExtendedTop, 0, Math.Max(0, rawH - 1));
        int srcW = Math.Clamp(desiredCaptureW, 1, rawW - srcX);
        int srcH = Math.Clamp(desiredCaptureH, 1, rawH - srcY);

        liveWindowCropRect = new Win32.RECT
        {
            Left = rawRect.Left + srcX,
            Top = rawRect.Top + srcY,
            Right = rawRect.Left + srcX + srcW,
            Bottom = rawRect.Top + srcY + srcH
        };

        if (needsScaling || srcW != outWidth || srcH != outHeight)
        {
            Win32.SetStretchBltMode(targetMemDc, Win32.HALFTONE);
            Win32.SetBrushOrgEx(targetMemDc, 0, 0, IntPtr.Zero);
            return Win32.StretchBlt(targetMemDc, 0, 0, outWidth, outHeight, winDc, srcX, srcY, srcW, srcH, Win32.SRCCOPY);
        }

        return Win32.BitBlt(targetMemDc, 0, 0, outWidth, outHeight, winDc, srcX, srcY, Win32.SRCCOPY);
    }

    private static (MediaFoundation.IMFSinkWriter Writer, uint StreamIndex) CreateSinkWriterWithFallback(
        string outputPath,
        int width,
        int height)
    {
        try
        {
            return CreateSinkWriter(outputPath, width, height, enableHardware: true, setHighProfile: true);
        }
        catch
        {
            // 部分虚拟机或老驱动可能不支持硬件 MFT 或 High Profile，自动回退到系统软件 H.264 编码器
            TryDeleteFile(outputPath);
            return CreateSinkWriter(outputPath, width, height, enableHardware: false, setHighProfile: false);
        }
    }

    private static (MediaFoundation.IMFSinkWriter Writer, uint StreamIndex) CreateSinkWriter(
        string outputPath,
        int width,
        int height,
        bool enableHardware,
        bool setHighProfile)
    {
        MediaFoundation.IMFAttributes? attributes = null;
        MediaFoundation.IMFMediaType? outType = null;
        MediaFoundation.IMFMediaType? inType = null;
        MediaFoundation.IMFSinkWriter? writer = null;

        try
        {
            MediaFoundation.ThrowIfFailed(MediaFoundation.MFCreateAttributes(out attributes, 2), "MFCreateAttributes");

            Guid disableThrottling = MediaFoundation.MF_SINK_WRITER_DISABLE_THROTTLING;
            attributes.SetUINT32(ref disableThrottling, 1);

            if (enableHardware)
            {
                Guid hwTransforms = MediaFoundation.MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS;
                attributes.SetUINT32(ref hwTransforms, 1);
            }

            MediaFoundation.ThrowIfFailed(
                MediaFoundation.MFCreateSinkWriterFromURL(outputPath, IntPtr.Zero, attributes, out writer),
                "MFCreateSinkWriterFromURL");

            // 输出流类型：H.264 MP4
            MediaFoundation.ThrowIfFailed(MediaFoundation.MFCreateMediaType(out outType), "MFCreateMediaType(out)");

            Guid majorTypeKey = MediaFoundation.MF_MT_MAJOR_TYPE;
            Guid videoMajor = MediaFoundation.MFMediaType_Video;
            MediaFoundation.ThrowIfFailed(outType.SetGUID(ref majorTypeKey, ref videoMajor), "out.SetMajorType");

            Guid subTypeKey = MediaFoundation.MF_MT_SUBTYPE;
            Guid h264Sub = MediaFoundation.MFVideoFormat_H264;
            MediaFoundation.ThrowIfFailed(outType.SetGUID(ref subTypeKey, ref h264Sub), "out.SetSubType");

            // 自适应高质量码率（2Mbps ~ 16Mbps），与 macOS 端保持一致
            uint bitRate = (uint)Math.Clamp((long)width * height * 6L, 2_000_000L, 16_000_000L);
            Guid bitRateKey = MediaFoundation.MF_MT_AVG_BITRATE;
            MediaFoundation.ThrowIfFailed(outType.SetUINT32(ref bitRateKey, bitRate), "out.SetBitRate");

            Guid interlaceKey = MediaFoundation.MF_MT_INTERLACE_MODE;
            MediaFoundation.ThrowIfFailed(outType.SetUINT32(ref interlaceKey, MediaFoundation.MFVideoInterlace_Progressive), "out.SetInterlace");

            Guid frameSizeKey = MediaFoundation.MF_MT_FRAME_SIZE;
            MediaFoundation.ThrowIfFailed(outType.SetUINT64(ref frameSizeKey, MediaFoundation.PackRatio((uint)width, (uint)height)), "out.SetFrameSize");

            Guid frameRateKey = MediaFoundation.MF_MT_FRAME_RATE;
            MediaFoundation.ThrowIfFailed(outType.SetUINT64(ref frameRateKey, MediaFoundation.PackRatio(TargetFps, 1)), "out.SetFrameRate");

            Guid parKey = MediaFoundation.MF_MT_PIXEL_ASPECT_RATIO;
            MediaFoundation.ThrowIfFailed(outType.SetUINT64(ref parKey, MediaFoundation.PackRatio(1, 1)), "out.SetPAR");

            if (setHighProfile)
            {
                Guid profileKey = MediaFoundation.MF_MT_MPEG2_PROFILE;
                outType.SetUINT32(ref profileKey, MediaFoundation.eAVEncH264VProfile_High);
            }

            MediaFoundation.ThrowIfFailed(writer.AddStream(outType, out uint streamIndex), "AddStream");

            // 输入流类型：32bpp Top-Down RGB32 (BGRA/BGRX)
            MediaFoundation.ThrowIfFailed(MediaFoundation.MFCreateMediaType(out inType), "MFCreateMediaType(in)");

            MediaFoundation.ThrowIfFailed(inType.SetGUID(ref majorTypeKey, ref videoMajor), "in.SetMajorType");
            Guid rgb32Sub = MediaFoundation.MFVideoFormat_RGB32;
            MediaFoundation.ThrowIfFailed(inType.SetGUID(ref subTypeKey, ref rgb32Sub), "in.SetSubType");
            MediaFoundation.ThrowIfFailed(inType.SetUINT32(ref interlaceKey, MediaFoundation.MFVideoInterlace_Progressive), "in.SetInterlace");
            MediaFoundation.ThrowIfFailed(inType.SetUINT64(ref frameSizeKey, MediaFoundation.PackRatio((uint)width, (uint)height)), "in.SetFrameSize");
            MediaFoundation.ThrowIfFailed(inType.SetUINT64(ref frameRateKey, MediaFoundation.PackRatio(TargetFps, 1)), "in.SetFrameRate");
            MediaFoundation.ThrowIfFailed(inType.SetUINT64(ref parKey, MediaFoundation.PackRatio(1, 1)), "in.SetPAR");

            // 正值步长声明 Top-Down 图像内存布局
            Guid strideKey = MediaFoundation.MF_MT_DEFAULT_STRIDE;
            MediaFoundation.ThrowIfFailed(inType.SetUINT32(ref strideKey, (uint)(width * 4)), "in.SetStride");

            MediaFoundation.ThrowIfFailed(writer.SetInputMediaType(streamIndex, inType, null), "SetInputMediaType");

            var result = writer;
            writer = null; // 移交所有权
            return (result, streamIndex);
        }
        finally
        {
            ReleaseCom(ref inType);
            ReleaseCom(ref outType);
            ReleaseCom(ref attributes);
            ReleaseCom(ref writer);
        }
    }

    private static unsafe void WriteFrameToSink(
        MediaFoundation.IMFSinkWriter writer,
        uint streamIndex,
        IntPtr srcBits,
        uint byteCount,
        long sampleTimeHns)
    {
        MediaFoundation.IMFMediaBuffer? buffer = null;
        MediaFoundation.IMFSample? sample = null;

        try
        {
            MediaFoundation.ThrowIfFailed(MediaFoundation.MFCreateMemoryBuffer(byteCount, out buffer), "MFCreateMemoryBuffer");
            MediaFoundation.ThrowIfFailed(buffer.Lock(out IntPtr dstPtr, out _, out _), "Buffer.Lock");
            try
            {
                Buffer.MemoryCopy((void*)srcBits, (void*)dstPtr, byteCount, byteCount);
            }
            finally
            {
                buffer.Unlock();
            }

            MediaFoundation.ThrowIfFailed(buffer.SetCurrentLength(byteCount), "Buffer.SetCurrentLength");
            MediaFoundation.ThrowIfFailed(MediaFoundation.MFCreateSample(out sample), "MFCreateSample");
            MediaFoundation.ThrowIfFailed(sample.AddBuffer(buffer), "Sample.AddBuffer");
            MediaFoundation.ThrowIfFailed(sample.SetSampleTime(sampleTimeHns), "Sample.SetSampleTime");
            MediaFoundation.ThrowIfFailed(sample.SetSampleDuration(FrameDurationHns), "Sample.SetSampleDuration");

            MediaFoundation.ThrowIfFailed(writer.WriteSample(streamIndex, sample), "WriteSample");
        }
        finally
        {
            ReleaseCom(ref sample);
            ReleaseCom(ref buffer);
        }
    }

    private static void DrawCursorOntoDc(IntPtr targetDc, Win32.RECT captureRect, int outWidth, int outHeight)
    {
        var cursorInfo = new Win32.CURSORINFO { cbSize = Marshal.SizeOf<Win32.CURSORINFO>() };
        if (!Win32.GetCursorInfo(ref cursorInfo)) return;
        if ((cursorInfo.flags & Win32.CURSOR_SHOWING) == 0 || cursorInfo.hCursor == IntPtr.Zero) return;

        int relX = cursorInfo.ptScreenPos.X - captureRect.Left;
        int relY = cursorInfo.ptScreenPos.Y - captureRect.Top;
        if (relX < -64 || relY < -64 || relX > captureRect.Width + 64 || relY > captureRect.Height + 64)
        {
            return;
        }

        IntPtr hIcon = Win32.CopyIcon(cursorInfo.hCursor);
        if (hIcon == IntPtr.Zero) return;

        try
        {
            if (!Win32.GetIconInfo(hIcon, out Win32.ICONINFO iconInfo)) return;
            try
            {
                double scaleX = (double)outWidth / captureRect.Width;
                double scaleY = (double)outHeight / captureRect.Height;
                int drawX = (int)Math.Round((relX - iconInfo.xHotspot) * scaleX);
                int drawY = (int)Math.Round((relY - iconInfo.yHotspot) * scaleY);
                Win32.DrawIconEx(targetDc, drawX, drawY, hIcon, 0, 0, 0, IntPtr.Zero, Win32.DI_NORMAL);
            }
            finally
            {
                if (iconInfo.hbmMask != IntPtr.Zero) Win32.DeleteObject(iconInfo.hbmMask);
                if (iconInfo.hbmColor != IntPtr.Zero) Win32.DeleteObject(iconInfo.hbmColor);
            }
        }
        finally
        {
            Win32.DestroyIcon(hIcon);
        }
    }

    private static string MakeDesktopVideoPath()
    {
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (string.IsNullOrWhiteSpace(desktop))
        {
            desktop = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }
        string filename = $"Shift4_{DateTime.Now:yyyyMMdd_HHmmss}.mp4";
        return Path.Combine(desktop, filename);
    }

    private static void TryDeleteFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // 忽略文件清理异常
        }
    }

    private static void ReleaseCom<T>(ref T? comObj) where T : class
    {
        if (comObj != null)
        {
            try
            {
                Marshal.ReleaseComObject(comObj);
            }
            catch
            {
                // 忽略释放异常
            }
            comObj = null;
        }
    }
}
