using Silk.NET.OpenGL;
using System.Diagnostics;

namespace MandelbrotGpu;

public enum PrecisionMode
{
    Auto,
    ForceFP32,
    ForceFP64
}

public readonly record struct DispatchPlan(bool UseF32, int TileSize, int TileCount);

/// <summary>
/// GPU-accelerated fractal set computation using specialized OpenGL Compute Shaders.
/// Supports progressive multi-frame tiled execution that can be canceled cleanly on new input.
/// </summary>
public sealed class MandelbrotCompute : IDisposable
{
    private const int WorkgroupSize = 8;
    private const int MinTileSize = 32;
    private const long MaxSingleDispatchWorkUnits = 4_000_000_000L;

    private readonly record struct ComputeProgramBinding(
        uint Handle,
        int UWidth,
        int UHeight,
        int UTileOffset,
        int UTileMax,
        int UXMin,
        int UYMin,
        int UXMax,
        int UYMax,
        int UMaxIterations,
        int UJuliaC);

    public PrecisionMode CurrentPrecisionMode { get; set; } = PrecisionMode.Auto;
    public bool IsComputing { get; private set; }
    public bool HasPendingCompute { get; private set; }
    public float ComputeProgress { get; private set; } = 1f;
    public int LastTileSize { get; private set; }
    public int LastTileCount { get; private set; }
    public bool LastDispatchUsedF64 { get; private set; }

    // Zoom threshold: below this, float is accurate enough (fast), above we need double
    public const double FloatPrecisionZoomLimit = 500_000.0;

    public FractalKind FractalType { get; set; } = FractalKind.Mandelbrot;
    public double CenterX { get; set; } = -0.5;
    public double CenterY { get; set; } = 0.0;
    public double Zoom { get; set; } = 1.0;
    public int MaxIterations { get; set; } = 256;
    public double JuliaConstantX { get; set; } = -0.8;
    public double JuliaConstantY { get; set; } = 0.156;
    public int Width { get; private set; }
    public int Height { get; private set; }

    // Reported mode so UI can display it
    public string PrecisionStatus => CurrentPrecisionMode switch
    {
        PrecisionMode.ForceFP32 => "FORCED FP32 (Fast)",
        PrecisionMode.ForceFP64 => "FORCED FP64 (Precise)",
        _ => Zoom < FloatPrecisionZoomLimit ? "AUTO: FP32 (Fast)" : "AUTO: FP64 (Precise)"
    };

    private readonly GL _gl;
    private readonly Dictionary<(FractalKind Kind, bool UseF32), ComputeProgramBinding> _programs = new();
    private readonly uint _ssboMinMax;
    private bool _disposed;

    // Active progressive compute job state
    private uint _activeTargetTexture;
    private DispatchPlan _activePlan;
    private ComputeProgramBinding _activeBinding;
    private double _activeXMin;
    private double _activeXMax;
    private double _activeYMin;
    private double _activeYMax;
    private int _activeNextTileX;
    private int _activeNextTileY;
    private int _activeCompletedTiles;
    private long _activeAllocatedBefore;
    private double _accumulatedDispatchMs;
    private double _accumulatedSyncMs;

