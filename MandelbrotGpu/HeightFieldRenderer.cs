using System.Diagnostics;
using System.Numerics;
using Silk.NET.OpenGL;

namespace MandelbrotGpu;

public sealed unsafe class HeightFieldRenderer : IDisposable
{
    public const int CoarsePreviewMeshResolution = 384;
    private const int MaxCachedMeshes = 4;

    private readonly record struct MeshBuffers(
        uint Vao,
        uint Vbo,
        uint Ebo,
        int IndexCount);

    private readonly GL _gl;
    private readonly uint _shaderProgram;
    private readonly uint _topDownShaderProgram;

    private readonly int _modelLocation;
    private readonly int _viewLocation;
    private readonly int _projectionLocation;
    private readonly int _lightDirLocation;
    private readonly int _viewPosLocation;
    private readonly int _heightScaleLocation;
    private readonly int _texelSizeLocation;
    private readonly int _paletteCyclesLocation;
    private readonly int _shadingModeLocation;
    private readonly int _linearOutputLocation;

    private readonly int _tdModelLocation;
    private readonly int _tdViewLocation;
    private readonly int _tdProjectionLocation;
    private readonly int _tdTexelSizeLocation;
    private readonly int _tdPaletteCyclesLocation;
    private readonly int _tdLinearOutputLocation;

    private readonly Dictionary<int, MeshBuffers> _meshCache = new();
    private readonly List<int> _meshLruOrder = new();
    private readonly MeshBuffers _quadMesh;
    private readonly uint _paletteTexture;

    private MeshBuffers _activeMesh;
    private bool _disposed;

    public HeightFieldRenderer(GL gl, uint shaderProgram, uint topDownShaderProgram = 0)
    {
        _gl = gl;
        _shaderProgram = shaderProgram;
        _topDownShaderProgram = topDownShaderProgram;

        _modelLocation = _gl.GetUniformLocation(_shaderProgram, "uModel");
        _viewLocation = _gl.GetUniformLocation(_shaderProgram, "uView");
        _projectionLocation = _gl.GetUniformLocation(_shaderProgram, "uProjection");
        _lightDirLocation = _gl.GetUniformLocation(_shaderProgram, "uLightDir");
        _viewPosLocation = _gl.GetUniformLocation(_shaderProgram, "uViewPos");
        _heightScaleLocation = _gl.GetUniformLocation(_shaderProgram, "uHeightScale");
        _texelSizeLocation = _gl.GetUniformLocation(_shaderProgram, "uTexelSize");
        _paletteCyclesLocation = _gl.GetUniformLocation(_shaderProgram, "uPaletteCycles");
        _shadingModeLocation = _gl.GetUniformLocation(_shaderProgram, "uShadingMode");
        _linearOutputLocation = _gl.GetUniformLocation(_shaderProgram, "uLinearOutput");

        _paletteTexture = _gl.GenTexture();
        ConfigurePaletteTexture();

        _gl.UseProgram(_shaderProgram);
        int heightFieldLocation = _gl.GetUniformLocation(_shaderProgram, "uHeightField");
        int paletteLocation = _gl.GetUniformLocation(_shaderProgram, "uPalette");
        if (heightFieldLocation >= 0)
            _gl.Uniform1(heightFieldLocation, 0);
        if (paletteLocation >= 0)
            _gl.Uniform1(paletteLocation, 1);

        if (_topDownShaderProgram != 0)
        {
            _tdModelLocation = _gl.GetUniformLocation(_topDownShaderProgram, "uModel");
            _tdViewLocation = _gl.GetUniformLocation(_topDownShaderProgram, "uView");
            _tdProjectionLocation = _gl.GetUniformLocation(_topDownShaderProgram, "uProjection");
            _tdTexelSizeLocation = _gl.GetUniformLocation(_topDownShaderProgram, "uTexelSize");
            _tdPaletteCyclesLocation = _gl.GetUniformLocation(_topDownShaderProgram, "uPaletteCycles");
            _tdLinearOutputLocation = _gl.GetUniformLocation(_topDownShaderProgram, "uLinearOutput");

            _gl.UseProgram(_topDownShaderProgram);
            int tdHeightLocation = _gl.GetUniformLocation(_topDownShaderProgram, "uHeightField");
            int tdPaletteLocation = _gl.GetUniformLocation(_topDownShaderProgram, "uPalette");
            if (tdHeightLocation >= 0)
                _gl.Uniform1(tdHeightLocation, 0);
            if (tdPaletteLocation >= 0)
                _gl.Uniform1(tdPaletteLocation, 1);

            _quadMesh = UploadMeshBuffers(TerrainGridCache.Build(2));
        }
        else
        {
            _tdModelLocation = -1;
            _tdViewLocation = -1;
            _tdProjectionLocation = -1;
            _tdTexelSizeLocation = -1;
            _tdPaletteCyclesLocation = -1;
            _tdLinearOutputLocation = -1;
        }
    }

    public int RenderMeshResolution { get; private set; }

    public double LastGridBuildMs { get; private set; }

    public int LastSubmittedTriangleCount { get; private set; }

    public bool LastRenderUsed2DPlane { get; private set; }

    public int CachedMeshCount => _meshCache.Count;

    internal static int ResolveEffectiveMeshResolution(int targetMeshResolution, HeightFieldFrame? frame)
    {
        int safeTarget = Math.Max(targetMeshResolution, 2);
        return frame is { IsPreview: true }
            ? Math.Min(safeTarget, CoarsePreviewMeshResolution)
            : safeTarget;
    }

