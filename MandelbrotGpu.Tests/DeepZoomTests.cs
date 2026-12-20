using System.Diagnostics;
using System.IO;
using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Silk.NET.Input;
using Silk.NET.OpenGL;

namespace MandelbrotGpu.Tests;

[TestClass]
public sealed class DeepZoomTests
{
    [TestMethod]
    public void NavigationPickingAndBookmarkPreserveExactCoordinatesBeyondDoubleRange()
    {
        var controller = new IterationController(FractalCatalog.Definitions);
        controller.CenterX = -2.0;
        controller.CenterY = 0.0;
        controller.Zoom = 1e30;
        controller.ZoomBy(1e290);
        DeepView view = controller.ExactView!.Value;
        Assert.AreEqual(320.0, view.Log10Zoom, 1e-10);
        Assert.IsTrue(double.IsFinite(view.ApproximateZoom));
        StringAssert.Contains(view.ZoomLabel, "e+320x");

        controller.Pan(0.25, 0.0);
        DeepView panned = controller.ExactView!.Value;
        Assert.IsTrue(panned.X > view.X);
        Assert.AreEqual(view.ApproximateX, panned.ApproximateX);
        Assert.IsTrue(TerrainRayPicker.TryMapWorldXZToFractal(new Vector3(0.25f, 0, -0.5f), 64, 32, panned, out DeepView picked));
        Assert.IsTrue(picked.X > panned.X);
        Assert.IsTrue(picked.Y < panned.Y);
        controller.CenterOn(picked, 2.0);
        DeepView centered = controller.ExactView!.Value;

        var bookmark = new ViewBookmark(1, "Deep test", DateTime.UnixEpoch, FractalKind.Mandelbrot,
            centered.ApproximateX, centered.ApproximateY, centered.ApproximateZoom, 300, true, 1, 0, 0, 0,
            PrecisionMode.Auto, 0, 0, 1, 0, 0, 0, true,
            CenterXExact: centered.ExactX, CenterYExact: centered.ExactY, ZoomExact: centered.ExactZoom);
        Assert.IsTrue(BookmarkStore.TryDeserialize(BookmarkStore.Serialize(bookmark), out ViewBookmark? saved));
        controller.ResetView();
        controller.ApplyBookmark(saved!);
        Assert.AreEqual(centered, controller.ExactView!.Value);
        Assert.IsTrue(controller.MaxIterations > 300);
        controller.ApplyBookmark(bookmark with { CenterXExact = null, CenterYExact = null, ZoomExact = null, Zoom = 1.0 });
        Assert.IsNull(controller.ExactView);
        Assert.AreEqual(1.0, controller.Zoom);
    }

    [TestMethod]
    public void CenteringOnAnOlderFrameKeepsTheRequestedZoom()
    {
        var controller = new IterationController(FractalCatalog.Definitions) { CenterX = -0.75, CenterY = 0.1, Zoom = 1e12 };
        controller.ZoomBy(1.0);
        DeepView displayed = controller.ExactView!.Value;
        DeepView clicked = displayed.Pan(0.25, -0.5);

        // The second double-click arrives while the first one still renders.
        controller.CenterOn(clicked, 2.5);
        controller.CenterOn(clicked, 2.5);
        Assert.AreEqual(displayed.Log10Zoom + 2 * Math.Log10(2.5), controller.ExactView!.Value.Log10Zoom, 1e-12);
        AssertSameCenter(clicked, controller.ExactView.Value);

        // A deeper request uses more fraction bits than the displayed frame.
        controller.ZoomBy(1e200);
        double requested = controller.ExactView.Value.Log10Zoom;
        controller.CenterOn(clicked, 1.0);
        Assert.AreEqual(requested, controller.ExactView.Value.Log10Zoom);
        AssertSameCenter(clicked, controller.ExactView.Value);

        // After a reset, a click in the old frame must not bring the deep zoom back.
        controller.ResetView();
        controller.CenterOn(clicked, 1.0);
        Assert.IsNull(controller.ExactView);
        Assert.AreEqual(controller.CurrentFractal.DefaultZoom, controller.Zoom);
        Assert.AreEqual(clicked.ApproximateX, controller.CenterX);

        static void AssertSameCenter(DeepView expected, DeepView actual)
        {
            int bits = Math.Max(expected.FractionBits, actual.FractionBits);
            Assert.AreEqual(expected.X << (bits - expected.FractionBits), actual.X << (bits - actual.FractionBits));
            Assert.AreEqual(expected.Y << (bits - expected.FractionBits), actual.Y << (bits - actual.FractionBits));
        }
    }

