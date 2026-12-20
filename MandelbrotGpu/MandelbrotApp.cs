using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.OpenGL;
using Silk.NET.Windowing;

namespace MandelbrotGpu;

/// <summary>
/// Main application class: creates a window, manages OpenGL rendering,
/// handles input, and orchestrates GPU fractal computation + 3D visualization.
/// </summary>
public sealed class MandelbrotApp : IDisposable
{
    private const int MaxWindowMsaaSamples = 4;
    private const int RequiredOpenGlMajorVersion = 4;
    private const int RequiredOpenGlMinorVersion = 3;
    private const int RequiredVertexShaderStorageBlocks = 1;

    private readonly ResolutionTier[] _resolutionTiers =
    [
        new(512, 384),
        new(768, 512),
        new(1024, 768),
        new(1536, 1024),
        new(2048, 1536),
        new(3072, 2048),
        new(4096, 2048)
    ];

    private readonly FractalDefinition[] _fractalDefinitions = FractalCatalog.Definitions;
    private readonly IterationController _iterationController;
    private readonly Camera _camera = new();
    private readonly ConcurrentQueue<AppCommand> _pendingCommands = new();
    private readonly ConcurrentQueue<Action<MandelbrotApp>> _pendingUiActions = new();
    private readonly string[] _paletteNames = ColorPalette.PaletteNames;
    private readonly string[] _fractalNames;
    private readonly string[] _resolutionTierLabels;
    private readonly object _hudWindowLock = new();

    private IWindow _window = null!;
    private GL _gl = null!;
    private IInputContext _input = null!;
    private MandelbrotCompute _compute = null!;
    private HeightFieldRenderer _terrainRenderer = null!;

    private uint _terrainShaderProgram;
    private uint _topDownShaderProgram;
    private uint _skyShaderProgram;
    private uint _gridShaderProgram;
    private uint _gridVao;
    private uint _gridVbo;
    private int _gridVertexCount;
    private int _gridViewProjectionLocation;
    private int _gridLinearOutputLocation;
    private SupersampledCaptureTarget? _supersampledCapture;
    private ProgressiveAccumulationTarget? _progressiveTarget;
    private AccumulationStateKey _lastAccumKey;

    private PerformanceSettings _performanceSettings;
    private VisualSettings _visualSettings = VisualSettings.Default;
    private int _resolutionTierIndex;
    private readonly AsyncMetricsTracker _metricsTracker = new();
    private readonly List<CompletedGpuTiming> _completedGpuTimings = new();
    private GpuTimerQueryPool? _timerQueries;
    private HeightFieldFrame? _currentFrame;

    private float[] _palette = null!;
    private int _currentPalette;
    private float _paletteCycles = ColorPalette.GetPaletteCycles(0);
    private bool _needsRecompute = true;
    private bool _paletteDirty = true;
    private bool _wireframeMode;

    private readonly record struct PendingTerrainPick(Vector2 MousePos, double ZoomFactor);

    private readonly record struct AccumulationStateKey(
        int FbWidth,
        int FbHeight,
        ulong JobId,
        uint TextureHandle,
        uint AuxTextureHandle,
        bool IsPreview,
        Vector3 CameraPosition,
        Vector3 CameraTarget,
        float Azimuth,
        float Elevation,
        float Distance,
        bool IsTopDown,
        float HeightScale,
        int PaletteIndex,
        ShadingMode ShadingMode,
        bool ShowGrid,
        bool WireframeMode,
        VisualSettings VisualSettings);

    private bool _leftMouseDown;
    private bool _middleMouseDown;
    private bool _rightMouseDown;
    private float _leftDragDistance;
    private float _rightDragDistance;
    private long _lastQuickClickTimestamp;
    private Vector2 _lastQuickClickPos;
    private PendingTerrainPick? _pendingTerrainPick;
    private readonly HashSet<Key> _heldNavKeys = new();
    // Physical keys that zoom with the active keyboard layout, learned when they are pressed.
    private readonly Dictionary<Key, int> _zoomKeys = new();
    private readonly HashSet<Key> _pendingNavTaps = new();
    private Vector2 _lastMousePos;

    private float _fps;
    private int _frameCount;
    private double _fpsTimer;

    private StartupLayout _startupLayout;
    private SettingsHUD? _settingsHud;
    private StatusHUD? _statusHud;
    private Application? _hudApplication;
    private Thread? _hudThread;
    private volatile bool _isHudStarting;
    private volatile bool _isClosing;
    private string _glVendor = "Unavailable";
    private string _glRenderer = "Unavailable";
    private string _glVersion = "Unavailable";
    private int _glVersionMajor;
    private int _glVersionMinor;
    private int _maxVertexShaderStorageBlocks;
    private InputSource _lastInputSource = InputSource.MainWindow;
    private string _lastCommandKey = "None";
    private string _lastGlError = "NoError";
    private string _lastGraphicsResetStatus = "NotChecked";
    private bool _wroteDispatchBreadcrumb;
    private bool _hasActiveDispatchBreadcrumb;
    private bool _finalizedDispatchBreadcrumb;
    private long _dispatchBreadcrumbStaleSince;
    private const double DispatchBreadcrumbRefreshMs = 500.0;
    private bool _checkedInitialGlHealth;
    private HudSnapshot _hudSnapshot;
    private long _lastActivityTimestamp = Stopwatch.GetTimestamp();
    private bool _activeRecomputeHeavy;
    private bool _hardInvalidationPending;
    private bool _screenshotPending;
    private bool _screenshotSupersampled;
    private int _bookmarkCycleIndex = -1;
    private string _lastNotification = "Ready";
    private bool _ownsWindowResources = true;
    private readonly HashSet<Key> _syntheticHeldNavKeys = new();

    internal string? BookmarkFilePathOverride { get; set; }

    internal string? ScreenshotOutputDirectoryOverride { get; set; }

    internal string? DispatchBreadcrumbPathOverride { get; set; }

    internal int DispatchBreadcrumbWriteCount { get; private set; }

    // Tests set this to emulate a keyboard layout.
    internal Func<int, int>? VirtualKeyFromScanCodeOverride { get; init; }

    internal bool DetectedInterruptedPreviousRun { get; private set; }

    internal string? InterruptedDispatchBreadcrumbPath { get; private set; }

    internal int? SupersampledMaxDimensionOverride { get; set; }

    internal string? LastScreenshotPngPath { get; private set; }

    internal string? LastScreenshotMetadataPath { get; private set; }

    internal double LastScreenshotCaptureMs { get; private set; }

    internal long LastScreenshotAllocatedGpuBytes { get; private set; }

    internal bool LastScreenshotSupersampled { get; private set; }

    internal SupersampleCapturePlan LastScreenshotPlan { get; private set; }

    internal string LastNotification => _lastNotification;

    internal int SupersampledAllocationGeneration => _supersampledCapture?.AllocationGeneration ?? 0;

    internal VisualSettings CurrentVisualSettings => _visualSettings;

    internal int ProgressiveSampleCount =>
        _visualSettings.ProgressiveAAEnabled ? (_progressiveTarget?.SampleCount ?? 0) : 0;

    internal void EnqueueUiAction(Action<MandelbrotApp> action)
    {
        if (_isClosing || action == null)
            return;

        _pendingUiActions.Enqueue(action);
    }

    internal void SetFractalByIndex(int fractalIndex)
    {
        MarkInteractionActivity();
        ApplyFractalDefinition(fractalIndex, logToConsole: false);
        _progressiveTarget?.Reset();
        PublishHudSnapshot();
    }

    internal void ApplyPresetByIndex(int presetIndex)
    {
        MarkInteractionActivity();
        if (_iterationController.ApplyPreset(presetIndex))
        {
            SyncComputeFromController();
            MarkDirty(preservePreset: true);
            _progressiveTarget?.Reset();
            PublishHudSnapshot();
        }
    }

    internal void SetPrecisionMode(PrecisionMode mode)
    {
        PrecisionMode target = Enum.IsDefined(mode) ? mode : PrecisionMode.Auto;
        if (_compute != null && _compute.CurrentPrecisionMode == target)
            return;

        MarkInteractionActivity();
        if (_compute != null)
        {
            _compute.CurrentPrecisionMode = target;
            MarkDirty();
        }

        PublishHudSnapshot();
    }

    internal void SetResolutionTierIndex(int tierIndex)
    {
        int clamped = Math.Clamp(tierIndex, 0, _resolutionTiers.Length - 1);
        MarkInteractionActivity();
        if (_performanceSettings.AdaptiveResolutionEnabled)
            _performanceSettings = _performanceSettings with { AdaptiveResolutionEnabled = false };

        ApplyResolutionTier(clamped);
        _progressiveTarget?.Reset();
        PublishHudSnapshot();
    }

    internal void SetAdaptiveResolutionEnabled(bool enabled)
    {
        if (_performanceSettings.AdaptiveResolutionEnabled == enabled)
            return;

        MarkInteractionActivity();
        SetAdaptiveResolution(enabled);
        PublishHudSnapshot();
    }

    internal void SetAutoIterationsEnabled(bool enabled)
    {
        MarkInteractionActivity();
        if (_iterationController.SetAutoIterationsEnabled(enabled))
        {
            SyncComputeFromController();
            if (enabled)
                MarkDirty(preservePreset: true);
        }

        PublishHudSnapshot();
    }

    internal void SetMaxIterationsManual(int iterations)
    {
        MarkInteractionActivity();
        if (_iterationController.SetManualIterations(iterations))
        {
            SyncComputeFromController();
            MarkDirty(preservePreset: false);
        }

        PublishHudSnapshot();
    }

    internal void StepIterations(bool increase)
    {
        MarkInteractionActivity();
        _iterationController.AdjustManualIterations(increase);
        SyncComputeFromController();
        MarkDirty(preservePreset: false);
        PublishHudSnapshot();
    }

    internal void SetViewTopDown(bool topDown)
    {
        if (_camera.IsTopDownMode == topDown)
            return;

        MarkInteractionActivity();
        _camera.SetTopDownMode(topDown);
        _progressiveTarget?.Reset();
        PublishHudSnapshot();
    }

    internal void SetShadingMode(ShadingMode mode)
    {
        ShadingMode target = Enum.IsDefined(mode) ? mode : ShadingMode.Full;
        if (_performanceSettings.ShadingMode == target)
            return;

        MarkInteractionActivity();
        _performanceSettings = _performanceSettings with { ShadingMode = target };
        _progressiveTarget?.Reset();
        PublishHudSnapshot();
    }

    internal void SetPaletteIndex(int paletteIndex)
    {
        int safePalette = ColorPalette.NormalizePaletteIndex(paletteIndex);
        if (safePalette == _currentPalette)
            return;

        MarkInteractionActivity();
        _currentPalette = safePalette;
        _palette = ColorPalette.GeneratePalette(_currentPalette);
        _paletteCycles = ColorPalette.GetPaletteCycles(_currentPalette);
        _paletteDirty = true;
        _progressiveTarget?.Reset();
        PublishHudSnapshot();
    }

    internal void SetHeightScale(float heightScale)
    {
        MarkInteractionActivity();
        if (_iterationController.SetHeightScale(heightScale))
        {
            _progressiveTarget?.Reset();
            PublishHudSnapshot();
        }
    }

    internal void SetWireframeEnabled(bool enabled)
    {
        if (_wireframeMode == enabled)
            return;

        MarkInteractionActivity();
        _wireframeMode = enabled;
        _progressiveTarget?.Reset();
        PublishHudSnapshot();
    }

    internal void SetGridVisible(bool visible)
    {
        if (_performanceSettings.ShowGrid == visible)
            return;

        MarkInteractionActivity();
        _performanceSettings = _performanceSettings with { ShowGrid = visible };
        _progressiveTarget?.Reset();
        PublishHudSnapshot();
    }

    internal void SetJuliaAnimationEnabled(bool enabled)
    {
        MarkInteractionActivity();
        if (_iterationController.SetJuliaAnimationEnabled(enabled) && _iterationController.JuliaAnimationEnabled)
            MarkDirty(preservePreset: false);

        PublishHudSnapshot();
    }

    internal void TriggerCycleJuliaSeed()
    {
        MarkInteractionActivity();
        if (_iterationController.CurrentFractal.UsesJuliaConstant)
            _iterationController.CycleJuliaConstant();
        else
            _iterationController.JumpToJuliaFromCenter();

        SyncComputeFromController();
        MarkDirty(preservePreset: false);
        PublishHudSnapshot();
    }

