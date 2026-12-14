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
            foreach (bool useF64 in new[] { false, true })
            {
                string source = Shaders.BuildComputeShaderSource(kind, useF64);

                Assert.IsTrue(
                    source.StartsWith("#version 430 core", StringComparison.Ordinal),
                    $"Shader for {kind} (useF64={useF64}) must start with #version 430 core.");

                Assert.IsTrue(
                    source.Contains($"#define ACTIVE_FRACTAL {(int)kind}", StringComparison.Ordinal),
                    $"Shader for {kind} (useF64={useF64}) must define ACTIVE_FRACTAL.");

                int mainIndex = source.IndexOf("void main()", StringComparison.Ordinal);
                Assert.IsTrue(mainIndex >= 0, $"Shader for {kind} (useF64={useF64}) must contain void main().");
                string mainBody = source[mainIndex..];

                Assert.IsFalse(
                    Regex.IsMatch(mainBody, @"\breturn\b"),
                    $"Compute shader main() for {kind} (useF64={useF64}) must not contain early return statements before barrier().");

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
                Assert.IsTrue(source.Contains("zx == oldX && zy == oldY", StringComparison.Ordinal));
            }
        }
    }

    [TestMethod]
    public void TerrainShaders_NormalizeHeightAndAvoidPerVertexMatrixInverse()
    {
        string vertex = Shaders.TerrainVertexShader;
        Assert.IsTrue(vertex.Contains("MinMaxBuffer", StringComparison.Ordinal));
        Assert.IsTrue(vertex.Contains("normalizeHeight(", StringComparison.Ordinal));
        Assert.IsFalse(vertex.Contains("inverse(uModel)", StringComparison.Ordinal));

        string fragment = Shaders.TerrainFragmentShader;
        Assert.IsTrue(fragment.Contains("vValue <= 0.0", StringComparison.Ordinal));
    }
}
