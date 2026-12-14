using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SilkKey = Silk.NET.Input.Key;
using WpfKey = System.Windows.Input.Key;

namespace MandelbrotGpu.Tests;

[TestClass]
public sealed class CoreDomainTests
{
    [TestMethod]
    public void TerrainGridCache_Build_ProducesValidBoundsAndIndices()
    {
        const int resolution = 16;
        TerrainGridMesh mesh = TerrainGridCache.Build(resolution);

        Assert.AreEqual(resolution * resolution * TerrainGridCache.FloatsPerVertex, mesh.Vertices.Length);
        Assert.AreEqual((resolution - 1) * (resolution - 1) * 6, mesh.Indices.Length);

        for (int i = 0; i < mesh.Vertices.Length; i += TerrainGridCache.FloatsPerVertex)
        {
            float x = mesh.Vertices[i + 0];
            float z = mesh.Vertices[i + 1];
            float u = mesh.Vertices[i + 2];
            float v = mesh.Vertices[i + 3];

            Assert.IsTrue(x >= -1.0001f && x <= 1.0001f);
            Assert.IsTrue(z >= -1.0001f && z <= 1.0001f);
            Assert.IsTrue(u >= 0f && u <= 1f);
            Assert.IsTrue(v >= 0f && v <= 1f);
        }

        uint maxVertexIndex = (uint)(resolution * resolution - 1);
        foreach (uint index in mesh.Indices)
            Assert.IsTrue(index <= maxVertexIndex);
    }

