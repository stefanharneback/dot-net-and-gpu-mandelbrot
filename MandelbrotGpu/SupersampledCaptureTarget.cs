using System.Diagnostics;
using Silk.NET.OpenGL;

namespace MandelbrotGpu;

/// <summary>
/// Renders frames into a bounded supersampled HDR linear offscreen target and downsamples
/// in linear color space before gamma encoding and PNG export.
/// </summary>
internal sealed unsafe class SupersampledCaptureTarget : IDisposable
{
    public const int DefaultScale = 2;
    public const int MaxSupersampledDimension = 4096;
    public const long MaxSupersampledPixels = 16_777_216L;

    private readonly GL _gl;
    private readonly int _maxTextureSize;
    private readonly int _maxRenderbufferSize;
    private readonly uint _downsampleProgram;
    private readonly uint _fullscreenVao;

    private readonly int _sourceColorLocation;
    private readonly int _srcSizeLocation;
    private readonly int _dstSizeLocation;
    private readonly int _scaleLocation;
    private readonly int _exactBoxLocation;

    private uint _ssFbo;
    private uint _ssColorTex;
    private uint _ssDepthRbo;
    private uint _resolveFbo;
    private uint _resolveColorTex;

    private int _cachedOutW;
    private int _cachedOutH;
    private int _cachedSsW;
    private int _cachedSsH;
    private bool _disposed;

    public SupersampledCaptureTarget(GL gl)
    {
        _gl = gl;
        _gl.GetInteger(GetPName.MaxTextureSize, out _maxTextureSize);
        _gl.GetInteger(GetPName.MaxRenderbufferSize, out _maxRenderbufferSize);

        _downsampleProgram = CreateProgram(Shaders.DownsampleVertexShader, Shaders.DownsampleFragmentShader);
        _sourceColorLocation = _gl.GetUniformLocation(_downsampleProgram, "uSourceColor");
        _srcSizeLocation = _gl.GetUniformLocation(_downsampleProgram, "uSrcSize");
        _dstSizeLocation = _gl.GetUniformLocation(_downsampleProgram, "uDstSize");
        _scaleLocation = _gl.GetUniformLocation(_downsampleProgram, "uScale");
        _exactBoxLocation = _gl.GetUniformLocation(_downsampleProgram, "uExactBox");

        _fullscreenVao = _gl.GenVertexArray();
    }

    public int LastSuperWidth { get; private set; }

    public int LastSuperHeight { get; private set; }

    public long LastAllocatedGpuBytes { get; private set; }

    public double LastCaptureMs { get; private set; }

    public int AllocationGeneration { get; private set; }

    internal static (int SuperWidth, int SuperHeight, int ScaleX, int ScaleY, bool ExactBox) CalculateSupersampledDimensions(
        int outputWidth,
        int outputHeight,
        int maxTextureSize,
        int maxRenderbufferSize,
        int requestedScale = DefaultScale,
        long maxSupersampledPixels = MaxSupersampledPixels)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(outputWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(outputHeight);

        int maxDim = Math.Min(Math.Min(Math.Max(maxTextureSize, 1), Math.Max(maxRenderbufferSize, 1)), MaxSupersampledDimension);
        int scale = Math.Clamp(requestedScale, 1, 4);

        long idealW = (long)outputWidth * scale;
        long idealH = (long)outputHeight * scale;
        if (idealW <= maxDim && idealH <= maxDim && idealW * idealH <= maxSupersampledPixels)
            return ((int)idealW, (int)idealH, scale, scale, true);

        double dimScaleX = (double)maxDim / outputWidth;
        double dimScaleY = (double)maxDim / outputHeight;
        double pixelScale = Math.Sqrt((double)maxSupersampledPixels / ((double)outputWidth * outputHeight));
        double clampedScale = Math.Min(Math.Min(dimScaleX, dimScaleY), pixelScale);
        if (clampedScale < 1.0)
            clampedScale = Math.Max(clampedScale, 0.25);

        int ssW = Math.Clamp((int)Math.Round(outputWidth * clampedScale), 1, maxDim);
        int ssH = Math.Clamp((int)Math.Round(outputHeight * clampedScale), 1, maxDim);
        return (ssW, ssH, 0, 0, false);
    }

