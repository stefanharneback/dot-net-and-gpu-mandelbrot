using System.Numerics;
using Silk.NET.OpenGL;

namespace MandelbrotGpu;

/// <summary>
/// Progressive subpixel accumulation buffer (2D/3D) that averages up to <see cref="MaxSamples"/>
/// Halton-jittered linear frames when the camera and compute state are idle.
/// </summary>
internal sealed unsafe class ProgressiveAccumulationTarget : IDisposable
{
    public const int MaxSamples = 16;
    public const int MaxTargetDimension = 4096;
    public const long MaxTargetPixels = 16_777_216L;

    // 16 Halton(2, 3) subpixel offsets centered around 0; sample 0 is exact center.
    private static readonly (float X, float Y)[] HaltonJitter = BuildHaltonTable();

    private readonly GL _gl;
    private readonly int _maxTextureSize;
    private readonly int _maxRenderbufferSize;
    private readonly uint _addProgram;
    private readonly uint _resolveProgram;
    private readonly int _sampleColorLocation;
    private readonly int _accumColorLocation;
    private readonly int _sampleCountLocation;
    private readonly uint _fullscreenVao;

    private uint _sampleFbo;
    private uint _sampleColorTex;
    private uint _sampleDepthRbo;
    private uint _accumFbo;
    private uint _accumColorTex;
    private int _width;
    private int _height;
    private bool _disposed;

    public ProgressiveAccumulationTarget(GL gl)
    {
        _gl = gl;
        _gl.GetInteger(GetPName.MaxTextureSize, out _maxTextureSize);
        _gl.GetInteger(GetPName.MaxRenderbufferSize, out _maxRenderbufferSize);

        _addProgram = CreateProgram(Shaders.DownsampleVertexShader, Shaders.AccumulateAddFragmentShader);
        _resolveProgram = CreateProgram(Shaders.DownsampleVertexShader, Shaders.AccumulateResolveFragmentShader);
        _sampleColorLocation = _gl.GetUniformLocation(_addProgram, "uSampleColor");
        _accumColorLocation = _gl.GetUniformLocation(_resolveProgram, "uAccumColor");
        _sampleCountLocation = _gl.GetUniformLocation(_resolveProgram, "uSampleCount");
        _fullscreenVao = _gl.GenVertexArray();
    }

    public int SampleCount { get; private set; }

    public bool IsConverged => SampleCount >= MaxSamples;

    internal static (float X, float Y) GetSubpixelJitter(int sampleIndex)
    {
        if (sampleIndex <= 0)
            return (0f, 0f);

        int idx = ((sampleIndex % MaxSamples) + MaxSamples) % MaxSamples;
        return HaltonJitter[idx];
    }

    internal static Matrix4x4 ApplySubpixelJitter(Matrix4x4 projection, int sampleIndex, int fbWidth, int fbHeight)
    {
        if (sampleIndex <= 0)
            return projection;

        (float jx, float jy) = GetSubpixelJitter(sampleIndex);
        float jitterNdcX = (jx * 2f) / Math.Max(fbWidth, 1);
        float jitterNdcY = (jy * 2f) / Math.Max(fbHeight, 1);

        projection.M31 += jitterNdcX * projection.M34;
        projection.M32 += jitterNdcY * projection.M34;
        projection.M41 += jitterNdcX * projection.M44;
        projection.M42 += jitterNdcY * projection.M44;
        return projection;
    }

    public void Reset()
    {
        SampleCount = 0;
    }

