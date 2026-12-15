using System.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SilkKey = Silk.NET.Input.Key;
using WpfKey = System.Windows.Input.Key;

namespace MandelbrotGpu.Tests;

[TestClass]
public sealed class ComputeAndIterationTests
{
    [TestMethod]
    public void CalculateDispatchPlan_InteractiveFp32_UsesSingleTile()
    {
        DispatchPlan plan = MandelbrotCompute.CalculateDispatchPlan(
            width: 768,
            height: 768,
            maxIterations: 256,
            zoom: 1.0,
            precisionMode: PrecisionMode.Auto);

        Assert.IsTrue(plan.UseF32);
        Assert.AreEqual(1, plan.TileCount);
        Assert.AreEqual(768, plan.TileSize);
    }

    [TestMethod]
    public void CalculateDispatchPlan_DeepZoomAuto_SwitchesToFp64AndAlignedTiles()
    {
        DispatchPlan plan = MandelbrotCompute.CalculateDispatchPlan(
            width: 1536,
            height: 1536,
            maxIterations: 3200,
            centerX: -0.75,
            centerY: 0.13,
            zoom: 1_000_000.0,
            precisionMode: PrecisionMode.Auto);

        Assert.IsFalse(plan.UseF32);
        Assert.IsTrue(plan.TileCount > 1);
        Assert.IsTrue(plan.TileSize >= 32);
        Assert.AreEqual(0, plan.TileSize % 8);
    }

    [TestMethod]
    public void CalculateDispatchPlan_PrecisionOverrides_AreRespected()
    {
        DispatchPlan forcedF32 = MandelbrotCompute.CalculateDispatchPlan(
            width: 1024,
            height: 1024,
            maxIterations: 512,
            zoom: 10_000_000.0,
            precisionMode: PrecisionMode.ForceFP32);

        DispatchPlan forcedF64 = MandelbrotCompute.CalculateDispatchPlan(
            width: 1024,
            height: 1024,
            maxIterations: 512,
            zoom: 1.0,
            precisionMode: PrecisionMode.ForceFP64);

        Assert.IsTrue(forcedF32.UseF32);
        Assert.IsFalse(forcedF64.UseF32);
    }

    [TestMethod]
    public void CalculateDispatchPlan_Extreme50MillionIterationsFp64_ClampsTileSizeWithoutOverflow()
    {
        DispatchPlan plan = MandelbrotCompute.CalculateDispatchPlan(
            width: 4096,
            height: 4096,
            maxIterations: 50_000_000,
            zoom: 1_000_000.0,
            precisionMode: PrecisionMode.ForceFP64);

        Assert.IsFalse(plan.UseF32);
        Assert.AreEqual(32, plan.TileSize);
        Assert.IsTrue(plan.TileCount > 1);
        Assert.IsTrue(plan.PassesPerTile > 1);
        Assert.IsTrue(plan.IterationsPerPass >= 4);
        Assert.IsTrue(plan.MaxWorkUnitsPerPass <= MandelbrotCompute.DefaultMaxPassWorkUnits);
        Assert.IsTrue((long)plan.PassesPerTile * plan.IterationsPerPass >= 50_000_000L);
    }

    [TestMethod]
    public void CalculateDispatchPlan_AllSupportedResolutionsAndPrecisions_StayWithinPassWorkBound()
    {
        int[] resolutions = [512, 768, 1024, 1536, 2048, 3072, 4096];
        int[] iterationsList = [256, 3_200, 100_000, 50_000_000];

        foreach (int res in resolutions)
        {
            foreach (int iters in iterationsList)
            {
                foreach (PrecisionMode mode in new[] { PrecisionMode.ForceFP32, PrecisionMode.ForceFP64 })
                {
                    DispatchPlan plan = MandelbrotCompute.CalculateDispatchPlan(
                        width: res,
                        height: res,
                        maxIterations: iters,
                        zoom: 1_000_000.0,
                        precisionMode: mode);

                    Assert.IsTrue(plan.TileSize >= 8);
                    Assert.IsTrue(plan.TileCount >= 1);
                    Assert.IsTrue(plan.IterationsPerPass >= 1);
                    Assert.IsTrue(plan.PassesPerTile >= 1);
                    Assert.AreEqual(plan.TileCount * plan.PassesPerTile, plan.TotalPasses);
                    Assert.IsTrue(
                        plan.MaxWorkUnitsPerPass <= MandelbrotCompute.DefaultMaxPassWorkUnits,
                        $"Exceeded work bound at {res}x{res}, iters={iters}, mode={mode}: {plan.MaxWorkUnitsPerPass}");
                    Assert.IsTrue((long)plan.PassesPerTile * plan.IterationsPerPass >= iters);
                }
            }
        }
    }

    [TestMethod]
    public void CalculateDispatchPlan_NonDivisibleIterations_ProducesShortFinalPass()
    {
        // 100 iterations with work budget allowing 16 iterations per pass on a 32x32 FP64 tile -> 7 passes (6*16 + 4)
        DispatchPlan plan = MandelbrotCompute.CalculateDispatchPlan(
            width: 32,
            height: 32,
            maxIterations: 100,
            centerX: -0.75,
            centerY: 0.0,
            zoom: 1_000_000.0,
            precisionMode: PrecisionMode.ForceFP64,
            maxPassWorkUnits: 32L * 32L * 16L * 64L);

        Assert.AreEqual(1, plan.TileCount);
        Assert.AreEqual(16, plan.IterationsPerPass);
        Assert.AreEqual(7, plan.PassesPerTile);
        Assert.AreEqual(4, 100 - (plan.PassesPerTile - 1) * plan.IterationsPerPass);

        DispatchPlan max4k = MandelbrotCompute.CalculateDispatchPlan(
            width: 4096,
            height: 4096,
            maxIterations: 50_000_000,
            centerX: -0.75,
            centerY: 0.0,
            zoom: 1_000_000.0,
            precisionMode: PrecisionMode.ForceFP64);

        Assert.IsTrue(50_000_000 % max4k.IterationsPerPass > 0, "Expected short final pass at 50M FP64.");
    }