    public bool Capture(
        int outputWidth,
        int outputHeight,
        Action<float> renderLinearScene,
        bool restoreMultisample,
        out byte[] bgraPixels,
        out string? error)
    {
        bgraPixels = Array.Empty<byte>();
        error = null;

        if (_disposed || outputWidth <= 0 || outputHeight <= 0)
        {
            error = "Invalid capture target dimensions.";
            return false;
        }

        long captureStart = Stopwatch.GetTimestamp();
        (int ssW, int ssH, int scaleX, int scaleY, bool exactBox) = CalculateSupersampledDimensions(
            outputWidth,
            outputHeight,
            _maxTextureSize,
            _maxRenderbufferSize);

        if (!EnsureTargets(outputWidth, outputHeight, ssW, ssH, out error))
            return false;

        try
        {
            while (_gl.GetError() != GLEnum.NoError) { }

            // 1. Render scene into non-MSAA linear Rgba16f supersampled FBO
            _gl.Disable(EnableCap.Multisample);
            _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _ssFbo);
            _gl.Viewport(0, 0, (uint)ssW, (uint)ssH);
            _gl.ClearColor(MathF.Pow(0.02f, 2.2f), MathF.Pow(0.02f, 2.2f), MathF.Pow(0.05f, 2.2f), 1.0f);
            _gl.Enable(EnableCap.DepthTest);
            _gl.Enable(EnableCap.Blend);

            float aspect = (float)outputWidth / outputHeight;
            renderLinearScene(aspect);

            // 2. Downsample in linear color space and encode gamma once into Rgba8 resolve FBO
            _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _resolveFbo);
            _gl.Viewport(0, 0, (uint)outputWidth, (uint)outputHeight);
            _gl.Disable(EnableCap.DepthTest);
            _gl.Disable(EnableCap.Blend);

            _gl.UseProgram(_downsampleProgram);
            _gl.ActiveTexture(TextureUnit.Texture0);
            _gl.BindTexture(TextureTarget.Texture2D, _ssColorTex);
            if (_sourceColorLocation >= 0)
                _gl.Uniform1(_sourceColorLocation, 0);
            if (_srcSizeLocation >= 0)
                _gl.Uniform2(_srcSizeLocation, ssW, ssH);
            if (_dstSizeLocation >= 0)
                _gl.Uniform2(_dstSizeLocation, outputWidth, outputHeight);
            if (_scaleLocation >= 0)
                _gl.Uniform2(_scaleLocation, scaleX, scaleY);
            if (_exactBoxLocation >= 0)
                _gl.Uniform1(_exactBoxLocation, exactBox ? 1 : 0);

            _gl.BindVertexArray(_fullscreenVao);
            _gl.DrawArrays(PrimitiveType.Triangles, 0, 3);
            _gl.BindVertexArray(0);

            byte[] pixels = new byte[outputWidth * outputHeight * 4];
            _gl.PixelStore(PixelStoreParameter.PackAlignment, 1);
            _gl.ReadBuffer(ReadBufferMode.ColorAttachment0);
            fixed (byte* ptr = pixels)
            {
                _gl.ReadPixels(0, 0, (uint)outputWidth, (uint)outputHeight, PixelFormat.Bgra, PixelType.UnsignedByte, ptr);
            }

            GLEnum glErr = _gl.GetError();
            if (glErr != GLEnum.NoError)
            {
                error = $"Supersampled capture GL error: {glErr}";
                return false;
            }

