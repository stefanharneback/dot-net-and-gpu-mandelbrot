using System.Diagnostics;
using Silk.NET.OpenGL;

namespace MandelbrotGpu;

public enum PrecisionMode
{
    Auto,
    ForceFP32,
    ForceDF64,
    ForceFP64,
    ForcePerturbation
}

public enum ComputePrecision
{
    FP32,
    DF64,
    FP64,
    Perturbation
}

public enum PrecisionWarningLevel
{
    None,
    Approaching,
    Reached
}

public readonly record struct PrecisionLimitStatus(
    PrecisionWarningLevel Level,
    string Message,
    double MarginRatio);

public readonly record struct CoarsePreviewPlan(
    int Width,
    int Height,
    int MaxIterations,
    DispatchPlan Dispatch);

public readonly record struct DispatchPlan(
    ComputePrecision Precision,
    int TileSize,
    int TileCount,
    int IterationsPerPass,
    int PassesPerTile,
    int TotalPasses,
    long MaxWorkUnitsPerPass)
{
    public bool UseF32 => Precision == ComputePrecision.FP32;
}

/// <summary>
/// GPU-accelerated fractal set computation using specialized OpenGL Compute Shaders.
/// Splits heavy workloads into bounded iteration passes, polls fences without blocking,
/// and isolates in-progress work textures/bounds from the published display surface.
/// </summary>
public sealed class MandelbrotCompute : IDisposable
{
    internal const int WorkgroupSize = 8;
    internal const int MinTileSize = 32;
    internal const long DefaultMaxPassWorkUnits = 1_500_000_000L;
    internal const double DefaultFrameBudgetMs = 10.0; // Leaves time to draw the frame at 60 Hz.
    private const int OrbitStateStrideBytes = 48; // Covers both FP32 (32B) and FP64 (48B) std430 OrbitState structs.
    private const int AuxOrbitStateStrideBytes = 32; // Covers std430 AuxOrbitState struct.
    private const nuint SmallOrbitStateBytes = OrbitStateStrideBytes * 2;
    private const nuint SmallAuxOrbitStateBytes = AuxOrbitStateStrideBytes * 2;
    private const int BufferRangeAlignment = 256; // The largest storage buffer offset alignment that OpenGL allows.
    private const int MaxOpenTiles = ComputeResourceLimiter.DefaultMaxGlobalOutstandingDispatches;
    private const int ActiveCountBufferBytes = MaxOpenTiles * BufferRangeAlignment; // One counter for each open tile.
    private const int MaxPooledFreeSurfaces = 2;
    private const long ExtendedRangeCost = 16L; // Measured time per iteration relative to the ordinary perturbation kernel.
    private const long MinPreviewPassIterations = 64L;
    private const double PreviewIterationMargin = 1.5; // The earliest a preview can stop, relative to the first escape.

    private readonly record struct ComputeProgramBinding(
        uint Handle,
        int UWidth,
        int UHeight,
        int UTileOffset,
        int UTileMax,
        int UTileWidth,
        int UPassStartIteration,
        int UPassEndIteration,
        int UPersistState,
        int UXMin,
        int UYMin,
        int UXMax,
        int UYMax,
        int UStepX,
        int UStepY,
        int UMaxIterations,
        int UJuliaC,
        int UJuliaCX,
        int UJuliaCY,
        int ULog2PixelStep,
        int UViewScale,
        int UViewExponent,
        int UPrimaryCount,
        int USecondaryCount,
        int UReferenceStride,
        int UReferenceOffset);

    private readonly record struct InFlightPass(
        nint Fence,
        bool IsMultiPass,
        int PassCountSpan,
        long WorkUnits);

    /// <summary>
    /// A tile of a multi-pass job that is not finished. Its index in the job selects its range in the state buffers.
    /// </summary>
    private sealed class OpenTile(int x, int y)
    {
        public int X { get; } = x;
        public int Y { get; } = y;
        public int PassIndex { get; set; }
        public bool InFlight { get; set; }
    }

    private readonly record struct RetiredSurface(
        HeightFieldSurface Surface,
        nint Fence,
        int OutstandingDispatches,
        long OutstandingWorkUnits);

    private readonly record struct ComputeRequestSnapshot(
        ulong JobId,
        int Width,
        int Height,
        int MaxIterations,
        double CenterX,
        double CenterY,
        double Zoom,
        double JuliaX,
        double JuliaY,
        FractalKind FractalType,
        string PrecisionStatus,
        bool EnableAux,
        double XMin,
        double XMax,
        double YMin,
        double YMax,
        DispatchPlan Plan,
        CoarsePreviewPlan? PreviewPlan,
        long AllocatedBefore,
        DeepView? ExactView,
        bool ExtendedRange);

    private sealed unsafe class HeightFieldSurface : IDisposable
    {
        private readonly GL _gl;

