using System.IO;
using System.Numerics;
using System.Windows.Media.Imaging;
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
        var signatures = new HashSet<string>();
        for (int paletteIndex = 0; paletteIndex < ColorPalette.PaletteCount; paletteIndex++)
        {
            float[] palette = ColorPalette.GeneratePalette(paletteIndex, size: 256);
            Assert.AreEqual(256 * 3, palette.Length);
            Assert.IsTrue(ColorPalette.GetPaletteCycles(paletteIndex) > 0f);
            Assert.IsFalse(string.IsNullOrWhiteSpace(ColorPalette.PaletteNames[paletteIndex]));

            foreach (float channel in palette)
            {
                Assert.IsTrue(float.IsFinite(channel));
                Assert.IsTrue(channel >= 0f && channel <= 1f);
            }

            string sig = $"{palette[384]:F3},{palette[385]:F3},{palette[386]:F3}";
            Assert.IsTrue(signatures.Add(sig), $"Expected palette {paletteIndex} ({ColorPalette.PaletteNames[paletteIndex]}) to have distinct colors.");
        }

        Assert.IsTrue(ColorPalette.PaletteCount >= 7);
    }

    [TestMethod]
    public void VisualSettings_DefaultsSanitizationAndLightDirection_MatchLegacyDefaults()
    {
        VisualSettings def = VisualSettings.Default;
        Assert.IsFalse(def.RequiresAuxiliaryChannel);

        Vector3 legacyLight = Vector3.Normalize(new Vector3(0.5f, 1.0f, 0.3f));
        Vector3 defaultLight = def.GetLightDirection();
        Assert.AreEqual(legacyLight.X, defaultLight.X, 1e-4f);
        Assert.AreEqual(legacyLight.Y, defaultLight.Y, 1e-4f);
        Assert.AreEqual(legacyLight.Z, defaultLight.Z, 1e-4f);

        Assert.IsTrue((def with { ColoringMode = ColoringMode.DistanceGlow }).RequiresAuxiliaryChannel);
        Assert.IsTrue((def with { InteriorMode = InteriorColorMode.DeepGlass }).RequiresAuxiliaryChannel);
        Assert.IsTrue((def with { HeightSource = HeightSourceMode.DistanceEstimate }).RequiresAuxiliaryChannel);

        var dirty = new VisualSettings(
            ColoringMode: (ColoringMode)999,
            InteriorMode: (InteriorColorMode)999,
            ToneMapping: (ToneMappingMode)999,
            PaletteCyclesMultiplier: float.NaN,
            PalettePhase: 2.35f,
            PaletteAnimate: true,
            HeightSource: (HeightSourceMode)999,
            HeightCurvePower: 99f,
            LightAzimuthDegrees: -999f,
            LightElevationDegrees: 999f,
            HeightShadowsEnabled: true,
            SurfaceMaterial: (SurfaceMaterialMode)999,
            WaterLevel: 5.0f,
            SkyGradientEnabled: true,
            TopDownSuperSample: (TopDownSuperSampleMode)99,
            AntiSparkleEnabled: true,
            ProgressiveAAEnabled: true);

        VisualSettings clean = dirty.Sanitized();
        Assert.AreEqual(ColoringMode.Classic, clean.ColoringMode);
        Assert.AreEqual(InteriorColorMode.Black, clean.InteriorMode);
        Assert.AreEqual(ToneMappingMode.Reinhard, clean.ToneMapping);
        Assert.AreEqual(1.0f, clean.PaletteCyclesMultiplier);
        Assert.AreEqual(0.35f, clean.PalettePhase, 1e-4f);
        Assert.AreEqual(VisualSettings.MaxHeightCurvePower, clean.HeightCurvePower);
        Assert.AreEqual(VisualSettings.MinLightAzimuthDegrees, clean.LightAzimuthDegrees);
        Assert.AreEqual(VisualSettings.MaxLightElevationDegrees, clean.LightElevationDegrees);
        Assert.AreEqual(VisualSettings.MaxWaterLevel, clean.WaterLevel);
        Assert.AreEqual(TopDownSuperSampleMode.Off1x, clean.TopDownSuperSample);
    }

    [TestMethod]
    public void ProgressiveAccumulationTarget_ApplySubpixelJitter_ShiftsPerspectiveAndOrthoNdcAccurately()
    {
        Assert.AreEqual((0f, 0f), ProgressiveAccumulationTarget.GetSubpixelJitter(0));

        const int w = 800;
        const int h = 600;
        Matrix4x4 persp = Camera.GetProjectionMatrix((float)w / h);
        Matrix4x4 ortho = Matrix4x4.CreateOrthographic(2.1f * w / h, 2.1f, 0.1f, 20f);

        Assert.AreEqual(persp, ProgressiveAccumulationTarget.ApplySubpixelJitter(persp, 0, w, h));
        Assert.AreEqual(ortho, ProgressiveAccumulationTarget.ApplySubpixelJitter(ortho, 0, w, h));

        var viewPtPersp = new Vector4(0.15f, -0.25f, -3.2f, 1f);
        var viewPtOrtho = new Vector4(0.15f, -0.25f, -5.0f, 1f);

        static Vector2 ToNdc(Vector4 clip) => new(clip.X / clip.W, clip.Y / clip.W);
        Vector2 basePerspNdc = ToNdc(Vector4.Transform(viewPtPersp, persp));
        Vector2 baseOrthoNdc = ToNdc(Vector4.Transform(viewPtOrtho, ortho));

        var seen = new HashSet<(float, float)>();
        for (int s = 0; s < ProgressiveAccumulationTarget.MaxSamples; s++)
        {
            (float jx, float jy) = ProgressiveAccumulationTarget.GetSubpixelJitter(s);
            Assert.IsTrue(jx >= -0.5f && jx <= 0.5f);
            Assert.IsTrue(jy >= -0.5f && jy <= 0.5f);
            Assert.IsTrue(seen.Add((jx, jy)));

            if (s > 0)
            {
                Matrix4x4 jitPersp = ProgressiveAccumulationTarget.ApplySubpixelJitter(persp, s, w, h);
                Matrix4x4 jitOrtho = ProgressiveAccumulationTarget.ApplySubpixelJitter(ortho, s, w, h);

                Vector2 actualPerspDelta = ToNdc(Vector4.Transform(viewPtPersp, jitPersp)) - basePerspNdc;
                Vector2 actualOrthoDelta = ToNdc(Vector4.Transform(viewPtOrtho, jitOrtho)) - baseOrthoNdc;

                Assert.AreEqual((jx * 2f) / w, actualPerspDelta.X, 1e-5f);
                Assert.AreEqual((jy * 2f) / h, actualPerspDelta.Y, 1e-5f);
                Assert.AreEqual((jx * 2f) / w, actualOrthoDelta.X, 1e-5f);
                Assert.AreEqual((jy * 2f) / h, actualOrthoDelta.Y, 1e-5f);
            }
        }
    }

    [TestMethod]
    public void MandelbrotApp_CalculateStartupLayout_PlacesStatusLeftMainCenterSettingsRightWithoutOverlap()
    {
        var workAreas = new[]
        {
            new System.Windows.Rect(0, 0, 1280, 720),
            new System.Windows.Rect(0, 0, 1920, 1040),
            new System.Windows.Rect(100, 40, 2560, 1400),
            new System.Windows.Rect(0, 0, 3840, 2100)
        };

        foreach (System.Windows.Rect area in workAreas)
        {
            var layout = MandelbrotApp.CalculateStartupLayout(area);

            Assert.IsTrue(layout.StatusHudLeft >= area.Left);
            Assert.IsTrue(layout.StatusHudTop >= area.Top);
            Assert.IsTrue(layout.StatusHudLeft + layout.StatusHudWidth < layout.MainLeft, $"Status overlaps Main at {area}");
            Assert.IsTrue(layout.MainLeft + layout.MainSize < layout.SettingsHudLeft, $"Main overlaps Settings at {area}");
            Assert.IsTrue(layout.SettingsHudLeft + layout.SettingsHudWidth <= area.Right, $"Settings exceeds right edge at {area}");
            Assert.IsTrue(layout.StatusHudTop + layout.StatusHudHeight <= area.Bottom);
            Assert.IsTrue(layout.SettingsHudTop + layout.SettingsHudHeight <= area.Bottom);
            Assert.AreEqual(layout.StatusHudHeight, layout.SettingsHudHeight);
            Assert.IsTrue(layout.MainSize >= 320);
        }
    }

    [TestMethod]
    public void SettingsHud_DarkThemeResources_ParseCleanlyOnStaThread()
    {
        Exception? failure = null;
        int resourceCount = 0;

        var thread = new Thread(() =>
        {
            try
            {
                System.Windows.ResourceDictionary dict = SettingsHUD.CreateDarkThemeResources();
                resourceCount = dict.Count;
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.IsNull(failure, failure?.ToString());
        Assert.IsTrue(resourceCount >= 5);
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
    public void Camera_AndBookmarkStore_PreserveIndependent2DAnd3DTargetsAndVersion1Fallback()
    {
        var camera = new Camera();
        camera.Orbit(25f, -10f);
        camera.Pan(12f, -6f);
        Vector3 orbitTarget = camera.Target;
        Assert.AreNotEqual(Vector3.Zero, orbitTarget);

        // Pan in 2D top-down mode -> 3D orbit target remains unchanged and toggling back restores each independently
        camera.SetTopDownMode(true);
        camera.Pan(-50f, 40f);
        Vector3 topDownTarget = camera.Target;
        Assert.AreNotEqual(Vector3.Zero, topDownTarget);
        Assert.AreEqual(orbitTarget, camera.OrbitTarget);

        camera.SetTopDownMode(false);
        Assert.AreEqual(orbitTarget, camera.Target);
        camera.SetTopDownMode(true);
        Assert.AreEqual(topDownTarget, camera.Target);

        // Literal version-1 top-down JSON (without orbitTargetX/Y/Z) loads nonzero 2D target and falls back to Zero in 3D
        const string legacyV1TopDownJson = """
            {
              "version": 1,
              "name": "Legacy 2D Pan",
              "savedUtc": "2026-12-14T18:00:00Z",
              "fractalKind": "Mandelbrot",
              "centerX": -0.5,
              "centerY": 0.0,
              "zoom": 1.0,
              "maxIterations": 256,
              "autoIterationsEnabled": false,
              "heightScale": 0.6,
              "juliaConstantX": -0.8,
              "juliaConstantY": 0.156,
              "paletteIndex": 0,
              "precisionMode": "Auto",
              "cameraAzimuth": -90.0,
              "cameraElevation": 45.0,
              "cameraDistance": 3.5,
              "cameraTargetX": 0.875,
              "cameraTargetY": 0.0,
              "cameraTargetZ": -0.7,
              "isTopDownMode": true
            }
            """;

        Assert.IsTrue(BookmarkStore.TryDeserialize(legacyV1TopDownJson, out ViewBookmark? v1));
        Assert.IsNotNull(v1);
        Assert.IsTrue(v1.IsTopDownMode);
        Assert.IsNull(v1.OrbitTargetX);

        camera.RestoreState(
            v1.CameraAzimuth,
            v1.CameraElevation,
            v1.CameraDistance,
            new Vector3(v1.CameraTargetX, v1.CameraTargetY, v1.CameraTargetZ),
            v1.IsTopDownMode,
            null);

        // Version 1 targets are mirrored in X when they load, because the terrain used to be drawn mirrored.
        Assert.IsTrue(camera.IsTopDownMode);
        Assert.AreEqual(-0.875f, camera.Target.X, 1e-6f);
        Assert.AreEqual(0f, camera.Target.Y, 1e-6f);
        Assert.AreEqual(-0.7f, camera.Target.Z, 1e-6f);
        Assert.AreEqual(-90f, camera.Azimuth, 1e-4f);
        AssertFiniteMatrix(camera.GetViewMatrix());

        // Switching out of v1 top-down bookmark uses clean Zero fallback for separate 3D orbit target
        camera.ToggleTopDownMode();
        Assert.IsFalse(camera.IsTopDownMode);
        Assert.AreEqual(Vector3.Zero, camera.Target);
    }

    [TestMethod]
    public void TerrainOrientation_ShowsRealAxisRightAndImaginaryAxisUpOrAway()
    {
        var camera = new Camera();
        const float viewportW = 800f;
        const float viewportH = 600f;
        Matrix4x4 ModelViewProjection() =>
            HeightFieldRenderer.WorldFromModel * camera.GetViewMatrix() * camera.GetActiveProjectionMatrix(viewportW / viewportH);
        Vector2 Project(float modelX, float modelZ)
        {
            Vector4 clip = Vector4.Transform(new Vector4(modelX, 0f, modelZ, 1f), ModelViewProjection());
            return new Vector2(clip.X / clip.W, clip.Y / clip.W);
        }

        // The default 3D camera looks along the imaginary axis, so larger imaginary parts lie farther away and higher.
        Assert.IsTrue(Project(0.5f, 0f).X > 0.1f, "Larger real parts must be on the right in 3D.");
        Assert.IsTrue(Project(-0.5f, 0f).X < -0.1f);
        Assert.IsTrue(Project(0f, 0.5f).Y > Project(0f, -0.5f).Y, "Larger imaginary parts must be farther away in 3D.");

        camera.SetTopDownMode(true);
        Assert.IsTrue(Project(0.5f, 0f).X > 0.1f, "Larger real parts must be on the right in 2D.");
        Assert.AreEqual(0f, Project(0.5f, 0f).Y, 1e-5f);
        Assert.IsTrue(Project(0f, 0.5f).Y > 0.1f, "Larger imaginary parts must be up in 2D.");
        Assert.AreEqual(0f, Project(0f, 0.5f).X, 1e-5f);

        // Picking through the same matrix gives model coordinates, so a click right of center finds a larger real part.
        Assert.IsTrue(TerrainRayPicker.TryIntersectBasePlane(viewportW * 0.6f, viewportH * 0.4f, viewportW, viewportH, ModelViewProjection(), out Vector3 hit));
        Assert.IsTrue(TerrainRayPicker.TryMapWorldXZToFractal(hit, 1024, 1024, -0.5, 0.0, 1.0, out double fractalX, out double fractalY));
        Assert.IsTrue(fractalX > -0.5);
        Assert.IsTrue(fractalY > 0.0);
    }

    [TestMethod]
    public void BookmarkStore_MirrorsVersion1CameraAndLightIntoTheCorrectedView()
    {
        var legacy = new ViewBookmark(
            Version: 1,
            Name: "Mirrored 3D",
            SavedUtc: new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc),
            FractalKind: FractalKind.Mandelbrot,
            CenterX: -0.743,
            CenterY: 0.131,
            Zoom: 40.0,
            MaxIterations: 1024,
            AutoIterationsEnabled: true,
            HeightScale: 0.6f,
            JuliaConstantX: -0.8,
            JuliaConstantY: 0.156,
            PaletteIndex: 2,
            PrecisionMode: PrecisionMode.Auto,
            CameraAzimuth: -60f,
            CameraElevation: 30f,
            CameraDistance: 2.5f,
            CameraTargetX: 0.3f,
            CameraTargetY: 0.05f,
            CameraTargetZ: -0.2f,
            IsTopDownMode: false,
            OrbitTargetX: 0.3f,
            OrbitTargetY: 0.05f,
            OrbitTargetZ: -0.2f,
            VisualSettings: VisualSettings.Default with { LightAzimuthDegrees = -150f, LightElevationDegrees = 35f });

        Assert.IsTrue(BookmarkStore.TryDeserialize(BookmarkStore.Serialize(legacy), out ViewBookmark? loaded));
        Assert.IsNotNull(loaded);
        Assert.AreEqual(ViewBookmark.CurrentVersion, loaded.Version);
        Assert.AreEqual(legacy.CenterX, loaded.CenterX);
        Assert.AreEqual(legacy.CenterY, loaded.CenterY);
        Assert.AreEqual(legacy.CameraElevation, loaded.CameraElevation);
        Assert.AreEqual(legacy.CameraDistance, loaded.CameraDistance);
        Assert.AreEqual(-120f, loaded.CameraAzimuth, 1e-4f);
        Assert.AreEqual(-30f, loaded.VisualSettings!.LightAzimuthDegrees, 1e-4f);
        Assert.AreEqual(35f, loaded.VisualSettings.LightElevationDegrees);

        // The camera and the light become their mirror images, so the old scene is shown the right way round.
        var before = new Camera();
        before.RestoreState(legacy.CameraAzimuth, legacy.CameraElevation, legacy.CameraDistance,
            new Vector3(legacy.CameraTargetX, legacy.CameraTargetY, legacy.CameraTargetZ), legacy.IsTopDownMode,
            new Vector3(legacy.OrbitTargetX!.Value, legacy.OrbitTargetY!.Value, legacy.OrbitTargetZ!.Value));
        var after = new Camera();
        after.RestoreState(loaded.CameraAzimuth, loaded.CameraElevation, loaded.CameraDistance,
            new Vector3(loaded.CameraTargetX, loaded.CameraTargetY, loaded.CameraTargetZ), loaded.IsTopDownMode,
            new Vector3(loaded.OrbitTargetX!.Value, loaded.OrbitTargetY!.Value, loaded.OrbitTargetZ!.Value));
        AssertMirroredInX(before.Position, after.Position);
        AssertMirroredInX(before.Target, after.Target);
        AssertMirroredInX(legacy.VisualSettings!.GetLightDirection(), loaded.VisualSettings.GetLightDirection());

        // A version 1 bookmark without visual settings gets the mirrored default light.
        Assert.IsTrue(BookmarkStore.TryDeserialize(BookmarkStore.Serialize(legacy with { VisualSettings = null }), out ViewBookmark? noVisuals));
        AssertMirroredInX(VisualSettings.Default.GetLightDirection(), noVisuals!.VisualSettings!.GetLightDirection());

        // Current bookmarks load unchanged.
        ViewBookmark current = loaded with { Name = "Current" };
        Assert.IsTrue(BookmarkStore.TryDeserialize(BookmarkStore.Serialize(current), out ViewBookmark? reloaded));
        Assert.AreEqual(current.CameraAzimuth, reloaded!.CameraAzimuth);
        Assert.AreEqual(current.CameraTargetX, reloaded.CameraTargetX);
        Assert.AreEqual(current.OrbitTargetX, reloaded.OrbitTargetX);
        Assert.AreEqual(current.VisualSettings, reloaded.VisualSettings);

        static void AssertMirroredInX(Vector3 expectedMirror, Vector3 actual)
        {
            Assert.AreEqual(-expectedMirror.X, actual.X, 1e-5f);
            Assert.AreEqual(expectedMirror.Y, actual.Y, 1e-5f);
            Assert.AreEqual(expectedMirror.Z, actual.Z, 1e-5f);
        }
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

        Assert.IsTrue(HotkeyBindings.TryMapHudKey(WpfKey.B, out SilkKey bKey));
        Assert.AreEqual(SilkKey.B, bKey);

        Assert.IsTrue(HotkeyBindings.TryMapHudKey(WpfKey.F9, out SilkKey f9Key));
        Assert.AreEqual(SilkKey.F9, f9Key);

        Assert.IsTrue(HotkeyBindings.TryMapHudKey(WpfKey.F12, out SilkKey f12Key));
        Assert.AreEqual(SilkKey.F12, f12Key);

        Assert.IsFalse(HotkeyBindings.TryMapHudKey(WpfKey.F10, out _));
    }

    // Scan codes mapped to virtual keys as Windows does for each layout. 0xDB is the Swedish acute accent.
    private static int SwedishVirtualKey(int scanCode) => scanCode switch { 0x0C => 0xBB, 0x0D => 0xDB, 0x35 => 0xBD, _ => 0x41 };
    private static int UsVirtualKey(int scanCode) => scanCode switch { 0x0C => 0xBD, 0x0D => 0xBB, 0x35 => 0xBF, _ => 0x41 };

    [TestMethod]
    public void KeyboardLayout_FindsZoomKeysByWhatTheLayoutPrints()
    {
        Assert.AreEqual(1, KeyboardLayout.ZoomDirection(SilkKey.Minus, 0x0C, SwedishVirtualKey));
        Assert.AreEqual(-1, KeyboardLayout.ZoomDirection(SilkKey.Slash, 0x35, SwedishVirtualKey));
        Assert.AreEqual(0, KeyboardLayout.ZoomDirection(SilkKey.Equal, 0x0D, SwedishVirtualKey));
        Assert.AreEqual(1, KeyboardLayout.ZoomDirection(SilkKey.Equal, 0x0D, UsVirtualKey));
        Assert.AreEqual(-1, KeyboardLayout.ZoomDirection(SilkKey.Minus, 0x0C, UsVirtualKey));
        Assert.AreEqual(0, KeyboardLayout.ZoomDirection(SilkKey.Slash, 0x35, UsVirtualKey));

        // The keypad always zooms. Its divide key is extended and must not be read as the Swedish '-' key at 0x35.
        Assert.AreEqual(1, KeyboardLayout.ZoomDirection(SilkKey.KeypadAdd, 0x4E, SwedishVirtualKey));
        Assert.AreEqual(-1, KeyboardLayout.ZoomDirection(SilkKey.KeypadSubtract, 0x4A, SwedishVirtualKey));
        Assert.AreEqual(0, KeyboardLayout.ZoomDirection(SilkKey.KeypadDivide, 0x135, SwedishVirtualKey));

        // Without an answer from the layout, the US key names decide.
        Assert.AreEqual(1, KeyboardLayout.ZoomDirection(SilkKey.Equal, 0x0D, static _ => 0));
        Assert.AreEqual(-1, KeyboardLayout.ZoomDirection(SilkKey.Minus, 0, SwedishVirtualKey));
        Assert.AreEqual(0, KeyboardLayout.ZoomDirection(SilkKey.D, 0x20, static _ => 0));
    }

    [TestMethod]
    public void NavigationTimeStep_FollowsElapsedTimeAndGivesANewPressAMinimumStep()
    {
        Assert.AreEqual(0.002, MandelbrotApp.NavigationTimeStep(0.002, newPress: false), 1e-12);
        Assert.AreEqual(0.008, MandelbrotApp.NavigationTimeStep(0.002, newPress: true), 1e-12);
        Assert.AreEqual(0.016, MandelbrotApp.NavigationTimeStep(0.016, newPress: false), 1e-12);
        Assert.AreEqual(0.016, MandelbrotApp.NavigationTimeStep(0.016, newPress: true), 1e-12);
        Assert.AreEqual(0.05, MandelbrotApp.NavigationTimeStep(0.4, newPress: false), 1e-12);
    }

    [TestMethod]
    public void MainWindowKeys_ZoomByWhatTheLayoutPrints()
    {
        using (var app = new MandelbrotApp { VirtualKeyFromScanCodeOverride = SwedishVirtualKey })
        {
            app.HandleMainWindowKeyDown(SilkKey.Minus, 0x0C, shift: false);
            Assert.AreEqual(1, app.ResolveZoomDirection(), "The Swedish '+' key must zoom in.");
            app.HandleMainWindowKeyUp(SilkKey.Minus);
        }

        using (var app = new MandelbrotApp { VirtualKeyFromScanCodeOverride = SwedishVirtualKey })
        {
            app.HandleMainWindowKeyDown(SilkKey.Slash, 0x35, shift: false);
            Assert.AreEqual(-1, app.ResolveZoomDirection(), "The Swedish '-' key must zoom out.");
        }

        using (var app = new MandelbrotApp { VirtualKeyFromScanCodeOverride = SwedishVirtualKey })
        {
            double zoom = app.GetHudSnapshot().Zoom;
            app.HandleMainWindowKeyDown(SilkKey.Equal, 0x0D, shift: false);
            Assert.AreEqual(0, app.ResolveZoomDirection(), "The Swedish acute accent key must not zoom.");
            Assert.AreEqual(zoom, app.GetHudSnapshot().Zoom, "The acute accent key must not run the zoom command.");

            // The side panels send logical keys, and those still zoom one step.
            app.DispatchTestCommand(SilkKey.Equal);
            Assert.IsTrue(app.GetHudSnapshot().Zoom > zoom);
        }

        using (var app = new MandelbrotApp { VirtualKeyFromScanCodeOverride = UsVirtualKey })
        {
            app.HandleMainWindowKeyDown(SilkKey.Equal, 0x0D, shift: false);
            app.HandleMainWindowKeyDown(SilkKey.KeypadSubtract, 0x4A, shift: false);
            Assert.AreEqual(0, app.ResolveZoomDirection(), "Zoom in and zoom out held together must cancel.");
        }

        using (var app = new MandelbrotApp())
        {
            app.SetSyntheticHeldKey(SilkKey.Minus, true);
            Assert.AreEqual(-1, app.ResolveZoomDirection(), "Synthetic keys keep their logical meaning.");
        }
    }

    [TestMethod]
    public void BookmarkStore_AndApplyBookmark_RoundTripAndHandleCorruptFiles()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"MandelbrotGpuTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string bookmarkPath = Path.Combine(tempDir, "bookmarks.json");
            CollectionAssert.AreEqual(Array.Empty<ViewBookmark>(), BookmarkStore.LoadAll(bookmarkPath));

            var sample = new ViewBookmark(
                Version: ViewBookmark.CurrentVersion,
                Name: "Spiral Test",
                SavedUtc: DateTime.UtcNow,
                FractalKind: FractalKind.Julia,
                CenterX: -0.125,
                CenterY: 0.45,
                Zoom: 420.5,
                MaxIterations: 1500,
                AutoIterationsEnabled: true,
                HeightScale: 1.25f,
                JuliaConstantX: -0.7269,
                JuliaConstantY: 0.1889,
                PaletteIndex: 2,
                PrecisionMode: PrecisionMode.ForceDF64,
                CameraAzimuth: -45f,
                CameraElevation: 35f,
                CameraDistance: 4.2f,
                CameraTargetX: 0.1f,
                CameraTargetY: 0.2f,
                CameraTargetZ: -0.1f,
                IsTopDownMode: true);

            int total = BookmarkStore.Save(bookmarkPath, sample);
            Assert.AreEqual(1, total);

            List<ViewBookmark> loaded = BookmarkStore.LoadAll(bookmarkPath);
            Assert.AreEqual(1, loaded.Count);
            Assert.AreEqual(sample.Name, loaded[0].Name);
            Assert.AreEqual(FractalKind.Julia, loaded[0].FractalKind);
            Assert.AreEqual(sample.JuliaConstantX, loaded[0].JuliaConstantX, 1e-12);
            Assert.AreEqual(PrecisionMode.ForceDF64, loaded[0].PrecisionMode);
            Assert.IsTrue(loaded[0].IsTopDownMode);

            var controller = new IterationController(FractalCatalog.Definitions);
            controller.ApplyBookmark(loaded[0]);
            Assert.AreEqual(FractalKind.Julia, controller.CurrentFractal.Kind);
            Assert.AreEqual(sample.CenterX, controller.CenterX, 1e-12);
            Assert.AreEqual(sample.Zoom, controller.Zoom, 1e-9);
            Assert.AreEqual(sample.HeightScale, controller.HeightScale, 1e-5f);
            Assert.AreEqual(sample.JuliaConstantY, controller.JuliaConstantY, 1e-12);
            Assert.IsNull(controller.PresetIndex);

            // Corrupt JSON returns empty list safely
            string badPath = Path.Combine(tempDir, "corrupt.json");
            File.WriteAllText(badPath, "{ not valid json !!!");
            Assert.AreEqual(0, BookmarkStore.LoadAll(badPath).Count);

            // Saving must not replace a file that cannot be read
            Assert.ThrowsException<InvalidDataException>(() => BookmarkStore.Save(badPath, sample));
            Assert.AreEqual("{ not valid json !!!", File.ReadAllText(badPath));

            // Round-trip preserving non-default VisualSettings
            var customVisuals = new VisualSettings(
                ColoringMode: ColoringMode.Combined,
                InteriorMode: InteriorColorMode.DeepGlass,
                ToneMapping: ToneMappingMode.AcesFilmic,
                PaletteCyclesMultiplier: 1.75f,
                PalettePhase: 0.42f,
                HeightShadowsEnabled: true,
                SurfaceMaterial: SurfaceMaterialMode.MetallicSlope,
                WaterLevel: 0.18f,
                SkyGradientEnabled: true,
                TopDownSuperSample: TopDownSuperSampleMode.Grid2x2,
                AntiSparkleEnabled: true,
                ProgressiveAAEnabled: true);
            ViewBookmark withVisuals = sample with { Name = "Custom Visuals", VisualSettings = customVisuals };
            BookmarkStore.Save(bookmarkPath, withVisuals);
            List<ViewBookmark> loadedAll = BookmarkStore.LoadAll(bookmarkPath);
            Assert.AreEqual(2, loadedAll.Count);
            Assert.IsNull(loadedAll[0].VisualSettings);
            Assert.AreEqual(customVisuals, loadedAll[1].VisualSettings);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void BookmarkStore_UnreadableEntry_IsSkippedOnLoadAndKeptOnSave()
    {
        string path = Path.GetTempFileName();
        try
        {
            ViewBookmark Create(string name) => new(
                1, name, DateTime.UnixEpoch, FractalKind.Mandelbrot, -0.5, 0.0, 1.0, 256, false, 0.6f,
                -0.8, 0.156, 0, PrecisionMode.Auto, 0f, 0f, 3f, 0f, 0f, 0f, true);

            File.WriteAllText(path, $$"""
                [
                  {{BookmarkStore.Serialize(Create("First"))}},
                  { "name": "From a newer version", "precisionMode": "SomethingNew", "addedLater": 12345678901234567890.5 },
                  null,
                  {{BookmarkStore.Serialize(Create("Second"))}}
                ]
                """);
            CollectionAssert.AreEqual(new[] { "First", "Second" }, BookmarkStore.LoadAll(path).Select(b => b.Name).ToArray());

            Assert.AreEqual(3, BookmarkStore.Save(path, Create("Third")));
            CollectionAssert.AreEqual(new[] { "First", "Second", "Third" }, BookmarkStore.LoadAll(path).Select(b => b.Name).ToArray());

            string saved = File.ReadAllText(path);
            StringAssert.Contains(saved, "From a newer version");
            StringAssert.Contains(saved, "SomethingNew");
            StringAssert.Contains(saved, "12345678901234567890.5");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void ScreenshotExporter_SaveCaptureWithMetadata_FlipsVerticallyAndWritesValidPngAndJson()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"MandelbrotGpuShots-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            const int width = 2;
            const int height = 2;
            // OpenGL bottom-up rows: row 0 (bottom) = Blue; row 1 (top) = Red (BGRA bytes)
            byte[] bottomUpBgra =
            [
                255, 0, 0, 255,   255, 0, 0, 255,   // bottom row: B=255, G=0, R=0
                0, 0, 255, 255,   0, 0, 255, 255    // top row:    B=0,   G=0, R=255
            ];

            var metadata = new ViewBookmark(
                1, "Shot", DateTime.UtcNow, FractalKind.Celtic,
                -0.4, 0.0, 1.1, 320, false, 0.62f,
                -0.8, 0.156, 0, PrecisionMode.Auto,
                -90f, 45f, 3.5f, 0f, 0f, 0f, false);

            (string pngPath, string jsonPath) = ScreenshotExporter.SaveCaptureWithMetadata(
                bottomUpBgra, width, height, metadata, tempDir);

            Assert.IsTrue(File.Exists(pngPath));
            Assert.IsTrue(File.Exists(jsonPath));

            byte[] pngBytes = File.ReadAllBytes(pngPath);
            byte[] expectedMagic = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
            CollectionAssert.AreEqual(expectedMagic, pngBytes[..8]);

            using (FileStream fs = File.OpenRead(pngPath))
            {
                var decoder = new PngBitmapDecoder(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                BitmapSource frame = decoder.Frames[0];
                Assert.AreEqual(width, frame.PixelWidth);
                Assert.AreEqual(height, frame.PixelHeight);

                int bytesPerPixel = (frame.Format.BitsPerPixel + 7) / 8;
                byte[] decoded = new byte[width * height * bytesPerPixel];
                frame.CopyPixels(decoded, width * bytesPerPixel, 0);

                // Row 0 of PNG (top) should be Red (R=255, B=0)
                Assert.IsTrue(decoded[2] > 250 && decoded[0] < 5, "Top PNG row should be flipped to Red.");
                // Row 1 of PNG (bottom) should be Blue (B=255, R=0)
                int bottomOffset = width * bytesPerPixel;
                Assert.IsTrue(decoded[bottomOffset] > 250 && decoded[bottomOffset + 2] < 5, "Bottom PNG row should be Blue.");
            }

            Assert.IsTrue(BookmarkStore.TryDeserialize(File.ReadAllText(jsonPath), out ViewBookmark? decodedMeta));
            Assert.IsNotNull(decodedMeta);
            Assert.AreEqual(FractalKind.Celtic, decodedMeta.FractalKind);
            Assert.AreEqual("Shot", decodedMeta.Name);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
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

        Assert.AreEqual(ShadingMode.Simplified, PerformanceSettings.Create(PerformanceProfile.Latency).ShadingMode);
        Assert.AreEqual(ShadingMode.Full, PerformanceSettings.Create(PerformanceProfile.Balanced).ShadingMode);
        Assert.AreEqual(ShadingMode.SoftAO, PerformanceSettings.Create(PerformanceProfile.Quality).ShadingMode);
        Assert.AreEqual(ShadingMode.SoftAO, PerformanceSettings.Create(PerformanceProfile.Screenshot).ShadingMode);
    }

    [TestMethod]
    public void SupersampledCaptureTarget_CalculateDimensions_DoublesOrdinarySizesAndBoundsHugeTargets()
    {
        (int ssW, int ssH, int sx, int sy, bool exactBox) ordinary =
            SupersampledCaptureTarget.CalculateSupersampledDimensions(1280, 720, 16384, 16384);
        Assert.AreEqual((2560, 1440, 2, 2, true), ordinary);

        (int ssW, int ssH, int sx, int sy, bool exactBox) huge =
            SupersampledCaptureTarget.CalculateSupersampledDimensions(3840, 2160, 16384, 16384);
        Assert.IsFalse(huge.exactBox);
        Assert.IsTrue(huge.ssW <= SupersampledCaptureTarget.MaxSupersampledDimension);
        Assert.IsTrue(huge.ssH <= SupersampledCaptureTarget.MaxSupersampledDimension);
        Assert.IsTrue((long)huge.ssW * huge.ssH <= SupersampledCaptureTarget.MaxSupersampledPixels);
        Assert.AreEqual(16.0 / 9.0, (double)huge.ssW / huge.ssH, 0.02);

        (int ssW, int ssH, int sx, int sy, bool exactBox) smallGpu =
            SupersampledCaptureTarget.CalculateSupersampledDimensions(1000, 1000, 1024, 1024);
        Assert.IsFalse(smallGpu.exactBox);
        Assert.AreEqual(1024, smallGpu.ssW);
        Assert.AreEqual(1024, smallGpu.ssH);
    }

    [TestMethod]
    public void ResolveEffectiveMeshResolution_Uses384ForPreviewsAndRestoresFullMesh()
    {
        var previewFrame = new HeightFieldFrame(null, 192, 192, "AUTO: DF64", 1.0, 0.2, 0.0, 0)
        {
            IsPreview = true,
            IsComplete = false
        };
        var completeFrame = new HeightFieldFrame(null, 2048, 2048, "AUTO: DF64", 1.0, 0.2, 0.0, 0)
        {
            IsPreview = false,
            IsComplete = true
        };

        Assert.AreEqual(384, HeightFieldRenderer.ResolveEffectiveMeshResolution(1536, previewFrame));
        Assert.AreEqual(384, HeightFieldRenderer.ResolveEffectiveMeshResolution(768, previewFrame));
        Assert.AreEqual(256, HeightFieldRenderer.ResolveEffectiveMeshResolution(256, previewFrame));
        Assert.AreEqual(1536, HeightFieldRenderer.ResolveEffectiveMeshResolution(1536, completeFrame));
        Assert.AreEqual(1536, HeightFieldRenderer.ResolveEffectiveMeshResolution(1536, null));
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

    [TestMethod]
    public void R3_SupersampledCaptureTarget_PlanCapture_HandlesExactFractionalPortraitEdgeAndFallback()
    {
        // 1920x1080 -> 3840x2160 exact 2x
        SupersampleCapturePlan fhd = SupersampledCaptureTarget.PlanCapture(1920, 1080, 16384, 16384);
        Assert.IsTrue(fhd.UseSupersampling);
        Assert.IsTrue(fhd.ExactBox);
        Assert.AreEqual((3840, 2160, 2, 2), (fhd.SuperWidth, fhd.SuperHeight, fhd.ScaleX, fhd.ScaleY));
        Assert.AreEqual("2x", fhd.ScaleLabel);
        Assert.AreEqual("ss2x", fhd.FileSuffix);
        Assert.IsNull(fhd.FallbackReason);

        // 2560x1440 -> 4096x2304 (1.6x)
        SupersampleCapturePlan qhd = SupersampledCaptureTarget.PlanCapture(2560, 1440, 16384, 16384);
        Assert.IsTrue(qhd.UseSupersampling);
        Assert.IsFalse(qhd.ExactBox);
        Assert.AreEqual((4096, 2304), (qhd.SuperWidth, qhd.SuperHeight));
        Assert.AreEqual("1.6x", qhd.ScaleLabel);
        Assert.AreEqual("ss1_6x_4096x2304", qhd.FileSuffix);

        // 3840x2160 -> 4096x2304 (1.07x)
        SupersampleCapturePlan uhd = SupersampledCaptureTarget.PlanCapture(3840, 2160, 16384, 16384);
        Assert.IsTrue(uhd.UseSupersampling);
        Assert.IsFalse(uhd.ExactBox);
        Assert.AreEqual((4096, 2304), (uhd.SuperWidth, uhd.SuperHeight));
        Assert.AreEqual("1.07x", uhd.ScaleLabel);
        Assert.AreEqual("ss1_07x_4096x2304", uhd.FileSuffix);

        // 5120x2880 -> native F12 fallback
        SupersampleCapturePlan fiveK = SupersampledCaptureTarget.PlanCapture(5120, 2880, 16384, 16384);
        Assert.IsFalse(fiveK.UseSupersampling);
        Assert.AreEqual((5120, 2880), (fiveK.SuperWidth, fiveK.SuperHeight));
        Assert.IsNull(fiveK.FileSuffix);
        Assert.IsFalse(string.IsNullOrWhiteSpace(fiveK.FallbackReason));

        // Exact 4096-pixel edge -> cannot exceed native on constrained axis -> fallback
        foreach ((int w, int h) in new[] { (4096, 2304), (4096, 4096), (2048, 4096) })
        {
            SupersampleCapturePlan edge = SupersampledCaptureTarget.PlanCapture(w, h, 16384, 16384);
            Assert.IsFalse(edge.UseSupersampling, $"Expected native fallback at {w}x{h}");
            Assert.AreEqual((w, h), (edge.SuperWidth, edge.SuperHeight));
            Assert.IsNull(edge.FileSuffix);
            Assert.IsFalse(string.IsNullOrWhiteSpace(edge.FallbackReason));
        }

        // Portrait orientations (2x, fractional, and fallback)
        SupersampleCapturePlan portrait2x = SupersampledCaptureTarget.PlanCapture(1080, 1920, 16384, 16384);
        Assert.IsTrue(portrait2x.UseSupersampling);
        Assert.IsTrue(portrait2x.ExactBox);
        Assert.AreEqual((2160, 3840), (portrait2x.SuperWidth, portrait2x.SuperHeight));
        Assert.AreEqual("ss2x", portrait2x.FileSuffix);

        SupersampleCapturePlan portraitFrac = SupersampledCaptureTarget.PlanCapture(1440, 2560, 16384, 16384);
        Assert.IsTrue(portraitFrac.UseSupersampling);
        Assert.IsFalse(portraitFrac.ExactBox);
        Assert.AreEqual((2304, 4096), (portraitFrac.SuperWidth, portraitFrac.SuperHeight));
        Assert.AreEqual("1.6x", portraitFrac.ScaleLabel);

        SupersampleCapturePlan portraitFallback = SupersampledCaptureTarget.PlanCapture(2880, 5120, 16384, 16384);
        Assert.IsFalse(portraitFallback.UseSupersampling);
        Assert.IsNull(portraitFallback.FileSuffix);

        // Smaller simulated hardware limit
        SupersampleCapturePlan smallCapFrac = SupersampledCaptureTarget.PlanCapture(640, 360, 1024, 1024);
        Assert.IsTrue(smallCapFrac.UseSupersampling);
        Assert.IsFalse(smallCapFrac.ExactBox);
        Assert.AreEqual((1024, 576), (smallCapFrac.SuperWidth, smallCapFrac.SuperHeight));
        Assert.AreEqual("1.6x", smallCapFrac.ScaleLabel);

        SupersampleCapturePlan smallCapFallback = SupersampledCaptureTarget.PlanCapture(1024, 768, 1024, 1024);
        Assert.IsFalse(smallCapFallback.UseSupersampling);
        Assert.IsNull(smallCapFallback.FileSuffix);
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
