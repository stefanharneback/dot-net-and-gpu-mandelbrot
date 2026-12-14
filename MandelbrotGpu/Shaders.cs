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

out vec3 vNormal;
out vec3 vFragPos;
out float vValue;
out float vHeight;
out vec2 vUv;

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
    vec2 halfTexel = uTexelSize * 0.5;
    vec2 clampedCenterUv = clamp(aUv, halfTexel, vec2(1.0) - halfTexel);
    float rawValue = texture(uHeightField, clampedCenterUv).r;
    float height = normalizeHeight(rawValue) * uHeightScale;

    vec2 uvL = clamp(aUv - vec2(uTexelSize.x, 0.0), halfTexel, vec2(1.0) - halfTexel);
    vec2 uvR = clamp(aUv + vec2(uTexelSize.x, 0.0), halfTexel, vec2(1.0) - halfTexel);
    vec2 uvD = clamp(aUv - vec2(0.0, uTexelSize.y), halfTexel, vec2(1.0) - halfTexel);
    vec2 uvU = clamp(aUv + vec2(0.0, uTexelSize.y), halfTexel, vec2(1.0) - halfTexel);

    float leftH = normalizeHeight(texture(uHeightField, uvL).r) * uHeightScale;
    float rightH = normalizeHeight(texture(uHeightField, uvR).r) * uHeightScale;
    float downH = normalizeHeight(texture(uHeightField, uvD).r) * uHeightScale;
    float upH = normalizeHeight(texture(uHeightField, uvU).r) * uHeightScale;

    float dxWorld = max((uvR.x - uvL.x) * 2.0, 0.00001);
    float dzWorld = max((uvU.y - uvD.y) * 2.0, 0.00001);
    vec3 tangentX = vec3(dxWorld, rightH - leftH, 0.0);
    vec3 tangentZ = vec3(0.0, upH - downH, dzWorld);
    vec3 localNormal = normalize(cross(tangentZ, tangentX));

    vec4 worldPos = uModel * vec4(aBaseXZ.x, height, aBaseXZ.y, 1.0);
    gl_Position = uProjection * uView * worldPos;

    vFragPos = worldPos.xyz;
    vNormal = mat3(uModel) * localNormal;
    vValue = rawValue;
    vHeight = height;
    vUv = aUv;
}
";

    public const string TerrainFragmentShader = @"
#version 430 core

in vec3 vNormal;
in vec3 vFragPos;
in float vValue;
in float vHeight;
in vec2 vUv;

layout(std430, binding = 1) readonly buffer MinMaxBuffer {
    uint bMinVal;
    uint bMaxVal;
};

uniform sampler2D uHeightField;
uniform sampler2D uPalette;
uniform vec2 uTexelSize;
uniform float uHeightScale;
uniform vec3 uLightDir;
uniform vec3 uViewPos;
uniform float uPaletteCycles;
uniform int uShadingMode;
uniform int uLinearOutput;

out vec4 FragColor;

float sampleFragRawHeight(vec2 uv)
{
    vec2 halfTexel = uTexelSize * 0.5;
    vec2 clampedUv = clamp(uv, halfTexel, vec2(1.0) - halfTexel);
    return texture(uHeightField, clampedUv).r;
}

float normalizeFragHeight(float rawValue)
{
    if (rawValue <= 0.0 || bMinVal == 0xFFFFFFFFu || bMaxVal == 0u)
        return 0.0;

    float minVal = uintBitsToFloat(bMinVal);
    float maxVal = uintBitsToFloat(bMaxVal);
    float range = max(0.000001, maxVal - minVal);
    return clamp((rawValue - minVal) / range, 0.0, 1.0);
}