    internal void TriggerResetView()
    {
        MarkInteractionActivity();
        _iterationController.ResetView();
        SyncComputeFromController();
        MarkDirty(preservePreset: true);
        _progressiveTarget?.Reset();
        PublishHudSnapshot();
    }

    internal void TriggerScreenshot(bool supersampled)
    {
        MarkInteractionActivity();
        _screenshotPending = true;
        _screenshotSupersampled = supersampled;
        string modeLabel = supersampled ? "supersampled PNG" : "PNG screenshot";
        _lastNotification = (_compute?.HasPendingCompute ?? false)
            ? $"{modeLabel} queued (waiting for compute)..."
            : $"Capturing {modeLabel}...";
        PublishHudSnapshot();
    }

    internal void TriggerSaveBookmark()
    {
        MarkInteractionActivity();
        SaveCurrentBookmark();
        PublishHudSnapshot();
    }

    internal void TriggerLoadNextBookmark()
    {
        MarkInteractionActivity();
        LoadNextBookmark();
        PublishHudSnapshot();
    }

    internal void SetVisualSettings(VisualSettings settings)
    {
        VisualSettings sanitized = (settings ?? VisualSettings.Default).Sanitized();
        if (sanitized.Equals(_visualSettings))
            return;

        bool prevAux = _visualSettings.RequiresAuxiliaryChannel;
        bool nextAux = sanitized.RequiresAuxiliaryChannel;
        _visualSettings = sanitized;
        _progressiveTarget?.Reset();

        if (_compute != null)
        {
            bool alreadyComputingAux = _compute.HasPendingCompute && prevAux;
            _compute.EnableAuxiliaryFeatures = nextAux;
            // Perturbation has no auxiliary data, so a new render would give the same image.
            bool canProduceAux = _compute.ActivePrecision != ComputePrecision.Perturbation;
            if (nextAux && canProduceAux && _currentFrame is not { AuxTextureHandle: not 0 } && !alreadyComputingAux)
                MarkDirty(preservePreset: true);
        }

        PublishHudSnapshot();
    }

    internal void ResetVisualSettings() => SetVisualSettings(VisualSettings.Default);

    public MandelbrotApp()
    {
        _iterationController = new IterationController(_fractalDefinitions);
        _fractalNames = _fractalDefinitions.Select(static d => d.DisplayName).ToArray();
        _resolutionTierLabels = _resolutionTiers.Select(static t => $"{t.ComputeResolution} / {t.RenderMeshResolution}").ToArray();
        _performanceSettings = PerformanceSettings.Create(PerformanceProfile.Latency);
        _resolutionTierIndex = GetDefaultTierIndex(_performanceSettings.Profile);
        _hudSnapshot = BuildHudSnapshot();
    }

    public IReadOnlyList<string> FractalNames => _fractalNames;

    public IReadOnlyList<string> PaletteNames => _paletteNames;

    public IReadOnlyList<string> ResolutionTierLabels => _resolutionTierLabels;

    public IReadOnlyList<string> GetPresetNamesForFractal(int fractalIndex)
    {
        int safeIdx = ((fractalIndex % _fractalDefinitions.Length) + _fractalDefinitions.Length) % _fractalDefinitions.Length;
        var presets = _fractalDefinitions[safeIdx].Presets;
        var labels = new string[presets.Count];
        for (int i = 0; i < presets.Count; i++)
            labels[i] = $"{i + 1}. {presets[i].Name}";
        return labels;
    }

    public PerformanceSettings CurrentPerformanceSettings => _performanceSettings;

    public PerformanceMetrics LatestPerformanceMetrics => _metricsTracker.Latest;

    public bool AdaptiveResolutionEnabled => _performanceSettings.AdaptiveResolutionEnabled;

    public FractalDefinition CurrentFractal => _iterationController.CurrentFractal;

    public string CurrentFractalName => CurrentFractal.DisplayName;

    public string CurrentFractalParameterSummary => _iterationController.CurrentParameterSummary;

    public string CurrentPresetName => _iterationController.PresetIndex is int presetIndex &&
        presetIndex >= 0 &&
        presetIndex < CurrentFractal.Presets.Count
        ? GetPresetLabel(presetIndex)
        : "Custom view";

    public string CurrentPaletteName => _paletteNames[_currentPalette];

    internal int CurrentPaletteIndex => _currentPalette;

    public int ComputeResolution => _compute?.Width ?? _performanceSettings.ComputeResolution;

    public float HeightScale => _iterationController.HeightScale;

    public float FPS => _fps;

    public int RenderMeshResolution => _terrainRenderer?.RenderMeshResolution ?? _performanceSettings.RenderMeshResolution;

    public bool GridVisible => _performanceSettings.ShowGrid;

    public bool WireframeMode => _wireframeMode;

    public bool AutoIterationsEnabled => _iterationController.AutoIterationsEnabled;

    public PrecisionMode CurrentPrecisionMode => _compute?.CurrentPrecisionMode ?? PrecisionMode.Auto;

    // While a render is pending, the status belongs to the image on screen. A settled image uses the live status,
    // because a visual setting can change it without a new render.
    public string CurrentPrecisionStatus =>
        _currentFrame is { } frame && (_needsRecompute || _compute.HasPendingCompute)
            ? frame.PrecisionMode
            : _compute?.PrecisionStatus ?? PrecisionMode.Auto.ToString();

    public PrecisionLimitStatus CurrentPrecisionLimit => _compute?.CurrentPrecisionLimit ??
        MandelbrotCompute.EvaluatePrecisionLimit(
            ComputeResolution,
            ComputeResolution,
            _iterationController.CenterX,
            _iterationController.CenterY,
            _iterationController.Zoom,
            MandelbrotCompute.ResolvePrecision(
                ComputeResolution,
                ComputeResolution,
                _iterationController.CenterX,
                _iterationController.CenterY,
                _iterationController.Zoom,
                CurrentPrecisionMode));

    internal event Action<DrawSubmissionRecord>? DrawSubmitted;

    internal event Action<CompletedGpuTiming>? RawGpuTimingPolled;

    internal int PendingGpuTimerQueryCount => _timerQueries?.PendingQueryCount ?? 0;

    internal HeightFieldFrame? CurrentDisplayedFrame => _currentFrame;

    internal int LiveComputeSurfaceCount => _compute?.LiveSurfaceCount ?? 0;

    internal Camera ActiveCamera => _camera;

    internal int LastSubmittedTriangleCount => _terrainRenderer?.LastSubmittedTriangleCount ?? 0;

    internal bool LastRenderUsed2DPlane => _terrainRenderer?.LastRenderUsed2DPlane ?? false;

    internal int CachedRenderMeshCount => _terrainRenderer?.CachedMeshCount ?? 0;

    internal (int TileCount, int PassesPerTile) LastDispatchShape =>
        (_compute?.LastTileCount ?? 0, _compute?.LastPassesPerTile ?? 0);

    internal void QueueTestTerrainPick(Vector2 mousePos, double zoomFactor = 1.0) =>
        _pendingTerrainPick = new PendingTerrainPick(mousePos, zoomFactor);

    internal void TriggerTestResize(int width, int height)
    {
        if (_window != null)
        {
            _window.Size = new Vector2D<int>(width, height);
            _window.DoEvents();
        }
        OnResize(new Vector2D<int>(width, height));
    }

    internal void SetSyntheticHeldKey(Key key, bool held)
    {
        if (held)
            _syntheticHeldNavKeys.Add(key);
        else
            _syntheticHeldNavKeys.Remove(key);
    }

    internal void ClearSyntheticHeldKeys() => _syntheticHeldNavKeys.Clear();

    internal void DispatchTestCommand(Key key, bool shift = false) =>
        HandleCommand(new AppCommand(key, shift, InputSource.MainWindow));

    internal void StepHeadlessFrame(double deltaTime, bool render = true)
    {
        OnUpdate(deltaTime);
        if (render)
            OnRender(deltaTime);
    }

    internal void PollHeadlessTimersOnly()
    {
        if (_timerQueries == null)
            return;

        _timerQueries.PollCompleted(_completedGpuTimings);
        foreach (CompletedGpuTiming timing in _completedGpuTimings)
        {
            RawGpuTimingPolled?.Invoke(timing);
            _metricsTracker.ApplyGpuTiming(timing);
        }
    }

    internal void RenderHeadlessOnly(double deltaTime) => OnRender(deltaTime);

    public HudSnapshot GetHudSnapshot() => Volatile.Read(ref _hudSnapshot);

    private void PublishHudSnapshot()
    {
        Volatile.Write(ref _hudSnapshot, BuildHudSnapshot());
    }

    private HudSnapshot BuildHudSnapshot()
    {
        return new HudSnapshot(
            _compute?.CenterX ?? _iterationController.CenterX,
            _compute?.CenterY ?? _iterationController.CenterY,
            _compute?.Zoom ?? _iterationController.Zoom,
            CurrentFractalName,
            CurrentPresetName,
            CurrentFractalParameterSummary,
            _fps,
            CurrentPrecisionStatus,
            CurrentPrecisionMode,
            CurrentPrecisionLimit,
            _compute?.MaxIterations ?? _iterationController.MaxIterations,
            _iterationController.AutoIterationsEnabled,
            CurrentPaletteName,
            _iterationController.HeightScale,
            _performanceSettings,
            ComputeResolution,
            RenderMeshResolution,
            AdaptiveResolutionEnabled,
            _wireframeMode,
            GridVisible,
            _camera.IsTopDownMode ? "2D Top-Down" : "3D Orbit",
            _metricsTracker.Latest,
            _compute?.HasPendingCompute ?? false,
            _compute?.ComputeProgress ?? 1f,
            _currentFrame?.IsPreview ?? false,
            _lastNotification,
            _iterationController.FractalIndex,
            _iterationController.PresetIndex ?? -1,
            _currentPalette,
            _resolutionTierIndex,
            _iterationController.JuliaAnimationEnabled,
            _visualSettings,
            _currentFrame is { AuxTextureHandle: not 0 },
            ProgressiveSampleCount,
            ProgressiveAccumulationTarget.MaxSamples,
            _iterationController.ExactZoomLabel,
            _iterationController.ExactCenterLabel);
    }

    private void MarkInteractionActivity()
    {
        Volatile.Write(ref _lastActivityTimestamp, Stopwatch.GetTimestamp());
    }

    public string BuildDiagnosticSnapshot()
    {
        var builder = new StringBuilder();
        builder.AppendLine($"GL vendor: {_glVendor}");
        builder.AppendLine($"GL renderer: {_glRenderer}");
        builder.AppendLine($"GL version: {_glVersion}");
        builder.AppendLine($"GL version parsed: {_glVersionMajor}.{_glVersionMinor}");
        builder.AppendLine($"Max vertex shader storage blocks: {_maxVertexShaderStorageBlocks}");
        builder.AppendLine($"Current fractal: {CurrentFractalName}");
        builder.AppendLine($"Current preset: {CurrentPresetName}");
        builder.AppendLine($"Fractal parameter: {CurrentFractalParameterSummary}");
        builder.AppendLine($"Performance profile: {_performanceSettings.Profile}");
        builder.AppendLine($"Palette: {CurrentPaletteName}");
        builder.AppendLine($"Height scale: {HeightScale:F2}");
        builder.AppendLine($"Precision mode: {CurrentPrecisionMode}");
        builder.AppendLine($"Precision status: {CurrentPrecisionStatus}");
        builder.AppendLine($"Precision headroom: {CurrentPrecisionLimit.Message} ({CurrentPrecisionLimit.Level})");
        builder.AppendLine($"View mode: {(_camera.IsTopDownMode ? "2D Top-Down" : "3D Orbit")}");
        builder.AppendLine($"Compute resolution: {(_compute != null ? $"{_compute.Width} x {_compute.Height}" : "not initialized")}");
        builder.AppendLine($"Render resolution: {RenderMeshResolution} x {RenderMeshResolution}");
        builder.AppendLine($"Iterations: {(_compute != null ? _compute.MaxIterations.ToString("N0") : "not initialized")}");
        builder.AppendLine($"Auto iterations: {(AutoIterationsEnabled ? "ON" : "OFF")}");
        builder.AppendLine($"Zoom: {(_compute != null ? _compute.Zoom.ToString("G17") : "not initialized")}");
        builder.AppendLine($"Center: {(_compute != null ? $"{_compute.CenterX:G17}, {_compute.CenterY:G17}" : "not initialized")}");
        if (_compute != null && _compute.LastTileCount > 0)
        {
            string precisionLabel = _compute.LastDispatchPrecision.ToString();
            builder.AppendLine($"Last compute dispatch: {_compute.LastTileCount} tile(s), tile size {_compute.LastTileSize}, {precisionLabel}");
        }
        builder.AppendLine($"Last GL error: {_lastGlError}");
        builder.AppendLine($"Graphics reset status: {_lastGraphicsResetStatus}");
        builder.AppendLine($"Last input source: {_lastInputSource}");
        builder.AppendLine($"Last command key: {_lastCommandKey}");
        builder.AppendLine($"Queued external commands: {_pendingCommands.Count}");
        builder.AppendLine($"Is closing: {_isClosing}");
        if (_window != null)
            builder.AppendLine($"Window size: {_window.Size.X} x {_window.Size.Y}");

        return builder.ToString().TrimEnd();
    }

