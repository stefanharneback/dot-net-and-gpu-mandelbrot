namespace MandelbrotGpu;

/// <summary>
/// Bounded GPU resource and dispatch budgets enforced across rapid compute restarts.
/// </summary>
public readonly record struct ComputeResourceLimits(
    int MaxLiveSurfaces,
    long MaxLiveSurfaceBytes,
    int MaxGlobalOutstandingDispatches,
    long MaxGlobalOutstandingWorkUnits);

/// <summary>
/// Shared resource-limit calculations and capacity checks for compute surfaces and dispatches.
/// Keeps live GPU texture memory and outstanding async dispatches bounded across rapid restarts.
/// </summary>
public static class ComputeResourceLimiter
{
    public const int DefaultMaxLiveSurfaces = 6;
    public const long DefaultMaxLiveSurfaceBytes = 200L * 1024L * 1024L;
    public const int DefaultMaxGlobalOutstandingDispatches = 12;

    public static readonly ComputeResourceLimits DefaultLimits = CreateLimits();

    /// <summary>
    /// Computes the pixel byte footprint of an R32F height-field surface (plus optional RGBA8 auxiliary surface).
    /// </summary>
    public static long CalculateSurfaceBytes(int width, int height) =>
        CalculateSurfaceBytes(width, height, includeAux: false);

    public static long CalculateSurfaceBytes(int width, int height, bool includeAux)
    {
        long safeWidth = Math.Max(width, 1);
        long safeHeight = Math.Max(height, 1);
        long bytesPerPixel = includeAux ? sizeof(float) + 4L : sizeof(float);
        return safeWidth * safeHeight * bytesPerPixel;
    }

    public static long CalculateMaxGlobalOutstandingWorkUnits(
        long maxPassWorkUnits,
        int maxGlobalOutstandingDispatches = DefaultMaxGlobalOutstandingDispatches)
    {
        long safePassBudget = Math.Max(1L, maxPassWorkUnits);
        int safeMaxDispatches = Math.Max(1, maxGlobalOutstandingDispatches);
        try
        {
            return checked(safePassBudget * safeMaxDispatches);
        }
        catch (OverflowException)
        {
            return long.MaxValue;
        }
    }

    public static ComputeResourceLimits CreateLimits(
        long maxPassWorkUnits = MandelbrotCompute.DefaultMaxPassWorkUnits,
        int maxLiveSurfaces = DefaultMaxLiveSurfaces,
        long maxLiveSurfaceBytes = DefaultMaxLiveSurfaceBytes,
        int maxGlobalOutstandingDispatches = DefaultMaxGlobalOutstandingDispatches)
    {
        int safeSurfaces = Math.Max(1, maxLiveSurfaces);
        long safeBytes = Math.Max(1L, maxLiveSurfaceBytes);
        int safeDispatches = Math.Max(1, maxGlobalOutstandingDispatches);
        long maxWorkUnits = CalculateMaxGlobalOutstandingWorkUnits(maxPassWorkUnits, safeDispatches);
        return new ComputeResourceLimits(safeSurfaces, safeBytes, safeDispatches, maxWorkUnits);
    }

    public static bool CanAllocateSurface(
        int currentLiveSurfaces,
        long currentLiveBytes,
        long neededBytes,
        in ComputeResourceLimits limits)
    {
        if (currentLiveSurfaces < 0 || currentLiveBytes < 0 || neededBytes < 0)
            return false;

        return currentLiveSurfaces < limits.MaxLiveSurfaces &&
               neededBytes <= limits.MaxLiveSurfaceBytes - currentLiveBytes;
    }

