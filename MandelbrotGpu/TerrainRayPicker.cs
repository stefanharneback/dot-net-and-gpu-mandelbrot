using System.Numerics;

namespace MandelbrotGpu;

/// <summary>
/// Converts viewport coordinates and optional depth buffer samples into complex-plane fractal coordinates.
/// Positions are in the terrain's model space, where X and Z run from -1 to 1 across the frame. Include
/// <see cref="HeightFieldRenderer.WorldFromModel"/> in the matrix to unproject into that space.
/// </summary>
public static class TerrainRayPicker
{
    internal static bool TryMapWorldXZToFractal(Vector3 worldPos, int width, int height, DeepView view, out DeepView point)
    {
        point = view;
        if (!TryMapWorldXZToFractal(worldPos, width, height, 0, 0, 1, out double offsetX, out double offsetY))
            return false;

        point = view.Pan(offsetX, offsetY);
        return true;
    }

    public static bool TryUnprojectNdc(
        float ndcX,
        float ndcY,
        float ndcZ,
        Matrix4x4 viewProjection,
        out Vector3 worldPos)
    {
        if (!Matrix4x4.Invert(viewProjection, out Matrix4x4 inverseViewProjection))
        {
            worldPos = default;
            return false;
        }

        Vector4 transformed = Vector4.Transform(new Vector4(ndcX, ndcY, ndcZ, 1f), inverseViewProjection);
        if (!float.IsFinite(transformed.W) || MathF.Abs(transformed.W) < 1e-6f)
        {
            worldPos = default;
            return false;
        }

        float invW = 1f / transformed.W;
        worldPos = new Vector3(transformed.X * invW, transformed.Y * invW, transformed.Z * invW);
        return float.IsFinite(worldPos.X) && float.IsFinite(worldPos.Y) && float.IsFinite(worldPos.Z);
    }

    public static bool TryIntersectBasePlane(
        float mouseX,
        float mouseY,
        float viewportW,
        float viewportH,
        Matrix4x4 viewProjection,
        out Vector3 hitPos)
    {
        if (viewportW <= 0f || viewportH <= 0f)
        {
            hitPos = default;
            return false;
        }

        float ndcX = (2f * mouseX / viewportW) - 1f;
        float ndcY = 1f - (2f * mouseY / viewportH);

        if (!TryUnprojectNdc(ndcX, ndcY, 0f, viewProjection, out Vector3 p0) ||
            !TryUnprojectNdc(ndcX, ndcY, 1f, viewProjection, out Vector3 p1))
        {
            hitPos = default;
            return false;
        }

        Vector3 direction = p1 - p0;
        if (MathF.Abs(direction.Y) < 1e-6f)
        {
            hitPos = default;
            return false;
        }

        float t = -p0.Y / direction.Y;
        hitPos = p0 + direction * t;
        return float.IsFinite(hitPos.X) &&
               float.IsFinite(hitPos.Z) &&
               MathF.Abs(hitPos.X) <= 1.0005f &&
               MathF.Abs(hitPos.Z) <= 1.0005f;
    }

    public static bool TryMapWorldXZToFractal(
        Vector3 worldPos,
        int width,
        int height,
        double centerX,
        double centerY,
        double zoom,
        out double fractalX,
        out double fractalY)
    {
        double u = (worldPos.X + 1.0) * 0.5;
        double v = (worldPos.Z + 1.0) * 0.5;

        if (!double.IsFinite(u) ||
            !double.IsFinite(v) ||
            !double.IsFinite(zoom) ||
            zoom <= 0.0 ||
            u < -0.0005 || u > 1.0005 ||
            v < -0.0005 || v > 1.0005)
        {
            fractalX = centerX;
            fractalY = centerY;
            return false;
        }

        u = Math.Clamp(u, 0.0, 1.0);
        v = Math.Clamp(v, 0.0, 1.0);

        double aspectRatio = (double)Math.Max(width, 1) / Math.Max(height, 1);
        double rangeY = 2.0 / zoom;
        double rangeX = rangeY * aspectRatio;

        fractalX = (centerX - rangeX) + (2.0 * rangeX) * u;
        fractalY = (centerY - rangeY) + (2.0 * rangeY) * v;
        return double.IsFinite(fractalX) && double.IsFinite(fractalY);
    }
}
