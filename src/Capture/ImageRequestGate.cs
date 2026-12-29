namespace OurSky.Capture;

/// <summary>
/// 云端图像请求闸门（C2.4 / P2 出口）：无活动任务时不得发图；
/// 本地采集次数与云端请求次数分开统计。
/// </summary>
public sealed class ImageRequestGate
{
    private long _cloudImageRequests;
    private long _deniedNoTask;
    private long _deniedNoFrame;

    public long CloudImageRequests => Interlocked.Read(ref _cloudImageRequests);
    public long DeniedNoTask => Interlocked.Read(ref _deniedNoTask);
    public long DeniedNoFrame => Interlocked.Read(ref _deniedNoFrame);

    /// <summary>尝试发起一次云端看图请求。返回 false 时不得附带图像。</summary>
    public bool TryRequest(bool hasActiveTask, bool hasValidFrame, out string denyReason)
    {
        if (!hasActiveTask)
        {
            Interlocked.Increment(ref _deniedNoTask);
            denyReason = "no-active-task";
            return false;
        }

        if (!hasValidFrame)
        {
            Interlocked.Increment(ref _deniedNoFrame);
            denyReason = "no-valid-frame";
            return false;
        }

        Interlocked.Increment(ref _cloudImageRequests);
        denyReason = string.Empty;
        return true;
    }

    public void Reset()
    {
        Interlocked.Exchange(ref _cloudImageRequests, 0);
        Interlocked.Exchange(ref _deniedNoTask, 0);
        Interlocked.Exchange(ref _deniedNoFrame, 0);
    }

    public string FormatReport(CaptureStats captureStats)
        => $"capture={{cap={captureStats.FramesCaptured},pub={captureStats.FramesPublished},coal={captureStats.ChangesCoalesced},stale={captureStats.FramesDiscardedStale}}} cloudImageRequests={CloudImageRequests} deniedNoTask={DeniedNoTask} deniedNoFrame={DeniedNoFrame}";
}