    public bool RenderAndPresent(
        int fbWidth,
        int fbHeight,
        bool restoreMultisample,
        Action<float, int> renderLinearSceneForSample)
    {
        if (_disposed || fbWidth <= 0 || fbHeight <= 0)
            return false;

        int maxAllowedDim = Math.Min(Math.Min(Math.Max(_maxTextureSize, 1), Math.Max(_maxRenderbufferSize, 1)), MaxTargetDimension);
        if (fbWidth > maxAllowedDim || fbHeight > maxAllowedDim || (long)fbWidth * fbHeight > MaxTargetPixels)
            return false;

        if (!EnsureTargets(fbWidth, fbHeight))
            return false;

        try
        {
            float aspect = (float)fbWidth / fbHeight;

            if (SampleCount < MaxSamples)
            {
                if (SampleCount == 0)
                {
                    _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _accumFbo);
                    _gl.Viewport(0, 0, (uint)fbWidth, (uint)fbHeight);
                    _gl.ClearColor(0f, 0f, 0f, 0f);
                    _gl.Clear(ClearBufferMask.ColorBufferBit);
                }

                // Render next jittered linear HDR sample
                _gl.Disable(EnableCap.Multisample);
                _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _sampleFbo);
                _gl.Viewport(0, 0, (uint)fbWidth, (uint)fbHeight);
                _gl.ClearColor(MathF.Pow(0.02f, 2.2f), MathF.Pow(0.02f, 2.2f), MathF.Pow(0.05f, 2.2f), 1.0f);
                _gl.Enable(EnableCap.DepthTest);
                _gl.DepthMask(true);
                _gl.Enable(EnableCap.Blend);
                _gl.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
                _gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);

                renderLinearSceneForSample(aspect, SampleCount);

