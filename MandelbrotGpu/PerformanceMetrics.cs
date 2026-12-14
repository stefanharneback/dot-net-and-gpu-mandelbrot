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
    long ManagedAllocatedBytes,
    bool DrawGpuMsPending = false)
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
    private ulong _previewJobId;
    private ulong _publishedJobId;
    private ulong _displayedJobId;
    private ulong _firstFrameRecordedJobId;
    private double _activeComputeGpuMs;
    private double _publishedComputeGpuMs;
    private long _pendingInputTimestamp;
    private long _activeInputTimestamp;
    private long _previewInputTimestamp;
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
        _previewJobId = 0;
        _firstFramePending = false;
        _activeComputeGpuMs = 0.0;
        _activeInputTimestamp = _pendingInputTimestamp != 0 ? _pendingInputTimestamp : fallbackTimestamp;
        _pendingInputTimestamp = 0;
    }

    public void OnPreviewPublished(ulong jobId, long nowTimestamp)
    {
        if (jobId != _activeJobId || jobId == 0)
            return;

        bool viewChanged = _displayedJobId != jobId;
        _displayedJobId = jobId;
        _previewJobId = jobId;
        _previewInputTimestamp = _activeInputTimestamp;
        _firstFramePending = _firstFrameRecordedJobId != jobId;
        if (viewChanged)
            _latest = _latest with { DrawGpuMs = 0.0, DrawGpuMsPending = true };
        _ = nowTimestamp;
    }

    public void OnJobPublished(
        ulong jobId,
        double cpuSubmitMs,
        double cpuWaitMs,
        double gridBuildMs,
        long allocatedBytes,
        long nowTimestamp)
    {
        bool viewChanged = _displayedJobId != jobId;
        _publishedJobId = jobId;
        _displayedJobId = jobId;
        _publishedComputeGpuMs = _activeComputeGpuMs;
        _publishedInputTimestamp = _activeInputTimestamp;
        _firstFramePending = _firstFrameRecordedJobId != jobId;

        _previewJobId = 0;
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
            ManagedAllocatedBytes = allocatedBytes,
            DrawGpuMs = viewChanged ? 0.0 : _latest.DrawGpuMs,
            DrawGpuMsPending = viewChanged || _latest.DrawGpuMsPending
        };
    }

    public void OnFrameRendered(ulong renderedJobId, double drawCpuSubmitMs, long nowTimestamp)
    {
        double firstFrameMs = _latest.FirstFrameLatencyMs;
        bool matchesPublished = _publishedJobId != 0 && renderedJobId == _publishedJobId;
        bool matchesPreview = _previewJobId != 0 && renderedJobId == _previewJobId;
        if (_firstFramePending && (matchesPublished || matchesPreview) && _firstFrameRecordedJobId != renderedJobId)
        {
            _firstFramePending = false;
            _firstFrameRecordedJobId = renderedJobId;
            long inputTs = matchesPublished ? _publishedInputTimestamp : _previewInputTimestamp;
            firstFrameMs = inputTs != 0
                ? Stopwatch.GetElapsedTime(inputTs, nowTimestamp).TotalMilliseconds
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
            if (timing.JobId == 0 || timing.JobId != _displayedJobId)
                return false;

            _latest = _latest with { DrawGpuMs = timing.ElapsedMs, DrawGpuMsPending = false };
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