float computeHeightFieldAO(vec2 uv, float centerHeight)
{
    vec2 r1 = max(uTexelSize * 1.5, vec2(0.004));
    vec2 r2 = max(uTexelSize * 3.5, vec2(0.012));
    const vec2 dirs[8] = vec2[8](
        vec2(1.0, 0.0),
        vec2(0.70710678, 0.70710678),
        vec2(0.0, 1.0),
        vec2(-0.70710678, 0.70710678),
        vec2(-1.0, 0.0),
        vec2(-0.70710678, -0.70710678),
        vec2(0.0, -1.0),
        vec2(0.70710678, -0.70710678)
    );

    float occSum = 0.0;
    for (int i = 0; i < 8; i++)
    {
        vec2 off1 = dirs[i] * r1;
        vec2 off2 = dirs[i] * r2;
        float h1 = normalizeFragHeight(sampleFragRawHeight(uv + off1)) * uHeightScale;
        float h2 = normalizeFragHeight(sampleFragRawHeight(uv + off2)) * uHeightScale;
        float dh1 = max(h1 - centerHeight, 0.0);
        float dh2 = max(h2 - centerHeight, 0.0);
        float dWorld1 = max(length(off1 * 2.0), 0.0001);
        float dWorld2 = max(length(off2 * 2.0), 0.0001);

        float s1 = clamp(dh1 / sqrt(dh1 * dh1 + dWorld1 * dWorld1 + 1e-6), 0.0, 1.0);
        float s2 = clamp(dh2 / sqrt(dh2 * dh2 + dWorld2 * dWorld2 + 1e-6), 0.0, 1.0) * 0.75;
        occSum += max(s1, s2);
    }

    float occlusion = occSum * 0.125;
    return clamp(1.0 - occlusion * 0.58, 0.42, 1.0);
}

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

    float ao = 1.0;
    if (uShadingMode >= 2 && uHeightScale > 0.0001)
        ao = computeHeightFieldAO(vUv, vHeight);

    vec3 ambient = 0.18 * ao * baseColor;
    float diff = max(dot(norm, lightDir), 0.0);
    vec3 diffuse = diff * baseColor * 0.85 * mix(1.0, ao, 0.50);

    vec3 result = ambient + diffuse;

    if (uShadingMode >= 1)
    {
        vec3 halfDir = normalize(lightDir + viewDir);
        float spec = pow(max(dot(norm, halfDir), 0.0), 64.0);
        vec3 specular = 0.4 * spec * vec3(1.0, 0.95, 0.9) * ao;

        float rim = 1.0 - max(dot(viewDir, norm), 0.0);
        rim = pow(rim, 3.0) * 0.15;
        vec3 rimColor = rim * baseColor * 1.5;

        float fogFactor = exp(-vHeight * 0.5);
        vec3 fogColor = vec3(0.02, 0.02, 0.05);

        result += specular + rimColor;
        result = mix(result, fogColor, fogFactor * 0.1);
    }

    result = result / (result + vec3(1.0));
    if (uLinearOutput == 0)
        result = pow(result, vec3(1.0 / 2.2));

    FragColor = vec4(result, 1.0);
}
";

    public const string TopDownVertexShader = @"
#version 430 core

layout(location = 0) in vec2 aBaseXZ;
layout(location = 1) in vec2 aUv;

uniform mat4 uModel;
uniform mat4 uView;
uniform mat4 uProjection;

out vec2 vUv;

void main()
{
    gl_Position = uProjection * uView * uModel * vec4(aBaseXZ.x, 0.0, aBaseXZ.y, 1.0);
    vUv = aUv;
}
";

    public const string TopDownFragmentShader = @"
#version 430 core

in vec2 vUv;

layout(std430, binding = 1) readonly buffer MinMaxBuffer {
    uint bMinVal;
    uint bMaxVal;
};

