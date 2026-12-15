using Silk.NET.OpenGL;

namespace MandelbrotGpu;

internal enum GpuTimingCategory
{
    Compute,
    Draw
}

internal readonly record struct CompletedGpuTiming(
    ulong JobId,
    GpuTimingCategory Category,
    double ElapsedMs,
    ulong DrawId = 0,
    bool IsTopDownMode = false,
    bool IsPreviewFrame = false);

/// <summary>
/// Pools OpenGL <c>GL_TIME_ELAPSED</c> queries and polls completed timestamps without blocking the render loop.
/// </summary>
internal sealed class GpuTimerQueryPool : IDisposable
{
    private readonly record struct PendingQuery(
        uint QueryId,
        ulong JobId,
        GpuTimingCategory Category,
        ulong DrawId,
        bool IsTopDownMode,
        bool IsPreviewFrame);

    private readonly GL _gl;
    private readonly Stack<uint> _freeQueries = new();
    private readonly Queue<PendingQuery> _pendingQueries = new();

    private uint _activeQuery;
    private ulong _activeJobId;
    private GpuTimingCategory _activeCategory;
    private ulong _activeDrawId;
    private bool _activeIsTopDownMode;
    private bool _activeIsPreviewFrame;
    private ulong _nextDrawId = 1;
    private bool _disposed;

    public GpuTimerQueryPool(GL gl)
    {
        _gl = gl;
    }

    public int PendingQueryCount => _pendingQueries.Count;

    public bool Begin(ulong jobId, GpuTimingCategory category) =>
        BeginInternal(jobId, category, drawId: 0, isTopDownMode: false, isPreviewFrame: false);

    public bool BeginDraw(ulong jobId, bool isTopDownMode, bool isPreviewFrame, out ulong drawId)
    {
        if (_disposed || _activeQuery != 0)
        {
            drawId = 0;
            return false;
        }

        drawId = _nextDrawId++;
        return BeginInternal(jobId, GpuTimingCategory.Draw, drawId, isTopDownMode, isPreviewFrame);
    }

    private bool BeginInternal(
        ulong jobId,
        GpuTimingCategory category,
        ulong drawId,
        bool isTopDownMode,
        bool isPreviewFrame)
    {
        if (_disposed || _activeQuery != 0)
            return false;

        uint queryId = _freeQueries.Count > 0 ? _freeQueries.Pop() : _gl.GenQuery();
        _gl.BeginQuery(QueryTarget.TimeElapsed, queryId);
        _activeQuery = queryId;
        _activeJobId = jobId;
        _activeCategory = category;
        _activeDrawId = drawId;
        _activeIsTopDownMode = isTopDownMode;
        _activeIsPreviewFrame = isPreviewFrame;
        return true;
    }

    public void End()
    {
        if (_disposed || _activeQuery == 0)
            return;

        _gl.EndQuery(QueryTarget.TimeElapsed);
        _pendingQueries.Enqueue(new PendingQuery(
            _activeQuery,
            _activeJobId,
            _activeCategory,
            _activeDrawId,
            _activeIsTopDownMode,
            _activeIsPreviewFrame));
        _activeQuery = 0;
        _activeDrawId = 0;
        _activeIsTopDownMode = false;
        _activeIsPreviewFrame = false;
    }

    public void PollCompleted(List<CompletedGpuTiming> results)
    {
        results.Clear();
        if (_disposed)
            return;

        while (_pendingQueries.Count > 0)
        {
            PendingQuery pending = _pendingQueries.Peek();
            _gl.GetQueryObject(pending.QueryId, QueryObjectParameterName.ResultAvailable, out uint available);
            if (available == 0)
                break;

            _pendingQueries.Dequeue();
            _gl.GetQueryObject(pending.QueryId, QueryObjectParameterName.Result, out ulong elapsedNanoseconds);
            _freeQueries.Push(pending.QueryId);

            results.Add(new CompletedGpuTiming(
                pending.JobId,
                pending.Category,
                elapsedNanoseconds / 1_000_000.0,
                pending.DrawId,
                pending.IsTopDownMode,
                pending.IsPreviewFrame));
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        if (_activeQuery != 0)
        {
            try
            {
                _gl.EndQuery(QueryTarget.TimeElapsed);
            }
            catch
            {
                // Ignore query end errors during context teardown.
            }

            _gl.DeleteQuery(_activeQuery);
            _activeQuery = 0;
        }

        while (_pendingQueries.Count > 0)
            _gl.DeleteQuery(_pendingQueries.Dequeue().QueryId);

        while (_freeQueries.Count > 0)
            _gl.DeleteQuery(_freeQueries.Pop());
    }
}
