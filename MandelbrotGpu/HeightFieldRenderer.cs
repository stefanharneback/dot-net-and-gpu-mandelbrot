using System.Diagnostics;
using System.Numerics;
using Silk.NET.OpenGL;

namespace MandelbrotGpu;

public sealed unsafe class HeightFieldRenderer : IDisposable
{
    public const int CoarsePreviewMeshResolution = 384;

    /// <summary>
    /// Places the terrain in the world. Model X grows with the real part and model Z with the imaginary part,
    /// but both default cameras show world +X on the left. Mirroring X makes the real axis point right on
    /// screen while the imaginary axis points up in 2D and away from the 3D camera.
    /// </summary>
    public static Matrix4x4 WorldFromModel { get; } = Matrix4x4.CreateScale(-1f, 1f, 1f);
    private const int MaxCachedMeshes = 4;

    private readonly record struct MeshBuffers(
        uint Vao,
        uint Vbo,
        uint Ebo,
        int IndexCount);

    private readonly record struct TextureFilterState(
        uint Handle,
        ulong JobId,
        bool IsPreview,
        bool MipmapsEnabled);

    private readonly GL _gl;
    private readonly uint _shaderProgram;
    private readonly uint _topDownShaderProgram;
    private readonly uint _skyShaderProgram;

    private readonly int _modelLocation;
    private readonly int _viewLocation;
    private readonly int _projectionLocation;
    private readonly int _lightDirLocation;
    private readonly int _viewPosLocation;
    private readonly int _heightScaleLocation;
    private readonly int _texelSizeLocation;
    private readonly int _paletteCyclesLocation;
    private readonly int _palettePhaseLocation;
    private readonly int _shadingModeLocation;
    private readonly int _linearOutputLocation;
    private readonly int _hasAuxLocation;
    private readonly int _colorModeLocation;
    private readonly int _interiorModeLocation;
    private readonly int _toneMappingLocation;
    private readonly int _heightSourceLocation;
    private readonly int _heightCurvePowerLocation;
    private readonly int _heightShadowsLocation;
    private readonly int _materialModeLocation;
    private readonly int _waterLevelLocation;
    private readonly int _antiSparkleLocation;

    private readonly int _tdModelLocation;
    private readonly int _tdViewLocation;
    private readonly int _tdProjectionLocation;
    private readonly int _tdTexelSizeLocation;
    private readonly int _tdPaletteCyclesLocation;
    private readonly int _tdPalettePhaseLocation;
    private readonly int _tdLinearOutputLocation;
    private readonly int _tdHasAuxLocation;
    private readonly int _tdColorModeLocation;
    private readonly int _tdInteriorModeLocation;
    private readonly int _tdToneMappingLocation;
    private readonly int _tdSuperSampleLocation;

    private readonly int _skyInvViewProjLocation;
    private readonly int _skyLightDirLocation;
    private readonly int _skyToneMappingLocation;
    private readonly int _skyLinearOutputLocation;

    private readonly Dictionary<int, MeshBuffers> _meshCache = new();
    private readonly List<int> _meshLruOrder = new();
    private readonly MeshBuffers _quadMesh;
    private readonly uint _paletteTexture;
    private readonly uint _dummyAuxTexture;
    private readonly uint _skyEmptyVao;

    private TextureFilterState _heightFilterState;
    private TextureFilterState _auxFilterState;
    private MeshBuffers _activeMesh;
    private bool _disposed;