    public void Run()
    {
        _ownsWindowResources = true;
        _startupLayout = CalculateStartupLayout();

        var options = WindowOptions.Default;
        options.Size = new Vector2D<int>(_startupLayout.MainSize, _startupLayout.MainSize);
        options.Position = new Vector2D<int>(_startupLayout.MainLeft, _startupLayout.MainTop);
        options.Title = "GPU Fractal 3D Explorer";
        options.VSync = _performanceSettings.VSyncEnabled;
        options.API = new GraphicsAPI(
            ContextAPI.OpenGL,
            ContextProfile.Core,
            ContextFlags.ForwardCompatible,
            new APIVersion(RequiredOpenGlMajorVersion, RequiredOpenGlMinorVersion));
        options.PreferredDepthBufferBits = 24;
        options.Samples = MaxWindowMsaaSamples;

        _window = Silk.NET.Windowing.Window.Create(options);
        _window.Load += OnLoad;
        _window.Update += OnUpdate;
        _window.Render += OnRender;
        _window.Resize += OnResize;
        _window.Closing += OnClosing;

        _window.Run();
    }

    internal void InitializeHeadless(GL gl, IWindow window)
    {
        _ownsWindowResources = false;
        _window = window;
        InitializeGraphicsAndState(gl, enableInput: false, enableHud: false);
    }

    private void OnLoad()
    {
        InitializeGraphicsAndState(_window.CreateOpenGL(), enableInput: true, enableHud: true);
    }

    private void InitializeGraphicsAndState(GL gl, bool enableInput, bool enableHud)
    {
        _gl = gl;
        CaptureGraphicsInfo();
        ValidateGraphicsCapabilities();

        DetectedInterruptedPreviousRun = false;
        InterruptedDispatchBreadcrumbPath = null;
        _hasActiveDispatchBreadcrumb = false;
        _wroteDispatchBreadcrumb = false;
        _finalizedDispatchBreadcrumb = false;

        if (AppDiagnostics.TryFindInterruptedDispatchBreadcrumb(DispatchBreadcrumbPathOverride) is { Path: var breadcrumbPath })
        {
            DetectedInterruptedPreviousRun = true;
            InterruptedDispatchBreadcrumbPath = breadcrumbPath;
            Console.Error.WriteLine(
                $"WARNING: Previous run terminated mid-GPU-dispatch (possible driver/TDR crash). " +
                $"Details saved at: {breadcrumbPath}");
        }

        if (enableInput)
            _input = _window.CreateInput();

        int initialFbW = _window.FramebufferSize.X > 0 ? _window.FramebufferSize.X : _window.Size.X;
        int initialFbH = _window.FramebufferSize.Y > 0 ? _window.FramebufferSize.Y : _window.Size.Y;
        if (initialFbW > 0 && initialFbH > 0)
            _gl.Viewport(0, 0, (uint)initialFbW, (uint)initialFbH);

        _gl.Enable(EnableCap.DepthTest);
        _gl.Enable(EnableCap.Blend);
        _gl.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
        _gl.ClearColor(0.02f, 0.02f, 0.05f, 1.0f);

        _timerQueries = new GpuTimerQueryPool(_gl);
        _compute = new MandelbrotCompute(_gl, _performanceSettings.ComputeResolution, _performanceSettings.ComputeResolution, _timerQueries)
        {
            EnableCoarsePreview = true,
            EnableAuxiliaryFeatures = _visualSettings.RequiresAuxiliaryChannel
        };
        ApplyFractalDefinition(0, logToConsole: false);
        _palette = ColorPalette.GeneratePalette(_currentPalette);
        _paletteCycles = ColorPalette.GetPaletteCycles(_currentPalette);

        _terrainShaderProgram = CreateShaderProgram(Shaders.TerrainVertexShader, Shaders.TerrainFragmentShader);
        _topDownShaderProgram = CreateShaderProgram(Shaders.TopDownVertexShader, Shaders.TopDownFragmentShader);
        _skyShaderProgram = CreateShaderProgram(Shaders.SkyVertexShader, Shaders.SkyFragmentShader);
        _gridShaderProgram = CreateShaderProgram(Shaders.GridVertexShader, Shaders.GridFragmentShader);
        _gridViewProjectionLocation = _gl.GetUniformLocation(_gridShaderProgram, "uViewProjection");
        _gridLinearOutputLocation = _gl.GetUniformLocation(_gridShaderProgram, "uLinearOutput");

        _terrainRenderer = new HeightFieldRenderer(_gl, _terrainShaderProgram, _topDownShaderProgram, _skyShaderProgram);
        _terrainRenderer.SetRenderMeshResolution(_performanceSettings.RenderMeshResolution);
        _terrainRenderer.UploadPalette(_palette);
        _paletteDirty = false;

        CreateGridOverlay();
        if (enableInput)
            SetupInput();

        ApplyRuntimePerformanceSettings(logToConsole: false, enableHud: enableHud);
        BeginRecomputeFractal(synchronous: true);
        PublishHudSnapshot();
        if (enableHud)
        {
            UpdateHudVisibility();
            PrintControls();
        }
    }

    private void SetupInput()
    {
        foreach (var mouse in _input.Mice)
        {
            mouse.MouseDown += OnMouseDown;
            mouse.MouseUp += OnMouseUp;
            mouse.MouseMove += OnMouseMove;
            mouse.Scroll += OnMouseScroll;
        }

        foreach (var keyboard in _input.Keyboards)
        {
            keyboard.KeyDown += OnKeyDown;
            keyboard.KeyUp += OnKeyUp;
        }
    }

    private void OnMouseDown(IMouse mouse, MouseButton button)
    {
        MarkInteractionActivity();

        if (button == MouseButton.Left)
        {
            _leftMouseDown = true;
            _leftDragDistance = 0f;
        }
        else if (button == MouseButton.Middle)
        {
            _middleMouseDown = true;
        }
        else if (button == MouseButton.Right)
        {
            _rightMouseDown = true;
            _rightDragDistance = 0f;
        }

        _lastMousePos = mouse.Position;
    }

    private void OnMouseUp(IMouse mouse, MouseButton button)
    {
        MarkInteractionActivity();

        if (button == MouseButton.Left)
        {
            bool wasQuickClick = _leftMouseDown && _leftDragDistance < 6f;
            _leftMouseDown = false;
            if (wasQuickClick)
            {
                if (IsShiftPressed())
                {
                    _pendingTerrainPick = new PendingTerrainPick(mouse.Position, 1.0);
                    _lastQuickClickTimestamp = 0;
                }
                else
                {
                    long now = Stopwatch.GetTimestamp();
                    bool isDoubleClick = _lastQuickClickTimestamp != 0 &&
                                         Stopwatch.GetElapsedTime(_lastQuickClickTimestamp, now).TotalMilliseconds <= 350.0 &&
                                         Vector2.Distance(mouse.Position, _lastQuickClickPos) <= 8f;
                    if (isDoubleClick)
                    {
                        _pendingTerrainPick = new PendingTerrainPick(mouse.Position, 2.5);
                        _lastQuickClickTimestamp = 0;
                    }
                    else
                    {
                        _lastQuickClickTimestamp = now;
                        _lastQuickClickPos = mouse.Position;
                    }
                }
            }
        }
        else if (button == MouseButton.Middle)
        {
            _middleMouseDown = false;
        }
        else if (button == MouseButton.Right)
        {
            bool wasQuickRightClick = _rightMouseDown && _rightDragDistance < 6f;
            _rightMouseDown = false;
            if (wasQuickRightClick && IsShiftPressed())
                _pendingTerrainPick = new PendingTerrainPick(mouse.Position, 0.5);
        }
    }

    private void OnMouseMove(IMouse mouse, Vector2 position)
    {
        Vector2 delta = position - _lastMousePos;
        _lastMousePos = position;
        float stepDist = delta.Length();

        if (_leftMouseDown)
        {
            _leftDragDistance += stepDist;
            MarkInteractionActivity();
            _camera.Orbit(delta.X, -delta.Y);
        }
        else if (_rightMouseDown)
        {
            _rightDragDistance += stepDist;
        }
        else if (_middleMouseDown)
        {
            MarkInteractionActivity();
            _camera.Pan(delta.X, delta.Y);
        }
    }

    private void OnMouseScroll(IMouse mouse, ScrollWheel scroll)
    {
        MarkInteractionActivity();
        if (_camera.IsTopDownMode && MathF.Abs(scroll.Y) > 1e-4f)
        {
            double factor = Math.Pow(1.2, scroll.Y);
            _iterationController.ZoomBy(factor);
            SyncComputeFromController();
            MarkDirty(preservePreset: false, hardInvalidation: false);
            PublishHudSnapshot();
            return;
        }

        _camera.Zoom(scroll.Y);
    }

    private void OnKeyDown(IKeyboard keyboard, Key key, int scancode) =>
        HandleMainWindowKeyDown(key, scancode, keyboard.IsKeyPressed(Key.ShiftLeft) || keyboard.IsKeyPressed(Key.ShiftRight));

    private void OnKeyUp(IKeyboard keyboard, Key key, int scancode) => HandleMainWindowKeyUp(key);

    internal void HandleMainWindowKeyDown(Key key, int scancode, bool shift)
    {
        // GLFW names keys by their US position, so the zoom keys are found by what the active layout prints on them.
        int zoom = KeyboardLayout.ZoomDirection(key, scancode, VirtualKeyFromScanCodeOverride);
        if (zoom != 0)
            _zoomKeys[key] = zoom;
        else
            _zoomKeys.Remove(key);

        bool isUsZoomKey = key is Key.Equal or Key.KeypadAdd or Key.Minus or Key.KeypadSubtract;
        if (zoom != 0 || (!isUsZoomKey && IsContinuousNavKey(key)))
        {
            if (_heldNavKeys.Add(key))
                _pendingNavTaps.Add(key);
            return;
        }

        // Another layout prints something else here, such as the Swedish acute accent where US keyboards have '='.
        if (isUsZoomKey)
            return;

        HandleCommand(new AppCommand(key, shift, InputSource.MainWindow));
    }

    internal void HandleMainWindowKeyUp(Key key) => _heldNavKeys.Remove(key);

    // Uses the logical key, as the side panels and tests send it.
    private bool IsContinuousNavKey(Key key) => key is
        Key.W or Key.A or Key.S or Key.D or
        Key.Up or Key.Down or Key.Left or Key.Right or
        Key.Equal or Key.KeypadAdd or Key.Minus or Key.KeypadSubtract ||
        (_iterationController.CurrentFractal.UsesJuliaConstant &&
         key is Key.Q or Key.E or Key.Z or Key.X);

    private bool IsShiftPressed()
    {
        if (_input == null)
            return false;

        foreach (var keyboard in _input.Keyboards)
        {
            if (keyboard.IsKeyPressed(Key.ShiftLeft) || keyboard.IsKeyPressed(Key.ShiftRight))
                return true;
        }

        return false;
    }

    private bool IsNavKeyActive(Key key) => _syntheticHeldNavKeys.Contains(key) || IsPhysicalKeyActive(key);

    private bool IsPhysicalKeyActive(Key key)
    {
        if (_pendingNavTaps.Contains(key))
            return true;

        if (_input == null)
            return _heldNavKeys.Contains(key);

        foreach (var keyboard in _input.Keyboards)
        {
            if (keyboard.IsKeyPressed(key))
                return true;
        }

        return false;
    }

    public void HandleExternalKeyDown(Key key, bool shiftPressed)
    {
        if (_isClosing)
            return;

        _pendingCommands.Enqueue(new AppCommand(key, shiftPressed, InputSource.Hud));
    }

