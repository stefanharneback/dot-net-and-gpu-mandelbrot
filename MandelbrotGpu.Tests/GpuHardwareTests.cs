using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Windows.Media.Imaging;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Silk.NET.OpenGL;
using Silk.NET.Windowing;
using SilkKey = Silk.NET.Input.Key;

namespace MandelbrotGpu.Tests;

[TestClass]
[TestCategory("GPU")]
public sealed class GpuHardwareTests
{
    [TestMethod]
    public void Task2_Repro_PartialSecondJob_DoesNotMixIntoDisplayedSurface()
    {
        GpuTestRunner.Run((gl, _, _) =>
        {
            using var compute = new MandelbrotCompute(gl, 64, 64);

            compute.FractalType = FractalKind.Mandelbrot;
            compute.CurrentPrecisionMode = PrecisionMode.ForceFP64;
            compute.Zoom = 10.0;
            compute.CenterY = 0.0;

            compute.CenterX = 10.0;
            compute.MaxIterations = 256;
            HeightFieldFrame viewA = compute.Compute();
            gl.Finish();
            float[] expectedA = GpuTestRunner.ReadHeightTexture(gl, viewA.TextureHandle, 64, 64);
            (uint minA, uint maxA) = GpuTestRunner.ReadMinMax(gl, viewA.BoundsBufferHandle);

            compute.CenterX = 3.0;
            compute.MaxIterations = 16_384;
            compute.BeginCompute();
            HeightFieldFrame? partial = compute.StepCompute(0);

            Assert.IsNull(partial, "Partial 25% step must not publish an incomplete frame.");
            Assert.IsNotNull(compute.PublishedFrame);
            Assert.AreEqual(viewA.TextureHandle, compute.PublishedFrame.TextureHandle);
            Assert.AreEqual(viewA.BoundsBufferHandle, compute.PublishedFrame.BoundsBufferHandle);

            float[] currentDisplayed = GpuTestRunner.ReadHeightTexture(gl, compute.PublishedFrame.TextureHandle, 64, 64);
            (uint currentMin, uint currentMax) = GpuTestRunner.ReadMinMax(gl, compute.PublishedFrame.BoundsBufferHandle);
            CollectionAssert.AreEqual(expectedA, currentDisplayed);
            Assert.AreEqual(minA, currentMin);
            Assert.AreEqual(maxA, currentMax);
        });
    }

    [TestMethod]
    public void Task3_Repro_JuliaNearReturnPoint_EscapesInsteadOfFalseCycle()
    {
        const double z0x = 1.527503118643535;
        const double z0y = -0.07591217835228786;

        CpuFractalResult cpu = CpuFractalReference.Compute(
            FractalKind.Julia,
            width: 1,
            height: 1,
            centerX: z0x + 2e-12,
            centerY: z0y + 2e-12,
            zoom: 1e12,
            maxIterations: 384,
            useF64: true,
            juliaX: -0.8,
            juliaY: 0.156);

        Assert.IsTrue(cpu.HasEscaped && cpu.Heights[0] > 0f, "CPU reference must escape.");

        GpuTestRunner.Run((gl, _, _) =>
        {
            using var compute = new MandelbrotCompute(gl, 1, 1);

            compute.FractalType = FractalKind.Julia;
            compute.JuliaConstantX = -0.8;
            compute.JuliaConstantY = 0.156;
            compute.CurrentPrecisionMode = PrecisionMode.ForceFP64;
            compute.CenterX = z0x + 2e-12;
            compute.CenterY = z0y + 2e-12;
            compute.Zoom = 1e12;
            compute.MaxIterations = 384;

            HeightFieldFrame frame = compute.Compute();
            gl.Finish();
            float[] gpu = GpuTestRunner.ReadHeightTexture(gl, frame.TextureHandle, 1, 1);

            Assert.IsTrue(float.IsFinite(gpu[0]) && gpu[0] > 0f, $"Expected positive finite height, got {gpu[0]} (CPU={cpu.Heights[0]}).");
            Assert.AreEqual(cpu.Heights[0], gpu[0], 0.05f);
        });
    }

    [TestMethod]
    public void PeriodicInteriorPoints_ReturnZeroInBothPrecisions()
    {
        (double X, double Y, string Label)[] periodicPoints =
        [
            (-1.0, 0.0, "Period-2 bulb"),
            (-0.1225611668766536, 0.7448617666197442, "Period-3 bulb (Douady rabbit)")
        ];

        GpuTestRunner.Run((gl, _, _) =>
        {
            using var compute = new MandelbrotCompute(gl, 1, 1);
            compute.FractalType = FractalKind.Mandelbrot;
            compute.Zoom = 1_000_000.0;
            compute.MaxIterations = 512;

            foreach (var point in periodicPoints)
            {
                foreach (PrecisionMode mode in new[] { PrecisionMode.ForceFP32, PrecisionMode.ForceFP64 })
                {
                    compute.CurrentPrecisionMode = mode;
                    compute.CenterX = point.X;
                    compute.CenterY = point.Y;

                    HeightFieldFrame frame = compute.Compute();
                    gl.Finish();
                    float[] gpu = GpuTestRunner.ReadHeightTexture(gl, frame.TextureHandle, 1, 1);
                    Assert.AreEqual(0f, gpu[0], 0f, $"Expected interior 0.0 for {point.Label} ({mode}), got {gpu[0]}.");
                }
            }
        });
    }

    [TestMethod]
    public void AllFiveFamilies_BothPrecisions_MatchCpuReference()
    {
        const int width = 32;
        const int height = 32;
        const int iterations = 48; // Below the 53-bit FP64 chaotic Lyapunov horizon for deterministic FMA-vs-CPU comparison.

        GpuTestRunner.Run((gl, _, _) =>
        {
            using var compute = new MandelbrotCompute(gl, width, height);

            foreach (FractalDefinition def in FractalCatalog.Definitions)
            {
                FractalPreset preset = def.DefaultPreset;
                foreach (bool useF64 in new[] { false, true })
                {
                    CpuFractalResult cpu = CpuFractalReference.Compute(
                        def.Kind,
                        width,
                        height,
                        preset.CenterX,
                        preset.CenterY,
                        preset.Zoom,
                        iterations,
                        useF64,
                        def.JuliaConstantX,
                        def.JuliaConstantY);

                    compute.FractalType = def.Kind;
                    compute.JuliaConstantX = def.JuliaConstantX;
                    compute.JuliaConstantY = def.JuliaConstantY;
                    compute.CenterX = preset.CenterX;
                    compute.CenterY = preset.CenterY;
                    compute.Zoom = preset.Zoom;
                    compute.MaxIterations = iterations;
                    compute.CurrentPrecisionMode = useF64 ? PrecisionMode.ForceFP64 : PrecisionMode.ForceFP32;

                    HeightFieldFrame frame = compute.Compute();
                    gl.Finish();

                    float[] gpuHeights = GpuTestRunner.ReadHeightTexture(gl, frame.TextureHandle, width, height);
                    (uint gpuMinBits, uint gpuMaxBits) = GpuTestRunner.ReadMinMax(gl, frame.BoundsBufferHandle);

                    AssertMatchesCpuReference(
                        $"{def.DisplayName} ({(useF64 ? "FP64" : "FP32")})",
                        cpu,
                        gpuHeights,
                        gpuMinBits,
                        gpuMaxBits,
                        // FP64 allows 2e-3f for GPU FMA escape-radius nu rounding; FP32 allows <= 1.5% chaotic FMA-divergent boundary pixels.
                        heightTolerance: useF64 ? 2e-3f : 5e-3f,
                        maxBoundaryDivergenceCount: useF64 ? 0 : 16,
                        fmaBoundaryTolerance: useF64 ? 0f : 0.1f);
                }
            }
        });
    }

    [TestMethod]
    public void NonAlignedGrid_37x19_BothPrecisions_MatchesCpuReference()
    {
        const int width = 37;
        const int height = 19;
        const int iterations = 128;

        GpuTestRunner.Run((gl, _, _) =>
        {
            using var compute = new MandelbrotCompute(gl, width, height);
            compute.FractalType = FractalKind.Mandelbrot;
            compute.CenterX = -0.5;
            compute.CenterY = 0.0;
            compute.Zoom = 1.0;
            compute.MaxIterations = iterations;

            foreach (bool useF64 in new[] { false, true })
            {
                CpuFractalResult cpu = CpuFractalReference.Compute(
                    FractalKind.Mandelbrot,
                    width,
                    height,
                    -0.5,
                    0.0,
                    1.0,
                    iterations,
                    useF64);

                compute.CurrentPrecisionMode = useF64 ? PrecisionMode.ForceFP64 : PrecisionMode.ForceFP32;
                HeightFieldFrame frame = compute.Compute();
                gl.Finish();

                float[] gpuHeights = GpuTestRunner.ReadHeightTexture(gl, frame.TextureHandle, width, height);
                (uint gpuMinBits, uint gpuMaxBits) = GpuTestRunner.ReadMinMax(gl, frame.BoundsBufferHandle);

                AssertMatchesCpuReference(
                    $"37x19 ({(useF64 ? "FP64" : "FP32")})",
                    cpu,
                    gpuHeights,
                    gpuMinBits,
                    gpuMaxBits,
                    heightTolerance: useF64 ? 1e-3f : 5e-3f,
                    maxBoundaryDivergenceCount: 2,
                    fmaBoundaryTolerance: useF64 ? 0f : 0.1f);
            }
        });
    }

    [TestMethod]
    public void SplitMultiPassAndPartialTiles_MatchesUnsplitAndCpuReference()
    {
        const int width = 37;
        const int height = 19;
        const int iterations = 38; // 16 + 16 + 6 (exercises final short pass)

        // First find a single point that escapes at exact step 16 (pass boundary!)
        double boundaryX = -0.35;
        double boundaryY = 0.61;
        bool foundBoundary = false;
        for (int i = 0; i < 400 && !foundBoundary; i++)
        {
            double candidateY = 0.55 + i * 0.0005;
            if (CountMandelbrotEscapeSteps(-0.35, candidateY, iterations) == 16)
            {
                boundaryX = -0.35;
                boundaryY = candidateY;
                foundBoundary = true;
            }
        }
        Assert.IsTrue(foundBoundary, "Test setup failed to locate an exact step-16 boundary-escape point.");

        GpuTestRunner.Run((gl, _, _) =>
        {
            foreach (bool useF64 in new[] { false, true })
            {
                PrecisionMode mode = useF64 ? PrecisionMode.ForceFP64 : PrecisionMode.ForceFP32;
                long splitBudget = useF64 ? 32L * height * 16L * 64L : 32L * height * 16L;

                // 1. 37x19 partial tiles + final short pass
                using var compute = new MandelbrotCompute(gl, width, height);
                compute.FractalType = FractalKind.Mandelbrot;
                compute.CenterX = -0.5;
                compute.CenterY = 0.0;
                compute.Zoom = 1.0;
                compute.MaxIterations = iterations;
                compute.CurrentPrecisionMode = mode;

                compute.MaxPassWorkUnits = MandelbrotCompute.DefaultMaxPassWorkUnits;
                HeightFieldFrame unsplit = compute.Compute();
                gl.Finish();
                float[] unsplitHeights = GpuTestRunner.ReadHeightTexture(gl, unsplit.TextureHandle, width, height);
                (uint unsplitMin, uint unsplitMax) = GpuTestRunner.ReadMinMax(gl, unsplit.BoundsBufferHandle);

                compute.MaxPassWorkUnits = splitBudget;
                DispatchPlan splitPlan = compute.PlanDispatch();
                Assert.IsTrue(splitPlan.TileCount > 1, "Expected partial second tile.");
                Assert.AreEqual(3, splitPlan.PassesPerTile, "Expected 3 passes including final short pass of 6.");
                Assert.AreEqual(16, splitPlan.IterationsPerPass);

                HeightFieldFrame split = compute.Compute();
                gl.Finish();
                float[] splitHeights = GpuTestRunner.ReadHeightTexture(gl, split.TextureHandle, width, height);
                (uint splitMin, uint splitMax) = GpuTestRunner.ReadMinMax(gl, split.BoundsBufferHandle);

                for (int i = 0; i < width * height; i++)
                    Assert.AreEqual(unsplitHeights[i], splitHeights[i], 1e-6f, $"Split vs unsplit mismatch at pixel {i} ({mode}).");

                Assert.AreEqual(unsplitMin, splitMin, $"MinBits mismatch ({mode}).");
                Assert.AreEqual(unsplitMax, splitMax, $"MaxBits mismatch ({mode}).");

                // 2. Orbit escaping right at pass boundary (iteration == 16)
                using var boundaryCompute = new MandelbrotCompute(gl, 1, 1);
                boundaryCompute.FractalType = FractalKind.Mandelbrot;
                boundaryCompute.CenterX = boundaryX;
                boundaryCompute.CenterY = boundaryY;
                boundaryCompute.Zoom = 1e6;
                boundaryCompute.MaxIterations = iterations;
                boundaryCompute.CurrentPrecisionMode = mode;

                boundaryCompute.MaxPassWorkUnits = MandelbrotCompute.DefaultMaxPassWorkUnits;
                HeightFieldFrame boundaryUnsplit = boundaryCompute.Compute();
                gl.Finish();
                float[] expectedBoundary = GpuTestRunner.ReadHeightTexture(gl, boundaryUnsplit.TextureHandle, 1, 1);

                boundaryCompute.MaxPassWorkUnits = useF64 ? 16L * 64L : 16L;
                DispatchPlan boundaryPlan = boundaryCompute.PlanDispatch();
                Assert.AreEqual(3, boundaryPlan.PassesPerTile);

                HeightFieldFrame boundarySplit = boundaryCompute.Compute();
                gl.Finish();
                float[] actualBoundary = GpuTestRunner.ReadHeightTexture(gl, boundarySplit.TextureHandle, 1, 1);

                Assert.IsTrue(actualBoundary[0] > 0f && float.IsFinite(actualBoundary[0]));
                Assert.AreEqual(expectedBoundary[0], actualBoundary[0], 1e-6f, $"Boundary escape mismatch ({mode}).");
            }
        });
    }

    [TestMethod]
    public void SurfaceIsolation_A_CancelB_ResizeC_AndAllInterior_StabilizesResources()
    {
        GpuTestRunner.Run((gl, _, _) =>
        {
            using var compute = new MandelbrotCompute(gl, 64, 64);
            compute.FractalType = FractalKind.Mandelbrot;
            compute.CurrentPrecisionMode = PrecisionMode.ForceFP64;
            compute.Zoom = 10.0;
            compute.CenterY = 0.0;

            // Fresh reference for C (48x48)
            compute.Resize(48, 48);
            compute.CenterX = -0.5;
            compute.Zoom = 1.0;
            compute.MaxIterations = 256;
            HeightFieldFrame freshC = compute.Compute();
            gl.Finish();
            float[] expectedC = GpuTestRunner.ReadHeightTexture(gl, freshC.TextureHandle, 48, 48);
            (uint expectedCMin, uint expectedCMax) = GpuTestRunner.ReadMinMax(gl, freshC.BoundsBufferHandle);

            // Start A (64x64)
            compute.Resize(64, 64);
            compute.CenterX = 10.0;
            compute.Zoom = 10.0;
            compute.MaxIterations = 256;
            HeightFieldFrame viewA = compute.Compute();
            gl.Finish();
            float[] expectedA = GpuTestRunner.ReadHeightTexture(gl, viewA.TextureHandle, 64, 64);

            // Start B (64x64, expensive) and step partway
            compute.CenterX = 3.0;
            compute.MaxIterations = 16_384;
            compute.BeginCompute();
            Assert.IsNull(compute.StepCompute(0));
            Assert.AreEqual(viewA.TextureHandle, compute.PublishedFrame!.TextureHandle);
            CollectionAssert.AreEqual(expectedA, GpuTestRunner.ReadHeightTexture(gl, compute.PublishedFrame.TextureHandle, 64, 64));

            // Cancel B partway through and resize for C (48x48)
            compute.Resize(48, 48);
            compute.CenterX = -0.5;
            compute.Zoom = 1.0;
            compute.MaxIterations = 256;
            HeightFieldFrame actualC = compute.Compute();
            gl.Finish();

            Assert.AreEqual(48, actualC.Width);
            Assert.AreEqual(48, actualC.Height);
            CollectionAssert.AreEqual(expectedC, GpuTestRunner.ReadHeightTexture(gl, actualC.TextureHandle, 48, 48));
            (uint actualCMin, uint actualCMax) = GpuTestRunner.ReadMinMax(gl, actualC.BoundsBufferHandle);
            Assert.AreEqual(expectedCMin, actualCMin);
            Assert.AreEqual(expectedCMax, actualCMax);

            // Repeat cancellations + all-interior frame and check surface stabilization
            for (int cycle = 0; cycle < 8; cycle++)
            {
                compute.CenterX = 3.0;
                compute.Zoom = 10.0;
                compute.MaxIterations = 16_384;
                compute.BeginCompute();
                compute.StepCompute(0);

                compute.CenterX = -0.1;
                compute.CenterY = 0.0;
                compute.Zoom = 10.0;
                compute.MaxIterations = 256;
                HeightFieldFrame interior = compute.Compute();
                gl.Finish();

                float[] interiorPixels = GpuTestRunner.ReadHeightTexture(gl, interior.TextureHandle, 48, 48);
                foreach (float p in interiorPixels)
                    Assert.AreEqual(0f, p, 0f);

                (uint intMin, uint intMax) = GpuTestRunner.ReadMinMax(gl, interior.BoundsBufferHandle);
                Assert.AreEqual(0xFFFFFFFFu, intMin);
                Assert.AreEqual(0u, intMax);
            }

            // Pump once more so any finished retirement fences are reclaimed
            compute.StepCompute(0);
            Assert.IsTrue(compute.LiveSurfaceCount <= 4, $"Surface count did not stabilize: {compute.LiveSurfaceCount}");
            Assert.AreEqual(GLEnum.NoError, gl.GetError());
        });
    }

    [TestMethod]
    public void ExpensiveJob_CancellationDuringPanZoomPresetAndExit_RemainsResponsive()
    {
        GpuTestRunner.Run((gl, _, _) =>
        {
            using var compute = new MandelbrotCompute(gl, 512, 512);
            FractalPreset preset6 = FractalCatalog.Definitions[0].Presets[5];

            compute.FractalType = FractalKind.Mandelbrot;
            compute.CurrentPrecisionMode = PrecisionMode.ForceFP64;
            compute.CenterX = preset6.CenterX;
            compute.CenterY = preset6.CenterY;
            compute.Zoom = preset6.Zoom;
            compute.MaxIterations = 50_000_000;

            compute.BeginCompute();
            for (int i = 0; i < 3; i++)
            {
                long t0 = Stopwatch.GetTimestamp();
                HeightFieldFrame? step = compute.StepCompute(12.0);
                double stepMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                Assert.IsNull(step);
                Assert.IsTrue(compute.HasPendingCompute);
                Assert.IsTrue(stepMs < 500.0, $"Bounded step took unexpectedly long: {stepMs:F1} ms");
                Thread.Sleep(2);
            }

            // Pan cancels active expensive job cleanly
            compute.CenterX += 0.05 / compute.Zoom;
            compute.BeginCompute();
            compute.StepCompute(0);

            // Zoom cancels cleanly
            compute.Zoom *= 1.3;
            compute.BeginCompute();
            compute.StepCompute(0);

            // Switch to fast preset 1 and complete cleanly
            FractalPreset preset1 = FractalCatalog.Definitions[0].Presets[0];
            compute.CurrentPrecisionMode = PrecisionMode.Auto;
            compute.CenterX = preset1.CenterX;
            compute.CenterY = preset1.CenterY;
            compute.Zoom = preset1.Zoom;
            compute.MaxIterations = preset1.Iterations;

            HeightFieldFrame completed = compute.Compute();
            gl.Finish();
            Assert.AreEqual(preset1.Iterations, completed.MaxIterations);
            Assert.AreEqual(GLEnum.NoError, gl.GetError());
        });
    }

