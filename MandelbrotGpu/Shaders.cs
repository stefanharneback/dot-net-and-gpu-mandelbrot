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
uniform sampler2D uAuxField;
uniform int uHasAux;
uniform mat4 uModel;
uniform mat4 uView;
uniform mat4 uProjection;
uniform float uHeightScale;
uniform vec2 uTexelSize;
uniform int uHeightSource;
uniform float uHeightCurvePower;

out vec3 vNormal;
out vec3 vFragPos;
out float vValue;
out float vHeight;
out vec2 vUv;

float normalizeHeight(float rawValue)
{
    if (rawValue <= 0.0 || bMinVal == 0xFFFFFFFFu || bMaxVal == 0u)
        return 0.0;

    float minVal = uintBitsToFloat(bMinVal);
    float maxVal = uintBitsToFloat(bMaxVal);
    float range = max(0.000001, maxVal - minVal);
    return clamp((rawValue - minVal) / range, 0.0, 1.0);
}

float computeDisplayHeight(vec2 uv, out float rawValueOut)
{
    vec2 halfTexel = uTexelSize * 0.5;
    vec2 clampedUv = clamp(uv, halfTexel, vec2(1.0) - halfTexel);
    float rawValue = texture(uHeightField, clampedUv).r;
    rawValueOut = rawValue;

    if (rawValue <= 0.0 || bMinVal == 0xFFFFFFFFu || bMaxVal == 0u)
        return 0.0;

    float h = normalizeHeight(rawValue);
    if (uHasAux != 0 && uHeightSource != 0)
    {
        float deRidge = texture(uAuxField, clampedUv).r;
        float deHeight = clamp(mix(0.08, 1.0, deRidge), 0.0, 1.0);
        h = (uHeightSource == 1) ? deHeight : mix(h, deHeight, 0.45);
    }

    if (abs(uHeightCurvePower - 1.0) > 0.001 && h > 0.0)
        h = pow(h, clamp(uHeightCurvePower, 0.25, 4.0));

    return h * uHeightScale;
}