uniform sampler2D uHeightField;
uniform sampler2D uPalette;
uniform vec2 uTexelSize;
uniform float uPaletteCycles;
uniform int uLinearOutput;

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
    vec2 clampedUv = clamp(vUv, uTexelSize * 0.5, vec2(1.0) - (uTexelSize * 0.5));
    float rawValue = texture(uHeightField, clampedUv).r;

    if (rawValue <= 0.0 || bMinVal == 0xFFFFFFFFu || bMaxVal == 0u)
    {
        FragColor = vec4(0.0, 0.0, 0.0, 1.0);
        return;
    }

    float minVal = uintBitsToFloat(bMinVal);
    float maxVal = uintBitsToFloat(bMaxVal);

    float range = max(0.000001, maxVal - minVal);
    float normValue = max(0.0001, clamp((rawValue - minVal) / range, 0.0, 1.0));

    vec3 baseColor = samplePalette(normValue);
    vec3 result = baseColor * 1.03;
    result = result / (result + vec3(1.0));
    if (uLinearOutput == 0)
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
uniform int uLinearOutput;
out vec4 FragColor;

void main()
{
    vec3 col = uLinearOutput != 0 ? pow(max(vColor, vec3(0.0)), vec3(2.2)) : vColor;
    FragColor = vec4(col, 0.4);
}
";

    public const string DownsampleVertexShader = @"
#version 430 core

out vec2 vUv;

void main()
{
    float x = float((gl_VertexID & 1) << 2) - 1.0;
    float y = float((gl_VertexID & 2) << 1) - 1.0;
    vUv = vec2(x, y) * 0.5 + 0.5;
    gl_Position = vec4(x, y, 0.0, 1.0);
}
";

    public const string DownsampleFragmentShader = @"
#version 430 core

in vec2 vUv;

uniform sampler2D uSourceColor;
uniform ivec2 uSrcSize;
uniform ivec2 uDstSize;
uniform ivec2 uScale;
uniform int uExactBox;

out vec4 FragColor;

void main()
{
    vec3 linearAvg = vec3(0.0);

    if (uExactBox != 0 && uScale.x > 0 && uScale.y > 0)
    {
        ivec2 dstCoord = ivec2(gl_FragCoord.xy);
        ivec2 maxSrc = max(uSrcSize - ivec2(1), ivec2(0));
        vec3 sum = vec3(0.0);
        for (int sy = 0; sy < uScale.y; sy++)
        {
            for (int sx = 0; sx < uScale.x; sx++)
            {
                ivec2 sampleCoord = clamp(dstCoord * uScale + ivec2(sx, sy), ivec2(0), maxSrc);
                sum += texelFetch(uSourceColor, sampleCoord, 0).rgb;
            }
        }
        linearAvg = sum / float(uScale.x * uScale.y);
    }
    else
    {
        vec2 invSrc = 1.0 / max(vec2(uSrcSize), vec2(1.0));
        vec2 baseUv = gl_FragCoord.xy / max(vec2(uDstSize), vec2(1.0));
        vec2 halfStep = invSrc * 0.5;
        vec2 minUv = halfStep;
        vec2 maxUv = vec2(1.0) - halfStep;

        vec3 c0 = texture(uSourceColor, clamp(baseUv + vec2(-halfStep.x, -halfStep.y), minUv, maxUv)).rgb;
        vec3 c1 = texture(uSourceColor, clamp(baseUv + vec2( halfStep.x, -halfStep.y), minUv, maxUv)).rgb;
        vec3 c2 = texture(uSourceColor, clamp(baseUv + vec2(-halfStep.x,  halfStep.y), minUv, maxUv)).rgb;
        vec3 c3 = texture(uSourceColor, clamp(baseUv + vec2( halfStep.x,  halfStep.y), minUv, maxUv)).rgb;
        linearAvg = 0.25 * (c0 + c1 + c2 + c3);
    }

    vec3 encoded = pow(max(linearAvg, vec3(0.0)), vec3(1.0 / 2.2));
    FragColor = vec4(encoded, 1.0);
}
";

    public static string BuildComputeShaderSource(FractalKind fractalKind, bool useF64) =>
        BuildComputeShaderSource(fractalKind, useF64 ? ComputePrecision.FP64 : ComputePrecision.FP32);

    public static string BuildComputeShaderSource(FractalKind fractalKind, ComputePrecision precision)
    {
        string template = precision switch
        {
            ComputePrecision.FP32 => ComputeShaderTemplateF32,
            ComputePrecision.DF64 => ComputeShaderTemplateDF64,
            _ => ComputeShaderTemplateF64
        };
        return $"#version 430 core\n#define ACTIVE_FRACTAL {(int)fractalKind}\n{template}";
    }

    private const string ComputeShaderTemplateF32 = @"