    private void HandleCommand(AppCommand command)
    {
        if (_isClosing)
            return;

        MarkInteractionActivity();
        _lastInputSource = command.Source;
        _lastCommandKey = command.Key.ToString();

        if (_iterationController.TryApplyFractalCommand(command, out bool requiresRecompute))
        {
            SyncComputeFromController();
            if (requiresRecompute)
            {
                _metricsTracker.RecordPendingInput(Stopwatch.GetTimestamp());
                _needsRecompute = true;
                if (!IsContinuousNavKey(command.Key))
                    _hardInvalidationPending = true;
            }

            switch (command.Key)
            {
                case Key.PageUp:
                case Key.PageDown:
                    Console.WriteLine($"Height scale: {HeightScale:F2}");
                    break;
                case Key.I:
                case Key.K:
                    Console.WriteLine($"Max iterations: {_compute.MaxIterations:N0}");
                    break;
                case Key.U:
                    Console.WriteLine($"Auto iterations: {(AutoIterationsEnabled ? $"ON ({_compute.MaxIterations:N0})" : "OFF")}");
                    break;
                case Key.T:
                case Key.J:
                    Console.WriteLine($"Fractal set: {CurrentFractalName} | {CurrentPresetName} | {CurrentFractalParameterSummary}");
                    break;
                case Key.Y:
                    Console.WriteLine($"Julia animation: {(_iterationController.JuliaAnimationEnabled ? "ON" : "OFF")} | {CurrentFractalParameterSummary}");
                    break;
                case Key.Q:
                case Key.E:
                case Key.Z:
                case Key.X:
                    Console.WriteLine($"Julia {CurrentFractalParameterSummary}");
                    break;
                case Key.Number1:
                case Key.Number2:
                case Key.Number3:
                case Key.Number4:
                case Key.Number5:
                case Key.Number6:
                    if (_iterationController.PresetIndex is int idx)
                    {
                        FractalPreset preset = CurrentFractal.Presets[idx];
                        Console.WriteLine(
                            $"Preset {idx + 1}: {preset.Name} -> {CurrentFractalName} | " +
                            $"X: {_compute.CenterX}, Y: {_compute.CenterY} | Zoom: {_compute.Zoom}x | " +
                            $"Iter: {_compute.MaxIterations:N0} | Height: {HeightScale:F2}");
                    }
                    break;
                case Key.R:
                    Console.WriteLine(
                        $"View reset -> {CurrentFractalName} | {CurrentPresetName} | X: {_compute.CenterX}, Y: {_compute.CenterY} | " +
                        $"Zoom: {_compute.Zoom}x | Iter: {_compute.MaxIterations:N0} | Height: {HeightScale:F2}");
                    break;
            }

            PublishHudSnapshot();
            return;
        }

        switch (command.Key)
        {
            case Key.C:
                _currentPalette = (_currentPalette + 1) % _paletteNames.Length;
                _palette = ColorPalette.GeneratePalette(_currentPalette);
                _paletteCycles = ColorPalette.GetPaletteCycles(_currentPalette);
                _paletteDirty = true;
                Console.WriteLine($"Palette: {_paletteNames[_currentPalette]}");
                break;

            case Key.F:
                _wireframeMode = !_wireframeMode;
                Console.WriteLine($"Wireframe: {(_wireframeMode ? "ON" : "OFF")}");
                break;

            case Key.G:
                CycleResolutionTier();
                break;

            case Key.H:
                FocusHudWindows();
                break;

            case Key.L:
                CycleShadingMode();
                break;

            case Key.M:
                CyclePrecisionMode();
                break;

            case Key.N:
                CyclePerformanceProfile();
                break;

            case Key.O:
                SetAdaptiveResolution(!_performanceSettings.AdaptiveResolutionEnabled);
                break;

            case Key.P:
                PrintRuntimeState();
                break;

            case Key.Space:
                _camera.ToggleTopDownMode();
                Console.WriteLine($"View mode: {(_camera.IsTopDownMode ? "2D Top-Down" : "3D Orbit")}");
                break;

            case Key.F12:
                _screenshotPending = true;
                _screenshotSupersampled = command.Shift;
                string modeLabel = command.Shift ? "supersampled PNG" : "PNG screenshot";
                _lastNotification = _compute.HasPendingCompute
                    ? $"{modeLabel} queued (waiting for compute)..."
                    : $"Capturing {modeLabel}...";
                Console.WriteLine(_lastNotification);
                break;

            case Key.B:
                if (command.Shift)
                    LoadNextBookmark();
                else
                    SaveCurrentBookmark();
                break;

            case Key.F9:
                LoadNextBookmark();
                break;

            case Key.V:
                SetVSyncEnabled(!_performanceSettings.VSyncEnabled);
                break;

            case Key.Escape:
                _window.Close();
                break;
        }

        PublishHudSnapshot();
    }

    private void SyncComputeFromController()
    {
        if (_compute == null)
            return;

        FractalDefinition definition = _iterationController.CurrentFractal;
        _compute.FractalType = definition.Kind;
        _compute.JuliaConstantX = _iterationController.JuliaConstantX;
        _compute.JuliaConstantY = _iterationController.JuliaConstantY;
        _compute.CenterX = _iterationController.CenterX;
        _compute.CenterY = _iterationController.CenterY;
        _compute.Zoom = _iterationController.Zoom;
        _compute.ExactView = _iterationController.ExactView;
        _compute.MaxIterations = _iterationController.MaxIterations;
    }

    private void OnUpdate(double deltaTime)
    {
        bool hadCommands = DrainPendingCommands();
        bool hadContinuousMove = ApplyContinuousNavigation(deltaTime);
        bool hadJuliaAnim = StepJuliaAnimationUpdate(deltaTime);
        bool hadPaletteAnim = StepPaletteAnimationUpdate(deltaTime);
        bool stateChanged = hadCommands || hadContinuousMove || hadJuliaAnim || hadPaletteAnim;

        if (_timerQueries != null)
        {
            _timerQueries.PollCompleted(_completedGpuTimings);
            foreach (CompletedGpuTiming timing in _completedGpuTimings)
            {
                RawGpuTimingPolled?.Invoke(timing);
                if (_metricsTracker.ApplyGpuTiming(timing))
                    stateChanged = true;
            }
        }

        _frameCount++;
        _fpsTimer += deltaTime;
        if (_fpsTimer >= 1.0)
        {
            _fps = (float)(_frameCount / _fpsTimer);
            UpdateWindowTitle();
            _frameCount = 0;
            _fpsTimer = 0;
            stateChanged = true;
        }

        if (_paletteDirty)
        {
            _terrainRenderer.UploadPalette(_palette);
            _paletteDirty = false;
            stateChanged = true;
        }

        if (_performanceSettings.AdaptiveResolutionEnabled)
            UpdateAdaptiveResolution();

        if (_needsRecompute)
        {
            bool canCoalesce = !_hardInvalidationPending &&
                               _compute.HasPendingCompute &&
                               _compute.IsAwaitingInitialFrame;
            if (canCoalesce)
            {
                StepRecomputeFractal();
                if (!_compute.HasPendingCompute || !_compute.IsAwaitingInitialFrame)
                    BeginRecomputeFractal();

                UpdateWindowTitle();
                stateChanged = true;
            }
            else
            {
                BeginRecomputeFractal();
                stateChanged = true;
            }
        }
        else if (_compute.HasPendingCompute)
        {
            StepRecomputeFractal();
            UpdateWindowTitle();
            stateChanged = true;
        }

        if (stateChanged)
            PublishHudSnapshot();
    }

    private bool ApplyContinuousNavigation(double deltaTime)
    {
        if (_isClosing)
        {
            _pendingNavTaps.Clear();
            return false;
        }

        double moveX = 0.0;
        double moveY = 0.0;
        int zoomDir = ResolveZoomDirection();
        double juliaRe = 0.0;
        double juliaIm = 0.0;

        if (IsNavKeyActive(Key.A) || IsNavKeyActive(Key.Left))
            moveX -= 1.0;
        if (IsNavKeyActive(Key.D) || IsNavKeyActive(Key.Right))
            moveX += 1.0;
        if (IsNavKeyActive(Key.W) || IsNavKeyActive(Key.Up))
            moveY += 1.0;
        if (IsNavKeyActive(Key.S) || IsNavKeyActive(Key.Down))
            moveY -= 1.0;

        if (_iterationController.CurrentFractal.UsesJuliaConstant)
        {
            if (IsNavKeyActive(Key.Q)) juliaRe -= 1.0;
            if (IsNavKeyActive(Key.E)) juliaRe += 1.0;
            if (IsNavKeyActive(Key.Z)) juliaIm -= 1.0;
            if (IsNavKeyActive(Key.X)) juliaIm += 1.0;
        }

        bool newPress = _pendingNavTaps.Count > 0;
        _pendingNavTaps.Clear();

        if (moveX == 0.0 && moveY == 0.0 && zoomDir == 0 && juliaRe == 0.0 && juliaIm == 0.0)
            return false;

        double dt = NavigationTimeStep(deltaTime, newPress);
        bool shift = IsShiftPressed();
        double panSpeed = shift ? 0.12 : 0.65;
        double zoomRate = shift ? 1.45 : 3.2;
        double juliaSpeed = shift ? 0.02 : 0.14;

        MarkInteractionActivity();

        if (moveX != 0.0 || moveY != 0.0)
            _iterationController.Pan(moveX * panSpeed * dt, moveY * panSpeed * dt);

        if (zoomDir != 0)
            _iterationController.ZoomBy(Math.Pow(zoomRate, zoomDir * dt));

        if (juliaRe != 0.0 || juliaIm != 0.0)
            _iterationController.AdjustJuliaConstant(juliaRe * juliaSpeed * dt, juliaIm * juliaSpeed * dt);

        SyncComputeFromController();
        _metricsTracker.RecordPendingInput(Stopwatch.GetTimestamp());
        _needsRecompute = true;
        return true;
    }

    // A key pressed since the last frame moves at least 8 ms worth, so a quick tap is visible. Held keys then
    // follow the elapsed time. Raising every short frame to 8 ms made navigation faster at higher frame rates.
    internal static double NavigationTimeStep(double deltaTime, bool newPress) =>
        Math.Clamp(deltaTime, newPress ? 0.008 : 0.0, 0.05);

    // Synthetic keys keep their logical meaning. Physical keys zoom by what the layout prints on them.
    internal int ResolveZoomDirection()
    {
        bool zoomIn = _syntheticHeldNavKeys.Contains(Key.Equal) || _syntheticHeldNavKeys.Contains(Key.KeypadAdd);
        bool zoomOut = _syntheticHeldNavKeys.Contains(Key.Minus) || _syntheticHeldNavKeys.Contains(Key.KeypadSubtract);
        foreach ((Key key, int direction) in _zoomKeys)
        {
            if (IsPhysicalKeyActive(key))
            {
                zoomIn |= direction > 0;
                zoomOut |= direction < 0;
            }
        }

        return (zoomIn ? 1 : 0) - (zoomOut ? 1 : 0);
    }

    private bool StepJuliaAnimationUpdate(double deltaTime)
    {
        if (!_iterationController.JuliaAnimationEnabled ||
            _needsRecompute ||
            (_compute?.HasPendingCompute ?? false))
        {
            return false;
        }

        double animDt = Math.Clamp(deltaTime, 0.001, 0.05);
        if (!_iterationController.StepJuliaAnimation(animDt))
            return false;

        SyncComputeFromController();
        _metricsTracker.RecordPendingInput(Stopwatch.GetTimestamp());
        _needsRecompute = true;
        MarkInteractionActivity();
        return true;
    }

    private bool StepPaletteAnimationUpdate(double deltaTime)
    {
        if (!_visualSettings.PaletteAnimate)
            return false;

        double dt = Math.Clamp(deltaTime, 0.001, 0.05);
        float nextPhase = _visualSettings.PalettePhase + (float)(dt * 0.08);
        nextPhase -= MathF.Floor(nextPhase);
        _visualSettings = _visualSettings with { PalettePhase = nextPhase };
        _progressiveTarget?.Reset();
        MarkInteractionActivity();
        return true;
    }

