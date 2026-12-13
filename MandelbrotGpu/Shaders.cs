namespace MandelbrotGpu;

/// <summary>
/// GLSL shader source code for the 3D Mandelbrot terrain visualization.
/// </summary>
public static class Shaders
{
    public const string TerrainVertexShader = @"
#version 430 core

layout(location = 0) in vec2 aBaseXZ;
layout(location = 1) in vec2 aUv;

layout(std430, binding = 1) readonly buffer MinMaxBuffer {
    uint bMinVal;
    uint bMaxVal;
};

uniform sampler2D uHeightField;
uniform mat4 uModel;
uniform mat4 uView;
uniform mat4 uProjection;
uniform float uHeightScale;
uniform vec2 uTexelSize;
uniform vec2 uGridStep;

out vec3 vNormal;
out vec3 vFragPos;
out float vValue;
out float vHeight;

float sampleRawHeight(vec2 uv)
{
    vec2 clampedUv = clamp(uv, uTexelSize * 0.5, vec2(1.0) - (uTexelSize * 0.5));
    return texture(uHeightField, clampedUv).r;
}

float normalizeHeight(float rawValue)
{
    if (rawValue <= 0.0 || bMinVal == 0xFFFFFFFFu || bMaxVal == 0u)
        return 0.0;

    float minVal = uintBitsToFloat(bMinVal);
    float maxVal = uintBitsToFloat(bMaxVal);
    float range = max(0.000001, maxVal - minVal);
    return clamp((rawValue - minVal) / range, 0.0, 1.0);
}

void main()
{
    float rawValue = sampleRawHeight(aUv);
    float height = normalizeHeight(rawValue) * uHeightScale;

    float leftH = normalizeHeight(sampleRawHeight(aUv - vec2(uTexelSize.x, 0.0))) * uHeightScale;
    float rightH = normalizeHeight(sampleRawHeight(aUv + vec2(uTexelSize.x, 0.0))) * uHeightScale;
    float downH = normalizeHeight(sampleRawHeight(aUv - vec2(0.0, uTexelSize.y))) * uHeightScale;
    float upH = normalizeHeight(sampleRawHeight(aUv + vec2(0.0, uTexelSize.y))) * uHeightScale;

    vec3 tangentX = vec3(uGridStep.x * 2.0, rightH - leftH, 0.0);
    vec3 tangentZ = vec3(0.0, upH - downH, uGridStep.y * 2.0);
    vec3 localNormal = normalize(cross(tangentZ, tangentX));

    vec4 worldPos = uModel * vec4(aBaseXZ.x, height, aBaseXZ.y, 1.0);
    gl_Position = uProjection * uView * worldPos;

    vFragPos = worldPos.xyz;
    vNormal = mat3(uModel) * localNormal;
    vValue = rawValue;
    vHeight = height;
}
";

    public const string TerrainFragmentShader = @"
#version 430 core

in vec3 vNormal;
in vec3 vFragPos;
in float vValue;
in float vHeight;

layout(std430, binding = 1) readonly buffer MinMaxBuffer {
    uint bMinVal;
    uint bMaxVal;
};

uniform sampler2D uPalette;
uniform vec3 uLightDir;
uniform vec3 uViewPos;
uniform float uPaletteCycles;
uniform int uShadingMode;

out vec4 FragColor;

vec3 samplePalette(float value)
{
    if (value <= 0.0)
        return vec3(0.0);

    float normalizedValue = clamp(value, 0.0, 1.0);
    float emphasizedValue = mix(normalizedValue, sqrt(normalizedValue), 0.68);
    float primaryBand = emphasizedValue * uPaletteCycles;
    float secondaryBand = (emphasizedValue * emphasizedValue * 0.75 + normalizedValue * 1.6) * (uPaletteCycles * 0.45);
    float paletteT = fract(mix(fract(primaryBand), fract(secondaryBand), 0.24));

    vec3 paletteColor = texture(uPalette, vec2(paletteT, 0.5)).rgb;
    float contour = smoothstep(0.12, 0.88, fract(primaryBand * 2.1 + secondaryBand));
    paletteColor *= 0.9 + contour * 0.16;

    return clamp(paletteColor, 0.0, 1.0);
}

void main()
{
    if (vValue <= 0.0 || bMinVal == 0xFFFFFFFFu || bMaxVal == 0u)
    {
        FragColor = vec4(0.0, 0.0, 0.0, 1.0);
        return;
    }

    float minVal = uintBitsToFloat(bMinVal);
    float maxVal = uintBitsToFloat(bMaxVal);

    float range = max(0.000001, maxVal - minVal);
    float normValue = max(0.0001, clamp((vValue - minVal) / range, 0.0, 1.0));

    vec3 baseColor = samplePalette(normValue);
    vec3 norm = normalize(vNormal);
    vec3 lightDir = normalize(uLightDir);
    vec3 viewDir = normalize(uViewPos - vFragPos);

    vec3 ambient = 0.18 * baseColor;
    float diff = max(dot(norm, lightDir), 0.0);
    vec3 diffuse = diff * baseColor * 0.85;

    vec3 result = ambient + diffuse;

    if (uShadingMode == 1)
    {
        vec3 halfDir = normalize(lightDir + viewDir);
        float spec = pow(max(dot(norm, halfDir), 0.0), 64.0);
        vec3 specular = 0.4 * spec * vec3(1.0, 0.95, 0.9);

        float rim = 1.0 - max(dot(viewDir, norm), 0.0);
        rim = pow(rim, 3.0) * 0.15;
        vec3 rimColor = rim * baseColor * 1.5;

        float fogFactor = exp(-vHeight * 0.5);
        vec3 fogColor = vec3(0.02, 0.02, 0.05);

        result += specular + rimColor;
        result = mix(result, fogColor, fogFactor * 0.1);
    }

    result = result / (result + vec3(1.0));
    result = pow(result, vec3(1.0 / 2.2));

    FragColor = vec4(result, 1.0);
}
";