    [TestMethod]
    public void AutoPrecisionSelectsPerturbationBeyondFp64()
    {
        Assert.AreEqual(ComputePrecision.FP64, MandelbrotCompute.ResolvePrecision(1024, 1024, -0.75, 0.1, 1e12, PrecisionMode.Auto));
        Assert.AreEqual(ComputePrecision.Perturbation, MandelbrotCompute.ResolvePrecision(1024, 1024, -0.75, 0.1, 1e16, PrecisionMode.Auto));
        Assert.AreEqual(ComputePrecision.FP64, MandelbrotCompute.ResolvePrecision(1024, 1024, -0.75, 0.1, 1e45, PrecisionMode.ForceFP64));
        Assert.IsTrue(DeepView.TryParse("-2.000000000000000000000000000000000000000001", "0", "1e45", out DeepView exact));
        Assert.IsTrue(exact.X < DeepView.FromDouble(-2, 0, 1e45).X);
        Assert.AreEqual(45.0, exact.Log10Zoom, 1e-12);
    }

    [TestMethod]
    [TestCategory("GPU")]
    public void RebasedOrbitsMatchDirectEvaluationAndRetiredReferencesAreReclaimed()
    {
        GpuTestRunner.Run((gl, _, _) =>
        {
            const int width = 19;
            const int height = 13;
            const int iterations = 48;
            using var compute = new MandelbrotCompute(gl, width, height)
            {
                CenterX = 1.5,
                Zoom = 1.2,
                JuliaConstantX = 0,
                JuliaConstantY = 0,
                MaxIterations = iterations,
                CurrentPrecisionMode = PrecisionMode.ForcePerturbation
            };
            foreach (FractalKind kind in new[] { FractalKind.Mandelbrot, FractalKind.Julia })
            {
                compute.FractalType = kind;
                HeightFieldFrame frame = Complete(compute);
                float[] pixels = GpuTestRunner.ReadHeightTexture(gl, frame.TextureHandle, width, height);
                float[] expected = CpuFractalReference.Compute(kind, width, height, 1.5, 0, 1.2, iterations, true, 0, 0).Heights;
                Assert.IsTrue(expected.Contains(0f));
                Assert.IsTrue(expected.Any(value => value > 0f));
                for (int i = 0; i < pixels.Length; i++)
                    Assert.AreEqual(expected[i], pixels[i], 0.0005, $"{kind} pixel {i}");
            }

            compute.FractalType = FractalKind.Mandelbrot;
            compute.CenterX = -2;
            compute.Zoom = 1e45;
            compute.Resize(256, 256);
            compute.MaxIterations = 256;
            compute.BeginCompute();
            var timeout = Stopwatch.StartNew();
            while (compute.GlobalOutstandingDispatches == 0 && timeout.ElapsedMilliseconds < 3000)
                compute.StepCompute();
            Assert.IsTrue(compute.GlobalOutstandingDispatches > 0);

            compute.FractalType = FractalKind.BurningShip;
            compute.CenterX = 0;
            compute.Zoom = 1;
            compute.Resize(32, 32);
            compute.MaxIterations = iterations;
            HeightFieldFrame latest = Complete(compute);
            Assert.AreEqual(FractalKind.BurningShip, latest.FractalType);
            Assert.AreEqual(ComputePrecision.FP64, compute.LastDispatchPrecision);
            StringAssert.Contains(latest.PrecisionMode, "fallback");
            Assert.AreEqual(0, compute.GlobalOutstandingDispatches);
            Assert.IsTrue(compute.PeakLiveSurfaceBytes <= compute.ResourceLimits.MaxLiveSurfaceBytes);
            Assert.AreEqual(GLEnum.NoError, gl.GetError());
        });
    }

