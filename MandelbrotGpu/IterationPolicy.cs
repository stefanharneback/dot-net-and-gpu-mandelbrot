using Silk.NET.Input;

namespace MandelbrotGpu;

/// <summary>
/// Centralizes fractal view, preset, zoom, and Auto-Iterations state transitions
/// so MainWindow and HUD input paths enforce identical iteration rules.
/// </summary>
internal sealed class IterationController
{
    public const int LargeIterationThreshold = 1000;
    public const int IterationLinearStep = 128;
    public const int MinIterationLimit = 32;
    public const int MaxIterationLimit = 50_000_000;

    private readonly FractalDefinition[] _definitions;
    private int _juliaSeedIndex;
    private double _juliaAnimAngle;

    public IterationController(FractalDefinition[] definitions)
    {
        if (definitions.Length == 0)
            throw new ArgumentException("At least one fractal definition is required.", nameof(definitions));

        _definitions = definitions;
        ApplyPreset(0);
        ResetJuliaConstantToDefault();
    }

    public int FractalIndex { get; private set; }

    public int? PresetIndex { get; private set; } = 0;

    public FractalDefinition CurrentFractal => _definitions[FractalIndex];

    private double _centerX;
    private double _centerY;
    private double _zoom;
    public DeepView? ExactView { get; private set; }

    public double CenterX { get => _centerX; set { _centerX = value; ExactView = null; } }
    public double CenterY { get => _centerY; set { _centerY = value; ExactView = null; } }
    public double Zoom { get => _zoom; set { _zoom = value; ExactView = null; } }
    public string? ExactZoomLabel => ExactView?.ZoomLabel;
    public string? ExactCenterLabel => ExactView is { } view
        ? $"({view.ApproximateX:G17}, {view.ApproximateY:G17}) [binary precision {view.FractionBits} bits]"
        : null;

    public int MaxIterations { get; private set; }

    public float HeightScale { get; set; }

    public bool AutoIterationsEnabled { get; private set; }

    public double JuliaConstantX { get; private set; } = -0.8;

    public double JuliaConstantY { get; private set; } = 0.156;

    public bool JuliaAnimationEnabled { get; private set; }

    public string CurrentParameterSummary => CurrentFractal.UsesJuliaConstant
        ? $"c = {FractalDefinition.FormatComplex(JuliaConstantX, JuliaConstantY)}{(JuliaAnimationEnabled ? " [anim]" : string.Empty)}"
        : CurrentFractal.ParameterSummary;

    public static int CalculateAutoIterations(double zoom, int baseIterations)
    {
        return CalculateAutoIterationsFromLog(Math.Log10(Math.Max(1.0, zoom)), baseIterations);
    }

    private static int CalculateAutoIterationsFromLog(double logZoom, int baseIterations)
    {
        int minIterations = Math.Clamp(baseIterations, 64, MaxIterationLimit);
        int scaled = (int)Math.Min(MaxIterationLimit, baseIterations + Math.Round(180.0 * Math.Pow(Math.Max(0, logZoom), 1.85)));
        int rounded = ((scaled + 31) / 32) * 32;
        return Math.Clamp(rounded, minIterations, MaxIterationLimit);
    }

    private int AutoIterationsForView() => ExactView is { } view
        ? CalculateAutoIterationsFromLog(view.Log10Zoom, CurrentFractal.DefaultIterations)
        : CalculateAutoIterations(Zoom, CurrentFractal.DefaultIterations);

    private void SetExactView(DeepView view)
    {
        ExactView = view;
        _centerX = view.ApproximateX;
        _centerY = view.ApproximateY;
        _zoom = view.ApproximateZoom;
    }

    public bool ApplyPreset(int presetIndex)
    {
        if ((uint)presetIndex >= (uint)CurrentFractal.Presets.Count)
            return false;

        FractalPreset preset = CurrentFractal.Presets[presetIndex];
        PresetIndex = presetIndex;
        CenterX = preset.CenterX;
        CenterY = preset.CenterY;
        Zoom = preset.Zoom;
        HeightScale = preset.HeightScale;
        MaxIterations = AutoIterationsEnabled
            ? CalculateAutoIterations(preset.Zoom, CurrentFractal.DefaultIterations)
            : preset.Iterations;
        return true;
    }

    public void ResetView()
    {
        ApplyPreset(0);
        if (CurrentFractal.UsesJuliaConstant)
            ResetJuliaConstantToDefault();
    }

