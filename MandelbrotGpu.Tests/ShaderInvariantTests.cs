using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MandelbrotGpu.Tests;

[TestClass]
public sealed class ShaderInvariantTests
{
    [TestMethod]
    public void BuildComputeShaderSource_AllFractalsAndPrecisions_EnforceUniformBarrierFlowAndMetadata()
    {
        foreach (FractalKind kind in Enum.GetValues<FractalKind>())
        {
            foreach (ComputePrecision precision in Enum.GetValues<ComputePrecision>())
            {
                foreach ((bool enableAux, bool extendedRange) in new[] { (false, false), (true, false), (false, true) })
                {
                    string source = Shaders.BuildComputeShaderSource(kind, precision, enableAux, extendedRange);
                    bool perturbation = precision == ComputePrecision.Perturbation && PerturbationOrbit.Supports(kind);
                    bool shaderHasAux = enableAux && !perturbation;

                    // The length passed to the driver counts characters, so a multi-byte character cuts off the end.
                    Assert.IsTrue(source.All(char.IsAscii), $"Shader for {kind} ({precision}) must use ASCII only.");

                    Assert.IsTrue(
                        source.StartsWith("#version 430 core", StringComparison.Ordinal),
                        $"Shader for {kind} ({precision}, aux={enableAux}) must start with #version 430 core.");

                    Assert.IsTrue(
                        source.Contains($"#define ACTIVE_FRACTAL {(int)kind}", StringComparison.Ordinal),
                        $"Shader for {kind} ({precision}, aux={enableAux}) must define ACTIVE_FRACTAL.");

                    Assert.IsTrue(
                        source.Contains($"#define ENABLE_AUX {(shaderHasAux ? 1 : 0)}", StringComparison.Ordinal));

                    int mainIndex = source.IndexOf("void main()", StringComparison.Ordinal);
                    Assert.IsTrue(mainIndex >= 0, $"Shader for {kind} ({precision}) must contain void main().");
                    string mainBody = source[mainIndex..];

                    Assert.IsFalse(
                        Regex.IsMatch(mainBody, @"\breturn\b"),
                        $"Compute shader main() for {kind} ({precision}, aux={enableAux}) must not contain early return statements before barrier().");

                    Assert.IsTrue(source.Contains("memoryBarrierShared()", StringComparison.Ordinal));
                    Assert.IsTrue(source.Contains("barrier()", StringComparison.Ordinal));
                    Assert.IsTrue(source.Contains("local_size_x = 8", StringComparison.Ordinal));
                    Assert.IsTrue(source.Contains("local_size_y = 8", StringComparison.Ordinal));
                    Assert.IsTrue(source.Contains("uTileOffset", StringComparison.Ordinal));
                    Assert.IsTrue(source.Contains("uTileMax", StringComparison.Ordinal));
                    Assert.IsTrue(source.Contains("uTileWidth", StringComparison.Ordinal));
                    Assert.IsTrue(source.Contains("uPassStartIteration", StringComparison.Ordinal));
                    Assert.IsTrue(source.Contains("uPassEndIteration", StringComparison.Ordinal));
                    Assert.IsTrue(source.Contains("uPersistState", StringComparison.Ordinal));
                    Assert.IsTrue(source.Contains("OrbitStateBuffer", StringComparison.Ordinal));
                    Assert.IsTrue(source.Contains("ActiveCountBuffer", StringComparison.Ordinal));
                    Assert.IsTrue(source.Contains("log2(1.0 + smoothIter)", StringComparison.Ordinal));

                    if (shaderHasAux)
                    {
                        Assert.IsTrue(source.Contains("uAuxImage", StringComparison.Ordinal));
                        Assert.IsTrue(source.Contains("AuxOrbitStateBuffer", StringComparison.Ordinal));
                        Assert.IsTrue(source.Contains("uLog2PixelStep", StringComparison.Ordinal));
                        Assert.IsTrue(source.Contains("storeAuxEscaped(", StringComparison.Ordinal));
                        Assert.IsTrue(source.Contains("storeAuxInterior(", StringComparison.Ordinal));
                    }

                    if (perturbation)
                    {
                        Assert.IsTrue(source.Contains("ReferenceOrbitBuffer", StringComparison.Ordinal));
                        Assert.IsTrue(source.Contains("MinMaxBuffer", StringComparison.Ordinal));
                        Assert.IsTrue(source.Contains("uViewExponent", StringComparison.Ordinal));
                        Assert.IsTrue(source.Contains("smallerNorm(actual, glitchThreshold)", StringComparison.Ordinal));
                        Assert.IsTrue(source.Contains($"#define EXTENDED_RANGE {(extendedRange ? 1 : 0)}", StringComparison.Ordinal));
                    }
                    else if (precision == ComputePrecision.DF64)
                    {
                        Assert.IsTrue(source.Contains("precise", StringComparison.Ordinal));
                        Assert.IsTrue(source.Contains("fma(", StringComparison.Ordinal));
                        Assert.IsTrue(source.Contains("zx.x == oldX.x && zx.y == oldX.y && zy.x == oldY.x && zy.y == oldY.y", StringComparison.Ordinal));
                    }
                    else
                    {
                        Assert.IsTrue(source.Contains("zx == oldX && zy == oldY", StringComparison.Ordinal));
                    }
                }
            }
        }
    }