    [TestMethod]
    public void AsyncTimerQueries_ColdVsWarmBenchmark_OverviewAndPreset6()
    {
        GpuTestRunner.Run((gl, _, info) =>
        {
            using var timerQueries = new GpuTimerQueryPool(gl);
            using var compute = new MandelbrotCompute(gl, 768, 768, timerQueries);
            uint terrainProgram = CreateTerrainProgram(gl);
            using var renderer = new HeightFieldRenderer(gl, terrainProgram);
            renderer.SetRenderMeshResolution(512);
            renderer.UploadPalette(ColorPalette.GeneratePalette(0));

            try
            {
                var tracker = new AsyncMetricsTracker();
                var completedTimings = new List<CompletedGpuTiming>();

                PerformanceMetrics RunAndMeasure(string label, Action configure, int renderWidth, int renderHeight)
                {
                    configure();
                    long inputTs = Stopwatch.GetTimestamp();
                    tracker.RecordPendingInput(inputTs);

                    ulong jobId = compute.BeginCompute();
                    tracker.OnJobStarted(jobId, inputTs);

                    double maxStepMs = 0.0;
                    int stepCount = 0;
                    HeightFieldFrame? frame;
                    while (true)
                    {
                        stepCount++;
                        long s0 = Stopwatch.GetTimestamp();
                        frame = compute.StepCompute(12.0);
                        double stepMs = Stopwatch.GetElapsedTime(s0).TotalMilliseconds;
                        if (stepMs > maxStepMs)
                            maxStepMs = stepMs;

                        timerQueries.PollCompleted(completedTimings);
                        foreach (CompletedGpuTiming t in completedTimings)
                            tracker.ApplyGpuTiming(t);

                        if (frame != null)
                            break;

                        Thread.Sleep(1);
                    }

                    tracker.OnJobPublished(
                        frame.JobId,
                        frame.KernelDispatchMs,
                        frame.GpuSynchronizeMs,
                        renderer.LastGridBuildMs,
                        frame.ManagedAllocatedBytes,
                        Stopwatch.GetTimestamp());

                    gl.Viewport(0, 0, (uint)renderWidth, (uint)renderHeight);
                    long drawStart = Stopwatch.GetTimestamp();
                    timerQueries.Begin(frame.JobId, GpuTimingCategory.Draw);
                    renderer.Render(
                        Matrix4x4.Identity,
                        Matrix4x4.CreateLookAt(new Vector3(0f, 2f, 2f), Vector3.Zero, Vector3.UnitY),
                        Camera.GetProjectionMatrix(1f),
                        Vector3.Normalize(new Vector3(0.5f, 1f, 0.3f)),
                        new Vector3(0f, 2f, 2f),
                        frame,
                        0.6f,
                        ColorPalette.GetPaletteCycles(0),
                        ShadingMode.Full,
                        wireframeMode: false);
                    timerQueries.End();
                    tracker.OnFrameRendered(frame.JobId, Stopwatch.GetElapsedTime(drawStart).TotalMilliseconds, Stopwatch.GetTimestamp());

                    // Poll asynchronously until GPU timer queries arrive (avoid glFinish blocking inside test loop)
                    long pollDeadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 5;
                    while (Stopwatch.GetTimestamp() < pollDeadline &&
                           (tracker.Latest.ComputeGpuMs <= 0.0 || tracker.Latest.DrawGpuMs <= 0.0))
                    {
                        gl.Flush();
                        timerQueries.PollCompleted(completedTimings);
                        foreach (CompletedGpuTiming t in completedTimings)
                            tracker.ApplyGpuTiming(t);
                        Thread.Sleep(1);
                    }

                    PerformanceMetrics m = tracker.Latest;
                    Console.WriteLine(
                        $"[GPU Benchmark] {label} | Precision={compute.LastDispatchPrecision} | Steps={stepCount} | MaxStep={maxStepMs:F2} ms | CpuSubmit={m.ComputeCpuSubmitMs:F2} ms | " +
                        $"CpuWait={m.ComputeCpuWaitMs:F2} ms | ComputeGPU={m.ComputeGpuMs:F2} ms | DrawCPU={m.DrawCpuSubmitMs:F2} ms | " +
                        $"DrawGPU={m.DrawGpuMs:F2} ms | FirstFrame={m.FirstFrameLatencyMs:F2} ms | Completion={m.CompletionLatencyMs:F2} ms");
                    return m;
                }

                Console.WriteLine($"[GPU Info] Vendor={info.Vendor} | Renderer={info.Renderer} | Version={info.Version}");

                FractalPreset overview = FractalCatalog.Definitions[0].Presets[0];
                PerformanceMetrics overviewCold = RunAndMeasure("Overview 768x768 Auto (Cold)", () =>
                {
                    compute.Resize(768, 768);
                    compute.FractalType = FractalKind.Mandelbrot;
                    compute.CurrentPrecisionMode = PrecisionMode.Auto;
                    compute.CenterX = overview.CenterX;
                    compute.CenterY = overview.CenterY;
                    compute.Zoom = overview.Zoom;
                    compute.MaxIterations = overview.Iterations;
                }, 64, 64);

                PerformanceMetrics overviewWarm = RunAndMeasure("Overview 768x768 Auto (Warm)", () =>
                {
                    compute.CenterX = overview.CenterX + 0.001;
                }, 64, 64);

                FractalPreset preset6 = FractalCatalog.Definitions[0].Presets[5];
                PerformanceMetrics preset6Cold = RunAndMeasure("Preset6 1024x1024 Auto (Cold)", () =>
                {
                    compute.Resize(1024, 1024);
                    renderer.SetRenderMeshResolution(768);
                    compute.FractalType = FractalKind.Mandelbrot;
                    compute.CurrentPrecisionMode = PrecisionMode.Auto;
                    compute.CenterX = preset6.CenterX;
                    compute.CenterY = preset6.CenterY;
                    compute.Zoom = preset6.Zoom;
                    compute.MaxIterations = preset6.Iterations;
                }, 64, 64);

                PerformanceMetrics preset6Warm = RunAndMeasure("Preset6 1024x1024 Auto (Warm)", () =>
                {
                    compute.CenterX = preset6.CenterX + 1e-10;
                }, 64, 64);

                // Verify live cancellation isolation: cancel a heavy Preset 6 job partway with an Overview job
                compute.Resize(1024, 1024);
                compute.CenterX = preset6.CenterX;
                compute.CenterY = preset6.CenterY;
                compute.Zoom = preset6.Zoom;
                compute.MaxIterations = preset6.Iterations;
                ulong cancelledJobId = compute.BeginCompute();
                tracker.OnJobStarted(cancelledJobId, Stopwatch.GetTimestamp());
                Assert.IsNull(compute.StepCompute(0));

                PerformanceMetrics afterCancelOverview = RunAndMeasure("Overview 768x768 FP32 (Post-Cancel)", () =>
                {
                    compute.Resize(768, 768);
                    compute.CenterX = overview.CenterX;
                    compute.CenterY = overview.CenterY;
                    compute.Zoom = overview.Zoom;
                    compute.MaxIterations = overview.Iterations;
                }, 64, 64);

                // Drain any delayed timer queries and confirm cancelled Preset 6 timing never corrupted Overview metrics
                Thread.Sleep(50);
                gl.Flush();
                timerQueries.PollCompleted(completedTimings);
                foreach (CompletedGpuTiming t in completedTimings)
                    tracker.ApplyGpuTiming(t);

                Assert.IsTrue(tracker.Latest.ComputeJobId > cancelledJobId);
                Assert.IsTrue(tracker.Latest.ComputeGpuMs < 50.0, $"Cancelled Preset 6 query contaminated Overview GPU time: {tracker.Latest.ComputeGpuMs:F2} ms");

                // Probe bounded 4096x4096 @ 50M FP64 passes (first 3 steps) and cancel cleanly
                compute.Resize(4096, 4096);
                compute.CenterX = preset6.CenterX;
                compute.CenterY = preset6.CenterY;
                compute.Zoom = preset6.Zoom;
                compute.MaxIterations = 50_000_000;
                compute.CurrentPrecisionMode = PrecisionMode.ForceFP64;
                DispatchPlan plan4k = compute.PlanDispatch();
                compute.BeginCompute();
                double max4kStepMs = 0.0;
                for (int i = 0; i < 3; i++)
                {
                    long t0 = Stopwatch.GetTimestamp();
                    HeightFieldFrame? step = compute.StepCompute(12.0);
                    double dt = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                    if (dt > max4kStepMs) max4kStepMs = dt;
                    Assert.IsNull(step);
                    Thread.Sleep(2);
                }
                Console.WriteLine(
                    $"[GPU Benchmark] 4096x4096 @ 50M FP64 Probe | TileSize={plan4k.TileSize} | Tiles={plan4k.TileCount} | " +
                    $"ItersPerPass={plan4k.IterationsPerPass} | PassesPerTile={plan4k.PassesPerTile} | MaxWorkPerPass={plan4k.MaxWorkUnitsPerPass:N0} | " +
                    $"Sample3StepsMax={max4kStepMs:F2} ms");

                Assert.IsTrue(overviewCold.ComputeGpuMs > 0.0);
                Assert.IsTrue(overviewWarm.ComputeGpuMs > 0.0);
                Assert.IsTrue(preset6Cold.ComputeGpuMs > 0.0);
                Assert.IsTrue(preset6Warm.ComputeGpuMs > 0.0);
                Assert.IsTrue(afterCancelOverview.ComputeGpuMs > 0.0);
                Assert.IsTrue(overviewWarm.DrawGpuMs >= 0.0);
                Assert.AreEqual(GLEnum.NoError, gl.GetError());
            }
            finally
            {
                gl.DeleteProgram(terrainProgram);
            }
        });
    }

    [TestMethod]
    public void AllFiveFamilies_DF64_MatchCpuFp64Reference()
    {
        const int width = 32;
        const int height = 32;
        const int iterations = 48;

        GpuTestRunner.Run((gl, _, _) =>
        {
            using var compute = new MandelbrotCompute(gl, width, height);

            foreach (FractalDefinition def in FractalCatalog.Definitions)
            {
                FractalPreset preset = def.DefaultPreset;
                CpuFractalResult cpu = CpuFractalReference.Compute(
                    def.Kind,
                    width,
                    height,
                    preset.CenterX,
                    preset.CenterY,
                    preset.Zoom,
                    iterations,
                    useF64: true,
                    def.JuliaConstantX,
                    def.JuliaConstantY);

                compute.FractalType = def.Kind;
                compute.JuliaConstantX = def.JuliaConstantX;
                compute.JuliaConstantY = def.JuliaConstantY;
                compute.CenterX = preset.CenterX;
                compute.CenterY = preset.CenterY;
                compute.Zoom = preset.Zoom;
                compute.MaxIterations = iterations;
                compute.CurrentPrecisionMode = PrecisionMode.ForceDF64;

                HeightFieldFrame frame = compute.Compute();
                gl.Finish();

                float[] gpuHeights = GpuTestRunner.ReadHeightTexture(gl, frame.TextureHandle, width, height);
                (uint gpuMinBits, uint gpuMaxBits) = GpuTestRunner.ReadMinMax(gl, frame.BoundsBufferHandle);

                AssertMatchesCpuReference(
                    $"{def.DisplayName} (DF64)",
                    cpu,
                    gpuHeights,
                    gpuMinBits,
                    gpuMaxBits,
                    heightTolerance: 5e-3f,
                    maxBoundaryDivergenceCount: 2,
                    fmaBoundaryTolerance: 0.1f);
            }

            Assert.AreEqual(GLEnum.NoError, gl.GetError());
        });
    }

    [TestMethod]
    public void Preset6_DF64_MatchesFp64AndSplitMultiPass_AndLogsSpeedup()
    {
        GpuTestRunner.Run((gl, _, _) =>
        {
            FractalPreset preset6 = FractalCatalog.Definitions[0].Presets[5];

            // 1. Verify DF64 agrees closely with FP64 at deep Preset 6 coordinates (zoom = 2,500,000)
            const int cmpWidth = 64;
            const int cmpHeight = 64;
            using var cmpCompute = new MandelbrotCompute(gl, cmpWidth, cmpHeight);
            cmpCompute.FractalType = FractalKind.Mandelbrot;
            cmpCompute.CenterX = preset6.CenterX;
            cmpCompute.CenterY = preset6.CenterY;
            cmpCompute.Zoom = preset6.Zoom;
            cmpCompute.MaxIterations = 512;

            cmpCompute.CurrentPrecisionMode = PrecisionMode.ForceFP64;
            HeightFieldFrame fp64Frame = cmpCompute.Compute();
            gl.Finish();
            float[] fp64Pixels = GpuTestRunner.ReadHeightTexture(gl, fp64Frame.TextureHandle, cmpWidth, cmpHeight);

            cmpCompute.CurrentPrecisionMode = PrecisionMode.ForceDF64;
            HeightFieldFrame df64Frame = cmpCompute.Compute();
            gl.Finish();
            float[] df64Pixels = GpuTestRunner.ReadHeightTexture(gl, df64Frame.TextureHandle, cmpWidth, cmpHeight);

            int mismatches = 0;
            for (int i = 0; i < fp64Pixels.Length; i++)
            {
                if (MathF.Abs(fp64Pixels[i] - df64Pixels[i]) > 0.05f)
                    mismatches++;
            }
            Assert.IsTrue(mismatches <= 32, $"Too many DF64 vs FP64 mismatches on deep Preset 6 ({mismatches} of {fp64Pixels.Length}).");

            // 2. Verify DF64 multi-pass + partial tile split matches single-pass DF64
            using var splitCompute = new MandelbrotCompute(gl, 37, 19);
            splitCompute.FractalType = FractalKind.Mandelbrot;
            splitCompute.CenterX = preset6.CenterX;
            splitCompute.CenterY = preset6.CenterY;
            splitCompute.Zoom = preset6.Zoom;
            splitCompute.MaxIterations = 64;
            splitCompute.CurrentPrecisionMode = PrecisionMode.ForceDF64;

            HeightFieldFrame df64Unsplit = splitCompute.Compute();
            gl.Finish();
            float[] unsplitPixels = GpuTestRunner.ReadHeightTexture(gl, df64Unsplit.TextureHandle, 37, 19);

            splitCompute.MaxPassWorkUnits = 32L * 19L * 16L * 8L;
            DispatchPlan splitPlan = splitCompute.PlanDispatch();
            Assert.IsTrue(splitPlan.TileCount > 1 && splitPlan.PassesPerTile > 1);
            HeightFieldFrame df64Split = splitCompute.Compute();
            gl.Finish();
            float[] splitPixels = GpuTestRunner.ReadHeightTexture(gl, df64Split.TextureHandle, 37, 19);
            for (int i = 0; i < unsplitPixels.Length; i++)
                Assert.AreEqual(unsplitPixels[i], splitPixels[i], 1e-6f, $"DF64 split mismatch at pixel {i}.");

            // 3. Warm GPU benchmark comparing 1024x1024 Preset 6: ForceDF64 vs ForceFP64
            using var timerQueries = new GpuTimerQueryPool(gl);
            using var benchCompute = new MandelbrotCompute(gl, 1024, 1024, timerQueries);
            var timings = new List<CompletedGpuTiming>();

            double MeasureWarmGpuMs(PrecisionMode mode)
            {
                benchCompute.FractalType = FractalKind.Mandelbrot;
                benchCompute.CenterX = preset6.CenterX;
                benchCompute.CenterY = preset6.CenterY;
                benchCompute.Zoom = preset6.Zoom;
                benchCompute.MaxIterations = preset6.Iterations;
                benchCompute.CurrentPrecisionMode = mode;
                benchCompute.Compute(); // warm compile
                gl.Finish();
                timerQueries.PollCompleted(timings);

                benchCompute.CenterX = preset6.CenterX + 1e-11;
                ulong jobId = benchCompute.BeginCompute();
                double totalGpuMs = 0.0;
                while (benchCompute.HasPendingCompute)
                {
                    benchCompute.StepCompute(12.0);
                    timerQueries.PollCompleted(timings);
                    foreach (CompletedGpuTiming t in timings)
                    {
                        if (t.JobId == jobId && t.Category == GpuTimingCategory.Compute)
                            totalGpuMs += t.ElapsedMs;
                    }
                    Thread.Sleep(0);
                }

                long deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 5;
                while (Stopwatch.GetTimestamp() < deadline && totalGpuMs <= 0.0)
                {
                    gl.Flush();
                    timerQueries.PollCompleted(timings);
                    foreach (CompletedGpuTiming t in timings)
                    {
                        if (t.JobId == jobId && t.Category == GpuTimingCategory.Compute)
                            totalGpuMs += t.ElapsedMs;
                    }
                    Thread.Sleep(1);
                }

                return totalGpuMs;
            }

            double fp64Ms = MeasureWarmGpuMs(PrecisionMode.ForceFP64);
            double df64Ms = MeasureWarmGpuMs(PrecisionMode.ForceDF64);
            Console.WriteLine($"[GPU Benchmark] Preset6 1024x1024 Warm | FP64={fp64Ms:F2} ms | DF64={df64Ms:F2} ms | Speedup={fp64Ms / Math.Max(df64Ms, 0.001):F2}x");
            Assert.IsTrue(fp64Ms > 0.0 && df64Ms > 0.0);
            Assert.AreEqual(GLEnum.NoError, gl.GetError());
        });
    }

    [TestMethod]
    public void TwoStageCoarsePreview_PublishesIsolatedPreviewThenRefinesAndCancelsCleanly()
    {
        GpuTestRunner.Run((gl, _, _) =>
        {
            using var compute = new MandelbrotCompute(gl, 768, 768) { EnableCoarsePreview = true };

            FractalPreset overview = FractalCatalog.Definitions[0].Presets[0];
            compute.FractalType = FractalKind.Mandelbrot;
            compute.CenterX = overview.CenterX;
            compute.CenterY = overview.CenterY;
            compute.Zoom = overview.Zoom;
            compute.MaxIterations = overview.Iterations;
            compute.CurrentPrecisionMode = PrecisionMode.Auto;
            HeightFieldFrame overviewFrame = compute.Compute();
            Assert.IsFalse(overviewFrame.IsPreview);
            Assert.IsTrue(overviewFrame.IsComplete);

            // Start a heavy multi-pass job and verify Stage 1 coarse preview publishes before Stage 2 finishes
            FractalPreset preset6 = FractalCatalog.Definitions[0].Presets[5];
            compute.CenterX = preset6.CenterX;
            compute.CenterY = preset6.CenterY;
            compute.Zoom = preset6.Zoom;
            compute.MaxIterations = 16_384;
            compute.CurrentPrecisionMode = PrecisionMode.ForceFP64;

            ulong jobId = compute.BeginCompute();
            HeightFieldFrame? previewFrame = null;
            for (int step = 0; step < 50 && previewFrame == null; step++)
            {
                previewFrame = compute.StepCompute(12.0);
                if (previewFrame == null)
                    Thread.Sleep(2);
            }

            Assert.IsNotNull(previewFrame, "Expected Stage 1 coarse preview frame to publish cleanly.");
            Assert.IsTrue(previewFrame.IsPreview);
            Assert.IsFalse(previewFrame.IsComplete);
            Assert.AreEqual(jobId, previewFrame.JobId);
            Assert.AreNotEqual(overviewFrame.TextureHandle, previewFrame.TextureHandle);
            Assert.IsTrue(previewFrame.Width >= 64 && previewFrame.Width <= 192);

            // Pump Stage 2 to completion and verify full-resolution replacement
            HeightFieldFrame? fullFrame = null;
            for (int step = 0; step < 2000 && fullFrame == null; step++)
            {
                HeightFieldFrame? result = compute.StepCompute(12.0);
                if (result != null)
                {
                    Assert.IsTrue(result.IsComplete);
                    Assert.IsFalse(result.IsPreview);
                    fullFrame = result;
                }
                else
                {
                    Thread.Sleep(1);
                }
            }

            Assert.IsNotNull(fullFrame, "Expected Stage 2 full-resolution frame to complete.");
            Assert.AreEqual(768, fullFrame.Width);
            Assert.AreEqual(768, fullFrame.Height);
            Assert.AreEqual(jobId, fullFrame.JobId);

            // Repeated cancellations mid-preview / mid-stage-2 stabilize live GL surface count
            for (int cycle = 0; cycle < 6; cycle++)
            {
                compute.CenterX = preset6.CenterX;
                compute.CenterY = preset6.CenterY;
                compute.Zoom = preset6.Zoom;
                compute.MaxIterations = 50_000_000;
                compute.CurrentPrecisionMode = PrecisionMode.ForceFP64;
                compute.BeginCompute();
                compute.StepCompute(12.0);
                Thread.Sleep(2);
                compute.StepCompute(12.0);

                compute.CenterX = overview.CenterX;
                compute.CenterY = overview.CenterY;
                compute.Zoom = overview.Zoom;
                compute.MaxIterations = overview.Iterations;
                compute.CurrentPrecisionMode = PrecisionMode.Auto;
                HeightFieldFrame recovered = compute.Compute();
                Assert.IsTrue(recovered.IsComplete);
            }

            gl.Finish();
            compute.StepCompute(0);
            Assert.IsTrue(compute.LiveSurfaceCount <= 5, $"Surface count did not stabilize: {compute.LiveSurfaceCount}");
            Assert.AreEqual(GLEnum.NoError, gl.GetError());
        });
    }

