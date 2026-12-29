using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using OurSky.Sessions;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Windows.Foundation;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;
using Device = SharpDX.Direct3D11.Device;
using MapFlags = SharpDX.Direct3D11.MapFlags;

namespace OurSky.Capture;

/// <summary>基于 Windows.Graphics.Capture 的采集实现（P2 T2.1/T2.2）。</summary>
public sealed class WgcScreenCaptureService : IScreenCaptureService
{
    private readonly ILogger<WgcScreenCaptureService> _logger;
    private readonly FrameChangeTracker _tracker = new();
    private readonly FrameHistory _history = new();
    /// <summary>注入的隐私策略；null 表示每次取 <see cref="AgentPrivacyPolicy.Active"/>（与其它消费方同源）。</summary>
    private readonly AgentPrivacyPolicy? _privacyOverride;
    private readonly object _gate = new();

    private Device? _d3d;
    private IDirect3DDevice? _winRtDevice;
    private Direct3D11CaptureFramePool? _pool;
    private GraphicsCaptureSession? _session;
    private GraphicsCaptureItem? _item;
    private ObservationSource? _active;
    private string _sourceVersion = "0";
    private long _frameId;
    private int _contentWidth;
    private int _contentHeight;
    private double _desktopOriginX;
    private double _desktopOriginY;
    private double _dpiScaleX = 1;
    private double _dpiScaleY = 1;
    private bool _disposed;
    private bool _capturing;
    private bool _gdiFallback;
    private int _frameErrors;
    private System.Threading.Timer? _sampleTimer;
    private TypedEventHandler<GraphicsCaptureItem, object>? _closedHandler;

    public WgcScreenCaptureService(ILogger<WgcScreenCaptureService> logger, AgentPrivacyPolicy? privacy = null)
    {
        _logger = logger;
        _privacyOverride = privacy;
    }

    public bool IsCapturing
    {
        get { lock (_gate) return _capturing; }
    }

    public bool HasValidFrame => _tracker.HasValidFrame;

    public ObservationSource? ActiveSource
    {
        get { lock (_gate) return _active; }
    }

    public CaptureStats Stats => _tracker.Snapshot();

    /// <summary>变化门控的有限帧历史（最近变化帧），供回溯与核验使用。</summary>
    public FrameHistory History => _history;

    public CaptureFailureReason LastFailure { get; private set; }

    public event EventHandler<CaptureFrame>? FrameArrived;
    public event EventHandler<CaptureFailureReason>? CaptureFailed;

    public async Task StartAsync(ObservationSource source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        await StopAsync(cancellationToken).ConfigureAwait(false);

        lock (_gate)
        {
            _active = source;
            _sourceVersion = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString();
            _tracker.Reset();
            _history.Clear();
            LastFailure = CaptureFailureReason.None;
            _frameErrors = 0;
            try
            {
                if (!WgcInterop.IsCaptureSupported())
                    throw new NotSupportedException("Windows.Graphics.Capture is not supported on this system.");
                StartWgc_NoLock(source);
                _gdiFallback = false;
                _capturing = true;
                // 4K 整屏每帧约 32 MiB。只按本地识屏节奏取最新帧，避免按显示器刷新率分配大数组。
                _sampleTimer = new System.Threading.Timer(SampleFrame, _pool, 20, 160);
                _logger.LogInformation("Capture started for {Source} {W}x{H}", source.Id, _contentWidth, _contentHeight);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // WGC 启动失败/不支持时退到 GDI 轮询（2026-12-28）：不再直接抛错让「看屏」失败。
                _logger.LogWarning(ex, "WGC capture start failed; falling back to GDI capture for {Source}", source.Id);
                DisposeWgc_NoLock();
                _gdiFallback = true;
                _capturing = true;
                _frameErrors = 0;
                _sampleTimer = new System.Threading.Timer(SampleFallbackFrame, null, 20, 200);
            }
        }
    }

