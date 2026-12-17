using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace MandelbrotGpu;

public sealed class StatusHUD : HudWindowBase
{
    private readonly DispatcherTimer _timer;

    private readonly TextBlock _centerXValue;
    private readonly TextBlock _centerYValue;
    private readonly TextBlock _zoomValue;
    private readonly TextBlock _fractalValue;
    private readonly TextBlock _presetValue;
    private readonly TextBlock _parameterValue;
    private readonly TextBlock _fpsValue;
    private readonly TextBlock _precisionValue;
    private readonly TextBlock _precisionHeadroomValue;
    private readonly TextBlock _iterationsValue;
    private readonly TextBlock _autoIterationsValue;
    private readonly TextBlock _paletteValue;
    private readonly TextBlock _heightScaleValue;

    private readonly TextBlock _profileValue;
    private readonly TextBlock _computeGridValue;
    private readonly TextBlock _renderMeshValue;
    private readonly TextBlock _adaptiveValue;
    private readonly TextBlock _shadingValue;
    private readonly TextBlock _wireframeValue;
    private readonly TextBlock _gridValue;
    private readonly TextBlock _viewModeValue;
    private readonly TextBlock _vsyncValue;
    private readonly TextBlock _msaaValue;

    private readonly TextBlock _coloringValue;
    private readonly TextBlock _toneAuxValue;
    private readonly TextBlock _lightingShadowValue;
    private readonly TextBlock _materialSkyValue;
    private readonly TextBlock _aaStatusValue;
    private readonly TextBlock _progAaValue;

    private readonly TextBlock _computeStatusValue;
    private readonly TextBlock _computeSubmitWaitValue;
    private readonly TextBlock _computeGpuValue;
    private readonly TextBlock _drawSubmitGpuValue;
    private readonly TextBlock _gridBuildValue;
    private readonly TextBlock _latencyValue;
    private readonly TextBlock _allocValue;
    private readonly TextBlock _lastNotificationValue;