    /// <summary>
    /// Simple shader for the grid/axes overlay.
    /// </summary>
    public const string GridVertexShader = @"
#version 330 core

layout(location = 0) in vec3 aPosition;
layout(location = 1) in vec3 aColor;

uniform mat4 uViewProjection;

out vec3 vColor;

void main()
{
    gl_Position = uViewProjection * vec4(aPosition, 1.0);
    vColor = aColor;
}
";

    public const string GridFragmentShader = @"
#version 330 core

in vec3 vColor;
out vec4 FragColor;

void main()
{
    FragColor = vec4(vColor, 0.4);
}
";

    public static string BuildComputeShaderSource(FractalKind fractalKind, bool useF64)
    {
        string template = useF64 ? ComputeShaderTemplateF64 : ComputeShaderTemplateF32;
        return $"#version 430 core\n#define ACTIVE_FRACTAL {(int)fractalKind}\n{template}";
    }

    private const string ComputeShaderTemplateF32 = @"
layout(local_size_x = 8, local_size_y = 8) in;
layout(binding = 0, r32f) writeonly uniform image2D uOutputImage;

layout(std430, binding = 1) buffer MinMaxBuffer {
    uint bMinVal;
    uint bMaxVal;
};

uniform int uWidth;
uniform int uHeight;
uniform ivec2 uTileOffset;
uniform ivec2 uTileMax;
uniform float uXMin;
uniform float uYMin;
uniform float uXMax;
uniform float uYMax;
uniform int uMaxIterations;
uniform vec2 uJuliaC;

shared uint localMin;
shared uint localMax;

#define FRACTAL_MANDELBROT 0
#define FRACTAL_JULIA 1
#define FRACTAL_BURNING_SHIP 2
#define FRACTAL_TRICORN 3
#define FRACTAL_CELTIC 4

#if ACTIVE_FRACTAL == FRACTAL_BURNING_SHIP
#define STEP_FORMULA zy = 2.0 * abs(zx * zy) + cy; zx = zx2 - zy2 + cx
#elif ACTIVE_FRACTAL == FRACTAL_TRICORN
#define STEP_FORMULA zy = -2.0 * zx * zy + cy; zx = zx2 - zy2 + cx
#elif ACTIVE_FRACTAL == FRACTAL_CELTIC
#define STEP_FORMULA zy = 2.0 * zx * zy + cy; zx = abs(zx2 - zy2) + cx
#else
#define STEP_FORMULA zy = 2.0 * zx * zy + cy; zx = zx2 - zy2 + cx
#endif

#define STEP_ORBIT STEP_FORMULA; zx2 = zx * zx; zy2 = zy * zy; iteration++

void main()
{
    // Initialize shared variables for the local workgroup
    if (gl_LocalInvocationIndex == 0u)
    {
        localMin = 0xFFFFFFFFu;
        localMax = 0u;
    }
    memoryBarrierShared();
    barrier();

    ivec2 pixelCoords = uTileOffset + ivec2(gl_GlobalInvocationID.xy);
    bool inBounds = pixelCoords.x < uTileMax.x && pixelCoords.y < uTileMax.y;

    if (inBounds)
    {
        float px = float(pixelCoords.x) / float(max(uWidth - 1, 1));
        float py = float(pixelCoords.y) / float(max(uHeight - 1, 1));

        float x0 = uXMin + (uXMax - uXMin) * px;
        float y0 = uYMin + (uYMax - uYMin) * py;

#if ACTIVE_FRACTAL == FRACTAL_JULIA
        float cx = uJuliaC.x;
        float cy = uJuliaC.y;
        float zx = x0;
        float zy = y0;
#else
        float cx = x0;
        float cy = y0;
        float zx = 0.0;
        float zy = 0.0;
#endif
        float zx2 = zx * zx;
        float zy2 = zy * zy;

        bool insideSet = false;

#if ACTIVE_FRACTAL == FRACTAL_MANDELBROT
        // Mandelbrot can reject its main cardioid and period-2 bulb before iterating.
        float q = (x0 - 0.25) * (x0 - 0.25) + y0 * y0;
        if (q * (q + (x0 - 0.25)) <= 0.25 * y0 * y0)
            insideSet = true;

        float bx = x0 + 1.0;
        if (!insideSet && (bx * bx + y0 * y0 <= 0.0625))
            insideSet = true;
#endif

        int iteration = 0;
        if (!insideSet)
        {
            float oldX = zx;
            float oldY = zy;
            int power = 1;
            int lam = 0;

            int unrolledLimit = uMaxIterations - 4;
            while (iteration < unrolledLimit)
            {
                if (zx2 + zy2 > 4.0) break;
                STEP_ORBIT;

                if (zx2 + zy2 > 4.0) break;
                STEP_ORBIT;

                if (zx2 + zy2 > 4.0) break;
                STEP_ORBIT;

                if (zx2 + zy2 > 4.0) break;
                STEP_ORBIT;

                float dx = zx - oldX;
                float dy = zy - oldY;
                if (dx * dx + dy * dy < 1e-14)
                {
                    iteration = uMaxIterations;
                    break;
                }

                lam++;
                if (lam == power)
                {
                    oldX = zx;
                    oldY = zy;
                    if (power < 0x40000000)
                        power <<= 1;
                    lam = 0;
                }
            }

            while (zx2 + zy2 <= 4.0 && iteration < uMaxIterations)
            {
                STEP_ORBIT;
            }
        }

        if (!insideSet && iteration < uMaxIterations)
        {
            float zn = zx2 + zy2;
            float nu = 0.0;
            if (!isnan(zn) && !isinf(zn) && zn > 4.0)
            {
                float log2zn = max(log2(zn) * 0.5, 1.000001);
                nu = log2(log2zn);
            }
            float smoothIter = max(float(iteration) + 1.0 - nu, 1e-4);
            float value = log2(1.0 + smoothIter);
            imageStore(uOutputImage, pixelCoords, vec4(value, 0.0, 0.0, 0.0));

            uint uVal = floatBitsToUint(value);
            atomicMin(localMin, uVal);
            atomicMax(localMax, uVal);
        }
        else
        {
            imageStore(uOutputImage, pixelCoords, vec4(0.0));
        }
    }

    // Wait for all threads in the workgroup to finish tracking
    memoryBarrierShared();
    barrier();

    // Commit the local extrema to the global SSBO
    if (gl_LocalInvocationIndex == 0u)
    {
        if (localMin != 0xFFFFFFFFu)
            atomicMin(bMinVal, localMin);
        if (localMax != 0u)
            atomicMax(bMaxVal, localMax);
    }
}
";