    public void SwitchFractal(int fractalIndex)
    {
        FractalIndex = ((fractalIndex % _definitions.Length) + _definitions.Length) % _definitions.Length;
        ApplyPreset(0);
        if (CurrentFractal.UsesJuliaConstant)
            ResetJuliaConstantToDefault();
        else
            JuliaAnimationEnabled = false;
    }

    public void CycleFractal() => SwitchFractal(FractalIndex + 1);

    public bool JumpToJuliaFromCenter()
    {
        int juliaIndex = Array.FindIndex(_definitions, d => d.Kind == FractalKind.Julia);
        if (juliaIndex < 0)
            return false;

        double capturedX = CenterX;
        double capturedY = CenterY;
        FractalIndex = juliaIndex;
        ApplyPreset(0);
        JuliaConstantX = Math.Clamp(capturedX, -2.0, 2.0);
        JuliaConstantY = Math.Clamp(capturedY, -2.0, 2.0);
        PresetIndex = null;
        JuliaAnimationEnabled = false;
        return true;
    }

    public JuliaConstantPreset CycleJuliaConstant()
    {
        JuliaConstantPreset[] seeds = FractalCatalog.JuliaConstants;
        _juliaSeedIndex = (_juliaSeedIndex + 1) % seeds.Length;
        JuliaConstantPreset seed = seeds[_juliaSeedIndex];
        JuliaConstantX = seed.Real;
        JuliaConstantY = seed.Imaginary;
        JuliaAnimationEnabled = false;
        PresetIndex = null;
        return seed;
    }

    public bool AdjustJuliaConstant(double deltaReal, double deltaImag)
    {
        if (!CurrentFractal.UsesJuliaConstant)
            return false;

        JuliaConstantX = Math.Clamp(JuliaConstantX + deltaReal, -2.0, 2.0);
        JuliaConstantY = Math.Clamp(JuliaConstantY + deltaImag, -2.0, 2.0);
        PresetIndex = null;
        return true;
    }

    public bool ToggleJuliaAnimation()
    {
        if (!CurrentFractal.UsesJuliaConstant)
            return false;

        JuliaAnimationEnabled = !JuliaAnimationEnabled;
        if (JuliaAnimationEnabled)
        {
            double norm = double.Hypot(JuliaConstantX, JuliaConstantY);
            _juliaAnimAngle = norm > 1e-6
                ? Math.Atan2(JuliaConstantY, JuliaConstantX)
                : Math.Atan2(CurrentFractal.JuliaConstantY, CurrentFractal.JuliaConstantX);
            PresetIndex = null;
        }

        return true;
    }

    public bool StepJuliaAnimation(double deltaTime)
    {
        if (!JuliaAnimationEnabled || !CurrentFractal.UsesJuliaConstant || deltaTime <= 0.0)
            return false;

        const double orbitRadius = 0.7885;
        const double angularSpeed = 0.18;
        _juliaAnimAngle += angularSpeed * deltaTime;
        JuliaConstantX = orbitRadius * Math.Cos(_juliaAnimAngle);
        JuliaConstantY = orbitRadius * Math.Sin(_juliaAnimAngle);
        PresetIndex = null;
        return true;
    }

    private void ResetJuliaConstantToDefault()
    {
        JuliaConstantX = CurrentFractal.UsesJuliaConstant ? CurrentFractal.JuliaConstantX : -0.8;
        JuliaConstantY = CurrentFractal.UsesJuliaConstant ? CurrentFractal.JuliaConstantY : 0.156;
        _juliaSeedIndex = 0;
        JuliaAnimationEnabled = false;
    }

    public void Pan(double deltaX, double deltaY)
    {
        if (ExactView.HasValue || Zoom >= DeepView.NavigationThreshold)
            SetExactView((ExactView ?? DeepView.FromDouble(CenterX, CenterY, Zoom)).Pan(deltaX, deltaY));
        else
        {
            CenterX += deltaX / Zoom;
            CenterY += deltaY / Zoom;
        }
        PresetIndex = null;
    }

    public void ZoomBy(double factor)
    {
        if (!double.IsFinite(factor) || factor <= 0.0)
            return;

        if (ExactView.HasValue || Zoom * factor >= DeepView.NavigationThreshold)
            SetExactView((ExactView ?? DeepView.FromDouble(CenterX, CenterY, Zoom)).ZoomBy(factor));
        else if (Zoom * factor > 0.0)
            Zoom *= factor;
        PresetIndex = null;
        if (AutoIterationsEnabled)
            MaxIterations = AutoIterationsForView();
    }

