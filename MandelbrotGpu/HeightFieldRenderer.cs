using System.Diagnostics;
using System.Numerics;
using Silk.NET.OpenGL;

namespace MandelbrotGpu;

public sealed unsafe class HeightFieldRenderer : IDisposable
{
    private readonly record struct MeshBuffers(
        uint Vao,
        uint Vbo,
        uint Ebo,
        int IndexCount,
        Vector2 GridStep);

    private readonly GL _gl;
    private readonly uint _shaderProgram;

    private readonly int _modelLocation;
    private readonly int _viewLocation;
    private readonly int _projectionLocation;
    private readonly int _lightDirLocation;
    private readonly int _viewPosLocation;
    private readonly int _heightScaleLocation;
    private readonly int _texelSizeLocation;
    private readonly int _gridStepLocation;
    private readonly int _paletteCyclesLocation;
    private readonly int _shadingModeLocation;

    private readonly Dictionary<int, MeshBuffers> _meshCache = new();
    private readonly uint _heightTexture;
    private readonly uint _paletteTexture;

    private MeshBuffers _activeMesh;
    private int _heightTextureWidth;
    private int _heightTextureHeight;
    private bool _disposed;

    public HeightFieldRenderer(GL gl, uint shaderProgram)
    {
        _gl = gl;
        _shaderProgram = shaderProgram;

        _modelLocation = _gl.GetUniformLocation(_shaderProgram, "uModel");
        _viewLocation = _gl.GetUniformLocation(_shaderProgram, "uView");
        _projectionLocation = _gl.GetUniformLocation(_shaderProgram, "uProjection");
        _lightDirLocation = _gl.GetUniformLocation(_shaderProgram, "uLightDir");
        _viewPosLocation = _gl.GetUniformLocation(_shaderProgram, "uViewPos");
        _heightScaleLocation = _gl.GetUniformLocation(_shaderProgram, "uHeightScale");
        _texelSizeLocation = _gl.GetUniformLocation(_shaderProgram, "uTexelSize");
        _gridStepLocation = _gl.GetUniformLocation(_shaderProgram, "uGridStep");
        _paletteCyclesLocation = _gl.GetUniformLocation(_shaderProgram, "uPaletteCycles");
        _shadingModeLocation = _gl.GetUniformLocation(_shaderProgram, "uShadingMode");

        _heightTexture = _gl.GenTexture();
        _paletteTexture = _gl.GenTexture();

        ConfigureHeightTexture();
        ConfigurePaletteTexture();

        _gl.UseProgram(_shaderProgram);
        int heightFieldLocation = _gl.GetUniformLocation(_shaderProgram, "uHeightField");
        int paletteLocation = _gl.GetUniformLocation(_shaderProgram, "uPalette");
        if (heightFieldLocation >= 0)
            _gl.Uniform1(heightFieldLocation, 0);
        if (paletteLocation >= 0)
            _gl.Uniform1(paletteLocation, 1);
    }

    public uint HeightTexture => _heightTexture;

    public int RenderMeshResolution { get; private set; }

    public double LastGridBuildMs { get; private set; }

    public void SetRenderMeshResolution(int resolution)
    {
        if (resolution == RenderMeshResolution)
        {
            LastGridBuildMs = 0;
            return;
        }

        if (_meshCache.TryGetValue(resolution, out MeshBuffers cached))
        {
            _activeMesh = cached;
            RenderMeshResolution = resolution;
            LastGridBuildMs = 0;
            return;
        }

        long buildStart = Stopwatch.GetTimestamp();
        TerrainGridMesh mesh = TerrainGridCache.Build(resolution);
        LastGridBuildMs = Stopwatch.GetElapsedTime(buildStart).TotalMilliseconds;

        uint vao = _gl.GenVertexArray();
        uint vbo = _gl.GenBuffer();
        uint ebo = _gl.GenBuffer();

        _gl.BindVertexArray(vao);

        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, vbo);
        fixed (float* vertices = mesh.Vertices)
        {
            _gl.BufferData(
                BufferTargetARB.ArrayBuffer,
                (nuint)(mesh.Vertices.Length * sizeof(float)),
                vertices,
                BufferUsageARB.StaticDraw);
        }

        _gl.BindBuffer(BufferTargetARB.ElementArrayBuffer, ebo);
        fixed (uint* indices = mesh.Indices)
        {
            _gl.BufferData(
                BufferTargetARB.ElementArrayBuffer,
                (nuint)(mesh.Indices.Length * sizeof(uint)),
                indices,
                BufferUsageARB.StaticDraw);
        }

        int stride = TerrainGridCache.FloatsPerVertex * sizeof(float);
        _gl.EnableVertexAttribArray(0);
        _gl.VertexAttribPointer(0, 2, VertexAttribPointerType.Float, false, (uint)stride, (void*)0);
        _gl.EnableVertexAttribArray(1);
        _gl.VertexAttribPointer(1, 2, VertexAttribPointerType.Float, false, (uint)stride, (void*)(2 * sizeof(float)));