void main()
{
    vec2 halfTexel = uTexelSize * 0.5;
    float rawValue;
    float height = computeDisplayHeight(aUv, rawValue);

    vec2 uvL = clamp(aUv - vec2(uTexelSize.x, 0.0), halfTexel, vec2(1.0) - halfTexel);
    vec2 uvR = clamp(aUv + vec2(uTexelSize.x, 0.0), halfTexel, vec2(1.0) - halfTexel);
    vec2 uvD = clamp(aUv - vec2(0.0, uTexelSize.y), halfTexel, vec2(1.0) - halfTexel);
    vec2 uvU = clamp(aUv + vec2(0.0, uTexelSize.y), halfTexel, vec2(1.0) - halfTexel);

    float dummyRaw;
    float leftH = computeDisplayHeight(uvL, dummyRaw);
    float rightH = computeDisplayHeight(uvR, dummyRaw);
    float downH = computeDisplayHeight(uvD, dummyRaw);
    float upH = computeDisplayHeight(uvU, dummyRaw);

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
uniform sampler2D uAuxField;
uniform int uHasAux;
uniform vec2 uTexelSize;
uniform float uHeightScale;
uniform mat4 uModel;
uniform vec3 uLightDir;
uniform vec3 uViewPos;
uniform float uPaletteCycles;
uniform float uPalettePhase;
uniform int uShadingMode;
uniform int uLinearOutput;
uniform int uColorMode;
uniform int uInteriorMode;
uniform int uToneMapping;
uniform int uHeightSource;
uniform float uHeightCurvePower;
uniform int uHeightShadows;
uniform int uMaterialMode;
uniform float uWaterLevel;
uniform int uAntiSparkle;

out vec4 FragColor;

float normalizeFragHeight(float rawValue)
{
    if (rawValue <= 0.0 || bMinVal == 0xFFFFFFFFu || bMaxVal == 0u)
        return 0.0;

    float minVal = uintBitsToFloat(bMinVal);
    float maxVal = uintBitsToFloat(bMaxVal);
    float range = max(0.000001, maxVal - minVal);
    return clamp((rawValue - minVal) / range, 0.0, 1.0);
}

float sampleFragDisplayHeight(vec2 uv)
{
    vec2 halfTexel = uTexelSize * 0.5;
    vec2 clampedUv = clamp(uv, halfTexel, vec2(1.0) - halfTexel);
    float rawValue = texture(uHeightField, clampedUv).r;
    if (rawValue <= 0.0 || bMinVal == 0xFFFFFFFFu || bMaxVal == 0u)
        return 0.0;

    float h = normalizeFragHeight(rawValue);
    if (uHasAux != 0 && uHeightSource != 0)
    {
        float deRidge = texture(uAuxField, clampedUv).r;
        float deHeight = clamp(mix(0.08, 1.0, deRidge), 0.0, 1.0);
        h = (uHeightSource == 1) ? deHeight : mix(h, deHeight, 0.45);
    }

    if (abs(uHeightCurvePower - 1.0) > 0.001 && h > 0.0)
        h = pow(h, clamp(uHeightCurvePower, 0.25, 4.0));

    return h * uHeightScale;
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
        float h1 = sampleFragDisplayHeight(uv + off1);
        float h2 = sampleFragDisplayHeight(uv + off2);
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

float computeHeightFieldShadow(vec2 uv, float centerHeight, vec3 lightDir)
{
    vec2 lightXZ = lightDir.xz;
    float horizLen = length(lightXZ);
    if (horizLen < 0.001 || lightDir.y <= 0.001)
        return 1.0;

    vec2 marchDir = (lightXZ / horizLen);
    float tanElev = lightDir.y / horizLen;
    float maxRadiusUv = 0.075;
    float minOcclusion = 1.0;

    for (int stepIdx = 1; stepIdx <= 16; stepIdx++)
    {
        float t = float(stepIdx) / 16.0;
        float distUv = maxRadiusUv * (t * t + 0.06 * t);
        vec2 sampleUv = uv + marchDir * distUv;
        if (sampleUv.x <= 0.0 || sampleUv.x >= 1.0 || sampleUv.y <= 0.0 || sampleUv.y >= 1.0)
            break;

        float distWorld = distUv * 2.0;
        float rayHeight = centerHeight + distWorld * tanElev;
        float terrainH = sampleFragDisplayHeight(sampleUv);
        float blocker = terrainH - rayHeight;
        if (blocker > 0.0)
        {
            float penumbra = clamp(1.0 - (blocker / max(distWorld * 0.45, 0.015)), 0.18, 1.0);
            minOcclusion = min(minOcclusion, penumbra);
        }
        else
        {
            float softEdge = clamp((-blocker) / max(distWorld * 0.25, 0.012), 0.0, 1.0);
            minOcclusion = min(minOcclusion, mix(0.24, 1.0, softEdge));
        }
    }

    return clamp(minOcclusion, 0.22, 1.0);
}

vec3 samplePalette(float value)
{
    if (value <= 0.0)
        return vec3(0.0);

    float normalizedValue = clamp(value, 0.0, 1.0);
    float emphasizedValue = mix(normalizedValue, sqrt(normalizedValue), 0.68);
    float primaryBand = emphasizedValue * uPaletteCycles;
    float secondaryBand = (emphasizedValue * emphasizedValue * 0.75 + normalizedValue * 1.6) * (uPaletteCycles * 0.45);
    float paletteT = fract(mix(fract(primaryBand), fract(secondaryBand), 0.24) + uPalettePhase);

    vec3 paletteColor = texture(uPalette, vec2(paletteT, 0.5)).rgb;
    float contour = smoothstep(0.12, 0.88, fract(primaryBand * 2.1 + secondaryBand));
    paletteColor *= 0.9 + contour * 0.16;

    return clamp(paletteColor, 0.0, 1.0);
}

vec3 applyExteriorColoring(float normValue, vec4 aux)
{
    vec3 classicColor = samplePalette(normValue);
    if (uHasAux == 0 || uColorMode == 0)
        return classicColor;

    float deRidge = aux.r;
    float trapVal = aux.g;
    float stripeVal = aux.b;

    if (uColorMode == 1)
    {
        vec3 glowTint = mix(classicColor, vec3(1.0, 0.94, 0.84), 0.78);
        return clamp(classicColor * (0.68 + 0.55 * (1.0 - deRidge)) + glowTint * pow(deRidge, 1.55) * 0.85, 0.0, 1.5);
    }

    if (uColorMode == 2)
    {
        float trapT = fract(trapVal * max(uPaletteCycles * 0.22, 1.2) + normValue * 0.35 + uPalettePhase);
        vec3 trapColor = texture(uPalette, vec2(trapT, 0.5)).rgb;
        return clamp(mix(classicColor * 0.42, trapColor, 0.62 + 0.32 * trapVal), 0.0, 1.2);
    }

    if (uColorMode == 3)
    {
        float stripeT = fract(normValue * uPaletteCycles * 0.52 + stripeVal * 0.68 + uPalettePhase);
        vec3 stripeColor = texture(uPalette, vec2(stripeT, 0.5)).rgb;
        float ribbon = 0.70 + 0.55 * stripeVal;
        return clamp(mix(classicColor, stripeColor, 0.65) * ribbon, 0.0, 1.25);
    }

    float comboT = fract(normValue * uPaletteCycles * 0.55 + trapVal * 0.32 + stripeVal * 0.28 + uPalettePhase);
    vec3 comboBase = texture(uPalette, vec2(comboT, 0.5)).rgb;
    float harmonic = 0.76 + 0.40 * stripeVal;
    vec3 comboLit = mix(classicColor, comboBase * harmonic, 0.65);
    vec3 filament = mix(comboBase, vec3(1.0, 0.95, 0.88), 0.65);
    return clamp(comboLit + filament * pow(deRidge, 1.75) * 0.58, 0.0, 1.45);
}

vec3 applyInteriorColoring(vec4 aux)
{
    if (uHasAux == 0 || uInteriorMode == 0)
        return vec3(0.0);

    float interiorPot = aux.r;
    float trapVal = aux.g;
    float stripeVal = aux.b;
    float phase = aux.a;

    if (uInteriorMode == 1)
    {
        float palCoord = fract(interiorPot * 0.72 + phase * 0.25 + uPalettePhase);
        vec3 glassTint = texture(uPalette, vec2(palCoord, 0.5)).rgb;
        float glow = 0.14 + 0.42 * pow(interiorPot, 1.4) + 0.24 * trapVal;
        return clamp(mix(vec3(0.03, 0.05, 0.11), glassTint, 0.68) * glow, 0.0, 1.0);
    }

    float angleT = fract(phase * 2.0 + interiorPot * 0.4 + uPalettePhase);
    vec3 phaseColor = texture(uPalette, vec2(angleT, 0.5)).rgb;
    float shimmer = 0.28 + 0.52 * stripeVal + 0.25 * (1.0 - interiorPot);
    return clamp(phaseColor * shimmer, 0.0, 1.0);
}

vec3 applyToneMapping(vec3 color)
{
    if (uToneMapping == 1)
    {
        vec3 mapped = (color * (2.51 * color + 0.03)) / (color * (2.43 * color + 0.59) + 0.14);
        return clamp(mapped, 0.0, 1.0);
    }

    return color / (color + vec3(1.0));
}

vec3 shadeMetallicPbr(vec3 baseColor, vec3 norm, vec3 lightDir, vec3 viewDir, float ao, float shadow, float normalVar)
{
    vec3 halfDir = normalize(lightDir + viewDir);
    float nDotV = max(dot(norm, viewDir), 0.001);
    float nDotL = max(dot(norm, lightDir), 0.0);
    float nDotH = max(dot(norm, halfDir), 0.0);
    float hDotV = max(dot(halfDir, viewDir), 0.0);

    float slope = clamp(norm.y, 0.0, 1.0);
    float metallic = mix(0.18, 0.84, smoothstep(0.32, 0.92, slope));
    float baseRough = mix(0.56, 0.18, smoothstep(0.25, 0.90, slope));
    float roughness = clamp(baseRough + normalVar * 0.48, 0.10, 0.95);
    float a = roughness * roughness;
    float a2 = a * a;

    float denom = nDotH * nDotH * (a2 - 1.0) + 1.0;
    float dGgx = a2 / (3.14159265 * max(denom * denom, 1e-4));

    float k = (roughness + 1.0);
    k = (k * k) * 0.125;
    float gV = nDotV / (nDotV * (1.0 - k) + k);
    float gL = nDotL / (nDotL * (1.0 - k) + k);
    float geom = gV * gL;

    vec3 f0 = mix(vec3(0.04), baseColor, metallic);
    vec3 fresnel = f0 + (1.0 - f0) * pow(1.0 - hDotV, 5.0);

    vec3 spec = (dGgx * geom * fresnel) / max(4.0 * nDotV * nDotL, 0.05);
    vec3 kd = (vec3(1.0) - fresnel) * (1.0 - metallic);
    vec3 diffuse = kd * baseColor * 0.72;

    vec3 skyAmb = mix(vec3(0.06, 0.07, 0.11), vec3(0.22, 0.28, 0.40), 0.5 + 0.5 * slope);
    vec3 ambient = baseColor * skyAmb * ao * 0.75 + mix(vec3(0.04), baseColor, metallic) * fresnel * 0.22 * ao;
    vec3 direct = (diffuse + spec) * vec3(1.15, 1.08, 0.98) * nDotL * shadow * mix(1.0, ao, 0.35);

    float rim = pow(1.0 - nDotV, 3.0) * 0.16;
    return ambient + direct + rim * baseColor;
}

void main()
{
    bool isInterior = (vValue <= 0.0 || bMinVal == 0xFFFFFFFFu || bMaxVal == 0u);
    vec2 halfTexel = uTexelSize * 0.5;
    vec2 clampedUv = clamp(vUv, halfTexel, vec2(1.0) - halfTexel);
    vec4 aux = uHasAux != 0 ? texture(uAuxField, clampedUv) : vec4(0.0);
    bool waterActive = (uWaterLevel > 0.001 && uHeightScale > 0.0001 && vHeight <= (uWaterLevel * uHeightScale));

    if (isInterior && (uHasAux == 0 || uInteriorMode == 0) && !waterActive)
    {
        FragColor = vec4(0.0, 0.0, 0.0, 1.0);
        return;
    }

    vec3 norm = normalize(vNormal);
    vec3 lightDir = normalize(uLightDir);
    vec3 viewDir = normalize(uViewPos - vFragPos);

    float normalVar = 0.0;
    if (uAntiSparkle != 0)
    {
        vec3 dndx = dFdx(norm);
        vec3 dndy = dFdy(norm);
        normalVar = clamp(dot(dndx, dndx) + dot(dndy, dndy), 0.0, 1.0);
    }

    vec3 baseColor;
    if (isInterior)
    {
        baseColor = applyInteriorColoring(aux);
    }
    else
    {
        float minVal = uintBitsToFloat(bMinVal);
        float maxVal = uintBitsToFloat(bMaxVal);
        float range = max(0.000001, maxVal - minVal);
        float normValue = max(0.0001, clamp((vValue - minVal) / range, 0.0, 1.0));
        baseColor = applyExteriorColoring(normValue, aux);
    }

    float ao = 1.0;
    if (uShadingMode >= 2 && uHeightScale > 0.0001)
        ao = computeHeightFieldAO(vUv, vHeight);

    // The shadow march walks the height texture, which lies in model space. uModel only mirrors, so its transpose inverts it.
    float shadow = 1.0;
    if (uHeightShadows != 0 && uHeightScale > 0.0001)
        shadow = computeHeightFieldShadow(vUv, vHeight, transpose(mat3(uModel)) * lightDir);

    vec3 result;
    if (uMaterialMode == 1 && uShadingMode >= 1)
    {
        result = shadeMetallicPbr(baseColor, norm, lightDir, viewDir, ao, shadow, normalVar);
    }
    else
    {
        vec3 ambient = 0.18 * ao * baseColor;
        float diff = max(dot(norm, lightDir), 0.0);
        vec3 diffuse = diff * baseColor * 0.85 * mix(1.0, ao, 0.50) * shadow;
        result = ambient + diffuse;

        if (uShadingMode >= 1)
        {
            vec3 halfDir = normalize(lightDir + viewDir);
            float shininess = uAntiSparkle != 0 ? mix(64.0, 8.0, normalVar) : 64.0;
            float specStrength = uAntiSparkle != 0 ? mix(0.4, 0.15, normalVar) : 0.4;
            float spec = pow(max(dot(norm, halfDir), 0.0), shininess);
            vec3 specular = specStrength * spec * vec3(1.0, 0.95, 0.9) * ao * shadow;

            float rim = 1.0 - max(dot(viewDir, norm), 0.0);
            rim = pow(rim, 3.0) * 0.15;
            vec3 rimColor = rim * baseColor * 1.5;

            float fogFactor = exp(-vHeight * 0.5);
            vec3 fogColor = vec3(0.02, 0.02, 0.05);

            result += specular + rimColor;
            result = mix(result, fogColor, fogFactor * 0.1);
        }
    }

    if (waterActive)
    {
        float waterWorldY = uWaterLevel * uHeightScale;
        float depthRatio = clamp((waterWorldY - vHeight) / max(waterWorldY, 0.001), 0.0, 1.0);
        vec2 waveDeriv = vec2(
            sin(vFragPos.x * 28.0 + vFragPos.z * 11.0),
            cos(vFragPos.z * 26.0 - vFragPos.x * 13.0)) * 0.035;
        vec3 waterNorm = normalize(vec3(waveDeriv.x, 1.0, waveDeriv.y));
        vec3 waterHalf = normalize(lightDir + viewDir);
        float fresnelWater = 0.04 + 0.96 * pow(1.0 - max(dot(waterNorm, viewDir), 0.0), 5.0);
        float waterSpec = pow(max(dot(waterNorm, waterHalf), 0.0), 140.0) * shadow;
        vec3 shallowColor = mix(result * 0.72 + vec3(0.02, 0.09, 0.14), vec3(0.015, 0.055, 0.12), clamp(depthRatio * 0.85, 0.0, 0.92));
        vec3 skyReflect = mix(vec3(0.14, 0.24, 0.42), vec3(0.45, 0.58, 0.78), clamp(lightDir.y, 0.1, 1.0));
        result = mix(shallowColor, skyReflect, clamp(fresnelWater * 0.78, 0.05, 0.85)) + vec3(0.95, 0.92, 0.85) * waterSpec * 0.9;
    }

    result = applyToneMapping(result);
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
uniform sampler2D uAuxField;
uniform int uHasAux;
uniform vec2 uTexelSize;
uniform float uPaletteCycles;
uniform float uPalettePhase;
uniform int uLinearOutput;
uniform int uColorMode;
uniform int uInteriorMode;
uniform int uToneMapping;
uniform int uSuperSample;

out vec4 FragColor;

vec3 samplePalette(float value)
{
    if (value <= 0.0)
        return vec3(0.0);

    float normalizedValue = clamp(value, 0.0, 1.0);
    float emphasizedValue = mix(normalizedValue, sqrt(normalizedValue), 0.68);
    float primaryBand = emphasizedValue * uPaletteCycles;
    float secondaryBand = (emphasizedValue * emphasizedValue * 0.75 + normalizedValue * 1.6) * (uPaletteCycles * 0.45);
    float paletteT = fract(mix(fract(primaryBand), fract(secondaryBand), 0.24) + uPalettePhase);

    vec3 paletteColor = texture(uPalette, vec2(paletteT, 0.5)).rgb;
    float contour = smoothstep(0.12, 0.88, fract(primaryBand * 2.1 + secondaryBand));
    paletteColor *= 0.9 + contour * 0.16;

    return clamp(paletteColor, 0.0, 1.0);
}

vec3 applyTopDownToneMap(vec3 color)
{
    if (uToneMapping == 1)
    {
        vec3 mapped = (color * (2.51 * color + 0.03)) / (color * (2.43 * color + 0.59) + 0.14);
        return clamp(mapped, 0.0, 1.0);
    }

    return color / (color + vec3(1.0));
}

vec3 evaluateTopDownSample(vec2 sampleUv)
{
    vec2 halfTexel = uTexelSize * 0.5;
    vec2 clampedUv = clamp(sampleUv, halfTexel, vec2(1.0) - halfTexel);
    float rawValue = texture(uHeightField, clampedUv).r;
    vec4 aux = uHasAux != 0 ? texture(uAuxField, clampedUv) : vec4(0.0);

    if (rawValue <= 0.0 || bMinVal == 0xFFFFFFFFu || bMaxVal == 0u)
    {
        if (uHasAux == 0 || uInteriorMode == 0)
            return vec3(0.0);

        float interiorPot = aux.r;
        float trapVal = aux.g;
        float stripeVal = aux.b;
        float phase = aux.a;
        if (uInteriorMode == 1)
        {
            float palCoord = fract(interiorPot * 0.72 + phase * 0.25 + uPalettePhase);
            vec3 glassTint = texture(uPalette, vec2(palCoord, 0.5)).rgb;
            float glow = 0.14 + 0.42 * pow(interiorPot, 1.4) + 0.24 * trapVal;
            return clamp(mix(vec3(0.03, 0.05, 0.11), glassTint, 0.68) * glow, 0.0, 1.0);
        }

        float angleT = fract(phase * 2.0 + interiorPot * 0.4 + uPalettePhase);
        vec3 phaseColor = texture(uPalette, vec2(angleT, 0.5)).rgb;
        float shimmer = 0.28 + 0.52 * stripeVal + 0.25 * (1.0 - interiorPot);
        return clamp(phaseColor * shimmer, 0.0, 1.0);
    }

    float minVal = uintBitsToFloat(bMinVal);
    float maxVal = uintBitsToFloat(bMaxVal);
    float range = max(0.000001, maxVal - minVal);
    float normValue = max(0.0001, clamp((rawValue - minVal) / range, 0.0, 1.0));

    vec3 baseColor = samplePalette(normValue);
    if (uHasAux != 0 && uColorMode != 0)
    {
        float deRidge = aux.r;
        float trapVal = aux.g;
        float stripeVal = aux.b;
        if (uColorMode == 1)
        {
            vec3 glowTint = mix(baseColor, vec3(1.0, 0.94, 0.84), 0.78);
            baseColor = clamp(baseColor * (0.68 + 0.55 * (1.0 - deRidge)) + glowTint * pow(deRidge, 1.55) * 0.85, 0.0, 1.5);
        }
        else if (uColorMode == 2)
        {
            float trapT = fract(trapVal * max(uPaletteCycles * 0.22, 1.2) + normValue * 0.35 + uPalettePhase);
            vec3 trapColor = texture(uPalette, vec2(trapT, 0.5)).rgb;
            baseColor = clamp(mix(baseColor * 0.42, trapColor, 0.62 + 0.32 * trapVal), 0.0, 1.2);
        }
        else if (uColorMode == 3)
        {
            float stripeT = fract(normValue * uPaletteCycles * 0.52 + stripeVal * 0.68 + uPalettePhase);
            vec3 stripeColor = texture(uPalette, vec2(stripeT, 0.5)).rgb;
            baseColor = clamp(mix(baseColor, stripeColor, 0.65) * (0.70 + 0.55 * stripeVal), 0.0, 1.25);
        }
        else
        {
            float comboT = fract(normValue * uPaletteCycles * 0.55 + trapVal * 0.32 + stripeVal * 0.28 + uPalettePhase);
            vec3 comboBase = texture(uPalette, vec2(comboT, 0.5)).rgb;
            vec3 filament = mix(comboBase, vec3(1.0, 0.95, 0.88), 0.65);
            baseColor = clamp(mix(baseColor, comboBase * (0.76 + 0.40 * stripeVal), 0.65) + filament * pow(deRidge, 1.75) * 0.58, 0.0, 1.45);
        }
    }

    return baseColor * 1.03;
}

void main()
{
    vec3 hdrColor;
    if (uSuperSample <= 1)
    {
        hdrColor = evaluateTopDownSample(vUv);
    }
    else
    {
        int gridN = (uSuperSample >= 4) ? 4 : 2;
        vec2 span = max(fwidth(vUv), uTexelSize);
        vec3 sum = vec3(0.0);
        float invN = 1.0 / float(gridN);
        for (int sy = 0; sy < gridN; sy++)
        {
            for (int sx = 0; sx < gridN; sx++)
            {
                vec2 offset = (vec2(float(sx) + 0.5, float(sy) + 0.5) * invN) - vec2(0.5);
                // Slight rotation matrix reduces axis-aligned Moire on fine tendrils.
                vec2 rotated = vec2(offset.x * 0.9659258 - offset.y * 0.2588190,
                                    offset.x * 0.2588190 + offset.y * 0.9659258);
                sum += evaluateTopDownSample(vUv + rotated * span);
            }
        }
        hdrColor = sum / float(gridN * gridN);
    }

    vec3 result = applyTopDownToneMap(hdrColor);
    if (uLinearOutput == 0)
        result = pow(result, vec3(1.0 / 2.2));

    FragColor = vec4(result, 1.0);
}
";

    public const string SkyVertexShader = @"
#version 430 core

out vec2 vNdc;

void main()
{
    float x = float((gl_VertexID & 1) << 2) - 1.0;
    float y = float((gl_VertexID & 2) << 1) - 1.0;
    vNdc = vec2(x, y);
    gl_Position = vec4(x, y, 0.9999, 1.0);
}
";

    public const string SkyFragmentShader = @"
#version 430 core

in vec2 vNdc;

uniform mat4 uInvViewProj;
uniform vec3 uLightDir;
uniform int uToneMapping;
uniform int uLinearOutput;

out vec4 FragColor;

void main()
{
    vec4 nearWorld = uInvViewProj * vec4(vNdc, -1.0, 1.0);
    vec4 farWorld = uInvViewProj * vec4(vNdc, 1.0, 1.0);
    vec3 rd = normalize((farWorld.xyz / max(farWorld.w, 1e-6)) - (nearWorld.xyz / max(nearWorld.w, 1e-6)));

    float elev = clamp(rd.y * 0.5 + 0.5, 0.0, 1.0);
    float horizonFactor = pow(1.0 - abs(rd.y), 2.8);

    vec3 deepFloor = vec3(0.008, 0.010, 0.024);
    vec3 horizonBlue = vec3(0.055, 0.095, 0.195);
    vec3 zenithBlue = vec3(0.012, 0.022, 0.068);
    vec3 sky = mix(deepFloor, zenithBlue, smoothstep(0.32, 0.85, elev));
    sky += horizonBlue * horizonFactor * 0.62;

    float sunDot = max(dot(rd, normalize(uLightDir)), 0.0);
    sky += vec3(0.45, 0.34, 0.22) * pow(sunDot, 12.0) * 0.35;
    sky += vec3(1.00, 0.90, 0.72) * pow(sunDot, 96.0) * 0.45;

    if (uToneMapping == 1)
        sky = clamp((sky * (2.51 * sky + 0.03)) / (sky * (2.43 * sky + 0.59) + 0.14), 0.0, 1.0);
    else
        sky = sky / (sky + vec3(1.0));

    if (uLinearOutput == 0)
        sky = pow(sky, vec3(1.0 / 2.2));

    FragColor = vec4(sky, 1.0);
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

    public const string AccumulateAddFragmentShader = @"
#version 430 core

in vec2 vUv;

uniform sampler2D uSampleColor;

out vec4 FragColor;

void main()
{
    ivec2 coord = ivec2(gl_FragCoord.xy);
    vec3 sampleLin = texelFetch(uSampleColor, coord, 0).rgb;
    FragColor = vec4(sampleLin, 1.0);
}
";

    public const string AccumulateResolveFragmentShader = @"
#version 430 core

in vec2 vUv;

uniform sampler2D uAccumColor;
uniform int uSampleCount;

out vec4 FragColor;

void main()
{
    ivec2 coord = ivec2(gl_FragCoord.xy);
    vec3 sumLin = texelFetch(uAccumColor, coord, 0).rgb;
    vec3 avgLin = sumLin / float(max(uSampleCount, 1));
    vec3 encoded = pow(max(avgLin, vec3(0.0)), vec3(1.0 / 2.2));
    FragColor = vec4(encoded, 1.0);
}
";

    public static string BuildComputeShaderSource(FractalKind fractalKind, bool useF64) =>
        BuildComputeShaderSource(fractalKind, useF64 ? ComputePrecision.FP64 : ComputePrecision.FP32, enableAux: false);

    /// <param name="extendedRange">Selects the perturbation kernel for zooms beyond the range of squared doubles.</param>
    public static string BuildComputeShaderSource(FractalKind fractalKind, ComputePrecision precision, bool enableAux = false, bool extendedRange = false)
    {
        if (precision == ComputePrecision.Perturbation && PerturbationOrbit.Supports(fractalKind))
        {
            return $"#version 430 core\n#define ACTIVE_FRACTAL {(int)fractalKind}\n#define ENABLE_AUX 0\n" +
                   $"#define EXTENDED_RANGE {(extendedRange ? 1 : 0)}\n{PerturbationShader.Source}\n";
        }

        string template = precision switch
        {
            ComputePrecision.FP32 => ComputeShaderTemplateF32,
            ComputePrecision.DF64 => ComputeShaderTemplateDF64,
            _ => ComputeShaderTemplateF64
        };
        string auxBlock = enableAux ? ComputeShaderAuxBlock : string.Empty;
        string body = template.Replace("// __AUX_HELPERS__", auxBlock, StringComparison.Ordinal);
        return $"#version 430 core\n#define ACTIVE_FRACTAL {(int)fractalKind}\n#define ENABLE_AUX {(enableAux ? 1 : 0)}\n{body}";
    }

    private const string ComputeShaderAuxBlock = @"
layout(binding = 4, rgba8) writeonly uniform image2D uAuxImage;

struct AuxOrbitState {
    float dzx;
    float dzy;
    float dzLog2Scale;
    float trapMin;
    float stripeSum;
    float prevStripe;
    int auxSteps;
    int pad1;
};

layout(std430, binding = 5) buffer AuxOrbitStateBuffer {
    AuxOrbitState auxStates[];
};

uniform float uLog2PixelStep;

void updateAuxPre(float zxf, float zyf, inout float dzx, inout float dzy, inout float dzLog2Scale)
{
#if ACTIVE_FRACTAL == FRACTAL_JULIA
    float addOne = 0.0;
#else
    float addOne = (dzLog2Scale == 0.0) ? 1.0 : 0.0;
#endif

#if ACTIVE_FRACTAL == FRACTAL_BURNING_SHIP
    float bsSign = (zxf * zyf < 0.0) ? -1.0 : 1.0;
    float ndzx = 2.0 * (zxf * dzx - zyf * dzy) + addOne;
    float ndzy = 2.0 * bsSign * (zxf * dzy + zyf * dzx);
#elif ACTIVE_FRACTAL == FRACTAL_TRICORN
    float ndzx = 2.0 * (zxf * dzx - zyf * dzy) + addOne;
    float ndzy = -2.0 * (zxf * dzy + zyf * dzx);
#elif ACTIVE_FRACTAL == FRACTAL_CELTIC
    float celSign = ((zxf * zxf - zyf * zyf) < 0.0) ? -1.0 : 1.0;
    float ndzx = 2.0 * celSign * (zxf * dzx - zyf * dzy) + addOne;
    float ndzy = 2.0 * (zxf * dzy + zyf * dzx);
#else
    float ndzx = 2.0 * (zxf * dzx - zyf * dzy) + addOne;
    float ndzy = 2.0 * (zxf * dzy + zyf * dzx);
#endif

    dzx = ndzx;
    dzy = ndzy;
    float dz2 = dzx * dzx + dzy * dzy;
    if (dz2 > 1e16)
    {
        dzx *= 5.9604645e-8;
        dzy *= 5.9604645e-8;
        dzLog2Scale += 24.0;
    }
}

void updateAuxPost(float zxf, float zyf, inout float trapMin, inout float stripeSum, inout float prevStripe, inout int auxSteps)
{
    float dCross = min(abs(zxf), abs(zyf));
    float rLen = sqrt(zxf * zxf + zyf * zyf);
    float dCircle = abs(rLen - 1.0);
    trapMin = min(trapMin, min(dCross, dCircle * 0.85));
    float curStripe = (rLen > 1e-6) ? (0.5 + 0.5 * sin(3.0 * atan(zyf, zxf))) : 0.5;
    prevStripe = curStripe;
    stripeSum += curStripe;
    auxSteps++;
}

void storeAuxEscaped(
    ivec2 pixelCoords,
    float zn,
    float zxf,
    float zyf,
    float nu,
    float dzx,
    float dzy,
    float dzLog2Scale,
    float trapMin,
    float stripeSum,
    float prevStripe,
    int auxSteps)
{
    float log2Z = 0.5 * log2(max(zn, 1.0001));
    float log2LnZ = log2(max(log2Z * 0.69314718, 1e-6));
    float dz2 = max(dzx * dzx + dzy * dzy, 1e-30);
    float log2Dz = 0.5 * log2(dz2) + dzLog2Scale;
    float log2RelDist = (log2Z + log2LnZ - log2Dz) - uLog2PixelStep;
    float deRidge = clamp(1.0 / (1.0 + exp2(clamp(log2RelDist * 0.65, -12.0, 12.0))), 0.0, 1.0);
    float trapVal = clamp(exp(-trapMin * 2.8), 0.0, 1.0);
    float fracEsc = clamp(1.0 - nu, 0.0, 1.0);
    float avgNow = stripeSum / max(float(auxSteps), 1.0);
    float avgPrev = (auxSteps > 1) ? ((stripeSum - prevStripe) / float(auxSteps - 1)) : avgNow;
    float stripeVal = clamp(mix(avgPrev, avgNow, fracEsc), 0.0, 1.0);
    float angleVal = (abs(zxf) + abs(zyf) > 1e-6) ? fract(atan(zyf, zxf) / 6.2831853 + 1.0) : 0.0;
    imageStore(uAuxImage, pixelCoords, vec4(deRidge, trapVal, stripeVal, angleVal));
}

void storeAuxInterior(
    ivec2 pixelCoords,
    bool insideSet,
    float xf,
    float yf,
    float zxf,
    float zyf,
    float trapMin,
    float stripeSum,
    int auxSteps)
{
#if ACTIVE_FRACTAL == FRACTAL_MANDELBROT
    if (insideSet)
    {
        float bx = xf + 1.0;
        float bSq = bx * bx + yf * yf;
        if (bSq <= 0.0625)
        {
            float rBulb = clamp(sqrt(bSq) / 0.25, 0.0, 1.0);
            float phBulb = (abs(bx) + abs(yf) > 1e-6) ? fract(atan(yf, bx) / 6.2831853 + 1.0) : 0.0;
            float trapBulb = clamp(exp(-min(abs(bx), abs(yf)) * 6.0), 0.0, 1.0);
            float stripeBulb = 0.5 + 0.5 * sin(phBulb * 18.849556);
            imageStore(uAuxImage, pixelCoords, vec4(rBulb, trapBulb, stripeBulb, phBulb));
            return;
        }

        float ar = 1.0 - 4.0 * xf;
        float ai = -4.0 * yf;
        float mag = sqrt(ar * ar + ai * ai);
        float wr = sqrt(max(0.0, 0.5 * (mag + ar)));
        float wi = (ai < 0.0 ? -1.0 : 1.0) * sqrt(max(0.0, 0.5 * (mag - ar)));
        float mr = 1.0 - wr;
        float mi = -wi;
        float rCard = clamp(sqrt(mr * mr + mi * mi), 0.0, 1.0);
        float phCard = (abs(mr) + abs(mi) > 1e-6) ? fract(atan(mi, mr) / 6.2831853 + 1.0) : 0.0;
        float trapCard = clamp(exp(-min(abs(xf), abs(yf)) * 3.0), 0.0, 1.0);
        float stripeCard = 0.5 + 0.5 * sin(phCard * 18.849556);
        imageStore(uAuxImage, pixelCoords, vec4(rCard, trapCard, stripeCard, phCard));
        return;
    }
#endif
    float rFinal = clamp(sqrt(zxf * zxf + zyf * zyf) * 0.5, 0.0, 1.0);
    float trapFinal = clamp(exp(-trapMin * 2.5), 0.0, 1.0);
    float stripeFinal = clamp(stripeSum / max(float(auxSteps), 1.0), 0.0, 1.0);
    float phFinal = (abs(zxf) + abs(zyf) > 1e-6) ? fract(atan(zyf, zxf) / 6.2831853 + 1.0) : 0.0;
    imageStore(uAuxImage, pixelCoords, vec4(rFinal, trapFinal, stripeFinal, phFinal));
}
";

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

// __AUX_HELPERS__

#if ACTIVE_FRACTAL == FRACTAL_BURNING_SHIP
#define STEP_FORMULA zy = 2.0 * abs(zx * zy) + cy; zx = zx2 - zy2 + cx
#elif ACTIVE_FRACTAL == FRACTAL_TRICORN
#define STEP_FORMULA zy = -2.0 * zx * zy + cy; zx = zx2 - zy2 + cx
#elif ACTIVE_FRACTAL == FRACTAL_CELTIC
#define STEP_FORMULA zy = 2.0 * zx * zy + cy; zx = abs(zx2 - zy2) + cx
#else
#define STEP_FORMULA zy = 2.0 * zx * zy + cy; zx = zx2 - zy2 + cx
#endif

#if ENABLE_AUX
#define STEP_ORBIT updateAuxPre(zx, zy, dzx, dzy, dzLog2Scale); STEP_FORMULA; zx2 = zx * zx; zy2 = zy * zy; updateAuxPost(zx, zy, trapMin, stripeSum, prevStripe, auxSteps); iteration++
#else
#define STEP_ORBIT STEP_FORMULA; zx2 = zx * zx; zy2 = zy * zy; iteration++
#endif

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
#if ENABLE_AUX
        float dzx = 0.0;
        float dzy = 0.0;
        float dzLog2Scale = 0.0;
        float trapMin = 1e6;
        float stripeSum = 0.0;
        float prevStripe = 0.5;
        int auxSteps = 0;
#endif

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
#if ENABLE_AUX
                AuxOrbitState auxSt = auxStates[stateIdx];
                dzx = auxSt.dzx;
                dzy = auxSt.dzy;
                dzLog2Scale = auxSt.dzLog2Scale;
                trapMin = auxSt.trapMin;
                stripeSum = auxSt.stripeSum;
                prevStripe = auxSt.prevStripe;
                auxSteps = auxSt.auxSteps;
#endif
            }
        }
        else
        {
#if ACTIVE_FRACTAL == FRACTAL_JULIA
            zx = x0;
            zy = y0;
#if ENABLE_AUX
            dzx = 1.0;
#endif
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
#if ENABLE_AUX
                storeAuxEscaped(pixelCoords, zn, zx, zy, nu, dzx, dzy, dzLog2Scale, trapMin, stripeSum, prevStripe, auxSteps);
#endif

                uint uVal = floatBitsToUint(value);
                atomicMin(localMin, uVal);
                atomicMax(localMax, uVal);

                if (uPersistState != 0)
                    states[stateIdx].status = 1u;
            }
            else if (insideSet || iteration >= uMaxIterations)
            {
                imageStore(uOutputImage, pixelCoords, vec4(0.0));
#if ENABLE_AUX
                storeAuxInterior(pixelCoords, insideSet, x0, y0, zx, zy, trapMin, stripeSum, auxSteps);
#endif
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
#if ENABLE_AUX
                auxStates[stateIdx].dzx = dzx;
                auxStates[stateIdx].dzy = dzy;
                auxStates[stateIdx].dzLog2Scale = dzLog2Scale;
                auxStates[stateIdx].trapMin = trapMin;
                auxStates[stateIdx].stripeSum = stripeSum;
                auxStates[stateIdx].prevStripe = prevStripe;
                auxStates[stateIdx].auxSteps = auxSteps;
                auxStates[stateIdx].pad1 = 0;
#endif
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

// __AUX_HELPERS__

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

#if ENABLE_AUX
#define STEP_ORBIT updateAuxPre(zx.x, zy.x, dzx, dzy, dzLog2Scale); STEP_FORMULA; zx2 = df_sqr(zx); zy2 = df_sqr(zy); updateAuxPost(zx.x, zy.x, trapMin, stripeSum, prevStripe, auxSteps); iteration++
#else
#define STEP_ORBIT STEP_FORMULA; zx2 = df_sqr(zx); zy2 = df_sqr(zy); iteration++
#endif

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
#if ENABLE_AUX
        float dzx = 0.0;
        float dzy = 0.0;
        float dzLog2Scale = 0.0;
        float trapMin = 1e6;
        float stripeSum = 0.0;
        float prevStripe = 0.5;
        int auxSteps = 0;
#endif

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
#if ENABLE_AUX
                AuxOrbitState auxSt = auxStates[stateIdx];
                dzx = auxSt.dzx;
                dzy = auxSt.dzy;
                dzLog2Scale = auxSt.dzLog2Scale;
                trapMin = auxSt.trapMin;
                stripeSum = auxSt.stripeSum;
                prevStripe = auxSt.prevStripe;
                auxSteps = auxSt.auxSteps;
#endif
            }
        }
        else
        {
#if ACTIVE_FRACTAL == FRACTAL_JULIA
            zx = x0;
            zy = y0;
#if ENABLE_AUX
            dzx = 1.0;
#endif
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
#if ENABLE_AUX
                storeAuxEscaped(pixelCoords, zn, zx.x, zy.x, nu, dzx, dzy, dzLog2Scale, trapMin, stripeSum, prevStripe, auxSteps);
#endif

                uint uVal = floatBitsToUint(value);
                atomicMin(localMin, uVal);
                atomicMax(localMax, uVal);

                if (uPersistState != 0)
                    states[stateIdx].status = 1u;
            }
            else if (insideSet || iteration >= uMaxIterations)
            {
                imageStore(uOutputImage, pixelCoords, vec4(0.0));
#if ENABLE_AUX
                storeAuxInterior(pixelCoords, insideSet, x0.x, y0.x, zx.x, zy.x, trapMin, stripeSum, auxSteps);
#endif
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
#if ENABLE_AUX
                auxStates[stateIdx].dzx = dzx;
                auxStates[stateIdx].dzy = dzy;
                auxStates[stateIdx].dzLog2Scale = dzLog2Scale;
                auxStates[stateIdx].trapMin = trapMin;
                auxStates[stateIdx].stripeSum = stripeSum;
                auxStates[stateIdx].prevStripe = prevStripe;
                auxStates[stateIdx].auxSteps = auxSteps;
                auxStates[stateIdx].pad1 = 0;
#endif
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

// __AUX_HELPERS__

#if ACTIVE_FRACTAL == FRACTAL_BURNING_SHIP
#define STEP_FORMULA zy = 2.0 * abs(zx * zy) + cy; zx = zx2 - zy2 + cx
#elif ACTIVE_FRACTAL == FRACTAL_TRICORN
#define STEP_FORMULA zy = -2.0 * zx * zy + cy; zx = zx2 - zy2 + cx
#elif ACTIVE_FRACTAL == FRACTAL_CELTIC
#define STEP_FORMULA zy = 2.0 * zx * zy + cy; zx = abs(zx2 - zy2) + cx
#else
#define STEP_FORMULA zy = 2.0 * zx * zy + cy; zx = zx2 - zy2 + cx
#endif

#if ENABLE_AUX
#define STEP_ORBIT updateAuxPre(float(zx), float(zy), dzx, dzy, dzLog2Scale); STEP_FORMULA; zx2 = zx * zx; zy2 = zy * zy; updateAuxPost(float(zx), float(zy), trapMin, stripeSum, prevStripe, auxSteps); iteration++
#else
#define STEP_ORBIT STEP_FORMULA; zx2 = zx * zx; zy2 = zy * zy; iteration++
#endif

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
#if ENABLE_AUX
        float dzx = 0.0;
        float dzy = 0.0;
        float dzLog2Scale = 0.0;
        float trapMin = 1e6;
        float stripeSum = 0.0;
        float prevStripe = 0.5;
        int auxSteps = 0;
#endif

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
#if ENABLE_AUX
                AuxOrbitState auxSt = auxStates[stateIdx];
                dzx = auxSt.dzx;
                dzy = auxSt.dzy;
                dzLog2Scale = auxSt.dzLog2Scale;
                trapMin = auxSt.trapMin;
                stripeSum = auxSt.stripeSum;
                prevStripe = auxSt.prevStripe;
                auxSteps = auxSt.auxSteps;
#endif
            }
        }
        else
        {
#if ACTIVE_FRACTAL == FRACTAL_JULIA
            zx = x0;
            zy = y0;
#if ENABLE_AUX
            dzx = 1.0;
#endif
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
#if ENABLE_AUX
                storeAuxEscaped(pixelCoords, float(zn), float(zx), float(zy), float(nu), dzx, dzy, dzLog2Scale, trapMin, stripeSum, prevStripe, auxSteps);
#endif

                uint uVal = floatBitsToUint(value);
                atomicMin(localMin, uVal);
                atomicMax(localMax, uVal);

                if (uPersistState != 0)
                    states[stateIdx].status = 1u;
            }
            else if (insideSet || iteration >= uMaxIterations)
            {
                imageStore(uOutputImage, pixelCoords, vec4(0.0));
#if ENABLE_AUX
                storeAuxInterior(pixelCoords, insideSet, float(x0), float(y0), float(zx), float(zy), trapMin, stripeSum, auxSteps);
#endif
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
#if ENABLE_AUX
                auxStates[stateIdx].dzx = dzx;
                auxStates[stateIdx].dzy = dzy;
                auxStates[stateIdx].dzLog2Scale = dzLog2Scale;
                auxStates[stateIdx].trapMin = trapMin;
                auxStates[stateIdx].stripeSum = stripeSum;
                auxStates[stateIdx].prevStripe = prevStripe;
                auxStates[stateIdx].auxSteps = auxSteps;
                auxStates[stateIdx].pad1 = 0;
#endif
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