    [TestMethod]
    public void CalculateAutoIterations_IsMonotonicMultipleOf32AndClamped()
    {
        int atZoom1 = MandelbrotApp.CalculateAutoIterations(1.0, 256);
        int atZoom100 = MandelbrotApp.CalculateAutoIterations(100.0, 256);
        int atZoom1M = MandelbrotApp.CalculateAutoIterations(1_000_000.0, 256);
        int atZoom1T = MandelbrotApp.CalculateAutoIterations(1e12, 256);

        Assert.AreEqual(256, atZoom1);
        Assert.IsTrue(atZoom1 < atZoom100);
        Assert.IsTrue(atZoom100 < atZoom1M);
        Assert.IsTrue(atZoom1M < atZoom1T);

        foreach (int value in new[] { atZoom1, atZoom100, atZoom1M, atZoom1T })
        {
            Assert.AreEqual(0, value % 32);
            Assert.IsTrue(value >= 256 && value <= 50_000_000);
        }

        int minClamped = MandelbrotApp.CalculateAutoIterations(1.0, 32);
        int maxClamped = MandelbrotApp.CalculateAutoIterations(1.0, 60_000_000);
        Assert.IsTrue(minClamped >= 64);
        Assert.AreEqual(50_000_000, maxClamped);
    }

    [TestMethod]
    public void ShouldUseF32_PixelSpacingPolicy_CoversResolutionOffsetOnePixelAndOverrides()
    {
        // Default overview uses FP32
        Assert.IsTrue(MandelbrotCompute.ShouldUseF32(768, 768, -0.5, 0.0, 1.0, PrecisionMode.Auto));

        // Same center and zoom at different resolutions: 4096^2 crosses FP32 spacing threshold, 128^2 stays FP32
        Assert.IsFalse(MandelbrotCompute.ShouldUseF32(4096, 4096, -0.75, 0.0, 100_000.0, PrecisionMode.Auto));
        Assert.IsTrue(MandelbrotCompute.ShouldUseF32(128, 128, -0.75, 0.0, 100_000.0, PrecisionMode.Auto));

        // Near zero vs far from zero at identical zoom and resolution
        Assert.IsTrue(MandelbrotCompute.ShouldUseF32(1024, 1024, 0.0, 0.0, 10_000.0, PrecisionMode.Auto));
        Assert.IsFalse(MandelbrotCompute.ShouldUseF32(1024, 1024, 10.0, 0.0, 10_000.0, PrecisionMode.Auto));

        // One-pixel dimensions
        Assert.IsTrue(MandelbrotCompute.ShouldUseF32(1, 1, -0.5, 0.0, 1.0, PrecisionMode.Auto));
        Assert.IsFalse(MandelbrotCompute.ShouldUseF32(1, 1, 1.5, -0.07, 1e12, PrecisionMode.Auto));

        // Forced overrides
        Assert.IsTrue(MandelbrotCompute.ShouldUseF32(4096, 4096, -0.75, 0.0, 100_000.0, PrecisionMode.ForceFP32));
        Assert.IsFalse(MandelbrotCompute.ShouldUseF32(768, 768, -0.5, 0.0, 1.0, PrecisionMode.ForceFP64));
        Assert.IsFalse(MandelbrotCompute.ShouldUseF32(768, 768, -0.5, 0.0, 1.0, PrecisionMode.ForceDF64));
    }

    [TestMethod]
    public void ResolvePrecision_TransitionsSmoothlyFromFp32ToDf64ToFp64_AndEvaluatesLimitWarnings()
    {
        Assert.AreEqual(
            ComputePrecision.FP32,
            MandelbrotCompute.ResolvePrecision(1024, 1024, -0.5, 0.0, 1.0, PrecisionMode.Auto));

        // Preset 6 range (~2.5e6) sits comfortably inside DF64 precision range
        Assert.AreEqual(
            ComputePrecision.DF64,
            MandelbrotCompute.ResolvePrecision(1024, 1024, -0.743644786, 0.1318252536, 2_500_000.0, PrecisionMode.Auto));

        // Extreme zoom exceeds DF64 step margin and promotes cleanly to hardware FP64
        Assert.AreEqual(
            ComputePrecision.FP64,
            MandelbrotCompute.ResolvePrecision(1024, 1024, -0.743644786, 0.1318252536, 1e12, PrecisionMode.Auto));

        // Explicit ForceDF64 override & budget weight (8x vs FP32, 8x lighter than FP64)
        DispatchPlan df64Plan = MandelbrotCompute.CalculateDispatchPlan(
            1024,
            1024,
            maxIterations: 150,
            zoom: 1.0,
            precisionMode: PrecisionMode.ForceDF64,
            maxPassWorkUnits: 1024L * 1024L * 150L * 8L);
        Assert.AreEqual(ComputePrecision.DF64, df64Plan.Precision);
        Assert.AreEqual(1, df64Plan.TileCount);
        Assert.AreEqual(1024L * 1024L * 150L * 8L, df64Plan.MaxWorkUnitsPerPass);

        // SplitDouble preserves sum to double precision for normal complex coordinates
        const double original = -0.743643887037151;
        (float hi, float lo) = MandelbrotCompute.SplitDouble(original);
        Assert.AreEqual(original, (double)hi + lo, 1e-13);

        // Precision limit warnings
        PrecisionLimitStatus nominal = MandelbrotCompute.EvaluatePrecisionLimit(1024, 1024, -0.75, 0.0, 2_500_000.0, ComputePrecision.DF64);
        Assert.AreEqual(PrecisionWarningLevel.None, nominal.Level);

        PrecisionLimitStatus approaching = MandelbrotCompute.EvaluatePrecisionLimit(1024, 1024, -0.75, 0.0, 2e12, ComputePrecision.FP64);
        Assert.AreEqual(PrecisionWarningLevel.Approaching, approaching.Level);

        PrecisionLimitStatus reached = MandelbrotCompute.EvaluatePrecisionLimit(1024, 1024, -0.75, 0.0, 1e14, ComputePrecision.FP64);
        Assert.AreEqual(PrecisionWarningLevel.Reached, reached.Level);

        PrecisionLimitStatus forcedPast = MandelbrotCompute.EvaluatePrecisionLimit(1024, 1024, -0.75, 0.0, 1e12, ComputePrecision.DF64);
        Assert.AreEqual(PrecisionWarningLevel.Approaching, forcedPast.Level);
    }

