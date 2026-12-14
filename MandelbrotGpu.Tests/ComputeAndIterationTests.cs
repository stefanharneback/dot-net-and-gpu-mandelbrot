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
}
