using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Resources;
using System.Windows.Threading;
using Shift4.Native;
using Shift4.Services;
using Shift4.UI;
using Drawing = System.Drawing;
using Drawing2D = System.Drawing.Drawing2D;
using Forms = System.Windows.Forms;

namespace Shift4;

public partial class App : Application
{
    private enum RecordingState
    {
        Idle,
        CountingDown,
        Recording,
        Stopping
    }

    private Mutex? _singleInstanceMutex;
    private Forms.NotifyIcon? _trayIcon;
    private Forms.ToolStripMenuItem? _toggleHotKeyMenuItem;
    private Drawing.Icon? _idleIcon;
    private Drawing.Icon? _countdownIcon;
    private Drawing.Icon? _recordingIcon;

    private HotKeyManager? _hotKeyManager;
    private SelectionOverlayWindow? _overlayWindow;
    private bool _isCapturing;

    private VideoRecorderService? _videoRecorder;
    private RecordingOverlayController? _recordingOverlay;
    private RecordingState _recordingState = RecordingState.Idle;
    private Win32.RECT _recordingPhysRect;
    private MonitorDisplayInfo? _recordingMonitor;
    private WindowRecordingTarget? _recordingWindowTarget;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(true, @"Local\Shift4_SingleInstance_Mutex", out bool createdNew);
        if (!createdNew)
        {
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            Shutdown();
            return;
        }

        SetupTrayIcon();

        _hotKeyManager = new HotKeyManager(TriggerCapture);
        bool registered = _hotKeyManager.Register();
        UpdateHotKeyMenuTitle();

        if (!registered)
        {
            ToastHUD.Shared.Show(
                "快捷键 Shift+4 已被占用，可点击托盘图标触发",
                playSound: false);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _hotKeyManager?.Dispose();
            CloseOverlay();
            _recordingOverlay?.Close();
            _recordingOverlay = null;

            if (_videoRecorder != null)
            {
                _ = _videoRecorder.CancelRecordingAsync();
                _videoRecorder = null;
            }

            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }

            _idleIcon?.Dispose();
            _countdownIcon?.Dispose();
            _recordingIcon?.Dispose();