    [TestMethod]
    public void IterationController_AutoIterationsOrderIndependenceAndBothInputPaths()
    {
        // Auto OFF -> preset 6 gives authored 3,200
        var offCtrl = new IterationController(FractalCatalog.Definitions);
        Assert.IsTrue(offCtrl.TryApplyFractalCommand(new AppCommand(SilkKey.Number6, false, InputSource.MainWindow), out _));
        Assert.IsFalse(offCtrl.AutoIterationsEnabled);
        Assert.AreEqual(3_200, offCtrl.MaxIterations);

        // U then 6 -> 5,856
        var uThen6 = new IterationController(FractalCatalog.Definitions);
        Assert.IsTrue(uThen6.TryApplyFractalCommand(new AppCommand(SilkKey.U, false, InputSource.MainWindow), out _));
        Assert.IsTrue(uThen6.TryApplyFractalCommand(new AppCommand(SilkKey.Number6, false, InputSource.MainWindow), out _));
        Assert.IsTrue(uThen6.AutoIterationsEnabled);
        Assert.AreEqual(5_856, uThen6.MaxIterations);

        // 6 then U -> 5,856
        var sixThenU = new IterationController(FractalCatalog.Definitions);
        Assert.IsTrue(sixThenU.TryApplyFractalCommand(new AppCommand(SilkKey.Number6, false, InputSource.MainWindow), out _));
        Assert.IsTrue(sixThenU.TryApplyFractalCommand(new AppCommand(SilkKey.U, false, InputSource.MainWindow), out _));
        Assert.IsTrue(sixThenU.AutoIterationsEnabled);
        Assert.AreEqual(5_856, sixThenU.MaxIterations);

        // Exercise R, T, zoom, and manual I/K through BOTH MainWindow and HUD input paths
        foreach (bool useHudPath in new[] { false, true })
        {
            var ctrl = new IterationController(FractalCatalog.Definitions);
            void Send(WpfKey wpfKey, SilkKey silkKey)
            {
                SilkKey key = silkKey;
                if (useHudPath)
                {
                    Assert.IsTrue(HotkeyBindings.TryMapHudKey(wpfKey, out key), $"Missing HUD mapping for {wpfKey}");
                }
                Assert.IsTrue(ctrl.TryApplyFractalCommand(
                    new AppCommand(key, false, useHudPath ? InputSource.Hud : InputSource.MainWindow),
                    out _));
            }

            Send(WpfKey.U, SilkKey.U);
            Assert.IsTrue(ctrl.AutoIterationsEnabled);

            // Cycle to Julia (T) -> lands on preset 1 (Zoom = 1.15, DefaultIterations = 384)
            Send(WpfKey.T, SilkKey.T);
            Assert.AreEqual(FractalKind.Julia, ctrl.CurrentFractal.Kind);
            Assert.AreEqual(IterationController.CalculateAutoIterations(ctrl.Zoom, ctrl.CurrentFractal.DefaultIterations), ctrl.MaxIterations);

            // Zoom in (+) updates Auto-Iterations
            int beforeZoom = ctrl.MaxIterations;
            Send(WpfKey.Add, SilkKey.KeypadAdd);
            Assert.IsTrue(ctrl.AutoIterationsEnabled);
            Assert.IsTrue(ctrl.MaxIterations >= beforeZoom);

            // Select preset 6, then Reset (R) -> derives from reset zoom + family default
            Send(WpfKey.D6, SilkKey.Number6);
            Send(WpfKey.R, SilkKey.R);
            Assert.AreEqual(0, ctrl.PresetIndex);
            Assert.AreEqual(IterationController.CalculateAutoIterations(ctrl.Zoom, ctrl.CurrentFractal.DefaultIterations), ctrl.MaxIterations);

            // Manual I turns Auto OFF and increases iterations
            int beforeManual = ctrl.MaxIterations;
            Send(WpfKey.I, SilkKey.I);
            Assert.IsFalse(ctrl.AutoIterationsEnabled);
            Assert.IsTrue(ctrl.MaxIterations > beforeManual);

            // Re-enable Auto, then manual K turns Auto OFF
            Send(WpfKey.U, SilkKey.U);
            Assert.IsTrue(ctrl.AutoIterationsEnabled);
            Send(WpfKey.K, SilkKey.K);
            Assert.IsFalse(ctrl.AutoIterationsEnabled);
        }
    }

    [TestMethod]
    public void AsyncMetricsTracker_IgnoresDelayedAndCancelledJobQueriesAndTracksLatencies()
    {
        var tracker = new AsyncMetricsTracker();
        long freq = Stopwatch.Frequency;

        // Start job 1, record partial GPU timing, then cancel with job 2 before job 1 publishes
        tracker.RecordPendingInput(1000);
        tracker.OnJobStarted(1, 1000);
        tracker.ApplyGpuTiming(new CompletedGpuTiming(1, GpuTimingCategory.Compute, 42.0));

        tracker.RecordPendingInput(2000);
        tracker.OnJobStarted(2, 2000);
        tracker.OnJobPublished(2, cpuSubmitMs: 1.5, cpuWaitMs: 0.2, gridBuildMs: 0.0, allocatedBytes: 128, nowTimestamp: 2000 + freq / 100);
        Assert.AreEqual(2UL, tracker.Latest.ComputeJobId);
        Assert.AreEqual(0.0, tracker.Latest.ComputeGpuMs, 1e-9);
        Assert.IsTrue(tracker.Latest.CompletionLatencyMs >= 9.0);

        // Delayed query from cancelled job 1 arrives -> MUST be ignored!
        Assert.IsFalse(tracker.ApplyGpuTiming(new CompletedGpuTiming(1, GpuTimingCategory.Compute, 99.0)));
        Assert.AreEqual(0.0, tracker.Latest.ComputeGpuMs, 1e-9);

        // First rendered frame for job 2 records FirstFrameLatencyMs once
        tracker.OnFrameRendered(2, drawCpuSubmitMs: 0.4, nowTimestamp: 2000 + freq / 50);
        double firstFrameMs = tracker.Latest.FirstFrameLatencyMs;
        Assert.IsTrue(firstFrameMs >= 19.0);

        // Second render does not overwrite FirstFrameLatencyMs
        tracker.OnFrameRendered(2, drawCpuSubmitMs: 0.3, nowTimestamp: 2000 + freq / 10);
        Assert.AreEqual(firstFrameMs, tracker.Latest.FirstFrameLatencyMs, 1e-6);

        // Delayed GPU timing for published job 2 arrives and updates ComputeGpuMs; draw query updates DrawGpuMs
        Assert.IsTrue(tracker.ApplyGpuTiming(new CompletedGpuTiming(2, GpuTimingCategory.Compute, 6.25)));
        Assert.IsTrue(tracker.ApplyGpuTiming(new CompletedGpuTiming(2, GpuTimingCategory.Draw, 1.75)));
        Assert.AreEqual(6.25, tracker.Latest.ComputeGpuMs, 1e-6);
        Assert.AreEqual(1.75, tracker.Latest.DrawGpuMs, 1e-6);
    }