    [TestMethod]
    [TestCategory("GPU")]
    public void AppLoadsPansAndSavesAnExactBookmark()
    {
        string path = Path.GetTempFileName();
        string dispatchLog = $"{path}.dispatch.log";
        try
        {
            var bookmark = new ViewBookmark(1, "Deep edge", DateTime.UnixEpoch, FractalKind.Mandelbrot,
                -2, 0, 1e45, 32, false, 1, 0, 0, 0,
                PrecisionMode.Auto, 0, 0, 3, 0, 0, 0, true,
                CenterXExact: "-2", CenterYExact: "0", ZoomExact: "1e45");
            BookmarkStore.Save(path, bookmark);
            GpuTestRunner.Run((gl, window, _) =>
            {
                using var app = new MandelbrotApp { BookmarkFilePathOverride = path, DispatchBreadcrumbPathOverride = dispatchLog };
                app.InitializeHeadless(gl, window);
                app.DispatchTestCommand(Key.F9);
                HeightFieldFrame initial = PumpApp(app, 0);
                StringAssert.Contains(initial.PrecisionMode, "Perturbation");
                Assert.AreEqual("1e+45x", app.GetHudSnapshot().ExactZoomLabel);

                app.SetSyntheticHeldKey(Key.D, true);
                app.StepHeadlessFrame(1.0 / 60);
                app.SetSyntheticHeldKey(Key.D, false);
                HeightFieldFrame moved = PumpApp(app, initial.JobId);
                Assert.IsTrue(moved.ExactView!.Value.X > initial.ExactView!.Value.X);
                Assert.AreEqual(initial.CenterX, moved.CenterX);

                app.QueueTestTerrainPick(new Vector2(window.Size.X * 0.6f, window.Size.Y * 0.45f), zoomFactor: 2);
                HeightFieldFrame picked = PumpApp(app, moved.JobId);
                Assert.AreEqual(moved.ExactView.Value.Log10Zoom + Math.Log10(2), picked.ExactView!.Value.Log10Zoom, 1e-12);
                // Zooming adds fraction bits, so the integers are compared at a common scale.
                DeepView beforePick = moved.ExactView.Value;
                DeepView afterPick = picked.ExactView.Value;
                Assert.IsTrue((afterPick.X << beforePick.FractionBits) > (beforePick.X << afterPick.FractionBits), "A click right of center must find a larger real part.");
                Assert.IsTrue((afterPick.Y << beforePick.FractionBits) > (beforePick.Y << afterPick.FractionBits), "A click above center must find a larger imaginary part.");

                // Two double-clicks before a new image is ready must both count.
                var point = new Vector2(window.Size.X * 0.45f, window.Size.Y * 0.55f);
                app.QueueTestTerrainPick(point, zoomFactor: 2);
                app.StepHeadlessFrame(1.0 / 60);
                app.QueueTestTerrainPick(point, zoomFactor: 2);
                app.StepHeadlessFrame(1.0 / 60);
                double pickedTwice = picked.ExactView.Value.Log10Zoom + Math.Log10(4);
                do
                {
                    picked = PumpApp(app, picked.JobId);
                } while (app.GetHudSnapshot().IsComputing);
                Assert.AreEqual(pickedTwice, picked.ExactView!.Value.Log10Zoom, 1e-12);

                app.DispatchTestCommand(Key.B);
                ViewBookmark saved = BookmarkStore.LoadAll(path)[^1];
                Assert.AreEqual(picked.ExactView.Value.ExactX, saved.CenterXExact);
                Assert.AreEqual(picked.ExactView.Value.ExactZoom, saved.ZoomExact);
                Assert.AreEqual(GLEnum.NoError, gl.GetError());
            });
        }
        finally
        {
            File.Delete(path);
            File.Delete(dispatchLog);
        }
    }

    [TestMethod]
    [TestCategory("GPU")]
    public void VisualSettingsDoNotRestartAFinishedPerturbationRender()
    {
        string path = Path.GetTempFileName();
        string dispatchLog = $"{path}.dispatch.log";
        try
        {
            BookmarkStore.Save(path, new ViewBookmark(1, "Deep edge", DateTime.UnixEpoch, FractalKind.Mandelbrot,
                -2, 0, 1e45, 32, false, 1, 0, 0, 0,
                PrecisionMode.Auto, 0, 0, 3, 0, 0, 0, true,
                CenterXExact: "-2", CenterYExact: "0", ZoomExact: "1e45"));
            GpuTestRunner.Run((gl, window, _) =>
            {
                using var app = new MandelbrotApp { BookmarkFilePathOverride = path, DispatchBreadcrumbPathOverride = dispatchLog };
                app.InitializeHeadless(gl, window);
                app.DispatchTestCommand(Key.F9);
                ulong finished = PumpApp(app, 0).JobId;
                Assert.AreEqual("AUTO: Perturbation", app.GetHudSnapshot().PrecisionStatus);

                VisualSettings trap = VisualSettings.Default with { ColoringMode = ColoringMode.OrbitTrap };
                foreach (VisualSettings settings in new[] { trap, trap with { LightAzimuthDegrees = 45f }, trap with { ToneMapping = ToneMappingMode.AcesFilmic } })
                {
                    app.SetVisualSettings(settings);
                    app.StepHeadlessFrame(1.0 / 60);
                    Assert.IsFalse(app.GetHudSnapshot().IsComputing);
                    Assert.AreEqual(finished, app.CurrentDisplayedFrame!.JobId);
                    StringAssert.Contains(app.GetHudSnapshot().PrecisionStatus, "basic coloring");
                }

                app.SetVisualSettings(VisualSettings.Default);
                app.StepHeadlessFrame(1.0 / 60);
                Assert.AreEqual("AUTO: Perturbation", app.GetHudSnapshot().PrecisionStatus);

                // Other precisions can deliver the data and still need a new render.
                app.DispatchTestCommand(Key.R);
                PumpUntilSettled(app);
                app.SetVisualSettings(trap);
                PumpUntilSettled(app);
                Assert.AreNotEqual(0u, app.CurrentDisplayedFrame!.AuxTextureHandle);
                Assert.AreEqual(GLEnum.NoError, gl.GetError());
            });
        }
        finally
        {
            File.Delete(path);
            File.Delete(dispatchLog);
        }
    }