    public void ToggleAutoIterations()
    {
        AutoIterationsEnabled = !AutoIterationsEnabled;
        if (AutoIterationsEnabled)
            MaxIterations = AutoIterationsForView();
    }

    public bool SetAutoIterationsEnabled(bool enabled)
    {
        if (AutoIterationsEnabled == enabled)
            return false;

        AutoIterationsEnabled = enabled;
        if (enabled)
            MaxIterations = AutoIterationsForView();
        return true;
    }

    public bool SetManualIterations(int iterations)
    {
        int clamped = Math.Clamp(iterations, MinIterationLimit, MaxIterationLimit);
        bool changed = AutoIterationsEnabled || MaxIterations != clamped;
        AutoIterationsEnabled = false;
        PresetIndex = null;
        MaxIterations = clamped;
        return changed;
    }

    public void AdjustManualIterations(bool increase)
    {
        AutoIterationsEnabled = false;
        PresetIndex = null;
        if (increase)
        {
            MaxIterations = MaxIterations < LargeIterationThreshold
                ? Math.Min(MaxIterations + IterationLinearStep, MaxIterationLimit)
                : Math.Min(MaxIterations * 2, MaxIterationLimit);
        }
        else
        {
            MaxIterations = MaxIterations <= LargeIterationThreshold
                ? Math.Max(MinIterationLimit, MaxIterations - IterationLinearStep)
                : Math.Max(LargeIterationThreshold, MaxIterations / 2);
        }
    }

    public void AdjustHeightScale(float delta)
    {
        PresetIndex = null;
        HeightScale = Math.Clamp(HeightScale + delta, 0.05f, 3.0f);
    }

    public bool SetHeightScale(float value)
    {
        if (!float.IsFinite(value))
            return false;

        float clamped = Math.Clamp(value, 0.05f, 3.0f);
        if (MathF.Abs(HeightScale - clamped) < 1e-4f)
            return false;

        PresetIndex = null;
        HeightScale = clamped;
        return true;
    }

    public bool SetJuliaAnimationEnabled(bool enabled)
    {
        if (JuliaAnimationEnabled == enabled)
            return false;

        if (!CurrentFractal.UsesJuliaConstant)
        {
            JuliaAnimationEnabled = false;
            return false;
        }

        return ToggleJuliaAnimation();
    }

    public void MarkCustom() => PresetIndex = null;

    public void ApplyBookmark(ViewBookmark bookmark)
    {
        ArgumentNullException.ThrowIfNull(bookmark);

        int targetIndex = Array.FindIndex(_definitions, d => d.Kind == bookmark.FractalKind);
        FractalIndex = targetIndex >= 0 ? targetIndex : 0;

        CenterX = double.IsFinite(bookmark.CenterX) ? bookmark.CenterX : CurrentFractal.DefaultCenterX;
        CenterY = double.IsFinite(bookmark.CenterY) ? bookmark.CenterY : CurrentFractal.DefaultCenterY;
        Zoom = double.IsFinite(bookmark.Zoom) && bookmark.Zoom > 0.0
            ? bookmark.Zoom
            : CurrentFractal.DefaultZoom;
        if (DeepView.TryParse(bookmark.CenterXExact, bookmark.CenterYExact, bookmark.ZoomExact, out DeepView exact))
            SetExactView(exact);
        HeightScale = float.IsFinite(bookmark.HeightScale)
            ? Math.Clamp(bookmark.HeightScale, 0.05f, 3.0f)
            : CurrentFractal.DefaultHeightScale;

        AutoIterationsEnabled = bookmark.AutoIterationsEnabled;
        MaxIterations = AutoIterationsEnabled
            ? AutoIterationsForView()
            : Math.Clamp(bookmark.MaxIterations, MinIterationLimit, MaxIterationLimit);

        JuliaConstantX = double.IsFinite(bookmark.JuliaConstantX)
            ? Math.Clamp(bookmark.JuliaConstantX, -2.0, 2.0)
            : -0.8;
        JuliaConstantY = double.IsFinite(bookmark.JuliaConstantY)
            ? Math.Clamp(bookmark.JuliaConstantY, -2.0, 2.0)
            : 0.156;

        JuliaAnimationEnabled = false;
        PresetIndex = null;
    }

    public void CenterOn(double fractalX, double fractalY, double zoomFactor = 1.0)
    {
        if (!double.IsFinite(fractalX) || !double.IsFinite(fractalY))
            return;

        CenterX = fractalX;
        CenterY = fractalY;
        if (double.IsFinite(zoomFactor) && zoomFactor > 0.0 && Math.Abs(zoomFactor - 1.0) > 1e-12)
            ZoomBy(zoomFactor);

        PresetIndex = null;
        if (AutoIterationsEnabled)
            MaxIterations = AutoIterationsForView();
    }

