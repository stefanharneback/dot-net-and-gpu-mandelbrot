using System.Numerics;

namespace MandelbrotGpu;

public enum ColoringMode
{
    Classic = 0,
    DistanceGlow = 1,
    OrbitTrap = 2,
    StripeAverage = 3,
    Combined = 4
}

public enum InteriorColorMode
{
    Black = 0,
    DeepGlass = 1,
    CyclePhase = 2
}

public enum ToneMappingMode
{
    Reinhard = 0,
    AcesFilmic = 1
}

public enum HeightSourceMode
{
    SmoothIterations = 0,
    DistanceEstimate = 1,
    Blended = 2
}

public enum SurfaceMaterialMode
{
    Standard = 0,
    MetallicSlope = 1
}

public enum TopDownSuperSampleMode
{
    Off1x = 1,
    Grid2x2 = 2,
    Grid4x4 = 4
}

/// <summary>
/// Selectable visual, coloring, lighting, surface, and real-time anti-aliasing settings.
/// Default values preserve the legacy rendering output and zero auxiliary compute overhead.
/// </summary>
public sealed record VisualSettings(
    ColoringMode ColoringMode = ColoringMode.Classic,
    InteriorColorMode InteriorMode = InteriorColorMode.Black,
    ToneMappingMode ToneMapping = ToneMappingMode.Reinhard,
    float PaletteCyclesMultiplier = 1.0f,
    float PalettePhase = 0.0f,
    bool PaletteAnimate = false,
    HeightSourceMode HeightSource = HeightSourceMode.SmoothIterations,
    float HeightCurvePower = 1.0f,
    float LightAzimuthDegrees = VisualSettings.DefaultLightAzimuthDegrees,
    float LightElevationDegrees = VisualSettings.DefaultLightElevationDegrees,
    bool HeightShadowsEnabled = false,
    SurfaceMaterialMode SurfaceMaterial = SurfaceMaterialMode.Standard,
    float WaterLevel = 0.0f,
    bool SkyGradientEnabled = false,
    TopDownSuperSampleMode TopDownSuperSample = TopDownSuperSampleMode.Off1x,
    bool AntiSparkleEnabled = false,
    bool ProgressiveAAEnabled = false)
{
    // Matches atan2(0.3, 0.5) and asin(1.0 / sqrt(1.34)) so default light direction equals normalize(0.5, 1.0, 0.3).
    public const float DefaultLightAzimuthDegrees = 30.963757f;
    public const float DefaultLightElevationDegrees = 59.743563f;

    public const float MinPaletteCyclesMultiplier = 0.25f;
    public const float MaxPaletteCyclesMultiplier = 4.0f;
    public const float MinHeightCurvePower = 0.35f;
    public const float MaxHeightCurvePower = 2.5f;
    public const float MinLightAzimuthDegrees = -180f;
    public const float MaxLightAzimuthDegrees = 180f;
    public const float MinLightElevationDegrees = 8f;
    public const float MaxLightElevationDegrees = 88f;
    public const float MinWaterLevel = 0.0f;
    public const float MaxWaterLevel = 0.6f;

    public static VisualSettings Default { get; } = new();

    public bool RequiresAuxiliaryChannel =>
        ColoringMode != ColoringMode.Classic ||
        InteriorMode != InteriorColorMode.Black ||
        HeightSource != HeightSourceMode.SmoothIterations;

    public Vector3 GetLightDirection()
    {
        float azDeg = float.IsFinite(LightAzimuthDegrees)
            ? Math.Clamp(LightAzimuthDegrees, MinLightAzimuthDegrees, MaxLightAzimuthDegrees)
            : DefaultLightAzimuthDegrees;
        float elDeg = float.IsFinite(LightElevationDegrees)
            ? Math.Clamp(LightElevationDegrees, MinLightElevationDegrees, MaxLightElevationDegrees)
            : DefaultLightElevationDegrees;

        float azRad = azDeg * (MathF.PI / 180f);
        float elRad = elDeg * (MathF.PI / 180f);
        float cosEl = MathF.Cos(elRad);
        return Vector3.Normalize(new Vector3(
            cosEl * MathF.Cos(azRad),
            MathF.Sin(elRad),
            cosEl * MathF.Sin(azRad)));
    }

    public VisualSettings Sanitized()
    {
        ColoringMode coloring = Enum.IsDefined(ColoringMode) ? ColoringMode : ColoringMode.Classic;
        InteriorColorMode interior = Enum.IsDefined(InteriorMode) ? InteriorMode : InteriorColorMode.Black;
        ToneMappingMode toneMap = Enum.IsDefined(ToneMapping) ? ToneMapping : ToneMappingMode.Reinhard;
        HeightSourceMode heightSource = Enum.IsDefined(HeightSource) ? HeightSource : HeightSourceMode.SmoothIterations;
        SurfaceMaterialMode material = Enum.IsDefined(SurfaceMaterial) ? SurfaceMaterial : SurfaceMaterialMode.Standard;
        TopDownSuperSampleMode topDownSs = Enum.IsDefined(TopDownSuperSample) ? TopDownSuperSample : TopDownSuperSampleMode.Off1x;

        float cyclesMult = float.IsFinite(PaletteCyclesMultiplier)
            ? Math.Clamp(PaletteCyclesMultiplier, MinPaletteCyclesMultiplier, MaxPaletteCyclesMultiplier)
            : 1.0f;

        float phase = float.IsFinite(PalettePhase)
            ? PalettePhase - MathF.Floor(PalettePhase)
            : 0.0f;
        if (phase < 0f || phase >= 1f)
            phase = 0f;

        float heightPower = float.IsFinite(HeightCurvePower)
            ? Math.Clamp(HeightCurvePower, MinHeightCurvePower, MaxHeightCurvePower)
            : 1.0f;

        float lightAz = float.IsFinite(LightAzimuthDegrees)
            ? Math.Clamp(LightAzimuthDegrees, MinLightAzimuthDegrees, MaxLightAzimuthDegrees)
            : DefaultLightAzimuthDegrees;

        float lightEl = float.IsFinite(LightElevationDegrees)
            ? Math.Clamp(LightElevationDegrees, MinLightElevationDegrees, MaxLightElevationDegrees)
            : DefaultLightElevationDegrees;

        float waterLevel = float.IsFinite(WaterLevel)
            ? Math.Clamp(WaterLevel, MinWaterLevel, MaxWaterLevel)
            : 0.0f;

        return new VisualSettings(
            coloring,
            interior,
            toneMap,
            cyclesMult,
            phase,
            PaletteAnimate,
            heightSource,
            heightPower,
            lightAz,
            lightEl,
            HeightShadowsEnabled,
            material,
            waterLevel,
            SkyGradientEnabled,
            topDownSs,
            AntiSparkleEnabled,
            ProgressiveAAEnabled);
    }
}