    [TestMethod]
    public void PlanCoarsePreview_OnlyTriggersOnHeavyMultiPassJobsAndFitsSinglePass()
    {
        // Fast single-pass overview does not trigger coarse preview
        DispatchPlan fastPlan = MandelbrotCompute.CalculateDispatchPlan(768, 768, 256, -0.5, 0.0, 1.0, PrecisionMode.Auto);
        Assert.IsNull(MandelbrotCompute.PlanCoarsePreview(768, 768, 256, -0.5, 0.0, 1.0, PrecisionMode.Auto, fastPlan));

        // Heavy multi-pass FP64 job at 1024x1024 triggers a single-pass <= 192px preview
        DispatchPlan heavyPlan = MandelbrotCompute.CalculateDispatchPlan(1024, 1024, 16_384, -0.743644786, 0.1318252536, 2_500_000.0, PrecisionMode.ForceFP64);
        Assert.IsTrue(heavyPlan.TotalPasses > 1);

        CoarsePreviewPlan? preview = MandelbrotCompute.PlanCoarsePreview(
            1024,
            1024,
            16_384,
            -0.743644786,
            0.1318252536,
            2_500_000.0,
            PrecisionMode.ForceFP64,
            heavyPlan);

        Assert.IsNotNull(preview);
        Assert.AreEqual(192, preview.Value.Width);
        Assert.AreEqual(192, preview.Value.Height);
        Assert.AreEqual(1, preview.Value.Dispatch.TotalPasses);
        Assert.IsTrue(preview.Value.MaxIterations >= 64 && preview.Value.MaxIterations <= 4096);
    }

    [TestMethod]
    public void AsyncMetricsTracker_PreservesPreviewFirstFrameLatencyAcrossFinalPublication()
    {
        var tracker = new AsyncMetricsTracker();
        long freq = Stopwatch.Frequency;

        tracker.RecordPendingInput(1000);
        tracker.OnJobStarted(5, 1000);

        // Preview publishes quickly at +5ms and renders at +8ms
        tracker.OnPreviewPublished(5, 1000 + freq / 200);
        tracker.OnFrameRendered(5, drawCpuSubmitMs: 0.3, nowTimestamp: 1000 + (freq * 8) / 1000);
        double previewFirstFrameMs = tracker.Latest.FirstFrameLatencyMs;
        Assert.IsTrue(previewFirstFrameMs >= 7.5 && previewFirstFrameMs < 20.0);

        // Final full-resolution job finishes at +120ms and renders at +125ms
        tracker.OnJobPublished(5, cpuSubmitMs: 2.0, cpuWaitMs: 0.5, gridBuildMs: 0.0, allocatedBytes: 512, nowTimestamp: 1000 + (freq * 120) / 1000);
        tracker.OnFrameRendered(5, drawCpuSubmitMs: 0.4, nowTimestamp: 1000 + (freq * 125) / 1000);

        Assert.AreEqual(previewFirstFrameMs, tracker.Latest.FirstFrameLatencyMs, 1e-6);
        Assert.IsTrue(tracker.Latest.CompletionLatencyMs >= 119.0);
    }

    [TestMethod]
    public void IterationController_CenterOn_UpdatesCoordinatesZoomAndAutoIterations()
    {
        var ctrl = new IterationController(FractalCatalog.Definitions);
        Assert.AreEqual(0, ctrl.PresetIndex);

        ctrl.CenterOn(-0.745, 0.105, 180.0);
        Assert.IsNull(ctrl.PresetIndex);
        Assert.AreEqual(-0.745, ctrl.CenterX, 1e-12);
        Assert.AreEqual(0.105, ctrl.CenterY, 1e-12);
        Assert.AreEqual(180.0, ctrl.Zoom, 1e-9);
        Assert.AreEqual(256, ctrl.MaxIterations);

        ctrl.ToggleAutoIterations();
        Assert.IsTrue(ctrl.AutoIterationsEnabled);
        ctrl.CenterOn(-0.743643887, 0.131825904, 100.0);
        Assert.AreEqual(18_000.0, ctrl.Zoom, 1e-6);
        Assert.AreEqual(IterationController.CalculateAutoIterations(18_000.0, ctrl.CurrentFractal.DefaultIterations), ctrl.MaxIterations);

        // Space maps through HUD key table to SilkKey.Space
        Assert.IsTrue(HotkeyBindings.TryMapHudKey(WpfKey.Space, out SilkKey spaceKey));
        Assert.AreEqual(SilkKey.Space, spaceKey);
    }