    public void SetRenderMeshResolution(int resolution)
    {
        if (resolution == RenderMeshResolution)
        {
            TouchMeshLru(resolution);
            LastGridBuildMs = 0;
            return;
        }

        if (_meshCache.TryGetValue(resolution, out MeshBuffers cached))
        {
            _activeMesh = cached;
            RenderMeshResolution = resolution;
            TouchMeshLru(resolution);
            LastGridBuildMs = 0;
            return;
        }

        long buildStart = Stopwatch.GetTimestamp();
        TerrainGridMesh mesh = TerrainGridCache.Build(resolution);
        LastGridBuildMs = Stopwatch.GetElapsedTime(buildStart).TotalMilliseconds;

        MeshBuffers buffers = UploadMeshBuffers(mesh);
        _meshCache[resolution] = buffers;
        TouchMeshLru(resolution);
        EvictOldestMeshesIfNeeded(resolution);
        _activeMesh = buffers;
        RenderMeshResolution = resolution;
    }

    private void TouchMeshLru(int resolution)
    {
        if (!_meshCache.ContainsKey(resolution))
            return;

        _meshLruOrder.Remove(resolution);
        _meshLruOrder.Add(resolution);
    }

    private void EvictOldestMeshesIfNeeded(int activeResolution)
    {
        while (_meshCache.Count > MaxCachedMeshes)
        {
            int evictResolution = -1;
            for (int i = 0; i < _meshLruOrder.Count; i++)
            {
                int candidate = _meshLruOrder[i];
                if (candidate != activeResolution && candidate != CoarsePreviewMeshResolution)
                {
                    evictResolution = candidate;
                    break;
                }
            }

            if (evictResolution < 0)
                break;

            _meshLruOrder.Remove(evictResolution);
            if (_meshCache.Remove(evictResolution, out MeshBuffers oldMesh))
            {
                _gl.DeleteVertexArray(oldMesh.Vao);
                _gl.DeleteBuffer(oldMesh.Vbo);
                _gl.DeleteBuffer(oldMesh.Ebo);
            }
        }
    }

    private MeshBuffers UploadMeshBuffers(TerrainGridMesh mesh)
    {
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

        return new MeshBuffers(vao, vbo, ebo, mesh.Indices.Length);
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
        bool wireframeMode,
        bool isTopDownMode = false,
        bool linearOutput = false)
    {
        if (frame.TextureHandle == 0 || frame.BoundsBufferHandle == 0)
            return;

        _gl.BindBufferBase(BufferTargetARB.ShaderStorageBuffer, 1, frame.BoundsBufferHandle);
        _gl.ActiveTexture(TextureUnit.Texture0);
        _gl.BindTexture(TextureTarget.Texture2D, frame.TextureHandle);
        _gl.ActiveTexture(TextureUnit.Texture1);
        _gl.BindTexture(TextureTarget.Texture2D, _paletteTexture);

        if (isTopDownMode && !wireframeMode && _topDownShaderProgram != 0 && _quadMesh.Vao != 0)
        {
            _gl.UseProgram(_topDownShaderProgram);
            SetUniformMatrix4(_tdModelLocation, model);
            SetUniformMatrix4(_tdViewLocation, view);
            SetUniformMatrix4(_tdProjectionLocation, projection);
            if (_tdTexelSizeLocation >= 0)
                _gl.Uniform2(_tdTexelSizeLocation, 1f / Math.Max(frame.Width, 1), 1f / Math.Max(frame.Height, 1));
            if (_tdPaletteCyclesLocation >= 0)
                _gl.Uniform1(_tdPaletteCyclesLocation, paletteCycles);
            if (_tdLinearOutputLocation >= 0)
                _gl.Uniform1(_tdLinearOutputLocation, linearOutput ? 1 : 0);

            _gl.BindVertexArray(_quadMesh.Vao);
            _gl.DrawElements(PrimitiveType.Triangles, (uint)_quadMesh.IndexCount, DrawElementsType.UnsignedInt, null);
            LastRenderUsed2DPlane = true;
            LastSubmittedTriangleCount = _quadMesh.IndexCount / 3;
            return;
        }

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
            _gl.Uniform2(_texelSizeLocation, 1f / Math.Max(frame.Width, 1), 1f / Math.Max(frame.Height, 1));
        if (_paletteCyclesLocation >= 0)
            _gl.Uniform1(_paletteCyclesLocation, paletteCycles);
        if (_shadingModeLocation >= 0)
            _gl.Uniform1(_shadingModeLocation, (int)shadingMode);
        if (_linearOutputLocation >= 0)
            _gl.Uniform1(_linearOutputLocation, linearOutput ? 1 : 0);

        if (wireframeMode)
            _gl.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Line);

        _gl.BindVertexArray(_activeMesh.Vao);
        _gl.DrawElements(PrimitiveType.Triangles, (uint)_activeMesh.IndexCount, DrawElementsType.UnsignedInt, null);

        if (wireframeMode)
            _gl.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Fill);

        LastRenderUsed2DPlane = false;
        LastSubmittedTriangleCount = _activeMesh.IndexCount / 3;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _gl.DeleteTexture(_paletteTexture);

        if (_quadMesh.Vao != 0)
        {
            _gl.DeleteVertexArray(_quadMesh.Vao);
            _gl.DeleteBuffer(_quadMesh.Vbo);
            _gl.DeleteBuffer(_quadMesh.Ebo);
        }

        foreach (MeshBuffers mesh in _meshCache.Values)
        {
            _gl.DeleteVertexArray(mesh.Vao);
            _gl.DeleteBuffer(mesh.Vbo);
            _gl.DeleteBuffer(mesh.Ebo);
        }

        _meshCache.Clear();
        _meshLruOrder.Clear();
        _activeMesh = default;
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
