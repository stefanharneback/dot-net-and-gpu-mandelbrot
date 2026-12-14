using System.Diagnostics;

namespace MandelbrotGpu;

public readonly record struct PerformanceMetrics(
    ulong ComputeJobId,
    double ComputeCpuSubmitMs,
    double ComputeCpuWaitMs,
    double ComputeGpuMs,
    double DrawCpuSubmitMs,
    double DrawGpuMs,
    double GridBuildMs,
    double FirstFrameLatencyMs,
    double CompletionLatencyMs,
    long ManagedAllocatedBytes)
{
    public static PerformanceMetrics Empty => new();
}

/// <summary>
/// Associates asynchronous GPU timer query results with the active/published job
/// so delayed or cancelled queries cannot overwrite newer metrics.
/// </summary>
internal sealed class AsyncMetricsTracker
{
    private PerformanceMetrics _latest = PerformanceMetrics.Empty;
    private ulong _activeJobId;
    private ulong _publishedJobId;
    private double _activeComputeGpuMs;
    private double _publishedComputeGpuMs;
    private long _pendingInputTimestamp;
    private long _activeInputTimestamp;
    private long _publishedInputTimestamp;
    private bool _firstFramePending;

    public PerformanceMetrics Latest => _latest;

    public void RecordPendingInput(long timestamp)
    {
        if (_pendingInputTimestamp == 0)
            _pendingInputTimestamp = timestamp;
    }

    public void OnJobStarted(ulong jobId, long fallbackTimestamp)
    {
        _activeJobId = jobId;
        _activeComputeGpuMs = 0.0;
        _activeInputTimestamp = _pendingInputTimestamp != 0 ? _pendingInputTimestamp : fallbackTimestamp;
        _pendingInputTimestamp = 0;
    }

    public void OnJobPublished(
        ulong jobId,
        double cpuSubmitMs,
        double cpuWaitMs,
        double gridBuildMs,
        long allocatedBytes,
        long nowTimestamp)
    {
        _publishedJobId = jobId;
        _publishedComputeGpuMs = _activeComputeGpuMs;
        _publishedInputTimestamp = _activeInputTimestamp;
        _firstFramePending = true;

        _activeJobId = 0;
        _activeComputeGpuMs = 0.0;

        double completionMs = _publishedInputTimestamp != 0
            ? Stopwatch.GetElapsedTime(_publishedInputTimestamp, nowTimestamp).TotalMilliseconds
            : 0.0;

        _latest = _latest with
        {
            ComputeJobId = jobId,
            ComputeCpuSubmitMs = cpuSubmitMs,
            ComputeCpuWaitMs = cpuWaitMs,
            ComputeGpuMs = _publishedComputeGpuMs,
            GridBuildMs = gridBuildMs,
            CompletionLatencyMs = completionMs,
            ManagedAllocatedBytes = allocatedBytes
        };
    }

    public void OnFrameRendered(ulong renderedJobId, double drawCpuSubmitMs, long nowTimestamp)
    {
        double firstFrameMs = _latest.FirstFrameLatencyMs;
        if (_firstFramePending && renderedJobId == _publishedJobId && _publishedJobId != 0)
        {
            _firstFramePending = false;
            firstFrameMs = _publishedInputTimestamp != 0
                ? Stopwatch.GetElapsedTime(_publishedInputTimestamp, nowTimestamp).TotalMilliseconds
                : 0.0;
        }

        _latest = _latest with
        {
            DrawCpuSubmitMs = drawCpuSubmitMs,
            FirstFrameLatencyMs = firstFrameMs
        };
    }

    public bool ApplyGpuTiming(CompletedGpuTiming timing)
    {
        if (timing.Category == GpuTimingCategory.Draw)
        {
            _latest = _latest with { DrawGpuMs = timing.ElapsedMs };
            return true;
        }

        if (timing.JobId == _activeJobId && _activeJobId != 0)
        {
            _activeComputeGpuMs += timing.ElapsedMs;
            return false;
        }

        if (timing.JobId == _publishedJobId && _publishedJobId != 0)
        {
            _publishedComputeGpuMs += timing.ElapsedMs;
            _latest = _latest with { ComputeGpuMs = _publishedComputeGpuMs };
            return true;
        }

        // Delayed query from a cancelled or superseded job: discard without touching newer metrics.
        return false;
    }
}
