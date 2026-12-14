namespace MandelbrotGpu.Tests;

internal readonly record struct CpuFractalResult(
    float[] Heights,
    uint MinBits,
    uint MaxBits,
    bool HasEscaped);

internal static class CpuFractalReference
{
    public static CpuFractalResult Compute(
        FractalKind kind,
        int width,
        int height,
        double centerX,
        double centerY,
        double zoom,
        int maxIterations,
        bool useF64,
        double juliaX = -0.8,
        double juliaY = 0.156)
    {
        float[] heights = new float[width * height];
        double aspectRatio = (double)width / Math.Max(height, 1);
        double rangeY = 2.0 / zoom;
        double rangeX = rangeY * aspectRatio;

        double xMin = centerX - rangeX;
        double xMax = centerX + rangeX;
        double yMin = centerY - rangeY;
        double yMax = centerY + rangeY;

        float minHeight = float.MaxValue;
        float maxHeight = 0f;
        bool hasEscaped = false;

        for (int pyIdx = 0; pyIdx < height; pyIdx++)
        {
            for (int pxIdx = 0; pxIdx < width; pxIdx++)
            {
                float value = useF64
                    ? EvaluatePixelF64(kind, pxIdx, pyIdx, width, height, xMin, xMax, yMin, yMax, maxIterations, juliaX, juliaY)
                    : EvaluatePixelF32(kind, pxIdx, pyIdx, width, height, (float)xMin, (float)xMax, (float)yMin, (float)yMax, maxIterations, (float)juliaX, (float)juliaY);

                heights[pyIdx * width + pxIdx] = value;
                if (value > 0f)
                {
                    hasEscaped = true;
                    if (value < minHeight) minHeight = value;
                    if (value > maxHeight) maxHeight = value;
                }
            }
        }

        uint minBits = hasEscaped ? BitConverter.SingleToUInt32Bits(minHeight) : 0xFFFFFFFFu;
        uint maxBits = hasEscaped ? BitConverter.SingleToUInt32Bits(maxHeight) : 0u;
        return new CpuFractalResult(heights, minBits, maxBits, hasEscaped);
    }

    private static float EvaluatePixelF32(
        FractalKind kind,
        int pxIdx,
        int pyIdx,
        int width,
        int height,
        float xMin,
        float xMax,
        float yMin,
        float yMax,
        int maxIterations,
        float juliaX,
        float juliaY)
    {
        float px = pxIdx / (float)Math.Max(width - 1, 1);
        float py = pyIdx / (float)Math.Max(height - 1, 1);
        float x0 = xMin + (xMax - xMin) * px;
        float y0 = yMin + (yMax - yMin) * py;

        float cx = kind == FractalKind.Julia ? juliaX : x0;
        float cy = kind == FractalKind.Julia ? juliaY : y0;
        float zx = kind == FractalKind.Julia ? x0 : 0f;
        float zy = kind == FractalKind.Julia ? y0 : 0f;

        float zx2 = zx * zx;
        float zy2 = zy * zy;
        int iteration = 0;

        while (zx2 + zy2 <= 4.0f && iteration < maxIterations)
        {
            switch (kind)
            {
                case FractalKind.BurningShip:
                    zy = 2.0f * MathF.Abs(zx * zy) + cy;
                    zx = zx2 - zy2 + cx;
                    break;
                case FractalKind.Tricorn:
                    zy = -2.0f * zx * zy + cy;
                    zx = zx2 - zy2 + cx;
                    break;
                case FractalKind.Celtic:
                    zy = 2.0f * zx * zy + cy;
                    zx = MathF.Abs(zx2 - zy2) + cx;
                    break;
                default:
                    zy = 2.0f * zx * zy + cy;
                    zx = zx2 - zy2 + cx;
                    break;
            }

            zx2 = zx * zx;
            zy2 = zy * zy;
            iteration++;
        }

        if (iteration >= maxIterations)
            return 0f;

        float zn = zx2 + zy2;
        float nu = 0f;
        if (float.IsFinite(zn) && zn > 4.0f)
        {
            float log2zn = MathF.Max(MathF.Log2(zn) * 0.5f, 1.000001f);
            nu = MathF.Log2(log2zn);
        }

        float smoothIter = MathF.Max(iteration + 1.0f - nu, 1e-4f);
        return MathF.Log2(1.0f + smoothIter);
    }

    private static float EvaluatePixelF64(
        FractalKind kind,
        int pxIdx,
        int pyIdx,
        int width,
        int height,
        double xMin,
        double xMax,
        double yMin,
        double yMax,
        int maxIterations,
        double juliaX,
        double juliaY)
    {
        double px = pxIdx / (double)Math.Max(width - 1, 1);
        double py = pyIdx / (double)Math.Max(height - 1, 1);
        double x0 = xMin + (xMax - xMin) * px;
        double y0 = yMin + (yMax - yMin) * py;

        double cx = kind == FractalKind.Julia ? juliaX : x0;
        double cy = kind == FractalKind.Julia ? juliaY : y0;
        double zx = kind == FractalKind.Julia ? x0 : 0.0;
        double zy = kind == FractalKind.Julia ? y0 : 0.0;

        double zx2 = zx * zx;
        double zy2 = zy * zy;
        int iteration = 0;

        while (zx2 + zy2 <= 4.0 && iteration < maxIterations)
        {
            switch (kind)
            {
                case FractalKind.BurningShip:
                    zy = 2.0 * Math.Abs(zx * zy) + cy;
                    zx = zx2 - zy2 + cx;
                    break;
                case FractalKind.Tricorn:
                    zy = -2.0 * zx * zy + cy;
                    zx = zx2 - zy2 + cx;
                    break;
                case FractalKind.Celtic:
                    zy = 2.0 * zx * zy + cy;
                    zx = Math.Abs(zx2 - zy2) + cx;
                    break;
                default:
                    zy = 2.0 * zx * zy + cy;
                    zx = zx2 - zy2 + cx;
                    break;
            }

            zx2 = zx * zx;
            zy2 = zy * zy;
            iteration++;
        }

        if (iteration >= maxIterations)
            return 0f;

        double zn = zx2 + zy2;
        double nu = 0.0;
        if (double.IsFinite(zn) && zn > 4.0 && zn < 1e30)
        {
            float log2zn = MathF.Max(MathF.Log2((float)zn) * 0.5f, 1.000001f);
            nu = MathF.Log2(log2zn);
        }

        float smoothIter = MathF.Max((float)(iteration + 1.0 - nu), 1e-4f);
        return MathF.Log2(1.0f + smoothIter);
    }
}
