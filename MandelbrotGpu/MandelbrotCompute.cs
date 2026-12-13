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
/// GPU-accelerated fractal set computation using OpenGL Compute Shaders.
/// </summary>
public sealed class MandelbrotCompute : IDisposable
{
    private const int WorkgroupSize = 16;
    private const int MinTileSize = 32;
    private const long MaxSingleDispatchWorkUnits = 4_000_000_000L;

    public PrecisionMode CurrentPrecisionMode { get; set; } = PrecisionMode.Auto;
    public bool IsComputing { get; private set; }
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
    private readonly uint _computeProgramF32;
    private readonly uint _computeProgramF64;
    private readonly uint _ssboMinMax;
    private bool _disposed;

    // Uniform locations for F32 shader
    private readonly int _uWidthF32;
    private readonly int _uHeightF32;
    private readonly int _uTileOffsetF32;
    private readonly int _uTileMaxF32;
    private readonly int _uXMinF32;
    private readonly int _uYMinF32;
    private readonly int _uXMaxF32;
    private readonly int _uYMaxF32;
    private readonly int _uMaxIterationsF32;
    private readonly int _uFractalTypeF32;
    private readonly int _uJuliaCF32;

    // Uniform locations for F64 shader
    private readonly int _uWidthF64;
    private readonly int _uHeightF64;
    private readonly int _uTileOffsetF64;
    private readonly int _uTileMaxF64;
    private readonly int _uXMinF64;
    private readonly int _uYMinF64;
    private readonly int _uXMaxF64;
    private readonly int _uYMaxF64;
    private readonly int _uMaxIterationsF64;
    private readonly int _uFractalTypeF64;
    private readonly int _uJuliaCF64;