    public MandelbrotCompute(GL gl, int width, int height)
    {
        _gl = gl;
        Width = width;
        Height = height;

        // Pre-warm default Mandelbrot FP32 shader at startup to validate compute shader support early.
        GetOrCreateProgram(FractalKind.Mandelbrot, useF32: true);

        // Create SSBO for min/max tracking (2 uints)
        _ssboMinMax = _gl.GenBuffer();
        _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, _ssboMinMax);
        // Allocate 8 bytes (2x uint)
        unsafe { _gl.BufferData(BufferTargetARB.ShaderStorageBuffer, 2 * sizeof(uint), null, BufferUsageARB.DynamicCopy); }
        _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, 0);

        Console.WriteLine("Fractal compute initialized with OpenGL Compute Shaders.");
    }

    private ComputeProgramBinding GetOrCreateProgram(FractalKind kind, bool useF32)
    {
        var key = (kind, useF32);
        if (_programs.TryGetValue(key, out ComputeProgramBinding existing))
            return existing;

        string source = Shaders.BuildComputeShaderSource(kind, useF64: !useF32);
        uint handle = CreateComputeProgram(source);
        var binding = new ComputeProgramBinding(
            handle,
            _gl.GetUniformLocation(handle, "uWidth"),
            _gl.GetUniformLocation(handle, "uHeight"),
            _gl.GetUniformLocation(handle, "uTileOffset"),
            _gl.GetUniformLocation(handle, "uTileMax"),
            _gl.GetUniformLocation(handle, "uXMin"),
            _gl.GetUniformLocation(handle, "uYMin"),
            _gl.GetUniformLocation(handle, "uXMax"),
            _gl.GetUniformLocation(handle, "uYMax"),
            _gl.GetUniformLocation(handle, "uMaxIterations"),
            _gl.GetUniformLocation(handle, "uJuliaC"));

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
    /// Computes a TDR-safe dispatch plan, splitting heavy FP64 or high-iteration frames into aligned tiles.
    /// </summary>
    public DispatchPlan PlanDispatch() =>
        CalculateDispatchPlan(Width, Height, MaxIterations, Zoom, CurrentPrecisionMode);

    internal static DispatchPlan CalculateDispatchPlan(
        int width,
        int height,
        int maxIterations,
        double zoom,
        PrecisionMode precisionMode)
    {
        bool useF32 = precisionMode switch
        {
            PrecisionMode.ForceFP32 => true,
            PrecisionMode.ForceFP64 => false,
            _ => zoom < FloatPrecisionZoomLimit
        };

        long precisionWeight = useF32 ? 1L : 64L;
        int iterations = Math.Max(maxIterations, 1);
        long workUnits = (long)width * height * iterations * precisionWeight;
        int maxDimension = Math.Max(width, height);

        if (workUnits <= MaxSingleDispatchWorkUnits)
            return new DispatchPlan(useF32, maxDimension, 1);

        double pixelsPerTile = (double)MaxSingleDispatchWorkUnits / ((double)iterations * precisionWeight);
        int rawTileSize = (int)Math.Floor(Math.Sqrt(Math.Max(1.0, pixelsPerTile)));
        int alignedTileSize = (rawTileSize / WorkgroupSize) * WorkgroupSize;
        int tileSize = Math.Clamp(alignedTileSize, MinTileSize, maxDimension);

        int tilesX = (width + tileSize - 1) / tileSize;
        int tilesY = (height + tileSize - 1) / tileSize;
        return new DispatchPlan(useF32, tileSize, tilesX * tilesY);
    }

    /// <summary>
    /// Starts (or restarts) a fractal computation job for the target texture.
    /// Any previously pending multi-frame job is canceled immediately.
    /// </summary>
    public void BeginCompute(uint targetTextureHandle)
    {
        double aspectRatio = (double)Width / Height;
        double rangeY = 2.0 / Zoom;
        double rangeX = rangeY * aspectRatio;

        _activeXMin = CenterX - rangeX;
        _activeXMax = CenterX + rangeX;
        _activeYMin = CenterY - rangeY;
        _activeYMax = CenterY + rangeY;

        _activePlan = PlanDispatch();
        _activeBinding = GetOrCreateProgram(FractalType, _activePlan.UseF32);
        _activeTargetTexture = targetTextureHandle;
        _activeNextTileX = 0;
        _activeNextTileY = 0;
        _activeCompletedTiles = 0;
        _activeAllocatedBefore = GC.GetTotalAllocatedBytes(false);
        _accumulatedDispatchMs = 0;
        _accumulatedSyncMs = 0;

        LastTileSize = _activePlan.TileSize;
        LastTileCount = _activePlan.TileCount;
        LastDispatchUsedF64 = !_activePlan.UseF32;

        // Clear the MinMax SSBO [0xFFFFFFFF, 0] once at the start of the job.
        _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, _ssboMinMax);
        ReadOnlySpan<uint> initialMinMax = stackalloc uint[] { 0xFFFFFFFFu, 0u };
        unsafe
        {
            fixed (uint* ptr = initialMinMax)
            {
                _gl.BufferSubData(BufferTargetARB.ShaderStorageBuffer, 0, 2 * sizeof(uint), ptr);
            }
        }
        _gl.BindBufferBase(BufferTargetARB.ShaderStorageBuffer, 1, _ssboMinMax);

        HasPendingCompute = true;
        IsComputing = true;
        ComputeProgress = 0f;
    }

    /// <summary>
    /// Executes one frame's time-budgeted batch of tiles for the active compute job.
    /// </summary>
    public HeightFieldFrame StepCompute(double frameBudgetMs = 12.0)
    {
        if (!HasPendingCompute)
        {
            return new HeightFieldFrame(
                null,
                Width,
                Height,
                PrecisionStatus,
                _accumulatedDispatchMs,
                _accumulatedSyncMs,
                0.0,
                0)
            {
                TextureHandle = _activeTargetTexture,
                BoundsBufferHandle = _ssboMinMax,
                IsComplete = true,
                Progress = 1f
            };
        }

        long stepStart = Stopwatch.GetTimestamp();

        _gl.BindBufferBase(BufferTargetARB.ShaderStorageBuffer, 1, _ssboMinMax);
        _gl.BindImageTexture(0, _activeTargetTexture, 0, false, 0, GLEnum.WriteOnly, GLEnum.R32f);

        _gl.UseProgram(_activeBinding.Handle);
        _gl.Uniform1(_activeBinding.UWidth, Width);
        _gl.Uniform1(_activeBinding.UHeight, Height);
        _gl.Uniform1(_activeBinding.UMaxIterations, MaxIterations);

        if (_activePlan.UseF32)
        {
            _gl.Uniform1(_activeBinding.UXMin, (float)_activeXMin);
            _gl.Uniform1(_activeBinding.UYMin, (float)_activeYMin);
            _gl.Uniform1(_activeBinding.UXMax, (float)_activeXMax);
            _gl.Uniform1(_activeBinding.UYMax, (float)_activeYMax);
            if (_activeBinding.UJuliaC >= 0)
                _gl.Uniform2(_activeBinding.UJuliaC, (float)JuliaConstantX, (float)JuliaConstantY);
        }
        else
        {
            _gl.Uniform1(_activeBinding.UXMin, _activeXMin);
            _gl.Uniform1(_activeBinding.UYMin, _activeYMin);
            _gl.Uniform1(_activeBinding.UXMax, _activeXMax);
            _gl.Uniform1(_activeBinding.UYMax, _activeYMax);
            if (_activeBinding.UJuliaC >= 0)
                _gl.Uniform2(_activeBinding.UJuliaC, JuliaConstantX, JuliaConstantY);
        }

        while (_activeNextTileY < Height)
        {
            int tileH = Math.Min(_activePlan.TileSize, Height - _activeNextTileY);
            int tileW = Math.Min(_activePlan.TileSize, Width - _activeNextTileX);

            _gl.Uniform2(_activeBinding.UTileOffset, _activeNextTileX, _activeNextTileY);
            _gl.Uniform2(_activeBinding.UTileMax, _activeNextTileX + tileW, _activeNextTileY + tileH);

            uint numGroupsX = (uint)((tileW + WorkgroupSize - 1) / WorkgroupSize);
            uint numGroupsY = (uint)((tileH + WorkgroupSize - 1) / WorkgroupSize);

            _gl.DispatchCompute(numGroupsX, numGroupsY, 1);
            if (_activePlan.TileCount > 1)
                _gl.Finish();

            _activeCompletedTiles++;
            _activeNextTileX += _activePlan.TileSize;
            if (_activeNextTileX >= Width)
            {
                _activeNextTileX = 0;
                _activeNextTileY += _activePlan.TileSize;
            }

            if (_activePlan.TileCount > 1 &&
                _activeCompletedTiles < _activePlan.TileCount &&
                Stopwatch.GetElapsedTime(stepStart).TotalMilliseconds >= frameBudgetMs)
            {
                break;
            }
        }

        long syncStart = Stopwatch.GetTimestamp();

        // Ensure completed tiles are visible to subsequent vertex/fragment shader reads.
        _gl.MemoryBarrier(
            MemoryBarrierMask.ShaderImageAccessBarrierBit |
            MemoryBarrierMask.TextureFetchBarrierBit |
            MemoryBarrierMask.ShaderStorageBarrierBit);

        long stepEnd = Stopwatch.GetTimestamp();

        _accumulatedDispatchMs += Stopwatch.GetElapsedTime(stepStart, syncStart).TotalMilliseconds;
        _accumulatedSyncMs += Stopwatch.GetElapsedTime(syncStart, stepEnd).TotalMilliseconds;

        bool isComplete = _activeCompletedTiles >= _activePlan.TileCount;
        float progress = isComplete ? 1f : (float)_activeCompletedTiles / _activePlan.TileCount;
        ComputeProgress = progress;

        if (isComplete)
        {
            HasPendingCompute = false;
            IsComputing = false;
        }

        return new HeightFieldFrame(
            null,
            Width,
            Height,
            PrecisionStatus,
            _accumulatedDispatchMs,
            _accumulatedSyncMs,
            0.0,
            GC.GetTotalAllocatedBytes(false) - _activeAllocatedBefore)
        {
            TextureHandle = _activeTargetTexture,
            BoundsBufferHandle = _ssboMinMax,
            IsComplete = isComplete,
            Progress = progress
        };
    }

    /// <summary>
    /// Computes the entire current fractal synchronously (used on initial load).
    /// </summary>
    public HeightFieldFrame Compute(uint targetTextureHandle)
    {
        BeginCompute(targetTextureHandle);
        HeightFieldFrame frame;
        do
        {
            frame = StepCompute(double.MaxValue);
        }
        while (!frame.IsComplete);

        return frame;
    }

    public void Resize(int width, int height)
    {
        Width = width;
        Height = height;
        HasPendingCompute = false;
        IsComputing = false;
        ComputeProgress = 1f;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        foreach (ComputeProgramBinding binding in _programs.Values)
            _gl.DeleteProgram(binding.Handle);

        _programs.Clear();
        _gl.DeleteBuffer(_ssboMinMax);
    }
}