    [TestMethod]
    public void IterationController_InteractiveJuliaControls_JumpCycleEditAnimateAndReset()
    {
        var ctrl = new IterationController(FractalCatalog.Definitions);
        Assert.AreEqual(FractalKind.Mandelbrot, ctrl.CurrentFractal.Kind);

        // Move center in Mandelbrot and jump to Julia via J -> captures center into c
        ctrl.CenterOn(-0.745, 0.105, 180.0);
        Assert.IsTrue(ctrl.TryApplyFractalCommand(new AppCommand(SilkKey.J, false, InputSource.MainWindow), out bool requiresRecompute));
        Assert.IsTrue(requiresRecompute);
        Assert.AreEqual(FractalKind.Julia, ctrl.CurrentFractal.Kind);
        Assert.AreEqual(-0.745, ctrl.JuliaConstantX, 1e-12);
        Assert.AreEqual(0.105, ctrl.JuliaConstantY, 1e-12);
        Assert.AreEqual(0.0, ctrl.CenterX, 1e-12);
        Assert.AreEqual(1.15, ctrl.Zoom, 1e-9);

        // J inside Julia cycles curated seeds
        Assert.IsTrue(ctrl.TryApplyFractalCommand(new AppCommand(SilkKey.J, false, InputSource.Hud), out requiresRecompute));
        Assert.IsTrue(requiresRecompute);
        Assert.AreEqual(FractalCatalog.JuliaConstants[1].Real, ctrl.JuliaConstantX, 1e-12);
        Assert.AreEqual(FractalCatalog.JuliaConstants[1].Imaginary, ctrl.JuliaConstantY, 1e-12);

        // Q/E/Z/X adjust real & imaginary parts (and Shift uses fine 0.001 step)
        double beforeRe = ctrl.JuliaConstantX;
        double beforeIm = ctrl.JuliaConstantY;
        Assert.IsTrue(ctrl.TryApplyFractalCommand(new AppCommand(SilkKey.E, false, InputSource.MainWindow), out _));
        Assert.AreEqual(beforeRe + 0.01, ctrl.JuliaConstantX, 1e-12);
        Assert.IsTrue(ctrl.TryApplyFractalCommand(new AppCommand(SilkKey.Q, true, InputSource.MainWindow), out _));
        Assert.AreEqual(beforeRe + 0.009, ctrl.JuliaConstantX, 1e-12);
        Assert.IsTrue(ctrl.TryApplyFractalCommand(new AppCommand(SilkKey.X, false, InputSource.MainWindow), out _));
        Assert.AreEqual(beforeIm + 0.01, ctrl.JuliaConstantY, 1e-12);
        Assert.IsTrue(ctrl.TryApplyFractalCommand(new AppCommand(SilkKey.Z, true, InputSource.MainWindow), out _));
        Assert.AreEqual(beforeIm + 0.009, ctrl.JuliaConstantY, 1e-12);

        // Y toggles animation ON and stepping advances c along r=0.7885 orbit
        Assert.IsTrue(ctrl.TryApplyFractalCommand(new AppCommand(SilkKey.Y, false, InputSource.MainWindow), out requiresRecompute));
        Assert.IsTrue(requiresRecompute);
        Assert.IsTrue(ctrl.JuliaAnimationEnabled);
        double animX0 = ctrl.JuliaConstantX;
        Assert.IsTrue(ctrl.StepJuliaAnimation(0.5));
        Assert.AreNotEqual(animX0, ctrl.JuliaConstantX);
        Assert.AreEqual(0.7885, double.Hypot(ctrl.JuliaConstantX, ctrl.JuliaConstantY), 1e-6);

        // R reset while on Julia restores default c and stops animation
        Assert.IsTrue(ctrl.TryApplyFractalCommand(new AppCommand(SilkKey.R, false, InputSource.MainWindow), out _));
        Assert.IsFalse(ctrl.JuliaAnimationEnabled);
        Assert.AreEqual(ctrl.CurrentFractal.JuliaConstantX, ctrl.JuliaConstantX, 1e-12);
        Assert.AreEqual(ctrl.CurrentFractal.JuliaConstantY, ctrl.JuliaConstantY, 1e-12);

        // Enable animation again, then T switching away stops animation
        Assert.IsTrue(ctrl.TryApplyFractalCommand(new AppCommand(SilkKey.Y, false, InputSource.Hud), out _));
        Assert.IsTrue(ctrl.JuliaAnimationEnabled);
        Assert.IsTrue(ctrl.TryApplyFractalCommand(new AppCommand(SilkKey.T, false, InputSource.MainWindow), out _));
        Assert.AreEqual(FractalKind.BurningShip, ctrl.CurrentFractal.Kind);
        Assert.IsFalse(ctrl.JuliaAnimationEnabled);
        Assert.IsFalse(ctrl.TryApplyFractalCommand(new AppCommand(SilkKey.Y, false, InputSource.MainWindow), out _));
    }