    /// <summary>
    /// Validates whether a request can ever satisfy the live surface count and memory budget
    /// once transient retired/pooled allocations reclaim, rejecting permanently oversized requests upfront.
    /// </summary>
    public static bool CanRequestEverFit(
        long fullSurfaceBytes,
        long previewSurfaceBytes,
        long pinnedPublishedBytes,
        in ComputeResourceLimits limits,
        out string? reason)
    {
        if (limits.MaxLiveSurfaces < 1 || limits.MaxLiveSurfaceBytes <= 0)
        {
            reason = "Surface budget must allow at least 1 surface and positive bytes.";
            return false;
        }

        if (fullSurfaceBytes <= 0)
        {
            reason = $"Requested full surface byte size ({fullSurfaceBytes}) must be positive.";
            return false;
        }

        if (fullSurfaceBytes > limits.MaxLiveSurfaceBytes)
        {
            reason = $"Full work surface requires {fullSurfaceBytes:N0} bytes, exceeding limit of {limits.MaxLiveSurfaceBytes:N0} bytes.";
            return false;
        }

        if (pinnedPublishedBytes < 0)
        {
            reason = $"Published surface byte size ({pinnedPublishedBytes}) cannot be negative.";
            return false;
        }

        int baseSurfaces = pinnedPublishedBytes > 0 ? 2 : 1;
        if (baseSurfaces > limits.MaxLiveSurfaces)
        {
            reason = $"Need {baseSurfaces} concurrent surfaces, exceeding limit of {limits.MaxLiveSurfaces}.";
            return false;
        }

        if (previewSurfaceBytes > 0)
        {
            if (previewSurfaceBytes > limits.MaxLiveSurfaceBytes)
            {
                reason = $"Preview surface requires {previewSurfaceBytes:N0} bytes, exceeding limit of {limits.MaxLiveSurfaceBytes:N0} bytes.";
                return false;
            }

            if (limits.MaxLiveSurfaces < 2)
            {
                reason = "Coarse preview requires at least 2 live surface slots.";
                return false;
            }

            if (pinnedPublishedBytes > limits.MaxLiveSurfaceBytes - previewSurfaceBytes)
            {
                reason = $"Published ({pinnedPublishedBytes:N0} B) + preview ({previewSurfaceBytes:N0} B) exceeds limit of {limits.MaxLiveSurfaceBytes:N0} bytes.";
                return false;
            }

            if (fullSurfaceBytes > limits.MaxLiveSurfaceBytes - previewSurfaceBytes)
            {
                reason = $"Published preview ({previewSurfaceBytes:N0} B) + full surface ({fullSurfaceBytes:N0} B) exceeds limit of {limits.MaxLiveSurfaceBytes:N0} bytes.";
                return false;
            }
        }
        else if (pinnedPublishedBytes > limits.MaxLiveSurfaceBytes - fullSurfaceBytes)
        {
            reason = $"Published ({pinnedPublishedBytes:N0} B) + full surface ({fullSurfaceBytes:N0} B) exceeds limit of {limits.MaxLiveSurfaceBytes:N0} bytes.";
            return false;
        }

        reason = null;
        return true;
    }

    public static bool CanSubmitDispatch(
        int currentOutstandingDispatches,
        long currentOutstandingWorkUnits,
        long nextWorkUnits,
        in ComputeResourceLimits limits)
    {
        long safeWork = Math.Max(0L, nextWorkUnits);
        if (currentOutstandingDispatches == 0 && currentOutstandingWorkUnits == 0)
            return limits.MaxGlobalOutstandingDispatches > 0;

        return currentOutstandingDispatches < limits.MaxGlobalOutstandingDispatches &&
               currentOutstandingWorkUnits + safeWork <= limits.MaxGlobalOutstandingWorkUnits;
    }

