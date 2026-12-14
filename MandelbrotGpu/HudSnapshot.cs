namespace MandelbrotGpu;

/// <summary>
/// Immutable thread-safe snapshot of runtime state published by the render thread for WPF HUD windows.
/// </summary>
public sealed record HudSnapshot(
    double CenterX,
    double CenterY,
    double Zoom,
    string FractalName,
    string PresetName,
    string FractalParameterSummary,
    float FPS,
    string PrecisionStatus,
    PrecisionMode PrecisionMode,
    PrecisionLimitStatus PrecisionLimit,
    int MaxIterations,
    bool AutoIterationsEnabled,
    string PaletteName,
    float HeightScale,
    PerformanceSettings PerformanceSettings,
    int ComputeResolution,
    int RenderMeshResolution,
    bool AdaptiveResolutionEnabled,
    bool WireframeMode,
    bool GridVisible,
    string CameraViewMode,
    PerformanceMetrics Metrics,
    bool IsComputing,
    float ComputeProgress,
    bool IsShowingPreview,
    string LastNotification);