    [TestMethod]
    public void F3_AsyncMetricsTracker_AssociatesDrawTimeWithDisplayedJobAndMarksPendingOnViewChange()
    {
        var tracker = new AsyncMetricsTracker();
        long freq = Stopwatch.Frequency;

        // Job 1 (overview) publishes and finishes drawing
        tracker.RecordPendingInput(1000);
        tracker.OnJobStarted(1, 1000);
        tracker.OnJobPublished(1, cpuSubmitMs: 0.5, cpuWaitMs: 0.1, gridBuildMs: 0.0, allocatedBytes: 0, nowTimestamp: 1000 + freq / 200);
        tracker.OnFrameRendered(1, drawCpuSubmitMs: 0.2, nowTimestamp: 1000 + freq / 100);
        Assert.IsTrue(tracker.Latest.DrawGpuMsPending);
        Assert.IsTrue(tracker.ApplyGpuTiming(new CompletedGpuTiming(1, GpuTimingCategory.Draw, 1.15)));
        Assert.IsFalse(tracker.Latest.DrawGpuMsPending);
        Assert.AreEqual(1.15, tracker.Latest.DrawGpuMs, 1e-6);

        // Job 2 publishes coarse preview -> DrawGpuMs becomes pending and zeroed until matching Job 2 draw arrives
        tracker.RecordPendingInput(2000);
        tracker.OnJobStarted(2, 2000);
        tracker.OnPreviewPublished(2, 2000 + freq / 100);
        Assert.IsTrue(tracker.Latest.DrawGpuMsPending);
        Assert.AreEqual(0.0, tracker.Latest.DrawGpuMs, 1e-9);

        // Stale draw timing from Job 1 must NOT clear Job 2 pending state or overwrite DrawGpuMs
        Assert.IsFalse(tracker.ApplyGpuTiming(new CompletedGpuTiming(1, GpuTimingCategory.Draw, 9.99)));
        Assert.IsTrue(tracker.Latest.DrawGpuMsPending);
        Assert.AreEqual(0.0, tracker.Latest.DrawGpuMs, 1e-9);

        // Matching Job 2 preview render + draw query updates FirstFrameLatencyMs and DrawGpuMs
        tracker.OnFrameRendered(2, drawCpuSubmitMs: 0.3, nowTimestamp: 2000 + (freq * 15) / 1000);
        double firstFrameMs = tracker.Latest.FirstFrameLatencyMs;
        Assert.IsTrue(firstFrameMs >= 14.0);
        Assert.IsTrue(tracker.ApplyGpuTiming(new CompletedGpuTiming(2, GpuTimingCategory.Draw, 0.85)));
        Assert.IsFalse(tracker.Latest.DrawGpuMsPending);
        Assert.AreEqual(0.85, tracker.Latest.DrawGpuMs, 1e-6);

        // Job 2 full frame publishes: preserves preview FirstFrameLatencyMs and updates CompletionLatencyMs
        tracker.OnJobPublished(2, cpuSubmitMs: 2.0, cpuWaitMs: 0.5, gridBuildMs: 0.0, allocatedBytes: 512, nowTimestamp: 2000 + (freq * 120) / 1000);
        tracker.OnFrameRendered(2, drawCpuSubmitMs: 0.4, nowTimestamp: 2000 + (freq * 125) / 1000);
        Assert.AreEqual(firstFrameMs, tracker.Latest.FirstFrameLatencyMs, 1e-6);
        Assert.IsTrue(tracker.Latest.CompletionLatencyMs >= 119.0);

        // Stale Job 1 draw still rejected; matching Job 2 draw accepted
        Assert.IsFalse(tracker.ApplyGpuTiming(new CompletedGpuTiming(1, GpuTimingCategory.Draw, 7.77)));
        Assert.IsTrue(tracker.ApplyGpuTiming(new CompletedGpuTiming(2, GpuTimingCategory.Draw, 1.45)));
        Assert.AreEqual(1.45, tracker.Latest.DrawGpuMs, 1e-6);
    }

    [TestMethod]
    public void R1_ResourceLimiter_BoundsSurfacesBytesAndWorkUnderDelayedFencesAndCoalescesLatestRequest()
    {
        Assert.AreEqual(6, ComputeResourceLimiter.DefaultMaxLiveSurfaces);
        Assert.AreEqual(200L * 1024L * 1024L, ComputeResourceLimiter.DefaultMaxLiveSurfaceBytes);
        Assert.AreEqual(12, ComputeResourceLimiter.DefaultMaxGlobalOutstandingDispatches);
        Assert.AreEqual(64L * 1024L * 1024L, ComputeResourceLimiter.CalculateSurfaceBytes(4096, 4096));

        ComputeResourceLimits limits = ComputeResourceLimiter.CreateLimits();

        // When capacity is idle, P5 6-tile batching is preserved without unnecessary throttling.
        Assert.AreEqual(6, ComputeResourceLimiter.CalculateAllowedDispatchBatch(0, 0, 1_000_000_000L, 6, limits));
        Assert.AreEqual(2, ComputeResourceLimiter.CalculateAllowedDispatchBatch(10, 0, 1_000_000_000L, 6, limits));
        Assert.AreEqual(0, ComputeResourceLimiter.CalculateAllowedDispatchBatch(12, 0, 1_000_000_000L, 6, limits));

        // Part A: 24 rapid restarts with coarse preview under completely delayed fences.
        var restartTracker = new ComputeCapacityTracker<int>(limits);
        for (int i = 1; i <= 24; i++)
        {
            restartTracker.SubmitRestart(new TrackedComputeRequest<int>(
                Width: 1024,
                Height: 1024,
                PreviewWidth: 192,
                PreviewHeight: 192,
                TileCount: 36,
                WorkUnitsPerTile: 1_200_000_000L,
                PreviewWorkUnits: 150_000_000L,
                Payload: i));

            restartTracker.Step(desiredBatchTiles: 6);
            restartTracker.Step(desiredBatchTiles: 6);

            Assert.IsTrue(restartTracker.LiveSurfaceCount <= limits.MaxLiveSurfaces,
                $"Restart {i}: LiveSurfaceCount={restartTracker.LiveSurfaceCount} exceeded {limits.MaxLiveSurfaces}");
            Assert.IsTrue(restartTracker.LiveSurfaceBytes <= limits.MaxLiveSurfaceBytes,
                $"Restart {i}: LiveSurfaceBytes={restartTracker.LiveSurfaceBytes} exceeded {limits.MaxLiveSurfaceBytes}");
            Assert.IsTrue(restartTracker.OutstandingDispatches <= limits.MaxGlobalOutstandingDispatches,
                $"Restart {i}: OutstandingDispatches={restartTracker.OutstandingDispatches} exceeded {limits.MaxGlobalOutstandingDispatches}");
            Assert.IsTrue(restartTracker.OutstandingWorkUnits <= limits.MaxGlobalOutstandingWorkUnits,
                $"Restart {i}: OutstandingWorkUnits={restartTracker.OutstandingWorkUnits} exceeded {limits.MaxGlobalOutstandingWorkUnits}");
        }

        Assert.IsTrue(restartTracker.DeferredCoalesceCount > 0, "Delayed restarts should coalesce stale deferred requests.");
        Assert.IsTrue(restartTracker.TotalWorkSurfacesAllocated < 24, "Full-res surfaces must allocate lazily.");

        restartTracker.DrainAll(desiredBatchTiles: 6);
        Assert.IsFalse(restartTracker.HasPendingRequest);
        Assert.AreEqual(24, restartTracker.LastPublishedPayload);
        Assert.IsTrue(restartTracker.LastPublishedComplete);
        Assert.AreEqual(0, restartTracker.OutstandingDispatches);
        Assert.AreEqual(0L, restartTracker.OutstandingWorkUnits);
        Assert.IsTrue(restartTracker.LiveSurfaceCount <= 4);

        // Part B: 4096x4096 (64 MB per surface) rapid restarts must stay strictly under the 200 MB cap.
        var largeTracker = new ComputeCapacityTracker<int>(limits);
        for (int i = 1; i <= 10; i++)
        {
            largeTracker.SubmitRestart(new TrackedComputeRequest<int>(
                Width: 4096,
                Height: 4096,
                PreviewWidth: 0,
                PreviewHeight: 0,
                TileCount: 64,
                WorkUnitsPerTile: 1_000_000_000L,
                PreviewWorkUnits: 0L,
                Payload: i));
            largeTracker.Step(desiredBatchTiles: 6);

            Assert.IsTrue(largeTracker.LiveSurfaceBytes <= limits.MaxLiveSurfaceBytes,
                $"Large restart {i}: LiveSurfaceBytes={largeTracker.LiveSurfaceBytes} exceeded 200 MB");
        }

        largeTracker.DrainAll(desiredBatchTiles: 6);
        Assert.AreEqual(10, largeTracker.LastPublishedPayload);
        Assert.IsTrue(largeTracker.LastPublishedComplete);
        Assert.AreEqual(0, largeTracker.OutstandingDispatches);
        Assert.IsTrue(largeTracker.PeakLiveSurfaceBytes <= limits.MaxLiveSurfaceBytes);
    }