    [TestMethod]
    public void TerrainGridCache_Build_ThrowsWhenResolutionBelowTwo()
    {
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => TerrainGridCache.Build(1));
    }

    [TestMethod]
    public void FractalCatalog_ContainsAllKindsWithSixValidPresetsEach()
    {
        FractalKind[] expectedKinds = Enum.GetValues<FractalKind>();
        CollectionAssert.AreEquivalent(
            expectedKinds,
            FractalCatalog.Definitions.Select(d => d.Kind).ToArray());

        foreach (FractalDefinition def in FractalCatalog.Definitions)
        {
            Assert.AreEqual(6, def.Presets.Count, $"Expected 6 presets for {def.DisplayName}.");
            Assert.AreEqual(def.Kind == FractalKind.Julia, def.UsesJuliaConstant);

            foreach (FractalPreset preset in def.Presets)
            {
                Assert.IsFalse(string.IsNullOrWhiteSpace(preset.Name));
                Assert.IsTrue(preset.Zoom > 0);
                Assert.IsTrue(preset.Iterations > 0);
                Assert.IsTrue(preset.HeightScale > 0f);
            }
        }
    }

    [TestMethod]
    public void ColorPalette_AllPalettesReturnNormalizedFiniteRgbValues()
    {
        for (int paletteIndex = 0; paletteIndex < 4; paletteIndex++)
        {
            float[] palette = ColorPalette.GeneratePalette(paletteIndex, size: 256);
            Assert.AreEqual(256 * 3, palette.Length);
            Assert.IsTrue(ColorPalette.GetPaletteCycles(paletteIndex) > 0f);

            foreach (float channel in palette)
            {
                Assert.IsTrue(float.IsFinite(channel));
                Assert.IsTrue(channel >= 0f && channel <= 1f);
            }
        }
    }

    [TestMethod]
    public void Camera_ClampsElevationDistanceAndProducesFiniteMatrices()
    {
        var camera = new Camera();

        camera.Orbit(0f, 1000f);
        Assert.IsTrue(camera.Position.Y > 0f);

        camera.Orbit(0f, -1000f);
        Assert.IsTrue(camera.Position.Y > 0f);

        camera.Zoom(100f);
        float minDistance = (camera.Position - camera.Target).Length();
        Assert.IsTrue(minDistance >= 0.299f && minDistance <= 0.301f);

        camera.Zoom(-1000f);
        float maxDistance = (camera.Position - camera.Target).Length();
        Assert.IsTrue(maxDistance >= 19.999f && maxDistance <= 20.001f);

        camera.Pan(10f, -5f);
        AssertFiniteMatrix(camera.GetViewMatrix());
        AssertFiniteMatrix(Camera.GetProjectionMatrix(1.5f));
    }

    [TestMethod]
    public void Camera_ToggleTopDownMode_PreservesAlignmentOrthographicMatrixAndRestores3D()
    {
        var camera = new Camera();
        camera.Orbit(35f, -15f);
        camera.Zoom(1.2f);
        camera.Pan(4f, -3f);

        float origAzimuth = camera.Azimuth;
        float origElevation = camera.Elevation;
        float origDistance = camera.Distance;
        Vector3 origTarget = camera.Target;

        camera.ToggleTopDownMode();
        Assert.IsTrue(camera.IsTopDownMode);
        Assert.AreEqual(Vector3.UnitZ, camera.Up);
        Assert.AreEqual(new Vector3(0f, 5f, 0f), camera.Position);

        // Orbiting in 2D mode is ignored
        camera.Orbit(50f, 20f);
        Assert.IsTrue(camera.IsTopDownMode);

        Matrix4x4 topDownVp = camera.GetViewMatrix() * camera.GetActiveProjectionMatrix(1.25f);
        AssertFiniteMatrix(topDownVp);

        // Default view orientation places (-1, 0, -1) bottom-left and (+1, 0, +1) top-right relative to (-90 deg)
        Vector4 projectedCenter = Vector4.Transform(new Vector4(0f, 0f, 0f, 1f), topDownVp);
        Assert.AreEqual(0f, projectedCenter.X / projectedCenter.W, 1e-4f);
        Assert.AreEqual(0f, projectedCenter.Y / projectedCenter.W, 1e-4f);

        camera.ToggleTopDownMode();
        Assert.IsFalse(camera.IsTopDownMode);
        Assert.AreEqual(origAzimuth, camera.Azimuth, 1e-5f);
        Assert.AreEqual(origElevation, camera.Elevation, 1e-5f);
        Assert.AreEqual(origDistance, camera.Distance, 1e-5f);
        Assert.AreEqual(origTarget, camera.Target);
    }

    [TestMethod]
    public void TerrainRayPicker_UnprojectAndBasePlaneRoundTrip_Handles3DOrthoAndBounds()
    {
        var camera = new Camera();
        const float viewportW = 800f;
        const float viewportH = 600f;
        float aspect = viewportW / viewportH;

        // 1. 3D Perspective round-trip of an elevated terrain point
        Matrix4x4 vp3d = camera.GetViewMatrix() * camera.GetActiveProjectionMatrix(aspect);
        var terrainPoint = new Vector3(0.4f, 0.35f, -0.25f);
        Vector4 clip = Vector4.Transform(new Vector4(terrainPoint, 1f), vp3d);
        Vector3 ndc = new(clip.X / clip.W, clip.Y / clip.W, clip.Z / clip.W);
        Assert.IsTrue(TerrainRayPicker.TryUnprojectNdc(ndc.X, ndc.Y, ndc.Z, vp3d, out Vector3 recovered));
        Assert.AreEqual(terrainPoint.X, recovered.X, 1e-4f);
        Assert.AreEqual(terrainPoint.Y, recovered.Y, 1e-4f);
        Assert.AreEqual(terrainPoint.Z, recovered.Z, 1e-4f);

        // 2. Base-plane ray intersection in 3D and 2D Top-Down ortho
        Assert.IsTrue(TerrainRayPicker.TryIntersectBasePlane(viewportW * 0.5f, viewportH * 0.5f, viewportW, viewportH, vp3d, out Vector3 hitCenter3d));
        Assert.AreEqual(0f, hitCenter3d.X, 1e-3f);
        Assert.AreEqual(0f, hitCenter3d.Z, 1e-3f);

        camera.SetTopDownMode(true);
        Matrix4x4 vp2d = camera.GetViewMatrix() * camera.GetActiveProjectionMatrix(aspect);
        Assert.IsTrue(TerrainRayPicker.TryIntersectBasePlane(viewportW * 0.5f, viewportH * 0.5f, viewportW, viewportH, vp2d, out Vector3 hitCenter2d));
        Assert.AreEqual(0f, hitCenter2d.X, 1e-4f);
        Assert.AreEqual(0f, hitCenter2d.Z, 1e-4f);

        // Out-of-bounds background click (far corner outside square quad in ortho mode)
        Assert.IsFalse(TerrainRayPicker.TryIntersectBasePlane(0f, viewportH * 0.5f, viewportW, viewportH, vp2d, out _));

        // 3. World XZ -> fractal mapping and out-of-bounds rejection
        Assert.IsTrue(TerrainRayPicker.TryMapWorldXZToFractal(Vector3.Zero, 1024, 1024, -0.75, 0.1, 100.0, out double fx, out double fy));
        Assert.AreEqual(-0.75, fx, 1e-12);
        Assert.AreEqual(0.1, fy, 1e-12);

        Assert.IsTrue(TerrainRayPicker.TryMapWorldXZToFractal(new Vector3(1f, 0f, -1f), 1024, 1024, -0.5, 0.0, 2.0, out double fxMax, out double fyMin));
        Assert.AreEqual(0.5, fxMax, 1e-12);
        Assert.AreEqual(-1.0, fyMin, 1e-12);

        Assert.IsFalse(TerrainRayPicker.TryMapWorldXZToFractal(new Vector3(1.5f, 0f, 0f), 1024, 1024, -0.5, 0.0, 1.0, out _, out _));
    }

    [TestMethod]
    public void HotkeyBindings_MapsExpectedKeysAndRejectsUnmappedKeys()
    {
        Assert.IsTrue(HotkeyBindings.TryMapHudKey(WpfKey.U, out SilkKey uKey));
        Assert.AreEqual(SilkKey.U, uKey);

        Assert.IsTrue(HotkeyBindings.TryMapHudKey(WpfKey.T, out SilkKey tKey));
        Assert.AreEqual(SilkKey.T, tKey);

        Assert.IsTrue(HotkeyBindings.TryMapHudKey(WpfKey.D1, out SilkKey d1Key));
        Assert.AreEqual(SilkKey.Number1, d1Key);

        Assert.IsTrue(HotkeyBindings.TryMapHudKey(WpfKey.D6, out SilkKey d6Key));
        Assert.AreEqual(SilkKey.Number6, d6Key);

        Assert.IsTrue(HotkeyBindings.TryMapHudKey(WpfKey.Escape, out SilkKey escKey));
        Assert.AreEqual(SilkKey.Escape, escKey);

        Assert.IsFalse(HotkeyBindings.TryMapHudKey(WpfKey.F10, out _));
    }

    [TestMethod]
    public void PerformanceSettings_AllProfilesHavePositiveResolutions()
    {
        foreach (PerformanceProfile profile in Enum.GetValues<PerformanceProfile>())
        {
            PerformanceSettings settings = PerformanceSettings.Create(profile);
            Assert.IsTrue(settings.ComputeResolution > 0);
            Assert.IsTrue(settings.RenderMeshResolution > 0);
        }
    }

    [TestMethod]
    public void ValidateGraphicsCapabilities_ChecksVertexShaderStorageBlocksAndVersion()
    {
        MandelbrotApp.ValidateGraphicsCapabilities(4, 3, 1, "4.3.0", "TestVendor", "TestGpu");

        var zeroEx = Assert.ThrowsException<InvalidOperationException>(() =>
            MandelbrotApp.ValidateGraphicsCapabilities(4, 3, 0, "4.3.0 Test", "MockVendor", "MockRenderer"));
        Assert.IsTrue(zeroEx.Message.Contains("MockVendor", StringComparison.Ordinal));
        Assert.IsTrue(zeroEx.Message.Contains("MockRenderer", StringComparison.Ordinal));
        Assert.IsTrue(zeroEx.Message.Contains("4.3.0 Test", StringComparison.Ordinal));
        Assert.IsTrue(zeroEx.Message.Contains("GL_MAX_VERTEX_SHADER_STORAGE_BLOCKS", StringComparison.Ordinal));
        Assert.IsTrue(zeroEx.Message.Contains("detected 0", StringComparison.Ordinal));

        Assert.ThrowsException<InvalidOperationException>(() =>
            MandelbrotApp.ValidateGraphicsCapabilities(4, 2, 4, "4.2.0", "MockVendor", "MockRenderer"));
    }

    private static void AssertFiniteMatrix(Matrix4x4 m)
    {
        float[] elements =
        [
            m.M11, m.M12, m.M13, m.M14,
            m.M21, m.M22, m.M23, m.M24,
            m.M31, m.M32, m.M33, m.M34,
            m.M41, m.M42, m.M43, m.M44
        ];

        foreach (float e in elements)
            Assert.IsTrue(float.IsFinite(e));
    }
}