    private static void PumpUntilSettled(MandelbrotApp app)
    {
        var timeout = Stopwatch.StartNew();
        do
        {
            app.StepHeadlessFrame(1.0 / 60);
            if (!app.GetHudSnapshot().IsComputing && app.CurrentDisplayedFrame is { IsComplete: true })
                return;
            Thread.Sleep(0);
        } while (timeout.Elapsed < TimeSpan.FromSeconds(15));

        throw new TimeoutException("App did not finish rendering.");
    }

    private static HeightFieldFrame PumpApp(MandelbrotApp app, ulong previousId)
    {
        var timeout = Stopwatch.StartNew();
        do
        {
            app.StepHeadlessFrame(1.0 / 60);
            if (app.CurrentDisplayedFrame is { IsComplete: true, ExactView: not null } frame && frame.JobId != previousId)
                return frame;
            Thread.Sleep(0);
        } while (timeout.Elapsed < TimeSpan.FromSeconds(15));

        throw new TimeoutException("App did not publish the requested exact view.");
    }

    [TestMethod]
    [TestCategory("GPU")]
    public void PerturbationDistinguishesAdjacentPixelsAtExtremeZoomAndResumesSplitPasses()
    {
        GpuTestRunner.Run((gl, _, _) =>
        {
            const int width = 17;
            const int height = 9;
            using var compute = new MandelbrotCompute(gl, width, height)
            {
                CenterX = -2,
                CenterY = 0,
                MaxIterations = 96,
                EnableAuxiliaryFeatures = true
            };
            foreach (double zoom in new[] { 1e16, 1e45 })
            {
                compute.Zoom = zoom;
                HeightFieldFrame frame = Complete(compute);
                float[] pixels = GpuTestRunner.ReadHeightTexture(gl, frame.TextureHandle, width, height);
                Assert.AreEqual(ComputePrecision.Perturbation, compute.LastDispatchPrecision);
                Assert.AreEqual(0u, frame.AuxTextureHandle);
                Assert.IsTrue(pixels[height / 2 * width + (width / 2 - 1)] > 0, $"Left of -2 should escape at {zoom:G}.");
                Assert.AreEqual(0f, pixels[height / 2 * width + (width / 2 + 1)], $"Right of -2 should remain bounded at {zoom:G}.");

                compute.MaxPassWorkUnits = width * height * 8L * MandelbrotCompute.GetPrecisionWeight(ComputePrecision.Perturbation);
                HeightFieldFrame split = Complete(compute);
                Assert.IsTrue(compute.LastPassesPerTile > 1);
                CollectionAssert.AreEqual(pixels, GpuTestRunner.ReadHeightTexture(gl, split.TextureHandle, width, height));
                compute.MaxPassWorkUnits = MandelbrotCompute.DefaultMaxPassWorkUnits;
            }

            compute.Zoom = double.MaxValue;
            compute.ExactView = DeepView.FromDouble(-2, 0, 1e30).ZoomBy(1e290);
            HeightFieldFrame extended = Complete(compute);
            float[] extendedPixels = GpuTestRunner.ReadHeightTexture(gl, extended.TextureHandle, width, height);
            Assert.IsTrue(extendedPixels[height / 2 * width + (width / 2 - 1)] > 0);
            Assert.AreEqual(0f, extendedPixels[height / 2 * width + (width / 2 + 1)]);

            compute.FractalType = FractalKind.Julia;
            compute.CenterX = 2;
            compute.JuliaConstantX = -2;
            compute.JuliaConstantY = 0;
            compute.ExactView = null;
            compute.Zoom = 1e45;
            HeightFieldFrame julia = Complete(compute);
            float[] juliaPixels = GpuTestRunner.ReadHeightTexture(gl, julia.TextureHandle, width, height);
            Assert.AreEqual(0f, juliaPixels[height / 2 * width + (width / 2 - 1)]);
            Assert.IsTrue(juliaPixels[height / 2 * width + (width / 2 + 1)] > 0);
            Assert.AreEqual(GLEnum.NoError, gl.GetError());
            Assert.IsTrue(compute.PeakLiveSurfaceBytes <= compute.ResourceLimits.MaxLiveSurfaceBytes);
        });
    }