            LastSuperWidth = ssW;
            LastSuperHeight = ssH;
            LastCaptureMs = Stopwatch.GetElapsedTime(captureStart).TotalMilliseconds;
            bgraPixels = pixels;
            return true;
        }
        finally
        {
            _gl.BindVertexArray(0);
            _gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
            _gl.ReadBuffer(ReadBufferMode.Back);
            _gl.Viewport(0, 0, (uint)outputWidth, (uint)outputHeight);
            _gl.ClearColor(0.02f, 0.02f, 0.05f, 1.0f);
            _gl.Enable(EnableCap.DepthTest);
            _gl.Enable(EnableCap.Blend);
            if (restoreMultisample)
                _gl.Enable(EnableCap.Multisample);
        }
    }

    private bool EnsureTargets(int outW, int outH, int ssW, int ssH, out string? error)
    {
        if (_ssFbo != 0 &&
            _resolveFbo != 0 &&
            _cachedOutW == outW &&
            _cachedOutH == outH &&
            _cachedSsW == ssW &&
            _cachedSsH == ssH)
        {
            error = null;
            return true;
        }

        DeleteTargets();

        _ssColorTex = _gl.GenTexture();
        _gl.ActiveTexture(TextureUnit.Texture0);
        _gl.BindTexture(TextureTarget.Texture2D, _ssColorTex);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)GLEnum.Linear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)GLEnum.Linear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)GLEnum.ClampToEdge);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)GLEnum.ClampToEdge);
        _gl.TexImage2D(TextureTarget.Texture2D, 0, (int)InternalFormat.Rgba16f, (uint)ssW, (uint)ssH, 0, PixelFormat.Rgba, PixelType.HalfFloat, null);

        _ssDepthRbo = _gl.GenRenderbuffer();
        _gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _ssDepthRbo);
        _gl.RenderbufferStorage(RenderbufferTarget.Renderbuffer, InternalFormat.DepthComponent24, (uint)ssW, (uint)ssH);
        _gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, 0);

        _ssFbo = _gl.GenFramebuffer();
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _ssFbo);
        _gl.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, _ssColorTex, 0);
        _gl.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, RenderbufferTarget.Renderbuffer, _ssDepthRbo);
        GLEnum ssStatus = _gl.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
        if (ssStatus != GLEnum.FramebufferComplete)
        {
            _gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
            DeleteTargets();
            error = $"Supersampled framebuffer incomplete: {ssStatus}";
            return false;
        }

        _resolveColorTex = _gl.GenTexture();
        _gl.BindTexture(TextureTarget.Texture2D, _resolveColorTex);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)GLEnum.Linear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)GLEnum.Linear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)GLEnum.ClampToEdge);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)GLEnum.ClampToEdge);
        _gl.TexImage2D(TextureTarget.Texture2D, 0, (int)InternalFormat.Rgba8, (uint)outW, (uint)outH, 0, PixelFormat.Rgba, PixelType.UnsignedByte, null);

        _resolveFbo = _gl.GenFramebuffer();
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _resolveFbo);
        _gl.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, _resolveColorTex, 0);
        GLEnum resolveStatus = _gl.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        _gl.BindTexture(TextureTarget.Texture2D, 0);

        if (resolveStatus != GLEnum.FramebufferComplete)
        {
            DeleteTargets();
            error = $"Resolve framebuffer incomplete: {resolveStatus}";
            return false;
        }

        _cachedOutW = outW;
        _cachedOutH = outH;
        _cachedSsW = ssW;
        _cachedSsH = ssH;
        LastSuperWidth = ssW;
        LastSuperHeight = ssH;
        LastAllocatedGpuBytes = ((long)ssW * ssH * 12L) + ((long)outW * outH * 4L);
        AllocationGeneration++;
        error = null;
        return true;
    }

    private void DeleteTargets()
    {
        if (_ssFbo != 0) _gl.DeleteFramebuffer(_ssFbo);
        if (_ssColorTex != 0) _gl.DeleteTexture(_ssColorTex);
        if (_ssDepthRbo != 0) _gl.DeleteRenderbuffer(_ssDepthRbo);
        if (_resolveFbo != 0) _gl.DeleteFramebuffer(_resolveFbo);
        if (_resolveColorTex != 0) _gl.DeleteTexture(_resolveColorTex);

        _ssFbo = 0;
        _ssColorTex = 0;
        _ssDepthRbo = 0;
        _resolveFbo = 0;
        _resolveColorTex = 0;
        _cachedOutW = 0;
        _cachedOutH = 0;
        _cachedSsW = 0;
        _cachedSsH = 0;
    }

    private uint CreateProgram(string vertexSource, string fragmentSource)
    {
        uint Compile(ShaderType type, string src)
        {
            uint shader = _gl.CreateShader(type);
            _gl.ShaderSource(shader, src);
            _gl.CompileShader(shader);
            _gl.GetShader(shader, ShaderParameterName.CompileStatus, out int ok);
            if (ok == 0)
                throw new Exception($"{type} compilation failed: {_gl.GetShaderInfoLog(shader)}");
            return shader;
        }

        uint vs = Compile(ShaderType.VertexShader, vertexSource);
        uint fs = Compile(ShaderType.FragmentShader, fragmentSource);
        uint program = _gl.CreateProgram();
        _gl.AttachShader(program, vs);
        _gl.AttachShader(program, fs);
        _gl.LinkProgram(program);
        _gl.GetProgram(program, ProgramPropertyARB.LinkStatus, out int linked);
        if (linked == 0)
            throw new Exception($"Program link failed: {_gl.GetProgramInfoLog(program)}");
        _gl.DeleteShader(vs);
        _gl.DeleteShader(fs);
        return program;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        DeleteTargets();
        if (_fullscreenVao != 0)
            _gl.DeleteVertexArray(_fullscreenVao);
        if (_downsampleProgram != 0)
            _gl.DeleteProgram(_downsampleProgram);
    }
}