    [TestMethod]
    public unsafe void MsaaDefaultFramebuffer_DepthPickingAndBgraScreenshot_SucceedWithoutGlError()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"MandelbrotGpuMsaaShot-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            GpuTestRunner.Run((gl, window, _) =>
            {
                gl.Enable(EnableCap.DepthTest);
                gl.Enable(EnableCap.Blend);
                gl.Enable(EnableCap.Multisample);
                gl.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
                gl.ClearColor(0.02f, 0.02f, 0.05f, 1.0f);

                using var compute = new MandelbrotCompute(gl, 128, 128);
                FractalPreset overview = FractalCatalog.Definitions[0].Presets[0];
                compute.FractalType = FractalKind.Mandelbrot;
                compute.CenterX = overview.CenterX;
                compute.CenterY = overview.CenterY;
                compute.Zoom = overview.Zoom;
                compute.MaxIterations = overview.Iterations;
                compute.CurrentPrecisionMode = PrecisionMode.Auto;
                HeightFieldFrame frame = compute.Compute();

                uint terrainProgram = CreateTerrainProgram(gl);
                using var renderer = new HeightFieldRenderer(gl, terrainProgram);
                try
                {
                    renderer.SetRenderMeshResolution(64);
                    renderer.UploadPalette(ColorPalette.GeneratePalette(0));

                    int fbW = window.FramebufferSize.X > 0 ? window.FramebufferSize.X : 64;
                    int fbH = window.FramebufferSize.Y > 0 ? window.FramebufferSize.Y : 64;
                    gl.Viewport(0, 0, (uint)fbW, (uint)fbH);
                    gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);

                    var camera = new Camera();
                    float aspect = (float)fbW / fbH;
                    Matrix4x4 view = camera.GetViewMatrix();
                    Matrix4x4 projection = camera.GetActiveProjectionMatrix(aspect);

                    renderer.Render(
                        Matrix4x4.Identity,
                        view,
                        projection,
                        Vector3.Normalize(new Vector3(0.5f, 1.0f, 0.3f)),
                        camera.Position,
                        frame,
                        overview.HeightScale,
                        ColorPalette.GetPaletteCycles(0),
                        ShadingMode.Full,
                        wireframeMode: false);

                    // 1. Depth picking read on 4x MSAA default framebuffer
                    while (gl.GetError() != GLEnum.NoError) { }
                    float depth = 1.0f;
                    int centerX = fbW / 2;
                    int centerY = fbH / 2;
                    gl.ReadPixels(centerX, centerY, 1, 1, Silk.NET.OpenGL.PixelFormat.DepthComponent, PixelType.Float, &depth);
                    Assert.AreEqual(GLEnum.NoError, gl.GetError(), "Depth ReadPixels on 4x MSAA default framebuffer raised an OpenGL error.");
                    Assert.IsTrue(depth > 0f && depth < 0.99999f, $"Expected terrain depth at viewport center, got {depth}.");

                    float ndcZ = (depth * 2f) - 1f;
                    Assert.IsTrue(TerrainRayPicker.TryUnprojectNdc(0f, 0f, ndcZ, view * projection, out Vector3 worldHit));
                    Assert.IsTrue(TerrainRayPicker.TryMapWorldXZToFractal(
                        worldHit,
                        frame.Width,
                        frame.Height,
                        frame.CenterX,
                        frame.CenterY,
                        frame.Zoom,
                        out double fractalX,
                        out double fractalY));
                    Assert.AreEqual(overview.CenterX, fractalX, 0.15);
                    Assert.AreEqual(overview.CenterY, fractalY, 0.15);

                    // 2. BGRA color read on 4x MSAA default framebuffer + PNG/JSON export
                    byte[] bgraPixels = new byte[fbW * fbH * 4];
                    gl.PixelStore(PixelStoreParameter.PackAlignment, 1);
                    gl.ReadBuffer(ReadBufferMode.Back);
                    fixed (byte* ptr = bgraPixels)
                    {
                        gl.ReadPixels(0, 0, (uint)fbW, (uint)fbH, Silk.NET.OpenGL.PixelFormat.Bgra, PixelType.UnsignedByte, ptr);
                    }
                    Assert.AreEqual(GLEnum.NoError, gl.GetError(), "BGRA ReadPixels on 4x MSAA default framebuffer raised an OpenGL error.");

                    bool hasRenderedTerrainColor = false;
                    for (int i = 0; i < bgraPixels.Length; i += 4)
                    {
                        // Clear color ~(13, 5, 5) in BGRA; terrain pixels will differ noticeably
                        if (bgraPixels[i] > 20 || bgraPixels[i + 1] > 20 || bgraPixels[i + 2] > 20)
                        {
                            hasRenderedTerrainColor = true;
                            break;
                        }
                    }
                    Assert.IsTrue(hasRenderedTerrainColor, "Rendered 4x MSAA framebuffer appears blank.");

                    var metadata = new ViewBookmark(
                        1, "MSAA Capture", DateTime.UtcNow, FractalKind.Mandelbrot,
                        frame.CenterX, frame.CenterY, frame.Zoom, frame.MaxIterations,
                        false, overview.HeightScale, -0.8, 0.156, 0, PrecisionMode.Auto,
                        camera.Azimuth, camera.Elevation, camera.Distance, 0f, 0f, 0f, false);

                    (string pngPath, string jsonPath) = ScreenshotExporter.SaveCaptureWithMetadata(
                        bgraPixels, fbW, fbH, metadata, tempDir);

                    Assert.IsTrue(File.Exists(pngPath) && new FileInfo(pngPath).Length > 0);
                    Assert.IsTrue(File.Exists(jsonPath) && new FileInfo(jsonPath).Length > 0);
                    byte[] pngBytes = File.ReadAllBytes(pngPath);
                    byte[] expectedMagic = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
                    CollectionAssert.AreEqual(expectedMagic, pngBytes[..8]);
                }
                finally
                {
                    gl.DeleteProgram(terrainProgram);
                }
            }, samples: 4);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void MirroredTerrain_IsTheMirrorImageIncludingShadows()
    {
        GpuTestRunner.Run((gl, window, _) =>
        {
            gl.Enable(EnableCap.DepthTest);
            gl.ClearColor(0.02f, 0.02f, 0.05f, 1.0f);

            using var compute = new MandelbrotCompute(gl, 256, 256);
            FractalPreset seahorse = FractalCatalog.Definitions[0].Presets[1];
            compute.FractalType = FractalKind.Mandelbrot;
            compute.CenterX = seahorse.CenterX;
            compute.CenterY = seahorse.CenterY;
            compute.Zoom = seahorse.Zoom;
            compute.MaxIterations = seahorse.Iterations;
            compute.CurrentPrecisionMode = PrecisionMode.Auto;
            HeightFieldFrame frame = compute.Compute();

            uint terrainProgram = CreateTerrainProgram(gl);
            try
            {
                using var renderer = new HeightFieldRenderer(gl, terrainProgram);
                renderer.SetRenderMeshResolution(256);
                renderer.UploadPalette(ColorPalette.GeneratePalette(0));
                int fbW = window.FramebufferSize.X > 0 ? window.FramebufferSize.X : window.Size.X;
                int fbH = window.FramebufferSize.Y > 0 ? window.FramebufferSize.Y : window.Size.Y;
                gl.Viewport(0, 0, (uint)fbW, (uint)fbH);

                // The default camera sits on the imaginary axis, so mirroring the scene in X leaves the camera in place.
                var camera = new Camera();
                Matrix4x4 view = camera.GetViewMatrix();
                Matrix4x4 projection = camera.GetActiveProjectionMatrix((float)fbW / fbH);
                // A low light along the real axis casts long shadows that change side when the scene is mirrored.
                VisualSettings shadowed = VisualSettings.Default with { HeightShadowsEnabled = true, LightAzimuthDegrees = -20f, LightElevationDegrees = 10f };
                Vector3 light = shadowed.GetLightDirection();

                byte[] Render(Matrix4x4 model, Vector3 lightDir, VisualSettings visual)
                {
                    gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
                    renderer.Render(model, view, projection, lightDir, camera.Position, frame, 1.0f,
                        ColorPalette.GetPaletteCycles(0), ShadingMode.Full, wireframeMode: false, visualSettings: visual);
                    gl.Finish();
                    return ReadBackBufferBgra(gl, fbW, fbH);
                }

                byte[] mirrored = Render(HeightFieldRenderer.WorldFromModel, light, shadowed);
                byte[] unshadowed = Render(HeightFieldRenderer.WorldFromModel, light, shadowed with { HeightShadowsEnabled = false });
                byte[] plain = Render(Matrix4x4.Identity, new Vector3(-light.X, light.Y, light.Z), shadowed);
                Assert.AreEqual(GLEnum.NoError, gl.GetError());

                double MeanDifference(byte[] a, byte[] b, bool mirrorB)
                {
                    long sum = 0;
                    for (int y = 0; y < fbH; y++)
                    {
                        for (int x = 0; x < fbW; x++)
                        {
                            int ia = (y * fbW + x) * 4;
                            int ib = (y * fbW + (mirrorB ? fbW - 1 - x : x)) * 4;
                            sum += Math.Abs(a[ia] - b[ib]) + Math.Abs(a[ia + 1] - b[ib + 1]) + Math.Abs(a[ia + 2] - b[ib + 2]);
                        }
                    }
                    return sum / (3.0 * fbW * fbH);
                }

                double shadowEffect = MeanDifference(mirrored, unshadowed, mirrorB: false);
                double mirrorError = MeanDifference(mirrored, plain, mirrorB: true);
                Console.WriteLine($"[Mirror] shadow effect {shadowEffect:F3}, mirror error {mirrorError:F3}");
                Assert.IsTrue(shadowEffect > 0.5, $"The low light must cast visible shadows (mean change {shadowEffect:F3}).");
                // The reference GPU rendered an exact mirror image. Shadows marched in the wrong direction gave about a quarter of the shadow effect.
                Assert.IsTrue(mirrorError < shadowEffect * 0.08,
                    $"The mirrored terrain must be the mirror image, shadows included (error {mirrorError:F3}, shadow effect {shadowEffect:F3}).");
            }
            finally
            {
                gl.DeleteProgram(terrainProgram);
            }
        }, width: 256, height: 192);
    }

    [TestMethod]
    public void F1_ActiveShaderStorageBlocks_BoundWithSufficientStorage_AcrossAllPrecisionsAndPaths()
    {
        GpuTestRunner.Run((gl, _, _) =>
        {
            using var compute = new MandelbrotCompute(gl, 64, 64) { EnableCoarsePreview = true };
            FractalPreset overview = FractalCatalog.Definitions[0].Presets[0];
            FractalPreset preset6 = FractalCatalog.Definitions[0].Presets[5];

            // 1. Fresh context first overview dispatch (single-pass FP32 — now tracked by fence!)
            compute.FractalType = FractalKind.Mandelbrot;
            compute.CenterX = overview.CenterX;
            compute.CenterY = overview.CenterY;
            compute.Zoom = overview.Zoom;
            compute.MaxIterations = 48;
            compute.CurrentPrecisionMode = PrecisionMode.Auto;
            compute.BeginCompute();
            Assert.IsNull(compute.StepCompute(0), "Single-dispatch job should wait for GPU fence before reporting completion.");
            AssertActiveStorageBlocksBound(gl, compute.LastDispatchedProgramHandle);
            HeightFieldFrame? fp32Frame = null;
            for (int step = 0; step < 500 && fp32Frame == null; step++)
            {
                fp32Frame = compute.StepCompute(0);
                if (fp32Frame == null)
                    Thread.Sleep(1);
            }
            Assert.IsNotNull(fp32Frame);
            Assert.IsTrue(compute.LastCompletedJobConfirmedByFence);
            gl.Finish();

            CpuFractalResult cpuFp32 = CpuFractalReference.Compute(
                FractalKind.Mandelbrot, 64, 64, overview.CenterX, overview.CenterY, overview.Zoom, 48, useF64: false);
            float[] gpuFp32 = GpuTestRunner.ReadHeightTexture(gl, fp32Frame.TextureHandle, 64, 64);
            (uint minFp32, uint maxFp32) = GpuTestRunner.ReadMinMax(gl, fp32Frame.BoundsBufferHandle);
            AssertMatchesCpuReference("F1 Overview (FP32)", cpuFp32, gpuFp32, minFp32, maxFp32, 5e-3f, 8, 0.1f);

            // 2. First preview dispatch in DF64 and FP64
            compute.Resize(512, 512);
            compute.CenterX = preset6.CenterX;
            compute.CenterY = preset6.CenterY;
            compute.Zoom = preset6.Zoom;
            compute.MaxIterations = 4096;
            foreach (PrecisionMode mode in new[] { PrecisionMode.ForceDF64, PrecisionMode.ForceFP64 })
            {
                compute.CurrentPrecisionMode = mode;
                compute.BeginCompute();
                compute.StepCompute(0); // Submits Stage 1 preview pass
                AssertActiveStorageBlocksBound(gl, compute.LastDispatchedProgramHandle);
                gl.Finish();
            }

            // 3. Multi-pass continuation dispatches across FP32, DF64, FP64
            compute.Resize(37, 19);
            compute.EnableCoarsePreview = false;
            compute.CenterX = overview.CenterX;
            compute.CenterY = overview.CenterY;
            compute.Zoom = overview.Zoom;
            compute.MaxIterations = 38;
            foreach (ComputePrecision prec in new[] { ComputePrecision.FP32, ComputePrecision.DF64, ComputePrecision.FP64 })
            {
                compute.CurrentPrecisionMode = prec switch
                {
                    ComputePrecision.FP32 => PrecisionMode.ForceFP32,
                    ComputePrecision.DF64 => PrecisionMode.ForceDF64,
                    _ => PrecisionMode.ForceFP64
                };
                long weight = prec switch
                {
                    ComputePrecision.FP32 => 1L,
                    ComputePrecision.DF64 => 8L,
                    _ => 64L
                };
                compute.MaxPassWorkUnits = 32L * 19L * 16L * weight;
                DispatchPlan plan = compute.PlanDispatch();
                Assert.IsTrue(plan.PassesPerTile > 1, $"Expected continuation passes for {prec}.");

                compute.BeginCompute();
                HeightFieldFrame? frame = null;
                while (frame == null)
                {
                    frame = compute.StepCompute(0);
                    if (compute.LastDispatchedProgramHandle != 0)
                        AssertActiveStorageBlocksBound(gl, compute.LastDispatchedProgramHandle, minOrbitBufferBytes: 32 * 19 * 48);
                }

                gl.Finish();
                CpuFractalResult cpuRef = CpuFractalReference.Compute(
                    FractalKind.Mandelbrot, 37, 19, overview.CenterX, overview.CenterY, overview.Zoom, 38, useF64: prec != ComputePrecision.FP32);
                float[] gpuHeights = GpuTestRunner.ReadHeightTexture(gl, frame.TextureHandle, 37, 19);
                (uint gMin, uint gMax) = GpuTestRunner.ReadMinMax(gl, frame.BoundsBufferHandle);
                AssertMatchesCpuReference(
                    $"F1 MultiPass ({prec})",
                    cpuRef,
                    gpuHeights,
                    gMin,
                    gMax,
                    prec == ComputePrecision.FP64 ? 2e-3f : 5e-3f,
                    prec == ComputePrecision.FP64 ? 0 : 4,
                    prec == ComputePrecision.FP64 ? 0f : 0.1f);
            }

            // 4. Switch back to single-pass (small orbit SSBO) and confirm full orbit SSBO capacity remains usable after
            compute.MaxPassWorkUnits = MandelbrotCompute.DefaultMaxPassWorkUnits;
            compute.CurrentPrecisionMode = PrecisionMode.ForceFP32;
            compute.BeginCompute();
            Assert.IsNull(compute.StepCompute(0));
            AssertActiveStorageBlocksBound(gl, compute.LastDispatchedProgramHandle);
            HeightFieldFrame? singleAgain = null;
            for (int step = 0; step < 500 && singleAgain == null; step++)
            {
                singleAgain = compute.StepCompute(0);
                if (singleAgain == null)
                    Thread.Sleep(1);
            }
            Assert.IsNotNull(singleAgain);
            Assert.AreEqual(GLEnum.NoError, gl.GetError());
        });
    }

    private static unsafe void AssertActiveStorageBlocksBound(GL gl, uint program, int minOrbitBufferBytes = 0)
    {
        Assert.AreNotEqual(0u, program, "Expected a valid compute program handle.");
        gl.GetProgramInterface(program, ProgramInterface.ShaderStorageBlock, ProgramInterfacePName.ActiveResources, out int activeBlocks);
        Assert.IsTrue(activeBlocks >= 3, $"Expected at least 3 active SSBOs, found {activeBlocks}.");

        ReadOnlySpan<ProgramResourceProperty> props =
        [
            ProgramResourceProperty.BufferBinding,
            ProgramResourceProperty.BufferDataSize
        ];
        Span<int> values = stackalloc int[2];

        for (uint i = 0; i < (uint)activeBlocks; i++)
        {
            gl.GetProgramResource(program, ProgramInterface.ShaderStorageBlock, i, props, out _, values);
            int bindingIndex = values[0];
            int requiredDataSize = values[1];

            gl.GetInteger(GetPName.ShaderStorageBufferBinding, (uint)bindingIndex, out int boundBuffer);
            Assert.IsTrue(boundBuffer > 0, $"Active SSBO #{i} (binding {bindingIndex}) is unbound (0).");

            gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, (uint)boundBuffer);
            gl.GetBufferParameter(BufferTargetARB.ShaderStorageBuffer, BufferPNameARB.Size, out int actualSize);
            gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, 0);

            int minRequired = Math.Max(requiredDataSize, 4);
            if (bindingIndex == 2 && minOrbitBufferBytes > 0)
                minRequired = Math.Max(minRequired, minOrbitBufferBytes);

            Assert.IsTrue(
                actualSize >= minRequired,
                $"SSBO binding {bindingIndex} size {actualSize} B is smaller than required {minRequired} B (BlockDataSize={requiredDataSize}).");
        }

        Assert.AreEqual(GLEnum.NoError, gl.GetError());
    }

    [TestMethod]
    public void F2_ContinuousNavigation_PublishesMultiplePreviewsAndHandlesZoomAndSwitches()
    {
        GpuTestRunner.Run((gl, window, _) =>
        {
            using var app = new MandelbrotApp();
            app.InitializeHeadless(gl, window);

            // Switch Latency -> Balanced -> Quality and enable Preset 6 (2048x2048)
            while (app.CurrentPerformanceSettings.Profile != PerformanceProfile.Quality)
                app.DispatchTestCommand(SilkKey.N);

            Assert.IsTrue(app.AdaptiveResolutionEnabled);
            app.DispatchTestCommand(SilkKey.Number6);

            const double dt = 1.0 / 60.0;
            static (double PreviewMs, double CompleteMs) PumpToCompletion(MandelbrotApp appInstance, double stepDt)
            {
                long startTs = Stopwatch.GetTimestamp();
                double previewMs = -1.0;
                ulong initialJobId = appInstance.CurrentDisplayedFrame?.JobId ?? 0;

                for (int i = 0; i < 4000; i++)
                {
                    appInstance.StepHeadlessFrame(stepDt);
                    HeightFieldFrame? displayed = appInstance.CurrentDisplayedFrame;
                    if (previewMs < 0.0 && displayed != null && displayed.JobId != initialJobId && displayed.IsPreview)
                        previewMs = Stopwatch.GetElapsedTime(startTs).TotalMilliseconds;

                    HudSnapshot snap = appInstance.GetHudSnapshot();
                    if (!snap.IsComputing && displayed is { IsComplete: true } && displayed.JobId != initialJobId)
                    {
                        double completeMs = Stopwatch.GetElapsedTime(startTs).TotalMilliseconds;
                        if (previewMs < 0.0)
                            previewMs = completeMs;
                        return (previewMs, completeMs);
                    }

                    Thread.Sleep(4);
                }

                Assert.Fail("Timed out waiting for headless compute completion.");
                return (0.0, 0.0);
            }

            (double autoPreviewMs, double autoCompleteMs) = PumpToCompletion(app, dt);
            Assert.IsNotNull(app.CurrentDisplayedFrame);
            Assert.AreEqual(2048, app.CurrentDisplayedFrame.Width);
            Assert.IsTrue(app.CurrentDisplayedFrame.PrecisionMode.Contains("DF64", StringComparison.Ordinal),
                $"Expected Auto Quality Preset 6 to resolve DF64, got '{app.CurrentDisplayedFrame.PrecisionMode}'.");
            Console.WriteLine(
                $"[Quality Benchmark] Preset6 2048x2048 {app.CurrentDisplayedFrame.PrecisionMode} | " +
                $"Preview={autoPreviewMs:F1} ms | Complete={autoCompleteMs:F1} ms");

            // Measure Forced FP64 on the same Quality Preset 6 2048x2048 view
            while (app.CurrentPrecisionMode != PrecisionMode.ForceFP64)
                app.DispatchTestCommand(SilkKey.M);
            (double fp64PreviewMs, double fp64CompleteMs) = PumpToCompletion(app, dt);
            Console.WriteLine(
                $"[Quality Benchmark] Preset6 2048x2048 {app.CurrentDisplayedFrame!.PrecisionMode} | " +
                $"Preview={fp64PreviewMs:F1} ms | Complete={fp64CompleteMs:F1} ms");

            // Restore Auto (DF64) and let Preset 6 settle before continuous navigation checks
            while (app.CurrentPrecisionMode != PrecisionMode.Auto)
                app.DispatchTestCommand(SilkKey.M);
            PumpToCompletion(app, dt);

            // Hold D continuously: verify multiple distinct previews publish with advancing CenterX while moving
            var previewCenters = new List<double>();
            ulong lastSeenPreviewJob = app.CurrentDisplayedFrame!.JobId;
            app.SetSyntheticHeldKey(SilkKey.D, true);
            for (int step = 0; step < 120; step++)
            {
                app.StepHeadlessFrame(dt);
                HeightFieldFrame? cur = app.CurrentDisplayedFrame;
                if (cur != null && cur.JobId != lastSeenPreviewJob)
                {
                    lastSeenPreviewJob = cur.JobId;
                    previewCenters.Add(cur.CenterX);
                }
                Assert.IsTrue(app.LiveComputeSurfaceCount <= 6, $"Live surface count exceeded bound: {app.LiveComputeSurfaceCount}");
                Thread.Sleep(8);
            }

            // Release D and wait for full completion matching the latest requested coordinates
            app.SetSyntheticHeldKey(SilkKey.D, false);
            HudSnapshot requestedAfterRelease = app.GetHudSnapshot();
            for (int step = 0; step < 2000; step++)
            {
                app.StepHeadlessFrame(dt);
                HeightFieldFrame? cur = app.CurrentDisplayedFrame;
                if (cur != null && cur.JobId != lastSeenPreviewJob && cur.IsPreview)
                {
                    lastSeenPreviewJob = cur.JobId;
                    previewCenters.Add(cur.CenterX);
                }
                if (!app.GetHudSnapshot().IsComputing && cur is { IsComplete: true } && Math.Abs(cur.CenterX - requestedAfterRelease.CenterX) <= 1e-15)
                    break;
                Thread.Sleep(4);
            }

            Assert.IsTrue(previewCenters.Count >= 2, $"Expected multiple previews during continuous D pan, observed {previewCenters.Count}.");
            for (int i = 1; i < previewCenters.Count; i++)
                Assert.IsTrue(previewCenters[i] > previewCenters[i - 1], "Expected preview CenterX to advance monotonically while holding D.");

            HeightFieldFrame settledAfterPan = app.CurrentDisplayedFrame!;
            Assert.IsTrue(settledAfterPan.IsComplete);
            Assert.AreEqual(requestedAfterRelease.CenterX, settledAfterPan.CenterX, 1e-15);
            Assert.AreEqual(requestedAfterRelease.CenterY, settledAfterPan.CenterY, 1e-15);
            Assert.AreEqual(requestedAfterRelease.Zoom, settledAfterPan.Zoom, 1e-9);

            // Continuous zoom (+), then switch fractal (T -> Julia) and resolution tier (G) mid-movement
            app.SetSyntheticHeldKey(SilkKey.KeypadAdd, true);
            for (int step = 0; step < 15; step++)
            {
                app.StepHeadlessFrame(dt);
                Thread.Sleep(4);
            }

            app.DispatchTestCommand(SilkKey.T); // Switch to Julia immediately (hard invalidation)
            app.DispatchTestCommand(SilkKey.G); // Cycle resolution tier immediately (hard invalidation)
            int expectedResolution = app.ComputeResolution;
            bool seenJulia = false;

            for (int step = 0; step < 10; step++)
            {
                app.StepHeadlessFrame(dt);
                if (app.CurrentDisplayedFrame is { } displayedAfterSwitch)
                {
                    if (displayedAfterSwitch.FractalType == FractalKind.Julia)
                        seenJulia = true;
                    else if (seenJulia)
                        Assert.Fail("Superseded Mandelbrot job replaced switched Julia view during zoom.");
                }
                Thread.Sleep(4);
            }

            app.SetSyntheticHeldKey(SilkKey.KeypadAdd, false);
            for (int step = 0; step < 2000; step++)
            {
                app.StepHeadlessFrame(dt);
                HeightFieldFrame? cur = app.CurrentDisplayedFrame;
                if (cur != null)
                {
                    if (cur.FractalType == FractalKind.Julia)
                        seenJulia = true;
                    else if (seenJulia)
                        Assert.Fail("Superseded Mandelbrot job replaced switched Julia view after release.");
                }

                if (!app.GetHudSnapshot().IsComputing && cur is { IsComplete: true, FractalType: FractalKind.Julia })
                    break;
                Thread.Sleep(4);
            }

            Assert.IsTrue(seenJulia, "Expected switched Julia view to publish cleanly.");

            HeightFieldFrame finalFrame = app.CurrentDisplayedFrame!;
            Assert.IsTrue(finalFrame.IsComplete);
            Assert.AreEqual(FractalKind.Julia, finalFrame.FractalType);
            Assert.AreEqual(expectedResolution, finalFrame.Width);
            Assert.IsTrue(app.LiveComputeSurfaceCount <= 6, $"Live surface count did not stabilize: {app.LiveComputeSurfaceCount}");
            Assert.AreEqual(GLEnum.NoError, gl.GetError());
        });
    }

    [TestMethod]
    public void F3_SingleDispatchJob_CompletesOnlyAfterFenceSignals()
    {
        GpuTestRunner.Run((gl, _, _) =>
        {
            using var compute = new MandelbrotCompute(gl, 256, 256);
            FractalPreset overview = FractalCatalog.Definitions[0].Presets[0];
            compute.FractalType = FractalKind.Mandelbrot;
            compute.CenterX = overview.CenterX;
            compute.CenterY = overview.CenterY;
            compute.Zoom = overview.Zoom;
            compute.MaxIterations = overview.Iterations;
            compute.CurrentPrecisionMode = PrecisionMode.ForceFP32;

            DispatchPlan plan = compute.PlanDispatch();
            Assert.AreEqual(1, plan.TotalPasses);

            compute.BeginCompute();
            Assert.IsFalse(compute.LastCompletedJobConfirmedByFence);

            HeightFieldFrame? firstStep = compute.StepCompute(0);
            Assert.IsNull(firstStep, "Single-dispatch job must not complete before fence signals.");
            Assert.IsTrue(compute.HasPendingCompute);
            Assert.AreEqual(1, compute.ActiveInFlightFenceCount);
            Assert.IsFalse(compute.LastCompletedJobConfirmedByFence);

            HeightFieldFrame? completed = null;
            for (int i = 0; i < 1000 && completed == null; i++)
            {
                completed = compute.StepCompute(0);
                if (completed == null)
                    Thread.Sleep(1);
            }

            Assert.IsNotNull(completed);
            Assert.IsTrue(completed.IsComplete);
            Assert.IsFalse(compute.HasPendingCompute);
            Assert.AreEqual(0, compute.ActiveInFlightFenceCount);
            Assert.IsTrue(compute.LastCompletedJobConfirmedByFence);
            Assert.AreEqual(GLEnum.NoError, gl.GetError());
        });
    }

    [TestMethod]
    public void F4_ApplicationBookmarkSaveAndLoad_Preserves2DPanAndIndependent3DOrbitState()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"MandelbrotGpuBookmarksF4-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string bookmarkFile = Path.Combine(tempDir, "bookmarks.json");

        try
        {
            GpuTestRunner.Run((gl, window, _) =>
            {
                using var app = new MandelbrotApp();
                app.BookmarkFilePathOverride = bookmarkFile;
                app.InitializeHeadless(gl, window);

                static void PumpSettled(MandelbrotApp appInstance)
                {
                    for (int i = 0; i < 500; i++)
                    {
                        appInstance.StepHeadlessFrame(1.0 / 60.0);
                        if (!appInstance.GetHudSnapshot().IsComputing && appInstance.CurrentDisplayedFrame is { IsComplete: true })
                            return;
                        Thread.Sleep(2);
                    }
                    Assert.Fail("Timed out waiting for compute to settle after loading bookmark.");
                }

                static void AssertMatrixClose(Matrix4x4 expected, Matrix4x4 actual)
                {
                    float tol = 1e-4f;
                    Assert.AreEqual(expected.M11, actual.M11, tol);
                    Assert.AreEqual(expected.M12, actual.M12, tol);
                    Assert.AreEqual(expected.M13, actual.M13, tol);
                    Assert.AreEqual(expected.M21, actual.M21, tol);
                    Assert.AreEqual(expected.M22, actual.M22, tol);
                    Assert.AreEqual(expected.M23, actual.M23, tol);
                    Assert.AreEqual(expected.M31, actual.M31, tol);
                    Assert.AreEqual(expected.M32, actual.M32, tol);
                    Assert.AreEqual(expected.M33, actual.M33, tol);
                    Assert.AreEqual(expected.M41, actual.M41, tol);
                    Assert.AreEqual(expected.M42, actual.M42, tol);
                    Assert.AreEqual(expected.M43, actual.M43, tol);
                }

                // 1. Orbit + pan in 3D and save 3D bookmark (#1)
                app.ActiveCamera.Orbit(42f, -12f);
                app.ActiveCamera.Zoom(1.5f);
                app.ActiveCamera.Pan(18f, -9f);
                Vector3 saved3dTarget = app.ActiveCamera.Target;
                float savedAzimuth = app.ActiveCamera.Azimuth;
                float savedElevation = app.ActiveCamera.Elevation;
                float savedDistance = app.ActiveCamera.Distance;
                Matrix4x4 saved3dView = app.ActiveCamera.GetViewMatrix();
                app.DispatchTestCommand(SilkKey.B);

                // 2. Toggle Space into 2D top-down mode, pan to ~(0.875, 0, -0.7), and save 2D bookmark (#2)
                app.DispatchTestCommand(SilkKey.Space);
                Assert.IsTrue(app.ActiveCamera.IsTopDownMode);
                app.ActiveCamera.Pan(-50f, -40f);
                Vector3 saved2dTarget = app.ActiveCamera.Target;
                Assert.IsTrue(saved2dTarget.Length() > 0.2f);
                Matrix4x4 saved2dView = app.ActiveCamera.GetViewMatrix();
                app.DispatchTestCommand(SilkKey.B);

                // 3. Perturb camera completely before loading back bookmarks
                app.ActiveCamera.Pan(25f, 30f);
                app.DispatchTestCommand(SilkKey.Space);
                app.ActiveCamera.Orbit(-80f, 15f);
                app.ActiveCamera.Pan(-15f, 12f);

                // 4. First F9 loads newest = 2D bookmark (#2) -> restores exact 2D panned target and view matrix
                app.DispatchTestCommand(SilkKey.F9);
                PumpSettled(app);
                Assert.IsTrue(app.ActiveCamera.IsTopDownMode);
                Assert.AreEqual(saved2dTarget.X, app.ActiveCamera.Target.X, 1e-5f);
                Assert.AreEqual(saved2dTarget.Y, app.ActiveCamera.Target.Y, 1e-5f);
                Assert.AreEqual(saved2dTarget.Z, app.ActiveCamera.Target.Z, 1e-5f);
                AssertMatrixClose(saved2dView, app.ActiveCamera.GetViewMatrix());

                // 5. Pressing Space toggles out of top-down and restores saved 3D orbit state cleanly
                app.DispatchTestCommand(SilkKey.Space);
                Assert.IsFalse(app.ActiveCamera.IsTopDownMode);
                Assert.AreEqual(savedAzimuth, app.ActiveCamera.Azimuth, 1e-4f);
                Assert.AreEqual(savedElevation, app.ActiveCamera.Elevation, 1e-4f);
                Assert.AreEqual(savedDistance, app.ActiveCamera.Distance, 1e-4f);
                Assert.AreEqual(saved3dTarget.X, app.ActiveCamera.Target.X, 1e-5f);
                Assert.AreEqual(saved3dTarget.Y, app.ActiveCamera.Target.Y, 1e-5f);
                Assert.AreEqual(saved3dTarget.Z, app.ActiveCamera.Target.Z, 1e-5f);
                AssertMatrixClose(saved3dView, app.ActiveCamera.GetViewMatrix());

                // 6. Second F9 cycles to 3D bookmark (#1) -> restores 3D mode, target, and view matrix
                app.DispatchTestCommand(SilkKey.F9);
                PumpSettled(app);
                Assert.IsFalse(app.ActiveCamera.IsTopDownMode);
                Assert.AreEqual(saved3dTarget.X, app.ActiveCamera.Target.X, 1e-5f);
                Assert.AreEqual(saved3dTarget.Y, app.ActiveCamera.Target.Y, 1e-5f);
                Assert.AreEqual(saved3dTarget.Z, app.ActiveCamera.Target.Z, 1e-5f);
                AssertMatrixClose(saved3dView, app.ActiveCamera.GetViewMatrix());
                Assert.AreEqual(GLEnum.NoError, gl.GetError());
            });
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void PerfProposal_MatchedBaselineBenchmark()
    {
        GpuTestRunner.Run((gl, window, gpuInfo) =>
        {
            int fbW = window.FramebufferSize.X > 0 ? window.FramebufferSize.X : window.Size.X;
            int fbH = window.FramebufferSize.Y > 0 ? window.FramebufferSize.Y : window.Size.Y;
            Assert.IsTrue(fbW >= 640 && fbH >= 360, $"Expected representative framebuffer, got {fbW}x{fbH}.");

            Console.WriteLine(
                $"[Matched Benchmark] GPU={gpuInfo.Renderer} | Driver={gpuInfo.Version} | " +
                $"Window={window.Size.X}x{window.Size.Y} | ActualFB={fbW}x{fbH} | MSAA=4x | VSync=OFF");

            using var app = new MandelbrotApp();
            app.InitializeHeadless(gl, window);
            if (app.CurrentPerformanceSettings.VSyncEnabled)
                app.DispatchTestCommand(SilkKey.V);

            static double Percentile(List<double> values, double percentile)
            {
                if (values.Count == 0)
                    return 0.0;

                double[] sorted = values.ToArray();
                Array.Sort(sorted);
                double index = (sorted.Length - 1) * percentile;
                int lo = (int)Math.Floor(index);
                int hi = (int)Math.Ceiling(index);
                if (lo == hi)
                    return sorted[lo];
                double t = index - lo;
                return sorted[lo] * (1.0 - t) + sorted[hi] * t;
            }

            static (double MedianDrawMs, double P95DrawMs, double MeanDrawMs) MeasureSettledDrawGpuMs(
                MandelbrotApp appInstance,
                GL glContext,
                int warmupFrames = 6,
                int measuredFrames = 30)
            {
                for (int i = 0; i < warmupFrames; i++)
                {
                    appInstance.StepHeadlessFrame(1.0 / 60.0);
                    glContext.Finish();
                }

                var samples = new List<double>(measuredFrames);
                for (int i = 0; i < measuredFrames; i++)
                {
                    appInstance.StepHeadlessFrame(1.0 / 60.0);
                    glContext.Finish();
                    PerformanceMetrics m = appInstance.LatestPerformanceMetrics;
                    if (!m.DrawGpuMsPending && m.DrawGpuMs > 0.0)
                        samples.Add(m.DrawGpuMs);
                }

                return (Percentile(samples, 0.5), Percentile(samples, 0.95), samples.Count > 0 ? samples.Average() : 0.0);
            }

            static (double MedianDrawMs, double P95DrawMs, int ActiveMesh) MeasureFrozenFrameDrawGpuMs(
                MandelbrotApp appInstance,
                GL glContext,
                int warmupFrames = 4,
                int measuredFrames = 20)
            {
                for (int i = 0; i < warmupFrames; i++)
                {
                    appInstance.RenderHeadlessOnly(1.0 / 60.0);
                    glContext.Finish();
                    appInstance.PollHeadlessTimersOnly();
                }

                var samples = new List<double>(measuredFrames);
                for (int i = 0; i < measuredFrames; i++)
                {
                    appInstance.RenderHeadlessOnly(1.0 / 60.0);
                    glContext.Finish();
                    appInstance.PollHeadlessTimersOnly();
                    PerformanceMetrics m = appInstance.LatestPerformanceMetrics;
                    if (!m.DrawGpuMsPending && m.DrawGpuMs > 0.0)
                        samples.Add(m.DrawGpuMs);
                }

                return (Percentile(samples, 0.5), Percentile(samples, 0.95), appInstance.RenderMeshResolution);
            }

            static (double PreviewMs, double CompleteMs, double ComputeGpuMs, int Steps, int Tiles, int PassesPerTile, double GpuUtilPct)
                RunComputeBenchmark(MandelbrotApp appInstance, IWindow hostWindow, double paceMs)
            {
                // A preview on screen can already belong to the job that this call waits for.
                ulong initialJobId = appInstance.CurrentDisplayedFrame is { IsComplete: true } finished ? finished.JobId : 0;
                long startTs = Stopwatch.GetTimestamp();
                double previewMs = -1.0;
                int steps = 0;
                double frameDt = paceMs > 0.0 ? paceMs / 1000.0 : 1.0 / 60.0;

                while (Stopwatch.GetElapsedTime(startTs).TotalSeconds < 25.0)
                {
                    long stepStart = Stopwatch.GetTimestamp();
                    steps++;
                    appInstance.StepHeadlessFrame(frameDt);
                    hostWindow.SwapBuffers();

                    HeightFieldFrame? displayed = appInstance.CurrentDisplayedFrame;
                    if (previewMs < 0.0 && displayed != null && displayed.JobId != initialJobId && displayed.IsPreview)
                        previewMs = Stopwatch.GetElapsedTime(startTs).TotalMilliseconds;

                    HudSnapshot snap = appInstance.GetHudSnapshot();
                    if (!snap.IsComputing && displayed is { IsComplete: true } && displayed.JobId != initialJobId)
                    {
                        double completeMs = Stopwatch.GetElapsedTime(startTs).TotalMilliseconds;
                        if (previewMs < 0.0)
                            previewMs = completeMs;

                        // Pump briefly so async compute GL_TIME_ELAPSED queries drain completely.
                        double computeGpuMs = snap.Metrics.ComputeGpuMs;
                        for (int q = 0; q < 20; q++)
                        {
                            appInstance.StepHeadlessFrame(1.0 / 120.0);
                            hostWindow.SwapBuffers();
                            computeGpuMs = appInstance.LatestPerformanceMetrics.ComputeGpuMs;
                            if (computeGpuMs > 0.0)
                                break;
                        }

                        (int tiles, int passesPerTile) = appInstance.LastDispatchShape;
                        double gpuUtilPct = completeMs > 0.0 ? Math.Clamp(100.0 * computeGpuMs / completeMs, 0.0, 100.0) : 0.0;
                        return (previewMs, completeMs, computeGpuMs, steps, tiles, passesPerTile, gpuUtilPct);
                    }

                    if (paceMs > 0.0)
                    {
                        double elapsedMs = Stopwatch.GetElapsedTime(stepStart).TotalMilliseconds;
                        int sleepMs = (int)Math.Floor(paceMs - elapsedMs);
                        if (sleepMs > 0)
                            Thread.Sleep(sleepMs);
                    }
                }

                Assert.Fail($"Timed out waiting for compute completion in matched benchmark after {steps} steps.");
                return default;
            }

            static (double FrameP95Ms, double FrameMedianMs, DrawTimingGroupStats ViewStats, DrawTimingGroupStats PreviewStats, DrawTimingGroupStats FullStats, int Previews, int Frames, int MinMesh, int MaxMesh)
                RunNavBenchmark(MandelbrotApp appInstance, GL glContext, IWindow hostWindow, bool orbitDuringNav, bool expectedTopDownMode, int targetFrames = 144)
            {
                // Flush and drain pre-window queries before opening the benchmark collection window.
                glContext.Finish();
                appInstance.PollHeadlessTimersOnly();

                var collector = new NavigationDrawTimingCollector();
                Action<DrawSubmissionRecord> onSubmitted = record => collector.RecordSubmission(record);
                Action<CompletedGpuTiming> onTiming = timing => collector.OnRawTiming(timing);

                ulong lastJobId = appInstance.CurrentDisplayedFrame?.JobId ?? 0;
                int previews = 0;
                int minMesh = int.MaxValue;
                int maxMesh = 0;
                var frameIntervals = new List<double>(targetFrames);
                const double fixedDt = 1.0 / 60.0;

                appInstance.DrawSubmitted += onSubmitted;
                appInstance.RawGpuTimingPolled += onTiming;
                try
                {
                    collector.BeginWindow();
                    appInstance.SetSyntheticHeldKey(SilkKey.D, true);

                    for (int frames = 0; frames < targetFrames; frames++)
                    {
                        long frameStartTs = Stopwatch.GetTimestamp();

                        if (orbitDuringNav)
                            appInstance.ActiveCamera.Orbit(0.4f, 0.05f);

                        appInstance.StepHeadlessFrame(fixedDt);
                        hostWindow.SwapBuffers();

                        frameIntervals.Add(Stopwatch.GetElapsedTime(frameStartTs).TotalMilliseconds);

                        HeightFieldFrame? cur = appInstance.CurrentDisplayedFrame;
                        if (cur != null && cur.JobId != lastJobId && cur.IsPreview)
                        {
                            lastJobId = cur.JobId;
                            previews++;
                        }

                        int activeMesh = appInstance.RenderMeshResolution;
                        if (activeMesh < minMesh) minMesh = activeMesh;
                        if (activeMesh > maxMesh) maxMesh = activeMesh;
                    }

                    collector.EndWindow();
                    appInstance.SetSyntheticHeldKey(SilkKey.D, false);

                    glContext.Flush();
                    var drainSw = Stopwatch.StartNew();
                    while (!collector.AllMeasured && drainSw.Elapsed < TimeSpan.FromSeconds(2.0))
                    {
                        appInstance.PollHeadlessTimersOnly();
                        if (!collector.AllMeasured)
                            Thread.Sleep(0);
                    }
                }
                finally
                {
                    appInstance.SetSyntheticHeldKey(SilkKey.D, false);
                    appInstance.DrawSubmitted -= onSubmitted;
                    appInstance.RawGpuTimingPolled -= onTiming;
                }

                Assert.IsTrue(collector.TotalSubmitted > 0, "Expected submitted draw timings during navigation window.");
                Assert.AreEqual(0, collector.TotalMissing,
                    $"Missing {collector.TotalMissing}/{collector.TotalSubmitted} navigation draw GPU timings after draining.");

                RunComputeBenchmark(appInstance, hostWindow, paceMs: 0.0);

                return (
                    Percentile(frameIntervals, 0.95),
                    Percentile(frameIntervals, 0.5),
                    collector.GetViewStats(expectedTopDownMode),
                    collector.GetGroupStats(expectedTopDownMode, isPreviewFrame: true),
                    collector.GetGroupStats(expectedTopDownMode, isPreviewFrame: false),
                    previews,
                    targetFrames,
                    minMesh,
                    maxMesh);
            }

            static void PerturbCenterBeforePreset6(MandelbrotApp appInstance)
            {
                appInstance.SetSyntheticHeldKey(SilkKey.D, true);
                appInstance.StepHeadlessFrame(1.0 / 60.0);
                appInstance.SetSyntheticHeldKey(SilkKey.D, false);
            }

            // 1. Default Overview (Latency 768x768, Auto=FP32)
            for (int q = 0; q < 10; q++)
            {
                app.StepHeadlessFrame(1.0 / 60.0);
                gl.Finish();
            }
            PerformanceMetrics coldOverview = app.LatestPerformanceMetrics;
            var ovDraw3D = MeasureSettledDrawGpuMs(app, gl);
            app.DispatchTestCommand(SilkKey.Space);
            var ovDraw2D = MeasureSettledDrawGpuMs(app, gl);
            app.DispatchTestCommand(SilkKey.Space);
            app.DispatchTestCommand(SilkKey.Number2);
            RunComputeBenchmark(app, window, paceMs: 0.0);
            app.DispatchTestCommand(SilkKey.R);
            var warmOverview = RunComputeBenchmark(app, window, paceMs: 0.0);

            Console.WriteLine(
                $"[Matched Overview] Latency {app.ComputeResolution}x{app.ComputeResolution} Auto(FP32) | " +
                $"ColdCompletion={coldOverview.CompletionLatencyMs:F2} ms | ColdComputeGPU={coldOverview.ComputeGpuMs:F2} ms | " +
                $"WarmComplete={warmOverview.CompleteMs:F2} ms | WarmComputeGPU={warmOverview.ComputeGpuMs:F2} ms | " +
                $"Draw3DMedian={ovDraw3D.MedianDrawMs:F3} ms (P95={ovDraw3D.P95DrawMs:F3} ms) | " +
                $"Draw2DMedian={ovDraw2D.MedianDrawMs:F3} ms (P95={ovDraw2D.P95DrawMs:F3} ms)");

            // 2. Switch to Quality + VSync OFF + Preset 6 (2048x2048, Auto -> DF64)
            while (app.CurrentPerformanceSettings.Profile != PerformanceProfile.Quality)
                app.DispatchTestCommand(SilkKey.N);
            if (app.CurrentPerformanceSettings.VSyncEnabled)
                app.DispatchTestCommand(SilkKey.V);

            app.DispatchTestCommand(SilkKey.Number6);
            var qAutoCold = RunComputeBenchmark(app, window, paceMs: 0.0);

            PerturbCenterBeforePreset6(app);
            app.DispatchTestCommand(SilkKey.Number6);
            var qAutoWarmUncapped = RunComputeBenchmark(app, window, paceMs: 0.0);

            PerturbCenterBeforePreset6(app);
            app.DispatchTestCommand(SilkKey.Number6);
            var qAutoWarm60Hz = RunComputeBenchmark(app, window, paceMs: 16.67);

            Console.WriteLine(
                $"[Matched Quality Preset6 Auto(DF64)] ColdUncapped: Preview={qAutoCold.PreviewMs:F1} ms | Complete={qAutoCold.CompleteMs:F1} ms | " +
                $"ComputeGPU={qAutoCold.ComputeGpuMs:F2} ms | Steps={qAutoCold.Steps} | Tiles={qAutoCold.Tiles}x{qAutoCold.PassesPerTile} | GpuUtil={qAutoCold.GpuUtilPct:F1}%");
            Console.WriteLine(
                $"[Matched Quality Preset6 Auto(DF64)] WarmUncapped: Preview={qAutoWarmUncapped.PreviewMs:F1} ms | Complete={qAutoWarmUncapped.CompleteMs:F1} ms | " +
                $"ComputeGPU={qAutoWarmUncapped.ComputeGpuMs:F2} ms | Steps={qAutoWarmUncapped.Steps} | GpuUtil={qAutoWarmUncapped.GpuUtilPct:F1}%");
            Console.WriteLine(
                $"[Matched Quality Preset6 Auto(DF64)] Warm60HzPaced: Preview={qAutoWarm60Hz.PreviewMs:F1} ms | Complete={qAutoWarm60Hz.CompleteMs:F1} ms | " +
                $"ComputeGPU={qAutoWarm60Hz.ComputeGpuMs:F2} ms | Steps={qAutoWarm60Hz.Steps} | GpuUtil={qAutoWarm60Hz.GpuUtilPct:F1}%");

            // 3. Quality Preset 6 Forced FP64 (Cold + Warm Uncapped + Warm 60Hz)
            while (app.CurrentPrecisionMode != PrecisionMode.ForceFP64)
                app.DispatchTestCommand(SilkKey.M);
            var qFp64Cold = RunComputeBenchmark(app, window, paceMs: 0.0);

            PerturbCenterBeforePreset6(app);
            app.DispatchTestCommand(SilkKey.Number6);
            var qFp64WarmUncapped = RunComputeBenchmark(app, window, paceMs: 0.0);

            PerturbCenterBeforePreset6(app);
            app.DispatchTestCommand(SilkKey.Number6);
            var qFp64Warm60Hz = RunComputeBenchmark(app, window, paceMs: 16.67);

            Console.WriteLine(
                $"[Matched Quality Preset6 ForcedFP64] ColdUncapped: Preview={qFp64Cold.PreviewMs:F1} ms | Complete={qFp64Cold.CompleteMs:F1} ms | " +
                $"ComputeGPU={qFp64Cold.ComputeGpuMs:F2} ms | Steps={qFp64Cold.Steps} | Tiles={qFp64Cold.Tiles}x{qFp64Cold.PassesPerTile} | GpuUtil={qFp64Cold.GpuUtilPct:F1}%");
            Console.WriteLine(
                $"[Matched Quality Preset6 ForcedFP64] WarmUncapped: Preview={qFp64WarmUncapped.PreviewMs:F1} ms | Complete={qFp64WarmUncapped.CompleteMs:F1} ms | " +
                $"ComputeGPU={qFp64WarmUncapped.ComputeGpuMs:F2} ms | Steps={qFp64WarmUncapped.Steps} | GpuUtil={qFp64WarmUncapped.GpuUtilPct:F1}%");
            Console.WriteLine(
                $"[Matched Quality Preset6 ForcedFP64] Warm60HzPaced: Preview={qFp64Warm60Hz.PreviewMs:F1} ms | Complete={qFp64Warm60Hz.CompleteMs:F1} ms | " +
                $"ComputeGPU={qFp64Warm60Hz.ComputeGpuMs:F2} ms | Steps={qFp64Warm60Hz.Steps} | GpuUtil={qFp64Warm60Hz.GpuUtilPct:F1}%");

            // Restore Auto DF64 Preset 6
            while (app.CurrentPrecisionMode != PrecisionMode.Auto)
                app.DispatchTestCommand(SilkKey.M);
            app.DispatchTestCommand(SilkKey.Number6);
            RunComputeBenchmark(app, window, paceMs: 0.0);

            // 4. Settled + Continuous Navigation in 3D & 2D Top-Down (Quality Preset 6 DF64, Shading=Full for before/after parity)
            while (app.CurrentPerformanceSettings.ShadingMode != ShadingMode.Full)
                app.DispatchTestCommand(SilkKey.L);

            // Trigger Preset 6 preview and measure frozen 3D preview DrawGpuMs cleanly before full completion
            PerturbCenterBeforePreset6(app);
            app.DispatchTestCommand(SilkKey.Number6);
            (double MedianDrawMs, double P95DrawMs, int ActiveMesh) preview3D = (0.0, 0.0, 0);
            for (int i = 0; i < 600; i++)
            {
                app.StepHeadlessFrame(1.0 / 60.0);
                window.SwapBuffers();
                if (app.CurrentDisplayedFrame is { IsPreview: true })
                {
                    preview3D = MeasureFrozenFrameDrawGpuMs(app, gl);
                    break;
                }
            }
            for (int i = 0; i < 1200; i++)
            {
                app.StepHeadlessFrame(1.0 / 60.0);
                window.SwapBuffers();
                if (!app.GetHudSnapshot().IsComputing && app.CurrentDisplayedFrame is { IsComplete: true })
                    break;
            }

            var settled3D = MeasureSettledDrawGpuMs(app, gl);
            int settledMesh3D = app.RenderMeshResolution;
            var nav3D = RunNavBenchmark(app, gl, window, orbitDuringNav: true, expectedTopDownMode: false);

            app.DispatchTestCommand(SilkKey.Number6);
            RunComputeBenchmark(app, window, paceMs: 0.0);
            app.DispatchTestCommand(SilkKey.Space); // Enter 2D Top-Down
            var settled2D = MeasureSettledDrawGpuMs(app, gl);
            var nav2D = RunNavBenchmark(app, gl, window, orbitDuringNav: false, expectedTopDownMode: true);
            app.DispatchTestCommand(SilkKey.Space); // Restore 3D

            Console.WriteLine(
                $"[Matched Draw 3D Quality Preset6 Shading=Full] SettledMesh={settledMesh3D} | " +
                $"SettledDrawMedian={settled3D.MedianDrawMs:F3} ms (P95={settled3D.P95DrawMs:F3} ms) | " +
                $"PreviewMesh={preview3D.ActiveMesh} | PreviewDrawMedian={preview3D.MedianDrawMs:F3} ms (P95={preview3D.P95DrawMs:F3} ms) | " +
                $"NavFrames={nav3D.Frames} | NavFrameMedian={nav3D.FrameMedianMs:F2} ms (P95={nav3D.FrameP95Ms:F2} ms) | " +
                $"NavDrawAll={nav3D.ViewStats.Submitted}/{nav3D.ViewStats.Measured} Missing={nav3D.ViewStats.Missing} Median={nav3D.ViewStats.MedianMs:F3} ms (P95={nav3D.ViewStats.P95Ms:F3} ms) | " +
                $"PreviewGroup={nav3D.PreviewStats.Submitted}/{nav3D.PreviewStats.Measured} Missing={nav3D.PreviewStats.Missing} Median={nav3D.PreviewStats.MedianMs:F3} ms (P95={nav3D.PreviewStats.P95Ms:F3} ms) | " +
                $"FullGroup={nav3D.FullStats.Submitted}/{nav3D.FullStats.Measured} Missing={nav3D.FullStats.Missing} Median={nav3D.FullStats.MedianMs:F3} ms (P95={nav3D.FullStats.P95Ms:F3} ms) | " +
                $"Previews={nav3D.Previews} | MeshRange={nav3D.MinMesh}..{nav3D.MaxMesh}");
            Console.WriteLine(
                $"[Matched Draw 2D Quality Preset6] SettledDrawMedian={settled2D.MedianDrawMs:F3} ms (P95={settled2D.P95DrawMs:F3} ms) | " +
                $"NavFrames={nav2D.Frames} | NavFrameMedian={nav2D.FrameMedianMs:F2} ms (P95={nav2D.FrameP95Ms:F2} ms) | " +
                $"NavDrawAll={nav2D.ViewStats.Submitted}/{nav2D.ViewStats.Measured} Missing={nav2D.ViewStats.Missing} Median={nav2D.ViewStats.MedianMs:F3} ms (P95={nav2D.ViewStats.P95Ms:F3} ms) | " +
                $"PreviewGroup={nav2D.PreviewStats.Submitted}/{nav2D.PreviewStats.Measured} Missing={nav2D.PreviewStats.Missing} Median={nav2D.PreviewStats.MedianMs:F3} ms (P95={nav2D.PreviewStats.P95Ms:F3} ms) | " +
                $"FullGroup={nav2D.FullStats.Submitted}/{nav2D.FullStats.Measured} Missing={nav2D.FullStats.Missing} Median={nav2D.FullStats.MedianMs:F3} ms (P95={nav2D.FullStats.P95Ms:F3} ms) | " +
                $"Previews={nav2D.Previews} | Tris={app.LastSubmittedTriangleCount} | Used2DPlane={app.LastRenderUsed2DPlane}");

            Assert.AreEqual(GLEnum.NoError, gl.GetError());
        }, samples: 4, width: 1280, height: 720);
    }

    [TestMethod]
    public unsafe void P1_TopDownPlane_MatchesCoordinatesColorsPickingAndSubmitsTwoTriangles()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"MandelbrotGpuP1-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string bookmarkFile = Path.Combine(tempDir, "bookmarks.json");

        try
        {
            GpuTestRunner.Run((gl, window, _) =>
            {
                using var app = new MandelbrotApp();
                app.BookmarkFilePathOverride = bookmarkFile;
                app.ScreenshotOutputDirectoryOverride = tempDir;
                app.InitializeHeadless(gl, window);

                static void PumpUntilPreviewOrDone(MandelbrotApp appInstance, IWindow hostWindow, bool waitForComplete)
                {
                    ulong startJob = appInstance.CurrentDisplayedFrame?.JobId ?? 0;
                    for (int i = 0; i < 600; i++)
                    {
                        appInstance.StepHeadlessFrame(1.0 / 60.0);
                        hostWindow.SwapBuffers();
                        HeightFieldFrame? frame = appInstance.CurrentDisplayedFrame;
                        if (waitForComplete)
                        {
                            if (!appInstance.GetHudSnapshot().IsComputing && frame is { IsComplete: true })
                                return;
                        }
                        else if (frame != null && frame.JobId != startJob)
                        {
                            return;
                        }
                        Thread.Sleep(2);
                    }
                    Assert.Fail("Timed out waiting for P1 frame.");
                }

                // Record initial 3D camera state before entering 2D mode
                app.ActiveCamera.Orbit(35f, -10f);
                Matrix4x4 viewBefore2D = app.ActiveCamera.GetViewMatrix();
                int fullMeshBefore2D = app.RenderMeshResolution;

                // Enter 2D top-down mode -> filled draw uses 2 triangles
                app.DispatchTestCommand(SilkKey.Space);
                Assert.IsTrue(app.ActiveCamera.IsTopDownMode);
                app.StepHeadlessFrame(1.0 / 60.0);
                window.SwapBuffers();
                Assert.IsTrue(app.LastRenderUsed2DPlane);
                Assert.AreEqual(2, app.LastSubmittedTriangleCount);

                // Independent of compute resolution changes via G (turn adaptive off, cycle G)
                app.DispatchTestCommand(SilkKey.G);
                PumpUntilPreviewOrDone(app, window, waitForComplete: true);
                app.StepHeadlessFrame(1.0 / 60.0);
                window.SwapBuffers();
                Assert.IsTrue(app.LastRenderUsed2DPlane);
                Assert.AreEqual(2, app.LastSubmittedTriangleCount);

                // Wireframe (F) switches to mesh path (>2 triangles), toggling F back returns to 2 triangles
                app.DispatchTestCommand(SilkKey.F);
                app.StepHeadlessFrame(1.0 / 60.0);
                window.SwapBuffers();
                Assert.IsFalse(app.LastRenderUsed2DPlane);
                Assert.IsTrue(app.LastSubmittedTriangleCount > 2);
                app.DispatchTestCommand(SilkKey.F);
                app.StepHeadlessFrame(1.0 / 60.0);
                window.SwapBuffers();
                Assert.IsTrue(app.LastRenderUsed2DPlane);
                Assert.AreEqual(2, app.LastSubmittedTriangleCount);

                // Capture rendered pixels on preview (Quality Preset 6) and settled full frame BEFORE SwapBuffers()
                while (app.CurrentPerformanceSettings.Profile != PerformanceProfile.Quality)
                    app.DispatchTestCommand(SilkKey.N);
                app.DispatchTestCommand(SilkKey.Number6);

                // Step without sleeping so Quality Preset 6 publishes its coarse preview before completion.
                bool sawPreview = false;
                for (int i = 0; i < 600; i++)
                {
                    app.StepHeadlessFrame(1.0 / 60.0, render: false);
                    if (app.CurrentDisplayedFrame is { IsPreview: true })
                    {
                        sawPreview = true;
                        break;
                    }
                }
                Assert.IsTrue(sawPreview, "Expected Quality Preset 6 in 2D mode to publish a coarse preview first.");

                app.RenderHeadlessOnly(1.0 / 60.0);
                gl.Finish();
                Assert.IsTrue(app.LastRenderUsed2DPlane);
                Assert.AreEqual(2, app.LastSubmittedTriangleCount);

                int fbW = window.FramebufferSize.X > 0 ? window.FramebufferSize.X : 512;
                int fbH = window.FramebufferSize.Y > 0 ? window.FramebufferSize.Y : 512;
                byte[] previewBackBuffer = ReadBackBufferBgra(gl, fbW, fbH);
                window.SwapBuffers();

                HeightFieldFrame previewFrame = app.CurrentDisplayedFrame!;
                float[] previewHeights = GpuTestRunner.ReadHeightTexture(gl, previewFrame.TextureHandle, previewFrame.Width, previewFrame.Height);
                (uint previewMinBits, uint previewMaxBits) = GpuTestRunner.ReadMinMax(gl, previewFrame.BoundsBufferHandle);
                float[] activePalette = ColorPalette.GeneratePalette(app.CurrentPaletteIndex);
                float activePaletteCycles = ColorPalette.GetPaletteCycles(app.CurrentPaletteIndex);
                float aspect = (float)window.Size.X / Math.Max(window.Size.Y, 1);
                Matrix4x4 topDownViewProj = HeightFieldRenderer.WorldFromModel * app.ActiveCamera.GetViewMatrix() * app.ActiveCamera.GetActiveProjectionMatrix(aspect);

                Assert.IsTrue(
                    Validate2DTopDownPixels(
                        previewBackBuffer,
                        fbW,
                        fbH,
                        topDownViewProj,
                        previewHeights,
                        previewFrame.Width,
                        previewFrame.Height,
                        previewMinBits,
                        previewMaxBits,
                        activePalette,
                        activePaletteCycles,
                        channelTolerance: 14,
                        out string previewFailure),
                    $"2D preview pixel validation failed: {previewFailure}");

                // Wait for full Preset 6 completion and validate back buffer before SwapBuffers()
                bool sawComplete = false;
                for (int i = 0; i < 1200; i++)
                {
                    app.StepHeadlessFrame(1.0 / 60.0, render: false);
                    if (!app.GetHudSnapshot().IsComputing && app.CurrentDisplayedFrame is { IsComplete: true })
                    {
                        sawComplete = true;
                        break;
                    }
                    Thread.Sleep(1);
                }
                Assert.IsTrue(sawComplete, "Timed out waiting for Quality Preset 6 full frame in 2D mode.");

                app.RenderHeadlessOnly(1.0 / 60.0);
                gl.Finish();
                Assert.IsTrue(app.LastRenderUsed2DPlane);
                Assert.AreEqual(2, app.LastSubmittedTriangleCount);

                byte[] fullBackBuffer = ReadBackBufferBgra(gl, fbW, fbH);
                window.SwapBuffers();

                HeightFieldFrame fullFrame = app.CurrentDisplayedFrame!;
                float[] fullHeights = GpuTestRunner.ReadHeightTexture(gl, fullFrame.TextureHandle, fullFrame.Width, fullFrame.Height);
                (uint fullMinBits, uint fullMaxBits) = GpuTestRunner.ReadMinMax(gl, fullFrame.BoundsBufferHandle);

                Assert.IsTrue(
                    Validate2DTopDownPixels(
                        fullBackBuffer,
                        fbW,
                        fbH,
                        topDownViewProj,
                        fullHeights,
                        fullFrame.Width,
                        fullFrame.Height,
                        fullMinBits,
                        fullMaxBits,
                        activePalette,
                        activePaletteCycles,
                        channelTolerance: 14,
                        out string fullFailure),
                    $"2D full-frame pixel validation failed: {fullFailure}");

                // Negative self-tests: clear-only buffer, horizontally flipped buffer, and mismatched bounds must all fail.
                byte[] clearOnlyBuffer = new byte[fbW * fbH * 4];
                for (int i = 0; i < clearOnlyBuffer.Length; i += 4)
                {
                    clearOnlyBuffer[i + 0] = 13;
                    clearOnlyBuffer[i + 1] = 5;
                    clearOnlyBuffer[i + 2] = 5;
                    clearOnlyBuffer[i + 3] = 255;
                }
                Assert.IsFalse(
                    Validate2DTopDownPixels(
                        clearOnlyBuffer, fbW, fbH, topDownViewProj,
                        fullHeights, fullFrame.Width, fullFrame.Height,
                        fullMinBits, fullMaxBits, activePalette, activePaletteCycles, 14, out string clearErr),
                    "Validator must reject a clear-only empty frame.");
                Assert.IsFalse(string.IsNullOrWhiteSpace(clearErr));

                byte[] flippedBuffer = new byte[fullBackBuffer.Length];
                int rowBytes = fbW * 4;
                for (int y = 0; y < fbH; y++)
                {
                    int rowOffset = y * rowBytes;
                    for (int x = 0; x < fbW; x++)
                    {
                        int srcIdx = rowOffset + (fbW - 1 - x) * 4;
                        int dstIdx = rowOffset + x * 4;
                        flippedBuffer[dstIdx + 0] = fullBackBuffer[srcIdx + 0];
                        flippedBuffer[dstIdx + 1] = fullBackBuffer[srcIdx + 1];
                        flippedBuffer[dstIdx + 2] = fullBackBuffer[srcIdx + 2];
                        flippedBuffer[dstIdx + 3] = fullBackBuffer[srcIdx + 3];
                    }
                }
                Assert.IsFalse(
                    Validate2DTopDownPixels(
                        flippedBuffer, fbW, fbH, topDownViewProj,
                        fullHeights, fullFrame.Width, fullFrame.Height,
                        fullMinBits, fullMaxBits, activePalette, activePaletteCycles, 14, out string flipErr),
                    "Validator must reject a horizontally flipped 2D framebuffer.");
                Assert.IsFalse(string.IsNullOrWhiteSpace(flipErr));

                float origMin = BitConverter.UInt32BitsToSingle(fullMinBits);
                float origMax = BitConverter.UInt32BitsToSingle(fullMaxBits);
                uint badMinBits = BitConverter.SingleToUInt32Bits(origMin + (origMax - origMin) * 0.45f);
                uint badMaxBits = BitConverter.SingleToUInt32Bits(origMax * 1.85f);
                Assert.IsFalse(
                    Validate2DTopDownPixels(
                        fullBackBuffer, fbW, fbH, topDownViewProj,
                        fullHeights, fullFrame.Width, fullFrame.Height,
                        badMinBits, badMaxBits, activePalette, activePaletteCycles, 14, out string boundsErr),
                    "Validator must reject mismatched MinMaxBuffer bounds.");
                Assert.IsFalse(string.IsNullOrWhiteSpace(boundsErr));

                // Exercise 2D pan, zoom, resize, bookmark save/load, click-to-center, and F12
                double zoomBeforeNav = app.GetHudSnapshot().Zoom;
                app.SetSyntheticHeldKey(SilkKey.D, true);
                for (int i = 0; i < 12; i++)
                {
                    app.StepHeadlessFrame(1.0 / 60.0);
                    window.SwapBuffers();
                    Thread.Sleep(4);
                }
                app.SetSyntheticHeldKey(SilkKey.D, false);
                app.DispatchTestCommand(SilkKey.KeypadAdd);
                PumpUntilPreviewOrDone(app, window, waitForComplete: true);
                double centerAfterPan = app.CurrentDisplayedFrame!.CenterX;
                Assert.IsTrue(centerAfterPan > FractalCatalog.Definitions[0].Presets[5].CenterX);
                Assert.IsTrue(app.CurrentDisplayedFrame.Zoom >= zoomBeforeNav);

                // Pan 2D camera target and save bookmark, then reload via F9
                app.ActiveCamera.Pan(-30f, -20f);
                Vector3 saved2dTarget = app.ActiveCamera.Target;
                app.DispatchTestCommand(SilkKey.B);

                // Click-to-center (pick offset point on the 2D plane) + Resize + F12 capture
                double prePickCenterX = app.CurrentDisplayedFrame.CenterX;
                double prePickZoom = app.CurrentDisplayedFrame.Zoom;
                app.QueueTestTerrainPick(new Vector2(window.Size.X * 0.68f, window.Size.Y * 0.42f), 2.0);
                app.StepHeadlessFrame(1.0 / 60.0);
                PumpUntilPreviewOrDone(app, window, waitForComplete: true);
                Assert.IsTrue(app.CurrentDisplayedFrame.CenterX > prePickCenterX, "The click lies right of the fractal center, toward larger real parts.");
                Assert.AreEqual(prePickZoom * 2.0, app.CurrentDisplayedFrame.Zoom, prePickZoom * 0.01);

                app.TriggerTestResize(640, 480);
                app.StepHeadlessFrame(1.0 / 60.0);
                window.SwapBuffers();
                Assert.AreEqual(2, app.LastSubmittedTriangleCount);

                app.DispatchTestCommand(SilkKey.F12);
                app.StepHeadlessFrame(1.0 / 60.0);
                Assert.AreEqual(1, Directory.GetFiles(tempDir, "*.png").Length);
                Assert.AreEqual(2, Directory.GetFiles(tempDir, "*.json").Length); // bookmarks.json + screenshot .json

                // Load saved 2D bookmark -> verify 2D target restored cleanly
                app.DispatchTestCommand(SilkKey.F9);
                PumpUntilPreviewOrDone(app, window, waitForComplete: true);
                Assert.IsTrue(app.ActiveCamera.IsTopDownMode);
                Assert.AreEqual(saved2dTarget.X, app.ActiveCamera.Target.X, 1e-4f);
                Assert.AreEqual(saved2dTarget.Z, app.ActiveCamera.Target.Z, 1e-4f);

                // Switch back to 3D -> 3D view & full mesh preserved
                app.DispatchTestCommand(SilkKey.Space);
                Assert.IsFalse(app.ActiveCamera.IsTopDownMode);
                app.StepHeadlessFrame(1.0 / 60.0);
                window.SwapBuffers();
                Assert.IsFalse(app.LastRenderUsed2DPlane);
                Assert.IsTrue(app.LastSubmittedTriangleCount > 2);
                Assert.AreEqual(viewBefore2D.M41, app.ActiveCamera.GetViewMatrix().M41, 1e-4f);
                Assert.IsTrue(fullMeshBefore2D > 0);
                Assert.AreEqual(GLEnum.NoError, gl.GetError());
            }, samples: 4, width: 512, height: 512);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public unsafe void P2_PreviewMesh384_PreservesLightingPickingAndBoundedBufferReuse()
    {
        GpuTestRunner.Run((gl, window, _) =>
        {
            using var app = new MandelbrotApp();
            app.InitializeHeadless(gl, window);

            while (app.CurrentPerformanceSettings.Profile != PerformanceProfile.Quality)
                app.DispatchTestCommand(SilkKey.N);

            app.DispatchTestCommand(SilkKey.Number6);

            bool sawPreview384 = false;
            int expected384Tris = (384 - 1) * (384 - 1) * 2;
            int expected1536Tris = (1536 - 1) * (1536 - 1) * 2;

            // Pump until Preset 6 settles, observing 384 mesh on preview and 1536 mesh on completion
            for (int i = 0; i < 600; i++)
            {
                app.StepHeadlessFrame(1.0 / 60.0);
                window.SwapBuffers();
                if (app.CurrentDisplayedFrame is { IsPreview: true })
                {
                    sawPreview384 = true;
                    Assert.AreEqual(HeightFieldRenderer.CoarsePreviewMeshResolution, app.RenderMeshResolution);
                    Assert.AreEqual(expected384Tris, app.LastSubmittedTriangleCount);
                }
                if (!app.GetHudSnapshot().IsComputing && app.CurrentDisplayedFrame is { IsComplete: true })
                    break;
                Thread.Sleep(2);
            }

            Assert.IsTrue(sawPreview384, "Expected Preset 6 preview to render with 384x384 mesh.");
            Assert.AreEqual(1536, app.RenderMeshResolution);
            Assert.AreEqual(expected1536Tris, app.LastSubmittedTriangleCount);

            // Continuous held D navigation keeps previews at 384x384 and restores full 1536x1536 after release
            app.SetSyntheticHeldKey(SilkKey.D, true);
            int previewFrames = 0;
            for (int i = 0; i < 100; i++)
            {
                app.StepHeadlessFrame(1.0 / 60.0);
                window.SwapBuffers();
                if (app.CurrentDisplayedFrame is { IsPreview: true })
                {
                    previewFrames++;
                    Assert.AreEqual(384, app.RenderMeshResolution);
                    Assert.AreEqual(expected384Tris, app.LastSubmittedTriangleCount);
                }
                Thread.Sleep(6);
            }
            app.SetSyntheticHeldKey(SilkKey.D, false);

            HudSnapshot requested = app.GetHudSnapshot();
            for (int i = 0; i < 1000; i++)
            {
                app.StepHeadlessFrame(1.0 / 60.0);
                window.SwapBuffers();
                if (!app.GetHudSnapshot().IsComputing &&
                    app.CurrentDisplayedFrame is { IsComplete: true } complete &&
                    Math.Abs(complete.CenterX - requested.CenterX) <= 1e-15)
                {
                    break;
                }
                Thread.Sleep(2);
            }

            Assert.IsTrue(previewFrames >= 2, $"Expected multiple 384x384 preview frames during movement, observed {previewFrames}.");
            Assert.AreEqual(1536, app.RenderMeshResolution);
            Assert.AreEqual(expected1536Tris, app.LastSubmittedTriangleCount);

            // Verify lighting & depth-picking parity when drawing the exact same height field with 384 vs 1536 mesh
            app.DispatchTestCommand(SilkKey.Number1);
            for (int i = 0; i < 200; i++)
            {
                app.StepHeadlessFrame(1.0 / 60.0);
                if (!app.GetHudSnapshot().IsComputing && app.CurrentDisplayedFrame is { IsComplete: true })
                    break;
                Thread.Sleep(2);
            }

            HeightFieldFrame? settledFrame = app.CurrentDisplayedFrame;
            Assert.IsNotNull(settledFrame);

            uint prog384 = CreateTerrainProgram(gl);
            try
            {
                using var testRenderer = new HeightFieldRenderer(gl, prog384);
                testRenderer.UploadPalette(ColorPalette.GeneratePalette(0));
                int fbW = window.FramebufferSize.X > 0 ? window.FramebufferSize.X : 640;
                int fbH = window.FramebufferSize.Y > 0 ? window.FramebufferSize.Y : 480;
                gl.Viewport(0, 0, (uint)fbW, (uint)fbH);

                var cam = new Camera();
                cam.Orbit(25f, -5f);
                Matrix4x4 view = cam.GetViewMatrix();
                Matrix4x4 proj = cam.GetActiveProjectionMatrix((float)fbW / fbH);
                Vector3 lightDir = Vector3.Normalize(new Vector3(0.5f, 1.0f, 0.3f));

                byte[] SampleCenterAndReadPick(int meshRes, out double pickedX, out double pickedY)
                {
                    testRenderer.SetRenderMeshResolution(meshRes);
                    gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
                    testRenderer.Render(
                        Matrix4x4.Identity, view, proj, lightDir, cam.Position,
                        settledFrame, 0.72f, ColorPalette.GetPaletteCycles(0), ShadingMode.Full, false);
                    gl.Finish();

                    byte[] sample = new byte[fbW * fbH * 4];
                    gl.PixelStore(PixelStoreParameter.PackAlignment, 1);
                    gl.ReadBuffer(ReadBufferMode.Back);
                    fixed (byte* p = sample)
                    {
                        gl.ReadPixels(0, 0, (uint)fbW, (uint)fbH, Silk.NET.OpenGL.PixelFormat.Bgra, PixelType.UnsignedByte, p);
                    }

                    int px = (int)(fbW * 0.56);
                    int py = (int)(fbH * 0.52);
                    float depth = 1f;
                    gl.ReadPixels(px, py, 1, 1, Silk.NET.OpenGL.PixelFormat.DepthComponent, PixelType.Float, &depth);
                    float ndcX = (2f * px / fbW) - 1f;
                    float ndcY = (2f * py / fbH) - 1f;
                    float ndcZ = (depth * 2f) - 1f;
                    Assert.IsTrue(TerrainRayPicker.TryUnprojectNdc(ndcX, ndcY, ndcZ, view * proj, out Vector3 worldPos));
                    Assert.IsTrue(TerrainRayPicker.TryMapWorldXZToFractal(
                        worldPos, settledFrame.Width, settledFrame.Height,
                        settledFrame.CenterX, settledFrame.CenterY, settledFrame.Zoom,
                        out pickedX, out pickedY));
                    return sample;
                }

                byte[] img384 = SampleCenterAndReadPick(384, out double pick384X, out double pick384Y);
                byte[] img1536 = SampleCenterAndReadPick(1536, out double pick1536X, out double pick1536Y);

                Assert.AreEqual(pick1536X, pick384X, 0.02, "Depth picking diverged across preview/full mesh.");
                Assert.AreEqual(pick1536Y, pick384Y, 0.02, "Depth picking diverged across preview/full mesh.");

                double sumLumaDiff = 0.0;
                int count = fbW * fbH;
                for (int i = 0; i < img384.Length; i += 4)
                {
                    double l1 = (0.114 * img384[i] + 0.587 * img384[i + 1] + 0.299 * img384[i + 2]) / 255.0;
                    double l2 = (0.114 * img1536[i] + 0.587 * img1536[i + 1] + 0.299 * img1536[i + 2]) / 255.0;
                    sumLumaDiff += Math.Abs(l1 - l2);
                }
                double meanLumaDiff = sumLumaDiff / count;
                Assert.IsTrue(meanLumaDiff < 0.05, $"Expected smooth lighting continuity between 384 and 1536 meshes, mean luma diff={meanLumaDiff:F4}.");

                // Cycle multiple mesh resolutions & preview/full switches and verify LRU cache stays bounded
                int[] seq = [384, 512, 768, 1024, 1536, 2048, 384, 1536, 2048];
                foreach (int r in seq)
                {
                    testRenderer.SetRenderMeshResolution(r);
                    Assert.IsTrue(testRenderer.CachedMeshCount <= 4, $"Mesh cache exceeded LRU cap: {testRenderer.CachedMeshCount}");
                }
            }
            finally
            {
                gl.DeleteProgram(prog384);
            }

            Assert.IsTrue(app.CachedRenderMeshCount <= 4);
            Assert.AreEqual(GLEnum.NoError, gl.GetError());
        }, samples: 4, width: 640, height: 480);
    }

    [TestMethod]
    public unsafe void P3_SoftTerrainAO_ImprovesReliefPreservesDetailAndMeasuresIndependentCost()
    {
        GpuTestRunner.Run((gl, window, _) =>
        {
            using var app = new MandelbrotApp();
            app.InitializeHeadless(gl, window);
            if (app.CurrentPerformanceSettings.VSyncEnabled)
                app.DispatchTestCommand(SilkKey.V);

            int fbW = window.FramebufferSize.X > 0 ? window.FramebufferSize.X : window.Size.X;
            int fbH = window.FramebufferSize.Y > 0 ? window.FramebufferSize.Y : window.Size.Y;

            static void WaitSettled(MandelbrotApp appInstance, IWindow hostWindow)
            {
                for (int i = 0; i < 800; i++)
                {
                    appInstance.StepHeadlessFrame(1.0 / 60.0);
                    hostWindow.SwapBuffers();
                    if (!appInstance.GetHudSnapshot().IsComputing && appInstance.CurrentDisplayedFrame is { IsComplete: true })
                        return;
                    Thread.Sleep(2);
                }
                Assert.Fail("Timed out waiting for P3 test compute settlement.");
            }

            static (double MedianDrawMs, byte[] BgraPixels) MeasureDrawAndCapture(
                MandelbrotApp appInstance,
                GL glContext,
                int w,
                int h,
                ShadingMode targetMode)
            {
                while (appInstance.CurrentPerformanceSettings.ShadingMode != targetMode)
                    appInstance.DispatchTestCommand(SilkKey.L);

                for (int i = 0; i < 6; i++)
                {
                    appInstance.RenderHeadlessOnly(1.0 / 60.0);
                    glContext.Finish();
                    appInstance.PollHeadlessTimersOnly();
                }

                var times = new List<double>(20);
                for (int i = 0; i < 20; i++)
                {
                    appInstance.RenderHeadlessOnly(1.0 / 60.0);
                    glContext.Finish();
                    appInstance.PollHeadlessTimersOnly();
                    PerformanceMetrics m = appInstance.LatestPerformanceMetrics;
                    if (!m.DrawGpuMsPending && m.DrawGpuMs > 0.0)
                        times.Add(m.DrawGpuMs);
                }

                double[] sorted = times.ToArray();
                Array.Sort(sorted);
                double median = sorted.Length > 0 ? sorted[sorted.Length / 2] : 0.0;

                byte[] pixels = new byte[w * h * 4];
                glContext.PixelStore(PixelStoreParameter.PackAlignment, 1);
                glContext.ReadBuffer(ReadBufferMode.Back);
                fixed (byte* p = pixels)
                {
                    glContext.ReadPixels(0, 0, (uint)w, (uint)h, Silk.NET.OpenGL.PixelFormat.Bgra, PixelType.UnsignedByte, p);
                }

                return (median, pixels);
            }

            static void AssertAoImprovesReliefWithoutCrushingDetail(string label, byte[] fullPixels, byte[] softAoPixels)
            {
                int terrainCount = 0;
                int darkerInValleysCount = 0;
                double sumFullLuma = 0.0;
                double sumAoLuma = 0.0;
                double maxFullLuma = 0.0;
                double maxAoLuma = 0.0;

                for (int i = 0; i < fullPixels.Length; i += 4)
                {
                    double lf = (0.114 * fullPixels[i] + 0.587 * fullPixels[i + 1] + 0.299 * fullPixels[i + 2]) / 255.0;
                    double la = (0.114 * softAoPixels[i] + 0.587 * softAoPixels[i + 1] + 0.299 * softAoPixels[i + 2]) / 255.0;
                    if (lf <= 0.06 && la <= 0.06)
                        continue;

                    terrainCount++;
                    sumFullLuma += lf;
                    sumAoLuma += la;
                    if (lf > maxFullLuma) maxFullLuma = lf;
                    if (la > maxAoLuma) maxAoLuma = la;
                    if (lf - la > 0.008)
                        darkerInValleysCount++;
                }

                Assert.IsTrue(terrainCount > 5000, $"{label}: expected sufficient terrain coverage, got {terrainCount}.");
                double darkenedRatio = (double)darkerInValleysCount / terrainCount;
                double meanFull = sumFullLuma / terrainCount;
                double meanAo = sumAoLuma / terrainCount;

                Assert.IsTrue(darkenedRatio > 0.05, $"{label}: expected SoftAO valley darkening (>5% terrain pixels), got {darkenedRatio:P1}.");
                Assert.IsTrue(meanAo >= meanFull * 0.65 && maxAoLuma >= maxFullLuma * 0.85,
                    $"{label}: SoftAO compressed detail too aggressively (mean Full={meanFull:F3} AO={meanAo:F3}, max Full={maxFullLuma:F3} AO={maxAoLuma:F3}).");
            }

            // 1. Overview (Balanced -> Full vs SoftAO)
            app.DispatchTestCommand(SilkKey.N); // Latency -> Balanced
            WaitSettled(app, window);
            app.ActiveCamera.Orbit(18f, -8f);
            (double ovFullMs, byte[] ovFullPx) = MeasureDrawAndCapture(app, gl, fbW, fbH, ShadingMode.Full);
            (double ovAoMs, byte[] ovAoPx) = MeasureDrawAndCapture(app, gl, fbW, fbH, ShadingMode.SoftAO);
            AssertAoImprovesReliefWithoutCrushingDetail("Overview", ovFullPx, ovAoPx);

            // 2. Quality Preset 6 (default SoftAO, compare Full vs SoftAO)
            app.DispatchTestCommand(SilkKey.N); // Balanced -> Quality
            if (app.CurrentPerformanceSettings.VSyncEnabled)
                app.DispatchTestCommand(SilkKey.V);
            Assert.AreEqual(ShadingMode.SoftAO, app.CurrentPerformanceSettings.ShadingMode);
            app.DispatchTestCommand(SilkKey.Number6);
            WaitSettled(app, window);

            (double p6FullMs, byte[] p6FullPx) = MeasureDrawAndCapture(app, gl, fbW, fbH, ShadingMode.Full);
            (double p6AoMs, byte[] p6AoPx) = MeasureDrawAndCapture(app, gl, fbW, fbH, ShadingMode.SoftAO);
            AssertAoImprovesReliefWithoutCrushingDetail("QualityPreset6", p6FullPx, p6AoPx);

            Console.WriteLine(
                $"[P3 AO Benchmark] ActualFB={fbW}x{fbH} 4xMSAA | Overview: Full={ovFullMs:F3} ms SoftAO={ovAoMs:F3} ms (delta={ovAoMs - ovFullMs:+0.000;-0.000;0.000} ms) | " +
                $"QualityPreset6: Full={p6FullMs:F3} ms SoftAO={p6AoMs:F3} ms (delta={p6AoMs - p6FullMs:+0.000;-0.000;0.000} ms)");

            // 3. Rapid camera orbit + rapid switching between fractals/frames under SoftAO
            for (int step = 0; step < 30; step++)
            {
                app.ActiveCamera.Orbit(6f, step % 2 == 0 ? 1.5f : -1.5f);
                if (step == 5) app.DispatchTestCommand(SilkKey.T); // Julia
                if (step == 15) app.DispatchTestCommand(SilkKey.T); // Burning Ship
                if (step == 22) app.DispatchTestCommand(SilkKey.T); // Tricorn
                app.StepHeadlessFrame(1.0 / 60.0);
                window.SwapBuffers();
            }
            WaitSettled(app, window);
            Assert.AreEqual(FractalKind.Tricorn, app.CurrentDisplayedFrame!.FractalType);
            Assert.AreEqual(GLEnum.NoError, gl.GetError());
        }, samples: 4, width: 1280, height: 720);
    }

    [TestMethod]
    public void P4_SupersampledF12Export_LinearDownsamplesAndRestoresInteractiveState()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"MandelbrotGpuP4-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            GpuTestRunner.Run((gl, window, _) =>
            {
                using var app = new MandelbrotApp();
                app.ScreenshotOutputDirectoryOverride = tempDir;
                app.InitializeHeadless(gl, window);
                if (app.CurrentPerformanceSettings.VSyncEnabled)
                    app.DispatchTestCommand(SilkKey.V);

                static void WaitSettled(MandelbrotApp appInstance, IWindow hostWindow)
                {
                    for (int i = 0; i < 800; i++)
                    {
                        appInstance.StepHeadlessFrame(1.0 / 60.0);
                        hostWindow.SwapBuffers();
                        if (!appInstance.GetHudSnapshot().IsComputing && appInstance.CurrentDisplayedFrame is { IsComplete: true })
                            return;
                        Thread.Sleep(2);
                    }
                    Assert.Fail("Timed out waiting for P4 test compute settlement.");
                }

                static (int Width, int Height, byte[] Pixels) DecodePng(string path)
                {
                    using FileStream stream = File.OpenRead(path);
                    var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    BitmapFrame frame = decoder.Frames[0];
                    int w = frame.PixelWidth;
                    int h = frame.PixelHeight;
                    int bpp = (frame.Format.BitsPerPixel + 7) / 8;
                    byte[] pixels = new byte[w * h * bpp];
                    frame.CopyPixels(pixels, w * bpp, 0);
                    return (w, h, pixels);
                }

                while (app.CurrentPerformanceSettings.Profile != PerformanceProfile.Quality)
                    app.DispatchTestCommand(SilkKey.N);
                if (app.CurrentPerformanceSettings.VSyncEnabled)
                    app.DispatchTestCommand(SilkKey.V);

                app.DispatchTestCommand(SilkKey.Number2);
                WaitSettled(app, window);
                app.ActiveCamera.Orbit(20f, -6f);
                app.StepHeadlessFrame(1.0 / 60.0);
                window.SwapBuffers();

                int fbW = window.FramebufferSize.X > 0 ? window.FramebufferSize.X : window.Size.X;
                int fbH = window.FramebufferSize.Y > 0 ? window.FramebufferSize.Y : window.Size.Y;

                // 1. Standard F12 capture
                app.DispatchTestCommand(SilkKey.F12, shift: false);
                app.StepHeadlessFrame(1.0 / 60.0);
                window.SwapBuffers();
                Assert.IsFalse(app.LastScreenshotSupersampled);
                string stdPngPath = app.LastScreenshotPngPath!;
                string stdJsonPath = app.LastScreenshotMetadataPath!;
                double stdMs = app.LastScreenshotCaptureMs;

                // 2. Supersampled Shift+F12 capture on the exact same view
                app.DispatchTestCommand(SilkKey.F12, shift: true);
                app.StepHeadlessFrame(1.0 / 60.0);
                window.SwapBuffers();
                Assert.IsTrue(app.LastScreenshotSupersampled);
                Assert.IsTrue(app.LastScreenshotPlan.ExactBox);
                Assert.AreEqual("2x", app.LastScreenshotPlan.ScaleLabel);
                string ssPngPath = app.LastScreenshotPngPath!;
                string ssJsonPath = app.LastScreenshotMetadataPath!;
                Assert.IsTrue(Path.GetFileName(ssPngPath).Contains("-ss2x.", StringComparison.Ordinal));
                Assert.IsTrue(app.LastNotification.Contains("2x", StringComparison.Ordinal));
                Assert.IsTrue(app.LastNotification.Contains($"{app.LastScreenshotPlan.SuperWidth}x{app.LastScreenshotPlan.SuperHeight}", StringComparison.Ordinal));
                double ssMs = app.LastScreenshotCaptureMs;
                long ssGpuBytes = app.LastScreenshotAllocatedGpuBytes;
                int genAfterFirst = app.SupersampledAllocationGeneration;

                Assert.AreNotEqual(stdPngPath, ssPngPath);
                Assert.IsTrue(ssGpuBytes > 0);
                Assert.AreEqual(1, genAfterFirst);

                (int stdW, int stdH, byte[] stdPx) = DecodePng(stdPngPath);
                (int ssW, int ssH, byte[] ssPx) = DecodePng(ssPngPath);
                Assert.AreEqual((fbW, fbH), (stdW, stdH));
                Assert.AreEqual((fbW, fbH), (ssW, ssH));
                Assert.AreEqual(stdPx.Length, ssPx.Length);

                // Orientation: top clear-sky row darker than central terrain region, and linear SS matches scene closely
                double topRowLuma = 0.0;
                double centerLuma = 0.0;
                int bppStd = stdPx.Length / (stdW * stdH);
                for (int x = 0; x < ssW; x++)
                {
                    int topIdx = x * bppStd;
                    int midIdx = ((ssH / 2) * ssW + x) * bppStd;
                    topRowLuma += ssPx[topIdx] + ssPx[topIdx + 1] + ssPx[topIdx + 2];
                    centerLuma += ssPx[midIdx] + ssPx[midIdx + 1] + ssPx[midIdx + 2];
                }
                Assert.IsTrue(centerLuma > topRowLuma, "Expected vertical orientation to place terrain below top clear background.");

                double sumAbsDiff = 0.0;
                int maxDiff = 0;
                for (int i = 0; i < stdPx.Length; i++)
                {
                    int d = Math.Abs(stdPx[i] - ssPx[i]);
                    sumAbsDiff += d;
                    if (d > maxDiff) maxDiff = d;
                }
                double meanDiff = sumAbsDiff / (stdPx.Length * 255.0);
                Assert.IsTrue(meanDiff < 0.08, $"Supersampled PNG diverged excessively from standard PNG (meanDiff={meanDiff:F4}).");
                Assert.IsTrue(maxDiff > 0, "Expected supersampled edges/filtering to differ slightly from standard MSAA resolve.");

                Assert.IsTrue(BookmarkStore.TryDeserialize(File.ReadAllText(stdJsonPath), out ViewBookmark? stdMeta));
                Assert.IsTrue(BookmarkStore.TryDeserialize(File.ReadAllText(ssJsonPath), out ViewBookmark? ssMeta));
                Assert.IsNotNull(stdMeta);
                Assert.IsNotNull(ssMeta);
                Assert.AreEqual(stdMeta.FractalKind, ssMeta.FractalKind);
                Assert.AreEqual(stdMeta.CenterX, ssMeta.CenterX, 1e-12);
                Assert.AreEqual(stdMeta.CenterY, ssMeta.CenterY, 1e-12);
                Assert.AreEqual(stdMeta.Zoom, ssMeta.Zoom, 1e-9);
                Assert.AreEqual(stdMeta.IsTopDownMode, ssMeta.IsTopDownMode);

                // 3. Queued Shift+F12 during pending compute waits cleanly and reuses cached FBO
                app.DispatchTestCommand(SilkKey.Number6);
                app.DispatchTestCommand(SilkKey.F12, shift: true);
                app.StepHeadlessFrame(1.0 / 60.0); // starts Preset 6 preview/compute; export must wait for IsComplete
                if (app.GetHudSnapshot().IsComputing)
                    Assert.AreEqual(2, Directory.GetFiles(tempDir, "*.png").Length, "Export fired before pending compute finished.");

                WaitSettled(app, window);
                app.StepHeadlessFrame(1.0 / 60.0);
                Assert.AreEqual(3, Directory.GetFiles(tempDir, "*.png").Length);
                Assert.AreEqual(genAfterFirst, app.SupersampledAllocationGeneration, "Repeated capture at same size must reuse FBO.");

                // 3b. Simulated tight dimension cap (960px on 640x360) -> fractional 1.5x (960x540), never labeled -ss2x
                app.SupersampledMaxDimensionOverride = 960;
                app.DispatchTestCommand(SilkKey.F12, shift: true);
                app.StepHeadlessFrame(1.0 / 60.0);
                Assert.IsTrue(app.LastScreenshotSupersampled);
                Assert.IsFalse(app.LastScreenshotPlan.ExactBox);
                Assert.AreEqual((960, 540), (app.LastScreenshotPlan.SuperWidth, app.LastScreenshotPlan.SuperHeight));
                Assert.AreEqual("1.5x", app.LastScreenshotPlan.ScaleLabel);
                string fracFileName = Path.GetFileName(app.LastScreenshotPngPath!);
                Assert.IsTrue(fracFileName.Contains("-ss1_5x_960x540.", StringComparison.Ordinal), fracFileName);
                Assert.IsFalse(fracFileName.Contains("-ss2x", StringComparison.Ordinal), fracFileName);
                Assert.IsTrue(app.LastNotification.Contains("1.5x", StringComparison.Ordinal));
                Assert.IsTrue(app.LastNotification.Contains("960x540", StringComparison.Ordinal));
                (int fracW, int fracH, byte[] fracPx) = DecodePng(app.LastScreenshotPngPath!);
                Assert.AreEqual((fbW, fbH), (fracW, fracH));
                Assert.IsTrue(fracPx.Length >= fracW * fracH * 3);
                Assert.IsTrue(BookmarkStore.TryDeserialize(File.ReadAllText(app.LastScreenshotMetadataPath!), out ViewBookmark? fracMeta) && fracMeta != null);
                int genAfterFrac = app.SupersampledAllocationGeneration;
                Assert.AreEqual(genAfterFirst + 1, genAfterFrac);

                // 3c. Simulated cap below 2x/supersample threshold (512px on 640x360) -> native F12 fallback with explanation
                app.SupersampledMaxDimensionOverride = 512;
                app.DispatchTestCommand(SilkKey.F12, shift: true);
                app.StepHeadlessFrame(1.0 / 60.0);
                Assert.IsFalse(app.LastScreenshotSupersampled);
                Assert.IsFalse(app.LastScreenshotPlan.UseSupersampling);
                Assert.IsNull(app.LastScreenshotPlan.FileSuffix);
                Assert.IsFalse(string.IsNullOrWhiteSpace(app.LastScreenshotPlan.FallbackReason));
                Assert.AreEqual(0L, app.LastScreenshotAllocatedGpuBytes);
                string fallbackFileName = Path.GetFileName(app.LastScreenshotPngPath!);
                Assert.IsFalse(fallbackFileName.Contains("-ss", StringComparison.Ordinal), fallbackFileName);
                Assert.IsTrue(app.LastNotification.Contains("native F12 capture", StringComparison.OrdinalIgnoreCase), app.LastNotification);
                (int fbCapW, int fbCapH, byte[] fbCapPx) = DecodePng(app.LastScreenshotPngPath!);
                Assert.AreEqual((fbW, fbH), (fbCapW, fbCapH));
                Assert.IsTrue(fbCapPx.Length >= fbCapW * fbCapH * 3);
                Assert.IsTrue(BookmarkStore.TryDeserialize(File.ReadAllText(app.LastScreenshotMetadataPath!), out ViewBookmark? fallbackMeta) && fallbackMeta != null);
                Assert.AreEqual(genAfterFrac, app.SupersampledAllocationGeneration, "Native fallback must not reallocate supersample FBO.");

                app.SupersampledMaxDimensionOverride = null;

                // 4. Resize reallocates cleanly and outputs matching resized dimensions at exact 2x
                app.TriggerTestResize(512, 384);
                app.StepHeadlessFrame(1.0 / 60.0);
                window.SwapBuffers();
                int resizedW = window.FramebufferSize.X > 0 ? window.FramebufferSize.X : 512;
                int resizedH = window.FramebufferSize.Y > 0 ? window.FramebufferSize.Y : 384;
                app.DispatchTestCommand(SilkKey.F12, shift: true);
                app.StepHeadlessFrame(1.0 / 60.0);
                Assert.AreEqual(6, Directory.GetFiles(tempDir, "*.png").Length);
                Assert.AreEqual(genAfterFrac + 1, app.SupersampledAllocationGeneration, "Resized capture must reallocate target once.");
                (int rW, int rH, byte[] resizedPx) = DecodePng(app.LastScreenshotPngPath!);
                Assert.AreEqual((resizedW, resizedH), (rW, rH));
                Assert.IsTrue(resizedPx.Length >= rW * rH * 3);

                // 5. Post-export interactive viewport & depth picking work on the very next frame
                double zoomBeforePick = app.GetHudSnapshot().Zoom;
                app.QueueTestTerrainPick(new Vector2(window.Size.X * 0.5f, window.Size.Y * 0.5f), 2.0);
                app.StepHeadlessFrame(1.0 / 60.0);
                WaitSettled(app, window);
                Assert.AreEqual(zoomBeforePick * 2.0, app.CurrentDisplayedFrame!.Zoom, zoomBeforePick * 0.01);
                Assert.AreEqual(GLEnum.NoError, gl.GetError());

                Console.WriteLine(
                    $"[P4 Export Benchmark] Output={fbW}x{fbH} -> {rW}x{rH} | StandardMs={stdMs:F2} ms | " +
                    $"Supersampled2xMs={ssMs:F2} ms | InitialGpuMem={ssGpuBytes / (1024.0 * 1024.0):F2} MB");
            }, samples: 4, width: 640, height: 360);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    private static void AssertMatchesCpuReference(
        string label,
        CpuFractalResult cpu,
        float[] gpuHeights,
        uint gpuMinBits,
        uint gpuMaxBits,
        float heightTolerance,
        int maxBoundaryDivergenceCount,
        float fmaBoundaryTolerance)
    {
        Assert.AreEqual(cpu.Heights.Length, gpuHeights.Length);
        int boundaryDivergences = 0;

        float actualGpuMin = float.MaxValue;
        float actualGpuMax = 0f;
        bool gpuHasEscaped = false;

        for (int i = 0; i < cpu.Heights.Length; i++)
        {
            float c = cpu.Heights[i];
            float g = gpuHeights[i];
            Assert.IsTrue(float.IsFinite(g), $"{label}: non-finite GPU value at index {i}: {g}");

            if (g > 0f)
            {
                gpuHasEscaped = true;
                if (g < actualGpuMin) actualGpuMin = g;
                if (g > actualGpuMax) actualGpuMax = g;
            }

            bool cEscaped = c > 0f;
            bool gEscaped = g > 0f;
            if (cEscaped != gEscaped)
            {
                boundaryDivergences++;
                continue;
            }

            if (cEscaped)
            {
                float diff = MathF.Abs(c - g);
                if (diff > heightTolerance)
                {
                    if (fmaBoundaryTolerance > 0f)
                    {
                        // FP32 chaotic orbits near folding/escape boundaries can diverge under GPU FMA contraction.
                        boundaryDivergences++;
                    }
                    else
                    {
                        Assert.Fail($"{label}: height mismatch at pixel {i} (CPU={c}, GPU={g}, diff={diff}).");
                    }
                }
            }
        }

        Assert.IsTrue(
            boundaryDivergences <= maxBoundaryDivergenceCount,
            $"{label}: too many chaotic boundary divergences ({boundaryDivergences} > {maxBoundaryDivergenceCount}).");

        if (gpuHasEscaped)
        {
            float reportedMin = BitConverter.UInt32BitsToSingle(gpuMinBits);
            float reportedMax = BitConverter.UInt32BitsToSingle(gpuMaxBits);
            Assert.AreEqual(actualGpuMin, reportedMin, 1e-6f, $"{label}: MinMaxBuffer min mismatch vs GPU texture.");
            Assert.AreEqual(actualGpuMax, reportedMax, 1e-6f, $"{label}: MinMaxBuffer max mismatch vs GPU texture.");
        }

        if (cpu.HasEscaped && boundaryDivergences == 0)
        {
            float cpuMin = BitConverter.UInt32BitsToSingle(cpu.MinBits);
            float cpuMax = BitConverter.UInt32BitsToSingle(cpu.MaxBits);
            float gpuMin = BitConverter.UInt32BitsToSingle(gpuMinBits);
            float gpuMax = BitConverter.UInt32BitsToSingle(gpuMaxBits);
            Assert.AreEqual(cpuMin, gpuMin, heightTolerance, $"{label}: MinMaxBuffer min mismatch vs CPU.");
            Assert.AreEqual(cpuMax, gpuMax, heightTolerance, $"{label}: MinMaxBuffer max mismatch vs CPU.");
        }
    }

    private static int CountMandelbrotEscapeSteps(double cx, double cy, int maxIterations)
    {
        double zx = 0.0;
        double zy = 0.0;
        double zx2 = 0.0;
        double zy2 = 0.0;
        int iter = 0;
        while (zx2 + zy2 <= 4.0 && iter < maxIterations)
        {
            zy = 2.0 * zx * zy + cy;
            zx = zx2 - zy2 + cx;
            zx2 = zx * zx;
            zy2 = zy * zy;
            iter++;
        }
        return iter;
    }

    private static uint CreateTerrainProgram(GL gl)
    {
        uint Compile(ShaderType type, string src)
        {
            uint s = gl.CreateShader(type);
            gl.ShaderSource(s, src);
            gl.CompileShader(s);
            gl.GetShader(s, ShaderParameterName.CompileStatus, out int ok);
            if (ok == 0)
                throw new Exception($"{type} compile failed: {gl.GetShaderInfoLog(s)}");
            return s;
        }

        uint vs = Compile(ShaderType.VertexShader, Shaders.TerrainVertexShader);
        uint fs = Compile(ShaderType.FragmentShader, Shaders.TerrainFragmentShader);
        uint prog = gl.CreateProgram();
        gl.AttachShader(prog, vs);
        gl.AttachShader(prog, fs);
        gl.LinkProgram(prog);
        gl.GetProgram(prog, ProgramPropertyARB.LinkStatus, out int linked);
        if (linked == 0)
            throw new Exception($"Link failed: {gl.GetProgramInfoLog(prog)}");
        gl.DeleteShader(vs);
        gl.DeleteShader(fs);
        return prog;
    }

    [TestMethod]
    public void R1_RapidRestartsAndResizeStress_BoundsSurfacesMemoryAndWork()
    {
        static void AssertAndRecord(
            MandelbrotCompute compute,
            string phase,
            ref (int Surfaces, long Bytes, int Dispatches, long Work) scenarioPeak)
        {
            ComputeResourceLimits limits = compute.ResourceLimits;
            int liveSurfaces = compute.LiveSurfaceCount;
            long liveBytes = compute.LiveSurfaceBytes;
            int outDispatches = compute.GlobalOutstandingDispatches;
            long outWork = compute.GlobalOutstandingWorkUnits;

            Assert.IsTrue(liveSurfaces <= limits.MaxLiveSurfaces,
                $"{phase}: LiveSurfaceCount={liveSurfaces} exceeded {limits.MaxLiveSurfaces}");
            Assert.IsTrue(liveBytes <= limits.MaxLiveSurfaceBytes,
                $"{phase}: LiveSurfaceBytes={liveBytes} exceeded {limits.MaxLiveSurfaceBytes}");
            Assert.IsTrue(outDispatches <= limits.MaxGlobalOutstandingDispatches,
                $"{phase}: GlobalOutstandingDispatches={outDispatches} exceeded {limits.MaxGlobalOutstandingDispatches}");
            Assert.IsTrue(outWork <= limits.MaxGlobalOutstandingWorkUnits,
                $"{phase}: GlobalOutstandingWorkUnits={outWork} exceeded {limits.MaxGlobalOutstandingWorkUnits}");

            scenarioPeak = (
                Math.Max(scenarioPeak.Surfaces, liveSurfaces),
                Math.Max(scenarioPeak.Bytes, liveBytes),
                Math.Max(scenarioPeak.Dispatches, outDispatches),
                Math.Max(scenarioPeak.Work, outWork));
        }

        static void DrainAndAssertSettled(
            MandelbrotCompute compute,
            string phase,
            ref (int Surfaces, long Bytes, int Dispatches, long Work) scenarioPeak)
        {
            var sw = Stopwatch.StartNew();
            while (compute.HasPendingCompute || compute.RetiredSurfaceCount > 0)
            {
                compute.StepCompute(4.0);
                AssertAndRecord(compute, $"{phase} drain", ref scenarioPeak);
                Assert.IsTrue(sw.Elapsed < TimeSpan.FromSeconds(20), $"{phase}: timed out draining compute/retired work.");
                Thread.Sleep(0);
            }

            Assert.AreEqual(0, compute.GlobalOutstandingDispatches, $"{phase}: outstanding dispatches remained after drain.");
            Assert.AreEqual(0L, compute.GlobalOutstandingWorkUnits, $"{phase}: outstanding work units remained after drain.");
            Assert.AreEqual(0, compute.RetiredSurfaceCount, $"{phase}: retired surfaces remained after drain.");
            Assert.IsTrue(compute.LiveSurfaceCount <= 4, $"{phase}: settled LiveSurfaceCount={compute.LiveSurfaceCount} > 4");
        }

        static void LogScenario(string name, MandelbrotCompute compute, (int Surfaces, long Bytes, int Dispatches, long Work) peak)
        {
            ComputeResourceLimits limits = compute.ResourceLimits;
            Console.WriteLine(
                $"[R1 Stress {name}] PeakSurfaces={peak.Surfaces}/{limits.MaxLiveSurfaces}, " +
                $"PeakBytes={peak.Bytes / (1024.0 * 1024.0):F2}/{limits.MaxLiveSurfaceBytes / (1024.0 * 1024.0):F0}MB, " +
                $"PeakDispatches={peak.Dispatches}/{limits.MaxGlobalOutstandingDispatches}, " +
                $"PeakWork={peak.Work:N0}/{limits.MaxGlobalOutstandingWorkUnits:N0}, " +
                $"SettledSurfaces={compute.LiveSurfaceCount}");
        }

        GpuTestRunner.Run((gl, _, _) =>
        {
            using var compute = new MandelbrotCompute(gl, 1024, 1024);

            // Scenario A & B: Exact Codex 24-restart repro (1024x1024, Preset 6 ForceFP64 3200 iter, zero sleep)
            // with previews ON and OFF.
            foreach (bool enablePreview in new[] { true, false })
            {
                compute.Resize(1024, 1024);
                compute.FractalType = FractalKind.Mandelbrot;
                compute.CurrentPrecisionMode = PrecisionMode.ForceFP64;
                compute.MaxIterations = 3200;
                compute.EnableCoarsePreview = enablePreview;
                compute.CenterX = -0.743644786;
                compute.CenterY = 0.1318252536;
                compute.Zoom = 2_500_000.0;

                compute.Compute();
                gl.Finish();
                var warmupPeak = default((int, long, int, long));
                DrainAndAssertSettled(compute, $"CodexReproWarmup Preview={enablePreview}", ref warmupPeak);

                var peak = default((int Surfaces, long Bytes, int Dispatches, long Work));
                double finalCenterX = compute.CenterX;
                for (int i = 1; i <= 24; i++)
                {
                    compute.CenterX += 0.0001 / compute.Zoom;
                    finalCenterX = compute.CenterX;

                    compute.BeginCompute();
                    AssertAndRecord(compute, $"CodexRepro Preview={enablePreview} Begin {i}", ref peak);
                    compute.StepCompute(12.0);
                    AssertAndRecord(compute, $"CodexRepro Preview={enablePreview} Step12 {i}", ref peak);
                }

                DrainAndAssertSettled(compute, $"CodexRepro Preview={enablePreview}", ref peak);
                Assert.IsNotNull(compute.PublishedFrame);
                Assert.IsTrue(compute.PublishedFrame.IsComplete);
                Assert.AreEqual(finalCenterX, compute.PublishedFrame.CenterX, 1e-12);
                Assert.AreEqual(compute.Zoom, compute.PublishedFrame.Zoom, 1e-9);
                LogScenario($"Codex24(Preview={enablePreview})", compute, peak);
            }

            // Scenario C: Rapid preset changes across Presets 1..6.
            var presetPeak = default((int Surfaces, long Bytes, int Dispatches, long Work));
            IReadOnlyList<FractalPreset> presets = FractalCatalog.Definitions[0].Presets;
            compute.Resize(1024, 1024);
            compute.CurrentPrecisionMode = PrecisionMode.Auto;
            compute.EnableCoarsePreview = true;
            for (int p = 0; p < presets.Count; p++)
            {
                FractalPreset preset = presets[p];
                compute.CenterX = preset.CenterX;
                compute.CenterY = preset.CenterY;
                compute.Zoom = preset.Zoom;
                compute.MaxIterations = preset.Iterations;
                compute.BeginCompute();
                AssertAndRecord(compute, $"Preset {p + 1} Begin", ref presetPeak);
                compute.StepCompute(12.0);
                AssertAndRecord(compute, $"Preset {p + 1} Step", ref presetPeak);
            }
            DrainAndAssertSettled(compute, "RapidPresetChanges", ref presetPeak);
            Assert.AreEqual(presets[^1].CenterX, compute.PublishedFrame!.CenterX, 1e-12);
            LogScenario("RapidPresets", compute, presetPeak);

            // Scenario D: Rapid resizes up to 4096x4096 @ 50M cancellation and recovery.
            var resizePeak = default((int Surfaces, long Bytes, int Dispatches, long Work));
            int[] sizes = { 1280, 720, 2560, 1440, 4096, 4096, 1920, 1080 };
            for (int i = 0; i < sizes.Length; i += 2)
            {
                compute.Resize(sizes[i], sizes[i + 1]);
                compute.CurrentPrecisionMode = PrecisionMode.Auto;
                compute.MaxIterations = 50_000_000;
                compute.EnableCoarsePreview = true;
                compute.CenterX = -0.743643887037151;
                compute.CenterY = 0.13182590420533;
                compute.Zoom = 4.0 + i;

                compute.BeginCompute();
                AssertAndRecord(compute, $"50M Resize {sizes[i]}x{sizes[i + 1]} Begin", ref resizePeak);
                compute.StepCompute(1.0);
                AssertAndRecord(compute, $"50M Resize {sizes[i]}x{sizes[i + 1]} Step1", ref resizePeak);
                compute.StepCompute(1.0);
                AssertAndRecord(compute, $"50M Resize {sizes[i]}x{sizes[i + 1]} Step2", ref resizePeak);
            }

            // Finish a normal settle frame cleanly after cancelling 50M work.
            compute.Resize(1280, 720);
            compute.CurrentPrecisionMode = PrecisionMode.Auto;
            compute.MaxIterations = 1200;
            compute.CenterX = -0.743643887037151;
            compute.CenterY = 0.13182590420533;
            compute.Zoom = 80.0;
            compute.BeginCompute();
            DrainAndAssertSettled(compute, "Post-50M Recovery", ref resizePeak);

            gl.Finish();
            AssertAndRecord(compute, "Final", ref resizePeak);
            LogScenario("Resize50MCancel", compute, resizePeak);
            Console.WriteLine(
                $"[R1 Stress Overall] PeakSurfaces={compute.PeakLiveSurfaces}/{compute.ResourceLimits.MaxLiveSurfaces}, " +
                $"PeakBytes={compute.PeakLiveSurfaceBytes / (1024.0 * 1024.0):F2}/{compute.ResourceLimits.MaxLiveSurfaceBytes / (1024.0 * 1024.0):F0}MB, " +
                $"PeakDispatches={compute.PeakGlobalOutstandingDispatches}/{compute.ResourceLimits.MaxGlobalOutstandingDispatches}, " +
                $"PeakWork={compute.PeakGlobalOutstandingWorkUnits:N0}/{compute.ResourceLimits.MaxGlobalOutstandingWorkUnits:N0}");
        });
    }

    private static unsafe byte[] ReadBackBufferBgra(GL gl, int width, int height)
    {
        byte[] buffer = new byte[width * height * 4];
        gl.PixelStore(PixelStoreParameter.PackAlignment, 1);
        gl.ReadBuffer(ReadBufferMode.Back);
        fixed (byte* ptr = buffer)
        {
            gl.ReadPixels(0, 0, (uint)width, (uint)height, Silk.NET.OpenGL.PixelFormat.Bgra, PixelType.UnsignedByte, ptr);
        }
        return buffer;
    }

    private static bool Validate2DTopDownPixels(
        byte[] backBufferBgra,
        int fbW,
        int fbH,
        Matrix4x4 viewProj,
        float[] heightTex,
        int texW,
        int texH,
        uint minBits,
        uint maxBits,
        float[] paletteRgb,
        float paletteCycles,
        int channelTolerance,
        out string failureReason)
    {
        if (backBufferBgra.Length < fbW * fbH * 4)
        {
            failureReason = $"Framebuffer buffer length {backBufferBgra.Length} is smaller than {fbW}x{fbH}x4.";
            return false;
        }

        // Verify background margin sample outside [-1, 1] quad matches clear color (0.02, 0.02, 0.05 -> BGRA 13, 5, 5).
        const int bgX = 4;
        const int bgY = 4;
        float bgMouseY = fbH - (bgY + 0.5f);
        float bgNdcX = (2f * (bgX + 0.5f) / fbW) - 1f;
        float bgNdcY = 1f - (2f * bgMouseY / fbH);
        bool hitQuadAtMargin = TerrainRayPicker.TryIntersectBasePlane(bgX + 0.5f, bgMouseY, fbW, fbH, viewProj, out Vector3 bgWorld);
        if (hitQuadAtMargin ||
            !TerrainRayPicker.TryUnprojectNdc(bgNdcX, bgNdcY, 0f, viewProj, out Vector3 bgP0) ||
            !TerrainRayPicker.TryUnprojectNdc(bgNdcX, bgNdcY, 1f, viewProj, out Vector3 bgP1))
        {
            failureReason = $"Background probe ({bgX},{bgY}) did not project cleanly outside quad: hit={hitQuadAtMargin} world={bgWorld}.";
            return false;
        }

        Vector3 bgRayDir = bgP1 - bgP0;
        Vector3 bgPlaneHit = bgP0 + bgRayDir * (-bgP0.Y / bgRayDir.Y);
        if (MathF.Abs(bgPlaneHit.X) <= 1.0f && MathF.Abs(bgPlaneHit.Z) <= 1.0f)
        {
            failureReason = $"Background probe ({bgX},{bgY}) unexpectedly landed inside [-1, 1] quad: {bgPlaneHit}.";
            return false;
        }

        int bgIdx = (bgY * fbW + bgX) * 4;
        if (Math.Abs(backBufferBgra[bgIdx + 0] - 13) > 4 ||
            Math.Abs(backBufferBgra[bgIdx + 1] - 5) > 4 ||
            Math.Abs(backBufferBgra[bgIdx + 2] - 5) > 4)
        {
            failureReason =
                $"Background pixel ({bgX},{bgY}) expected ~BGR(13,5,5) but got BGR({backBufferBgra[bgIdx + 0]},{backBufferBgra[bgIdx + 1]},{backBufferBgra[bgIdx + 2]}).";
            return false;
        }

        // Six off-center quadrant UV coordinates away from quad borders and the u == v triangle seam.
        (float u, float v)[] uvProbes =
        [
            (0.26f, 0.34f),
            (0.74f, 0.29f),
            (0.28f, 0.73f),
            (0.72f, 0.64f),
            (0.38f, 0.22f),
            (0.64f, 0.78f)
        ];

        int nonClearProbes = 0;
        for (int p = 0; p < uvProbes.Length; p++)
        {
            float wx = uvProbes[p].u * 2f - 1f;
            float wz = uvProbes[p].v * 2f - 1f;
            Vector4 clip = Vector4.Transform(new Vector4(wx, 0f, wz, 1f), viewProj);
            if (MathF.Abs(clip.W) < 1e-6f)
            {
                failureReason = $"Degenerate clip W for probe {p}.";
                return false;
            }

            float ndcX = clip.X / clip.W;
            float ndcY = clip.Y / clip.W;
            int px = Math.Clamp((int)MathF.Floor((ndcX + 1f) * 0.5f * fbW), 0, fbW - 1);
            int py = Math.Clamp((int)MathF.Floor((ndcY + 1f) * 0.5f * fbH), 0, fbH - 1);

            if (!TerrainRayPicker.TryIntersectBasePlane(px + 0.5f, fbH - (py + 0.5f), fbW, fbH, viewProj, out Vector3 exactWorld) ||
                MathF.Abs(exactWorld.X) > 0.99f ||
                MathF.Abs(exactWorld.Z) > 0.99f)
            {
                failureReason = $"Probe ({uvProbes[p].u},{uvProbes[p].v}) at ({px},{py}) landed outside quad: {exactWorld}.";
                return false;
            }

            float exactU = (exactWorld.X + 1f) * 0.5f;
            float exactV = (exactWorld.Z + 1f) * 0.5f;
            float rawHeight = SampleHeightBilinearClamped(heightTex, texW, texH, exactU, exactV);
            (byte expR, byte expG, byte expB) = EvaluateTopDownShaderColor(rawHeight, minBits, maxBits, paletteRgb, paletteCycles);

            int idx = (py * fbW + px) * 4;
            byte actB = backBufferBgra[idx + 0];
            byte actG = backBufferBgra[idx + 1];
            byte actR = backBufferBgra[idx + 2];

            if (Math.Abs(actB - 13) + Math.Abs(actG - 5) + Math.Abs(actR - 5) > 25)
                nonClearProbes++;

            if (Math.Abs(actR - expR) > channelTolerance ||
                Math.Abs(actG - expG) > channelTolerance ||
                Math.Abs(actB - expB) > channelTolerance)
            {
                failureReason =
                    $"UV({uvProbes[p].u:F2},{uvProbes[p].v:F2}) px({px},{py}) expected RGB({expR},{expG},{expB}) " +
                    $"but got RGB({actR},{actG},{actB}) (raw={rawHeight:F4}).";
                return false;
            }
        }

        if (nonClearProbes < 2)
        {
            failureReason = $"Expected distinct fractal signal on >= 2 off-center probes, got {nonClearProbes}.";
            return false;
        }

        failureReason = string.Empty;
        return true;
    }

    private static float SampleHeightBilinearClamped(float[] heightTex, int texW, int texH, float u, float v)
    {
        float halfU = 0.5f / Math.Max(texW, 1);
        float halfV = 0.5f / Math.Max(texH, 1);
        float clampedU = Math.Clamp(u, halfU, 1f - halfU);
        float clampedV = Math.Clamp(v, halfV, 1f - halfV);

        float fx = clampedU * texW - 0.5f;
        float fy = clampedV * texH - 0.5f;
        int x0 = Math.Clamp((int)MathF.Floor(fx), 0, texW - 1);
        int y0 = Math.Clamp((int)MathF.Floor(fy), 0, texH - 1);
        int x1 = Math.Min(x0 + 1, texW - 1);
        int y1 = Math.Min(y0 + 1, texH - 1);
        float tx = Math.Clamp(fx - MathF.Floor(fx), 0f, 1f);
        float ty = Math.Clamp(fy - MathF.Floor(fy), 0f, 1f);

        float c00 = heightTex[y0 * texW + x0];
        float c10 = heightTex[y0 * texW + x1];
        float c01 = heightTex[y1 * texW + x0];
        float c11 = heightTex[y1 * texW + x1];

        float top = float.Lerp(c00, c10, tx);
        float bottom = float.Lerp(c01, c11, tx);
        return float.Lerp(top, bottom, ty);
    }

    private static (byte R, byte G, byte B) EvaluateTopDownShaderColor(
        float rawValue,
        uint minBits,
        uint maxBits,
        float[] paletteRgb,
        float paletteCycles)
    {
        if (rawValue <= 0f || minBits == 0xFFFFFFFFu || maxBits == 0u)
            return (0, 0, 0);

        float minVal = BitConverter.UInt32BitsToSingle(minBits);
        float maxVal = BitConverter.UInt32BitsToSingle(maxBits);
        float range = MathF.Max(1e-6f, maxVal - minVal);
        float normValue = MathF.Max(0.0001f, Math.Clamp((rawValue - minVal) / range, 0f, 1f));

        float emphasizedValue = float.Lerp(normValue, MathF.Sqrt(normValue), 0.68f);
        float primaryBand = emphasizedValue * paletteCycles;
        float secondaryBand = (emphasizedValue * emphasizedValue * 0.75f + normValue * 1.6f) * (paletteCycles * 0.45f);

        static float Fract(float x) => x - MathF.Floor(x);
        static float SmoothStep(float e0, float e1, float x)
        {
            float t = Math.Clamp((x - e0) / (e1 - e0), 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        float paletteT = Fract(float.Lerp(Fract(primaryBand), Fract(secondaryBand), 0.24f));
        int paletteSize = Math.Max(paletteRgb.Length / 3, 1);
        float pf = paletteT * paletteSize - 0.5f;
        int floorIdx = (int)MathF.Floor(pf);
        int i0 = ((floorIdx % paletteSize) + paletteSize) % paletteSize;
        int i1 = (i0 + 1) % paletteSize;
        float pt = pf - floorIdx;

        float pr = float.Lerp(paletteRgb[i0 * 3 + 0], paletteRgb[i1 * 3 + 0], pt);
        float pg = float.Lerp(paletteRgb[i0 * 3 + 1], paletteRgb[i1 * 3 + 1], pt);
        float pb = float.Lerp(paletteRgb[i0 * 3 + 2], paletteRgb[i1 * 3 + 2], pt);

        float contour = SmoothStep(0.12f, 0.88f, Fract(primaryBand * 2.1f + secondaryBand));
        float gain = 0.9f + contour * 0.16f;
        pr = Math.Clamp(pr * gain, 0f, 1f) * 1.03f;
        pg = Math.Clamp(pg * gain, 0f, 1f) * 1.03f;
        pb = Math.Clamp(pb * gain, 0f, 1f) * 1.03f;

        pr /= pr + 1f;
        pg /= pg + 1f;
        pb /= pb + 1f;

        byte r = (byte)Math.Clamp((int)MathF.Round(MathF.Pow(pr, 1f / 2.2f) * 255f), 0, 255);
        byte g = (byte)Math.Clamp((int)MathF.Round(MathF.Pow(pg, 1f / 2.2f) * 255f), 0, 255);
        byte b = (byte)Math.Clamp((int)MathF.Round(MathF.Pow(pb, 1f / 2.2f) * 255f), 0, 255);
        return (r, g, b);
    }

    [TestMethod]
    public void R5_HeadlessDisposalAndCancellation_FinalizesDispatchBreadcrumbAndPreservesRealCrashWarning()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"MandelbrotGpuR5-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string breadcrumbPath = Path.Combine(tempDir, "last-dispatch.log");

        static string CaptureStderr(Action action)
        {
            TextWriter originalErr = Console.Error;
            using var captured = new StringWriter();
            Console.SetError(captured);
            try
            {
                action();
            }
            finally
            {
                Console.SetError(originalErr);
            }
            return captured.ToString();
        }

        try
        {
            GpuTestRunner.Run((gl, window, _) =>
            {
                // Case 1: Orderly headless disposal while heavy GPU compute is still InProgress finalizes breadcrumb.
                using (var app1 = new MandelbrotApp { DispatchBreadcrumbPathOverride = breadcrumbPath })
                {
                    app1.InitializeHeadless(gl, window);
                    while (app1.CurrentPerformanceSettings.Profile != PerformanceProfile.Quality)
                        app1.DispatchTestCommand(SilkKey.N);
                    app1.DispatchTestCommand(SilkKey.Number6);
                    app1.StepHeadlessFrame(1.0 / 60.0);

                    Assert.IsTrue(File.Exists(breadcrumbPath));
                    string midContents = File.ReadAllText(breadcrumbPath);
                    Assert.IsTrue(midContents.Contains("Status: InProgress", StringComparison.Ordinal), midContents);
                    Assert.IsTrue(app1.GetHudSnapshot().IsComputing);
                }

                string finalizedContents = File.ReadAllText(breadcrumbPath);
                Assert.IsFalse(finalizedContents.Contains("Status: InProgress", StringComparison.Ordinal), finalizedContents);
                Assert.IsTrue(finalizedContents.Contains("Status: CleanExit (Cancelled)", StringComparison.Ordinal), finalizedContents);

                // Next session must start cleanly without a false crash warning; Case 2 switches heavy -> light FP32 and disposes.
                string errAfterCancel = CaptureStderr(() =>
                {
                    using var app2 = new MandelbrotApp { DispatchBreadcrumbPathOverride = breadcrumbPath };
                    app2.InitializeHeadless(gl, window);
                    Assert.IsFalse(app2.DetectedInterruptedPreviousRun);
                    Assert.IsNull(app2.InterruptedDispatchBreadcrumbPath);

                    while (app2.CurrentPerformanceSettings.Profile != PerformanceProfile.Quality)
                        app2.DispatchTestCommand(SilkKey.N);
                    app2.DispatchTestCommand(SilkKey.Number6);
                    app2.StepHeadlessFrame(1.0 / 60.0);
                    Assert.IsTrue(File.ReadAllText(breadcrumbPath).Contains("Status: InProgress", StringComparison.Ordinal));

                    app2.DispatchTestCommand(SilkKey.T); // Switch to FP32 Julia overview -> cancels active heavy breadcrumb
                    app2.StepHeadlessFrame(1.0 / 60.0);
                    string supersededContents = File.ReadAllText(breadcrumbPath);
                    Assert.IsFalse(supersededContents.Contains("Status: InProgress", StringComparison.Ordinal), supersededContents);
                });
                Assert.IsFalse(
                    errAfterCancel.Contains("WARNING: Previous run terminated mid-GPU-dispatch", StringComparison.Ordinal),
                    errAfterCancel);

                string errAfterSupersede = CaptureStderr(() =>
                {
                    using var app3 = new MandelbrotApp { DispatchBreadcrumbPathOverride = breadcrumbPath };
                    app3.InitializeHeadless(gl, window);
                    Assert.IsFalse(app3.DetectedInterruptedPreviousRun);
                });
                Assert.IsFalse(
                    errAfterSupersede.Contains("WARNING: Previous run terminated mid-GPU-dispatch", StringComparison.Ordinal),
                    errAfterSupersede);

                // Case 3: A genuinely interrupted session leaving Status: InProgress still triggers the startup warning,
                // and cleanly exiting that recovery session clears it for the following launch.
                File.WriteAllText(
                    breadcrumbPath,
                    "Timestamp (UTC): 2026-12-15T12:00:00.0000000Z\nStatus: InProgress\n\nDiagnostics:\nSimulated crash\n");

                string errOnCrashRecovery = CaptureStderr(() =>
                {
                    using var recoveryApp = new MandelbrotApp { DispatchBreadcrumbPathOverride = breadcrumbPath };
                    recoveryApp.InitializeHeadless(gl, window);
                    Assert.IsTrue(recoveryApp.DetectedInterruptedPreviousRun);
                    Assert.AreEqual(breadcrumbPath, recoveryApp.InterruptedDispatchBreadcrumbPath);
                });
                Assert.IsTrue(
                    errOnCrashRecovery.Contains("WARNING: Previous run terminated mid-GPU-dispatch", StringComparison.Ordinal),
                    errOnCrashRecovery);

                Assert.IsFalse(File.ReadAllText(breadcrumbPath).Contains("Status: InProgress", StringComparison.Ordinal));

                string errAfterRecoveryExit = CaptureStderr(() =>
                {
                    using var cleanApp = new MandelbrotApp { DispatchBreadcrumbPathOverride = breadcrumbPath };
                    cleanApp.InitializeHeadless(gl, window);
                    Assert.IsFalse(cleanApp.DetectedInterruptedPreviousRun);
                });
                Assert.IsFalse(
                    errAfterRecoveryExit.Contains("WARNING: Previous run terminated mid-GPU-dispatch", StringComparison.Ordinal),
                    errAfterRecoveryExit);
            });
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void HeldNavigationKey_MovesWithElapsedTimeAtAnyFrameRate()
    {
        GpuTestRunner.Run((gl, window, _) =>
        {
            double Move(double frameSeconds, int frames, bool releaseBeforeFirstFrame)
            {
                using var app = new MandelbrotApp();
                app.InitializeHeadless(gl, window);
                app.StepHeadlessFrame(1.0 / 60.0, render: false);
                double before = app.GetHudSnapshot().CenterX;
                app.HandleMainWindowKeyDown(SilkKey.D, 0x20, shift: false);
                if (releaseBeforeFirstFrame)
                    app.HandleMainWindowKeyUp(SilkKey.D);
                for (int i = 0; i < frames; i++)
                    app.StepHeadlessFrame(frameSeconds, render: false);
                app.HandleMainWindowKeyUp(SilkKey.D);
                app.StepHeadlessFrame(frameSeconds, render: false);
                return app.GetHudSnapshot().CenterX - before;
            }

            // A quarter of a second at 500 and at 80 frames per second.
            double fast = Move(0.002, 125, releaseBeforeFirstFrame: false);
            double slow = Move(0.0125, 20, releaseBeforeFirstFrame: false);
            Assert.IsTrue(slow > 0);
            Assert.AreEqual(slow, fast, slow * 0.1, "Holding a key must move as far at a high frame rate as at a low one.");

            // A tap released before the next frame still moves one 8 ms step.
            double tap = Move(0.002, 1, releaseBeforeFirstFrame: true);
            Assert.AreEqual(slow * 0.008 / 0.25, tap, slow * 0.008 / 0.25 * 0.05);
            Assert.AreEqual(GLEnum.NoError, gl.GetError());
        });
    }

    [TestMethod]
    public void R5_DispatchBreadcrumb_IsWrittenOncePerNavigationAndRefreshedForLongRenders()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"MandelbrotGpuR5b-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string breadcrumbPath = Path.Combine(tempDir, "last-dispatch.log");
        try
        {
            GpuTestRunner.Run((gl, window, _) =>
            {
                using var app = new MandelbrotApp { DispatchBreadcrumbPathOverride = breadcrumbPath };
                app.InitializeHeadless(gl, window);
                while (app.CurrentPerformanceSettings.Profile != PerformanceProfile.Quality)
                    app.DispatchTestCommand(SilkKey.N);
                app.DispatchTestCommand(SilkKey.Number6);
                PumpUntilSettled(app);
                Assert.IsTrue(File.ReadAllText(breadcrumbPath).Contains("Status: Completed", StringComparison.Ordinal));

                // Holding a key starts a heavy render in every frame. The log must not be written each time.
                int beforeNavigation = app.DispatchBreadcrumbWriteCount;
                app.SetSyntheticHeldKey(SilkKey.D, true);
                for (int i = 0; i < 60; i++)
                    app.StepHeadlessFrame(1.0 / 60.0);
                app.SetSyntheticHeldKey(SilkKey.D, false);
                int duringNavigation = app.DispatchBreadcrumbWriteCount - beforeNavigation;
                Assert.IsTrue(duringNavigation is >= 1 and <= 3, $"{duringNavigation} log writes during 60 navigation frames.");
                Assert.IsTrue(File.ReadAllText(breadcrumbPath).Contains("Status: InProgress", StringComparison.Ordinal));

                PumpUntilSettled(app);
                string completed = File.ReadAllText(breadcrumbPath);
                StringAssert.Contains(completed, "Status: Completed");
                StringAssert.Contains(completed, $"Center: {app.GetHudSnapshot().CenterX:G17}, ");

                // A render that is replaced by a long one gets the long one's view once it has lasted a moment.
                while (app.CurrentPrecisionMode != PrecisionMode.ForceFP64)
                    app.DispatchTestCommand(SilkKey.M);
                app.StepHeadlessFrame(1.0 / 60.0);
                int beforePan = app.DispatchBreadcrumbWriteCount;
                app.SetSyntheticHeldKey(SilkKey.D, true);
                app.StepHeadlessFrame(1.0 / 60.0);
                app.SetSyntheticHeldKey(SilkKey.D, false);
                Assert.AreEqual(beforePan, app.DispatchBreadcrumbWriteCount, "A replacing render must not write at once.");
                var clock = Stopwatch.StartNew();
                while (app.DispatchBreadcrumbWriteCount == beforePan && app.GetHudSnapshot().IsComputing && clock.Elapsed < TimeSpan.FromSeconds(10))
                    app.StepHeadlessFrame(1.0 / 60.0);
                string refreshed = File.ReadAllText(breadcrumbPath);
                Assert.IsTrue(clock.Elapsed >= TimeSpan.FromMilliseconds(500), $"Refreshed after {clock.ElapsedMilliseconds} ms.");
                StringAssert.Contains(refreshed, app.GetHudSnapshot().IsComputing ? "Status: InProgress" : "Status: Completed");
                StringAssert.Contains(refreshed, $"Center: {app.GetHudSnapshot().CenterX:G17}, ");
            });
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }

        static void PumpUntilSettled(MandelbrotApp app)
        {
            var timeout = Stopwatch.StartNew();
            do
            {
                app.StepHeadlessFrame(1.0 / 60.0);
                if (!app.GetHudSnapshot().IsComputing && app.CurrentDisplayedFrame is { IsComplete: true })
                    return;
                Thread.Sleep(0);
            } while (timeout.Elapsed < TimeSpan.FromSeconds(20));

            Assert.Fail("The render did not finish.");
        }
    }

    [TestMethod]
    public void R6_ComputeMemoryLimit_EnforcesExactFitRejectsOversizedPromptlyAndRetriesTemporaryShortage()
    {
        GpuTestRunner.Run((gl, _, _) =>
        {
            long bytes64x64 = ComputeResourceLimiter.CalculateSurfaceBytes(64, 64);
            Assert.AreEqual(16_384L, bytes64x64);

            // Case 1: Empty pool exact fit (16,384 bytes) succeeds on first allocation.
            using (var exactCompute = new MandelbrotCompute(gl, 64, 64)
            {
                EnableCoarsePreview = false,
                MaxLiveSurfaceBytesLimit = bytes64x64
            })
            {
                HeightFieldFrame frame = exactCompute.Compute();
                gl.Finish();
                Assert.IsTrue(frame.IsComplete);
                Assert.AreEqual(1, exactCompute.LiveSurfaceCount);
                Assert.AreEqual(bytes64x64, exactCompute.LiveSurfaceBytes);
                Assert.IsTrue(exactCompute.LastCompletedJobConfirmedByFence);
            }

            // Case 2: One byte over budget (16,383 bytes limit for 16,384 byte surface) fails promptly without queuing or allocating.
            using (var overByOneCompute = new MandelbrotCompute(gl, 64, 64)
            {
                EnableCoarsePreview = false,
                MaxLiveSurfaceBytesLimit = bytes64x64 - 1
            })
            {
                var sw = Stopwatch.StartNew();
                Assert.ThrowsException<InvalidOperationException>(() => overByOneCompute.BeginCompute());
                Assert.ThrowsException<InvalidOperationException>(() => overByOneCompute.Compute());
                sw.Stop();

                Assert.IsTrue(sw.Elapsed < TimeSpan.FromMilliseconds(250), $"Rejection took unexpectedly long: {sw.Elapsed.TotalMilliseconds:F1} ms");
                Assert.AreEqual(0, overByOneCompute.LiveSurfaceCount);
                Assert.AreEqual(0L, overByOneCompute.LiveSurfaceBytes);
                Assert.IsFalse(overByOneCompute.HasPendingCompute);
                Assert.AreEqual(0UL, overByOneCompute.ActiveJobId);
            }

            // Case 3: Default 200 MB limit rejects oversized 8192x8192 (256 MB) request promptly (preview ON and OFF).
            foreach (bool enablePreview in new[] { true, false })
            {
                using var oversizedCompute = new MandelbrotCompute(gl, 8192, 8192)
                {
                    EnableCoarsePreview = enablePreview
                };

                var sw = Stopwatch.StartNew();
                InvalidOperationException ex = Assert.ThrowsException<InvalidOperationException>(() => oversizedCompute.BeginCompute());
                sw.Stop();

                Assert.IsTrue(ex.Message.Contains("8192x8192", StringComparison.Ordinal), ex.Message);
                Assert.IsTrue(sw.Elapsed < TimeSpan.FromMilliseconds(250), $"Oversized rejection took {sw.Elapsed.TotalMilliseconds:F1} ms");
                Assert.AreEqual(0, oversizedCompute.LiveSurfaceCount);
                Assert.AreEqual(0L, oversizedCompute.LiveSurfaceBytes);
                Assert.IsFalse(oversizedCompute.HasPendingCompute);
            }

            // Case 4: Temporary surface shortage from in-flight/retired work remains retryable and completes cleanly.
            long bytes256x256 = ComputeResourceLimiter.CalculateSurfaceBytes(256, 256);
            using var retryCompute = new MandelbrotCompute(gl, 256, 256)
            {
                EnableCoarsePreview = false,
                MaxLiveSurfaceBytesLimit = 2L * bytes256x256
            };

            HeightFieldFrame initial = retryCompute.Compute();
            Assert.IsTrue(initial.IsComplete);

            retryCompute.CurrentPrecisionMode = PrecisionMode.ForceFP64;
            retryCompute.MaxIterations = 4096;
            retryCompute.Zoom = 120.0;
            retryCompute.BeginCompute();
            retryCompute.StepCompute(0); // Allocate 2nd surface and leave pass in-flight

            retryCompute.Zoom = 200.0;
            retryCompute.MaxIterations = 256;
            retryCompute.BeginCompute(); // Retires 2nd surface; must remain retryable under 2-surface budget
            Assert.IsTrue(retryCompute.HasPendingCompute);

            var drainSw = Stopwatch.StartNew();
            while (retryCompute.HasPendingCompute || retryCompute.RetiredSurfaceCount > 0)
            {
                retryCompute.StepCompute(2.0);
                Assert.IsTrue(retryCompute.LiveSurfaceBytes <= retryCompute.ResourceLimits.MaxLiveSurfaceBytes);
                Assert.IsTrue(drainSw.Elapsed < TimeSpan.FromSeconds(15), "Timed out draining retryable temporary shortage job.");
                Thread.Sleep(0);
            }

            gl.Finish();
            Assert.IsNotNull(retryCompute.PublishedFrame);
            Assert.IsTrue(retryCompute.PublishedFrame.IsComplete);
            Assert.AreEqual(200.0, retryCompute.PublishedFrame.Zoom, 1e-9);
            Assert.IsTrue(retryCompute.PeakLiveSurfaceBytes <= 2L * bytes256x256);
            Assert.AreEqual(GLEnum.NoError, gl.GetError());
        });
    }

    private static unsafe byte[] ReadAuxTextureRgba(GL gl, uint textureHandle, int width, int height)
    {
        byte[] pixels = new byte[width * height * 4];
        gl.BindTexture(TextureTarget.Texture2D, textureHandle);
        fixed (byte* ptr = pixels)
        {
            gl.GetTexImage(TextureTarget.Texture2D, 0, PixelFormat.Rgba, PixelType.UnsignedByte, ptr);
        }
        gl.BindTexture(TextureTarget.Texture2D, 0);
        return pixels;
    }

    private static int CountDifferingPixels(byte[] a, byte[] b, int channelThreshold = 8)
    {
        int diff = 0;
        for (int i = 0; i + 3 < Math.Min(a.Length, b.Length); i += 4)
        {
            if (Math.Abs(a[i] - b[i]) > channelThreshold ||
                Math.Abs(a[i + 1] - b[i + 1]) > channelThreshold ||
                Math.Abs(a[i + 2] - b[i + 2]) > channelThreshold)
            {
                diff++;
            }
        }
        return diff;
    }

    [TestMethod]
    public void AuxChannelCompute_GeneratesValidDeTrapStripeAndInteriorAcrossPrecisionsAndSplitPasses()
    {
        GpuTestRunner.Run((gl, _, _) =>
        {
            using var compute = new MandelbrotCompute(gl, 128, 128)
            {
                EnableCoarsePreview = false,
                FractalType = FractalKind.Mandelbrot,
                CenterX = -0.55,
                CenterY = 0.0,
                Zoom = 1.1,
                MaxIterations = 256
            };

            // Default disabled -> no aux texture allocated and standard 4 B/px footprint
            compute.EnableAuxiliaryFeatures = false;
            HeightFieldFrame noAux = compute.Compute();
            gl.Finish();
            Assert.AreEqual(0u, noAux.AuxTextureHandle);
            Assert.AreEqual(ComputeResourceLimiter.CalculateSurfaceBytes(128, 128, includeAux: false), compute.LiveSurfaceBytes);

            // Enabled across FP32, DF64, and FP64 + forced split passes
            compute.EnableAuxiliaryFeatures = true;
            foreach (PrecisionMode mode in new[] { PrecisionMode.ForceFP32, PrecisionMode.ForceDF64, PrecisionMode.ForceFP64 })
            {
                compute.CurrentPrecisionMode = mode;
                compute.MaxPassWorkUnits = mode == PrecisionMode.ForceDF64 ? 4_000_000L : MandelbrotCompute.DefaultMaxPassWorkUnits;
                HeightFieldFrame frame = compute.Compute();
                gl.Finish();

                Assert.IsTrue(frame.AuxTextureHandle != 0u, $"Expected AuxTextureHandle for {mode}.");
                Assert.AreEqual(GLEnum.NoError, gl.GetError());

                float[] heights = GpuTestRunner.ReadHeightTexture(gl, frame.TextureHandle, 128, 128);
                byte[] aux = ReadAuxTextureRgba(gl, frame.AuxTextureHandle, 128, 128);

                int interiorNonZero = 0;
                int exteriorDeHigh = 0;
                int exteriorDeLow = 0;
                var trapDistinct = new HashSet<byte>();
                var stripeDistinct = new HashSet<byte>();

                for (int i = 0; i < 128 * 128; i++)
                {
                    byte deOrPot = aux[i * 4 + 0];
                    byte trap = aux[i * 4 + 1];
                    byte stripe = aux[i * 4 + 2];
                    byte angle = aux[i * 4 + 3];

                    if (heights[i] <= 0f)
                    {
                        if (deOrPot > 5 || angle > 5)
                            interiorNonZero++;
                    }
                    else
                    {
                        if (deOrPot >= 140)
                            exteriorDeHigh++;
                        if (deOrPot <= 40)
                            exteriorDeLow++;
                        trapDistinct.Add(trap);
                        stripeDistinct.Add(stripe);
                    }
                }

                Assert.IsTrue(interiorNonZero > 200, $"[{mode}] Expected rich interior aux values, saw {interiorNonZero}.");
                Assert.IsTrue(exteriorDeHigh > 50, $"[{mode}] Expected high DE ridges near set boundary, saw {exteriorDeHigh}.");
                Assert.IsTrue(exteriorDeLow > 50, $"[{mode}] Expected low DE far outside set, saw {exteriorDeLow}.");
                Assert.IsTrue(trapDistinct.Count > 25, $"[{mode}] Expected diverse orbit traps, saw {trapDistinct.Count}.");
                Assert.IsTrue(stripeDistinct.Count > 25, $"[{mode}] Expected diverse stripe values, saw {stripeDistinct.Count}.");
            }

            long expectedAuxPoolBytes = ComputeResourceLimiter.CalculateSurfaceBytes(128, 128, includeAux: true) * compute.LiveSurfaceCount;
            Assert.AreEqual(expectedAuxPoolBytes, compute.LiveSurfaceBytes);
            Assert.AreEqual(GLEnum.NoError, gl.GetError());
        });
    }

    [TestMethod]
    public void VisualUpgradeModes_RenderWithoutGlErrorsAndProduceDistinctOutput()
    {
        GpuTestRunner.Run((gl, window, gpuInfo) =>
        {
            static void WaitForRenderedFrame(MandelbrotApp app)
            {
                var elapsed = Stopwatch.StartNew();
                do
                {
                    app.StepHeadlessFrame(1.0 / 60.0);
                    if (!app.GetHudSnapshot().IsComputing && app.CurrentDisplayedFrame is { IsComplete: true })
                        return;
                    Thread.Sleep(0);
                } while (elapsed.Elapsed < TimeSpan.FromSeconds(10));

                Assert.Fail("Timed out waiting for the visual settings to publish a completed frame.");
            }

            using var app = new MandelbrotApp();
            app.InitializeHeadless(gl, window);

            int fbW = window.FramebufferSize.X > 0 ? window.FramebufferSize.X : window.Size.X;
            int fbH = window.FramebufferSize.Y > 0 ? window.FramebufferSize.Y : window.Size.Y;

            // Baseline 3D frame under Full shading & turbulent preset 2 so lighting/sparkle variants are exercised
            app.ApplyPresetByIndex(1);
            app.SetShadingMode(ShadingMode.Full);
            app.SetVisualSettings(VisualSettings.Default);
            WaitForRenderedFrame(app);
            byte[] baseline3d = ReadBackBufferBgra(gl, fbW, fbH);
            Assert.AreEqual(GLEnum.NoError, gl.GetError(), gpuInfo.Renderer);

            VisualSettings[] variants3d =
            [
                VisualSettings.Default with { ColoringMode = ColoringMode.DistanceGlow },
                VisualSettings.Default with { ColoringMode = ColoringMode.OrbitTrap, InteriorMode = InteriorColorMode.DeepGlass },
                VisualSettings.Default with { ColoringMode = ColoringMode.StripeAverage, InteriorMode = InteriorColorMode.CyclePhase },
                VisualSettings.Default with { ColoringMode = ColoringMode.Combined, ToneMapping = ToneMappingMode.AcesFilmic },
                VisualSettings.Default with { HeightSource = HeightSourceMode.DistanceEstimate, HeightCurvePower = 1.6f },
                VisualSettings.Default with { HeightShadowsEnabled = true, LightAzimuthDegrees = -65f, LightElevationDegrees = 22f },
                VisualSettings.Default with { SurfaceMaterial = SurfaceMaterialMode.MetallicSlope, WaterLevel = 0.25f, SkyGradientEnabled = true },
                VisualSettings.Default with { AntiSparkleEnabled = true }
            ];

            foreach (VisualSettings variant in variants3d)
            {
                app.SetVisualSettings(variant);
                WaitForRenderedFrame(app);

                app.RenderHeadlessOnly(1.0 / 60.0);
                gl.Finish();
                Assert.AreEqual(GLEnum.NoError, gl.GetError(), $"3D mode failed GL error check: {variant}");

                byte[] pixels = ReadBackBufferBgra(gl, fbW, fbH);
                int diff = CountDifferingPixels(baseline3d, pixels, channelThreshold: 4);
                Assert.IsTrue(diff > 100, $"Expected 3D variant {variant} to alter rendered image cleanly (diff={diff}).");
            }

            // 2D Top-Down checks (color modes + 2x2 / 4x4 real-time SS)
            app.SetViewTopDown(true);
            app.SetVisualSettings(VisualSettings.Default);
            WaitForRenderedFrame(app);
            byte[] baseline2d = ReadBackBufferBgra(gl, fbW, fbH);
            Assert.AreEqual(GLEnum.NoError, gl.GetError());

            foreach (VisualSettings variant2d in new[]
            {
                VisualSettings.Default with { ColoringMode = ColoringMode.Combined, InteriorMode = InteriorColorMode.DeepGlass, ToneMapping = ToneMappingMode.AcesFilmic },
                VisualSettings.Default with { TopDownSuperSample = TopDownSuperSampleMode.Grid2x2 },
                VisualSettings.Default with { TopDownSuperSample = TopDownSuperSampleMode.Grid4x4 }
            })
            {
                app.SetVisualSettings(variant2d);
                WaitForRenderedFrame(app);

                app.RenderHeadlessOnly(1.0 / 60.0);
                gl.Finish();
                Assert.AreEqual(GLEnum.NoError, gl.GetError(), $"2D mode failed GL error check: {variant2d}");

                byte[] pixels2d = ReadBackBufferBgra(gl, fbW, fbH);
                int diff2d = CountDifferingPixels(baseline2d, pixels2d, channelThreshold: 4);
                Assert.IsTrue(diff2d > 50, $"Expected 2D variant {variant2d} to alter rendered output (diff={diff2d}).");
            }
        }, samples: 4, width: 256, height: 256);
    }

    [TestMethod]
    public void ProgressiveIdleAA_AccumulatesToMaxSamplesResetsOnChangeAndPreservesTerrainPicking()
    {
        GpuTestRunner.Run((gl, window, _) =>
        {
            using var app = new MandelbrotApp();
            app.InitializeHeadless(gl, window);
            for (int i = 0; i < 30 && app.GetHudSnapshot().IsComputing; i++)
                app.StepHeadlessFrame(1.0 / 60.0);

            app.SetVisualSettings(VisualSettings.Default with { ProgressiveAAEnabled = true });

            for (int f = 0; f < ProgressiveAccumulationTarget.MaxSamples + 2; f++)
                app.StepHeadlessFrame(1.0 / 60.0);

            gl.Finish();
            Assert.AreEqual(GLEnum.NoError, gl.GetError());
            Assert.AreEqual(ProgressiveAccumulationTarget.MaxSamples, app.ProgressiveSampleCount);
            Assert.AreEqual(ProgressiveAccumulationTarget.MaxSamples, app.GetHudSnapshot().ProgressiveSampleCount);

            // Visual parameter change resets sample counter and re-converges
            app.SetVisualSettings(VisualSettings.Default with { ProgressiveAAEnabled = true, WaterLevel = 0.15f });
            Assert.AreEqual(0, app.ProgressiveSampleCount);
            app.StepHeadlessFrame(1.0 / 60.0);
            Assert.AreEqual(1, app.ProgressiveSampleCount);

            for (int f = 1; f < ProgressiveAccumulationTarget.MaxSamples; f++)
                app.StepHeadlessFrame(1.0 / 60.0);
            Assert.AreEqual(ProgressiveAccumulationTarget.MaxSamples, app.ProgressiveSampleCount);

            // Resize resets sample counter cleanly
            app.TriggerTestResize(192, 192);
            app.StepHeadlessFrame(1.0 / 60.0);
            Assert.AreEqual(1, app.ProgressiveSampleCount);

            // Terrain depth picking skips progressive FBO and still resolves exact world depth
            double zoomBeforePick = app.GetHudSnapshot().Zoom;
            app.QueueTestTerrainPick(new Vector2(96f, 96f), zoomFactor: 2.5);
            app.StepHeadlessFrame(1.0 / 60.0);
            for (int i = 0; i < 60 && app.GetHudSnapshot().IsComputing; i++)
                app.StepHeadlessFrame(1.0 / 60.0);

            gl.Finish();
            Assert.AreEqual(zoomBeforePick * 2.5, app.GetHudSnapshot().Zoom, 1e-6);
            Assert.AreEqual(GLEnum.NoError, gl.GetError());
        }, samples: 4, width: 200, height: 200);
    }

    [TestMethod]
    public void UiActionQueue_AppliesVisualAndFractalChangesThreadSafely()
    {
        GpuTestRunner.Run((gl, window, _) =>
        {
            using var app = new MandelbrotApp();
            app.InitializeHeadless(gl, window);
            for (int i = 0; i < 30 && app.GetHudSnapshot().IsComputing; i++)
                app.StepHeadlessFrame(1.0 / 60.0);

            Assert.IsFalse(app.GetHudSnapshot().AuxChannelActive);

            // Switch to DistanceGlow -> triggers aux recompute automatically
            app.EnqueueUiAction(a =>
            {
                a.SetPaletteIndex(5);
                a.SetVisualSettings(a.CurrentVisualSettings with { ColoringMode = ColoringMode.DistanceGlow });
            });
            app.StepHeadlessFrame(1.0 / 60.0);
            for (int i = 0; i < 60 && (app.GetHudSnapshot().IsComputing || !app.GetHudSnapshot().AuxChannelActive); i++)
                app.StepHeadlessFrame(1.0 / 60.0);

            HudSnapshot snap1 = app.GetHudSnapshot();
            Assert.AreEqual(5, snap1.PaletteIndex);
            Assert.IsTrue(snap1.AuxChannelActive);
            Assert.AreEqual(ColoringMode.DistanceGlow, snap1.VisualSettings.ColoringMode);

            // Switching between aux modes reuses existing aux texture with zero recompute
            ulong jobIdBefore = app.CurrentDisplayedFrame!.JobId;
            app.EnqueueUiAction(a => a.SetVisualSettings(a.CurrentVisualSettings with { ColoringMode = ColoringMode.Combined, InteriorMode = InteriorColorMode.CyclePhase }));
            app.StepHeadlessFrame(1.0 / 60.0);
            Assert.IsFalse(app.GetHudSnapshot().IsComputing);
            Assert.AreEqual(jobIdBefore, app.CurrentDisplayedFrame!.JobId);
            Assert.AreEqual(ColoringMode.Combined, app.GetHudSnapshot().VisualSettings.ColoringMode);

            // Fractal, preset, and manual/auto iterations via UI actions
            app.EnqueueUiAction(a =>
            {
                a.SetFractalByIndex(2);
                a.ApplyPresetByIndex(3);
                a.SetMaxIterationsManual(512);
            });
            app.StepHeadlessFrame(1.0 / 60.0);
            for (int i = 0; i < 60 && app.GetHudSnapshot().IsComputing; i++)
                app.StepHeadlessFrame(1.0 / 60.0);

            HudSnapshot snap2 = app.GetHudSnapshot();
            Assert.AreEqual(2, snap2.FractalIndex);
            Assert.AreEqual(512, snap2.MaxIterations);
            Assert.IsFalse(snap2.AutoIterationsEnabled);
            Assert.AreEqual(GLEnum.NoError, gl.GetError());
        }, samples: 4, width: 200, height: 200);
    }
}