layout(local_size_x = 8, local_size_y = 8) in;
layout(binding = 0, r32f) writeonly uniform image2D uOutputImage;

layout(std430, binding = 1) buffer MinMaxBuffer {
    uint bMinVal;
    uint bMaxVal;
};

struct OrbitState {
    float zx;
    float zy;
    float oldX;
    float oldY;
    int iteration;
    int power;
    int lam;
    uint status;
};

layout(std430, binding = 2) buffer OrbitStateBuffer {
    OrbitState states[];
};

layout(std430, binding = 3) buffer ActiveCountBuffer {
    uint bActiveCount;
};

uniform int uWidth;
uniform int uHeight;
uniform ivec2 uTileOffset;
uniform ivec2 uTileMax;
uniform int uTileWidth;
uniform int uPassStartIteration;
uniform int uPassEndIteration;
uniform int uPersistState;
uniform float uXMin;
uniform float uYMin;
uniform float uXMax;
uniform float uYMax;
uniform int uMaxIterations;
uniform vec2 uJuliaC;

shared uint localMin;
shared uint localMax;
shared uint localActive;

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
    if (gl_LocalInvocationIndex == 0u)
    {
        localMin = 0xFFFFFFFFu;
        localMax = 0u;
        localActive = 0u;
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
#else
        float cx = x0;
        float cy = y0;
#endif

        float zx = 0.0;
        float zy = 0.0;
        float oldX = 0.0;
        float oldY = 0.0;
        int power = 1;
        int lam = 0;
        int iteration = 0;
        bool alreadyDone = false;
        bool insideSet = false;

        int localX = pixelCoords.x - uTileOffset.x;
        int localY = pixelCoords.y - uTileOffset.y;
        int stateIdx = localY * uTileWidth + localX;

        if (uPersistState != 0 && uPassStartIteration > 0)
        {
            OrbitState st = states[stateIdx];
            if (st.status != 0u)
            {
                alreadyDone = true;
            }
            else
            {
                zx = st.zx;
                zy = st.zy;
                oldX = st.oldX;
                oldY = st.oldY;
                iteration = st.iteration;
                power = st.power;
                lam = st.lam;
            }
        }
        else
        {
#if ACTIVE_FRACTAL == FRACTAL_JULIA
            zx = x0;
            zy = y0;
#endif
            oldX = zx;
            oldY = zy;

#if ACTIVE_FRACTAL == FRACTAL_MANDELBROT
            float q = (x0 - 0.25) * (x0 - 0.25) + y0 * y0;
            if (q * (q + (x0 - 0.25)) <= 0.25 * y0 * y0)
                insideSet = true;

            float bx = x0 + 1.0;
            if (!insideSet && (bx * bx + y0 * y0 <= 0.0625))
                insideSet = true;
#endif
        }

        float zx2 = zx * zx;
        float zy2 = zy * zy;

        if (!alreadyDone && !insideSet)
        {
            int passEnd = min(uPassEndIteration, uMaxIterations);
            while (iteration + 4 <= passEnd)
            {
                if (zx2 + zy2 > 4.0) break;
                STEP_ORBIT;

                if (zx2 + zy2 > 4.0) break;
                STEP_ORBIT;

                if (zx2 + zy2 > 4.0) break;
                STEP_ORBIT;

                if (zx2 + zy2 > 4.0) break;
                STEP_ORBIT;

                if (zx == oldX && zy == oldY)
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

            while (zx2 + zy2 <= 4.0 && iteration < passEnd)
            {
                STEP_ORBIT;
            }
        }

        if (!alreadyDone)
        {
            if (!insideSet && iteration < uMaxIterations && (zx2 + zy2 > 4.0))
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

                if (uPersistState != 0)
                    states[stateIdx].status = 1u;
            }
            else if (insideSet || iteration >= uMaxIterations)
            {
                imageStore(uOutputImage, pixelCoords, vec4(0.0));
                if (uPersistState != 0)
                    states[stateIdx].status = 2u;
            }
            else
            {
                states[stateIdx].zx = zx;
                states[stateIdx].zy = zy;
                states[stateIdx].oldX = oldX;
                states[stateIdx].oldY = oldY;
                states[stateIdx].iteration = iteration;
                states[stateIdx].power = power;
                states[stateIdx].lam = lam;
                states[stateIdx].status = 0u;
                atomicAdd(localActive, 1u);
            }
        }
    }

    memoryBarrierShared();
    barrier();

    if (gl_LocalInvocationIndex == 0u)
    {
        if (localMin != 0xFFFFFFFFu)
            atomicMin(bMinVal, localMin);
        if (localMax != 0u)
            atomicMax(bMaxVal, localMax);
        if (uPersistState != 0 && localActive != 0u)
            atomicAdd(bActiveCount, localActive);
    }
}
";

    private const string ComputeShaderTemplateDF64 = @"