        public HeightFieldSurface(GL gl, int width, int height, bool hasAux = false)
        {
            _gl = gl;
            Width = width;
            Height = height;
            HasAux = hasAux;

            HeightTexture = _gl.GenTexture();
            _gl.ActiveTexture(TextureUnit.Texture0);
            _gl.BindTexture(TextureTarget.Texture2D, HeightTexture);
            _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)GLEnum.Linear);
            _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)GLEnum.Linear);
            _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)GLEnum.ClampToEdge);
            _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)GLEnum.ClampToEdge);
            _gl.TexImage2D(
                TextureTarget.Texture2D,
                0,
                (int)InternalFormat.R32f,
                (uint)width,
                (uint)height,
                0,
                PixelFormat.Red,
                PixelType.Float,
                (void*)0);

            if (hasAux)
            {
                AuxTexture = _gl.GenTexture();
                _gl.ActiveTexture(TextureUnit.Texture0);
                _gl.BindTexture(TextureTarget.Texture2D, AuxTexture);
                _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)GLEnum.Linear);
                _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)GLEnum.Linear);
                _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)GLEnum.ClampToEdge);
                _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)GLEnum.ClampToEdge);
                _gl.TexImage2D(
                    TextureTarget.Texture2D,
                    0,
                    (int)InternalFormat.Rgba8,
                    (uint)width,
                    (uint)height,
                    0,
                    PixelFormat.Rgba,
                    PixelType.UnsignedByte,
                    (void*)0);
            }

            BoundsBuffer = _gl.GenBuffer();
            _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, BoundsBuffer);
            _gl.BufferData(BufferTargetARB.ShaderStorageBuffer, 2 * sizeof(uint), null, BufferUsageARB.DynamicCopy);
            _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, 0);
        }

        public uint HeightTexture { get; }
        public uint AuxTexture { get; }
        public bool HasAux { get; }
        public uint BoundsBuffer { get; }
        public int Width { get; }
        public int Height { get; }
        public bool Disposed { get; private set; }

        public void ClearBounds()
        {
            _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, BoundsBuffer);
            ReadOnlySpan<uint> initialMinMax = stackalloc uint[] { 0xFFFFFFFFu, 0u };
            fixed (uint* ptr = initialMinMax)
            {
                _gl.BufferSubData(BufferTargetARB.ShaderStorageBuffer, 0, 2 * sizeof(uint), ptr);
            }
            _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, 0);
        }

        public void Dispose()
        {
            if (Disposed)
                return;

            Disposed = true;
            _gl.DeleteTexture(HeightTexture);
            if (AuxTexture != 0)
                _gl.DeleteTexture(AuxTexture);
            _gl.DeleteBuffer(BoundsBuffer);
        }
    }

    private sealed class ComputeJobState
    {
        public required ulong JobId { get; init; }
        public required int Width { get; init; }
        public required int Height { get; init; }
        public HeightFieldSurface? Surface { get; set; }
        public required DispatchPlan Plan { get; init; }
        public required ComputeProgramBinding Binding { get; init; }
        public required FractalKind FractalType { get; init; }
        public required bool EnableAux { get; init; }
        public required bool ExtendedRange { get; init; }
        public required double CenterX { get; init; }
        public required double CenterY { get; init; }
        public required double Zoom { get; init; }
        public required int MaxIterations { get; init; }
        public required string PrecisionStatus { get; init; }
        public required double XMin { get; init; }
        public required double XMax { get; init; }
        public required double YMin { get; init; }
        public required double YMax { get; init; }
        public required double JuliaX { get; init; }
        public required double JuliaY { get; init; }
        public DeepView? ExactView { get; init; }
        public PerturbationOrbit? Reference { get; set; }
        public bool ReferenceReady { get; set; }
        public double ReferenceOffsetX { get; set; }
        public double ReferenceOffsetY { get; set; }
        public CoarsePreviewPlan? PreviewPlan { get; init; }
        public HeightFieldSurface? PreviewSurface { get; set; }
        public bool PreviewFinished { get; set; }
        public nint PreviewFence { get; set; }
        public long PreviewWorkUnits { get; set; }
        public long PreviewStarted { get; set; }
        public int PreviewIteration { get; set; }
        public int PreviewLimit { get; set; }
        public long PreviewActive { get; set; }
        public long PreviewPeakDecided { get; set; }
        public int NextTileX { get; set; }
        public int NextTileY { get; set; }
        public bool AllTilesStarted { get; set; }
        public OpenTile?[] OpenTiles { get; } = new OpenTile?[MaxOpenTiles];
        public int CompletedPasses { get; set; }
        public long AllocatedBefore { get; init; }
        public double AccumulatedSubmitMs { get; set; }
        public double AccumulatedWaitMs { get; set; }
        public List<InFlightPass> InFlight { get; } = new();
    }

    public PrecisionMode CurrentPrecisionMode { get; set; } = PrecisionMode.Auto;
    public bool EnableCoarsePreview { get; set; }
    public bool EnableAuxiliaryFeatures { get; set; }
    public bool IsComputing { get; private set; }
    public bool HasPendingCompute { get; private set; }
    public float ComputeProgress { get; private set; } = 1f;
    public int LastTileSize { get; private set; }
    public int LastTileCount { get; private set; }
    public int LastPassesPerTile { get; private set; }
    public ComputePrecision LastDispatchPrecision { get; private set; }
    public bool LastDispatchUsedF64 => LastDispatchPrecision == ComputePrecision.FP64;
    private ComputePrecision RequestedPrecision => ResolvePrecision(Width, Height, CenterX, CenterY, Zoom, CurrentPrecisionMode);
    public ComputePrecision ActivePrecision => ResolveSupportedPrecision(RequestedPrecision);
    public PrecisionLimitStatus CurrentPrecisionLimit
    {
        get
        {
            ComputePrecision requested = RequestedPrecision;
            ComputePrecision active = ResolveSupportedPrecision(requested);
            if (requested != active)
                return new(PrecisionWarningLevel.Reached, "Perturbation unavailable for this fractal. Using FP64.", 0);
            if (active == ComputePrecision.Perturbation && ExactView is { ZoomExponent: DeepView.MaxZoomExponent })
                return new(PrecisionWarningLevel.Reached, "Maximum supported zoom reached.", 0);
            return EvaluatePrecisionLimit(Width, Height, CenterX, CenterY, Zoom, active);
        }
    }

    private ComputePrecision ResolveSupportedPrecision(ComputePrecision requested) =>
        requested == ComputePrecision.Perturbation && !PerturbationOrbit.Supports(FractalType)
            ? ComputePrecision.FP64
            : requested;
    public HeightFieldFrame? PublishedFrame { get; private set; }

    public FractalKind FractalType { get; set; } = FractalKind.Mandelbrot;
    public double CenterX { get; set; } = -0.5;
    public double CenterY { get; set; } = 0.0;
    public double Zoom { get; set; } = 1.0;
    internal DeepView? ExactView { get; set; }
    public int MaxIterations { get; set; } = 256;
    public double JuliaConstantX { get; set; } = -0.8;
    public double JuliaConstantY { get; set; } = 0.156;
    public int Width { get; private set; }
    public int Height { get; private set; }
    internal long MaxPassWorkUnits { get; set; } = DefaultMaxPassWorkUnits;
    internal double PreviewTimeoutMs { get; set; } = 2000.0;
    internal bool ForceExtendedRange { get; set; } // Lets a test run both perturbation kernels on the same view.
    internal bool ReuseReferenceOrbits { get; set; } = true; // Lets a test compare a reused orbit with a new one.
    internal int ReferenceOrbitsCreated { get; private set; }

    public string PrecisionStatus => RequestedPrecision == ComputePrecision.Perturbation
        ? DescribePerturbation()
        : CurrentPrecisionMode switch
    {
        PrecisionMode.ForceFP32 => "FORCED FP32 (Fast)",
        PrecisionMode.ForceDF64 => "FORCED DF64 (Fast Deep)",
        PrecisionMode.ForceFP64 => "FORCED FP64 (Precise)",
        _ => ActivePrecision switch
        {
            ComputePrecision.FP32 => "AUTO: FP32 (Fast)",
            ComputePrecision.DF64 => "AUTO: DF64 (Fast Deep)",
            _ => "AUTO: FP64 (Precise)"
        }
    };

    private string DescribePerturbation()
    {
        if (ActivePrecision != ComputePrecision.Perturbation)
            return "FP64 fallback: perturbation unavailable for this fractal";

        string prefix = CurrentPrecisionMode == PrecisionMode.Auto ? "AUTO" : "FORCED";
        string auxiliary = EnableAuxiliaryFeatures ? " (basic coloring)" : "";
        string iterations = MaxIterations > PerturbationOrbit.MaxIterations ? $" (max {PerturbationOrbit.MaxIterations:N0} iterations)" : "";
        return $"{prefix}: Perturbation{auxiliary}{iterations}";
    }

    internal static (float Hi, float Lo) SplitDouble(double value)
    {
        float hi = (float)value;
        float lo = (float)(value - hi);
        return (hi, lo);
    }

    internal static ComputePrecision ResolvePrecision(
        int width,
        int height,
        double centerX,
        double centerY,
        double zoom,
        PrecisionMode precisionMode)
    {
        switch (precisionMode)
        {
            case PrecisionMode.ForceFP32:
                return ComputePrecision.FP32;
            case PrecisionMode.ForceDF64:
                return ComputePrecision.DF64;
            case PrecisionMode.ForceFP64:
                return ComputePrecision.FP64;
            case PrecisionMode.ForcePerturbation:
                return ComputePrecision.Perturbation;
        }

        if (!double.IsFinite(zoom) || zoom <= 0.0 || !double.IsFinite(centerX) || !double.IsFinite(centerY))
            return ComputePrecision.FP64;

        ComputeAxisBounds(width, height, centerX, centerY, zoom, out double xMin, out double xMax, out double yMin, out double yMax, out double stepX, out double stepY);

        if (zoom >= 1e13 || (zoom > 1e12 &&
            Math.Min(GetAxisRatioF64(xMin, xMax, stepX), GetAxisRatioF64(yMin, yMax, stepY)) <= 4.0))
            return ComputePrecision.Perturbation;

        if (CanAxisStepUseF32(xMin, xMax, stepX) && CanAxisStepUseF32(yMin, yMax, stepY))
            return ComputePrecision.FP32;

        if (CanAxisStepUseDF64(xMin, xMax, stepX) && CanAxisStepUseDF64(yMin, yMax, stepY))
            return ComputePrecision.DF64;

        return ComputePrecision.FP64;
    }

    internal static bool ShouldUseF32(
        int width,
        int height,
        double centerX,
        double centerY,
        double zoom,
        PrecisionMode precisionMode) =>
        ResolvePrecision(width, height, centerX, centerY, zoom, precisionMode) == ComputePrecision.FP32;

    internal static PrecisionLimitStatus EvaluatePrecisionLimit(
        int width,
        int height,
        double centerX,
        double centerY,
        double zoom,
        ComputePrecision activePrecision)
    {
        if (activePrecision == ComputePrecision.Perturbation)
            return new PrecisionLimitStatus(PrecisionWarningLevel.None, "Extended-exponent perturbation", double.MaxValue);

        if (!double.IsFinite(zoom) || zoom <= 0.0 || !double.IsFinite(centerX) || !double.IsFinite(centerY))
            return new PrecisionLimitStatus(PrecisionWarningLevel.Reached, "FP64 limit reached — pixel stepping expected", 0.0);

        ComputeAxisBounds(width, height, centerX, centerY, zoom, out double xMin, out double xMax, out double yMin, out double yMax, out double stepX, out double stepY);

        double ratio64X = GetAxisRatioF64(xMin, xMax, stepX);
        double ratio64Y = GetAxisRatioF64(yMin, yMax, stepY);
        double ratio64 = Math.Min(ratio64X, ratio64Y);

        if (ratio64 <= 4.0)
            return new PrecisionLimitStatus(PrecisionWarningLevel.Reached, "FP64 limit reached — pixel stepping expected", ratio64);

        if (ratio64 <= 64.0)
            return new PrecisionLimitStatus(PrecisionWarningLevel.Approaching, "Approaching FP64 precision limit (~10^13x)", ratio64);

        if (activePrecision == ComputePrecision.FP32 && !(CanAxisStepUseF32(xMin, xMax, stepX) && CanAxisStepUseF32(yMin, yMax, stepY)))
        {
            double ratio32 = Math.Min(GetAxisRatioF32(xMin, xMax, stepX), GetAxisRatioF32(yMin, yMax, stepY));
            return new PrecisionLimitStatus(PrecisionWarningLevel.Approaching, "Forced FP32 past pixel precision", ratio32);
        }

        if (activePrecision == ComputePrecision.DF64 && !(CanAxisStepUseDF64(xMin, xMax, stepX) && CanAxisStepUseDF64(yMin, yMax, stepY)))
        {
            double ratioDf64 = Math.Min(GetAxisRatioDF64(xMin, xMax, stepX), GetAxisRatioDF64(yMin, yMax, stepY));
            return new PrecisionLimitStatus(PrecisionWarningLevel.Approaching, "Forced DF64 past pixel precision", ratioDf64);
        }

        return new PrecisionLimitStatus(PrecisionWarningLevel.None, "Nominal", ratio64);
    }

    private static void ComputeAxisBounds(
        int width,
        int height,
        double centerX,
        double centerY,
        double zoom,
        out double xMin,
        out double xMax,
        out double yMin,
        out double yMax,
        out double stepX,
        out double stepY)
    {
        int safeWidth = Math.Max(width, 1);
        int safeHeight = Math.Max(height, 1);
        double aspectRatio = (double)safeWidth / safeHeight;
        double rangeY = 2.0 / zoom;
        double rangeX = rangeY * aspectRatio;

        xMin = centerX - rangeX;
        xMax = centerX + rangeX;
        yMin = centerY - rangeY;
        yMax = centerY + rangeY;

        stepX = safeWidth > 1 ? (xMax - xMin) / (safeWidth - 1) : (xMax - xMin);
        stepY = safeHeight > 1 ? (yMax - yMin) / (safeHeight - 1) : (yMax - yMin);
    }

    private static bool CanAxisStepUseF32(double min, double max, double step)
    {
        double ratio = GetAxisRatioF32(min, max, step);
        return double.IsFinite(ratio) && ratio > 4.0;
    }

    private static bool CanAxisStepUseDF64(double min, double max, double step)
    {
        double maxAbs = Math.Max(Math.Abs(min), Math.Abs(max));
        if (!double.IsFinite(maxAbs) || maxAbs > 1e15 || !double.IsFinite(step) || step <= 0.0)
            return false;

        double ratio = GetAxisRatioDF64(min, max, step);
        return double.IsFinite(ratio) && ratio > 8.0;
    }

    private static double GetAxisRatioF32(double min, double max, double step)
    {
        double maxAbs = Math.Max(Math.Abs(min), Math.Abs(max));
        if (!double.IsFinite(maxAbs) || maxAbs > 1e30 || !double.IsFinite(step) || step <= 0.0)
            return 0.0;

        float fMax = (float)maxAbs;
        if (!float.IsFinite(fMax))
            return 0.0;

        double ulp = Math.Max(MathF.BitIncrement(fMax) - (double)fMax, float.Epsilon);
        return step / ulp;
    }

    private static double GetAxisRatioDF64(double min, double max, double step)
    {
        double maxAbs = Math.Max(Math.Abs(min), Math.Abs(max));
        if (!double.IsFinite(maxAbs) || maxAbs > 1e15 || !double.IsFinite(step) || step <= 0.0)
            return 0.0;

        float fMax = (float)maxAbs;
        if (!float.IsFinite(fMax))
            return 0.0;

        double ulp32 = Math.Max(MathF.BitIncrement(fMax) - (double)fMax, float.Epsilon);
        double ulpDF64 = Math.Max(ulp32 / (double)(1 << 23), 1e-30);
        return step / ulpDF64;
    }

    private static double GetAxisRatioF64(double min, double max, double step)
    {
        double maxAbs = Math.Max(Math.Abs(min), Math.Abs(max));
        if (!double.IsFinite(maxAbs) || !double.IsFinite(step) || step <= 0.0)
            return 0.0;

        double ulp64 = Math.Max(Math.BitIncrement(maxAbs) - maxAbs, double.Epsilon);
        return step / ulp64;
    }

    internal const int MaxLiveSurfaces = ComputeResourceLimiter.DefaultMaxLiveSurfaces;
    internal const long MaxLiveSurfaceBytes = ComputeResourceLimiter.DefaultMaxLiveSurfaceBytes;
    internal const int MaxGlobalOutstandingDispatches = ComputeResourceLimiter.DefaultMaxGlobalOutstandingDispatches;

    internal long MaxLiveSurfaceBytesLimit { get; set; } = MaxLiveSurfaceBytes;

    internal ComputeResourceLimits ResourceLimits => ComputeResourceLimiter.CreateLimits(
        MaxPassWorkUnits,
        MaxLiveSurfaces,
        MaxLiveSurfaceBytesLimit,
        MaxGlobalOutstandingDispatches);

    internal int LiveSurfaceCount =>
        (_publishedSurface is { Disposed: false } ? 1 : 0) +
        (_activeJob?.Surface is { Disposed: false } ? 1 : 0) +
        (_activeJob?.PreviewSurface is { Disposed: false } ? 1 : 0) +
        (_cachedPreviewSurface is { Disposed: false } ? 1 : 0) +
        _retiredSurfaces.Count +
        _freeSurfaces.Count;

    internal long LiveSurfaceBytes
    {
        get
        {
            long total = _referenceBufferBytes;
            if (_publishedSurface is { Disposed: false })
                total += CalculateSurfaceBytes(_publishedSurface);
            if (_activeJob?.Surface is { Disposed: false } workSurface)
                total += CalculateSurfaceBytes(workSurface);
            if (_activeJob?.PreviewSurface is { Disposed: false } previewSurface)
                total += CalculateSurfaceBytes(previewSurface);
            if (_cachedPreviewSurface is { Disposed: false })
                total += CalculateSurfaceBytes(_cachedPreviewSurface);

            for (int i = 0; i < _retiredSurfaces.Count; i++)
            {
                HeightFieldSurface retiredSurface = _retiredSurfaces[i].Surface;
                if (!retiredSurface.Disposed)
                    total += CalculateSurfaceBytes(retiredSurface);
            }

            foreach (HeightFieldSurface free in _freeSurfaces)
            {
                if (!free.Disposed)
                    total += CalculateSurfaceBytes(free);
            }

            return total;
        }
    }

    private static long CalculateSurfaceBytes(HeightFieldSurface surface) =>
        ComputeResourceLimiter.CalculateSurfaceBytes(surface.Width, surface.Height, surface.HasAux);

    internal int GlobalOutstandingDispatches
    {
        get
        {
            int count = 0;
            if (_activeJob != null)
            {
                if (_activeJob.PreviewFence != 0)
                    count++;
                count += CountInFlightTiles(_activeJob);
            }

            for (int i = 0; i < _retiredSurfaces.Count; i++)
                count += _retiredSurfaces[i].OutstandingDispatches;

            return count;
        }
    }

    internal long GlobalOutstandingWorkUnits
    {
        get
        {
            long work = 0;
            if (_activeJob != null)
            {
                if (_activeJob.PreviewFence != 0)
                    work += _activeJob.PreviewWorkUnits;
                for (int i = 0; i < _activeJob.InFlight.Count; i++)
                    work += _activeJob.InFlight[i].WorkUnits;
            }

            for (int i = 0; i < _retiredSurfaces.Count; i++)
                work += _retiredSurfaces[i].OutstandingWorkUnits;

            return work;
        }
    }

    internal int RetiredSurfaceCount => _retiredSurfaces.Count;
    internal int PeakLiveSurfaces { get; private set; }
    internal long PeakLiveSurfaceBytes { get; private set; }
    internal int PeakGlobalOutstandingDispatches { get; private set; }
    internal long PeakGlobalOutstandingWorkUnits { get; private set; }

    private readonly GL _gl;
    private readonly GpuTimerQueryPool? _timerQueries;
    private readonly Dictionary<(FractalKind Kind, ComputePrecision Precision, bool EnableAux, bool ExtendedRange), ComputeProgramBinding> _programs = new();
    private readonly List<RetiredSurface> _retiredSurfaces = new();
    private readonly Stack<HeightFieldSurface> _freeSurfaces = new();
    private readonly uint _ssboOrbitState;
    private readonly uint _ssboSmallOrbitState;
    private readonly uint _ssboAuxOrbitState;
    private readonly uint _ssboSmallAuxOrbitState;
    private readonly uint _ssboActiveCount;
    private nuint _orbitStateCapacityBytes;
    private nuint _auxOrbitStateCapacityBytes;
    private uint _referenceBuffer;
    private long _referenceBufferBytes;
    private PerturbationOrbit? _referenceOrbit;
    private int _uploadedPrimaryCount;
    private int _uploadedSecondaryCount;

    internal uint LastDispatchedProgramHandle { get; private set; }
    internal ulong ActiveJobId => _activeJob?.JobId ?? _pendingRequest?.JobId ?? 0;
    internal int ActiveInFlightFenceCount => (_activeJob?.InFlight.Count ?? 0) + (_activeJob is { PreviewFence: not 0 } ? 1 : 0);
    internal bool LastCompletedJobConfirmedByFence { get; private set; }
    internal bool IsAwaitingInitialFrame => _pendingRequest.HasValue || (_activeJob != null &&
        ((_activeJob.PreviewPlan != null && !_activeJob.PreviewFinished) ||
         (_activeJob.Plan.TotalPasses == 1 && !_activeJob.PreviewFinished)));

    private HeightFieldSurface? _publishedSurface;
    private HeightFieldSurface? _cachedPreviewSurface;
    private ComputeJobState? _activeJob;
    private ComputeRequestSnapshot? _pendingRequest;
    private ulong _nextJobId = 1;
    private bool _disposed;

    public MandelbrotCompute(GL gl, int width, int height)
        : this(gl, width, height, null)
    {
    }

    internal MandelbrotCompute(GL gl, int width, int height, GpuTimerQueryPool? timerQueries)
    {
        _gl = gl;
        _timerQueries = timerQueries;
        Width = width;
        Height = height;

        // Pre-warm default Mandelbrot FP32 shader at startup to validate compute shader support early.
        GetOrCreateProgram(FractalKind.Mandelbrot, ComputePrecision.FP32, enableAux: false);

        _ssboOrbitState = _gl.GenBuffer();
        _ssboSmallOrbitState = _gl.GenBuffer();
        _ssboAuxOrbitState = _gl.GenBuffer();
        _ssboSmallAuxOrbitState = _gl.GenBuffer();
        _ssboActiveCount = _gl.GenBuffer();
        unsafe
        {
            Span<byte> smallZero = stackalloc byte[(int)SmallOrbitStateBytes];
            smallZero.Clear();
            fixed (byte* zeroPtr = smallZero)
            {
                _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, _ssboSmallOrbitState);
                _gl.BufferData(BufferTargetARB.ShaderStorageBuffer, SmallOrbitStateBytes, zeroPtr, BufferUsageARB.StaticDraw);

                _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, _ssboOrbitState);
                _gl.BufferData(BufferTargetARB.ShaderStorageBuffer, SmallOrbitStateBytes, zeroPtr, BufferUsageARB.DynamicCopy);
                _orbitStateCapacityBytes = SmallOrbitStateBytes;

                _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, _ssboSmallAuxOrbitState);
                _gl.BufferData(BufferTargetARB.ShaderStorageBuffer, SmallAuxOrbitStateBytes, zeroPtr, BufferUsageARB.StaticDraw);

                _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, _ssboAuxOrbitState);
                _gl.BufferData(BufferTargetARB.ShaderStorageBuffer, SmallAuxOrbitStateBytes, zeroPtr, BufferUsageARB.DynamicCopy);
                _auxOrbitStateCapacityBytes = SmallAuxOrbitStateBytes;
            }

            _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, _ssboActiveCount);
            _gl.BufferData(BufferTargetARB.ShaderStorageBuffer, ActiveCountBufferBytes, null, BufferUsageARB.DynamicRead);
            ClearActiveCount();
            _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, 0);
        }

        Console.WriteLine("Fractal compute initialized with OpenGL Compute Shaders.");
    }

    private ComputeProgramBinding GetOrCreateProgram(FractalKind kind, ComputePrecision precision, bool enableAux, bool extendedRange = false)
    {
        var key = (kind, precision, enableAux, extendedRange);
        if (_programs.TryGetValue(key, out ComputeProgramBinding existing))
            return existing;

        string source = Shaders.BuildComputeShaderSource(kind, precision, enableAux, extendedRange);
        uint handle = CreateComputeProgram(source);
        var binding = new ComputeProgramBinding(
            handle,
            _gl.GetUniformLocation(handle, "uWidth"),
            _gl.GetUniformLocation(handle, "uHeight"),
            _gl.GetUniformLocation(handle, "uTileOffset"),
            _gl.GetUniformLocation(handle, "uTileMax"),
            _gl.GetUniformLocation(handle, "uTileWidth"),
            _gl.GetUniformLocation(handle, "uPassStartIteration"),
            _gl.GetUniformLocation(handle, "uPassEndIteration"),
            _gl.GetUniformLocation(handle, "uPersistState"),
            _gl.GetUniformLocation(handle, "uXMin"),
            _gl.GetUniformLocation(handle, "uYMin"),
            _gl.GetUniformLocation(handle, "uXMax"),
            _gl.GetUniformLocation(handle, "uYMax"),
            _gl.GetUniformLocation(handle, "uStepX"),
            _gl.GetUniformLocation(handle, "uStepY"),
            _gl.GetUniformLocation(handle, "uMaxIterations"),
            _gl.GetUniformLocation(handle, "uJuliaC"),
            _gl.GetUniformLocation(handle, "uJuliaCX"),
            _gl.GetUniformLocation(handle, "uJuliaCY"),
            _gl.GetUniformLocation(handle, "uLog2PixelStep"),
            _gl.GetUniformLocation(handle, "uViewScale"),
            _gl.GetUniformLocation(handle, "uViewExponent"),
            _gl.GetUniformLocation(handle, "uPrimaryCount"),
            _gl.GetUniformLocation(handle, "uSecondaryCount"),
            _gl.GetUniformLocation(handle, "uReferenceStride"),
            _gl.GetUniformLocation(handle, "uReferenceOffset"));

        _programs[key] = binding;
        return binding;
    }

    private uint CreateComputeProgram(string source)
    {
        uint shader = _gl.CreateShader(ShaderType.ComputeShader);
        _gl.ShaderSource(shader, source);
        _gl.CompileShader(shader);

        _gl.GetShader(shader, ShaderParameterName.CompileStatus, out int compileStatus);
        if (compileStatus == 0)
        {
            string infoLog = _gl.GetShaderInfoLog(shader);
            throw new Exception($"Compute shader compilation failed: {infoLog}");
        }

        uint program = _gl.CreateProgram();
        _gl.AttachShader(program, shader);
        _gl.LinkProgram(program);

        _gl.GetProgram(program, ProgramPropertyARB.LinkStatus, out int linkStatus);
        if (linkStatus == 0)
        {
            string infoLog = _gl.GetProgramInfoLog(program);
            throw new Exception($"Compute program linking failed: {infoLog}");
        }

        _gl.DeleteShader(shader);
        return program;
    }

    /// <summary>
    /// Computes a TDR-safe dispatch plan, bounding work per pass in both space (tiles) and iterations (passes).
    /// </summary>
    public DispatchPlan PlanDispatch()
    {
        ComputePrecision precision = ActivePrecision;
        return CalculateDispatchPlan(Width, Height, GetDispatchIterations(precision), precision, GetPassBudget(NeedsExtendedRange(precision)));
    }

    private bool NeedsExtendedRange(ComputePrecision precision) =>
        precision == ComputePrecision.Perturbation &&
        (ForceExtendedRange || (ExactView?.ZoomExponent ?? Math.ILogB(Zoom)) > PerturbationOrbit.MaxOrdinaryZoomExponent);

    private long GetPassBudget(bool extendedRange) =>
        extendedRange ? Math.Max(1L, MaxPassWorkUnits / ExtendedRangeCost) : MaxPassWorkUnits;

    private int GetDispatchIterations(ComputePrecision precision) => precision == ComputePrecision.Perturbation
        ? Math.Clamp(MaxIterations, 1, PerturbationOrbit.MaxIterations)
        : Math.Max(MaxIterations, 1);

    internal static DispatchPlan CalculateDispatchPlan(
        int width,
        int height,
        int maxIterations,
        double zoom,
        PrecisionMode precisionMode,
        long maxPassWorkUnits = DefaultMaxPassWorkUnits) =>
        CalculateDispatchPlan(width, height, maxIterations, 0.0, 0.0, zoom, precisionMode, maxPassWorkUnits);

    internal static long GetPrecisionWeight(ComputePrecision precision) => precision switch
    {
        ComputePrecision.FP32 => 1L,
        ComputePrecision.DF64 => 8L,
        ComputePrecision.Perturbation => 192L,
        _ => 64L
    };

    internal static long CalculateDispatchWorkUnits(int width, int height, int iterations, ComputePrecision precision) =>
        (long)Math.Max(width, 1) * Math.Max(height, 1) * Math.Max(iterations, 1) * GetPrecisionWeight(precision);

    internal static DispatchPlan CalculateDispatchPlan(
        int width,
        int height,
        int maxIterations,
        double centerX,
        double centerY,
        double zoom,
        PrecisionMode precisionMode,
        long maxPassWorkUnits = DefaultMaxPassWorkUnits) =>
        CalculateDispatchPlan(width, height, maxIterations, ResolvePrecision(width, height, centerX, centerY, zoom, precisionMode), maxPassWorkUnits);

    private static DispatchPlan CalculateDispatchPlan(int width, int height, int maxIterations, ComputePrecision precision, long maxPassWorkUnits)
    {
        long precisionWeight = GetPrecisionWeight(precision);
        int iterations = Math.Max(maxIterations, 1);
        int maxDimension = Math.Max(Math.Max(width, height), 1);
        long safeBudget = Math.Max(1L, maxPassWorkUnits);

        double totalWorkUnits = (double)width * height * iterations * precisionWeight;
        if (totalWorkUnits <= safeBudget)
        {
            long exactWork = (long)width * height * iterations * precisionWeight;
            return new DispatchPlan(precision, maxDimension, 1, iterations, 1, 1, exactWork);
        }

        double pixelsPerSinglePassTile = (double)safeBudget / ((double)iterations * precisionWeight);
        int rawTileSize = (int)Math.Floor(Math.Sqrt(Math.Max(1.0, pixelsPerSinglePassTile)));
        int alignedTileSize = (rawTileSize / WorkgroupSize) * WorkgroupSize;

        int tileSize;
        int iterationsPerPass;
        int passesPerTile;

        if (alignedTileSize >= MinTileSize)
        {
            tileSize = Math.Clamp(alignedTileSize, MinTileSize, maxDimension);
            iterationsPerPass = iterations;
            passesPerTile = 1;
        }
        else
        {
            tileSize = Math.Min(MinTileSize, maxDimension);
            long maxTilePixels = (long)Math.Min(tileSize, width) * Math.Min(tileSize, height);
            long maxItersRaw = safeBudget / (Math.Max(1L, maxTilePixels) * precisionWeight);

            if (maxItersRaw >= 4)
                iterationsPerPass = (int)Math.Min(iterations, (maxItersRaw / 4L) * 4L);
            else
                iterationsPerPass = (int)Math.Min(iterations, Math.Max(1L, maxItersRaw));

            passesPerTile = (iterations + iterationsPerPass - 1) / iterationsPerPass;
        }

        int tilesX = (width + tileSize - 1) / tileSize;
        int tilesY = (height + tileSize - 1) / tileSize;
        int tileCount = tilesX * tilesY;
        int totalPasses = tileCount * passesPerTile;

        long worstTilePixels = (long)Math.Min(tileSize, width) * Math.Min(tileSize, height);
        long maxWorkUnitsPerPass = worstTilePixels * iterationsPerPass * precisionWeight;

        return new DispatchPlan(precision, tileSize, tileCount, iterationsPerPass, passesPerTile, totalPasses, maxWorkUnitsPerPass);
    }

    internal static CoarsePreviewPlan? PlanCoarsePreview(
        int width,
        int height,
        int maxIterations,
        double centerX,
        double centerY,
        double zoom,
        PrecisionMode precisionMode,
        DispatchPlan fullPlan,
        long maxPassWorkUnits = DefaultMaxPassWorkUnits)
    {
        if (fullPlan.TotalPasses <= 1 || width < 384 || height < 384)
            return null;

        long weight = GetPrecisionWeight(fullPlan.Precision);
        int maxDim = Math.Max(width, height);
        int previewLimit = fullPlan.Precision == ComputePrecision.Perturbation ? 128 : 192;
        // The extended-range kernel has a smaller budget. It needs a smaller preview to fit the shortest pass.
        if (fullPlan.Precision == ComputePrecision.Perturbation && previewLimit * previewLimit * MinPreviewPassIterations * weight > maxPassWorkUnits)
            previewLimit = 64;
        double scale = Math.Min(1.0, (double)previewLimit / maxDim);
        int prevW = Math.Clamp(((int)Math.Round(width * scale) / WorkgroupSize) * WorkgroupSize, 64, 192);
        int prevH = Math.Clamp(((int)Math.Round(height * scale) / WorkgroupSize) * WorkgroupSize, 64, 192);

        int maxCap = Math.Min(Math.Max(maxIterations, 1), 4096);
        long rawCap = Math.Max(1L, maxPassWorkUnits) / Math.Max(1L, (long)prevW * prevH * weight);
        int previewIters = (int)Math.Clamp(rawCap, Math.Min(MinPreviewPassIterations, maxCap), maxCap);

        DispatchPlan previewDispatch = CalculateDispatchPlan(
            prevW,
            prevH,
            previewIters,
            centerX,
            centerY,
            zoom,
            precisionMode,
            maxPassWorkUnits);

        if (previewDispatch.TotalPasses != 1)
            return null;

        return new CoarsePreviewPlan(prevW, prevH, previewIters, previewDispatch);
    }

    /// <summary>
    /// Starts (or restarts) a compute job on an isolated work surface.
    /// Any in-progress job is retired immediately without affecting the currently published display surface.
    /// </summary>
    public ulong BeginCompute()
    {
        ComputePrecision requested = RequestedPrecision;
        ComputePrecision precision = ResolveSupportedPrecision(requested);
        bool perturbation = precision == ComputePrecision.Perturbation;
        if (perturbation && ExactView == null &&
            (!double.IsFinite(CenterX) || !double.IsFinite(CenterY) || !double.IsFinite(Zoom) || Zoom <= 0))
            throw new InvalidOperationException("Perturbation requires a finite center and positive zoom.");

        bool enableAux = EnableAuxiliaryFeatures && !perturbation;
        int iterations = GetDispatchIterations(precision);
        ComputeResourceLimits limits = ResourceLimits;
        if (perturbation)
            limits = limits with { MaxLiveSurfaceBytes = limits.MaxLiveSurfaceBytes - PerturbationOrbit.CalculateBufferBytes(iterations, FractalType) };
        bool extendedRange = NeedsExtendedRange(precision);
        long passBudget = GetPassBudget(extendedRange);
        DispatchPlan plan = CalculateDispatchPlan(Width, Height, iterations, precision, passBudget);
        PrecisionMode previewMode = requested == ComputePrecision.Perturbation
            ? (perturbation ? PrecisionMode.ForcePerturbation : PrecisionMode.ForceFP64)
            : CurrentPrecisionMode;
        CoarsePreviewPlan? previewPlan = EnableCoarsePreview
            ? PlanCoarsePreview(Width, Height, iterations, CenterX, CenterY, Zoom, previewMode, plan, passBudget)
            : null;

        long fullBytes = ComputeResourceLimiter.CalculateSurfaceBytes(Width, Height, enableAux);
        long previewBytes = previewPlan.HasValue
            ? ComputeResourceLimiter.CalculateSurfaceBytes(previewPlan.Value.Width, previewPlan.Value.Height, enableAux)
            : 0L;
        long pinnedPublishedBytes = _publishedSurface is { Disposed: false } pub
            ? CalculateSurfaceBytes(pub)
            : 0L;

        if (previewPlan.HasValue &&
            !ComputeResourceLimiter.CanRequestEverFit(fullBytes, previewBytes, pinnedPublishedBytes, limits, out _) &&
            ComputeResourceLimiter.CanRequestEverFit(fullBytes, 0L, pinnedPublishedBytes, limits, out _))
        {
            previewPlan = null;
            previewBytes = 0L;
        }

        if (!ComputeResourceLimiter.CanRequestEverFit(fullBytes, previewBytes, pinnedPublishedBytes, limits, out string? fitReason))
        {
            throw new InvalidOperationException(
                $"Cannot queue {Width}x{Height} compute request within surface memory budget " +
                $"({limits.MaxLiveSurfaceBytes:N0} bytes max): {fitReason}");
        }

        RetireActiveJob();
        ReclaimRetiredSurfaces();

        double aspectRatio = (double)Width / Math.Max(Height, 1);
        double rangeY = 2.0 / Zoom;
        double rangeX = rangeY * aspectRatio;

        ulong jobId = _nextJobId++;
        _pendingRequest = new ComputeRequestSnapshot(
            jobId,
            Width,
            Height,
            iterations,
            CenterX,
            CenterY,
            Zoom,
            JuliaConstantX,
            JuliaConstantY,
            FractalType,
            PrecisionStatus,
            enableAux,
            CenterX - rangeX,
            CenterX + rangeX,
            CenterY - rangeY,
            CenterY + rangeY,
            plan,
            previewPlan,
            GC.GetTotalAllocatedBytes(false),
            ExactView ?? (perturbation ? DeepView.FromDouble(CenterX, CenterY, Zoom) : null),
            extendedRange);

        LastTileSize = plan.TileSize;
        LastTileCount = plan.TileCount;
        LastPassesPerTile = plan.PassesPerTile;
        LastDispatchPrecision = plan.Precision;
        LastCompletedJobConfirmedByFence = false;

        HasPendingCompute = true;
        IsComputing = true;
        ComputeProgress = 0f;

        TryActivatePendingRequest();
        RecordResourcePeaks();
        return jobId;
    }

    private bool TryActivatePendingRequest()
    {
        if (_activeJob != null || !_pendingRequest.HasValue)
            return false;

        ComputeResourceLimits limits = ResourceLimits;
        if (GlobalOutstandingDispatches >= limits.MaxGlobalOutstandingDispatches ||
            GlobalOutstandingWorkUnits >= limits.MaxGlobalOutstandingWorkUnits)
        {
            return false;
        }

        ComputeRequestSnapshot request = _pendingRequest.Value;
        bool hasPreview = request.PreviewPlan.HasValue;
        int initialW = hasPreview ? request.PreviewPlan!.Value.Width : request.Width;
        int initialH = hasPreview ? request.PreviewPlan!.Value.Height : request.Height;
        long initialBytes = ComputeResourceLimiter.CalculateSurfaceBytes(initialW, initialH, request.EnableAux);

        bool hasMatchingPooled = hasPreview
            ? (_cachedPreviewSurface is { Disposed: false } cached && cached.Width == initialW && cached.Height == initialH && cached.HasAux == request.EnableAux)
            : HasMatchingFreeSurface(initialW, initialH, request.EnableAux);

        if (!hasMatchingPooled)
        {
            TrimIdleSurfaces(initialBytes);
            if (!ComputeResourceLimiter.CanAllocateSurface(LiveSurfaceCount, LiveSurfaceBytes, initialBytes, limits))
                return false;
        }

        _pendingRequest = null;
        ComputeProgramBinding binding = GetOrCreateProgram(request.FractalType, request.Plan.Precision, request.EnableAux, request.ExtendedRange);
        _activeJob = new ComputeJobState
        {
            JobId = request.JobId,
            Width = request.Width,
            Height = request.Height,
            Surface = null,
            Plan = request.Plan,
            Binding = binding,
            FractalType = request.FractalType,
            EnableAux = request.EnableAux,
            ExtendedRange = request.ExtendedRange,
            CenterX = request.CenterX,
            CenterY = request.CenterY,
            Zoom = request.Zoom,
            MaxIterations = request.MaxIterations,
            PrecisionStatus = request.PrecisionStatus,
            XMin = request.XMin,
            XMax = request.XMax,
            YMin = request.YMin,
            YMax = request.YMax,
            JuliaX = request.JuliaX,
            JuliaY = request.JuliaY,
            PreviewPlan = request.PreviewPlan,
            PreviewLimit = request.MaxIterations,
            AllocatedBefore = request.AllocatedBefore,
            ExactView = request.ExactView
        };

        LastTileSize = request.Plan.TileSize;
        LastTileCount = request.Plan.TileCount;
        LastPassesPerTile = request.Plan.PassesPerTile;
        LastDispatchPrecision = request.Plan.Precision;
        HasPendingCompute = true;
        IsComputing = true;
        return true;
    }

    /// <summary>
    /// Submits bounded compute passes within <paramref name="targetBudgetMs"/>. Passes that depend on each other
    /// wait for their fence inside that budget, so several fit in one frame. A zero budget never waits.
    /// Returns the coarse preview or the completed <see cref="HeightFieldFrame"/> when it is published;
    /// otherwise returns <c>null</c> and leaves the published display surface untouched.
    /// </summary>
    public HeightFieldFrame? StepCompute(double targetBudgetMs = DefaultFrameBudgetMs)
    {
        ReclaimRetiredSurfaces();
        // The orbit stays while perturbation jobs follow each other, so that navigation can reuse it.
        if (_referenceBuffer != 0 && _activeJob is { } current && current.Plan.Precision != ComputePrecision.Perturbation &&
            GlobalOutstandingDispatches == 0)
            ReleaseReferenceBuffer();

        if (_activeJob == null && _pendingRequest.HasValue)
            TryActivatePendingRequest();

        ComputeJobState? job = _activeJob;
        if (job == null)
        {
            UpdatePendingStatusFlags();
            RecordResourcePeaks();
            return null;
        }

        long stepStart = Stopwatch.GetTimestamp();

        if (job.Plan.Precision == ComputePrecision.Perturbation && !PrepareReference(job, targetBudgetMs))
        {
            RecordResourcePeaks();
            return null;
        }

        if (job.PreviewPlan is { } previewPlan && !job.PreviewFinished)
        {
            HeightFieldFrame? previewFrame = StepCoarsePreview(job, previewPlan, stepStart, targetBudgetMs);
            if (!job.PreviewFinished)
            {
                ComputeProgress = 0.02f;
                RecordResourcePeaks();
                return null;
            }

            if (previewFrame != null)
            {
                ComputeProgress = 0.05f;
                RecordResourcePeaks();
                return previewFrame;
            }
        }

        bool isMultiPass = job.Plan.PassesPerTile > 1;
        bool isSinglePassMultiTile = !isMultiPass && job.Plan.TileCount > 1;
        if (isMultiPass && job.InFlight.Count > 0)
            WaitForFence(job, job.InFlight[0].Fence, stepStart, targetBudgetMs);

        long waitStart = Stopwatch.GetTimestamp();
        PollJobFences(job);
        job.AccumulatedWaitMs += Stopwatch.GetElapsedTime(waitStart).TotalMilliseconds;

        bool hasPendingRetiredSurfaces = _retiredSurfaces.Count > 0;
        int maxInFlightTiles = isSinglePassMultiTile
            ? (hasPendingRetiredSurfaces ? 2 : 12)
            : 1;
        int maxBatchTiles = isSinglePassMultiTile
            ? (hasPendingRetiredSurfaces ? 2 : 6)
            : 1;

        int inFlightTiles = CountInFlightTiles(job);
        int submittedThisStep = 0;
        bool canSubmit = isMultiPass
            ? job.InFlight.Count == 0 && job.CompletedPasses < job.Plan.TotalPasses
            : !job.AllTilesStarted && inFlightTiles < maxInFlightTiles;

        if (canSubmit)
        {
            if (job.Surface == null)
            {
                if (!TryAcquireWorkSurface(job.Width, job.Height, job.EnableAux, out HeightFieldSurface? workSurface) || workSurface == null)
                {
                    ComputeProgress = Math.Max(ComputeProgress, job.PreviewFinished ? 0.05f : 0.01f);
                    RecordResourcePeaks();
                    return null;
                }

                workSurface.ClearBounds();
                if (isMultiPass)
                {
                    EnsureOrbitStateCapacity(MaxOpenTiles * GetStateRangeBytes(job, OrbitStateStrideBytes));
                    if (job.EnableAux)
                        EnsureAuxOrbitStateCapacity(MaxOpenTiles * GetStateRangeBytes(job, AuxOrbitStateStrideBytes));
                }

                job.Surface = workSurface;
            }

            ComputeResourceLimits limits = ResourceLimits;
            long submitStart = Stopwatch.GetTimestamp();
            double waitedBeforeMs = job.AccumulatedWaitMs;

            BindComputeResources(
                job.Binding,
                job.Surface,
                job.EnableAux,
                persistOrbitState: isMultiPass,
                job.MaxIterations,
                job.Plan.Precision,
                job.XMin,
                job.XMax,
                job.YMin,
                job.YMax,
                job.JuliaX,
                job.JuliaY);
            if (job.Reference != null)
                BindReference(job);

            if (isMultiPass)
            {
                // The next passes need these results. Waiting for the next frame instead would leave the GPU idle.
                while (job.CompletedPasses < job.Plan.TotalPasses &&
                       SubmitTilePasses(job, limits) &&
                       WaitForFence(job, job.InFlight[0].Fence, stepStart, targetBudgetMs))
                {
                    PollJobFences(job);
                    if (Stopwatch.GetElapsedTime(stepStart).TotalMilliseconds >= targetBudgetMs)
                        break;
                }
            }
            else
            {
                int batchCount = 0;
                long batchWorkUnits = 0;
                int baseGlobalDispatches = GlobalOutstandingDispatches;
                long baseGlobalWorkUnits = GlobalOutstandingWorkUnits;
                bool queryStarted = false;

                while (!job.AllTilesStarted &&
                       inFlightTiles < maxInFlightTiles &&
                       batchCount < maxBatchTiles &&
                       (submittedThisStep == 0 || Stopwatch.GetElapsedTime(stepStart).TotalMilliseconds < targetBudgetMs))
                {
                    (int tileW, int tileH) = GetTileDimensions(job, job.NextTileX, job.NextTileY);
                    long tileWorkUnits = CalculateDispatchWorkUnits(tileW, tileH, job.MaxIterations, job.Plan.Precision);
                    if (!ComputeResourceLimiter.CanSubmitDispatch(
                            baseGlobalDispatches + batchCount,
                            baseGlobalWorkUnits + batchWorkUnits,
                            tileWorkUnits,
                            limits))
                    {
                        break;
                    }

                    if (!queryStarted)
                        queryStarted = _timerQueries?.Begin(job.JobId, GpuTimingCategory.Compute) ?? false;

                    DispatchTile(job, job.NextTileX, job.NextTileY, 0, job.MaxIterations);
                    AdvanceTileCursor(job);
                    batchCount++;
                    batchWorkUnits += tileWorkUnits;
                    inFlightTiles++;
                    submittedThisStep++;
                }

                if (queryStarted)
                    _timerQueries!.End();

                if (batchCount > 0)
                {
                    nint fence = _gl.FenceSync(SyncCondition.SyncGpuCommandsComplete, (SyncBehaviorFlags)0);
                    _gl.Flush();
                    job.InFlight.Add(new InFlightPass(fence, IsMultiPass: false, batchCount, batchWorkUnits));
                }
            }

            double waitedMs = job.AccumulatedWaitMs - waitedBeforeMs;
            job.AccumulatedSubmitMs += Stopwatch.GetElapsedTime(submitStart).TotalMilliseconds - waitedMs;
        }

        bool jobCompleted = job.Surface != null &&
                            job.AllTilesStarted &&
                            job.InFlight.Count == 0 &&
                            job.CompletedPasses >= job.Plan.TotalPasses;
        if (jobCompleted)
        {
            HeightFieldSurface completedSurface = job.Surface!;
            long barrierStart = Stopwatch.GetTimestamp();
            _gl.MemoryBarrier(
                MemoryBarrierMask.ShaderImageAccessBarrierBit |
                MemoryBarrierMask.TextureFetchBarrierBit |
                MemoryBarrierMask.ShaderStorageBarrierBit);
            job.AccumulatedWaitMs += Stopwatch.GetElapsedTime(barrierStart).TotalMilliseconds;

            if (_publishedSurface != null)
            {
                nint retireFence = _gl.FenceSync(SyncCondition.SyncGpuCommandsComplete, (SyncBehaviorFlags)0);
                _gl.Flush();
                _retiredSurfaces.Add(new RetiredSurface(_publishedSurface, retireFence, 0, 0));
            }

            _publishedSurface = completedSurface;
            job.Surface = null;
            _activeJob = null;
            UpdatePendingStatusFlags();
            ComputeProgress = 1f;
            LastCompletedJobConfirmedByFence = true;

            var completedFrame = new HeightFieldFrame(
                null,
                completedSurface.Width,
                completedSurface.Height,
                job.PrecisionStatus,
                job.AccumulatedSubmitMs,
                job.AccumulatedWaitMs,
                0.0,
                GC.GetTotalAllocatedBytes(false) - job.AllocatedBefore)
            {
                JobId = job.JobId,
                FractalType = job.FractalType,
                CenterX = job.CenterX,
                CenterY = job.CenterY,
                Zoom = job.Zoom,
                ExactView = job.ExactView,
                MaxIterations = job.MaxIterations,
                TextureHandle = completedSurface.HeightTexture,
                AuxTextureHandle = completedSurface.AuxTexture,
                BoundsBufferHandle = completedSurface.BoundsBuffer,
                IsComplete = true,
                Progress = 1f
            };

            PublishedFrame = completedFrame;
            RecordResourcePeaks();
            return completedFrame;
        }

        ComputeProgress = Math.Clamp((float)job.CompletedPasses / Math.Max(job.Plan.TotalPasses, 1), 0f, 0.999f);
        if (job.PreviewFinished)
            ComputeProgress = Math.Max(ComputeProgress, 0.05f);

        RecordResourcePeaks();
        return null;
    }

    /// <summary>
    /// Renders the preview in bounded passes until it has something to show. The first pass is often too short
    /// for a deep view, and publishing it then would replace the image on screen with an all-interior one.
    /// </summary>
    private HeightFieldFrame? StepCoarsePreview(ComputeJobState job, CoarsePreviewPlan previewPlan, long stepStart, double targetBudgetMs)
    {
        bool complete = false;
        while (!complete)
        {
            if (job.PreviewFence == 0 && !TrySubmitPreviewPass(job, previewPlan))
                return null;

            // The first pass is usually enough. Waiting for it would keep the CPU and GPU from overlapping
            // during navigation, so only the extra passes of a deep view wait within the frame budget.
            bool extraPass = job.PreviewIteration > previewPlan.MaxIterations;
            if (!WaitForFence(job, job.PreviewFence, stepStart, extraPass ? targetBudgetMs : 0.0))
                return null;

            _gl.DeleteSync(job.PreviewFence);
            job.PreviewFence = 0;

            uint activePixels = job.PreviewIteration < job.PreviewLimit ? ReadActiveCount() : 0u;
            complete = activePixels == 0;
            if (!complete)
            {
                long pixels = (long)previewPlan.Width * previewPlan.Height;
                long decided = job.PreviewActive - activePixels;
                job.PreviewActive = activePixels;
                job.PreviewPeakDecided = Math.Max(job.PreviewPeakDecided, decided);
                double firstEscape = ReadFirstEscapeIteration(job.PreviewSurface!);
                bool nearlyDone = activePixels * 10L <= pixels;
                // Most pixels that escape soon have done so once a large wave of escapes has faded to a tenth.
                bool wavePassed = job.PreviewPeakDecided * 20L >= pixels &&
                                  decided * 10L <= job.PreviewPeakDecided &&
                                  job.PreviewIteration >= PreviewIterationMargin * firstEscape;
                bool timedOut = Stopwatch.GetElapsedTime(job.PreviewStarted).TotalMilliseconds >= PreviewTimeoutMs;
                if (nearlyDone || wavePassed || (timedOut && double.IsFinite(firstEscape)))
                {
                    // One more pass without iterations stores the unfinished pixels as interior.
                    job.PreviewLimit = job.PreviewIteration;
                }
                else if (timedOut)
                {
                    // Nothing has escaped yet. Keep the image on screen and go on with the full render.
                    ReturnPreviewSurfaceToPool(job.PreviewSurface!);
                    job.PreviewSurface = null;
                    job.PreviewFinished = true;
                    return null;
                }
            }
        }

        HeightFieldSurface surface = job.PreviewSurface!;
        job.PreviewSurface = null;
        job.PreviewFinished = true;

        _gl.MemoryBarrier(
            MemoryBarrierMask.ShaderImageAccessBarrierBit |
            MemoryBarrierMask.TextureFetchBarrierBit |
            MemoryBarrierMask.ShaderStorageBarrierBit);

        if (_publishedSurface != null)
        {
            nint retireFence = _gl.FenceSync(SyncCondition.SyncGpuCommandsComplete, (SyncBehaviorFlags)0);
            _gl.Flush();
            _retiredSurfaces.Add(new RetiredSurface(_publishedSurface, retireFence, 0, 0));
        }

        _publishedSurface = surface;

        var previewFrame = new HeightFieldFrame(
            null,
            surface.Width,
            surface.Height,
            job.PrecisionStatus,
            job.AccumulatedSubmitMs,
            job.AccumulatedWaitMs,
            0.0,
            0)
        {
            JobId = job.JobId,
            FractalType = job.FractalType,
            CenterX = job.CenterX,
            CenterY = job.CenterY,
            Zoom = job.Zoom,
            ExactView = job.ExactView,
            MaxIterations = job.PreviewLimit,
            TextureHandle = surface.HeightTexture,
            AuxTextureHandle = surface.AuxTexture,
            BoundsBufferHandle = surface.BoundsBuffer,
            IsPreview = true,
            IsComplete = false,
            Progress = 0.05f
        };

        PublishedFrame = previewFrame;
        return previewFrame;
    }

    private bool TrySubmitPreviewPass(ComputeJobState job, CoarsePreviewPlan previewPlan)
    {
        ComputePrecision precision = previewPlan.Dispatch.Precision;
        int passEnd = Math.Min(job.PreviewLimit, job.PreviewIteration + previewPlan.MaxIterations);
        long workUnits = CalculateDispatchWorkUnits(previewPlan.Width, previewPlan.Height, passEnd - job.PreviewIteration, precision);
        if (!ComputeResourceLimiter.CanSubmitDispatch(
                GlobalOutstandingDispatches,
                GlobalOutstandingWorkUnits,
                workUnits,
                ResourceLimits))
        {
            return false;
        }

        if (job.PreviewSurface == null)
        {
            if (!TryAcquirePreviewSurface(previewPlan.Width, previewPlan.Height, job.EnableAux, out HeightFieldSurface? acquired) || acquired == null)
                return false;

            acquired.ClearBounds();
            int previewPixels = previewPlan.Width * previewPlan.Height;
            EnsureOrbitStateCapacity(previewPixels * OrbitStateStrideBytes);
            if (job.EnableAux)
                EnsureAuxOrbitStateCapacity(previewPixels * AuxOrbitStateStrideBytes);
            job.PreviewSurface = acquired;
            job.PreviewStarted = Stopwatch.GetTimestamp();
            job.PreviewActive = previewPixels;
        }

        long submitStart = Stopwatch.GetTimestamp();
        ComputeProgramBinding binding = GetOrCreateProgram(job.FractalType, precision, job.EnableAux, job.ExtendedRange);
        BindComputeResources(
            binding,
            job.PreviewSurface,
            job.EnableAux,
            persistOrbitState: true,
            job.PreviewLimit,
            precision,
            job.XMin,
            job.XMax,
            job.YMin,
            job.YMax,
            job.JuliaX,
            job.JuliaY);
        if (job.Reference != null)
            BindReference(job, binding);

        _gl.Uniform2(binding.UTileOffset, 0, 0);
        _gl.Uniform2(binding.UTileMax, previewPlan.Width, previewPlan.Height);
        _gl.Uniform1(binding.UTileWidth, previewPlan.Width);
        _gl.Uniform1(binding.UPassStartIteration, job.PreviewIteration);
        _gl.Uniform1(binding.UPassEndIteration, passEnd);
        ClearActiveCount();

        uint numGroupsX = (uint)((previewPlan.Width + WorkgroupSize - 1) / WorkgroupSize);
        uint numGroupsY = (uint)((previewPlan.Height + WorkgroupSize - 1) / WorkgroupSize);
        bool queryStarted = _timerQueries?.Begin(job.JobId, GpuTimingCategory.Compute) ?? false;
        _gl.DispatchCompute(numGroupsX, numGroupsY, 1);
        if (queryStarted)
            _timerQueries!.End();

        _gl.MemoryBarrier(MemoryBarrierMask.ShaderStorageBarrierBit | MemoryBarrierMask.BufferUpdateBarrierBit);
        job.PreviewFence = _gl.FenceSync(SyncCondition.SyncGpuCommandsComplete, (SyncBehaviorFlags)0);
        _gl.Flush();
        job.PreviewIteration = passEnd;
        job.PreviewWorkUnits = workUnits;
        job.AccumulatedSubmitMs += Stopwatch.GetElapsedTime(submitStart).TotalMilliseconds;
        RecordResourcePeaks();
        return true;
    }

    private bool WaitForFence(ComputeJobState job, nint fence, long stepStart, double targetBudgetMs)
    {
        long waitStart = Stopwatch.GetTimestamp();
        double remainingMs = Math.Clamp(targetBudgetMs - Stopwatch.GetElapsedTime(stepStart).TotalMilliseconds, 0.0, 1000.0);
        GLEnum status = _gl.ClientWaitSync(fence, (SyncObjectMask)0, (ulong)(remainingMs * 1e6));
        job.AccumulatedWaitMs += Stopwatch.GetElapsedTime(waitStart).TotalMilliseconds;
        return status is GLEnum.AlreadySignaled or GLEnum.ConditionSatisfied;
    }

    /// <summary>
    /// Returns the smallest iteration at which a pixel has escaped, or infinity while none has.
    /// </summary>
    private unsafe double ReadFirstEscapeIteration(HeightFieldSurface surface)
    {
        uint minBits = uint.MaxValue;
        _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, surface.BoundsBuffer);
        _gl.GetBufferSubData(BufferTargetARB.ShaderStorageBuffer, 0, sizeof(uint), &minBits);
        _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, 0);
        return minBits == uint.MaxValue
            ? double.PositiveInfinity
            : Math.Pow(2.0, BitConverter.UInt32BitsToSingle(minBits)) - 1.0;
    }

    private unsafe bool PrepareReference(ComputeJobState job, double targetBudgetMs)
    {
        if (job.ReferenceReady)
            return true;

        DeepView view = job.ExactView!.Value;
        if (job.Reference == null && ReuseReferenceOrbits && _referenceOrbit != null &&
            _referenceOrbit.TryMeasureOffset(view, job.FractalType, job.JuliaX, job.JuliaY, job.ExtendedRange, job.MaxIterations,
                out double offsetX, out double offsetY))
        {
            job.Reference = _referenceOrbit;
            job.ReferenceOffsetX = offsetX;
            job.ReferenceOffsetY = offsetY;
        }

        if (job.Reference != null && job.Reference == _referenceOrbit)
        {
            // Earlier dispatches read only the samples below their own counts, so new samples can follow them.
            if (!_referenceOrbit.Advance(targetBudgetMs, job.MaxIterations))
                return false;
            UploadNewReferenceSamples();
            job.ReferenceReady = true;
            return true;
        }

        // A superseded dispatch may still read the shared buffer until its fence signals.
        if (_referenceBuffer != 0)
        {
            if (GlobalOutstandingDispatches > 0)
                return false;
            ReleaseReferenceBuffer();
        }

        if (job.Reference == null)
        {
            int capacity = PerturbationOrbit.ChooseCapacity(job.MaxIterations);
            long wanted = PerturbationOrbit.CalculateBufferBytes(capacity, job.FractalType);
            TrimIdleSurfaces(wanted);
            if (LiveSurfaceBytes > ResourceLimits.MaxLiveSurfaceBytes - wanted)
                capacity = job.MaxIterations; // Without room to grow, the orbit covers the current limit only.
            job.Reference = new PerturbationOrbit(view, job.FractalType, job.JuliaX, job.JuliaY, capacity, job.ExtendedRange);
        }

        long bytes = PerturbationOrbit.CalculateBufferBytes(job.Reference.Capacity, job.FractalType);
        TrimIdleSurfaces(bytes);
        if (LiveSurfaceBytes > ResourceLimits.MaxLiveSurfaceBytes - bytes)
            return false;

        if (!job.Reference.Advance(targetBudgetMs, job.MaxIterations))
            return false;

        _referenceBuffer = _gl.GenBuffer();
        _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, _referenceBuffer);
        fixed (ReferenceSample* samples = job.Reference.Samples)
            _gl.BufferData(BufferTargetARB.ShaderStorageBuffer, (nuint)bytes, samples, BufferUsageARB.StaticDraw);
        _referenceBufferBytes = bytes;
        _referenceOrbit = job.Reference;
        _uploadedPrimaryCount = job.Reference.PrimaryCount;
        _uploadedSecondaryCount = job.Reference.SecondaryCount;
        ReferenceOrbitsCreated++;
        job.ReferenceReady = true;
        return true;
    }

    private unsafe void UploadNewReferenceSamples()
    {
        PerturbationOrbit orbit = _referenceOrbit!;
        if (orbit.PrimaryCount == _uploadedPrimaryCount && orbit.SecondaryCount == _uploadedSecondaryCount)
            return;

        _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, _referenceBuffer);
        fixed (ReferenceSample* samples = orbit.Samples)
        {
            UploadRange(samples, 0, _uploadedPrimaryCount, orbit.PrimaryCount);
            UploadRange(samples, orbit.Stride, _uploadedSecondaryCount, orbit.SecondaryCount);
        }
        _uploadedPrimaryCount = orbit.PrimaryCount;
        _uploadedSecondaryCount = orbit.SecondaryCount;

        void UploadRange(ReferenceSample* samples, int origin, int from, int to)
        {
            if (to > from)
            {
                _gl.BufferSubData(BufferTargetARB.ShaderStorageBuffer, (nint)((long)(origin + from) * PerturbationOrbit.SampleBytes),
                    (nuint)((long)(to - from) * PerturbationOrbit.SampleBytes), samples + origin + from);
            }
        }
    }

    private void BindReference(ComputeJobState job, ComputeProgramBinding? previewBinding = null)
    {
        ComputeProgramBinding binding = previewBinding ?? job.Binding;
        DeepView view = job.ExactView!.Value;
        PerturbationOrbit reference = job.Reference!;
        _gl.BindBufferBase(BufferTargetARB.ShaderStorageBuffer, 6, _referenceBuffer);
        _gl.Uniform1(binding.UViewScale, Math.ScaleB(2.0 / view.ZoomMantissa, job.ExtendedRange ? 0 : -view.ZoomExponent));
        _gl.Uniform1(binding.UViewExponent, -view.ZoomExponent);
        _gl.Uniform1(binding.UPrimaryCount, _uploadedPrimaryCount);
        _gl.Uniform1(binding.USecondaryCount, _uploadedSecondaryCount);
        _gl.Uniform1(binding.UReferenceStride, reference.Stride);
        _gl.Uniform2(binding.UReferenceOffset, job.ReferenceOffsetX, job.ReferenceOffsetY);
    }

    // Lets a test compare what the shader reads with a new orbit.
    internal unsafe (ReferenceSample[] Samples, int PrimaryCount, int SecondaryCount, int Stride) ReadReferenceBuffer()
    {
        if (_referenceBuffer == 0 || _referenceOrbit == null)
            return ([], 0, 0, 0);

        var samples = new ReferenceSample[_referenceBufferBytes / PerturbationOrbit.SampleBytes];
        _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, _referenceBuffer);
        fixed (ReferenceSample* destination = samples)
            _gl.GetBufferSubData(BufferTargetARB.ShaderStorageBuffer, 0, (nuint)_referenceBufferBytes, destination);
        _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, 0);
        return (samples, _uploadedPrimaryCount, _uploadedSecondaryCount, _referenceOrbit.Stride);
    }

    private void ReleaseReferenceBuffer()
    {
        if (_referenceBuffer != 0)
            _gl.DeleteBuffer(_referenceBuffer);
        _referenceBuffer = 0;
        _referenceBufferBytes = 0;
        _referenceOrbit = null;
        _uploadedPrimaryCount = 0;
        _uploadedSecondaryCount = 0;
    }

    private void BindComputeResources(
        ComputeProgramBinding binding,
        HeightFieldSurface surface,
        bool enableAux,
        bool persistOrbitState,
        int maxIterations,
        ComputePrecision precision,
        double xMin,
        double xMax,
        double yMin,
        double yMax,
        double juliaX,
        double juliaY)
    {
        _gl.BindBufferBase(BufferTargetARB.ShaderStorageBuffer, 1, surface.BoundsBuffer);
        _gl.BindBufferBase(BufferTargetARB.ShaderStorageBuffer, 2, persistOrbitState ? _ssboOrbitState : _ssboSmallOrbitState);
        _gl.BindBufferBase(BufferTargetARB.ShaderStorageBuffer, 3, _ssboActiveCount);
        _gl.BindImageTexture(0, surface.HeightTexture, 0, false, 0, GLEnum.WriteOnly, GLEnum.R32f);
        if (enableAux && surface.AuxTexture != 0)
        {
            _gl.BindImageTexture(4, surface.AuxTexture, 0, false, 0, GLEnum.WriteOnly, GLEnum.Rgba8);
            _gl.BindBufferBase(BufferTargetARB.ShaderStorageBuffer, 5, persistOrbitState ? _ssboAuxOrbitState : _ssboSmallAuxOrbitState);
        }

        _gl.UseProgram(binding.Handle);
        LastDispatchedProgramHandle = binding.Handle;

        _gl.Uniform1(binding.UWidth, surface.Width);
        _gl.Uniform1(binding.UHeight, surface.Height);
        _gl.Uniform1(binding.UMaxIterations, maxIterations);
        _gl.Uniform1(binding.UPersistState, persistOrbitState ? 1 : 0);
        if (binding.ULog2PixelStep >= 0)
        {
            double stepX = surface.Width > 1 ? (xMax - xMin) / (surface.Width - 1) : (xMax - xMin);
            double stepY = surface.Height > 1 ? (yMax - yMin) / (surface.Height - 1) : (yMax - yMin);
            float log2PixelStep = (float)Math.Log2(Math.Max(Math.Min(Math.Abs(stepX), Math.Abs(stepY)), 1e-300));
            _gl.Uniform1(binding.ULog2PixelStep, log2PixelStep);
        }

        BindPrecisionUniforms(
            binding,
            precision,
            surface.Width,
            surface.Height,
            xMin,
            xMax,
            yMin,
            yMax,
            juliaX,
            juliaY);
    }

    private void BindPrecisionUniforms(
        ComputeProgramBinding binding,
        ComputePrecision precision,
        int width,
        int height,
        double xMin,
        double xMax,
        double yMin,
        double yMax,
        double juliaX,
        double juliaY)
    {
        switch (precision)
        {
            case ComputePrecision.Perturbation:
                break;

            case ComputePrecision.FP32:
                _gl.Uniform1(binding.UXMin, (float)xMin);
                _gl.Uniform1(binding.UYMin, (float)yMin);
                _gl.Uniform1(binding.UXMax, (float)xMax);
                _gl.Uniform1(binding.UYMax, (float)yMax);
                if (binding.UJuliaC >= 0)
                    _gl.Uniform2(binding.UJuliaC, (float)juliaX, (float)juliaY);
                break;

            case ComputePrecision.DF64:
                double stepX = width > 1 ? (xMax - xMin) / (width - 1) : 0.0;
                double stepY = height > 1 ? (yMax - yMin) / (height - 1) : 0.0;
                (float xMinHi, float xMinLo) = SplitDouble(xMin);
                (float yMinHi, float yMinLo) = SplitDouble(yMin);
                (float stepXHi, float stepXLo) = SplitDouble(stepX);
                (float stepYHi, float stepYLo) = SplitDouble(stepY);
                _gl.Uniform2(binding.UXMin, xMinHi, xMinLo);
                _gl.Uniform2(binding.UYMin, yMinHi, yMinLo);
                _gl.Uniform2(binding.UStepX, stepXHi, stepXLo);
                _gl.Uniform2(binding.UStepY, stepYHi, stepYLo);
                if (binding.UJuliaCX >= 0)
                {
                    (float jxHi, float jxLo) = SplitDouble(juliaX);
                    _gl.Uniform2(binding.UJuliaCX, jxHi, jxLo);
                }
                if (binding.UJuliaCY >= 0)
                {
                    (float jyHi, float jyLo) = SplitDouble(juliaY);
                    _gl.Uniform2(binding.UJuliaCY, jyHi, jyLo);
                }
                break;

            default:
                _gl.Uniform1(binding.UXMin, xMin);
                _gl.Uniform1(binding.UYMin, yMin);
                _gl.Uniform1(binding.UXMax, xMax);
                _gl.Uniform1(binding.UYMax, yMax);
                if (binding.UJuliaC >= 0)
                    _gl.Uniform2(binding.UJuliaC, juliaX, juliaY);
                break;
        }
    }

    /// <summary>
    /// Computes the entire current fractal synchronously by polling fences until complete.
    /// </summary>
    public HeightFieldFrame Compute()
    {
        BeginCompute();
        while (true)
        {
            HeightFieldFrame? frame = StepCompute(double.MaxValue);
            if (frame != null && frame.IsComplete)
                return frame;

            Thread.Sleep(0);
        }
    }

    public void Resize(int width, int height)
    {
        if (Width == width && Height == height)
            return;

        Width = width;
        Height = height;
        _pendingRequest = null;
        RetireActiveJob();
        UpdatePendingStatusFlags();
        RecordResourcePeaks();
    }

    private void PollJobFences(ComputeJobState job)
    {
        while (job.InFlight.Count > 0)
        {
            InFlightPass pass = job.InFlight[0];
            GLEnum status = _gl.ClientWaitSync(pass.Fence, (SyncObjectMask)0, 0);
            if (status != GLEnum.AlreadySignaled && status != GLEnum.ConditionSatisfied)
                break;

            _gl.DeleteSync(pass.Fence);
            job.InFlight.RemoveAt(0);

            if (pass.IsMultiPass)
            {
                CompleteTilePasses(job);
            }
            else
            {
                job.CompletedPasses += pass.PassCountSpan;
            }
        }
    }

    /// <summary>
    /// Submits the next pass of every open tile and opens new tiles while there is room. The passes are independent
    /// of each other and run in parallel. Together they fill the GPU, which a single small tile cannot do.
    /// </summary>
    private bool SubmitTilePasses(ComputeJobState job, ComputeResourceLimits limits)
    {
        int maxTiles = _retiredSurfaces.Count > 0 ? 2 : MaxOpenTiles;
        int baseDispatches = GlobalOutstandingDispatches;
        long baseWorkUnits = GlobalOutstandingWorkUnits;
        int submitted = 0;
        long submittedWorkUnits = 0;
        bool queryStarted = false;

        // Makes the state from earlier passes visible and keeps the counters from being cleared too early.
        _gl.MemoryBarrier(MemoryBarrierMask.ShaderStorageBarrierBit | MemoryBarrierMask.BufferUpdateBarrierBit);
        ClearActiveCount();

        for (int slot = 0; slot < MaxOpenTiles && submitted < maxTiles; slot++)
        {
            OpenTile? tile = job.OpenTiles[slot];
            if (tile == null && job.AllTilesStarted)
                continue;

            tile ??= new OpenTile(job.NextTileX, job.NextTileY);
            int passStart = tile.PassIndex * job.Plan.IterationsPerPass;
            int passEnd = Math.Min(job.MaxIterations, passStart + job.Plan.IterationsPerPass);
            (int tileW, int tileH) = GetTileDimensions(job, tile.X, tile.Y);
            long workUnits = CalculateDispatchWorkUnits(tileW, tileH, passEnd - passStart, job.Plan.Precision);
            if (!ComputeResourceLimiter.CanSubmitDispatch(baseDispatches + submitted, baseWorkUnits + submittedWorkUnits, workUnits, limits))
                break;

            if (job.OpenTiles[slot] == null)
            {
                job.OpenTiles[slot] = tile;
                AdvanceTileCursor(job);
            }

            if (!queryStarted)
                queryStarted = _timerQueries?.Begin(job.JobId, GpuTimingCategory.Compute) ?? false;

            BindTileState(job, slot);
            DispatchTile(job, tile.X, tile.Y, passStart, passEnd);
            tile.InFlight = true;
            submitted++;
            submittedWorkUnits += workUnits;
        }

        if (queryStarted)
            _timerQueries!.End();
        if (submitted == 0)
            return false;

        _gl.MemoryBarrier(MemoryBarrierMask.ShaderStorageBarrierBit | MemoryBarrierMask.BufferUpdateBarrierBit);
        nint fence = _gl.FenceSync(SyncCondition.SyncGpuCommandsComplete, (SyncBehaviorFlags)0);
        _gl.Flush();
        job.InFlight.Add(new InFlightPass(fence, IsMultiPass: true, submitted, submittedWorkUnits));
        RecordResourcePeaks();
        return true;
    }

    private unsafe void CompleteTilePasses(ComputeJobState job)
    {
        Span<uint> counters = stackalloc uint[ActiveCountBufferBytes / sizeof(uint)];
        fixed (uint* ptr = counters)
        {
            _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, _ssboActiveCount);
            _gl.GetBufferSubData(BufferTargetARB.ShaderStorageBuffer, 0, ActiveCountBufferBytes, ptr);
            _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, 0);
        }

        for (int slot = 0; slot < MaxOpenTiles; slot++)
        {
            if (job.OpenTiles[slot] is not { InFlight: true } tile)
                continue;

            tile.InFlight = false;
            uint activePixels = counters[slot * BufferRangeAlignment / sizeof(uint)];
            if (activePixels == 0 || tile.PassIndex + 1 >= job.Plan.PassesPerTile)
            {
                job.CompletedPasses += job.Plan.PassesPerTile - tile.PassIndex;
                job.OpenTiles[slot] = null;
            }
            else
            {
                job.CompletedPasses++;
                tile.PassIndex++;
            }
        }
    }

    private static int GetStateRangeBytes(ComputeJobState job, int strideBytes)
    {
        int tilePixels = Math.Min(job.Plan.TileSize, job.Width) * Math.Min(job.Plan.TileSize, job.Height);
        return (tilePixels * strideBytes + BufferRangeAlignment - 1) / BufferRangeAlignment * BufferRangeAlignment;
    }

    private void BindTileState(ComputeJobState job, int slot)
    {
        int orbitBytes = GetStateRangeBytes(job, OrbitStateStrideBytes);
        _gl.BindBufferRange(BufferTargetARB.ShaderStorageBuffer, 2, _ssboOrbitState, slot * orbitBytes, (nuint)orbitBytes);
        _gl.BindBufferRange(BufferTargetARB.ShaderStorageBuffer, 3, _ssboActiveCount, slot * BufferRangeAlignment, sizeof(uint));
        if (job.EnableAux)
        {
            int auxBytes = GetStateRangeBytes(job, AuxOrbitStateStrideBytes);
            _gl.BindBufferRange(BufferTargetARB.ShaderStorageBuffer, 5, _ssboAuxOrbitState, slot * auxBytes, (nuint)auxBytes);
        }
    }

    private static (int TileWidth, int TileHeight) GetTileDimensions(ComputeJobState job, int tileX, int tileY) =>
        (Math.Min(job.Plan.TileSize, job.Width - tileX),
         Math.Min(job.Plan.TileSize, job.Height - tileY));

    private void DispatchTile(ComputeJobState job, int tileX, int tileY, int passStart, int passEnd)
    {
        (int tileW, int tileH) = GetTileDimensions(job, tileX, tileY);

        _gl.Uniform2(job.Binding.UTileOffset, tileX, tileY);
        _gl.Uniform2(job.Binding.UTileMax, tileX + tileW, tileY + tileH);
        _gl.Uniform1(job.Binding.UTileWidth, tileW);
        _gl.Uniform1(job.Binding.UPassStartIteration, passStart);
        _gl.Uniform1(job.Binding.UPassEndIteration, passEnd);

        uint numGroupsX = (uint)((tileW + WorkgroupSize - 1) / WorkgroupSize);
        uint numGroupsY = (uint)((tileH + WorkgroupSize - 1) / WorkgroupSize);
        _gl.DispatchCompute(numGroupsX, numGroupsY, 1);
    }

    private static int CountInFlightTiles(ComputeJobState job)
    {
        int count = 0;
        for (int i = 0; i < job.InFlight.Count; i++)
            count += job.InFlight[i].PassCountSpan;
        return count;
    }

    private static void AdvanceTileCursor(ComputeJobState job)
    {
        job.NextTileX += job.Plan.TileSize;
        if (job.NextTileX >= job.Width)
        {
            job.NextTileX = 0;
            job.NextTileY += job.Plan.TileSize;
            if (job.NextTileY >= job.Height)
                job.AllTilesStarted = true;
        }
    }

    private void RetireActiveJob()
    {
        if (_activeJob == null)
            return;

        ComputeJobState job = _activeJob;
        _activeJob = null;

        if (job.PreviewSurface != null)
        {
            if (job.PreviewFence != 0)
            {
                _retiredSurfaces.Add(new RetiredSurface(job.PreviewSurface, job.PreviewFence, 1, job.PreviewWorkUnits));
                job.PreviewFence = 0;
            }
            else
            {
                ReturnPreviewSurfaceToPool(job.PreviewSurface);
            }
            job.PreviewSurface = null;
        }
        else if (job.PreviewFence != 0)
        {
            _gl.DeleteSync(job.PreviewFence);
            job.PreviewFence = 0;
        }

        if (job.Surface != null)
        {
            if (job.InFlight.Count > 0)
            {
                int workDispatches = CountInFlightTiles(job);
                long workUnits = 0;
                for (int i = 0; i < job.InFlight.Count; i++)
                    workUnits += job.InFlight[i].WorkUnits;

                for (int i = 0; i < job.InFlight.Count - 1; i++)
                    _gl.DeleteSync(job.InFlight[i].Fence);

                nint retireFence = job.InFlight[^1].Fence;
                job.InFlight.Clear();
                _retiredSurfaces.Add(new RetiredSurface(job.Surface, retireFence, workDispatches, workUnits));
            }
            else
            {
                ReturnWorkSurfaceToPool(job.Surface);
            }

            job.Surface = null;
        }
        else
        {
            for (int i = 0; i < job.InFlight.Count; i++)
                _gl.DeleteSync(job.InFlight[i].Fence);
            job.InFlight.Clear();
        }

        UpdatePendingStatusFlags();
        RecordResourcePeaks();
    }

    private void ReclaimRetiredSurfaces()
    {
        for (int i = _retiredSurfaces.Count - 1; i >= 0; i--)
        {
            RetiredSurface retired = _retiredSurfaces[i];
            if (retired.Fence != 0)
            {
                GLEnum status = _gl.ClientWaitSync(retired.Fence, (SyncObjectMask)0, 0);
                if (status != GLEnum.AlreadySignaled && status != GLEnum.ConditionSatisfied)
                    continue;

                _gl.DeleteSync(retired.Fence);
            }

            _retiredSurfaces.RemoveAt(i);
            if (retired.Surface.Width == Width && retired.Surface.Height == Height)
                ReturnWorkSurfaceToPool(retired.Surface);
            else if (retired.Surface.Width <= 192 && retired.Surface.Height <= 192)
                ReturnPreviewSurfaceToPool(retired.Surface);
            else
                retired.Surface.Dispose();
        }
    }

    private bool HasMatchingFreeSurface(int width, int height, bool enableAux)
    {
        foreach (HeightFieldSurface candidate in _freeSurfaces)
        {
            if (!candidate.Disposed && candidate.Width == width && candidate.Height == height && candidate.HasAux == enableAux)
                return true;
        }
        return false;
    }

    private bool TryAcquirePreviewSurface(int width, int height, bool enableAux, out HeightFieldSurface? surface)
    {
        if (_cachedPreviewSurface != null)
        {
            HeightFieldSurface cached = _cachedPreviewSurface;
            _cachedPreviewSurface = null;
            if (!cached.Disposed && cached.Width == width && cached.Height == height && cached.HasAux == enableAux)
            {
                surface = cached;
                return true;
            }

            cached.Dispose();
        }

        long neededBytes = ComputeResourceLimiter.CalculateSurfaceBytes(width, height, enableAux);
        TrimIdleSurfaces(neededBytes);
        if (!ComputeResourceLimiter.CanAllocateSurface(LiveSurfaceCount, LiveSurfaceBytes, neededBytes, ResourceLimits))
        {
            surface = null;
            return false;
        }

        surface = new HeightFieldSurface(_gl, width, height, enableAux);
        return true;
    }

    private bool TryAcquireWorkSurface(int width, int height, bool enableAux, out HeightFieldSurface? surface)
    {
        while (_freeSurfaces.Count > 0)
        {
            HeightFieldSurface candidate = _freeSurfaces.Pop();
            if (!candidate.Disposed && candidate.Width == width && candidate.Height == height && candidate.HasAux == enableAux)
            {
                surface = candidate;
                return true;
            }

            candidate.Dispose();
        }

        long neededBytes = ComputeResourceLimiter.CalculateSurfaceBytes(width, height, enableAux);
        TrimIdleSurfaces(neededBytes);
        if (!ComputeResourceLimiter.CanAllocateSurface(LiveSurfaceCount, LiveSurfaceBytes, neededBytes, ResourceLimits))
        {
            surface = null;
            return false;
        }

        surface = new HeightFieldSurface(_gl, width, height, enableAux);
        return true;
    }

    private void ReturnWorkSurfaceToPool(HeightFieldSurface surface)
    {
        if (surface.Disposed)
            return;

        ComputeResourceLimits limits = ResourceLimits;
        long bytes = CalculateSurfaceBytes(surface);
        if (surface.Width == Width &&
            surface.Height == Height &&
            surface.HasAux == EnableAuxiliaryFeatures &&
            _freeSurfaces.Count < MaxPooledFreeSurfaces &&
            LiveSurfaceCount < limits.MaxLiveSurfaces &&
            LiveSurfaceBytes + bytes <= limits.MaxLiveSurfaceBytes)
        {
            _freeSurfaces.Push(surface);
            return;
        }

        surface.Dispose();
    }

    private void ReturnPreviewSurfaceToPool(HeightFieldSurface surface)
    {
        if (surface.Disposed)
            return;

        _cachedPreviewSurface?.Dispose();
        _cachedPreviewSurface = null;

        ComputeResourceLimits limits = ResourceLimits;
        long bytes = CalculateSurfaceBytes(surface);
        if (surface.HasAux == EnableAuxiliaryFeatures &&
            LiveSurfaceCount < limits.MaxLiveSurfaces &&
            LiveSurfaceBytes + bytes <= limits.MaxLiveSurfaceBytes)
        {
            _cachedPreviewSurface = surface;
            return;
        }

        surface.Dispose();
    }

    private void TrimIdleSurfaces(long additionalNeededBytes)
    {
        ComputeResourceLimits limits = ResourceLimits;
        while (_freeSurfaces.Count > 0 &&
               (LiveSurfaceCount >= limits.MaxLiveSurfaces ||
                LiveSurfaceBytes + additionalNeededBytes > limits.MaxLiveSurfaceBytes))
        {
            _freeSurfaces.Pop().Dispose();
        }

        if (_cachedPreviewSurface != null &&
            (LiveSurfaceCount >= limits.MaxLiveSurfaces ||
             LiveSurfaceBytes + additionalNeededBytes > limits.MaxLiveSurfaceBytes))
        {
            _cachedPreviewSurface.Dispose();
            _cachedPreviewSurface = null;
        }
    }

    private void UpdatePendingStatusFlags()
    {
        bool pending = _activeJob != null || _pendingRequest.HasValue;
        HasPendingCompute = pending;
        IsComputing = pending;
        if (!pending)
            ComputeProgress = PublishedFrame != null ? 1f : 0f;
    }

    private void RecordResourcePeaks()
    {
        PeakLiveSurfaces = Math.Max(PeakLiveSurfaces, LiveSurfaceCount);
        PeakLiveSurfaceBytes = Math.Max(PeakLiveSurfaceBytes, LiveSurfaceBytes);
        PeakGlobalOutstandingDispatches = Math.Max(PeakGlobalOutstandingDispatches, GlobalOutstandingDispatches);
        PeakGlobalOutstandingWorkUnits = Math.Max(PeakGlobalOutstandingWorkUnits, GlobalOutstandingWorkUnits);
    }

    private unsafe void EnsureOrbitStateCapacity(int requiredBytes)
    {
        if ((nuint)requiredBytes <= _orbitStateCapacityBytes)
            return;

        _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, _ssboOrbitState);
        _gl.BufferData(BufferTargetARB.ShaderStorageBuffer, (nuint)requiredBytes, null, BufferUsageARB.DynamicCopy);
        _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, 0);
        _orbitStateCapacityBytes = (nuint)requiredBytes;
    }

    private unsafe void EnsureAuxOrbitStateCapacity(int requiredBytes)
    {
        if ((nuint)requiredBytes <= _auxOrbitStateCapacityBytes)
            return;

        _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, _ssboAuxOrbitState);
        _gl.BufferData(BufferTargetARB.ShaderStorageBuffer, (nuint)requiredBytes, null, BufferUsageARB.DynamicCopy);
        _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, 0);
        _auxOrbitStateCapacityBytes = (nuint)requiredBytes;
    }

    // Clears on the GPU. Writing from the CPU would wait for any dispatch that still uses the counters.
    private unsafe void ClearActiveCount()
    {
        _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, _ssboActiveCount);
        _gl.ClearBufferSubData(BufferTargetARB.ShaderStorageBuffer, SizedInternalFormat.R32ui, 0, ActiveCountBufferBytes, PixelFormat.RedInteger, PixelType.UnsignedInt, null);
    }

    private unsafe uint ReadActiveCount()
    {
        uint count = 0u;
        _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, _ssboActiveCount);
        _gl.GetBufferSubData(BufferTargetARB.ShaderStorageBuffer, 0, sizeof(uint), &count);
        _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, 0);
        return count;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        ReleaseReferenceBuffer();

        if (_activeJob != null)
        {
            foreach (InFlightPass pass in _activeJob.InFlight)
                _gl.DeleteSync(pass.Fence);

            if (_activeJob.PreviewFence != 0)
                _gl.DeleteSync(_activeJob.PreviewFence);
            _activeJob.PreviewSurface?.Dispose();

            _activeJob.InFlight.Clear();
            _activeJob.Surface?.Dispose();
            _activeJob = null;
        }
        _pendingRequest = null;

        foreach (RetiredSurface retired in _retiredSurfaces)
        {
            if (retired.Fence != 0)
                _gl.DeleteSync(retired.Fence);
            retired.Surface.Dispose();
        }
        _retiredSurfaces.Clear();

        while (_freeSurfaces.Count > 0)
            _freeSurfaces.Pop().Dispose();

        _cachedPreviewSurface?.Dispose();
        _cachedPreviewSurface = null;

        _publishedSurface?.Dispose();
        _publishedSurface = null;

        foreach (ComputeProgramBinding binding in _programs.Values)
            _gl.DeleteProgram(binding.Handle);

        _programs.Clear();
        _gl.DeleteBuffer(_ssboOrbitState);
        _gl.DeleteBuffer(_ssboSmallOrbitState);
        _gl.DeleteBuffer(_ssboAuxOrbitState);
        _gl.DeleteBuffer(_ssboSmallAuxOrbitState);
        _gl.DeleteBuffer(_ssboActiveCount);
    }
}