        _gl.BindVertexArray(0);

        var buffers = new MeshBuffers(vao, vbo, ebo, mesh.Indices.Length, mesh.GridStep);
        _meshCache[resolution] = buffers;
        _activeMesh = buffers;
        RenderMeshResolution = resolution;
    }

    public void UploadPalette(float[] palette)
    {
        _gl.ActiveTexture(TextureUnit.Texture1);
        _gl.BindTexture(TextureTarget.Texture2D, _paletteTexture);

        fixed (float* paletteData = palette)
        {
            _gl.TexImage2D(
                TextureTarget.Texture2D,
                0,
                (int)InternalFormat.Rgb32f,
                (uint)(palette.Length / 3),
                1,
                0,
                PixelFormat.Rgb,
                PixelType.Float,
                paletteData);
        }
    }

    public unsafe void EnsureTextureSize(int width, int height)
    {
        if (width == _heightTextureWidth && height == _heightTextureHeight)
            return;

        _gl.ActiveTexture(TextureUnit.Texture0);
        _gl.BindTexture(TextureTarget.Texture2D, _heightTexture);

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

        _heightTextureWidth = width;
        _heightTextureHeight = height;
    }

    public void Render(
        Matrix4x4 model,
        Matrix4x4 view,
        Matrix4x4 projection,
        Vector3 lightDir,
        Vector3 viewPosition,
        HeightFieldFrame frame,
        float heightScale,
        float paletteCycles,
        ShadingMode shadingMode,
        bool wireframeMode)
    {
        if (_activeMesh.Vao == 0 || _activeMesh.IndexCount == 0)
            return;

        _gl.UseProgram(_shaderProgram);
        SetUniformMatrix4(_modelLocation, model);
        SetUniformMatrix4(_viewLocation, view);
        SetUniformMatrix4(_projectionLocation, projection);

        if (_lightDirLocation >= 0)
            _gl.Uniform3(_lightDirLocation, lightDir.X, lightDir.Y, lightDir.Z);
        if (_viewPosLocation >= 0)
            _gl.Uniform3(_viewPosLocation, viewPosition.X, viewPosition.Y, viewPosition.Z);
        if (_heightScaleLocation >= 0)
            _gl.Uniform1(_heightScaleLocation, heightScale);
        if (_texelSizeLocation >= 0)
            _gl.Uniform2(_texelSizeLocation, 1f / frame.Width, 1f / frame.Height);
        if (_gridStepLocation >= 0)
            _gl.Uniform2(_gridStepLocation, _activeMesh.GridStep.X, _activeMesh.GridStep.Y);
        if (_paletteCyclesLocation >= 0)
            _gl.Uniform1(_paletteCyclesLocation, paletteCycles);
        if (_shadingModeLocation >= 0)
            _gl.Uniform1(_shadingModeLocation, shadingMode == ShadingMode.Full ? 1 : 0);

        _gl.BindBufferBase(BufferTargetARB.ShaderStorageBuffer, 1, frame.BoundsBufferHandle);

        _gl.ActiveTexture(TextureUnit.Texture0);
        _gl.BindTexture(TextureTarget.Texture2D, _heightTexture);
        _gl.ActiveTexture(TextureUnit.Texture1);
        _gl.BindTexture(TextureTarget.Texture2D, _paletteTexture);

        if (wireframeMode)
            _gl.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Line);

        _gl.BindVertexArray(_activeMesh.Vao);
        _gl.DrawElements(PrimitiveType.Triangles, (uint)_activeMesh.IndexCount, DrawElementsType.UnsignedInt, null);

        if (wireframeMode)
            _gl.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Fill);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _gl.DeleteTexture(_heightTexture);
        _gl.DeleteTexture(_paletteTexture);

        foreach (MeshBuffers mesh in _meshCache.Values)
        {
            _gl.DeleteVertexArray(mesh.Vao);
            _gl.DeleteBuffer(mesh.Vbo);
            _gl.DeleteBuffer(mesh.Ebo);
        }

        _meshCache.Clear();
        _activeMesh = default;
    }

    private void ConfigureHeightTexture()
    {
        _gl.ActiveTexture(TextureUnit.Texture0);
        _gl.BindTexture(TextureTarget.Texture2D, _heightTexture);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)GLEnum.Linear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)GLEnum.Linear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)GLEnum.ClampToEdge);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)GLEnum.ClampToEdge);
    }

    private void ConfigurePaletteTexture()
    {
        _gl.ActiveTexture(TextureUnit.Texture1);
        _gl.BindTexture(TextureTarget.Texture2D, _paletteTexture);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)GLEnum.Linear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)GLEnum.Linear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)GLEnum.Repeat);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)GLEnum.ClampToEdge);
    }

    private void SetUniformMatrix4(int location, Matrix4x4 matrix)
    {
        if (location < 0)
            return;

        _gl.UniformMatrix4(location, 1, false, (float*)&matrix);
    }
}