    [TestMethod]
    [TestCategory("GPU")]
    public void OrdinaryAndExtendedKernelsGiveTheSameImage()
    {
        GpuTestRunner.Run((gl, _, _) =>
        {
            const int size = 96;
            // i is a branch point of both sets, so there is detail at every zoom and its coordinates are exact.
            using var compute = new MandelbrotCompute(gl, size, size)
            {
                CenterX = 0,
                CenterY = 1,
                JuliaConstantX = 0,
                JuliaConstantY = 1,
                MaxIterations = 2048
            };
            foreach (FractalKind kind in new[] { FractalKind.Mandelbrot, FractalKind.Julia })
            {
                foreach (double zoom in new[] { 1e16, 1e45, 1e150 })
                {
                    compute.FractalType = kind;
                    compute.Zoom = zoom;
                    compute.ForceExtendedRange = false;
                    float[] ordinary = GpuTestRunner.ReadHeightTexture(gl, Complete(compute).TextureHandle, size, size);
                    compute.ForceExtendedRange = true;
                    float[] extended = GpuTestRunner.ReadHeightTexture(gl, Complete(compute).TextureHandle, size, size);

                    Assert.IsTrue(ordinary.Min() > 0f && ordinary.Max() - ordinary.Min() > 0.01f, $"{kind} at {zoom:G} should have detail.");
                    for (int i = 0; i < ordinary.Length; i++)
                        Assert.AreEqual(extended[i], ordinary[i], 1e-5, $"{kind} at {zoom:G}, pixel {i}");
                }
            }
            Assert.AreEqual(GLEnum.NoError, gl.GetError());
        });
    }

    [TestMethod]
    public void ReferenceOrbitExtendsLikeOneComputedAtOnceAndKnowsWhichViewsItServes()
    {
        Assert.IsTrue(DeepView.TryParse("0", "1", "1e20", out DeepView view));
        foreach (FractalKind kind in new[] { FractalKind.Mandelbrot, FractalKind.Julia })
        {
            foreach (bool extendedRange in new[] { false, true })
            {
                // i never escapes, so the orbit stops at the limit and has to continue from there.
                var stepped = new PerturbationOrbit(view, kind, 0, 1, 6000, extendedRange);
                Assert.IsTrue(stepped.Advance(double.PositiveInfinity, 2048));
                Assert.AreEqual(2049, stepped.PrimaryCount);
                Assert.IsTrue(stepped.CanServe(6000));
                Assert.IsFalse(stepped.CanServe(6001));
                Assert.IsTrue(stepped.Advance(double.PositiveInfinity, 3000));
                var direct = new PerturbationOrbit(view, kind, 0, 1, 6000, extendedRange);
                Assert.IsTrue(direct.Advance(double.PositiveInfinity, 3000));
                Assert.AreEqual(direct.PrimaryCount, stepped.PrimaryCount);
                Assert.AreEqual(direct.SecondaryCount, stepped.SecondaryCount);
                Assert.AreEqual(kind == FractalKind.Julia ? 3001 : 0, stepped.SecondaryCount);
                CollectionAssert.AreEqual(direct.Samples, stepped.Samples, $"{kind}, extended range {extendedRange}");

                // The offset is in the units of the view scale: plain for the ordinary kernel, relative to 2^-ZoomExponent otherwise.
                DeepView moved = view.Pan(6, -4);
                Assert.IsTrue(stepped.TryMeasureOffset(moved, kind, 0, 1, extendedRange, 3000, out double offsetX, out double offsetY));
                double unit = extendedRange ? 1.0 : Math.ScaleB(1.0, -moved.ZoomExponent);
                Assert.AreEqual(6 / moved.ZoomMantissa * unit, offsetX, 1e-12 * unit);
                Assert.AreEqual(-4 / moved.ZoomMantissa * unit, offsetY, 1e-12 * unit);

                Assert.IsFalse(stepped.TryMeasureOffset(moved, FractalKind.BurningShip, 0, 1, extendedRange, 3000, out _, out _));
                Assert.IsFalse(stepped.TryMeasureOffset(moved, kind, 0, 1, !extendedRange, 3000, out _, out _));
                Assert.IsFalse(stepped.TryMeasureOffset(moved, kind, 0, 1, extendedRange, 6001, out _, out _));
                Assert.IsFalse(stepped.TryMeasureOffset(view.Pan(34, 0), kind, 0, 1, extendedRange, 3000, out _, out _));
                Assert.IsTrue(stepped.TryMeasureOffset(view.Pan(30, 0), kind, 0, 1, extendedRange, 3000, out _, out _));
                DeepView deeper = view.ZoomBy(Math.ScaleB(1.0, DeepView.GuardBits - PerturbationOrbit.MinReuseGuardBits + 1));
                Assert.IsFalse(stepped.TryMeasureOffset(deeper, kind, 0, 1, extendedRange, 3000, out _, out _));
                Assert.AreEqual(kind == FractalKind.Mandelbrot,
                    stepped.TryMeasureOffset(moved, kind, 1e-30, 1, extendedRange, 3000, out _, out _));
            }
        }

        // An orbit that escaped is complete for any limit.
        Assert.IsTrue(DeepView.TryParse("0.5", "0", "1e20", out DeepView outside));
        var escaped = new PerturbationOrbit(outside, FractalKind.Mandelbrot, 0, 0, 100, false);
        Assert.IsTrue(escaped.Advance(double.PositiveInfinity, 100));
        Assert.IsTrue(escaped.PrimaryCount < 100);
        Assert.IsTrue(escaped.CanServe(PerturbationOrbit.MaxIterations));
    }

