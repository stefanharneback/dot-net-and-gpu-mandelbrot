using Microsoft.VisualStudio.TestTools.UnitTesting;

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
}