    [TestMethod]
    public void R2_NavigationDrawTimingCollector_HandlesDelayedRepeatedOutOfOrderAndSharedJobIdPreviewFull()
    {
        var collector = new NavigationDrawTimingCollector();

        // Pre-window (warm-up) submission must be ignored.
        collector.RecordSubmission(new DrawSubmissionRecord(DrawId: 9, JobId: 499, IsTopDownMode: false, IsPreviewFrame: false));
        Assert.AreEqual(0, collector.TotalSubmitted);

        collector.BeginWindow();
        collector.RecordSubmission(new DrawSubmissionRecord(DrawId: 10, JobId: 500, IsTopDownMode: false, IsPreviewFrame: true));
        collector.RecordSubmission(new DrawSubmissionRecord(DrawId: 11, JobId: 501, IsTopDownMode: false, IsPreviewFrame: true));
        collector.RecordSubmission(new DrawSubmissionRecord(DrawId: 12, JobId: 501, IsTopDownMode: false, IsPreviewFrame: false)); // Same JobId 501 as preview!
        collector.RecordSubmission(new DrawSubmissionRecord(DrawId: 13, JobId: 502, IsTopDownMode: true, IsPreviewFrame: true));
        collector.RecordSubmission(new DrawSubmissionRecord(DrawId: 14, JobId: 502, IsTopDownMode: true, IsPreviewFrame: false));
        collector.EndWindow();

        // Post-window submission must be ignored.
        collector.RecordSubmission(new DrawSubmissionRecord(DrawId: 15, JobId: 503, IsTopDownMode: true, IsPreviewFrame: false));
        Assert.AreEqual(5, collector.TotalSubmitted);
        Assert.AreEqual(5, collector.TotalMissing);
        Assert.IsFalse(collector.AllMeasured);

        // Warm-up, compute-category, and post-window raw timings must be ignored.
        Assert.IsFalse(collector.OnRawTiming(new CompletedGpuTiming(499, GpuTimingCategory.Draw, 0.50, DrawId: 9)));
        Assert.IsFalse(collector.OnRawTiming(new CompletedGpuTiming(500, GpuTimingCategory.Compute, 9.00, DrawId: 10)));
        Assert.IsFalse(collector.OnRawTiming(new CompletedGpuTiming(503, GpuTimingCategory.Draw, 0.33, DrawId: 15)));

        // Out-of-order arrivals + preview/full sharing JobId=501 + duplicate draw timing ignored (keeps first).
        Assert.IsTrue(collector.OnRawTiming(new CompletedGpuTiming(502, GpuTimingCategory.Draw, 0.025, DrawId: 14, IsTopDownMode: true, IsPreviewFrame: false)));
        Assert.IsTrue(collector.OnRawTiming(new CompletedGpuTiming(501, GpuTimingCategory.Draw, 1.450, DrawId: 12, IsTopDownMode: false, IsPreviewFrame: false)));
        Assert.IsTrue(collector.OnRawTiming(new CompletedGpuTiming(500, GpuTimingCategory.Draw, 0.110, DrawId: 10, IsTopDownMode: false, IsPreviewFrame: true)));
        Assert.IsFalse(collector.OnRawTiming(new CompletedGpuTiming(500, GpuTimingCategory.Draw, 9.999, DrawId: 10, IsTopDownMode: false, IsPreviewFrame: true)));
        Assert.IsTrue(collector.OnRawTiming(new CompletedGpuTiming(502, GpuTimingCategory.Draw, 0.015, DrawId: 13, IsTopDownMode: true, IsPreviewFrame: true)));

        // Before delayed DrawId=11 arrives, Missing must be 1.
        Assert.AreEqual(4, collector.TotalMeasured);
        Assert.AreEqual(1, collector.TotalMissing);
        Assert.IsFalse(collector.AllMeasured);

        DrawTimingGroupStats preview3DBeforeDrain = collector.GetGroupStats(isTopDownMode: false, isPreviewFrame: true);
        Assert.AreEqual(2, preview3DBeforeDrain.Submitted);
        Assert.AreEqual(1, preview3DBeforeDrain.Measured);
        Assert.AreEqual(1, preview3DBeforeDrain.Missing);

        // Delayed DrawId=11 arrives after EndWindow().
        Assert.IsTrue(collector.OnRawTiming(new CompletedGpuTiming(501, GpuTimingCategory.Draw, 0.130, DrawId: 11, IsTopDownMode: false, IsPreviewFrame: true)));
        Assert.AreEqual(5, collector.TotalSubmitted);
        Assert.AreEqual(5, collector.TotalMeasured);
        Assert.AreEqual(0, collector.TotalMissing);
        Assert.IsTrue(collector.AllMeasured);

        DrawTimingGroupStats preview3D = collector.GetGroupStats(isTopDownMode: false, isPreviewFrame: true);
        Assert.AreEqual((2, 2, 0), (preview3D.Submitted, preview3D.Measured, preview3D.Missing));
        Assert.AreEqual(0.120, preview3D.MedianMs, 1e-6);

        DrawTimingGroupStats full3D = collector.GetGroupStats(isTopDownMode: false, isPreviewFrame: false);
        Assert.AreEqual((1, 1, 0), (full3D.Submitted, full3D.Measured, full3D.Missing));
        Assert.AreEqual(1.450, full3D.MedianMs, 1e-6);

        DrawTimingGroupStats preview2D = collector.GetGroupStats(isTopDownMode: true, isPreviewFrame: true);
        Assert.AreEqual((1, 1, 0), (preview2D.Submitted, preview2D.Measured, preview2D.Missing));
        Assert.AreEqual(0.015, preview2D.MedianMs, 1e-6);

        DrawTimingGroupStats full2D = collector.GetGroupStats(isTopDownMode: true, isPreviewFrame: false);
        Assert.AreEqual((1, 1, 0), (full2D.Submitted, full2D.Measured, full2D.Missing));
        Assert.AreEqual(0.025, full2D.MedianMs, 1e-6);

        DrawTimingGroupStats view2D = collector.GetViewStats(isTopDownMode: true);
        Assert.AreEqual((2, 2, 0), (view2D.Submitted, view2D.Measured, view2D.Missing));
        Assert.AreEqual(0.020, view2D.MedianMs, 1e-6);
    }