    [TestMethod]
    [TestCategory("GPU")]
    public void NavigationReusesTheReferenceOrbitAndMatchesANewOne()
    {
        GpuTestRunner.Run((gl, _, _) =>
        {
            const int size = 128;
            foreach (FractalKind kind in new[] { FractalKind.Mandelbrot, FractalKind.Julia })
            {
                // 1e170 needs the scaled kernel. i is a branch point of both sets, so views around it show detail
                // at every zoom, and its orbits never escape.
                foreach (string zoom in new[] { "1e20", "1e170" })
                {
                    Assert.IsTrue(DeepView.TryParse("0", "1", zoom, out DeepView branchPoint));
                    using var compute = new MandelbrotCompute(gl, size, size)
                    {
                        FractalType = kind,
                        JuliaConstantX = 0,
                        JuliaConstantY = 1,
                        MaxIterations = 2048,
                        CurrentPrecisionMode = PrecisionMode.ForcePerturbation
                    };

                    // The orbit starts at i. Panning half a view height keeps i in view, and a higher limit extends the orbit.
                    SetView(compute, branchPoint);
                    Complete(compute);
                    Assert.AreEqual(ComputePrecision.Perturbation, compute.LastDispatchPrecision);
                    SetView(compute, branchPoint.Pan(1, 0));
                    float[] panned = Read(compute);
                    compute.MaxIterations = 3000;
                    float[] extended = Read(compute);
                    Assert.AreEqual(1, compute.ReferenceOrbitsCreated, $"{kind} at {zoom} must keep its orbit while navigating.");
                    AssertBufferMatchesNewOrbit(compute, branchPoint, kind, NeedsScaledKernel(zoom), 3000);

                    // From an orbit half a view height away, a double-click on i zooms in 16 times. The orbit then
                    // lies 8 half view heights from the new center.
                    DeepView beside = branchPoint.Pan(1, 0);
                    compute.ReuseReferenceOrbits = false;
                    compute.MaxIterations = 2048;
                    float[] freshPanned = Read(compute);
                    compute.MaxIterations = 3000;
                    float[] freshExtended = Read(compute);
                    compute.ReuseReferenceOrbits = true;
                    compute.MaxIterations = 2048;
                    SetView(compute, beside.ZoomBy(16).CenteredOn(branchPoint));
                    int created = compute.ReferenceOrbitsCreated;
                    float[] zoomed = Read(compute);
                    Assert.AreEqual(created, compute.ReferenceOrbitsCreated, $"{kind} at {zoom} must reuse the orbit after the zoom.");
                    compute.ReuseReferenceOrbits = false;
                    float[] freshZoomed = Read(compute);

                    AssertSameImage(freshPanned, panned, $"{kind} at {zoom} after panning");
                    AssertSameImage(freshExtended, extended, $"{kind} at {zoom} with more iterations");
                    AssertSameImage(freshZoomed, zoomed, $"{kind} at {zoom} after zooming");

                    // Too far away or too deep for the orbit's precision: a new orbit is made.
                    compute.ReuseReferenceOrbits = true;
                    created = compute.ReferenceOrbitsCreated;
                    SetView(compute, compute.ExactView!.Value.Pan(40, 0));
                    Complete(compute);
                    Assert.AreEqual(created + 1, compute.ReferenceOrbitsCreated, $"{kind} at {zoom} far away");
                    SetView(compute, compute.ExactView!.Value.ZoomBy(Math.ScaleB(1.0, PerturbationOrbit.MinReuseGuardBits + 8)));
                    Complete(compute);
                    Assert.AreEqual(created + 2, compute.ReferenceOrbitsCreated, $"{kind} at {zoom} deeper");
                    if (kind == FractalKind.Julia)
                    {
                        compute.JuliaConstantX = 1e-30;
                        Complete(compute);
                        Assert.AreEqual(created + 3, compute.ReferenceOrbitsCreated, "Another Julia constant needs its own orbit.");
                    }
                    Assert.AreEqual(GLEnum.NoError, gl.GetError());
                }
            }

            float[] Read(MandelbrotCompute compute) =>
                GpuTestRunner.ReadHeightTexture(gl, Complete(compute).TextureHandle, size, size);
        });

        static bool NeedsScaledKernel(string zoom) => zoom == "1e170";

        static void SetView(MandelbrotCompute compute, DeepView view)
        {
            compute.ExactView = view;
            compute.CenterX = view.ApproximateX;
            compute.CenterY = view.ApproximateY;
            compute.Zoom = view.ApproximateZoom;
        }

        static void AssertBufferMatchesNewOrbit(MandelbrotCompute compute, DeepView center, FractalKind kind, bool extendedRange, int iterations)
        {
            (ReferenceSample[] samples, int primary, int secondary, int stride) = compute.ReadReferenceBuffer();
            var expected = new PerturbationOrbit(center, kind, 0, 1, stride - 1, extendedRange);
            Assert.IsTrue(expected.Advance(double.PositiveInfinity, iterations));
            Assert.AreEqual(iterations + 1, primary);
            Assert.AreEqual(expected.SecondaryCount, secondary);
            for (int i = 0; i < primary; i++)
                Assert.AreEqual(expected.Samples[i], samples[i], $"{kind} primary sample {i}");
            for (int i = stride; i < stride + secondary; i++)
                Assert.AreEqual(expected.Samples[i], samples[i], $"{kind} secondary sample {i - stride}");
        }

        static void AssertSameImage(float[] expected, float[] actual, string label)
        {
            Assert.IsTrue(expected.Max() - expected.Min() > 0.01f, $"{label} should have detail.");
            int differing = 0;
            double largest = 0;
            for (int i = 0; i < expected.Length; i++)
            {
                double difference = Math.Abs(expected[i] - actual[i]);
                largest = Math.Max(largest, difference);
                if (difference > 1e-4)
                    differing++;
            }
            Console.WriteLine($"[Reuse] {label}: range {expected.Min():G5}..{expected.Max():G5}, largest difference {largest:G3}, {differing} of {expected.Length} pixels above 1e-4");
            Assert.IsTrue(differing <= expected.Length / 1000, $"{label}: {differing} pixels differ by more than 1e-4 (largest {largest:G3}).");
        }
    }