    /// <summary>
    /// Centers on a point picked in the displayed frame. Only the center comes from that frame,
    /// because the requested zoom can be newer than the image on screen.
    /// </summary>
    internal void CenterOn(DeepView point, double zoomFactor)
    {
        if (ExactView is null && Zoom < DeepView.NavigationThreshold)
        {
            CenterOn(point.ApproximateX, point.ApproximateY, zoomFactor);
            return;
        }

        SetExactView((ExactView ?? DeepView.FromDouble(CenterX, CenterY, Zoom)).CenteredOn(point));
        ZoomBy(zoomFactor);
    }

    /// <summary>
    /// Applies navigation, preset, fractal-cycle, or iteration commands from any input source.
    /// Returns true if the command was handled and requires recompute (or height update).
    /// </summary>
    public bool TryApplyFractalCommand(AppCommand command, out bool requiresRecompute)
    {
        requiresRecompute = false;
        double panAmount = command.Shift ? 0.005 : 0.05;
        double zoomFactor = command.Shift ? 1.05 : 1.3;

        switch (command.Key)
        {
            case Key.Left:
            case Key.A:
                Pan(-panAmount, 0.0);
                requiresRecompute = true;
                return true;
            case Key.Right:
            case Key.D:
                Pan(panAmount, 0.0);
                requiresRecompute = true;
                return true;
            case Key.Up:
            case Key.W:
                Pan(0.0, panAmount);
                requiresRecompute = true;
                return true;
            case Key.Down:
            case Key.S:
                Pan(0.0, -panAmount);
                requiresRecompute = true;
                return true;

            case Key.Equal:
            case Key.KeypadAdd:
                ZoomBy(zoomFactor);
                requiresRecompute = true;
                return true;
            case Key.Minus:
            case Key.KeypadSubtract:
                ZoomBy(1.0 / zoomFactor);
                requiresRecompute = true;
                return true;

            case Key.PageUp:
                AdjustHeightScale(0.1f);
                return true;
            case Key.PageDown:
                AdjustHeightScale(-0.1f);
                return true;

            case Key.I:
                AdjustManualIterations(increase: true);
                requiresRecompute = true;
                return true;
            case Key.K:
                AdjustManualIterations(increase: false);
                requiresRecompute = true;
                return true;

            case Key.U:
                bool wasEnabled = AutoIterationsEnabled;
                ToggleAutoIterations();
                requiresRecompute = !wasEnabled && AutoIterationsEnabled;
                return true;

            case Key.T:
                CycleFractal();
                requiresRecompute = true;
                return true;

            case Key.J:
                requiresRecompute = CurrentFractal.UsesJuliaConstant
                    ? CycleJuliaConstant() is not null
                    : JumpToJuliaFromCenter();
                return requiresRecompute;

            case Key.Y:
                if (!ToggleJuliaAnimation())
                    return false;
                requiresRecompute = JuliaAnimationEnabled;
                return true;

            case Key.Q:
                requiresRecompute = AdjustJuliaConstant(-(command.Shift ? 0.001 : 0.01), 0.0);
                return requiresRecompute;

            case Key.E:
                requiresRecompute = AdjustJuliaConstant(command.Shift ? 0.001 : 0.01, 0.0);
                return requiresRecompute;

            case Key.Z:
                requiresRecompute = AdjustJuliaConstant(0.0, -(command.Shift ? 0.001 : 0.01));
                return requiresRecompute;

            case Key.X:
                requiresRecompute = AdjustJuliaConstant(0.0, command.Shift ? 0.001 : 0.01);
                return requiresRecompute;

            case Key.Number1:
                requiresRecompute = ApplyPreset(0);
                return true;
            case Key.Number2:
                requiresRecompute = ApplyPreset(1);
                return true;
            case Key.Number3:
                requiresRecompute = ApplyPreset(2);
                return true;
            case Key.Number4:
                requiresRecompute = ApplyPreset(3);
                return true;
            case Key.Number5:
                requiresRecompute = ApplyPreset(4);
                return true;
            case Key.Number6:
                requiresRecompute = ApplyPreset(5);
                return true;

            case Key.R:
                ResetView();
                requiresRecompute = true;
                return true;

            default:
                return false;
        }
    }
}