    public MandelbrotCompute(GL gl, int width, int height)
    {
        _gl = gl;
        Width = width;
        Height = height;

        _computeProgramF32 = CreateComputeProgram(Shaders.MandelbrotComputeShaderF32);
        _computeProgramF64 = CreateComputeProgram(Shaders.MandelbrotComputeShaderF64);

        // Fetch variable locations for FP32
        _uWidthF32 = _gl.GetUniformLocation(_computeProgramF32, "uWidth");
        _uHeightF32 = _gl.GetUniformLocation(_computeProgramF32, "uHeight");
        _uTileOffsetF32 = _gl.GetUniformLocation(_computeProgramF32, "uTileOffset");
        _uTileMaxF32 = _gl.GetUniformLocation(_computeProgramF32, "uTileMax");
        _uXMinF32 = _gl.GetUniformLocation(_computeProgramF32, "uXMin");
        _uYMinF32 = _gl.GetUniformLocation(_computeProgramF32, "uYMin");
        _uXMaxF32 = _gl.GetUniformLocation(_computeProgramF32, "uXMax");
        _uYMaxF32 = _gl.GetUniformLocation(_computeProgramF32, "uYMax");
        _uMaxIterationsF32 = _gl.GetUniformLocation(_computeProgramF32, "uMaxIterations");
        _uFractalTypeF32 = _gl.GetUniformLocation(_computeProgramF32, "uFractalType");
        _uJuliaCF32 = _gl.GetUniformLocation(_computeProgramF32, "uJuliaC");

        // Fetch variable locations for FP64
        _uWidthF64 = _gl.GetUniformLocation(_computeProgramF64, "uWidth");
        _uHeightF64 = _gl.GetUniformLocation(_computeProgramF64, "uHeight");
        _uTileOffsetF64 = _gl.GetUniformLocation(_computeProgramF64, "uTileOffset");
        _uTileMaxF64 = _gl.GetUniformLocation(_computeProgramF64, "uTileMax");
        _uXMinF64 = _gl.GetUniformLocation(_computeProgramF64, "uXMin");
        _uYMinF64 = _gl.GetUniformLocation(_computeProgramF64, "uYMin");
        _uXMaxF64 = _gl.GetUniformLocation(_computeProgramF64, "uXMax");
        _uYMaxF64 = _gl.GetUniformLocation(_computeProgramF64, "uYMax");
        _uMaxIterationsF64 = _gl.GetUniformLocation(_computeProgramF64, "uMaxIterations");
        _uFractalTypeF64 = _gl.GetUniformLocation(_computeProgramF64, "uFractalType");
        _uJuliaCF64 = _gl.GetUniformLocation(_computeProgramF64, "uJuliaC");

        // Create SSBO for min/max tracking (2 uints)
        _ssboMinMax = _gl.GenBuffer();
        _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, _ssboMinMax);
        // Allocate 8 bytes (2x uint)
        unsafe { _gl.BufferData(BufferTargetARB.ShaderStorageBuffer, 2 * sizeof(uint), null, BufferUsageARB.DynamicCopy); }
        _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, 0);

        Console.WriteLine("Fractal compute initialized with OpenGL Compute Shaders.");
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
    public DispatchPlan PlanDispatch()
    {
        bool useF32 = CurrentPrecisionMode switch
        {
            PrecisionMode.ForceFP32 => true,
            PrecisionMode.ForceFP64 => false,
            _ => Zoom < FloatPrecisionZoomLimit
        };

        long precisionWeight = useF32 ? 1L : 64L;
        int iterations = Math.Max(MaxIterations, 1);
        long workUnits = (long)Width * Height * iterations * precisionWeight;
        int maxDimension = Math.Max(Width, Height);

        if (workUnits <= MaxSingleDispatchWorkUnits)
            return new DispatchPlan(useF32, maxDimension, 1);

        double pixelsPerTile = (double)MaxSingleDispatchWorkUnits / ((double)iterations * precisionWeight);
        int rawTileSize = (int)Math.Floor(Math.Sqrt(Math.Max(1.0, pixelsPerTile)));
        int alignedTileSize = (rawTileSize / WorkgroupSize) * WorkgroupSize;
        int tileSize = Math.Clamp(alignedTileSize, MinTileSize, maxDimension);

        int tilesX = (Width + tileSize - 1) / tileSize;
        int tilesY = (Height + tileSize - 1) / tileSize;
        return new DispatchPlan(useF32, tileSize, tilesX * tilesY);
    }

    /// <summary>
    /// Computes the current fractal set into the given texture using the fastest
    /// compute shader (FP32 or FP64) based on the current zoom level.
    /// </summary>
    public HeightFieldFrame Compute(uint targetTextureHandle)
    {
        IsComputing = true;
        try
        {
            long allocatedBefore = GC.GetTotalAllocatedBytes(false);

            double aspectRatio = (double)Width / Height;
            double rangeY = 2.0 / Zoom;
            double rangeX = rangeY * aspectRatio;

            double xMin = CenterX - rangeX;
            double xMax = CenterX + rangeX;
            double yMin = CenterY - rangeY;
            double yMax = CenterY + rangeY;

            DispatchPlan plan = PlanDispatch();
            LastTileSize = plan.TileSize;
            LastTileCount = plan.TileCount;
            LastDispatchUsedF64 = !plan.UseF32;

            long dispatchStart = Stopwatch.GetTimestamp();

            // Clear the MinMax SSBO [0xFFFFFFFF, 0] so atomic limits can work correctly.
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

            // Bind the texture as an image so the compute shader can write to it
            _gl.BindImageTexture(0, targetTextureHandle, 0, false, 0, GLEnum.WriteOnly, GLEnum.R32f);

            int uTileOffset;
            int uTileMax;
            if (plan.UseF32)
            {
                _gl.UseProgram(_computeProgramF32);
                _gl.Uniform1(_uWidthF32, Width);
                _gl.Uniform1(_uHeightF32, Height);
                _gl.Uniform1(_uXMinF32, (float)xMin);
                _gl.Uniform1(_uYMinF32, (float)yMin);
                _gl.Uniform1(_uXMaxF32, (float)xMax);
                _gl.Uniform1(_uYMaxF32, (float)yMax);
                _gl.Uniform1(_uMaxIterationsF32, MaxIterations);
                _gl.Uniform1(_uFractalTypeF32, (int)FractalType);
                _gl.Uniform2(_uJuliaCF32, (float)JuliaConstantX, (float)JuliaConstantY);
                uTileOffset = _uTileOffsetF32;
                uTileMax = _uTileMaxF32;
            }
            else
            {
                _gl.UseProgram(_computeProgramF64);
                _gl.Uniform1(_uWidthF64, Width);
                _gl.Uniform1(_uHeightF64, Height);
                _gl.Uniform1(_uXMinF64, xMin);
                _gl.Uniform1(_uYMinF64, yMin);
                _gl.Uniform1(_uXMaxF64, xMax);
                _gl.Uniform1(_uYMaxF64, yMax);
                _gl.Uniform1(_uMaxIterationsF64, MaxIterations);
                _gl.Uniform1(_uFractalTypeF64, (int)FractalType);
                _gl.Uniform2(_uJuliaCF64, JuliaConstantX, JuliaConstantY);
                uTileOffset = _uTileOffsetF64;
                uTileMax = _uTileMaxF64;
            }

            for (int tileY = 0; tileY < Height; tileY += plan.TileSize)
            {
                int tileH = Math.Min(plan.TileSize, Height - tileY);
                for (int tileX = 0; tileX < Width; tileX += plan.TileSize)
                {
                    int tileW = Math.Min(plan.TileSize, Width - tileX);
                    _gl.Uniform2(uTileOffset, tileX, tileY);
                    _gl.Uniform2(uTileMax, tileX + tileW, tileY + tileH);

                    uint numGroupsX = (uint)((tileW + WorkgroupSize - 1) / WorkgroupSize);
                    uint numGroupsY = (uint)((tileH + WorkgroupSize - 1) / WorkgroupSize);

                    _gl.DispatchCompute(numGroupsX, numGroupsY, 1);
                    if (plan.TileCount > 1)
                        _gl.Finish();
                }
            }

            long synchronizeStart = Stopwatch.GetTimestamp();

            // Ensure the computation finishes and data is available for rendering
            _gl.MemoryBarrier(
                MemoryBarrierMask.ShaderImageAccessBarrierBit |
                MemoryBarrierMask.TextureFetchBarrierBit |
                MemoryBarrierMask.ShaderStorageBarrierBit);

            long end = Stopwatch.GetTimestamp();

            // Calculate duration of phases. Readback phase is now 0 as it's purely on-GPU
            double kernelDispatchMs = Stopwatch.GetElapsedTime(dispatchStart, synchronizeStart).TotalMilliseconds;
            double synchronizeMs = Stopwatch.GetElapsedTime(synchronizeStart, end).TotalMilliseconds;

            return new HeightFieldFrame(
                null, // No CPU data buffer anymore!
                Width,
                Height,
                PrecisionStatus,
                kernelDispatchMs,
                synchronizeMs,
                0.0, // readback is exactly 0.0 ms now!
                GC.GetTotalAllocatedBytes(false) - allocatedBefore)
            { TextureHandle = targetTextureHandle, BoundsBufferHandle = _ssboMinMax };
        }
        finally
        {
            IsComputing = false;
        }
    }

    public void Resize(int width, int height)
    {
        Width = width;
        Height = height;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _gl.DeleteProgram(_computeProgramF32);
        _gl.DeleteProgram(_computeProgramF64);
        _gl.DeleteBuffer(_ssboMinMax);
    }
}