    [TestMethod]
    [TestCategory("GPU")]
    public void PreviewWaitsUntilADetailedViewHasSomethingToShow()
    {
        GpuTestRunner.Run((gl, _, _) =>
        {
            // At 1.515e11 the escape iterations spread widely, so stopping soon after the first escape would show a dark preview.
            foreach ((string zoom, PrecisionMode mode, ComputePrecision precision) in new[]
            {
                ("1.515e11", PrecisionMode.ForceFP64, ComputePrecision.FP64),
                ("1e12", PrecisionMode.Auto, ComputePrecision.FP64),
                ("1e13", PrecisionMode.Auto, ComputePrecision.Perturbation)
            })
            {
                Assert.IsTrue(DeepView.TryParse("-0.743643887037151", "0.13182590420533", zoom, out DeepView view));
                using var compute = new MandelbrotCompute(gl, 384, 384)
                {
                    CenterX = view.ApproximateX,
                    CenterY = view.ApproximateY,
                    Zoom = view.ApproximateZoom,
                    ExactView = view,
                    MaxIterations = MandelbrotApp.CalculateAutoIterations(view.ApproximateZoom, 256),
                    EnableCoarsePreview = true,
                    CurrentPrecisionMode = mode
                };

                compute.BeginCompute();
                HeightFieldFrame preview = NextFrame(compute);
                Assert.AreEqual(precision, compute.LastDispatchPrecision);
                Assert.IsTrue(preview.IsPreview);
                float[] heights = GpuTestRunner.ReadHeightTexture(gl, preview.TextureHandle, preview.Width, preview.Height);
                Assert.IsTrue(heights.Count(value => value > 0f) > heights.Length * 0.8, $"The preview at {zoom} should show the view.");
                Assert.IsTrue(preview.MaxIterations > Math.Pow(2, heights.Where(value => value > 0f).Min()) - 1);

                Assert.IsTrue(NextFrame(compute).IsComplete);
                Assert.AreEqual(GLEnum.NoError, gl.GetError());
            }
        });
    }

    [TestMethod]
    [TestCategory("GPU")]
    public void PreviewWithoutEscapedPixelsLeavesTheImageInPlace()
    {
        GpuTestRunner.Run((gl, _, _) =>
        {
            using var compute = new MandelbrotCompute(gl, 384, 384) { EnableCoarsePreview = true };
            HeightFieldFrame before = Complete(compute);

            // Every pixel in this view is interior, which perturbation only knows at the iteration limit.
            compute.CenterX = -0.1;
            compute.Zoom = 1e13;
            compute.MaxIterations = 4096;
            compute.PreviewTimeoutMs = 0;
            compute.BeginCompute();
            var timeout = Stopwatch.StartNew();
            HeightFieldFrame? next;
            while ((next = compute.StepCompute()) == null && timeout.Elapsed < TimeSpan.FromSeconds(15))
                Assert.AreEqual(before.TextureHandle, compute.PublishedFrame!.TextureHandle);
            Assert.IsTrue(next is { IsComplete: true, IsPreview: false });

            // With enough time, the preview reaches the limit and shows the interior.
            compute.PreviewTimeoutMs = 15_000;
            compute.BeginCompute();
            HeightFieldFrame preview = NextFrame(compute);
            Assert.IsTrue(preview.IsPreview);
            Assert.AreEqual(4096, preview.MaxIterations);
            Assert.IsTrue(GpuTestRunner.ReadHeightTexture(gl, preview.TextureHandle, preview.Width, preview.Height).All(value => value == 0f));
            Assert.IsTrue(NextFrame(compute).IsComplete);
            Assert.AreEqual(GLEnum.NoError, gl.GetError());
        });
    }

