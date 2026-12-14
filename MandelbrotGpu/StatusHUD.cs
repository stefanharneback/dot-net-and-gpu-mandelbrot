using System.Windows.Controls;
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

    private readonly TextBlock _computeStatusValue;
    private readonly TextBlock _computeCpuSubmitValue;
    private readonly TextBlock _computeCpuWaitValue;
    private readonly TextBlock _computeGpuValue;
    private readonly TextBlock _drawCpuSubmitValue;
    private readonly TextBlock _drawGpuValue;
    private readonly TextBlock _gridBuildValue;
    private readonly TextBlock _firstFrameLatencyValue;
    private readonly TextBlock _completionLatencyValue;
    private readonly TextBlock _allocValue;
    private readonly TextBlock _lastNotificationValue;

    public StatusHUD(MandelbrotApp app)
        : base(app, "Live Status HUD", 36, 36, 440, 760)
    {
        var root = CreateRootPanel();

        Grid statusGrid = CreateTableGrid();
        int statusRow = 0;
        AddHeaderRow(statusGrid, ref statusRow, "PARAMETER", "CURRENT VALUE", "");
        _centerXValue = AddValueRow(statusGrid, ref statusRow, "Center X", monospaceValue: true);
        _centerYValue = AddValueRow(statusGrid, ref statusRow, "Center Y", monospaceValue: true);
        _zoomValue = AddValueRow(statusGrid, ref statusRow, "Zoom", monospaceValue: true);
        _fractalValue = AddValueRow(statusGrid, ref statusRow, "Fractal set");
        _presetValue = AddValueRow(statusGrid, ref statusRow, "Active preset");
        _parameterValue = AddValueRow(statusGrid, ref statusRow, "Set parameter", monospaceValue: true);
        _fpsValue = AddValueRow(statusGrid, ref statusRow, "FPS", monospaceValue: true);
        _precisionValue = AddValueRow(statusGrid, ref statusRow, "Active precision");
        _precisionHeadroomValue = AddValueRow(statusGrid, ref statusRow, "Precision headroom");
        _iterationsValue = AddValueRow(statusGrid, ref statusRow, "Iterations", monospaceValue: true);
        _autoIterationsValue = AddValueRow(statusGrid, ref statusRow, "Auto iterations");
        _paletteValue = AddValueRow(statusGrid, ref statusRow, "Palette");
        _heightScaleValue = AddValueRow(statusGrid, ref statusRow, "Height scale", monospaceValue: true);
        root.Children.Add(CreateCard("Fractal Status", statusGrid));

        Grid renderStateGrid = CreateTableGrid();
        int renderStateRow = 0;
        AddHeaderRow(renderStateGrid, ref renderStateRow, "RENDER STATE", "CURRENT VALUE", "");
        _profileValue = AddValueRow(renderStateGrid, ref renderStateRow, "Profile");
        _computeGridValue = AddValueRow(renderStateGrid, ref renderStateRow, "Compute grid", monospaceValue: true);
        _renderMeshValue = AddValueRow(renderStateGrid, ref renderStateRow, "Render mesh", monospaceValue: true);
        _adaptiveValue = AddValueRow(renderStateGrid, ref renderStateRow, "Adaptive resolution");
        _shadingValue = AddValueRow(renderStateGrid, ref renderStateRow, "Shading");
        _wireframeValue = AddValueRow(renderStateGrid, ref renderStateRow, "Wireframe");
        _gridValue = AddValueRow(renderStateGrid, ref renderStateRow, "Grid overlay");
        _viewModeValue = AddValueRow(renderStateGrid, ref renderStateRow, "View mode");
        _vsyncValue = AddValueRow(renderStateGrid, ref renderStateRow, "VSync");
        _msaaValue = AddValueRow(renderStateGrid, ref renderStateRow, "MSAA");
        root.Children.Add(CreateCard("Render State", renderStateGrid));

        Grid performanceGrid = CreateTableGrid();
        int performanceRow = 0;
        AddHeaderRow(performanceGrid, ref performanceRow, "METRIC", "LATEST SAMPLE", "");
        _computeStatusValue = AddValueRow(performanceGrid, ref performanceRow, "Compute status");
        _computeCpuSubmitValue = AddValueRow(performanceGrid, ref performanceRow, "Compute CPU submit", monospaceValue: true);
        _computeCpuWaitValue = AddValueRow(performanceGrid, ref performanceRow, "Compute CPU wait", monospaceValue: true);
        _computeGpuValue = AddValueRow(performanceGrid, ref performanceRow, "Compute GPU exec", monospaceValue: true);
        _drawCpuSubmitValue = AddValueRow(performanceGrid, ref performanceRow, "Draw CPU submit", monospaceValue: true);
        _drawGpuValue = AddValueRow(performanceGrid, ref performanceRow, "Draw GPU exec", monospaceValue: true);
        _gridBuildValue = AddValueRow(performanceGrid, ref performanceRow, "Grid rebuild", monospaceValue: true);
        _firstFrameLatencyValue = AddValueRow(performanceGrid, ref performanceRow, "First-frame latency", monospaceValue: true);
        _completionLatencyValue = AddValueRow(performanceGrid, ref performanceRow, "Completion latency", monospaceValue: true);
        _allocValue = AddValueRow(performanceGrid, ref performanceRow, "Managed alloc", monospaceValue: true);
        _lastNotificationValue = AddValueRow(performanceGrid, ref performanceRow, "Last action");
        root.Children.Add(CreateCard("Performance", performanceGrid));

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
        PerformanceMetrics metrics = snapshot.Metrics;

        _centerXValue.Text = snapshot.CenterX.ToString("G17");
        _centerYValue.Text = snapshot.CenterY.ToString("G17");
        _zoomValue.Text = $"{snapshot.Zoom:0.###e+0}x";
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
        _paletteValue.Text = snapshot.PaletteName;
        _heightScaleValue.Text = snapshot.HeightScale.ToString("F2");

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

        _computeStatusValue.Text = snapshot.IsComputing
            ? (snapshot.IsShowingPreview
                ? $"Preview -> Refining {snapshot.ComputeProgress * 100f:F0}%"
                : $"Computing {snapshot.ComputeProgress * 100f:F0}%")
            : "Ready";
        _computeCpuSubmitValue.Text = $"{metrics.ComputeCpuSubmitMs:F2} ms";
        _computeCpuWaitValue.Text = $"{metrics.ComputeCpuWaitMs:F2} ms";
        _computeGpuValue.Text = $"{metrics.ComputeGpuMs:F2} ms";
        _drawCpuSubmitValue.Text = $"{metrics.DrawCpuSubmitMs:F2} ms";
        _drawGpuValue.Text = metrics.DrawGpuMsPending ? "Pending..." : $"{metrics.DrawGpuMs:F2} ms";
        _gridBuildValue.Text = $"{metrics.GridBuildMs:F2} ms";
        _firstFrameLatencyValue.Text = $"{metrics.FirstFrameLatencyMs:F2} ms";
        _completionLatencyValue.Text = $"{metrics.CompletionLatencyMs:F2} ms";
        _allocValue.Text = $"{metrics.ManagedAllocatedBytes / (1024d * 1024d):F2} MB";
        _lastNotificationValue.Text = snapshot.LastNotification;
    }
}