layout(local_size_x = 8, local_size_y = 8) in;
layout(binding = 0, r32f) writeonly uniform image2D uOutputImage;

layout(std430, binding = 1) buffer MinMaxBuffer {
    uint bMinVal;
    uint bMaxVal;
};

struct OrbitState {
    vec2 zx;
    vec2 zy;
    vec2 oldX;
    vec2 oldY;
    int iteration;
    int power;
    int lam;
    uint status;
};

layout(std430, binding = 2) buffer OrbitStateBuffer {
    OrbitState states[];
};

layout(std430, binding = 3) buffer ActiveCountBuffer {
    uint bActiveCount;
};

uniform int uWidth;
uniform int uHeight;
uniform ivec2 uTileOffset;
uniform ivec2 uTileMax;
uniform int uTileWidth;
uniform int uPassStartIteration;
uniform int uPassEndIteration;
uniform int uPersistState;
uniform vec2 uXMin;
uniform vec2 uYMin;
uniform vec2 uStepX;
uniform vec2 uStepY;
uniform int uMaxIterations;
uniform vec2 uJuliaCX;
uniform vec2 uJuliaCY;

shared uint localMin;
shared uint localMax;
shared uint localActive;

#define FRACTAL_MANDELBROT 0
#define FRACTAL_JULIA 1
#define FRACTAL_BURNING_SHIP 2
#define FRACTAL_TRICORN 3
#define FRACTAL_CELTIC 4

vec2 df_quickTwoSum(float a, float b)
{
    precise float s = a + b;
    precise float e = b - (s - a);
    return vec2(s, e);
}

vec2 df_twoSum(float a, float b)
{
    precise float s = a + b;
    precise float v = s - a;
    precise float e = (a - (s - v)) + (b - v);
    return vec2(s, e);
}

vec2 df_twoProd(float a, float b)
{
    precise float p = a * b;
    precise float e = fma(a, b, -p);
    return vec2(p, e);
}

vec2 df_add(vec2 a, vec2 b)
{
    precise vec2 s = df_twoSum(a.x, b.x);
    precise vec2 t = df_twoSum(a.y, b.y);
    s.y += t.x;
    s = df_quickTwoSum(s.x, s.y);
    s.y += t.y;
    precise vec2 res = df_quickTwoSum(s.x, s.y);
    return res;
}

vec2 df_sub(vec2 a, vec2 b)
{
    precise vec2 negB = vec2(-b.x, -b.y);
    return df_add(a, negB);
}

vec2 df_mul(vec2 a, vec2 b)
{
    precise vec2 p = df_twoProd(a.x, b.x);
    p.y += fma(a.x, b.y, a.y * b.x);
    precise vec2 res = df_quickTwoSum(p.x, p.y);
    return res;
}

