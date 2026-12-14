using System.Windows.Controls;
using System.Windows.Threading;

namespace MandelbrotGpu;

public sealed class SettingsHUD : HudWindowBase
{
    private readonly DispatcherTimer _timer;

    private readonly TextBlock _profileValue;
    private readonly TextBlock _fractalValue;
    private readonly TextBlock _presetValue;
    private readonly TextBlock _parameterValue;
    private readonly TextBlock _precisionModeValue;
    private readonly TextBlock _iterationsValue;
    private readonly TextBlock _autoIterationsValue;
    private readonly TextBlock _paletteValue;
    private readonly TextBlock _heightScaleValue;
    private readonly TextBlock _wireframeValue;
    private readonly TextBlock _resolutionValue;
    private readonly TextBlock _adaptiveValue;
    private readonly TextBlock _shadingValue;
    private readonly TextBlock _viewModeValue;
    private readonly TextBlock _vsyncValue;

    public SettingsHUD(MandelbrotApp app)
        : base(app, "Controls & Settings HUD", 492, 36, 620, 760)
    {
        var root = CreateRootPanel();

        Grid settingsGrid = CreateTableGrid();
        int settingsRow = 0;
        AddHeaderRow(settingsGrid, ref settingsRow, "SETTING", "CURRENT VALUE", "KEYS");
        _profileValue = AddValueRow(settingsGrid, ref settingsRow, "Performance profile", HotkeyBindings.PerformanceProfile);
        _fractalValue = AddValueRow(settingsGrid, ref settingsRow, "Fractal set", HotkeyBindings.FractalSet);
        _presetValue = AddValueRow(settingsGrid, ref settingsRow, "Active preset", HotkeyBindings.PresetSelection);
        _parameterValue = AddValueRow(settingsGrid, ref settingsRow, "Julia parameter", HotkeyBindings.JuliaControl, monospaceValue: true);
        _precisionModeValue = AddValueRow(settingsGrid, ref settingsRow, "Precision selector", HotkeyBindings.Precision);
        _iterationsValue = AddValueRow(settingsGrid, ref settingsRow, "Iterations", HotkeyBindings.Iterations, monospaceValue: true);
        _autoIterationsValue = AddValueRow(settingsGrid, ref settingsRow, "Auto iterations", HotkeyBindings.AutoIterations);
        _paletteValue = AddValueRow(settingsGrid, ref settingsRow, "Palette", HotkeyBindings.Palette);
        _heightScaleValue = AddValueRow(settingsGrid, ref settingsRow, "Height scale", HotkeyBindings.HeightScale, monospaceValue: true);
        _wireframeValue = AddValueRow(settingsGrid, ref settingsRow, "Wireframe", HotkeyBindings.Wireframe);
        _resolutionValue = AddValueRow(settingsGrid, ref settingsRow, "Resolution path", HotkeyBindings.ResolutionPath, monospaceValue: true);
        _adaptiveValue = AddValueRow(settingsGrid, ref settingsRow, "Adaptive resolution", HotkeyBindings.AdaptiveResolution);
        _shadingValue = AddValueRow(settingsGrid, ref settingsRow, "Shading", HotkeyBindings.Shading);
        _viewModeValue = AddValueRow(settingsGrid, ref settingsRow, "2D / 3D view", HotkeyBindings.ToggleTopDown);
        _vsyncValue = AddValueRow(settingsGrid, ref settingsRow, "VSync", HotkeyBindings.VSync);

        var settingsPanel = new StackPanel { Orientation = Orientation.Vertical };
        settingsPanel.Children.Add(CreateNote(HotkeyBindings.FractalCycleNote));
        settingsPanel.Children.Add(settingsGrid);
        root.Children.Add(CreateCard("Adjustable Settings", settingsPanel));

        Grid cameraGrid = CreateTableGrid();
        int cameraRow = 0;
        AddHeaderRow(cameraGrid, ref cameraRow, "ACTION", "INPUT", "NOTE");
        foreach (ControlLegend entry in HotkeyBindings.CameraControls)
            AddStaticRow(cameraGrid, ref cameraRow, entry.Action, entry.Input, entry.Note);
        root.Children.Add(CreateCard("Camera & Window Controls", cameraGrid));

        Grid fractalGrid = CreateTableGrid();
        int fractalRow = 0;
        AddHeaderRow(fractalGrid, ref fractalRow, "ACTION", "INPUT", "NOTE");
        foreach (ControlLegend entry in HotkeyBindings.FractalNavigationControls)
            AddStaticRow(fractalGrid, ref fractalRow, entry.Action, entry.Input, entry.Note);
        root.Children.Add(CreateCard("Fractal Navigation", fractalGrid));

        Grid utilityGrid = CreateTableGrid();
        int utilityRow = 0;
        AddHeaderRow(utilityGrid, ref utilityRow, "ACTION", "INPUT", "NOTE");
        foreach (ControlLegend entry in HotkeyBindings.UtilityControls)
            AddStaticRow(utilityGrid, ref utilityRow, entry.Action, entry.Input, entry.Note);
        root.Children.Add(CreateCard("Presets & Utility", utilityGrid));

        Content = CreateScrollViewer(root);

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _timer.Tick += UpdateData;
        _timer.Start();
        UpdateData(this, EventArgs.Empty);
    }

    protected override void OnHudClosing()
    {
        _timer.Stop();
    }

    private void UpdateData(object? sender, EventArgs e)
    {
        HudSnapshot snapshot = App.GetHudSnapshot();
        PerformanceSettings settings = snapshot.PerformanceSettings;

        _profileValue.Text = settings.Profile.ToString();
        _fractalValue.Text = snapshot.FractalName;
        _presetValue.Text = snapshot.PresetName;
        _parameterValue.Text = snapshot.FractalParameterSummary;
        _precisionModeValue.Text = snapshot.PrecisionMode.ToString();
        _iterationsValue.Text = snapshot.MaxIterations.ToString("N0");
        _autoIterationsValue.Text = snapshot.AutoIterationsEnabled ? "ON" : "OFF";
        _paletteValue.Text = snapshot.PaletteName;
        _heightScaleValue.Text = snapshot.HeightScale.ToString("F2");
        _wireframeValue.Text = snapshot.WireframeMode ? "ON" : "OFF";
        _resolutionValue.Text = $"{snapshot.ComputeResolution} -> {snapshot.RenderMeshResolution}";
        _adaptiveValue.Text = snapshot.AdaptiveResolutionEnabled ? "ON" : "OFF";
        _shadingValue.Text = settings.ShadingMode.ToString();
        _viewModeValue.Text = snapshot.CameraViewMode;
        _vsyncValue.Text = settings.VSyncEnabled ? "ON" : "OFF";
    }
}