    private void StartWgc_NoLock(ObservationSource source)
    {
        EnsureDevice_NoLock();
        GraphicsCaptureItem item;
        if (source.Kind == ObservationSourceKind.Display)
        {
            var hmon = ObservationSourceEnumerator.TryResolveMonitor(source);
            if (hmon == IntPtr.Zero) hmon = MonitorFromPoint(default, 1);
            FillMonitorGeometry(hmon);
            item = WgcInterop.CreateItemForMonitor(hmon);
        }
        else
        {
            var hwnd = ObservationSourceEnumerator.TryResolveWindow(source);
            if (hwnd == IntPtr.Zero)
                throw new ArgumentException("Window source id must be hwnd:HEX", nameof(source));
            FillWindowGeometry(hwnd);
            item = WgcInterop.CreateItemForWindow(hwnd);
        }

        _item = item;
        _contentWidth = item.Size.Width;
        _contentHeight = item.Size.Height;
        _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(
            _winRtDevice,
            DirectXPixelFormat.B8G8R8A8UIntNormalized,
            2,
            item.Size);
        _closedHandler = (_, _) =>
        {
            lock (_gate)
            {
                _tracker.InvalidateLatest();
                _history.Clear();
                LastFailure = CaptureFailureReason.SourceClosed;
            }
            CaptureFailed?.Invoke(this, CaptureFailureReason.SourceClosed);
            _ = StopAsync();
        };
        item.Closed += _closedHandler;
        _session = _pool.CreateCaptureSession(item);
        _session.IsCursorCaptureEnabled = false;
        _session.StartCapture();
    }

    private void DisposeWgc_NoLock()
    {
        if (_item is not null && _closedHandler is not null)
            _item.Closed -= _closedHandler;
        _session?.Dispose();
        _session = null;
        _pool?.Dispose();
        _pool = null;
        _item = null;
        _closedHandler = null;
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            TearDown_NoLock();
        }