    [TestMethod]
    [TestCategory("GPU")]
    public void ParallelTilesWithSeveralPassesMatchASinglePass()
    {
        GpuTestRunner.Run((gl, _, _) =>
        {
            const int width = 173;
            const int height = 141;
            const int iterations = 600;
            using var compute = new MandelbrotCompute(gl, width, height) { CenterX = -0.745, CenterY = 0.105, Zoom = 180, MaxIterations = iterations };
            foreach ((PrecisionMode mode, ComputePrecision precision, bool aux) in new[]
            {
                (PrecisionMode.ForceFP32, ComputePrecision.FP32, true),
                (PrecisionMode.ForceDF64, ComputePrecision.DF64, true),
                (PrecisionMode.ForceFP64, ComputePrecision.FP64, true),
                (PrecisionMode.ForcePerturbation, ComputePrecision.Perturbation, false)
            })
            {
                compute.CurrentPrecisionMode = mode;
                compute.EnableAuxiliaryFeatures = aux;
                compute.MaxPassWorkUnits = long.MaxValue / 64;
                HeightFieldFrame whole = Complete(compute);
                Assert.AreEqual(1, compute.PlanDispatch().TotalPasses);
                float[] expected = GpuTestRunner.ReadHeightTexture(gl, whole.TextureHandle, width, height);
                (uint Min, uint Max) expectedBounds = GpuTestRunner.ReadMinMax(gl, whole.BoundsBufferHandle);
                byte[] expectedAux = ReadAux(gl, whole, aux);

                // More tiles than can be open at once, each with several passes.
                compute.MaxPassWorkUnits = 32L * 32L * 64L * MandelbrotCompute.GetPrecisionWeight(precision);
                DispatchPlan plan = compute.PlanDispatch();
                Assert.IsTrue(plan.TileCount > 12 && plan.PassesPerTile > 4);
                HeightFieldFrame split = Complete(compute);
                CollectionAssert.AreEqual(expected, GpuTestRunner.ReadHeightTexture(gl, split.TextureHandle, width, height), $"{precision} heights");
                Assert.AreEqual(expectedBounds, GpuTestRunner.ReadMinMax(gl, split.BoundsBufferHandle), $"{precision} bounds");
                CollectionAssert.AreEqual(expectedAux, ReadAux(gl, split, aux), $"{precision} auxiliary data");
                Assert.IsTrue(compute.PeakGlobalOutstandingDispatches is > 1 and <= MandelbrotCompute.MaxGlobalOutstandingDispatches);
            }
            Assert.AreEqual(GLEnum.NoError, gl.GetError());
        });

        static unsafe byte[] ReadAux(GL gl, HeightFieldFrame frame, bool expected)
        {
            Assert.AreEqual(expected, frame.AuxTextureHandle != 0);
            if (!expected)
                return [];

            byte[] pixels = new byte[frame.Width * frame.Height * 4];
            gl.BindTexture(TextureTarget.Texture2D, frame.AuxTextureHandle);
            fixed (byte* ptr = pixels)
                gl.GetTexImage(TextureTarget.Texture2D, 0, PixelFormat.Rgba, PixelType.UnsignedByte, ptr);
            gl.BindTexture(TextureTarget.Texture2D, 0);
            return pixels;
        }
    }

    private static HeightFieldFrame NextFrame(MandelbrotCompute compute)
    {
        var timeout = Stopwatch.StartNew();
        do
        {
            if (compute.StepCompute() is { } frame)
                return frame;
            Thread.Sleep(0);
        } while (timeout.Elapsed < TimeSpan.FromSeconds(30));

        throw new TimeoutException("The job did not publish a frame.");
    }

    private static HeightFieldFrame Complete(MandelbrotCompute compute)
    {
        compute.BeginCompute();
        var timeout = Stopwatch.StartNew();
        do
        {
            if (compute.StepCompute() is { IsComplete: true } frame)
                return frame;
            Thread.Sleep(0);
        } while (timeout.Elapsed < TimeSpan.FromSeconds(15));

        throw new TimeoutException("Perturbation job did not publish a completed frame.");
    }
}