    public static int CalculateAllowedDispatchBatch(
        int currentOutstandingDispatches,
        long currentOutstandingWorkUnits,
        long workUnitsPerDispatch,
        int desiredBatchCount,
        in ComputeResourceLimits limits)
    {
        if (desiredBatchCount <= 0)
            return 0;

        int remainingSlots = limits.MaxGlobalOutstandingDispatches - currentOutstandingDispatches;
        if (remainingSlots <= 0)
            return 0;

        long safePerDispatch = Math.Max(1L, workUnitsPerDispatch);
        long remainingWork = limits.MaxGlobalOutstandingWorkUnits - currentOutstandingWorkUnits;
        int workSlots = remainingWork >= 0
            ? (int)Math.Min(int.MaxValue, remainingWork / safePerDispatch)
            : 0;

        int allowed = Math.Min(desiredBatchCount, Math.Min(remainingSlots, workSlots));
        if (allowed == 0 && currentOutstandingDispatches == 0 && currentOutstandingWorkUnits == 0)
            return 1;

        return Math.Max(0, allowed);
    }
}

/// <summary>
/// Request descriptor for deterministic capacity-limiter simulation and unit testing.
/// </summary>
internal readonly record struct TrackedComputeRequest<T>(
    int Width,
    int Height,
    int PreviewWidth,
    int PreviewHeight,
    int TileCount,
    long WorkUnitsPerTile,
    long PreviewWorkUnits,
    T Payload);

/// <summary>
/// Deterministic model of R1 surface pooling, lazy work-surface allocation, global dispatch/work caps,
/// and latest-request coalescing under delayed fences for CPU-only verification.
/// </summary>
internal sealed class ComputeCapacityTracker<T>
{
    private readonly record struct SimulatedSurface(long Bytes, bool IsPreview);

    private sealed class ActiveJobModel
    {
        public required TrackedComputeRequest<T> Request { get; init; }
        public SimulatedSurface? PreviewSurface { get; set; }
        public SimulatedSurface? WorkSurface { get; set; }
        public bool PreviewSubmitted { get; set; }
        public bool PreviewCompleted { get; set; }
        public int SubmittedTiles { get; set; }
        public int CompletedTiles { get; set; }
        public int InFlightDispatches { get; set; }
        public long InFlightWorkUnits { get; set; }
        public RetiredBatch? RetiredPreview { get; set; }
        public RetiredBatch? RetiredWork { get; set; }
    }

    private sealed class RetiredBatch
    {
        public required SimulatedSurface Surface { get; init; }
        public int Dispatches { get; set; }
        public long WorkUnits { get; set; }
    }

    private readonly List<RetiredBatch> _retired = new();
    private readonly List<SimulatedSurface> _free = new();
    private readonly Queue<(ActiveJobModel Job, bool IsPreview, int Dispatches, long WorkUnits)> _fenceQueue = new();

    private SimulatedSurface? _published;
    private TrackedComputeRequest<T>? _deferred;
    private ActiveJobModel? _active;

    public ComputeCapacityTracker(ComputeResourceLimits limits)
    {
        Limits = limits;
    }

    public ComputeResourceLimits Limits { get; }
    public int LiveSurfaceCount =>
        (_published.HasValue ? 1 : 0) +
        (_active?.PreviewSurface.HasValue == true ? 1 : 0) +
        (_active?.WorkSurface.HasValue == true ? 1 : 0) +
        _retired.Count +
        _free.Count;

    public long LiveSurfaceBytes
    {
        get
        {
            long bytes = _published?.Bytes ?? 0L;
            if (_active?.PreviewSurface is { } prev) bytes += prev.Bytes;
            if (_active?.WorkSurface is { } work) bytes += work.Bytes;
            foreach (RetiredBatch batch in _retired) bytes += batch.Surface.Bytes;
            foreach (SimulatedSurface free in _free) bytes += free.Bytes;
            return bytes;
        }
    }

    public int OutstandingDispatches
    {
        get
        {
            int count = _active?.InFlightDispatches ?? 0;
            foreach (RetiredBatch batch in _retired) count += batch.Dispatches;
            return count;
        }
    }

    public long OutstandingWorkUnits
    {
        get
        {
            long work = _active?.InFlightWorkUnits ?? 0L;
            foreach (RetiredBatch batch in _retired) work += batch.WorkUnits;
            return work;
        }
    }