vec2 df_sqr(vec2 a)
{
    precise vec2 p = df_twoProd(a.x, a.x);
    p.y += 2.0 * a.x * a.y;
    precise vec2 res = df_quickTwoSum(p.x, p.y);
    return res;
}

vec2 df_mul2(vec2 a)
{
    return vec2(a.x * 2.0, a.y * 2.0);
}

vec2 df_abs(vec2 a)
{
    if (a.x < 0.0 || (a.x == 0.0 && a.y < 0.0))
        return vec2(-a.x, -a.y);
    return a;
}

vec2 df_neg(vec2 a)
{
    return vec2(-a.x, -a.y);
}

#if ACTIVE_FRACTAL == FRACTAL_BURNING_SHIP
#define STEP_FORMULA zy = df_add(df_mul2(df_abs(df_mul(zx, zy))), cy); zx = df_add(df_sub(zx2, zy2), cx)
#elif ACTIVE_FRACTAL == FRACTAL_TRICORN
#define STEP_FORMULA zy = df_add(df_neg(df_mul2(df_mul(zx, zy))), cy); zx = df_add(df_sub(zx2, zy2), cx)
#elif ACTIVE_FRACTAL == FRACTAL_CELTIC
#define STEP_FORMULA zy = df_add(df_mul2(df_mul(zx, zy)), cy); zx = df_add(df_abs(df_sub(zx2, zy2)), cx)
#else
#define STEP_FORMULA zy = df_add(df_mul2(df_mul(zx, zy)), cy); zx = df_add(df_sub(zx2, zy2), cx)
#endif

#define STEP_ORBIT STEP_FORMULA; zx2 = df_sqr(zx); zy2 = df_sqr(zy); iteration++