            _singleInstanceMutex?.ReleaseMutex();
            _singleInstanceMutex?.Dispose();
        }
        catch
        {
            // 退出阶段忽略清理异常
        }

        base.OnExit(e);
    }

    private void SetupTrayIcon()
    {
        _idleIcon = LoadAppIcon() ?? CreateDotTrayIcon(Drawing.Color.FromArgb(240, 240, 245), isViewfinder: true);
        _countdownIcon = CreateDotTrayIcon(Drawing.Color.FromArgb(255, 159, 10), isViewfinder: false);
        _recordingIcon = CreateDotTrayIcon(Drawing.Color.FromArgb(255, 59, 48), isViewfinder: false);

        var menu = new Forms.ContextMenuStrip();

        var captureItem = new Forms.ToolStripMenuItem("框选截屏 / 录屏 (Shift+4)");
        captureItem.Click += (_, _) => OnCaptureMenuClicked();
        menu.Items.Add(captureItem);

        menu.Items.Add(new Forms.ToolStripSeparator());

        _toggleHotKeyMenuItem = new Forms.ToolStripMenuItem("启用快捷键 Shift+4");
        _toggleHotKeyMenuItem.Click += (_, _) => OnToggleHotKeyClicked();
        menu.Items.Add(_toggleHotKeyMenuItem);

        menu.Items.Add(new Forms.ToolStripSeparator());

        var quitItem = new Forms.ToolStripMenuItem("退出 Shift4");
        quitItem.Click += (_, _) => Shutdown();
        menu.Items.Add(quitItem);

        _trayIcon = new Forms.NotifyIcon
        {
            ContextMenuStrip = menu,
            Visible = true
        };

        // 左键单击托盘图标同样支持一键触发或停止录制
        _trayIcon.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left)
            {
                Dispatcher.BeginInvoke(OnCaptureMenuClicked);
            }
        };

        UpdateTrayStatus(RecordingState.Idle);
    }

    private void UpdateTrayStatus(RecordingState state)
    {
        if (_trayIcon == null) return;
        switch (state)
        {
            case RecordingState.CountingDown:
                _trayIcon.Icon = _countdownIcon ?? _idleIcon;
                _trayIcon.Text = "Shift4 倒计时中（点击或按 Shift+4 取消）";
                break;
            case RecordingState.Recording:
            case RecordingState.Stopping:
                _trayIcon.Icon = _recordingIcon ?? _idleIcon;
                _trayIcon.Text = "Shift4 正在录屏（点击或按 Shift+4 停止）";
                break;
            case RecordingState.Idle:
            default:
                _trayIcon.Icon = _idleIcon;
                _trayIcon.Text = "Shift4 极简截屏与录屏 (Shift+4)";
                break;
        }
    }

    private void UpdateHotKeyMenuTitle()
    {
        if (_toggleHotKeyMenuItem == null || _hotKeyManager == null) return;
        bool enabled = _hotKeyManager.IsEnabled;
        _toggleHotKeyMenuItem.Checked = enabled;
        _toggleHotKeyMenuItem.Text = enabled
            ? "快捷键 Shift+4：已启用（点击暂停）"
            : "快捷键 Shift+4：已暂停（点击恢复）";
    }

    private void OnCaptureMenuClicked()
    {
        switch (_recordingState)
        {
            case RecordingState.CountingDown:
                CancelRecording();
                return;
            case RecordingState.Recording:
                StopRecording();
                return;
            case RecordingState.Stopping:
                return;
            case RecordingState.Idle:
                break;
        }

        // 菜单栏点击时稍等 120ms，确保托盘菜单收起后再定格画面
        var delay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        delay.Tick += (_, _) =>
        {
            delay.Stop();
            TriggerCapture();
        };
        delay.Start();
    }

    private void OnToggleHotKeyClicked()
    {
        if (_hotKeyManager == null) return;
        bool enabled = _hotKeyManager.Toggle();
        UpdateHotKeyMenuTitle();
        ToastHUD.Shared.Show(
            enabled ? "Shift+4 快捷键已恢复" : "Shift+4 快捷键已暂停",
            ScreenCaptureService.GetMonitorAtCursor(),
            playSound: false);
    }

    private void TriggerCapture()
    {
        switch (_recordingState)
        {
            case RecordingState.CountingDown:
                CancelRecording();
                return;
            case RecordingState.Recording:
                StopRecording();
                return;
            case RecordingState.Stopping:
                return;
            case RecordingState.Idle:
                break;
        }

        if (_isCapturing)
        {
            CancelCapture();
            return;
        }

        MonitorDisplayInfo targetMonitor = ScreenCaptureService.GetMonitorAtCursor();
        _isCapturing = true;

        try
        {
            IReadOnlyList<WindowCandidate> windowCandidates = ScreenCaptureService.GetVisibleWindowCandidates(targetMonitor);
            BitmapSource captured = ScreenCaptureService.CaptureMonitor(targetMonitor);
            var overlay = new SelectionOverlayWindow(
                targetMonitor,
                captured,
                windowCandidates,
                onComplete: (croppedImage, capturePhysRect) => FinishCapture(croppedImage, capturePhysRect, targetMonitor),
                onStartRecording: (physRect, windowTarget) => StartRecording(physRect, targetMonitor, windowTarget),
                onCancel: CancelCapture);

            _overlayWindow = overlay;
            overlay.Show();
        }
        catch (Exception ex)
        {
            _isCapturing = false;
            ToastHUD.Shared.Show($"截屏失败：{ex.Message}", targetMonitor, playSound: false);
        }
    }

    private void StartRecording(Win32.RECT physicalRect, MonitorDisplayInfo monitor, WindowRecordingTarget? windowTarget)
    {
        CloseOverlay();
        if (_recordingState != RecordingState.Idle) return;

        _recordingState = RecordingState.CountingDown;
        _recordingPhysRect = physicalRect;
        _recordingMonitor = monitor;
        _recordingWindowTarget = windowTarget;
        UpdateTrayStatus(RecordingState.CountingDown);

        var overlay = new RecordingOverlayController(
            physicalRect,
            monitor,
            onStop: StopRecording,
            onCancel: CancelRecording);
        _recordingOverlay = overlay;
        overlay.StartCountdown(seconds: 3, onFinish: BeginActualRecording);
    }

    private void BeginActualRecording()
    {
        if (_recordingState != RecordingState.CountingDown || !_recordingMonitor.HasValue) return;

        MonitorDisplayInfo monitor = _recordingMonitor.Value;
        Win32.RECT rect = _recordingPhysRect;

        _recordingState = RecordingState.Recording;
        UpdateTrayStatus(RecordingState.Recording);
        _recordingOverlay?.BeginRecording();

        var recorder = new VideoRecorderService();
        _videoRecorder = recorder;

        try
        {
            recorder.StartRecording(rect, _recordingWindowTarget);
        }
        catch (Exception ex)
        {
            if (!ReferenceEquals(_videoRecorder, recorder)) return;
            CleanupRecordingUI();
            ToastHUD.Shared.Show(
                $"录屏启动失败：{ex.Message}",
                monitor,
                rect,
                playSound: false);
        }
    }

    private async void StopRecording()
    {
        if (_recordingState != RecordingState.Recording) return;

        _recordingState = RecordingState.Stopping;
        UpdateTrayStatus(RecordingState.Stopping);
        _recordingOverlay?.SetFinalizing();

        VideoRecorderService? recorder = _videoRecorder;
        Win32.RECT targetRect = _recordingPhysRect;
        MonitorDisplayInfo targetMonitor = _recordingMonitor ?? ScreenCaptureService.GetMonitorAtCursor();

        try
        {
            if (recorder == null)
            {
                throw new VideoRecorderException("视频保存失败");
            }

            string videoPath = await recorder.StopRecordingAsync();
            CleanupRecordingUI();

            bool copied = CopyFileToClipboard(videoPath);
            string msg = copied ? "视频已复制并保存到桌面" : "视频已保存到桌面";
            ToastHUD.Shared.Show(msg, targetMonitor, targetRect, playSound: true);
        }
        catch (Exception ex)
        {
            CleanupRecordingUI();
            ToastHUD.Shared.Show(ex.Message, targetMonitor, targetRect, playSound: false);
        }
    }

    private async void CancelRecording()
    {
        switch (_recordingState)
        {
            case RecordingState.CountingDown:
                CleanupRecordingUI();
                break;

            case RecordingState.Recording:
            {
                VideoRecorderService? recorder = _videoRecorder;
                Win32.RECT targetRect = _recordingPhysRect;
                MonitorDisplayInfo targetMonitor = _recordingMonitor ?? ScreenCaptureService.GetMonitorAtCursor();
                CleanupRecordingUI();

                if (recorder != null)
                {
                    await recorder.CancelRecordingAsync();
                }

                ToastHUD.Shared.Show("已取消录屏", targetMonitor, targetRect, playSound: false);
                break;
            }
        }
    }

    private void CleanupRecordingUI()
    {
        _recordingOverlay?.Close();
        _recordingOverlay = null;
        _videoRecorder = null;
        _recordingMonitor = null;
        _recordingWindowTarget = null;
        _recordingState = RecordingState.Idle;
        UpdateTrayStatus(RecordingState.Idle);
    }

    private void FinishCapture(BitmapSource image, Win32.RECT capturePhysRect, MonitorDisplayInfo monitor)
    {
        CloseOverlay();
        if (CopyImageToClipboard(image))
        {
            ToastHUD.Shared.Show("已复制到剪贴板", monitor, capturePhysRect, playSound: true);
        }
        else
        {
            ToastHUD.Shared.Show("写入剪贴板失败", monitor, capturePhysRect, playSound: false);
        }
    }

    private void CancelCapture()
    {
        CloseOverlay();
    }

    private void CloseOverlay()
    {
        if (_overlayWindow != null)
        {
            try { _overlayWindow.Close(); } catch { }
            _overlayWindow = null;
        }
        _isCapturing = false;
    }

    private static bool CopyImageToClipboard(BitmapSource image)
    {
        byte[] pngBytes;
        using (var ms = new MemoryStream())
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            encoder.Save(ms);
            pngBytes = ms.ToArray();
        }

        for (int attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                var data = new DataObject();
                data.SetData(DataFormats.Bitmap, image, autoConvert: true);
                data.SetData("PNG", new MemoryStream(pngBytes), autoConvert: false);
                Clipboard.SetDataObject(data, copy: true);
                return true;
            }
            catch
            {
                Thread.Sleep(30);
            }
        }
        return false;
    }

    private static bool CopyFileToClipboard(string filePath)
    {
        var files = new StringCollection { filePath };
        for (int attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                Clipboard.SetFileDropList(files);
                return true;
            }
            catch
            {
                Thread.Sleep(30);
            }
        }
        return false;
    }

    private static Drawing.Icon? LoadAppIcon()
    {
        try
        {
            StreamResourceInfo? info = GetResourceStream(new Uri("pack://application:,,,/Resources/AppIcon.ico"));
            if (info?.Stream != null)
            {
                using Stream stream = info.Stream;
                return new Drawing.Icon(stream, new Drawing.Size(32, 32));
            }
        }
        catch
        {
            // 回退至矢量绘制图标
        }
        return null;
    }

    private static Drawing.Icon CreateDotTrayIcon(Drawing.Color color, bool isViewfinder)
    {
        using var bmp = new Drawing.Bitmap(32, 32);
        using (Drawing.Graphics g = Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Drawing.Color.Transparent);

            if (isViewfinder)
            {
                using var pen = new Drawing.Pen(color, 2.6f)
                {
                    StartCap = Drawing2D.LineCap.Round,
                    EndCap = Drawing2D.LineCap.Round
                };
                // 简洁相机取景框四角
                g.DrawLines(pen, new[] { new Drawing.Point(5, 11), new Drawing.Point(5, 5), new Drawing.Point(11, 5) });
                g.DrawLines(pen, new[] { new Drawing.Point(21, 5), new Drawing.Point(27, 5), new Drawing.Point(27, 11) });
                g.DrawLines(pen, new[] { new Drawing.Point(5, 21), new Drawing.Point(5, 27), new Drawing.Point(11, 27) });
                g.DrawLines(pen, new[] { new Drawing.Point(21, 27), new Drawing.Point(27, 27), new Drawing.Point(27, 21) });
                using var lensBrush = new Drawing.SolidBrush(color);
                g.FillEllipse(lensBrush, 12, 12, 8, 8);
            }
            else
            {
                using var haloBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(95, color));
                g.FillEllipse(haloBrush, 3, 3, 26, 26);

                using var coreBrush = new Drawing.SolidBrush(color);
                g.FillEllipse(coreBrush, 8, 8, 16, 16);
            }
        }

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var temp = Drawing.Icon.FromHandle(hIcon);
            return (Drawing.Icon)temp.Clone();
        }
        finally
        {
            Win32.DestroyIcon(hIcon);
        }
    }
}