    public bool HasPendingRequest => _active != null || _deferred.HasValue;
    public int DeferredCoalesceCount { get; private set; }
    public int PeakLiveSurfaces { get; private set; }
    public long PeakLiveSurfaceBytes { get; private set; }
    public int PeakOutstandingDispatches { get; private set; }
    public long PeakOutstandingWorkUnits { get; private set; }
    public int TotalAllocatedSurfaces { get; private set; }
    public int TotalWorkSurfacesAllocated { get; private set; }
    public T? LastPublishedPayload { get; private set; }
    public bool LastPublishedComplete { get; private set; }

    public void SubmitRestart(TrackedComputeRequest<T> request)
    {
        long fullBytes = ComputeResourceLimiter.CalculateSurfaceBytes(request.Width, request.Height);
        long previewBytes = request.PreviewWidth > 0 && request.PreviewHeight > 0
            ? ComputeResourceLimiter.CalculateSurfaceBytes(request.PreviewWidth, request.PreviewHeight)
            : 0L;
        long pinnedPublishedBytes = _published?.Bytes ?? 0L;

        if (previewBytes > 0 &&
            !ComputeResourceLimiter.CanRequestEverFit(fullBytes, previewBytes, pinnedPublishedBytes, Limits, out _) &&
            ComputeResourceLimiter.CanRequestEverFit(fullBytes, 0L, pinnedPublishedBytes, Limits, out _))
        {
            request = request with { PreviewWidth = 0, PreviewHeight = 0, PreviewWorkUnits = 0 };
            previewBytes = 0L;
        }

        if (!ComputeResourceLimiter.CanRequestEverFit(fullBytes, previewBytes, pinnedPublishedBytes, Limits, out string? reason))
            throw new InvalidOperationException($"Compute request exceeds GPU surface budget: {reason}");

        RetireActive();

        if (_deferred.HasValue)
            DeferredCoalesceCount++;

        _deferred = request;
        TryActivateDeferred();
        RecordPeaks();
    }

    public void Step(int desiredBatchTiles = 6)
    {
        if (_active == null && _deferred.HasValue)
            TryActivateDeferred();

        if (_active == null)
        {
            RecordPeaks();
            return;
        }

        if (_active.Request.PreviewWidth > 0 && !_active.PreviewSubmitted)
        {
            if (ComputeResourceLimiter.CanSubmitDispatch(
                    OutstandingDispatches,
                    OutstandingWorkUnits,
                    _active.Request.PreviewWorkUnits,
                    Limits) &&
                TryAcquireSurface(
                    ComputeResourceLimiter.CalculateSurfaceBytes(_active.Request.PreviewWidth, _active.Request.PreviewHeight),
                    isPreview: true,
                    out SimulatedSurface prevSurface))
            {
                _active.PreviewSurface = prevSurface;
                _active.PreviewSubmitted = true;
                _active.InFlightDispatches++;
                _active.InFlightWorkUnits += _active.Request.PreviewWorkUnits;
                _fenceQueue.Enqueue((_active, true, 1, _active.Request.PreviewWorkUnits));
                RecordPeaks();
                return;
            }
        }

        if (_active.SubmittedTiles < _active.Request.TileCount)
        {
            if (_active.WorkSurface == null)
            {
                long needed = ComputeResourceLimiter.CalculateSurfaceBytes(_active.Request.Width, _active.Request.Height);
                if (!TryAcquireSurface(needed, isPreview: false, out SimulatedSurface workSurface))
                {
                    RecordPeaks();
                    return;
                }
                _active.WorkSurface = workSurface;
                TotalWorkSurfacesAllocated++;
            }

            int remaining = _active.Request.TileCount - _active.SubmittedTiles;
            int batch = ComputeResourceLimiter.CalculateAllowedDispatchBatch(
                OutstandingDispatches,
                OutstandingWorkUnits,
                _active.Request.WorkUnitsPerTile,
                Math.Min(desiredBatchTiles, remaining),
                Limits);

            if (batch > 0)
            {
                long batchWork = _active.Request.WorkUnitsPerTile * batch;
                _active.SubmittedTiles += batch;
                _active.InFlightDispatches += batch;
                _active.InFlightWorkUnits += batchWork;
                _fenceQueue.Enqueue((_active, false, batch, batchWork));
            }
        }

        RecordPeaks();
    }