        return Task.CompletedTask;
    }

    public CaptureFrame? TryGetLatestFrame() => _tracker.Latest;

    public void Observe(CaptureFrame frame) => _history.Ingest(frame);

    public IReadOnlyList<CaptureFrame> RecentFrames(int count) => _history.Recent(count);

    public IReadOnlyList<CaptureFrame> FramesBetween(DateTimeOffset from, DateTimeOffset to) => _history.Between(from, to);

    public void InvalidateLatest(CaptureFailureReason reason)
    {
        lock (_gate)
        {
            _tracker.InvalidateLatest();
            _history.Clear();
            if (reason != CaptureFailureReason.None)
            {
                LastFailure = reason;
            }
        }

        if (reason != CaptureFailureReason.None)
        {
            CaptureFailed?.Invoke(this, reason);
        }
    }

    public async Task<CaptureFrame?> CaptureOneAsync(ObservationSource source, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var tcs = new TaskCompletionSource<CaptureFrame>(TaskCreationOptions.RunContinuationsAsynchronously);

        void Handler(object? sender, CaptureFrame frame) => tcs.TrySetResult(frame);

        // 2026-12-28：整体超时只计一次（此前 Start 和等帧各算一份，最长会等 2×timeout）；
        // WGC 占预算的 60%，超时/失败/异常时立刻用 GDI BitBlt 兜底，不再直接返回「无画面」。
        var effective = timeout > TimeSpan.Zero ? timeout : TimeSpan.FromSeconds(8);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(effective);
        var token = timeoutCts.Token;
        CaptureFrame? Fallback()
        {
            if (cancellationToken.IsCancellationRequested) return null;
            var fallback = GdiScreenCapture.Capture(source, _sourceVersion, out var error);
            if (fallback is null) _logger.LogWarning("GDI fallback capture failed for {Source}: {Error}", source.Id, error);
            return fallback;
        }
        FrameArrived += Handler;
        try
        {
            using var wgcCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            wgcCts.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(300, effective.TotalMilliseconds * 0.6)));
            var wgcToken = wgcCts.Token;
            try
            {
                var start = StartAsync(source, wgcToken);
                var started = await Task.WhenAny(start, Task.Delay(Timeout.InfiniteTimeSpan, wgcToken)).ConfigureAwait(false);
                if (started != start) return Fallback();
                await start.ConfigureAwait(false);
                using var reg = wgcToken.Register(() => tcs.TrySetCanceled(wgcToken));
                var completed = await Task.WhenAny(tcs.Task, Task.Delay(Timeout.InfiniteTimeSpan, wgcToken)).ConfigureAwait(false);
                if (completed == tcs.Task) return await tcs.Task.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "WGC one-shot capture failed for {Source}; trying GDI fallback", source.Id);
            }
            return Fallback();
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return Fallback();
        }
        finally
        {
            FrameArrived -= Handler;
            await StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await StopAsync().ConfigureAwait(false);
        lock (_gate)
        {
            _winRtDevice = null;
            _d3d?.Dispose();
            _d3d = null;
        }
    }

    private void SampleFrame(object? state)
    {
        if (!Monitor.TryEnter(_gate)) return;
        try
        {
            if (state is Direct3D11CaptureFramePool pool && pool == _pool)
                ReadFrame(pool);
        }
        finally { Monitor.Exit(_gate); }
    }

    /// <summary>GDI 兜底连续采集（WGC 启动失败/不支持时）。</summary>
    private void SampleFallbackFrame(object? state)
    {
        if (!Monitor.TryEnter(_gate)) return;
        try
        {
            if (!_gdiFallback || _active is not { } source) return;
            var frame = GdiScreenCapture.Capture(source, _sourceVersion, out var error);
            if (frame is null)
            {
                RecordFrameFailure(new InvalidOperationException("gdi_fallback_failed: " + error));
                return;
            }
            _frameErrors = 0;
            if (_tracker.Ingest(frame, out var publish))
            {
                _history.Ingest(publish);
                FrameArrived?.Invoke(this, publish);
            }
        }
        catch (Exception ex)
        {
            RecordFrameFailure(ex);
        }
        finally { Monitor.Exit(_gate); }
    }

    private void RecordFrameFailure(Exception ex)
    {
        _frameErrors++;
        _logger.LogWarning(ex, "Frame processing failed ({Errors}/3)", _frameErrors);
        if (_frameErrors < 3) return; // 单帧偶发错误不终止整个观察流
        if (_frameErrors > 3) return; // 同一故障链只通知一次，避免每秒重复弹提示
        LastFailure = CaptureFailureReason.Unknown;
        CaptureFailed?.Invoke(this, LastFailure);
    }

    private static Direct3D11CaptureFrame? TakeLatest(Direct3D11CaptureFramePool pool)
    {
        var first = pool.TryGetNextFrame();
        if (first is null) return null;
        var second = pool.TryGetNextFrame();
        if (second is null) return first;
        first.Dispose();
        return second;
    }

    private void ReadFrame(Direct3D11CaptureFramePool sender)
    {
        try
        {
            using var frame = TakeLatest(sender);
            if (frame is null || _d3d is null || _active is not { } source || sender != _pool) return;
            var sourceVersion = _sourceVersion;

            // 尺寸变化时重建池
            if (frame.ContentSize.Width != _contentWidth || frame.ContentSize.Height != _contentHeight)
            {
                _contentWidth = frame.ContentSize.Width;
                _contentHeight = frame.ContentSize.Height;
                sender.Recreate(
                    _winRtDevice,
                    DirectXPixelFormat.B8G8R8A8UIntNormalized,
                    2,
                    frame.ContentSize);
            }

            using var surfaceTex = CreateSharpDxTexture(frame.Surface);
            var desc = surfaceTex.Description;
            using var staging = new Texture2D(_d3d, new Texture2DDescription
            {
                Width = desc.Width,
                Height = desc.Height,
                MipLevels = 1,
                ArraySize = 1,
                Format = desc.Format,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging,
                CpuAccessFlags = CpuAccessFlags.Read,
                BindFlags = BindFlags.None
            });
            _d3d.ImmediateContext.CopyResource(surfaceTex, staging);
            var mapped = _d3d.ImmediateContext.MapSubresource(staging, 0, MapMode.Read, MapFlags.None);
            byte[] pixels;
            try
            {
                var h = desc.Height;
                var w = desc.Width;
                var srcStride = mapped.RowPitch;
                pixels = new byte[w * h * 4];
                unsafe
                {
                    var src = (byte*)mapped.DataPointer.ToPointer();
                    fixed (byte* dstBase = pixels)
                    {
                        for (var y = 0; y < h; y++)
                        {
                            System.Buffer.MemoryCopy(src + y * srcStride, dstBase + y * w * 4, w * 4, w * 4);
                        }
                    }
                }
            }
            finally
            {
                _d3d.ImmediateContext.UnmapSubresource(staging, 0);
            }

            var id = Interlocked.Increment(ref _frameId);
            var transform = new CoordinateTransform(
                ScaleX: 1,
                ScaleY: 1,
                CropOriginX: 0,
                CropOriginY: 0,
                DesktopOriginX: _desktopOriginX,
                DesktopOriginY: _desktopOriginY,
                DpiScaleX: _dpiScaleX,
                DpiScaleY: _dpiScaleY);
            if (source.Kind == ObservationSourceKind.Window)
            {
                // 内容可能未变，但窗口移动也会让旧标注失去位置依据。
                transform = GetWindowTransform(ObservationSourceEnumerator.TryResolveWindow(source), transform);
            }

            var captureFrame = new CaptureFrame(
                id,
                DateTimeOffset.UtcNow,
                sourceVersion,
                source.Id,
                desc.Width,
                desc.Height,
                transform,
                pixels);

            // S3-B 逐应用隐私：被排除应用的可见窗口在帧里涂黑，避免进入模型输入与帧历史。
            var privacy = _privacyOverride ?? AgentPrivacyPolicy.Active;
            if (privacy.HasExclusions)
            {
                var excluded = PrivacyWindowScanner.ExcludedRects(privacy);
                if (excluded.Count > 0)
                {
                    var regions = excluded.Select(r => WindowMasker.ToImageRegion(r.X, r.Y, r.X + r.Width, r.Y + r.Height, transform)).ToArray();
                    WindowMasker.Apply(pixels, desc.Width, desc.Height, regions);
                }
            }

            if (sender == _pool && _tracker.Ingest(captureFrame, out var publish))
            {
                _history.Ingest(publish);
                FrameArrived?.Invoke(this, publish);
            }
            _frameErrors = 0;
        }
        catch (Exception ex)
        {
            RecordFrameFailure(ex);
        }
    }

    private void EnsureDevice_NoLock()
    {
        if (_d3d is not null && _winRtDevice is not null) return;
        _d3d = new Device(SharpDX.Direct3D.DriverType.Hardware, DeviceCreationFlags.BgraSupport);
        using var dxgi = _d3d.QueryInterface<SharpDX.DXGI.Device>();
        _winRtDevice = WgcInterop.CreateDirect3DDevice(dxgi.NativePointer);
    }

    private void TearDown_NoLock()
    {
        _sampleTimer?.Dispose();
        _sampleTimer = null;
        DisposeWgc_NoLock();
        _gdiFallback = false;
        _capturing = false;
        _frameErrors = 0;
        _active = null;
        _tracker.Reset();
    }

    private void FillMonitorGeometry(IntPtr hmon)
    {
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (GetMonitorInfo(hmon, ref info))
        {
            _desktopOriginX = info.rcMonitor.Left;
            _desktopOriginY = info.rcMonitor.Top;
        }
        else
        {
            _desktopOriginX = 0;
            _desktopOriginY = 0;
        }

        // 简化：按主屏系统 DPI；多屏精细 DPI 可后续补
        var dpi = GetDpiForSystem();
        _dpiScaleX = dpi / 96.0;
        _dpiScaleY = dpi / 96.0;
    }

    private void FillWindowGeometry(IntPtr hwnd)
    {
        var transform = GetWindowTransform(hwnd, CoordinateTransform.Identity);
        _desktopOriginX = transform.DesktopOriginX;
        _desktopOriginY = transform.DesktopOriginY;
        _dpiScaleX = transform.DpiScaleX;
        _dpiScaleY = transform.DpiScaleY;
    }

    private static CoordinateTransform GetWindowTransform(IntPtr hwnd, CoordinateTransform fallback)
    {
        if (!GetWindowRect(hwnd, out var bounds)) return fallback;
        var dpi = GetDpiForWindow(hwnd);
        return fallback with
        {
            DesktopOriginX = bounds.Left,
            DesktopOriginY = bounds.Top,
            DpiScaleX = dpi == 0 ? fallback.DpiScaleX : dpi / 96.0,
            DpiScaleY = dpi == 0 ? fallback.DpiScaleY : dpi / 96.0
        };
    }

    private static Texture2D CreateSharpDxTexture(IDirect3DSurface surface)
    {
        var access = surface.As<IDirect3DDxgiInterfaceAccess>();
        var guid = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
        var ptr = access.GetInterface(ref guid);
        return new Texture2D(ptr);
    }

    [ComImport]
    [Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDirect3DDxgiInterfaceAccess
    {
        IntPtr GetInterface(ref Guid iid);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }
}