    private void UpdateWindowTitle()
    {
        string computeStatus = _compute.HasPendingCompute
            ? (_currentFrame?.IsPreview == true
                ? $" | Preview -> Refining {_compute.ComputeProgress * 100f:F0}%"
                : $" | Computing {_compute.ComputeProgress * 100f:F0}%")
            : string.Empty;

        PerformanceMetrics metrics = _metricsTracker.Latest;
        _window.Title =
            $"{CurrentFractalName} 3D | {_fps:F0} FPS | {_performanceSettings.Profile} | Compute {_compute.Width} | Render {RenderMeshResolution} | " +
            $"{CurrentPrecisionStatus} | First {metrics.FirstFrameLatencyMs:F1} ms | Done {metrics.CompletionLatencyMs:F1} ms | GPU {metrics.ComputeGpuMs:F2} ms{computeStatus}";
    }

    private void OnRender(double deltaTime)
    {
        if (_isClosing || _window.Size.X <= 0 || _window.Size.Y <= 0)
            return;

        _gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);

        if (_currentFrame == null)
            return;

        long drawStart = Stopwatch.GetTimestamp();
        ulong drawId = 0;
        bool drawQueryStarted = _timerQueries?.BeginDraw(
            _currentFrame.JobId,
            _camera.IsTopDownMode,
            _currentFrame.IsPreview,
            out drawId) ?? false;

        float aspect = (float)_window.Size.X / _window.Size.Y;
        int fbW = _window.FramebufferSize.X > 0 ? _window.FramebufferSize.X : _window.Size.X;
        int fbH = _window.FramebufferSize.Y > 0 ? _window.FramebufferSize.Y : _window.Size.Y;

        bool useProgressiveAA =
            _visualSettings.ProgressiveAAEnabled &&
            !_needsRecompute &&
            !(_compute?.HasPendingCompute ?? false) &&
            _currentFrame is { IsComplete: true } &&
            !_visualSettings.PaletteAnimate &&
            !_iterationController.JuliaAnimationEnabled &&
            !_pendingTerrainPick.HasValue &&
            _heldNavKeys.Count == 0 &&
            _syntheticHeldNavKeys.Count == 0;

        bool renderedProgressive = false;
        if (useProgressiveAA)
        {
            _progressiveTarget ??= new ProgressiveAccumulationTarget(_gl);
            var key = new AccumulationStateKey(
                fbW,
                fbH,
                _currentFrame!.JobId,
                _currentFrame.TextureHandle,
                _currentFrame.AuxTextureHandle,
                _currentFrame.IsPreview,
                _camera.Position,
                _camera.Target,
                _camera.Azimuth,
                _camera.Elevation,
                _camera.Distance,
                _camera.IsTopDownMode,
                HeightScale,
                _currentPalette,
                _performanceSettings.ShadingMode,
                _performanceSettings.ShowGrid,
                _wireframeMode,
                _visualSettings);

            if (!key.Equals(_lastAccumKey))
            {
                _progressiveTarget.Reset();
                _lastAccumKey = key;
            }

            int beforeSamples = _progressiveTarget.SampleCount;
            renderedProgressive = _progressiveTarget.RenderAndPresent(
                fbW,
                fbH,
                _performanceSettings.MsaaSamples > 0,
                (sampleAspect, sampleIndex) => RenderScene(sampleAspect, linearOutput: true, progressiveSampleIndex: sampleIndex));

            if (renderedProgressive && _progressiveTarget.SampleCount != beforeSamples)
                PublishHudSnapshot();
        }
        else
        {
            _progressiveTarget?.Reset();
        }

        if (!renderedProgressive)
            RenderScene(aspect, linearOutput: false);

        if (drawQueryStarted)
        {
            _timerQueries!.End();
            DrawSubmitted?.Invoke(new DrawSubmissionRecord(
                drawId,
                _currentFrame.JobId,
                _camera.IsTopDownMode,
                _currentFrame.IsPreview));
        }

        double drawCpuSubmitMs = Stopwatch.GetElapsedTime(drawStart).TotalMilliseconds;
        _metricsTracker.OnFrameRendered(_currentFrame.JobId, drawCpuSubmitMs, Stopwatch.GetTimestamp());

        if (_screenshotPending &&
            !_needsRecompute &&
            !(_compute?.HasPendingCompute ?? false) &&
            _currentFrame is { IsComplete: true })
        {
            bool supersampled = _screenshotSupersampled;
            _screenshotPending = false;
            _screenshotSupersampled = false;
            CaptureFramebufferScreenshot(supersampled);
        }