                // Additively accumulate linear HDR sample into accumulation buffer
                _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _accumFbo);
                _gl.Viewport(0, 0, (uint)fbWidth, (uint)fbHeight);
                _gl.Disable(EnableCap.DepthTest);
                _gl.Enable(EnableCap.Blend);
                _gl.BlendFunc(BlendingFactor.One, BlendingFactor.One);

                _gl.UseProgram(_addProgram);
                _gl.ActiveTexture(TextureUnit.Texture0);
                _gl.BindTexture(TextureTarget.Texture2D, _sampleColorTex);
                if (_sampleColorLocation >= 0)
                    _gl.Uniform1(_sampleColorLocation, 0);

                _gl.BindVertexArray(_fullscreenVao);
                _gl.DrawArrays(PrimitiveType.Triangles, 0, 3);
                _gl.BindVertexArray(0);

                SampleCount++;
            }

            // Resolve accumulated linear average to default backbuffer with single gamma encoding
            _gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
            _gl.Viewport(0, 0, (uint)fbWidth, (uint)fbHeight);
            _gl.Disable(EnableCap.DepthTest);
            _gl.Disable(EnableCap.Blend);

            _gl.UseProgram(_resolveProgram);
            _gl.ActiveTexture(TextureUnit.Texture0);
            _gl.BindTexture(TextureTarget.Texture2D, _accumColorTex);
            if (_accumColorLocation >= 0)
                _gl.Uniform1(_accumColorLocation, 0);
            if (_sampleCountLocation >= 0)
                _gl.Uniform1(_sampleCountLocation, Math.Max(SampleCount, 1));

            _gl.BindVertexArray(_fullscreenVao);
            _gl.DrawArrays(PrimitiveType.Triangles, 0, 3);
            _gl.BindVertexArray(0);
            return true;
        }
        finally
        {
            _gl.BindVertexArray(0);
            _gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
            _gl.Viewport(0, 0, (uint)fbWidth, (uint)fbHeight);
            _gl.ClearColor(0.02f, 0.02f, 0.05f, 1.0f);
            _gl.DepthMask(true);
            _gl.Enable(EnableCap.DepthTest);
            _gl.Enable(EnableCap.Blend);
            _gl.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
            if (restoreMultisample)
                _gl.Enable(EnableCap.Multisample);
        }
    }

    private bool EnsureTargets(int width, int height)
    {
        if (_sampleFbo != 0 && _accumFbo != 0 && _width == width && _height == height)
            return true;

        DeleteTargets();
        SampleCount = 0;

        _sampleColorTex = _gl.GenTexture();
        _gl.ActiveTexture(TextureUnit.Texture0);
        _gl.BindTexture(TextureTarget.Texture2D, _sampleColorTex);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)GLEnum.Linear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)GLEnum.Linear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)GLEnum.ClampToEdge);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)GLEnum.ClampToEdge);
        _gl.TexImage2D(TextureTarget.Texture2D, 0, (int)InternalFormat.Rgba16f, (uint)width, (uint)height, 0, PixelFormat.Rgba, PixelType.HalfFloat, null);

        _sampleDepthRbo = _gl.GenRenderbuffer();
        _gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _sampleDepthRbo);
        _gl.RenderbufferStorage(RenderbufferTarget.Renderbuffer, InternalFormat.DepthComponent24, (uint)width, (uint)height);
        _gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, 0);

        _sampleFbo = _gl.GenFramebuffer();
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _sampleFbo);
        _gl.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, _sampleColorTex, 0);
        _gl.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, RenderbufferTarget.Renderbuffer, _sampleDepthRbo);
        if (_gl.CheckFramebufferStatus(FramebufferTarget.Framebuffer) != GLEnum.FramebufferComplete)
        {
            _gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
            DeleteTargets();
            return false;
        }

        _accumColorTex = _gl.GenTexture();
        _gl.BindTexture(TextureTarget.Texture2D, _accumColorTex);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)GLEnum.Linear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)GLEnum.Linear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)GLEnum.ClampToEdge);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)GLEnum.ClampToEdge);
        _gl.TexImage2D(TextureTarget.Texture2D, 0, (int)InternalFormat.Rgba16f, (uint)width, (uint)height, 0, PixelFormat.Rgba, PixelType.HalfFloat, null);

        _accumFbo = _gl.GenFramebuffer();
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _accumFbo);
        _gl.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, _accumColorTex, 0);
        GLEnum accumStatus = _gl.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        _gl.BindTexture(TextureTarget.Texture2D, 0);

        if (accumStatus != GLEnum.FramebufferComplete)
        {
            DeleteTargets();
            return false;
        }

        _width = width;
        _height = height;
        return true;
    }

    private void DeleteTargets()
    {
        if (_sampleFbo != 0) _gl.DeleteFramebuffer(_sampleFbo);
        if (_accumFbo != 0) _gl.DeleteFramebuffer(_accumFbo);
        if (_sampleColorTex != 0) _gl.DeleteTexture(_sampleColorTex);
        if (_accumColorTex != 0) _gl.DeleteTexture(_accumColorTex);
        if (_sampleDepthRbo != 0) _gl.DeleteRenderbuffer(_sampleDepthRbo);

        _sampleFbo = 0;
        _accumFbo = 0;
        _sampleColorTex = 0;
        _accumColorTex = 0;
        _sampleDepthRbo = 0;
        _width = 0;
        _height = 0;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        DeleteTargets();
        if (_fullscreenVao != 0) _gl.DeleteVertexArray(_fullscreenVao);
        if (_addProgram != 0) _gl.DeleteProgram(_addProgram);
        if (_resolveProgram != 0) _gl.DeleteProgram(_resolveProgram);
    }

    private static (float X, float Y)[] BuildHaltonTable()
    {
        static float Halton(int index, int radix)
        {
            float f = 1f;
            float r = 0f;
            int i = index;
            while (i > 0)
            {
                f /= radix;
                r += f * (i % radix);
                i /= radix;
            }
            return r;
        }

        var table = new (float X, float Y)[MaxSamples];
        table[0] = (0f, 0f);
        for (int i = 1; i < MaxSamples; i++)
            table[i] = (Halton(i, 2) - 0.5f, Halton(i, 3) - 0.5f);
        return table;
    }

    private uint CreateProgram(string vertexSource, string fragmentSource)
    {
        uint vs = CompileShader(ShaderType.VertexShader, vertexSource);
        uint fs = CompileShader(ShaderType.FragmentShader, fragmentSource);
        uint program = _gl.CreateProgram();
        _gl.AttachShader(program, vs);
        _gl.AttachShader(program, fs);
        _gl.LinkProgram(program);
        _gl.GetProgram(program, ProgramPropertyARB.LinkStatus, out int status);
        if (status == 0)
        {
            string info = _gl.GetProgramInfoLog(program);
            throw new Exception($"Accumulation shader link failed: {info}");
        }
        _gl.DeleteShader(vs);
        _gl.DeleteShader(fs);
        return program;
    }

    private uint CompileShader(ShaderType type, string source)
    {
        uint shader = _gl.CreateShader(type);
        _gl.ShaderSource(shader, source);
        _gl.CompileShader(shader);
        _gl.GetShader(shader, ShaderParameterName.CompileStatus, out int status);
        if (status == 0)
        {
            string info = _gl.GetShaderInfoLog(shader);
            throw new Exception($"Accumulation {type} compilation failed: {info}");
        }
        return shader;
    }
}