    public bool SignalNextFence()
    {
        if (_fenceQueue.Count == 0)
            return false;

        var entry = _fenceQueue.Dequeue();
        if (ReferenceEquals(entry.Job, _active))
        {
            entry.Job.InFlightDispatches = Math.Max(0, entry.Job.InFlightDispatches - entry.Dispatches);
            entry.Job.InFlightWorkUnits = Math.Max(0L, entry.Job.InFlightWorkUnits - entry.WorkUnits);
            if (entry.IsPreview)
            {
                entry.Job.PreviewCompleted = true;
                LastPublishedPayload = entry.Job.Request.Payload;
                LastPublishedComplete = false;
            }
            else
            {
                entry.Job.CompletedTiles += entry.Dispatches;
                if (entry.Job.CompletedTiles >= entry.Job.Request.TileCount && entry.Job.WorkSurface is { } finished)
                {
                    if (_published.HasValue)
                        ReturnToPool(_published.Value);
                    _published = finished;
                    entry.Job.WorkSurface = null;
                    if (entry.Job.PreviewSurface is { } prev)
                    {
                        ReturnToPool(prev);
                        entry.Job.PreviewSurface = null;
                    }
                    LastPublishedPayload = entry.Job.Request.Payload;
                    LastPublishedComplete = true;
                    _active = null;
                }
            }
        }
        else
        {
            RetiredBatch? target = entry.IsPreview ? entry.Job.RetiredPreview : entry.Job.RetiredWork;
            if (target != null)
            {
                target.Dispatches = Math.Max(0, target.Dispatches - entry.Dispatches);
                target.WorkUnits = Math.Max(0L, target.WorkUnits - entry.WorkUnits);
                if (target.Dispatches == 0)
                {
                    _retired.Remove(target);
                    ReturnToPool(target.Surface);
                    if (entry.IsPreview)
                        entry.Job.RetiredPreview = null;
                    else
                        entry.Job.RetiredWork = null;
                }
            }
        }

        if (_active == null && _deferred.HasValue)
            TryActivateDeferred();

        RecordPeaks();
        return true;
    }

    public void DrainAll(int desiredBatchTiles = 6)
    {
        int guard = 0;
        while ((HasPendingRequest || _fenceQueue.Count > 0) && guard++ < 10_000)
        {
            Step(desiredBatchTiles);
            if (!SignalNextFence() && HasPendingRequest)
            {
                if (_fenceQueue.Count == 0 && _active == null && _deferred.HasValue)
                    TryActivateDeferred();
                if (!HasPendingRequest && _fenceQueue.Count == 0)
                    break;
            }
        }
    }

    private void RetireActive()
    {
        if (_active == null)
            return;

        ActiveJobModel job = _active;
        _active = null;

        bool previewInFlight = job.PreviewSubmitted && !job.PreviewCompleted;
        int previewDispatches = previewInFlight ? 1 : 0;
        long previewWork = previewInFlight ? job.Request.PreviewWorkUnits : 0L;

        int workDispatches = Math.Max(0, job.InFlightDispatches - previewDispatches);
        long workUnits = Math.Max(0L, job.InFlightWorkUnits - previewWork);

        if (job.WorkSurface is { } work)
        {
            if (workDispatches > 0)
            {
                var retired = new RetiredBatch
                {
                    Surface = work,
                    Dispatches = workDispatches,
                    WorkUnits = workUnits
                };
                job.RetiredWork = retired;
                _retired.Add(retired);
            }
            else
            {
                ReturnToPool(work);
            }
            job.WorkSurface = null;
        }

        if (job.PreviewSurface is { } prev)
        {
            if (previewInFlight)
            {
                var retired = new RetiredBatch
                {
                    Surface = prev,
                    Dispatches = 1,
                    WorkUnits = previewWork
                };
                job.RetiredPreview = retired;
                _retired.Add(retired);
            }
            else
            {
                ReturnToPool(prev);
            }
            job.PreviewSurface = null;
        }
    }