    public StatusHUD(MandelbrotApp app)
        : base(app, "Live Status HUD", 16, 16, 350, 980)
    {
        var root = CreateRootPanel();

        Grid statusGrid = CreateCompactTable();
        int statusRow = 0;
        _centerXValue = AddCompactRow(statusGrid, ref statusRow, "Center X", monospace: true);
        _centerYValue = AddCompactRow(statusGrid, ref statusRow, "Center Y", monospace: true);
        _zoomValue = AddCompactRow(statusGrid, ref statusRow, "Zoom", monospace: true);
        _fractalValue = AddCompactRow(statusGrid, ref statusRow, "Fractal");
        _presetValue = AddCompactRow(statusGrid, ref statusRow, "Preset");
        _parameterValue = AddCompactRow(statusGrid, ref statusRow, "Param", monospace: true);
        _fpsValue = AddCompactRow(statusGrid, ref statusRow, "FPS", monospace: true);
        _precisionValue = AddCompactRow(statusGrid, ref statusRow, "Precision");
        _precisionHeadroomValue = AddCompactRow(statusGrid, ref statusRow, "Headroom");
        _iterationsValue = AddCompactRow(statusGrid, ref statusRow, "Iterations", monospace: true);
        _autoIterationsValue = AddCompactRow(statusGrid, ref statusRow, "Auto Iter");
        _paletteValue = AddCompactRow(statusGrid, ref statusRow, "Palette");
        _heightScaleValue = AddCompactRow(statusGrid, ref statusRow, "Height", monospace: true);
        root.Children.Add(CreateCard("Fractal Status", statusGrid, new Thickness(10, 7, 10, 8), new Thickness(0, 0, 0, 7), 13.5));

        Grid renderStateGrid = CreateCompactTable();
        int renderStateRow = 0;
        _profileValue = AddCompactRow(renderStateGrid, ref renderStateRow, "Profile");
        _computeGridValue = AddCompactRow(renderStateGrid, ref renderStateRow, "Compute", monospace: true);
        _renderMeshValue = AddCompactRow(renderStateGrid, ref renderStateRow, "Mesh", monospace: true);
        _adaptiveValue = AddCompactRow(renderStateGrid, ref renderStateRow, "Adaptive");
        _shadingValue = AddCompactRow(renderStateGrid, ref renderStateRow, "Shading");
        _wireframeValue = AddCompactRow(renderStateGrid, ref renderStateRow, "Wireframe");
        _gridValue = AddCompactRow(renderStateGrid, ref renderStateRow, "Grid");
        _viewModeValue = AddCompactRow(renderStateGrid, ref renderStateRow, "View mode");
        _vsyncValue = AddCompactRow(renderStateGrid, ref renderStateRow, "VSync");
        _msaaValue = AddCompactRow(renderStateGrid, ref renderStateRow, "MSAA");
        root.Children.Add(CreateCard("Render State", renderStateGrid, new Thickness(10, 7, 10, 8), new Thickness(0, 0, 0, 7), 13.5));

        Grid visualsGrid = CreateCompactTable();
        int visualsRow = 0;
        _coloringValue = AddCompactRow(visualsGrid, ref visualsRow, "Color / Int");
        _toneAuxValue = AddCompactRow(visualsGrid, ref visualsRow, "Tone / Aux");
        _lightingShadowValue = AddCompactRow(visualsGrid, ref visualsRow, "Sun / Shad");
        _materialSkyValue = AddCompactRow(visualsGrid, ref visualsRow, "Mat / Water");
        _aaStatusValue = AddCompactRow(visualsGrid, ref visualsRow, "2D / 3D AA");
        _progAaValue = AddCompactRow(visualsGrid, ref visualsRow, "Prog Idle AA", monospace: true);
        root.Children.Add(CreateCard("Visuals & Anti-Aliasing", visualsGrid, new Thickness(10, 7, 10, 8), new Thickness(0, 0, 0, 7), 13.5));

        Grid performanceGrid = CreateCompactTable();
        int performanceRow = 0;
        _computeStatusValue = AddCompactRow(performanceGrid, ref performanceRow, "Compute");
        _computeSubmitWaitValue = AddCompactRow(performanceGrid, ref performanceRow, "CPU Sub/Wait", monospace: true);
        _computeGpuValue = AddCompactRow(performanceGrid, ref performanceRow, "Compute GPU", monospace: true);
        _drawSubmitGpuValue = AddCompactRow(performanceGrid, ref performanceRow, "Draw CPU/GPU", monospace: true);
        _gridBuildValue = AddCompactRow(performanceGrid, ref performanceRow, "Grid Build", monospace: true);
        _latencyValue = AddCompactRow(performanceGrid, ref performanceRow, "First / Done", monospace: true);
        _allocValue = AddCompactRow(performanceGrid, ref performanceRow, "Managed Mem", monospace: true);
        _lastNotificationValue = AddCompactRow(performanceGrid, ref performanceRow, "Last action");
        root.Children.Add(CreateCard("Performance", performanceGrid, new Thickness(10, 7, 10, 8), new Thickness(0), 13.5));

        Content = CreateScrollViewer(root, new Thickness(10, 8, 10, 8));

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
        PerformanceMetrics metrics = snapshot.Metrics;
        VisualSettings vs = snapshot.VisualSettings;

        _centerXValue.Text = snapshot.CenterX.ToString("G14");
        _centerYValue.Text = snapshot.CenterY.ToString("G14");
        _centerXValue.ToolTip = snapshot.ExactCenterLabel;
        _centerYValue.ToolTip = snapshot.ExactCenterLabel;
        _zoomValue.Text = snapshot.ExactZoomLabel ?? $"{snapshot.Zoom:0.###e+0}x";
        _fractalValue.Text = snapshot.FractalName;
        _presetValue.Text = snapshot.PresetName;
        _parameterValue.Text = snapshot.FractalParameterSummary;
        _fpsValue.Text = $"{snapshot.FPS:F0}";
        _precisionValue.Text = snapshot.PrecisionStatus;
        _precisionHeadroomValue.Text = snapshot.PrecisionLimit.Message;
        _precisionHeadroomValue.Foreground = snapshot.PrecisionLimit.Level switch
        {
            PrecisionWarningLevel.Reached => DangerBrush,
            PrecisionWarningLevel.Approaching => WarningBrush,
            _ => ValueBrush
        };
        _iterationsValue.Text = snapshot.MaxIterations.ToString("N0");
        _autoIterationsValue.Text = snapshot.AutoIterationsEnabled ? "ON" : "OFF";
        _paletteValue.Text = $"{snapshot.PaletteName} ({vs.PaletteCyclesMultiplier:F2}x)";
        _heightScaleValue.Text = $"{snapshot.HeightScale:F2} (^ {vs.HeightCurvePower:F2})";

        _profileValue.Text = settings.Profile.ToString();
        _computeGridValue.Text = $"{snapshot.ComputeResolution} x {snapshot.ComputeResolution}";
        _renderMeshValue.Text = $"{snapshot.RenderMeshResolution} x {snapshot.RenderMeshResolution}";
        _adaptiveValue.Text = snapshot.AdaptiveResolutionEnabled ? "ON" : "OFF";
        _shadingValue.Text = settings.ShadingMode.ToString();
        _wireframeValue.Text = snapshot.WireframeMode ? "ON" : "OFF";
        _gridValue.Text = snapshot.GridVisible ? "ON" : "OFF";
        _viewModeValue.Text = snapshot.CameraViewMode;
        _vsyncValue.Text = settings.VSyncEnabled ? "ON" : "OFF";
        _msaaValue.Text = settings.MsaaSamples > 0 ? $"{settings.MsaaSamples}x" : "OFF";

        _coloringValue.Text = $"{vs.ColoringMode} / {vs.InteriorMode}";
        _toneAuxValue.Text = $"{vs.ToneMapping} | Aux: {(snapshot.AuxChannelActive ? "Active" : "Off")}";
        _lightingShadowValue.Text = $"Az {vs.LightAzimuthDegrees:F0}° El {vs.LightElevationDegrees:F0}° | {(vs.HeightShadowsEnabled ? "Shadows" : "No Shad")}";
        string skyLabel = vs.SkyGradientEnabled ? " + Sky" : string.Empty;
        _materialSkyValue.Text = $"{vs.SurfaceMaterial} | W={vs.WaterLevel:F2}{skyLabel}";
        string ss2d = vs.TopDownSuperSample == TopDownSuperSampleMode.Off1x ? "1x" : $"{(int)vs.TopDownSuperSample}x{(int)vs.TopDownSuperSample}";
        _aaStatusValue.Text = $"2D {ss2d} | 3D Sparkle {(vs.AntiSparkleEnabled ? "ON" : "OFF")}";
        _progAaValue.Text = vs.ProgressiveAAEnabled
            ? $"{snapshot.ProgressiveSampleCount}/{snapshot.ProgressiveMaxSamples}{(snapshot.ProgressiveSampleCount >= snapshot.ProgressiveMaxSamples ? " (Converged)" : "")}"
            : "OFF";

        _computeStatusValue.Text = snapshot.IsComputing
            ? (snapshot.IsShowingPreview
                ? $"Preview -> {snapshot.ComputeProgress * 100f:F0}%"
                : $"Computing {snapshot.ComputeProgress * 100f:F0}%")
            : "Ready";
        _computeSubmitWaitValue.Text = $"{metrics.ComputeCpuSubmitMs:F2} / {metrics.ComputeCpuWaitMs:F2} ms";
        _computeGpuValue.Text = $"{metrics.ComputeGpuMs:F2} ms";
        string drawGpuText = metrics.DrawGpuMsPending ? "Pending" : $"{metrics.DrawGpuMs:F2}";
        _drawSubmitGpuValue.Text = $"{metrics.DrawCpuSubmitMs:F2} / {drawGpuText} ms";
        _gridBuildValue.Text = $"{metrics.GridBuildMs:F2} ms";
        _latencyValue.Text = $"{metrics.FirstFrameLatencyMs:F1} / {metrics.CompletionLatencyMs:F1} ms";
        _allocValue.Text = $"{metrics.ManagedAllocatedBytes / (1024d * 1024d):F2} MB";
        _lastNotificationValue.Text = snapshot.LastNotification;
    }

    private static Grid CreateCompactTable()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        return grid;
    }

    private static TextBlock AddCompactRow(Grid grid, ref int rowIndex, string label, bool monospace = false)
    {
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var keyBlock = new TextBlock
        {
            Text = label,
            Foreground = LabelBrush,
            FontSize = 11.5,
            Margin = new Thickness(0, 0, 8, 2),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetRow(keyBlock, rowIndex);
        Grid.SetColumn(keyBlock, 0);
        grid.Children.Add(keyBlock);

        var valBlock = new TextBlock
        {
            Text = "-",
            Foreground = ValueBrush,
            FontFamily = monospace ? new FontFamily("Consolas") : new FontFamily("Segoe UI"),
            FontWeight = FontWeights.SemiBold,
            FontSize = 11.5,
            Margin = new Thickness(0, 0, 0, 2),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetRow(valBlock, rowIndex);
        Grid.SetColumn(valBlock, 1);
        grid.Children.Add(valBlock);

        rowIndex++;
        return valBlock;
    }
}