void main()
{
    if (gl_LocalInvocationIndex == 0u)
    {
        localMin = 0xFFFFFFFFu;
        localMax = 0u;
        localActive = 0u;
    }
    memoryBarrierShared();
    barrier();

    ivec2 pixelCoords = uTileOffset + ivec2(gl_GlobalInvocationID.xy);
    bool inBounds = pixelCoords.x < uTileMax.x && pixelCoords.y < uTileMax.y;

    if (inBounds)
    {
        precise vec2 x0 = df_add(uXMin, df_mul(uStepX, vec2(float(pixelCoords.x), 0.0)));
        precise vec2 y0 = df_add(uYMin, df_mul(uStepY, vec2(float(pixelCoords.y), 0.0)));

#if ACTIVE_FRACTAL == FRACTAL_JULIA
        precise vec2 cx = uJuliaCX;
        precise vec2 cy = uJuliaCY;
#else
        precise vec2 cx = x0;
        precise vec2 cy = y0;
#endif

        precise vec2 zx = vec2(0.0);
        precise vec2 zy = vec2(0.0);
        precise vec2 oldX = vec2(0.0);
        precise vec2 oldY = vec2(0.0);
        int power = 1;
        int lam = 0;
        int iteration = 0;
        bool alreadyDone = false;
        bool insideSet = false;

        int localX = pixelCoords.x - uTileOffset.x;
        int localY = pixelCoords.y - uTileOffset.y;
        int stateIdx = localY * uTileWidth + localX;

        if (uPersistState != 0 && uPassStartIteration > 0)
        {
            OrbitState st = states[stateIdx];
            if (st.status != 0u)
            {
                alreadyDone = true;
            }
            else
            {
                zx = st.zx;
                zy = st.zy;
                oldX = st.oldX;
                oldY = st.oldY;
                iteration = st.iteration;
                power = st.power;
                lam = st.lam;
            }
        }
        else
        {
#if ACTIVE_FRACTAL == FRACTAL_JULIA
            zx = x0;
            zy = y0;
#endif
            oldX = zx;
            oldY = zy;

#if ACTIVE_FRACTAL == FRACTAL_MANDELBROT
            float xf = x0.x;
            float yf = y0.x;
            float q = (xf - 0.25) * (xf - 0.25) + yf * yf;
            if (q * (q + (xf - 0.25)) < 0.25 * yf * yf - 1e-4)
                insideSet = true;

            float bx = xf + 1.0;
            if (!insideSet && (bx * bx + yf * yf < 0.0625 - 1e-4))
                insideSet = true;
#endif
        }

        precise vec2 zx2 = df_sqr(zx);
        precise vec2 zy2 = df_sqr(zy);

        if (!alreadyDone && !insideSet)
        {
            int passEnd = min(uPassEndIteration, uMaxIterations);
            while (iteration + 4 <= passEnd)
            {
                if ((zx2.x + zy2.x) + (zx2.y + zy2.y) > 4.0) break;
                STEP_ORBIT;

                if ((zx2.x + zy2.x) + (zx2.y + zy2.y) > 4.0) break;
                STEP_ORBIT;

                if ((zx2.x + zy2.x) + (zx2.y + zy2.y) > 4.0) break;
                STEP_ORBIT;

                if ((zx2.x + zy2.x) + (zx2.y + zy2.y) > 4.0) break;
                STEP_ORBIT;

                if (zx.x == oldX.x && zx.y == oldX.y && zy.x == oldY.x && zy.y == oldY.y)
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

            while ((zx2.x + zy2.x) + (zx2.y + zy2.y) <= 4.0 && iteration < passEnd)
            {
                STEP_ORBIT;
            }
        }

        if (!alreadyDone)
        {
            float zn = (zx2.x + zy2.x) + (zx2.y + zy2.y);
            if (!insideSet && iteration < uMaxIterations && zn > 4.0)
            {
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

                if (uPersistState != 0)
                    states[stateIdx].status = 1u;
            }
            else if (insideSet || iteration >= uMaxIterations)
            {
                imageStore(uOutputImage, pixelCoords, vec4(0.0));
                if (uPersistState != 0)
                    states[stateIdx].status = 2u;
            }
            else
            {
                states[stateIdx].zx = zx;
                states[stateIdx].zy = zy;
                states[stateIdx].oldX = oldX;
                states[stateIdx].oldY = oldY;
                states[stateIdx].iteration = iteration;
                states[stateIdx].power = power;
                states[stateIdx].lam = lam;
                states[stateIdx].status = 0u;
                atomicAdd(localActive, 1u);
            }
        }
    }

    memoryBarrierShared();
    barrier();

    if (gl_LocalInvocationIndex == 0u)
    {
        if (localMin != 0xFFFFFFFFu)
            atomicMin(bMinVal, localMin);
        if (localMax != 0u)
            atomicMax(bMaxVal, localMax);
        if (uPersistState != 0 && localActive != 0u)
            atomicAdd(bActiveCount, localActive);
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

struct OrbitState {
    double zx;
    double zy;
    double oldX;
    double oldY;
    int iteration;
    int power;
    int lam;
    uint status;
};

layout(std430, binding = 2) buffer OrbitStateBuffer {
    OrbitState states[];
};

layout(std430, binding = 3) buffer ActiveCountBuffer {
    uint bActiveCount;
};

uniform int uWidth;
uniform int uHeight;
uniform ivec2 uTileOffset;
uniform ivec2 uTileMax;
uniform int uTileWidth;
uniform int uPassStartIteration;
uniform int uPassEndIteration;
uniform int uPersistState;
uniform double uXMin;
uniform double uYMin;
uniform double uXMax;
uniform double uYMax;
uniform int uMaxIterations;
uniform dvec2 uJuliaC;

shared uint localMin;
shared uint localMax;
shared uint localActive;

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
    if (gl_LocalInvocationIndex == 0u)
    {
        localMin = 0xFFFFFFFFu;
        localMax = 0u;
        localActive = 0u;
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
#else
        double cx = x0;
        double cy = y0;
#endif

        double zx = 0.0;
        double zy = 0.0;
        double oldX = 0.0;
        double oldY = 0.0;
        int power = 1;
        int lam = 0;
        int iteration = 0;
        bool alreadyDone = false;
        bool insideSet = false;

        int localX = pixelCoords.x - uTileOffset.x;
        int localY = pixelCoords.y - uTileOffset.y;
        int stateIdx = localY * uTileWidth + localX;

        if (uPersistState != 0 && uPassStartIteration > 0)
        {
            OrbitState st = states[stateIdx];
            if (st.status != 0u)
            {
                alreadyDone = true;
            }
            else
            {
                zx = st.zx;
                zy = st.zy;
                oldX = st.oldX;
                oldY = st.oldY;
                iteration = st.iteration;
                power = st.power;
                lam = st.lam;
            }
        }
        else
        {
#if ACTIVE_FRACTAL == FRACTAL_JULIA
            zx = x0;
            zy = y0;
#endif
            oldX = zx;
            oldY = zy;

#if ACTIVE_FRACTAL == FRACTAL_MANDELBROT
            double q = (x0 - 0.25) * (x0 - 0.25) + y0 * y0;
            if (q * (q + (x0 - 0.25)) <= 0.25 * y0 * y0)
                insideSet = true;

            double bx = x0 + 1.0;
            if (!insideSet && (bx * bx + y0 * y0 <= 0.0625))
                insideSet = true;
#endif
        }

        double zx2 = zx * zx;
        double zy2 = zy * zy;

        if (!alreadyDone && !insideSet)
        {
            int passEnd = min(uPassEndIteration, uMaxIterations);
            while (iteration + 4 <= passEnd)
            {
                if (zx2 + zy2 > 4.0) break;
                STEP_ORBIT;

                if (zx2 + zy2 > 4.0) break;
                STEP_ORBIT;

                if (zx2 + zy2 > 4.0) break;
                STEP_ORBIT;

                if (zx2 + zy2 > 4.0) break;
                STEP_ORBIT;

                if (zx == oldX && zy == oldY)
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

            while (zx2 + zy2 <= 4.0 && iteration < passEnd)
            {
                STEP_ORBIT;
            }
        }

        if (!alreadyDone)
        {
            if (!insideSet && iteration < uMaxIterations && (zx2 + zy2 > 4.0))
            {
                double zn = zx2 + zy2;
                double nu = 0.0;
                if (!isnan(zn) && !isinf(zn) && zn > 4.0 && zn < 1e30)
                {
                    float log2zn = max(log2(float(zn)) * 0.5, 1.000001);
                    nu = double(log2(log2zn));
                }
                float smoothIter = max(float(double(iteration) + 1.0 - nu), 1e-4);
                float value = log2(1.0 + smoothIter);
                imageStore(uOutputImage, pixelCoords, vec4(value, 0.0, 0.0, 0.0));

                uint uVal = floatBitsToUint(value);
                atomicMin(localMin, uVal);
                atomicMax(localMax, uVal);

                if (uPersistState != 0)
                    states[stateIdx].status = 1u;
            }
            else if (insideSet || iteration >= uMaxIterations)
            {
                imageStore(uOutputImage, pixelCoords, vec4(0.0));
                if (uPersistState != 0)
                    states[stateIdx].status = 2u;
            }
            else
            {
                states[stateIdx].zx = zx;
                states[stateIdx].zy = zy;
                states[stateIdx].oldX = oldX;
                states[stateIdx].oldY = oldY;
                states[stateIdx].iteration = iteration;
                states[stateIdx].power = power;
                states[stateIdx].lam = lam;
                states[stateIdx].status = 0u;
                atomicAdd(localActive, 1u);
            }
        }
    }

    memoryBarrierShared();
    barrier();

    if (gl_LocalInvocationIndex == 0u)
    {
        if (localMin != 0xFFFFFFFFu)
            atomicMin(bMinVal, localMin);
        if (localMax != 0u)
            atomicMax(bMaxVal, localMax);
        if (uPersistState != 0 && localActive != 0u)
            atomicAdd(bActiveCount, localActive);
    }
}
";
}