    public HeightFieldRenderer(GL gl, uint shaderProgram, uint topDownShaderProgram = 0, uint skyShaderProgram = 0)
    {
        _gl = gl;
        _shaderProgram = shaderProgram;
        _topDownShaderProgram = topDownShaderProgram;
        _skyShaderProgram = skyShaderProgram;

        _modelLocation = _gl.GetUniformLocation(_shaderProgram, "uModel");
        _viewLocation = _gl.GetUniformLocation(_shaderProgram, "uView");
        _projectionLocation = _gl.GetUniformLocation(_shaderProgram, "uProjection");
        _lightDirLocation = _gl.GetUniformLocation(_shaderProgram, "uLightDir");
        _viewPosLocation = _gl.GetUniformLocation(_shaderProgram, "uViewPos");
        _heightScaleLocation = _gl.GetUniformLocation(_shaderProgram, "uHeightScale");
        _texelSizeLocation = _gl.GetUniformLocation(_shaderProgram, "uTexelSize");
        _paletteCyclesLocation = _gl.GetUniformLocation(_shaderProgram, "uPaletteCycles");
        _palettePhaseLocation = _gl.GetUniformLocation(_shaderProgram, "uPalettePhase");
        _shadingModeLocation = _gl.GetUniformLocation(_shaderProgram, "uShadingMode");
        _linearOutputLocation = _gl.GetUniformLocation(_shaderProgram, "uLinearOutput");
        _hasAuxLocation = _gl.GetUniformLocation(_shaderProgram, "uHasAux");
        _colorModeLocation = _gl.GetUniformLocation(_shaderProgram, "uColorMode");
        _interiorModeLocation = _gl.GetUniformLocation(_shaderProgram, "uInteriorMode");
        _toneMappingLocation = _gl.GetUniformLocation(_shaderProgram, "uToneMapping");
        _heightSourceLocation = _gl.GetUniformLocation(_shaderProgram, "uHeightSource");
        _heightCurvePowerLocation = _gl.GetUniformLocation(_shaderProgram, "uHeightCurvePower");
        _heightShadowsLocation = _gl.GetUniformLocation(_shaderProgram, "uHeightShadows");
        _materialModeLocation = _gl.GetUniformLocation(_shaderProgram, "uMaterialMode");
        _waterLevelLocation = _gl.GetUniformLocation(_shaderProgram, "uWaterLevel");
        _antiSparkleLocation = _gl.GetUniformLocation(_shaderProgram, "uAntiSparkle");

        _paletteTexture = _gl.GenTexture();
        ConfigurePaletteTexture();
        _dummyAuxTexture = CreateDummyAuxTexture();

        _gl.UseProgram(_shaderProgram);
        int heightFieldLocation = _gl.GetUniformLocation(_shaderProgram, "uHeightField");
        int paletteLocation = _gl.GetUniformLocation(_shaderProgram, "uPalette");
        int auxLocation = _gl.GetUniformLocation(_shaderProgram, "uAuxField");
        if (heightFieldLocation >= 0)
            _gl.Uniform1(heightFieldLocation, 0);
        if (paletteLocation >= 0)
            _gl.Uniform1(paletteLocation, 1);
        if (auxLocation >= 0)
            _gl.Uniform1(auxLocation, 2);

        if (_topDownShaderProgram != 0)
        {
            _tdModelLocation = _gl.GetUniformLocation(_topDownShaderProgram, "uModel");
            _tdViewLocation = _gl.GetUniformLocation(_topDownShaderProgram, "uView");
            _tdProjectionLocation = _gl.GetUniformLocation(_topDownShaderProgram, "uProjection");
            _tdTexelSizeLocation = _gl.GetUniformLocation(_topDownShaderProgram, "uTexelSize");
            _tdPaletteCyclesLocation = _gl.GetUniformLocation(_topDownShaderProgram, "uPaletteCycles");
            _tdPalettePhaseLocation = _gl.GetUniformLocation(_topDownShaderProgram, "uPalettePhase");
            _tdLinearOutputLocation = _gl.GetUniformLocation(_topDownShaderProgram, "uLinearOutput");
            _tdHasAuxLocation = _gl.GetUniformLocation(_topDownShaderProgram, "uHasAux");
            _tdColorModeLocation = _gl.GetUniformLocation(_topDownShaderProgram, "uColorMode");
            _tdInteriorModeLocation = _gl.GetUniformLocation(_topDownShaderProgram, "uInteriorMode");
            _tdToneMappingLocation = _gl.GetUniformLocation(_topDownShaderProgram, "uToneMapping");
            _tdSuperSampleLocation = _gl.GetUniformLocation(_topDownShaderProgram, "uSuperSample");

            _gl.UseProgram(_topDownShaderProgram);
            int tdHeightLocation = _gl.GetUniformLocation(_topDownShaderProgram, "uHeightField");
            int tdPaletteLocation = _gl.GetUniformLocation(_topDownShaderProgram, "uPalette");
            int tdAuxLocation = _gl.GetUniformLocation(_topDownShaderProgram, "uAuxField");
            if (tdHeightLocation >= 0)
                _gl.Uniform1(tdHeightLocation, 0);
            if (tdPaletteLocation >= 0)
                _gl.Uniform1(tdPaletteLocation, 1);
            if (tdAuxLocation >= 0)
                _gl.Uniform1(tdAuxLocation, 2);

            _quadMesh = UploadMeshBuffers(TerrainGridCache.Build(2));
        }
        else
        {
            _tdModelLocation = -1;
            _tdViewLocation = -1;
            _tdProjectionLocation = -1;
            _tdTexelSizeLocation = -1;
            _tdPaletteCyclesLocation = -1;
            _tdPalettePhaseLocation = -1;
            _tdLinearOutputLocation = -1;
            _tdHasAuxLocation = -1;
            _tdColorModeLocation = -1;
            _tdInteriorModeLocation = -1;
            _tdToneMappingLocation = -1;
            _tdSuperSampleLocation = -1;
        }

        if (_skyShaderProgram != 0)
        {
            _skyInvViewProjLocation = _gl.GetUniformLocation(_skyShaderProgram, "uInvViewProj");
            _skyLightDirLocation = _gl.GetUniformLocation(_skyShaderProgram, "uLightDir");
            _skyToneMappingLocation = _gl.GetUniformLocation(_skyShaderProgram, "uToneMapping");
            _skyLinearOutputLocation = _gl.GetUniformLocation(_skyShaderProgram, "uLinearOutput");
            _skyEmptyVao = _gl.GenVertexArray();
        }
        else
        {
            _skyInvViewProjLocation = -1;
            _skyLightDirLocation = -1;
            _skyToneMappingLocation = -1;
            _skyLinearOutputLocation = -1;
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

    public void RenderSky(
        Matrix4x4 view,
        Matrix4x4 projection,
        Vector3 lightDir,
        VisualSettings? visualSettings = null,
        bool linearOutput = false)
    {
        if (_skyShaderProgram == 0 || _skyEmptyVao == 0)
            return;

        if (!Matrix4x4.Invert(view * projection, out Matrix4x4 invViewProj))
            return;

        VisualSettings visual = visualSettings ?? VisualSettings.Default;
        _gl.DepthMask(false);
        _gl.Disable(EnableCap.DepthTest);

        try
        {
            _gl.UseProgram(_skyShaderProgram);
            SetUniformMatrix4(_skyInvViewProjLocation, invViewProj);
            if (_skyLightDirLocation >= 0)
                _gl.Uniform3(_skyLightDirLocation, lightDir.X, lightDir.Y, lightDir.Z);
            if (_skyToneMappingLocation >= 0)
                _gl.Uniform1(_skyToneMappingLocation, (int)visual.ToneMapping);
            if (_skyLinearOutputLocation >= 0)
                _gl.Uniform1(_skyLinearOutputLocation, linearOutput ? 1 : 0);

            _gl.BindVertexArray(_skyEmptyVao);
            _gl.DrawArrays(PrimitiveType.Triangles, 0, 3);
            _gl.BindVertexArray(0);
        }
        finally
        {
            _gl.DepthMask(true);
            _gl.Enable(EnableCap.DepthTest);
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
        bool linearOutput = false,
        VisualSettings? visualSettings = null)
    {
        if (frame.TextureHandle == 0 || frame.BoundsBufferHandle == 0)
            return;

        VisualSettings visual = visualSettings ?? VisualSettings.Default;
        bool hasAux = frame.AuxTextureHandle != 0;
        bool wantMipmaps = visual.AntiSparkleEnabled && !isTopDownMode;
        float effectivePaletteCycles = paletteCycles * visual.PaletteCyclesMultiplier;

        _gl.BindBufferBase(BufferTargetARB.ShaderStorageBuffer, 1, frame.BoundsBufferHandle);
        _gl.ActiveTexture(TextureUnit.Texture0);
        _gl.BindTexture(TextureTarget.Texture2D, frame.TextureHandle);
        EnsureTextureMipmapState(frame.TextureHandle, frame.JobId, frame.IsPreview, wantMipmaps, ref _heightFilterState);

        _gl.ActiveTexture(TextureUnit.Texture1);
        _gl.BindTexture(TextureTarget.Texture2D, _paletteTexture);

        uint auxHandleToBind = hasAux ? frame.AuxTextureHandle : _dummyAuxTexture;
        _gl.ActiveTexture(TextureUnit.Texture2);
        _gl.BindTexture(TextureTarget.Texture2D, auxHandleToBind);
        if (hasAux)
            EnsureTextureMipmapState(frame.AuxTextureHandle, frame.JobId, frame.IsPreview, wantMipmaps, ref _auxFilterState);

        if (isTopDownMode && !wireframeMode && _topDownShaderProgram != 0 && _quadMesh.Vao != 0)
        {
            _gl.UseProgram(_topDownShaderProgram);
            SetUniformMatrix4(_tdModelLocation, model);
            SetUniformMatrix4(_tdViewLocation, view);
            SetUniformMatrix4(_tdProjectionLocation, projection);
            if (_tdTexelSizeLocation >= 0)
                _gl.Uniform2(_tdTexelSizeLocation, 1f / Math.Max(frame.Width, 1), 1f / Math.Max(frame.Height, 1));
            if (_tdPaletteCyclesLocation >= 0)
                _gl.Uniform1(_tdPaletteCyclesLocation, effectivePaletteCycles);
            if (_tdPalettePhaseLocation >= 0)
                _gl.Uniform1(_tdPalettePhaseLocation, visual.PalettePhase);
            if (_tdLinearOutputLocation >= 0)
                _gl.Uniform1(_tdLinearOutputLocation, linearOutput ? 1 : 0);
            if (_tdHasAuxLocation >= 0)
                _gl.Uniform1(_tdHasAuxLocation, hasAux ? 1 : 0);
            if (_tdColorModeLocation >= 0)
                _gl.Uniform1(_tdColorModeLocation, (int)visual.ColoringMode);
            if (_tdInteriorModeLocation >= 0)
                _gl.Uniform1(_tdInteriorModeLocation, (int)visual.InteriorMode);
            if (_tdToneMappingLocation >= 0)
                _gl.Uniform1(_tdToneMappingLocation, (int)visual.ToneMapping);
            if (_tdSuperSampleLocation >= 0)
                _gl.Uniform1(_tdSuperSampleLocation, (int)visual.TopDownSuperSample);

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
            _gl.Uniform1(_paletteCyclesLocation, effectivePaletteCycles);
        if (_palettePhaseLocation >= 0)
            _gl.Uniform1(_palettePhaseLocation, visual.PalettePhase);
        if (_shadingModeLocation >= 0)
            _gl.Uniform1(_shadingModeLocation, (int)shadingMode);
        if (_linearOutputLocation >= 0)
            _gl.Uniform1(_linearOutputLocation, linearOutput ? 1 : 0);
        if (_hasAuxLocation >= 0)
            _gl.Uniform1(_hasAuxLocation, hasAux ? 1 : 0);
        if (_colorModeLocation >= 0)
            _gl.Uniform1(_colorModeLocation, (int)visual.ColoringMode);
        if (_interiorModeLocation >= 0)
            _gl.Uniform1(_interiorModeLocation, (int)visual.InteriorMode);
        if (_toneMappingLocation >= 0)
            _gl.Uniform1(_toneMappingLocation, (int)visual.ToneMapping);
        if (_heightSourceLocation >= 0)
            _gl.Uniform1(_heightSourceLocation, (int)visual.HeightSource);
        if (_heightCurvePowerLocation >= 0)
            _gl.Uniform1(_heightCurvePowerLocation, visual.HeightCurvePower);
        if (_heightShadowsLocation >= 0)
            _gl.Uniform1(_heightShadowsLocation, visual.HeightShadowsEnabled ? 1 : 0);
        if (_materialModeLocation >= 0)
            _gl.Uniform1(_materialModeLocation, (int)visual.SurfaceMaterial);
        if (_waterLevelLocation >= 0)
            _gl.Uniform1(_waterLevelLocation, visual.WaterLevel);
        if (_antiSparkleLocation >= 0)
            _gl.Uniform1(_antiSparkleLocation, visual.AntiSparkleEnabled ? 1 : 0);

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
        if (_dummyAuxTexture != 0)
            _gl.DeleteTexture(_dummyAuxTexture);
        if (_skyEmptyVao != 0)
            _gl.DeleteVertexArray(_skyEmptyVao);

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

    private uint CreateDummyAuxTexture()
    {
        uint tex = _gl.GenTexture();
        _gl.ActiveTexture(TextureUnit.Texture2);
        _gl.BindTexture(TextureTarget.Texture2D, tex);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)GLEnum.Linear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)GLEnum.Linear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)GLEnum.ClampToEdge);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)GLEnum.ClampToEdge);
        ReadOnlySpan<byte> zero = stackalloc byte[4];
        fixed (byte* zeroPtr = zero)
        {
            _gl.TexImage2D(TextureTarget.Texture2D, 0, (int)InternalFormat.Rgba8, 1, 1, 0, PixelFormat.Rgba, PixelType.UnsignedByte, zeroPtr);
        }
        return tex;
    }

    private void EnsureTextureMipmapState(
        uint textureHandle,
        ulong jobId,
        bool isPreview,
        bool wantMipmaps,
        ref TextureFilterState state)
    {
        if (textureHandle == 0)
            return;

        if (state.Handle == textureHandle &&
            state.JobId == jobId &&
            state.IsPreview == isPreview &&
            state.MipmapsEnabled == wantMipmaps)
        {
            return;
        }

        if (wantMipmaps)
        {
            bool hasMipmapsForFrame = state.Handle == textureHandle &&
                                      state.JobId == jobId &&
                                      state.IsPreview == isPreview &&
                                      state.MipmapsEnabled;
            if (!hasMipmapsForFrame)
                _gl.GenerateMipmap(TextureTarget.Texture2D);

            _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)GLEnum.LinearMipmapLinear);
            _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)GLEnum.Linear);
        }
        else
        {
            _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)GLEnum.Linear);
            _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)GLEnum.Linear);
        }

        state = new TextureFilterState(textureHandle, jobId, isPreview, wantMipmaps);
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