    [TestMethod]
    public void TerrainShaders_NormalizeHeightAndAvoidPerVertexMatrixInverse()
    {
        string vertex = Shaders.TerrainVertexShader;
        Assert.IsTrue(vertex.Contains("MinMaxBuffer", StringComparison.Ordinal));
        Assert.IsTrue(vertex.Contains("normalizeHeight(", StringComparison.Ordinal));
        Assert.IsTrue(vertex.Contains("(uvR.x - uvL.x) * 2.0", StringComparison.Ordinal));
        Assert.IsTrue(vertex.Contains("(uvU.y - uvD.y) * 2.0", StringComparison.Ordinal));
        Assert.IsFalse(vertex.Contains("uGridStep", StringComparison.Ordinal));
        Assert.IsFalse(vertex.Contains("inverse(uModel)", StringComparison.Ordinal));

        string fragment = Shaders.TerrainFragmentShader;
        Assert.IsTrue(fragment.Contains("vValue <= 0.0", StringComparison.Ordinal));
        Assert.IsTrue(fragment.Contains("computeHeightFieldAO(", StringComparison.Ordinal));
        Assert.IsTrue(fragment.Contains("uShadingMode >= 2", StringComparison.Ordinal));
        Assert.IsTrue(fragment.Contains("uLinearOutput", StringComparison.Ordinal));

        string topDownVs = Shaders.TopDownVertexShader;
        string topDownFs = Shaders.TopDownFragmentShader;
        Assert.IsTrue(topDownVs.TrimStart().StartsWith("#version 430 core", StringComparison.Ordinal));
        Assert.IsTrue(topDownVs.Contains("vec4(aBaseXZ.x, 0.0, aBaseXZ.y, 1.0)", StringComparison.Ordinal));
        Assert.IsTrue(topDownFs.TrimStart().StartsWith("#version 430 core", StringComparison.Ordinal));
        Assert.IsTrue(topDownFs.Contains("MinMaxBuffer", StringComparison.Ordinal));
        Assert.IsTrue(topDownFs.Contains("uLinearOutput", StringComparison.Ordinal));

        string downVs = Shaders.DownsampleVertexShader;
        string downFs = Shaders.DownsampleFragmentShader;
        Assert.IsTrue(downVs.TrimStart().StartsWith("#version 430 core", StringComparison.Ordinal));
        Assert.IsTrue(downVs.Contains("gl_VertexID", StringComparison.Ordinal));
        Assert.IsTrue(downFs.TrimStart().StartsWith("#version 430 core", StringComparison.Ordinal));
        Assert.IsTrue(downFs.Contains("texelFetch", StringComparison.Ordinal));
        Assert.IsTrue(downFs.Contains("1.0 / 2.2", StringComparison.Ordinal));

        Assert.IsTrue(fragment.Contains("uHeightShadows", StringComparison.Ordinal));
        Assert.IsTrue(fragment.Contains("uAntiSparkle", StringComparison.Ordinal));
        Assert.IsTrue(fragment.Contains("uToneMapping", StringComparison.Ordinal));
        Assert.IsTrue(topDownFs.Contains("uSuperSample", StringComparison.Ordinal));
        Assert.IsTrue(Shaders.SkyVertexShader.TrimStart().StartsWith("#version 430 core", StringComparison.Ordinal));
        Assert.IsTrue(Shaders.SkyFragmentShader.TrimStart().StartsWith("#version 430 core", StringComparison.Ordinal));
        Assert.IsTrue(Shaders.SkyFragmentShader.Contains("uInvViewProj", StringComparison.Ordinal));
        Assert.IsTrue(Shaders.AccumulateAddFragmentShader.TrimStart().StartsWith("#version 430 core", StringComparison.Ordinal));
        Assert.IsTrue(Shaders.AccumulateResolveFragmentShader.TrimStart().StartsWith("#version 430 core", StringComparison.Ordinal));
        Assert.IsTrue(Shaders.AccumulateResolveFragmentShader.Contains("uSampleCount", StringComparison.Ordinal));
    }
}