    private void TryActivateDeferred()
    {
        if (_active != null || !_deferred.HasValue)
            return;

        if (OutstandingDispatches >= Limits.MaxGlobalOutstandingDispatches ||
            OutstandingWorkUnits >= Limits.MaxGlobalOutstandingWorkUnits)
        {
            return;
        }

        TrackedComputeRequest<T> next = _deferred.Value;
        bool hasPreview = next.PreviewWidth > 0;
        long neededInitialBytes = hasPreview
            ? ComputeResourceLimiter.CalculateSurfaceBytes(next.PreviewWidth, next.PreviewHeight)
            : ComputeResourceLimiter.CalculateSurfaceBytes(next.Width, next.Height);

        TrimFreePoolForAllocation(neededInitialBytes);
        if (!ComputeResourceLimiter.CanAllocateSurface(LiveSurfaceCount, LiveSurfaceBytes, neededInitialBytes, Limits))
        {
            int matchingFreeIndex = FindFreeIndex(neededInitialBytes);
            if (matchingFreeIndex < 0)
                return;
        }

        _deferred = null;
        _active = new ActiveJobModel { Request = next };
    }

    private bool TryAcquireSurface(long bytes, bool isPreview, out SimulatedSurface surface)
    {
        int freeIndex = FindFreeIndex(bytes);
        if (freeIndex >= 0)
        {
            surface = _free[freeIndex];
            _free.RemoveAt(freeIndex);
            return true;
        }

        TrimFreePoolForAllocation(bytes);
        if (!ComputeResourceLimiter.CanAllocateSurface(LiveSurfaceCount, LiveSurfaceBytes, bytes, Limits))
        {
            surface = default;
            return false;
        }

        TotalAllocatedSurfaces++;
        surface = new SimulatedSurface(bytes, isPreview);
        return true;
    }

    private int FindFreeIndex(long bytes)
    {
        for (int i = 0; i < _free.Count; i++)
        {
            if (_free[i].Bytes == bytes)
                return i;
        }
        return -1;
    }

    private void TrimFreePoolForAllocation(long neededBytes)
    {
        while (_free.Count > 0 &&
               (LiveSurfaceCount >= Limits.MaxLiveSurfaces || LiveSurfaceBytes + neededBytes > Limits.MaxLiveSurfaceBytes))
        {
            _free.RemoveAt(_free.Count - 1);
        }
    }

    private void ReturnToPool(SimulatedSurface surface)
    {
        _free.Add(surface);
        while (_free.Count > 2 ||
               LiveSurfaceCount > Limits.MaxLiveSurfaces ||
               LiveSurfaceBytes > Limits.MaxLiveSurfaceBytes)
        {
            _free.RemoveAt(0);
            if (_free.Count == 0)
                break;
        }
    }

    private void RecordPeaks()
    {
        PeakLiveSurfaces = Math.Max(PeakLiveSurfaces, LiveSurfaceCount);
        PeakLiveSurfaceBytes = Math.Max(PeakLiveSurfaceBytes, LiveSurfaceBytes);
        PeakOutstandingDispatches = Math.Max(PeakOutstandingDispatches, OutstandingDispatches);
        PeakOutstandingWorkUnits = Math.Max(PeakOutstandingWorkUnits, OutstandingWorkUnits);
    }
}