    private const string ComputeShaderTemplateF64 = @"
layout(local_size_x = 8, local_size_y = 8) in;
layout(binding = 0, r32f) writeonly uniform image2D uOutputImage;

layout(std430, binding = 1) buffer MinMaxBuffer {
    uint bMinVal;
    uint bMaxVal;
};

uniform int uWidth;
uniform int uHeight;
uniform ivec2 uTileOffset;
uniform ivec2 uTileMax;
uniform double uXMin;
uniform double uYMin;
uniform double uXMax;
uniform double uYMax;
uniform int uMaxIterations;
uniform dvec2 uJuliaC;

shared uint localMin;
shared uint localMax;

#define FRACTAL_MANDELBROT 0
#define FRACTAL_JULIA 1
#define FRACTAL_BURNING_SHIP 2
#define FRACTAL_TRICORN 3
#define FRACTAL_CELTIC 4

#if ACTIVE_FRACTAL == FRACTAL_BURNING_SHIP
#define STEP_FORMULA zy = 2.0 * abs(zx * zy) + cy; zx = zx2 - zy2 + cx
#elif ACTIVE_FRACTAL == FRACTAL_TRICORN
#define STEP_FORMULA zy = -2.0 * zx * zy + cy; zx = zx2 - zy2 + cx
#elif ACTIVE_FRACTAL == FRACTAL_CELTIC
#define STEP_FORMULA zy = 2.0 * zx * zy + cy; zx = abs(zx2 - zy2) + cx
#else
#define STEP_FORMULA zy = 2.0 * zx * zy + cy; zx = zx2 - zy2 + cx
#endif

#define STEP_ORBIT STEP_FORMULA; zx2 = zx * zx; zy2 = zy * zy; iteration++

void main()
{
    // Initialize shared variables for the local workgroup
    if (gl_LocalInvocationIndex == 0u)
    {
        localMin = 0xFFFFFFFFu;
        localMax = 0u;
    }
    memoryBarrierShared();
    barrier();

    ivec2 pixelCoords = uTileOffset + ivec2(gl_GlobalInvocationID.xy);
    bool inBounds = pixelCoords.x < uTileMax.x && pixelCoords.y < uTileMax.y;

    if (inBounds)
    {
        double px = double(pixelCoords.x) / double(max(uWidth - 1, 1));
        double py = double(pixelCoords.y) / double(max(uHeight - 1, 1));

        double x0 = uXMin + (uXMax - uXMin) * px;
        double y0 = uYMin + (uYMax - uYMin) * py;

#if ACTIVE_FRACTAL == FRACTAL_JULIA
        double cx = uJuliaC.x;
        double cy = uJuliaC.y;
        double zx = x0;
        double zy = y0;
#else
        double cx = x0;
        double cy = y0;
        double zx = 0.0;
        double zy = 0.0;
#endif
        double zx2 = zx * zx;
        double zy2 = zy * zy;

        bool insideSet = false;

#if ACTIVE_FRACTAL == FRACTAL_MANDELBROT
        double q = (x0 - 0.25) * (x0 - 0.25) + y0 * y0;
        if (q * (q + (x0 - 0.25)) <= 0.25 * y0 * y0)
            insideSet = true;

        double bx = x0 + 1.0;
        if (!insideSet && (bx * bx + y0 * y0 <= 0.0625))
            insideSet = true;
#endif

        int iteration = 0;
        if (!insideSet)
        {
            double oldX = zx;
            double oldY = zy;
            int power = 1;
            int lam = 0;

            int unrolledLimit = uMaxIterations - 4;
            while (iteration < unrolledLimit)
            {
                if (zx2 + zy2 > 4.0) break;
                STEP_ORBIT;

                if (zx2 + zy2 > 4.0) break;
                STEP_ORBIT;

                if (zx2 + zy2 > 4.0) break;
                STEP_ORBIT;

                if (zx2 + zy2 > 4.0) break;
                STEP_ORBIT;

                double dx = zx - oldX;
                double dy = zy - oldY;
                if (dx * dx + dy * dy < 1e-26)
                {
                    iteration = uMaxIterations;
                    break;
                }

                lam++;
                if (lam == power)
                {
                    oldX = zx;
                    oldY = zy;
                    if (power < 0x40000000)
                        power <<= 1;
                    lam = 0;
                }
            }

            while (zx2 + zy2 <= 4.0 && iteration < uMaxIterations)
            {
                STEP_ORBIT;
            }
        }

        if (!insideSet && iteration < uMaxIterations)
        {
            double zn = zx2 + zy2;
            double nu = 0.0;
            if (!isnan(zn) && !isinf(zn) && zn > 4.0 && zn < 1e30)
            {
                // fallback to float for log operations as double logic isn't strictly necessary for shading calculation
                float log2zn = max(log2(float(zn)) * 0.5, 1.000001);
                nu = double(log2(log2zn));
            }
            float smoothIter = max(float(double(iteration) + 1.0 - nu), 1e-4);
            float value = log2(1.0 + smoothIter);
            imageStore(uOutputImage, pixelCoords, vec4(value, 0.0, 0.0, 0.0));

            uint uVal = floatBitsToUint(value);
            atomicMin(localMin, uVal);
            atomicMax(localMax, uVal);
        }
        else
        {
            imageStore(uOutputImage, pixelCoords, vec4(0.0));
        }
    }

    // Wait for all threads in the workgroup to finish tracking
    memoryBarrierShared();
    barrier();

    // Commit the local extrema to the global SSBO
    if (gl_LocalInvocationIndex == 0u)
    {
        if (localMin != 0xFFFFFFFFu)
            atomicMin(bMinVal, localMin);
        if (localMax != 0u)
            atomicMax(bMaxVal, localMax);
    }
}
";
}