    [TestMethod]
    public void R6_ResourceLimiter_EnforcesMemoryLimitOnFirstAllocationAndRejectsOversizedRequests()
    {
        long surface4Mb = ComputeResourceLimiter.CalculateSurfaceBytes(1024, 1024);
        Assert.AreEqual(4L * 1024L * 1024L, surface4Mb);

        // Empty-pool exact fit succeeds; 1 byte over fails even on the first allocation.
        ComputeResourceLimits tight4Mb = ComputeResourceLimiter.CreateLimits(maxLiveSurfaceBytes: surface4Mb);
        Assert.IsTrue(ComputeResourceLimiter.CanAllocateSurface(0, 0, surface4Mb, tight4Mb));
        Assert.IsFalse(ComputeResourceLimiter.CanAllocateSurface(0, 0, surface4Mb + 1, tight4Mb));
        Assert.IsFalse(ComputeResourceLimiter.CanAllocateSurface(0, 0, ComputeResourceLimiter.CalculateSurfaceBytes(8192, 8192), ComputeResourceLimiter.DefaultLimits));

        // Exact fit in empty ComputeCapacityTracker runs and drains cleanly.
        var exactTracker = new ComputeCapacityTracker<int>(tight4Mb);
        exactTracker.SubmitRestart(new TrackedComputeRequest<int>(1024, 1024, 0, 0, 1, 1_000L, 0L, 1));
        exactTracker.DrainAll();
        Assert.AreEqual(1, exactTracker.LastPublishedPayload);
        Assert.AreEqual(surface4Mb, exactTracker.PeakLiveSurfaceBytes);

        // One byte over budget on empty tracker throws immediately without allocating or queuing.
        ComputeResourceLimits shortByOneByte = ComputeResourceLimiter.CreateLimits(maxLiveSurfaceBytes: surface4Mb - 1);
        var overByOneTracker = new ComputeCapacityTracker<int>(shortByOneByte);
        Assert.ThrowsException<InvalidOperationException>(() =>
            overByOneTracker.SubmitRestart(new TrackedComputeRequest<int>(1024, 1024, 0, 0, 1, 1_000L, 0L, 1)));
        Assert.IsFalse(overByOneTracker.HasPendingRequest);
        Assert.AreEqual(0, overByOneTracker.TotalAllocatedSurfaces);

        // 8192x8192 (256 MB) exceeds default 200 MB budget immediately with zero allocations.
        var defaultTracker = new ComputeCapacityTracker<int>(ComputeResourceLimiter.DefaultLimits);
        Assert.ThrowsException<InvalidOperationException>(() =>
            defaultTracker.SubmitRestart(new TrackedComputeRequest<int>(8192, 8192, 192, 192, 64, 1_000L, 100L, 1)));
        Assert.IsFalse(defaultTracker.HasPendingRequest);
        Assert.AreEqual(0, defaultTracker.TotalAllocatedSurfaces);

        // Temporary shortage (published 4 MB + retired 4 MB under 8 MB cap) remains retryable and completes once reclaimed.
        ComputeResourceLimits twoSurfaceBudget = ComputeResourceLimiter.CreateLimits(maxLiveSurfaceBytes: surface4Mb * 2);
        var retryTracker = new ComputeCapacityTracker<int>(twoSurfaceBudget);
        retryTracker.SubmitRestart(new TrackedComputeRequest<int>(1024, 1024, 0, 0, 1, 1_000L, 0L, 1));
        retryTracker.DrainAll();
        Assert.AreEqual(1, retryTracker.LastPublishedPayload);

        retryTracker.SubmitRestart(new TrackedComputeRequest<int>(1024, 1024, 0, 0, 4, 1_000L, 0L, 2));
        retryTracker.Step(desiredBatchTiles: 1);
        retryTracker.SubmitRestart(new TrackedComputeRequest<int>(1024, 1024, 0, 0, 2, 1_000L, 0L, 3));
        Assert.IsTrue(retryTracker.HasPendingRequest);
        retryTracker.DrainAll();
        Assert.AreEqual(3, retryTracker.LastPublishedPayload);
        Assert.IsTrue(retryTracker.LastPublishedComplete);
        Assert.IsTrue(retryTracker.PeakLiveSurfaceBytes <= twoSurfaceBudget.MaxLiveSurfaceBytes);
    }

    [TestMethod]
    public void ComputeResourceLimiter_CalculateSurfaceBytes_IncludesAuxChannelWhenRequested()
    {
        Assert.AreEqual(4L * 1024L * 1024L, ComputeResourceLimiter.CalculateSurfaceBytes(1024, 1024));
        Assert.AreEqual(4L * 1024L * 1024L, ComputeResourceLimiter.CalculateSurfaceBytes(1024, 1024, includeAux: false));
        Assert.AreEqual(8L * 1024L * 1024L, ComputeResourceLimiter.CalculateSurfaceBytes(1024, 1024, includeAux: true));
    }
}