        bool progressiveConverging = renderedProgressive && !_progressiveTarget!.IsConverged;
        if (_ownsWindowResources &&
            !_performanceSettings.VSyncEnabled &&
            !progressiveConverging &&
            !_needsRecompute &&
            !(_compute?.HasPendingCompute ?? false) &&
            !_iterationController.JuliaAnimationEnabled &&
            !_visualSettings.PaletteAnimate &&
            _heldNavKeys.Count == 0 &&
            Stopwatch.GetElapsedTime(Volatile.Read(ref _lastActivityTimestamp)).TotalMilliseconds > 250.0)
        {
            Thread.Sleep(12);
        }
    }

    private void RenderScene(float aspect, bool linearOutput, int progressiveSampleIndex = -1)
    {
        if (_currentFrame == null)
            return;

        if (!_camera.IsTopDownMode || _wireframeMode)
            SyncActiveRenderMesh();

        Matrix4x4 view = _camera.GetViewMatrix();
        Matrix4x4 projection = _camera.GetActiveProjectionMatrix(aspect);
        if (progressiveSampleIndex >= 0)
        {
            int fbW = _window.FramebufferSize.X > 0 ? _window.FramebufferSize.X : _window.Size.X;
            int fbH = _window.FramebufferSize.Y > 0 ? _window.FramebufferSize.Y : _window.Size.Y;
            projection = ProgressiveAccumulationTarget.ApplySubpixelJitter(projection, progressiveSampleIndex, fbW, fbH);
        }

        Matrix4x4 model = HeightFieldRenderer.WorldFromModel;
        float effectiveHeightScale = _camera.IsTopDownMode ? 0f : HeightScale;
        Vector3 lightDir = _camera.IsTopDownMode
            ? Vector3.UnitY
            : _visualSettings.GetLightDirection();

        if (_visualSettings.SkyGradientEnabled && !_camera.IsTopDownMode)
            _terrainRenderer.RenderSky(view, projection, lightDir, _visualSettings, linearOutput);

        _terrainRenderer.Render(
            model,
            view,
            projection,
            lightDir,
            _camera.Position,
            _currentFrame,
            effectiveHeightScale,
            _paletteCycles,
            _performanceSettings.ShadingMode,
            _wireframeMode,
            isTopDownMode: _camera.IsTopDownMode,
            linearOutput: linearOutput,
            visualSettings: _visualSettings);

        if (!linearOutput && _pendingTerrainPick is { } pick)
        {
            _pendingTerrainPick = null;
            ResolveTerrainPick(pick, model * view * projection);
        }

        if (_performanceSettings.ShowGrid && !_camera.IsTopDownMode)
        {
            _gl.UseProgram(_gridShaderProgram);
            Matrix4x4 viewProjection = view * projection;
            SetUniformMatrix4(_gridViewProjectionLocation, viewProjection);
            if (_gridLinearOutputLocation >= 0)
                _gl.Uniform1(_gridLinearOutputLocation, linearOutput ? 1 : 0);

            _gl.BindVertexArray(_gridVao);
            _gl.DrawArrays(PrimitiveType.Lines, 0, (uint)_gridVertexCount);
        }
    }

    // Unprojecting with the model matrix included gives model coordinates, which map directly to the fractal.
    private unsafe void ResolveTerrainPick(PendingTerrainPick pick, Matrix4x4 modelViewProjection)
    {
        if (_currentFrame == null || _window.Size.X <= 0 || _window.Size.Y <= 0)
            return;

        float winW = _window.Size.X;
        float winH = _window.Size.Y;
        float mouseX = pick.MousePos.X;
        float mouseY = pick.MousePos.Y;

        Vector3 hitModel = default;
        bool hasHit = false;

        int fbW = _window.FramebufferSize.X;
        int fbH = _window.FramebufferSize.Y;
        if (fbW > 0 && fbH > 0)
        {
            int fbX = Math.Clamp((int)MathF.Round(mouseX * (fbW / winW)), 0, fbW - 1);
            int fbY = Math.Clamp(fbH - 1 - (int)MathF.Round(mouseY * (fbH / winH)), 0, fbH - 1);

            while (_gl.GetError() != GLEnum.NoError) { }
            float depth = 1.0f;
            _gl.ReadPixels(fbX, fbY, 1, 1, Silk.NET.OpenGL.PixelFormat.DepthComponent, PixelType.Float, &depth);
            if (_gl.GetError() == GLEnum.NoError && depth > 0f && depth < 0.99999f)
            {
                float ndcX = (2f * mouseX / winW) - 1f;
                float ndcY = 1f - (2f * mouseY / winH);
                float ndcZ = (depth * 2f) - 1f;
                hasHit = TerrainRayPicker.TryUnprojectNdc(ndcX, ndcY, ndcZ, modelViewProjection, out hitModel);
            }
        }

        if (!hasHit)
            hasHit = TerrainRayPicker.TryIntersectBasePlane(mouseX, mouseY, winW, winH, modelViewProjection, out hitModel);

        if (!hasHit)
            return;

        if (_currentFrame.ExactView is { } view)
        {
            if (!TerrainRayPicker.TryMapWorldXZToFractal(hitModel, _currentFrame.Width, _currentFrame.Height, view, out DeepView point))
                return;
            _iterationController.CenterOn(point, pick.ZoomFactor);
        }
        else if (TerrainRayPicker.TryMapWorldXZToFractal(
                hitModel,
                _currentFrame.Width,
                _currentFrame.Height,
                _currentFrame.CenterX,
                _currentFrame.CenterY,
                _currentFrame.Zoom,
                out double fractalX,
                out double fractalY))
        {
            _iterationController.CenterOn(fractalX, fractalY, pick.ZoomFactor);
        }
        else
        {
            return;
        }

        SyncComputeFromController();
        MarkDirty(preservePreset: false);
        PublishHudSnapshot();
        Console.WriteLine($"Centered on ({_compute.CenterX:G17}, {_compute.CenterY:G17}) | Zoom: {CurrentZoomLabel}");
    }

    private string CurrentZoomLabel => _iterationController.ExactZoomLabel ?? $"{_iterationController.Zoom:0.###e+0}x";

    private ViewBookmark BuildCurrentBookmark(string name)
    {
        Vector3 target = _camera.Target;
        Vector3 orbitTarget = _camera.OrbitTarget;
        return new ViewBookmark(
            Version: ViewBookmark.CurrentVersion,
            Name: name,
            SavedUtc: DateTime.UtcNow,
            FractalKind: _iterationController.CurrentFractal.Kind,
            CenterX: _iterationController.CenterX,
            CenterY: _iterationController.CenterY,
            Zoom: _iterationController.Zoom,
            MaxIterations: _iterationController.MaxIterations,
            AutoIterationsEnabled: _iterationController.AutoIterationsEnabled,
            HeightScale: _iterationController.HeightScale,
            JuliaConstantX: _iterationController.JuliaConstantX,
            JuliaConstantY: _iterationController.JuliaConstantY,
            PaletteIndex: _currentPalette,
            PrecisionMode: _compute.CurrentPrecisionMode,
            CameraAzimuth: _camera.Azimuth,
            CameraElevation: _camera.Elevation,
            CameraDistance: _camera.Distance,
            CameraTargetX: target.X,
            CameraTargetY: target.Y,
            CameraTargetZ: target.Z,
            IsTopDownMode: _camera.IsTopDownMode,
            OrbitTargetX: orbitTarget.X,
            OrbitTargetY: orbitTarget.Y,
            OrbitTargetZ: orbitTarget.Z,
            VisualSettings: _visualSettings,
            CenterXExact: _iterationController.ExactView?.ExactX,
            CenterYExact: _iterationController.ExactView?.ExactY,
            ZoomExact: _iterationController.ExactView?.ExactZoom);
    }

    private string GetBookmarkFilePath() =>
        BookmarkFilePathOverride ?? Path.Combine(Environment.CurrentDirectory, "bookmarks.json");

    private void SaveCurrentBookmark()
    {
        try
        {
            string bookmarkPath = GetBookmarkFilePath();
            string name = $"{CurrentFractalName} @ {CurrentZoomLabel}";
            int count = BookmarkStore.Save(bookmarkPath, BuildCurrentBookmark(name));
            _bookmarkCycleIndex = -1;
            _lastNotification = $"Bookmark #{count} saved ({CurrentFractalName})";
            Console.WriteLine($"{_lastNotification} -> {bookmarkPath}");
        }
        catch (Exception ex)
        {
            _lastNotification = $"Bookmark save failed: {ex.Message}";
            Console.Error.WriteLine(_lastNotification);
        }
    }

    private void LoadNextBookmark()
    {
        string bookmarkPath = GetBookmarkFilePath();
        List<ViewBookmark> bookmarks = BookmarkStore.LoadAll(bookmarkPath);
        if (bookmarks.Count == 0)
        {
            _lastNotification = "No bookmarks saved yet (press B to save)";
            Console.WriteLine(_lastNotification);
            return;
        }

        _bookmarkCycleIndex = (_bookmarkCycleIndex + 1) % bookmarks.Count;
        int indexFromNewest = bookmarks.Count - 1 - _bookmarkCycleIndex;
        ViewBookmark selected = bookmarks[indexFromNewest];

        _iterationController.ApplyBookmark(selected);

        int safePalette = ((selected.PaletteIndex % _paletteNames.Length) + _paletteNames.Length) % _paletteNames.Length;
        if (safePalette != _currentPalette)
        {
            _currentPalette = safePalette;
            _palette = ColorPalette.GeneratePalette(_currentPalette);
            _paletteCycles = ColorPalette.GetPaletteCycles(_currentPalette);
            _paletteDirty = true;
        }

        _compute.CurrentPrecisionMode = Enum.IsDefined(selected.PrecisionMode)
            ? selected.PrecisionMode
            : PrecisionMode.Auto;

        Vector3? orbitTarget = selected.OrbitTargetX is float ox && float.IsFinite(ox) &&
                               selected.OrbitTargetY is float oy && float.IsFinite(oy) &&
                               selected.OrbitTargetZ is float oz && float.IsFinite(oz)
            ? new Vector3(ox, oy, oz)
            : null;

        _camera.RestoreState(
            selected.CameraAzimuth,
            selected.CameraElevation,
            selected.CameraDistance,
            new Vector3(selected.CameraTargetX, selected.CameraTargetY, selected.CameraTargetZ),
            selected.IsTopDownMode,
            orbitTarget);

        SetVisualSettings(selected.VisualSettings ?? VisualSettings.Default);
        SyncComputeFromController();
        MarkDirty(preservePreset: false);
        _lastNotification = $"Loaded bookmark {indexFromNewest + 1}/{bookmarks.Count}: {selected.Name}";
        Console.WriteLine(_lastNotification);
    }

    private unsafe void CaptureFramebufferScreenshot(bool supersampled = false)
    {
        try
        {
            int fbW = _window.FramebufferSize.X > 0 ? _window.FramebufferSize.X : _window.Size.X;
            int fbH = _window.FramebufferSize.Y > 0 ? _window.FramebufferSize.Y : _window.Size.Y;
            if (fbW <= 0 || fbH <= 0)
                return;

            long captureStart = Stopwatch.GetTimestamp();
            byte[] bgraPixels;
            SupersampleCapturePlan capturePlan = new(
                fbW,
                fbH,
                fbW,
                fbH,
                1,
                1,
                ExactBox: false,
                UseSupersampling: false,
                EffectiveScaleX: 1.0,
                EffectiveScaleY: 1.0,
                ScaleLabel: "1x (native)",
                FileSuffix: null,
                FallbackReason: null);

            if (supersampled)
            {
                _supersampledCapture ??= new SupersampledCaptureTarget(_gl);
                _supersampledCapture.MaxDimensionOverride = SupersampledMaxDimensionOverride;
                capturePlan = _supersampledCapture.PlanCaptureForTarget(fbW, fbH);
            }

            bool executedSupersampled = supersampled && capturePlan.UseSupersampling;
            if (executedSupersampled)
            {
                bool ok = _supersampledCapture!.Capture(
                    capturePlan,
                    aspect =>
                    {
                        _gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
                        RenderScene(aspect, linearOutput: true);
                    },
                    restoreMultisample: _performanceSettings.MsaaSamples > 0,
                    out bgraPixels,
                    out string? error);

                if (!ok)
                {
                    _lastNotification = error ?? "Supersampled capture failed.";
                    Console.Error.WriteLine(_lastNotification);
                    PublishHudSnapshot();
                    return;
                }
            }
            else
            {
                bgraPixels = new byte[fbW * fbH * 4];
                while (_gl.GetError() != GLEnum.NoError) { }
                _gl.PixelStore(PixelStoreParameter.PackAlignment, 1);
                _gl.ReadBuffer(ReadBufferMode.Back);
                fixed (byte* ptr = bgraPixels)
                {
                    _gl.ReadPixels(0, 0, (uint)fbW, (uint)fbH, Silk.NET.OpenGL.PixelFormat.Bgra, PixelType.UnsignedByte, ptr);
                }

                GLEnum glErr = _gl.GetError();
                if (glErr != GLEnum.NoError)
                {
                    _lastNotification = $"Screenshot GL error: {glErr}";
                    Console.Error.WriteLine(_lastNotification);
                    PublishHudSnapshot();
                    return;
                }
            }

            string outputDir = ScreenshotOutputDirectoryOverride ?? Path.Combine(Environment.CurrentDirectory, "screenshots");
            ViewBookmark metadata = BuildCurrentBookmark($"{CurrentFractalName} Capture");
            (string pngPath, string jsonPath) = ScreenshotExporter.SaveCaptureWithMetadata(
                bgraPixels,
                fbW,
                fbH,
                metadata,
                outputDir,
                fileSuffix: executedSupersampled ? capturePlan.FileSuffix : null);

            LastScreenshotPngPath = pngPath;
            LastScreenshotMetadataPath = jsonPath;
            LastScreenshotCaptureMs = Stopwatch.GetElapsedTime(captureStart).TotalMilliseconds;
            LastScreenshotAllocatedGpuBytes = executedSupersampled ? (_supersampledCapture?.LastAllocatedGpuBytes ?? 0) : 0;
            LastScreenshotSupersampled = executedSupersampled;
            LastScreenshotPlan = capturePlan;

            if (executedSupersampled)
            {
                _lastNotification =
                    $"Saved {capturePlan.ScaleLabel} supersampled PNG ({capturePlan.SuperWidth}x{capturePlan.SuperHeight} -> {fbW}x{fbH}): {Path.GetFileName(pngPath)}";
            }
            else if (supersampled && !string.IsNullOrWhiteSpace(capturePlan.FallbackReason))
            {
                _lastNotification =
                    $"{capturePlan.FallbackReason} Saved native PNG ({fbW}x{fbH}): {Path.GetFileName(pngPath)}";
            }
            else
            {
                _lastNotification = $"Saved PNG: {Path.GetFileName(pngPath)}";
            }

            Console.WriteLine(_lastNotification);
            Console.WriteLine($"Saved screenshot -> {pngPath} (+ {jsonPath})");
            PublishHudSnapshot();
        }
        catch (Exception ex)
        {
            _lastNotification = $"Screenshot failed: {ex.Message}";
            Console.Error.WriteLine(_lastNotification);
            PublishHudSnapshot();
        }
    }

    private void BeginRecomputeFractal(bool synchronous = false)
    {
        MarkInteractionActivity();
        long now = Stopwatch.GetTimestamp();

        DispatchPlan plan = _compute.PlanDispatch();
        _activeRecomputeHeavy = plan.TotalPasses > 1 || !plan.UseF32;
        if (_activeRecomputeHeavy && _hasActiveDispatchBreadcrumb)
        {
            // Navigation starts a heavy job every frame, and the file already says InProgress.
            // Writing it each time made frames hitch, so the view is refreshed only once a job lasts.
            _dispatchBreadcrumbStaleSince = now;
        }
        else if (_activeRecomputeHeavy)
        {
            WriteDispatchBreadcrumb("InProgress");
            _hasActiveDispatchBreadcrumb = true;
            _finalizedDispatchBreadcrumb = false;
        }
        else if (_hasActiveDispatchBreadcrumb)
        {
            WriteDispatchBreadcrumb("Cancelled");
            _hasActiveDispatchBreadcrumb = false;
            _finalizedDispatchBreadcrumb = false;
        }

        ulong jobId = _compute.BeginCompute();
        _metricsTracker.OnJobStarted(jobId, now);
        _needsRecompute = false;
        _hardInvalidationPending = false;

        if (synchronous)
        {
            while (_compute.HasPendingCompute)
            {
                StepRecomputeFractal(double.MaxValue);
                if (_compute.HasPendingCompute)
                    Thread.Sleep(0);
            }
        }
        else
        {
            StepRecomputeFractal();
        }
    }

    private void WriteDispatchBreadcrumb(string status)
    {
        AppDiagnostics.TryWriteDispatchBreadcrumb(status, BuildDiagnosticSnapshot(), DispatchBreadcrumbPathOverride);
        DispatchBreadcrumbWriteCount++;
        _wroteDispatchBreadcrumb = true;
        _dispatchBreadcrumbStaleSince = 0;
    }

    private void StepRecomputeFractal(double frameBudgetMs = MandelbrotCompute.DefaultFrameBudgetMs)
    {
        if (_dispatchBreadcrumbStaleSince != 0 && _hasActiveDispatchBreadcrumb &&
            Stopwatch.GetElapsedTime(_dispatchBreadcrumbStaleSince).TotalMilliseconds >= DispatchBreadcrumbRefreshMs)
        {
            WriteDispatchBreadcrumb("InProgress");
        }

        HeightFieldFrame? frame = _compute.StepCompute(frameBudgetMs);
        if (frame == null)
            return;

        _currentFrame = frame;
        SyncActiveRenderMesh();

        if (frame.IsPreview)
        {
            _metricsTracker.OnPreviewPublished(frame.JobId, Stopwatch.GetTimestamp());
            return;
        }

        if (_activeRecomputeHeavy || !_checkedInitialGlHealth)
        {
            CaptureGlHealth();
            _checkedInitialGlHealth = true;
        }

        if (_activeRecomputeHeavy || _hasActiveDispatchBreadcrumb)
        {
            WriteDispatchBreadcrumb("Completed");
            _hasActiveDispatchBreadcrumb = false;
        }

        _metricsTracker.OnJobPublished(
            frame.JobId,
            frame.KernelDispatchMs,
            frame.GpuSynchronizeMs,
            _terrainRenderer.LastGridBuildMs,
            frame.ManagedAllocatedBytes,
            Stopwatch.GetTimestamp());
    }

    private void CaptureGlHealth()
    {
        GLEnum firstError = GLEnum.NoError;
        for (int i = 0; i < 8; i++)
        {
            GLEnum error = _gl.GetError();
            if (error == GLEnum.NoError)
                break;

            if (firstError == GLEnum.NoError)
                firstError = error;
        }

        _lastGlError = firstError.ToString();
        if (firstError != GLEnum.NoError)
            Console.Error.WriteLine($"WARNING: OpenGL reported error: {_lastGlError}");

        if (_glVersionMajor > 4 || (_glVersionMajor == 4 && _glVersionMinor >= 5))
        {
            try
            {
                GLEnum resetStatus = _gl.GetGraphicsResetStatus();
                _lastGraphicsResetStatus = resetStatus.ToString();
                if (resetStatus != GLEnum.NoError)
                    Console.Error.WriteLine($"WARNING: OpenGL graphics reset status: {_lastGraphicsResetStatus}");
            }
            catch
            {
                _lastGraphicsResetStatus = "Unavailable";
            }
        }
        else
        {
            _lastGraphicsResetStatus = "RequiresGL4.5";
        }
    }

    internal static int CalculateAutoIterations(double zoom, int baseIterations) =>
        IterationController.CalculateAutoIterations(zoom, baseIterations);

    private void CyclePerformanceProfile()
    {
        PerformanceProfile nextProfile = _performanceSettings.Profile switch
        {
            PerformanceProfile.Latency => PerformanceProfile.Balanced,
            PerformanceProfile.Balanced => PerformanceProfile.Quality,
            PerformanceProfile.Quality => PerformanceProfile.Screenshot,
            _ => PerformanceProfile.Latency
        };

        ApplyPerformanceProfile(nextProfile);
    }

    private void CyclePrecisionMode()
    {
        _compute.CurrentPrecisionMode = _compute.CurrentPrecisionMode switch
        {
            PrecisionMode.Auto => PrecisionMode.ForceFP32,
            PrecisionMode.ForceFP32 => PrecisionMode.ForceDF64,
            PrecisionMode.ForceDF64 => PrecisionMode.ForceFP64,
            PrecisionMode.ForceFP64 => PrecisionMode.ForcePerturbation,
            _ => PrecisionMode.Auto
        };

        MarkDirty();
        Console.WriteLine($"Precision Mode: {_compute.CurrentPrecisionMode}");
    }

    private void ApplyFractalDefinition(int fractalIndex, bool logToConsole = true)
    {
        _iterationController.SwitchFractal(fractalIndex);
        SyncComputeFromController();
        _needsRecompute = true;
        _hardInvalidationPending = true;

        if (logToConsole)
            Console.WriteLine($"Fractal set: {CurrentFractalName} | {CurrentPresetName} | {CurrentFractalParameterSummary}");
    }

    internal void ApplyPerformanceProfile(PerformanceProfile profile)
    {
        _performanceSettings = PerformanceSettings.Create(profile);
        _resolutionTierIndex = GetDefaultTierIndex(profile);
        ApplyResolutionTier(_resolutionTierIndex);
        ApplyRuntimePerformanceSettings(logToConsole: false, enableHud: _ownsWindowResources);

        Console.WriteLine(
            $"Profile: {profile} | Compute: {_performanceSettings.ComputeResolution} | Render: {_performanceSettings.RenderMeshResolution} | " +
            $"Shading: {_performanceSettings.ShadingMode} | HUD: {(_performanceSettings.HudEnabled ? "ON" : "OFF")}");

        PublishHudSnapshot();
    }

    private void CycleResolutionTier()
    {
        if (_performanceSettings.AdaptiveResolutionEnabled)
            _performanceSettings = _performanceSettings with { AdaptiveResolutionEnabled = false };

        var bounds = GetTierBounds(_performanceSettings.Profile);
        int nextTier = _resolutionTierIndex + 1;
        if (nextTier > bounds.Max)
            nextTier = bounds.Min;

        ApplyResolutionTier(nextTier);
        Console.WriteLine(
            $"Adaptive Resolution: OFF | Compute: {_performanceSettings.ComputeResolution} | Render: {_performanceSettings.RenderMeshResolution}");
    }

    private void ApplyResolutionTier(int tierIndex)
    {
        ResolutionTier tier = _resolutionTiers[tierIndex];
        bool computeChanged = _compute != null &&
            (_compute.Width != tier.ComputeResolution || _compute.Height != tier.ComputeResolution);
        bool renderChanged = _terrainRenderer != null &&
            _terrainRenderer.RenderMeshResolution != tier.RenderMeshResolution;

        _resolutionTierIndex = tierIndex;
        _performanceSettings = _performanceSettings with
        {
            ComputeResolution = tier.ComputeResolution,
            RenderMeshResolution = tier.RenderMeshResolution
        };

        if (renderChanged)
            SyncActiveRenderMesh();

        if (computeChanged)
        {
            _compute!.Resize(tier.ComputeResolution, tier.ComputeResolution);
            MarkDirty();
        }
    }

    private void SyncActiveRenderMesh()
    {
        if (_terrainRenderer == null)
            return;

        int desiredMesh = HeightFieldRenderer.ResolveEffectiveMeshResolution(
            _performanceSettings.RenderMeshResolution,
            _currentFrame);
        _terrainRenderer.SetRenderMeshResolution(desiredMesh);
    }

    private void UpdateAdaptiveResolution(bool force = false)
    {
        if (_performanceSettings.Profile == PerformanceProfile.Screenshot)
            return;

        var bounds = GetTierBounds(_performanceSettings.Profile);
        if (bounds.Max <= bounds.Default)
            return;

        double logZoom = Math.Log10(Math.Max(1.0, _compute.Zoom));
        double zoomFactor = Math.Clamp(logZoom / 3.0, 0.0, 1.0);
        int desiredTier = bounds.Default + (int)Math.Round((bounds.Max - bounds.Default) * zoomFactor);
        desiredTier = Math.Clamp(desiredTier, bounds.Min, bounds.Max);

        if (desiredTier == _resolutionTierIndex)
            return;

        int currentCompute = _performanceSettings.ComputeResolution;
        int desiredCompute = _resolutionTiers[desiredTier].ComputeResolution;
        bool hysteresisTriggered = desiredCompute >= currentCompute * 1.25 || desiredCompute <= currentCompute * 0.75;
        if (force || hysteresisTriggered)
        {
            ApplyResolutionTier(desiredTier);
            Console.WriteLine($"Adaptive resolution -> Compute: {_performanceSettings.ComputeResolution} | Render: {_performanceSettings.RenderMeshResolution}");
        }
    }

    private void SetAdaptiveResolution(bool enabled)
    {
        _performanceSettings = _performanceSettings with { AdaptiveResolutionEnabled = enabled };
        Console.WriteLine($"Adaptive Resolution: {(enabled ? "ON" : "OFF")}");

        if (enabled)
            UpdateAdaptiveResolution(force: true);
    }

    private void CycleShadingMode()
    {
        ShadingMode nextMode = _performanceSettings.ShadingMode switch
        {
            ShadingMode.Simplified => ShadingMode.Full,
            ShadingMode.Full => ShadingMode.SoftAO,
            _ => ShadingMode.Simplified
        };

        _performanceSettings = _performanceSettings with { ShadingMode = nextMode };
        Console.WriteLine($"Shading: {nextMode}");
    }

    internal void SetVSyncEnabled(bool enabled)
    {
        _performanceSettings = _performanceSettings with { VSyncEnabled = enabled };
        if (_window != null)
            _window.VSync = enabled;

        Console.WriteLine($"VSync: {(enabled ? "ON" : "OFF")}");
    }

    private void SetHudEnabled(bool enabled)
    {
        _performanceSettings = _performanceSettings with { HudEnabled = enabled };
        UpdateHudVisibility();
        Console.WriteLine($"HUD: {(enabled ? "ON" : "OFF")}");
    }

    private void ApplyRuntimePerformanceSettings(bool logToConsole = true, bool enableHud = true)
    {
        if (_isClosing)
            return;

        if (_window != null)
            _window.VSync = _performanceSettings.VSyncEnabled;

        if (_gl != null)
        {
            if (_performanceSettings.MsaaSamples > 0)
                _gl.Enable(EnableCap.Multisample);
            else
                _gl.Disable(EnableCap.Multisample);
        }

        if (enableHud)
            UpdateHudVisibility();

        if (logToConsole)
        {
            Console.WriteLine(
                $"Runtime settings -> VSync: {(_performanceSettings.VSyncEnabled ? "ON" : "OFF")} | " +
                $"MSAA: {(_performanceSettings.MsaaSamples > 0 ? $"{_performanceSettings.MsaaSamples}x" : "OFF")} | " +
                $"Grid: {(_performanceSettings.ShowGrid ? "ON" : "OFF")}");
        }
    }

    private void UpdateHudVisibility()
    {
        if (_isClosing || _compute == null)
            return;

        if (_performanceSettings.HudEnabled)
            ShowHudWindows();
        else
            CloseHudWindows();
    }

    private void FocusHudWindows()
    {
        if (_isClosing)
            return;

        _performanceSettings = _performanceSettings with { HudEnabled = true };
        ShowHudWindows();
        Console.WriteLine("HUD windows focused");
    }

    private void ShowHudWindows()
    {
        if (_isClosing || _compute == null)
            return;

        lock (_hudWindowLock)
        {
            if (_settingsHud != null && _statusHud != null)
            {
                _statusHud.FocusHud();
                _settingsHud.FocusHud();
                return;
            }

            if (_isHudStarting)
                return;

            _isHudStarting = true;
            _hudThread = new Thread(() =>
            {
                try
                {
                    RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

                    var app = new Application
                    {
                        ShutdownMode = ShutdownMode.OnExplicitShutdown
                    };

                    var statusHud = new StatusHUD(this);
                    var settingsHud = new SettingsHUD(this);
                    ApplyHudLayout(statusHud, settingsHud);

                    void HandleWindowClosed()
                    {
                        bool shouldShutdown;
                        lock (_hudWindowLock)
                        {
                            if (ReferenceEquals(_statusHud, statusHud))
                                _statusHud = null;

                            if (ReferenceEquals(_settingsHud, settingsHud))
                                _settingsHud = null;

                            shouldShutdown = _statusHud == null && _settingsHud == null;
                            if (shouldShutdown)
                            {
                                _hudApplication = null;
                                _hudThread = null;
                                _isHudStarting = false;
                            }
                        }

                        if (shouldShutdown && !app.Dispatcher.HasShutdownStarted)
                            app.Dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                    }

                    statusHud.Closed += (_, _) => HandleWindowClosed();
                    settingsHud.Closed += (_, _) => HandleWindowClosed();

                    lock (_hudWindowLock)
                    {
                        _hudApplication = app;
                        _statusHud = statusHud;
                        _settingsHud = settingsHud;
                        _hudThread = Thread.CurrentThread;
                        _isHudStarting = false;
                    }

                    statusHud.Show();
                    settingsHud.Show();
                    app.Run();
                }
                catch (Exception ex)
                {
                    lock (_hudWindowLock)
                    {
                        _hudApplication = null;
                        _statusHud = null;
                        _settingsHud = null;
                        _hudThread = null;
                        _isHudStarting = false;
                    }

                    Console.WriteLine($"HUD failed to start: {ex.Message}");
                }
            });

            _hudThread.SetApartmentState(ApartmentState.STA);
            _hudThread.IsBackground = true;
            _hudThread.Start();
        }
    }

    private void CloseHudWindows()
    {
        if (_isClosing && _hudApplication == null)
            return;

        Application? hudApplication;
        StatusHUD? statusHud;
        SettingsHUD? settingsHud;
        lock (_hudWindowLock)
        {
            hudApplication = _hudApplication;
            statusHud = _statusHud;
            settingsHud = _settingsHud;
        }

        if (hudApplication == null || hudApplication.Dispatcher.HasShutdownStarted)
            return;

        hudApplication.Dispatcher.BeginInvoke(new Action(() =>
        {
            statusHud?.BeginClose();
            settingsHud?.BeginClose();
        }));
    }

    private unsafe void CreateGridOverlay()
    {
        const int gridSize = 10;
        const float gridStep = 0.2f;
        var gridVertices = new List<float>();

        for (int i = -gridSize; i <= gridSize; i++)
        {
            float pos = i * gridStep;
            float alpha = 1f - MathF.Abs(i) / gridSize;
            float c = 0.15f * alpha;

            gridVertices.AddRange([pos, -0.01f, -gridSize * gridStep, c, c, c * 1.5f]);
            gridVertices.AddRange([pos, -0.01f, gridSize * gridStep, c, c, c * 1.5f]);
            gridVertices.AddRange([-gridSize * gridStep, -0.01f, pos, c, c, c * 1.5f]);
            gridVertices.AddRange([gridSize * gridStep, -0.01f, pos, c, c, c * 1.5f]);
        }

        float[] gridArray = gridVertices.ToArray();
        _gridVertexCount = gridArray.Length / 6;

        _gridVao = _gl.GenVertexArray();
        _gridVbo = _gl.GenBuffer();

        _gl.BindVertexArray(_gridVao);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _gridVbo);

        fixed (float* vertices = gridArray)
        {
            _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(gridArray.Length * sizeof(float)), vertices, BufferUsageARB.StaticDraw);
        }

        _gl.EnableVertexAttribArray(0);
        _gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, 6 * sizeof(float), (void*)0);

        _gl.EnableVertexAttribArray(1);
        _gl.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, 6 * sizeof(float), (void*)(3 * sizeof(float)));

        _gl.BindVertexArray(0);
    }

    private void OnResize(Vector2D<int> size)
    {
        if (_isClosing || size.X <= 0 || size.Y <= 0)
            return;

        MarkInteractionActivity();
        _gl.Viewport(size);
        _progressiveTarget?.Reset();
    }

    private void OnClosing()
    {
        _isClosing = true;
        CloseHudWindows();
        FinalizeDispatchBreadcrumbOnExit();
        DisposeGraphicsResources();
    }

    private void FinalizeDispatchBreadcrumbOnExit()
    {
        if (_finalizedDispatchBreadcrumb)
            return;

        if (!_wroteDispatchBreadcrumb && !_hasActiveDispatchBreadcrumb && !DetectedInterruptedPreviousRun)
            return;

        string status = (_hasActiveDispatchBreadcrumb || (_compute?.HasPendingCompute ?? false))
            ? "CleanExit (Cancelled)"
            : "CleanExit";
        string snapshot = BuildDiagnosticSnapshot();

        string? writtenPath = AppDiagnostics.TryWriteDispatchBreadcrumb(status, snapshot, DispatchBreadcrumbPathOverride);
        if (DispatchBreadcrumbPathOverride == null &&
            !string.IsNullOrWhiteSpace(InterruptedDispatchBreadcrumbPath) &&
            !string.Equals(writtenPath, InterruptedDispatchBreadcrumbPath, StringComparison.OrdinalIgnoreCase))
        {
            AppDiagnostics.TryWriteDispatchBreadcrumb(status, snapshot, InterruptedDispatchBreadcrumbPath);
        }

        _wroteDispatchBreadcrumb = false;
        _hasActiveDispatchBreadcrumb = false;
        _finalizedDispatchBreadcrumb = true;
    }

    private void DisposeGraphicsResources()
    {
        _compute?.Dispose();
        _timerQueries?.Dispose();
        _terrainRenderer?.Dispose();
        _supersampledCapture?.Dispose();
        _supersampledCapture = null;
        _progressiveTarget?.Dispose();
        _progressiveTarget = null;

        if (_gl != null)
        {
            if (_gridVao != 0) _gl.DeleteVertexArray(_gridVao);
            if (_gridVbo != 0) _gl.DeleteBuffer(_gridVbo);
            if (_terrainShaderProgram != 0) _gl.DeleteProgram(_terrainShaderProgram);
            if (_topDownShaderProgram != 0) _gl.DeleteProgram(_topDownShaderProgram);
            if (_skyShaderProgram != 0) _gl.DeleteProgram(_skyShaderProgram);
            if (_gridShaderProgram != 0) _gl.DeleteProgram(_gridShaderProgram);
            _gridVao = 0;
            _gridVbo = 0;
            _terrainShaderProgram = 0;
            _topDownShaderProgram = 0;
            _skyShaderProgram = 0;
            _gridShaderProgram = 0;
        }
    }

    private uint CreateShaderProgram(string vertexSource, string fragmentSource)
    {
        uint vertex = CompileShader(ShaderType.VertexShader, vertexSource);
        uint fragment = CompileShader(ShaderType.FragmentShader, fragmentSource);

        uint program = _gl.CreateProgram();
        _gl.AttachShader(program, vertex);
        _gl.AttachShader(program, fragment);
        _gl.LinkProgram(program);

        _gl.GetProgram(program, ProgramPropertyARB.LinkStatus, out int status);
        if (status == 0)
        {
            string info = _gl.GetProgramInfoLog(program);
            throw new Exception($"Shader program link failed: {info}");
        }

        _gl.DeleteShader(vertex);
        _gl.DeleteShader(fragment);

        return program;
    }

    private uint CompileShader(ShaderType type, string source)
    {
        uint shader = _gl.CreateShader(type);
        _gl.ShaderSource(shader, source);
        _gl.CompileShader(shader);

        _gl.GetShader(shader, ShaderParameterName.CompileStatus, out int status);
        if (status == 0)
        {
            string info = _gl.GetShaderInfoLog(shader);
            throw new Exception($"{type} compilation failed: {info}");
        }

        return shader;
    }

    private unsafe void SetUniformMatrix4(int location, Matrix4x4 matrix)
    {
        if (location >= 0)
            _gl.UniformMatrix4(location, 1, false, (float*)&matrix);
    }

    private bool DrainPendingCommands()
    {
        bool drained = false;
        while (!_isClosing && _pendingCommands.TryDequeue(out AppCommand command))
        {
            HandleCommand(command);
            drained = true;
        }

        while (!_isClosing && _pendingUiActions.TryDequeue(out Action<MandelbrotApp>? action))
        {
            action(this);
            drained = true;
        }

        return drained;
    }

    private void CaptureGraphicsInfo()
    {
        _glVendor = _gl.GetStringS(StringName.Vendor) ?? "Unavailable";
        _glRenderer = _gl.GetStringS(StringName.Renderer) ?? "Unavailable";
        _glVersion = _gl.GetStringS(StringName.Version) ?? "Unavailable";

        try
        {
            _gl.GetInteger(GetPName.MajorVersion, out _glVersionMajor);
            _gl.GetInteger(GetPName.MinorVersion, out _glVersionMinor);
        }
        catch
        {
            _glVersionMajor = 0;
            _glVersionMinor = 0;
        }

        try
        {
            _gl.GetInteger(GetPName.MaxVertexShaderStorageBlocks, out _maxVertexShaderStorageBlocks);
        }
        catch
        {
            _maxVertexShaderStorageBlocks = 0;
        }

        if (_glVersionMajor > 0)
            return;

        Match versionMatch = Regex.Match(_glVersion, @"(?<major>\d+)\.(?<minor>\d+)");
        if (versionMatch.Success)
        {
            _glVersionMajor = int.Parse(versionMatch.Groups["major"].Value);
            _glVersionMinor = int.Parse(versionMatch.Groups["minor"].Value);
        }
    }

    private void ValidateGraphicsCapabilities()
    {
        ValidateGraphicsCapabilities(
            _glVersionMajor,
            _glVersionMinor,
            _maxVertexShaderStorageBlocks,
            _glVersion,
            _glVendor,
            _glRenderer);
    }

    internal static void ValidateGraphicsCapabilities(
        int glMajor,
        int glMinor,
        int maxVertexShaderStorageBlocks,
        string glVersion,
        string glVendor,
        string glRenderer)
    {
        bool supportedVersion = glMajor > RequiredOpenGlMajorVersion ||
            (glMajor == RequiredOpenGlMajorVersion && glMinor >= RequiredOpenGlMinorVersion);

        if (!supportedVersion)
        {
            throw new InvalidOperationException(
                $"GPU Fractal 3D Explorer requires an OpenGL {RequiredOpenGlMajorVersion}.{RequiredOpenGlMinorVersion} core context or newer. " +
                $"Detected {glVersion} on {glVendor} / {glRenderer}.");
        }

        if (maxVertexShaderStorageBlocks < RequiredVertexShaderStorageBlocks)
        {
            throw new InvalidOperationException(
                $"GPU Fractal 3D Explorer requires GL_MAX_VERTEX_SHADER_STORAGE_BLOCKS >= {RequiredVertexShaderStorageBlocks} " +
                $"for terrain vertex height normalization, but detected {maxVertexShaderStorageBlocks} on {glVendor} / {glRenderer} " +
                $"(OpenGL {glVersion}). Update your graphics driver or run on an OpenGL 4.3+ GPU that exposes vertex shader storage blocks.");
        }
    }

    private void PrintRuntimeState()
    {
        Console.WriteLine();
        Console.WriteLine(BuildDiagnosticSnapshot());
        Console.WriteLine();
    }

    private string GetPresetLabel(int presetIndex)
    {
        FractalPreset preset = CurrentFractal.Presets[presetIndex];
        return $"{presetIndex + 1}. {preset.Name}";
    }

    private void MarkPresetCustom()
    {
        _iterationController.MarkCustom();
    }

    private void MarkDirty(bool preservePreset = true, bool hardInvalidation = true)
    {
        if (!preservePreset)
            MarkPresetCustom();

        _metricsTracker.RecordPendingInput(Stopwatch.GetTimestamp());
        _needsRecompute = true;
        if (hardInvalidation)
            _hardInvalidationPending = true;
    }

    private StartupLayout CalculateStartupLayout() =>
        CalculateStartupLayout(SystemParameters.WorkArea);

    internal static StartupLayout CalculateStartupLayout(Rect workArea)
    {
        double screenWidth = workArea.Width;
        double screenHeight = workArea.Height;
        double outerMargin = Math.Max(12, Math.Round(screenHeight * 0.015));
        double gap = Math.Max(10, Math.Round(screenHeight * 0.012));

        double statusWidth = Math.Clamp(Math.Round(screenWidth * 0.19), 250, 350);
        double settingsWidth = Math.Clamp(Math.Round(screenWidth * 0.25), 360, 460);

        double desiredMainSize = Math.Min(screenHeight - (2 * outerMargin), screenHeight * 0.92);
        double availableCenterWidth = screenWidth - statusWidth - settingsWidth - (2 * outerMargin) - (2 * gap);

        if (availableCenterWidth < 420)
        {
            double shortfall = 420 - availableCenterWidth;
            double minStatus = 210;
            double minSettings = 300;
            double statusSlack = Math.Max(0, statusWidth - minStatus);
            double settingsSlack = Math.Max(0, settingsWidth - minSettings);
            double totalSlack = statusSlack + settingsSlack;
            if (totalSlack > 0)
            {
                double reduceRatio = Math.Min(1.0, shortfall / totalSlack);
                statusWidth -= Math.Round(statusSlack * reduceRatio);
                settingsWidth -= Math.Round(settingsSlack * reduceRatio);
            }

            availableCenterWidth = screenWidth - statusWidth - settingsWidth - (2 * outerMargin) - (2 * gap);
        }

        double mainSize = Math.Max(320, Math.Min(desiredMainSize, availableCenterWidth));
        double statusLeft = workArea.Left + outerMargin;
        double settingsLeft = workArea.Right - outerMargin - settingsWidth;
        double centerRegionLeft = statusLeft + statusWidth + gap;
        double centerRegionWidth = Math.Max(mainSize, (settingsLeft - gap) - centerRegionLeft);
        double mainLeft = centerRegionLeft + ((centerRegionWidth - mainSize) * 0.5);
        double mainTop = workArea.Top + ((workArea.Height - mainSize) * 0.5);

        double hudTop = workArea.Top + outerMargin;
        double hudHeight = Math.Max(360, workArea.Height - (2 * outerMargin));

        return new StartupLayout(
            (int)Math.Round(mainLeft),
            (int)Math.Round(mainTop),
            (int)Math.Round(mainSize),
            (int)Math.Round(statusLeft),
            (int)Math.Round(hudTop),
            (int)Math.Round(statusWidth),
            (int)Math.Round(hudHeight),
            (int)Math.Round(settingsLeft),
            (int)Math.Round(hudTop),
            (int)Math.Round(settingsWidth),
            (int)Math.Round(hudHeight));
    }

    private void ApplyHudLayout(StatusHUD statusHud, SettingsHUD settingsHud)
    {
        statusHud.ApplyWindowBounds(
            _startupLayout.StatusHudLeft,
            _startupLayout.StatusHudTop,
            _startupLayout.StatusHudWidth,
            _startupLayout.StatusHudHeight);

        settingsHud.ApplyWindowBounds(
            _startupLayout.SettingsHudLeft,
            _startupLayout.SettingsHudTop,
            _startupLayout.SettingsHudWidth,
            _startupLayout.SettingsHudHeight);
    }

    private (int Min, int Default, int Max) GetTierBounds(PerformanceProfile profile) => profile switch
    {
        PerformanceProfile.Latency => (0, 1, 2),
        PerformanceProfile.Balanced => (1, 2, 3),
        PerformanceProfile.Quality => (2, 3, 4),
        PerformanceProfile.Screenshot => (4, 4, 6),
        _ => throw new ArgumentOutOfRangeException(nameof(profile), profile, null)
    };

    private int GetDefaultTierIndex(PerformanceProfile profile) => GetTierBounds(profile).Default;

    internal readonly record struct StartupLayout(
        int MainLeft,
        int MainTop,
        int MainSize,
        int StatusHudLeft,
        int StatusHudTop,
        int StatusHudWidth,
        int StatusHudHeight,
        int SettingsHudLeft,
        int SettingsHudTop,
        int SettingsHudWidth,
        int SettingsHudHeight);

    private static void PrintControls()
    {
        const int innerWidth = 57;

        static void WriteControlLine(string text)
        {
            const int width = innerWidth;
            string line = text.Length > width ? text[..width] : text;
            Console.WriteLine($"║ {line.PadRight(width)} ║");
        }

        Console.WriteLine();
        Console.WriteLine("╔═══════════════════════════════════════════════════════════╗");
        Console.WriteLine("║                GPU Fractal 3D Explorer                   ║");
        Console.WriteLine("╠═══════════════════════════════════════════════════════════╣");
        foreach (string line in HotkeyBindings.ConsoleLegendLines)
            WriteControlLine(line);
        Console.WriteLine("╚═══════════════════════════════════════════════════════════╝");
        Console.WriteLine();
    }

    public void Dispose()
    {
        _isClosing = true;
        CloseHudWindows();
        FinalizeDispatchBreadcrumbOnExit();
        if (!_ownsWindowResources)
            DisposeGraphicsResources();
        _input?.Dispose();
        if (_ownsWindowResources)
            _window?.Dispose();
    }
}
