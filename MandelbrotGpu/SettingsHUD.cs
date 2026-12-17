using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;

namespace MandelbrotGpu;

public sealed class SettingsHUD : HudWindowBase
{
    private const string DarkThemeResourcesXaml = """
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
    <Style TargetType="{x:Type Button}">
        <Setter Property="Background" Value="#212838"/>
        <Setter Property="Foreground" Value="#EAF2FF"/>
        <Setter Property="BorderBrush" Value="#3C4B64"/>
        <Setter Property="BorderThickness" Value="1"/>
        <Setter Property="Padding" Value="6,3"/>
        <Setter Property="FontSize" Value="11.5"/>
        <Setter Property="FontWeight" Value="SemiBold"/>
        <Setter Property="Focusable" Value="False"/>
        <Setter Property="Cursor" Value="Hand"/>
        <Setter Property="Template">
            <Setter.Value>
                <ControlTemplate TargetType="{x:Type Button}">
                    <Border x:Name="Bd"
                            Background="{TemplateBinding Background}"
                            BorderBrush="{TemplateBinding BorderBrush}"
                            BorderThickness="{TemplateBinding BorderThickness}"
                            CornerRadius="4"
                            Padding="{TemplateBinding Padding}">
                        <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property="IsMouseOver" Value="True">
                            <Setter TargetName="Bd" Property="Background" Value="#29364C"/>
                            <Setter TargetName="Bd" Property="BorderBrush" Value="#00BEFF"/>
                        </Trigger>
                        <Trigger Property="IsPressed" Value="True">
                            <Setter TargetName="Bd" Property="Background" Value="#1B4F6B"/>
                        </Trigger>
                        <Trigger Property="IsEnabled" Value="False">
                            <Setter Property="Opacity" Value="0.45"/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style TargetType="{x:Type CheckBox}">
        <Setter Property="Foreground" Value="#E6EEFA"/>
        <Setter Property="FontSize" Value="11.5"/>
        <Setter Property="Focusable" Value="False"/>
        <Setter Property="Cursor" Value="Hand"/>
        <Setter Property="VerticalAlignment" Value="Center"/>
        <Setter Property="Template">
            <Setter.Value>
                <ControlTemplate TargetType="{x:Type CheckBox}">
                    <StackPanel Orientation="Horizontal" VerticalAlignment="Center" Background="Transparent">
                        <Border x:Name="Box"
                                Width="14" Height="14"
                                CornerRadius="3"
                                BorderThickness="1"
                                BorderBrush="#4C5E7A"
                                Background="#141822"
                                Margin="0,0,5,0"
                                VerticalAlignment="Center">
                            <Path x:Name="CheckMark"
                                  Visibility="Collapsed"
                                  Data="M 2 6 L 5 9 L 10 2.5"
                                  Stroke="#08111A"
                                  StrokeThickness="2"
                                  StrokeStartLineCap="Round"
                                  StrokeEndLineCap="Round"
                                  VerticalAlignment="Center"
                                  HorizontalAlignment="Center"/>
                        </Border>
                        <ContentPresenter VerticalAlignment="Center"/>
                    </StackPanel>
                    <ControlTemplate.Triggers>
                        <Trigger Property="IsChecked" Value="True">
                            <Setter TargetName="Box" Property="Background" Value="#00BEFF"/>
                            <Setter TargetName="Box" Property="BorderBrush" Value="#4DD5FF"/>
                            <Setter TargetName="CheckMark" Property="Visibility" Value="Visible"/>
                        </Trigger>
                        <Trigger Property="IsMouseOver" Value="True">
                            <Setter TargetName="Box" Property="BorderBrush" Value="#00BEFF"/>
                        </Trigger>
                        <Trigger Property="IsEnabled" Value="False">
                            <Setter Property="Opacity" Value="0.45"/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style TargetType="{x:Type ComboBoxItem}">
        <Setter Property="Background" Value="#181C26"/>
        <Setter Property="Foreground" Value="#F0F4FF"/>
        <Setter Property="Padding" Value="7,4"/>
        <Setter Property="FontSize" Value="11.5"/>
        <Setter Property="Template">
            <Setter.Value>
                <ControlTemplate TargetType="{x:Type ComboBoxItem}">
                    <Border x:Name="Bd" Background="{TemplateBinding Background}" Padding="{TemplateBinding Padding}">
                        <ContentPresenter/>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property="IsHighlighted" Value="True">
                            <Setter TargetName="Bd" Property="Background" Value="#25486A"/>
                        </Trigger>
                        <Trigger Property="IsSelected" Value="True">
                            <Setter TargetName="Bd" Property="Background" Value="#1B5D7E"/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style TargetType="{x:Type ComboBox}">
        <Setter Property="Background" Value="#161B25"/>
        <Setter Property="Foreground" Value="#F0F4FF"/>
        <Setter Property="BorderBrush" Value="#3C4B64"/>
        <Setter Property="BorderThickness" Value="1"/>
        <Setter Property="FontSize" Value="11.5"/>
        <Setter Property="Height" Value="24"/>
        <Setter Property="Focusable" Value="False"/>
        <Setter Property="Cursor" Value="Hand"/>
        <Setter Property="Template">
            <Setter.Value>
                <ControlTemplate TargetType="{x:Type ComboBox}">
                    <Grid>
                        <ToggleButton x:Name="ToggleButton"
                                      IsChecked="{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}"
                                      Focusable="False"
                                      ClickMode="Press">
                            <ToggleButton.Template>
                                <ControlTemplate TargetType="{x:Type ToggleButton}">
                                    <Border x:Name="Bd"
                                            Background="#161B25"
                                            BorderBrush="#3C4B64"
                                            BorderThickness="1"
                                            CornerRadius="4">
                                        <Grid>
                                            <Grid.ColumnDefinitions>
                                                <ColumnDefinition Width="*"/>
                                                <ColumnDefinition Width="18"/>
                                            </Grid.ColumnDefinitions>
                                            <TextBlock x:Name="Placeholder"
                                                       Grid.Column="0"
                                                       Text="Custom"
                                                       Foreground="#9EB0CA"
                                                       Margin="6,0,2,0"
                                                       VerticalAlignment="Center"
                                                       Visibility="Collapsed"/>
                                            <Path Grid.Column="1"
                                                  Data="M 0 0 L 4 4 L 8 0 Z"
                                                  Fill="#B8C8DF"
                                                  HorizontalAlignment="Center"
                                                  VerticalAlignment="Center"/>
                                        </Grid>
                                    </Border>
                                    <ControlTemplate.Triggers>
                                        <Trigger Property="IsMouseOver" Value="True">
                                            <Setter TargetName="Bd" Property="BorderBrush" Value="#00BEFF"/>
                                        </Trigger>
                                        <DataTrigger Binding="{Binding SelectedIndex, RelativeSource={RelativeSource AncestorType={x:Type ComboBox}}}" Value="-1">
                                            <Setter TargetName="Placeholder" Property="Visibility" Value="Visible"/>
                                        </DataTrigger>
                                    </ControlTemplate.Triggers>
                                </ControlTemplate>
                            </ToggleButton.Template>
                        </ToggleButton>
                        <ContentPresenter x:Name="ContentSite"
                                          IsHitTestVisible="False"
                                          TextElement.Foreground="#F0F4FF"
                                          Content="{TemplateBinding SelectionBoxItem}"
                                          ContentTemplate="{TemplateBinding SelectionBoxItemTemplate}"
                                          Margin="6,0,20,0"
                                          VerticalAlignment="Center"
                                          HorizontalAlignment="Left"/>
                        <Popup x:Name="PART_Popup"
                               Placement="Bottom"
                               IsOpen="{TemplateBinding IsDropDownOpen}"
                               AllowsTransparency="True"
                               Focusable="False"
                               PopupAnimation="Fade">
                            <Border MinWidth="{TemplateBinding ActualWidth}"
                                    MaxHeight="{TemplateBinding MaxDropDownHeight}"
                                    Background="#181C26"
                                    BorderBrush="#00BEFF"
                                    BorderThickness="1"
                                    CornerRadius="4"
                                    Margin="0,2,0,0">
                                <ScrollViewer SnapsToDevicePixels="True" VerticalScrollBarVisibility="Auto">
                                    <StackPanel IsItemsHost="True" KeyboardNavigation.DirectionalNavigation="Contained"/>
                                </ScrollViewer>
                            </Border>
                        </Popup>
                    </Grid>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style TargetType="{x:Type Slider}">
        <Setter Property="Focusable" Value="False"/>
        <Setter Property="Height" Value="18"/>
        <Setter Property="IsMoveToPointEnabled" Value="True"/>
        <Setter Property="Cursor" Value="Hand"/>
        <Setter Property="Template">
            <Setter.Value>
                <ControlTemplate TargetType="{x:Type Slider}">
                    <Grid VerticalAlignment="Center">
                        <Border Height="4" Background="#2A3244" CornerRadius="2"/>
                        <Track x:Name="PART_Track">
                            <Track.DecreaseRepeatButton>
                                <RepeatButton Command="Slider.DecreaseLarge" Focusable="False">
                                    <RepeatButton.Template>
                                        <ControlTemplate TargetType="{x:Type RepeatButton}">
                                            <Border Height="4" Background="#00BEFF" CornerRadius="2"/>
                                        </ControlTemplate>
                                    </RepeatButton.Template>
                                </RepeatButton>
                            </Track.DecreaseRepeatButton>
                            <Track.IncreaseRepeatButton>
                                <RepeatButton Command="Slider.IncreaseLarge" Focusable="False">
                                    <RepeatButton.Template>
                                        <ControlTemplate TargetType="{x:Type RepeatButton}">
                                            <Border Height="4" Background="Transparent"/>
                                        </ControlTemplate>
                                    </RepeatButton.Template>
                                </RepeatButton>
                            </Track.IncreaseRepeatButton>
                            <Track.Thumb>
                                <Thumb Focusable="False">
                                    <Thumb.Template>
                                        <ControlTemplate TargetType="{x:Type Thumb}">
                                            <Ellipse Width="12" Height="12" Fill="#E8F6FF" Stroke="#00BEFF" StrokeThickness="1.5"/>
                                        </ControlTemplate>
                                    </Thumb.Template>
                                </Thumb>
                            </Track.Thumb>
                        </Track>
                    </Grid>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>
</ResourceDictionary>
""";

    private readonly DispatcherTimer _timer;
    private bool _isSyncingFromSnapshot;
    private int _populatedPresetFractalIndex = -1;

    private readonly ComboBox _fractalCombo;
    private readonly ComboBox _presetCombo;
    private readonly Slider _iterationsSlider;
    private readonly TextBlock _iterationsReadout;
    private readonly CheckBox _autoIterCheck;
    private readonly Button _viewToggleBtn;
    private readonly Button _juliaSeedBtn;
    private readonly CheckBox _juliaAnimCheck;
    private readonly TextBlock _juliaParamReadout;

    private readonly ComboBox _profileCombo;
    private readonly ComboBox _precisionCombo;
    private readonly ComboBox _resolutionCombo;
    private readonly CheckBox _adaptiveResCheck;
    private readonly CheckBox _vsyncCheck;

    private readonly ComboBox _paletteCombo;
    private readonly ComboBox _toneMapCombo;
    private readonly ComboBox _colorModeCombo;
    private readonly ComboBox _interiorCombo;
    private readonly Slider _cyclesSlider;
    private readonly TextBlock _cyclesReadout;
    private readonly Slider _phaseSlider;
    private readonly TextBlock _phaseReadout;
    private readonly CheckBox _phaseAnimCheck;

    private readonly ComboBox _shadingCombo;
    private readonly ComboBox _materialCombo;
    private readonly ComboBox _heightSourceCombo;
    private readonly CheckBox _shadowsCheck;
    private readonly CheckBox _skyCheck;
    private readonly CheckBox _wireframeCheck;
    private readonly CheckBox _gridCheck;
    private readonly Slider _heightScaleSlider;
    private readonly TextBlock _heightScaleReadout;
    private readonly Slider _heightCurveSlider;
    private readonly TextBlock _heightCurveReadout;
    private readonly Slider _waterSlider;
    private readonly TextBlock _waterReadout;
    private readonly Slider _sunAzSlider;
    private readonly TextBlock _sunAzReadout;
    private readonly Slider _sunElSlider;
    private readonly TextBlock _sunElReadout;

    private readonly ComboBox _topDownAaCombo;
    private readonly CheckBox _antiSparkleCheck;
    private readonly CheckBox _progAaCheck;
    private readonly TextBlock _progAaReadout;

    internal static ResourceDictionary CreateDarkThemeResources() =>
        (ResourceDictionary)XamlReader.Parse(DarkThemeResourcesXaml);

    public SettingsHUD(MandelbrotApp app)
        : base(app, "Controls & Settings HUD", 1444, 16, 460, 980)
    {
        Resources.MergedDictionaries.Add(CreateDarkThemeResources());

        var root = CreateRootPanel();

        // Header strip
        var headerBar = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var headerButtons = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(headerButtons, Dock.Right);

        var resetVisualsBtn = new Button { Content = "Reset Visuals", Margin = new Thickness(0, 0, 6, 0) };
        resetVisualsBtn.Click += (_, _) => App.EnqueueUiAction(static a => a.ResetVisualSettings());
        var resetViewBtn = new Button { Content = "Reset View (R)" };
        resetViewBtn.Click += (_, _) => App.EnqueueUiAction(static a => a.TriggerResetView());
        headerButtons.Children.Add(resetVisualsBtn);
        headerButtons.Children.Add(resetViewBtn);
        headerBar.Children.Add(headerButtons);

        headerBar.Children.Add(new TextBlock
        {
            Text = "Interactive Controls",
            Foreground = AccentBrush,
            FontWeight = FontWeights.Bold,
            FontSize = 15,
            VerticalAlignment = VerticalAlignment.Center
        });
        root.Children.Add(headerBar);

        // Card 1: Fractal & Navigation
        Grid fractalGrid = CreateTwoColumnGrid();
        _fractalCombo = AddLabeledComboBox(fractalGrid, 0, 0, "Fractal (T)", App.FractalNames);
        _fractalCombo.SelectionChanged += (_, _) =>
        {
            if (_isSyncingFromSnapshot || _fractalCombo.SelectedIndex < 0) return;
            int idx = _fractalCombo.SelectedIndex;
            App.EnqueueUiAction(a => a.SetFractalByIndex(idx));
        };

        _presetCombo = AddLabeledComboBox(fractalGrid, 0, 1, "Preset (1..6)", App.GetPresetNamesForFractal(0));
        _populatedPresetFractalIndex = 0;
        _presetCombo.SelectionChanged += (_, _) =>
        {
            if (_isSyncingFromSnapshot || _presetCombo.SelectedIndex < 0) return;
            int idx = _presetCombo.SelectedIndex;
            App.EnqueueUiAction(a => a.ApplyPresetByIndex(idx));
        };

        // Iterations row (left) + View/Auto toggles (right)
        var iterPanel = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(0, 2, 6, 2) };
        var iterHeader = new DockPanel();
        _iterationsReadout = new TextBlock
        {
            Text = "256",
            Foreground = ValueBrush,
            FontFamily = new FontFamily("Consolas"),
            FontWeight = FontWeights.SemiBold,
            FontSize = 11.5
        };
        DockPanel.SetDock(_iterationsReadout, Dock.Right);
        iterHeader.Children.Add(_iterationsReadout);
        iterHeader.Children.Add(new TextBlock { Text = "Iterations (I / K)", Foreground = LabelBrush, FontSize = 11 });
        iterPanel.Children.Add(iterHeader);

        var iterControlRow = new Grid { Margin = new Thickness(0, 1, 0, 0) };
        iterControlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        iterControlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        iterControlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        _iterationsSlider = new Slider
        {
            Minimum = Math.Log(IterationController.MinIterationLimit),
            Maximum = Math.Log(IterationController.MaxIterationLimit),
            SmallChange = 0.05,
            LargeChange = 0.25
        };
        _iterationsSlider.ValueChanged += (_, _) =>
        {
            if (_isSyncingFromSnapshot) return;
            int value = (int)Math.Round(Math.Exp(_iterationsSlider.Value));
            _iterationsReadout.Text = value.ToString("N0");
            App.EnqueueUiAction(a => a.SetMaxIterationsManual(value));
        };
        Grid.SetColumn(_iterationsSlider, 0);
        iterControlRow.Children.Add(_iterationsSlider);

        var iterDecBtn = new Button { Content = "-", Padding = new Thickness(0), Margin = new Thickness(4, 0, 2, 0), Height = 20 };
        iterDecBtn.Click += (_, _) => App.EnqueueUiAction(static a => a.StepIterations(increase: false));
        Grid.SetColumn(iterDecBtn, 1);
        iterControlRow.Children.Add(iterDecBtn);

        var iterIncBtn = new Button { Content = "+", Padding = new Thickness(0), Margin = new Thickness(2, 0, 0, 0), Height = 20 };
        iterIncBtn.Click += (_, _) => App.EnqueueUiAction(static a => a.StepIterations(increase: true));
        Grid.SetColumn(iterIncBtn, 2);
        iterControlRow.Children.Add(iterIncBtn);
        iterPanel.Children.Add(iterControlRow);
        PlaceInGrid(fractalGrid, iterPanel, 1, 0);

        var rightNavPanel = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(6, 2, 0, 2) };
        var topCheckStrip = new Grid();
        topCheckStrip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topCheckStrip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _autoIterCheck = new CheckBox { Content = "Auto Iter (U)" };
        _autoIterCheck.Click += (_, _) =>
        {
            if (_isSyncingFromSnapshot) return;
            bool enabled = _autoIterCheck.IsChecked == true;
            App.EnqueueUiAction(a => a.SetAutoIterationsEnabled(enabled));
        };
        Grid.SetColumn(_autoIterCheck, 0);
        topCheckStrip.Children.Add(_autoIterCheck);

        _viewToggleBtn = new Button { Content = "2D / 3D (Space)", Padding = new Thickness(4, 2, 4, 2) };
        _viewToggleBtn.Click += (_, _) =>
        {
            bool targetTopDown = App.GetHudSnapshot().CameraViewMode.StartsWith("3D", StringComparison.OrdinalIgnoreCase);
            App.EnqueueUiAction(a => a.SetViewTopDown(targetTopDown));
        };
        Grid.SetColumn(_viewToggleBtn, 1);
        topCheckStrip.Children.Add(_viewToggleBtn);
        rightNavPanel.Children.Add(topCheckStrip);

        var juliaStrip = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        juliaStrip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Auto) });
        juliaStrip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Auto) });
        juliaStrip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _juliaSeedBtn = new Button { Content = "Julia Seed (J)", Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(0, 0, 6, 0) };
        _juliaSeedBtn.Click += (_, _) => App.EnqueueUiAction(static a => a.TriggerCycleJuliaSeed());
        Grid.SetColumn(_juliaSeedBtn, 0);
        juliaStrip.Children.Add(_juliaSeedBtn);

        _juliaAnimCheck = new CheckBox { Content = "Anim (Y)", Margin = new Thickness(0, 0, 6, 0) };
        _juliaAnimCheck.Click += (_, _) =>
        {
            if (_isSyncingFromSnapshot) return;
            bool enabled = _juliaAnimCheck.IsChecked == true;
            App.EnqueueUiAction(a => a.SetJuliaAnimationEnabled(enabled));
        };
        Grid.SetColumn(_juliaAnimCheck, 1);
        juliaStrip.Children.Add(_juliaAnimCheck);

        _juliaParamReadout = new TextBlock
        {
            Text = "",
            Foreground = HintBrush,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 10.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(_juliaParamReadout, 2);
        juliaStrip.Children.Add(_juliaParamReadout);
        rightNavPanel.Children.Add(juliaStrip);
        PlaceInGrid(fractalGrid, rightNavPanel, 1, 1);

        root.Children.Add(CreateCard("Fractal & View", fractalGrid, new Thickness(10, 6, 10, 7), new Thickness(0, 0, 0, 6), 13));

        // Card 2: Performance & Precision
        Grid perfGrid = CreateTwoColumnGrid();
        _profileCombo = AddLabeledComboBox(perfGrid, 0, 0, "Profile (N)", ["Latency", "Balanced", "Quality", "Screenshot"]);
        _profileCombo.SelectionChanged += (_, _) =>
        {
            if (_isSyncingFromSnapshot || _profileCombo.SelectedIndex < 0) return;
            var profile = (PerformanceProfile)_profileCombo.SelectedIndex;
            App.EnqueueUiAction(a => a.ApplyPerformanceProfile(profile));
        };

        _precisionCombo = AddLabeledComboBox(perfGrid, 0, 1, "Precision (M)", ["Auto", "ForceFP32", "ForceDF64", "ForceFP64", "Perturbation"]);
        _precisionCombo.SelectionChanged += (_, _) =>
        {
            if (_isSyncingFromSnapshot || _precisionCombo.SelectedIndex < 0) return;
            var mode = (PrecisionMode)_precisionCombo.SelectedIndex;
            App.EnqueueUiAction(a => a.SetPrecisionMode(mode));
        };

        _resolutionCombo = AddLabeledComboBox(perfGrid, 1, 0, "Compute / Mesh (G)", App.ResolutionTierLabels);
        _resolutionCombo.SelectionChanged += (_, _) =>
        {
            if (_isSyncingFromSnapshot || _resolutionCombo.SelectedIndex < 0) return;
            int idx = _resolutionCombo.SelectedIndex;
            App.EnqueueUiAction(a => a.SetResolutionTierIndex(idx));
        };

        var perfChecks = new Grid { Margin = new Thickness(6, 12, 0, 2) };
        perfChecks.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        perfChecks.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _adaptiveResCheck = new CheckBox { Content = "Adaptive Res (O)" };
        _adaptiveResCheck.Click += (_, _) =>
        {
            if (_isSyncingFromSnapshot) return;
            bool enabled = _adaptiveResCheck.IsChecked == true;
            App.EnqueueUiAction(a => a.SetAdaptiveResolutionEnabled(enabled));
        };
        Grid.SetColumn(_adaptiveResCheck, 0);
        perfChecks.Children.Add(_adaptiveResCheck);

        _vsyncCheck = new CheckBox { Content = "VSync (V)" };
        _vsyncCheck.Click += (_, _) =>
        {
            if (_isSyncingFromSnapshot) return;
            bool enabled = _vsyncCheck.IsChecked == true;
            App.EnqueueUiAction(a => a.SetVSyncEnabled(enabled));
        };
        Grid.SetColumn(_vsyncCheck, 1);
        perfChecks.Children.Add(_vsyncCheck);
        PlaceInGrid(perfGrid, perfChecks, 1, 1);

        root.Children.Add(CreateCard("Performance & Precision", perfGrid, new Thickness(10, 6, 10, 7), new Thickness(0, 0, 0, 6), 13));

        // Card 3: Colors & Patterns (2A / 2B)
        Grid colorGrid = CreateTwoColumnGrid();
        _paletteCombo = AddLabeledComboBox(colorGrid, 0, 0, "Palette (C)", App.PaletteNames);
        _paletteCombo.SelectionChanged += (_, _) =>
        {
            if (_isSyncingFromSnapshot || _paletteCombo.SelectedIndex < 0) return;
            int idx = _paletteCombo.SelectedIndex;
            App.EnqueueUiAction(a => a.SetPaletteIndex(idx));
        };

        _toneMapCombo = AddLabeledComboBox(colorGrid, 0, 1, "Tone Mapping", ["Reinhard", "ACES Filmic"]);
        _toneMapCombo.SelectionChanged += (_, _) =>
        {
            if (_isSyncingFromSnapshot || _toneMapCombo.SelectedIndex < 0) return;
            var mode = (ToneMappingMode)_toneMapCombo.SelectedIndex;
            PushVisualUpdate(vs => vs with { ToneMapping = mode });
        };

        _colorModeCombo = AddLabeledComboBox(colorGrid, 1, 0, "Color Mode (2A/2B)", ["Classic", "Distance Glow", "Orbit Trap", "Stripe Avg", "Combined"]);
        _colorModeCombo.SelectionChanged += (_, _) =>
        {
            if (_isSyncingFromSnapshot || _colorModeCombo.SelectedIndex < 0) return;
            var mode = (ColoringMode)_colorModeCombo.SelectedIndex;
            PushVisualUpdate(vs => vs with { ColoringMode = mode });
        };

        _interiorCombo = AddLabeledComboBox(colorGrid, 1, 1, "Interior (2A/2B)", ["Black", "Deep Glass", "Cycle Phase"]);
        _interiorCombo.SelectionChanged += (_, _) =>
        {
            if (_isSyncingFromSnapshot || _interiorCombo.SelectedIndex < 0) return;
            var mode = (InteriorColorMode)_interiorCombo.SelectedIndex;
            PushVisualUpdate(vs => vs with { InteriorMode = mode });
        };

        (_cyclesSlider, _cyclesReadout) = AddLabeledSlider(
            colorGrid, 2, 0, "Palette Cycles",
            VisualSettings.MinPaletteCyclesMultiplier,
            VisualSettings.MaxPaletteCyclesMultiplier,
            1.0,
            v => $"{v:F2}x");
        _cyclesSlider.ValueChanged += (_, _) =>
        {
            float val = (float)_cyclesSlider.Value;
            _cyclesReadout.Text = $"{val:F2}x";
            if (_isSyncingFromSnapshot) return;
            PushVisualUpdate(vs => vs with { PaletteCyclesMultiplier = val });
        };

        var phasePanel = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(6, 2, 0, 2) };
        var phaseHeader = new DockPanel();
        _phaseAnimCheck = new CheckBox { Content = "Anim", Margin = new Thickness(6, 0, 0, 0) };
        _phaseAnimCheck.Click += (_, _) =>
        {
            if (_isSyncingFromSnapshot) return;
            bool enabled = _phaseAnimCheck.IsChecked == true;
            PushVisualUpdate(vs => vs with { PaletteAnimate = enabled });
        };
        DockPanel.SetDock(_phaseAnimCheck, Dock.Right);
        phaseHeader.Children.Add(_phaseAnimCheck);

        _phaseReadout = new TextBlock
        {
            Text = "0.00",
            Foreground = ValueBrush,
            FontFamily = new FontFamily("Consolas"),
            FontWeight = FontWeights.SemiBold,
            FontSize = 11
        };
        DockPanel.SetDock(_phaseReadout, Dock.Right);
        phaseHeader.Children.Add(_phaseReadout);
        phaseHeader.Children.Add(new TextBlock { Text = "Phase Offset", Foreground = LabelBrush, FontSize = 11 });
        phasePanel.Children.Add(phaseHeader);

        _phaseSlider = new Slider { Minimum = 0.0, Maximum = 0.999, SmallChange = 0.01, LargeChange = 0.05 };
        _phaseSlider.ValueChanged += (_, _) =>
        {
            float val = (float)_phaseSlider.Value;
            _phaseReadout.Text = $"{val:F2}";
            if (_isSyncingFromSnapshot) return;
            PushVisualUpdate(vs => vs with { PalettePhase = val });
        };
        phasePanel.Children.Add(_phaseSlider);
        PlaceInGrid(colorGrid, phasePanel, 2, 1);

        root.Children.Add(CreateCard("Colors & Patterns (2A / 2B)", colorGrid, new Thickness(10, 6, 10, 7), new Thickness(0, 0, 0, 6), 13));

        // Card 4: 3D Depth, Lighting & Surface (2C)
        Grid reliefGrid = CreateTwoColumnGrid();
        _shadingCombo = AddLabeledComboBox(reliefGrid, 0, 0, "3D Shading (L)", ["Simplified", "Full", "SoftAO"]);
        _shadingCombo.SelectionChanged += (_, _) =>
        {
            if (_isSyncingFromSnapshot || _shadingCombo.SelectedIndex < 0) return;
            var mode = (ShadingMode)_shadingCombo.SelectedIndex;
            App.EnqueueUiAction(a => a.SetShadingMode(mode));
        };

        _materialCombo = AddLabeledComboBox(reliefGrid, 0, 1, "Surface Material", ["Standard", "Metallic PBR"]);
        _materialCombo.SelectionChanged += (_, _) =>
        {
            if (_isSyncingFromSnapshot || _materialCombo.SelectedIndex < 0) return;
            var mode = (SurfaceMaterialMode)_materialCombo.SelectedIndex;
            PushVisualUpdate(vs => vs with { SurfaceMaterial = mode });
        };

        _heightSourceCombo = AddLabeledComboBox(reliefGrid, 1, 0, "Height Source", ["Smooth Iter", "Distance Est", "Blended"]);
        _heightSourceCombo.SelectionChanged += (_, _) =>
        {
            if (_isSyncingFromSnapshot || _heightSourceCombo.SelectedIndex < 0) return;
            var mode = (HeightSourceMode)_heightSourceCombo.SelectedIndex;
            PushVisualUpdate(vs => vs with { HeightSource = mode });
        };

        var reliefCheckGrid = new Grid { Margin = new Thickness(6, 4, 0, 0) };
        reliefCheckGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        reliefCheckGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        reliefCheckGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        reliefCheckGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _shadowsCheck = new CheckBox { Content = "Soft Shadows", Margin = new Thickness(0, 0, 0, 2) };
        _shadowsCheck.Click += (_, _) =>
        {
            if (_isSyncingFromSnapshot) return;
            bool enabled = _shadowsCheck.IsChecked == true;
            PushVisualUpdate(vs => vs with { HeightShadowsEnabled = enabled });
        };
        PlaceInGrid(reliefCheckGrid, _shadowsCheck, 0, 0);

        _skyCheck = new CheckBox { Content = "Sky Grad", Margin = new Thickness(0, 0, 0, 2) };
        _skyCheck.Click += (_, _) =>
        {
            if (_isSyncingFromSnapshot) return;
            bool enabled = _skyCheck.IsChecked == true;
            PushVisualUpdate(vs => vs with { SkyGradientEnabled = enabled });
        };
        PlaceInGrid(reliefCheckGrid, _skyCheck, 0, 1);

        _wireframeCheck = new CheckBox { Content = "Wire (F)" };
        _wireframeCheck.Click += (_, _) =>
        {
            if (_isSyncingFromSnapshot) return;
            bool enabled = _wireframeCheck.IsChecked == true;
            App.EnqueueUiAction(a => a.SetWireframeEnabled(enabled));
        };
        PlaceInGrid(reliefCheckGrid, _wireframeCheck, 1, 0);

        _gridCheck = new CheckBox { Content = "Floor Grid" };
        _gridCheck.Click += (_, _) =>
        {
            if (_isSyncingFromSnapshot) return;
            bool enabled = _gridCheck.IsChecked == true;
            App.EnqueueUiAction(a => a.SetGridVisible(enabled));
        };
        PlaceInGrid(reliefCheckGrid, _gridCheck, 1, 1);
        PlaceInGrid(reliefGrid, reliefCheckGrid, 1, 1);

        (_heightScaleSlider, _heightScaleReadout) = AddLabeledSlider(
            reliefGrid, 2, 0, "Height (PgUp/Dn)", 0.05, 3.0, 0.6, v => $"{v:F2}");
        _heightScaleSlider.ValueChanged += (_, _) =>
        {
            float val = (float)_heightScaleSlider.Value;
            _heightScaleReadout.Text = $"{val:F2}";
            if (_isSyncingFromSnapshot) return;
            App.EnqueueUiAction(a => a.SetHeightScale(val));
        };

        (_heightCurveSlider, _heightCurveReadout) = AddLabeledSlider(
            reliefGrid, 2, 1, "Height Curve",
            VisualSettings.MinHeightCurvePower,
            VisualSettings.MaxHeightCurvePower,
            1.0,
            v => $"{v:F2}");
        _heightCurveSlider.ValueChanged += (_, _) =>
        {
            float val = (float)_heightCurveSlider.Value;
            _heightCurveReadout.Text = $"{val:F2}";
            if (_isSyncingFromSnapshot) return;
            PushVisualUpdate(vs => vs with { HeightCurvePower = val });
        };

        (_waterSlider, _waterReadout) = AddLabeledSlider(
            reliefGrid, 3, 0, "Water Level",
            VisualSettings.MinWaterLevel,
            VisualSettings.MaxWaterLevel,
            0.0,
            v => $"{v:F2}");
        _waterSlider.ValueChanged += (_, _) =>
        {
            float val = (float)_waterSlider.Value;
            _waterReadout.Text = $"{val:F2}";
            if (_isSyncingFromSnapshot) return;
            PushVisualUpdate(vs => vs with { WaterLevel = val });
        };

        var sunPairGrid = new Grid { Margin = new Thickness(6, 2, 0, 2) };
        sunPairGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sunPairGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        sunPairGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        (_sunAzSlider, _sunAzReadout) = BuildMiniSliderPanel(
            "Sun Az", VisualSettings.MinLightAzimuthDegrees, VisualSettings.MaxLightAzimuthDegrees,
            VisualSettings.DefaultLightAzimuthDegrees, v => $"{v:F0}°", out StackPanel azPanel);
        _sunAzSlider.ValueChanged += (_, _) =>
        {
            float val = (float)_sunAzSlider.Value;
            _sunAzReadout.Text = $"{val:F0}°";
            if (_isSyncingFromSnapshot) return;
            PushVisualUpdate(vs => vs with { LightAzimuthDegrees = val });
        };
        Grid.SetColumn(azPanel, 0);
        sunPairGrid.Children.Add(azPanel);

        (_sunElSlider, _sunElReadout) = BuildMiniSliderPanel(
            "Sun El", VisualSettings.MinLightElevationDegrees, VisualSettings.MaxLightElevationDegrees,
            VisualSettings.DefaultLightElevationDegrees, v => $"{v:F0}°", out StackPanel elPanel);
        _sunElSlider.ValueChanged += (_, _) =>
        {
            float val = (float)_sunElSlider.Value;
            _sunElReadout.Text = $"{val:F0}°";
            if (_isSyncingFromSnapshot) return;
            PushVisualUpdate(vs => vs with { LightElevationDegrees = val });
        };
        Grid.SetColumn(elPanel, 2);
        sunPairGrid.Children.Add(elPanel);
        PlaceInGrid(reliefGrid, sunPairGrid, 3, 1);

        root.Children.Add(CreateCard("3D Relief, Lighting & Surface (2C)", reliefGrid, new Thickness(10, 6, 10, 7), new Thickness(0, 0, 0, 6), 13));

        // Card 5: Anti-Aliasing (2D) & Capture / Bookmarks
        Grid aaGrid = CreateTwoColumnGrid();
        _topDownAaCombo = AddLabeledComboBox(aaGrid, 0, 0, "2D Shader AA (2D)", ["1x (Off)", "2x2 SS", "4x4 SS"]);
        _topDownAaCombo.SelectionChanged += (_, _) =>
        {
            if (_isSyncingFromSnapshot || _topDownAaCombo.SelectedIndex < 0) return;
            TopDownSuperSampleMode mode = _topDownAaCombo.SelectedIndex switch
            {
                1 => TopDownSuperSampleMode.Grid2x2,
                2 => TopDownSuperSampleMode.Grid4x4,
                _ => TopDownSuperSampleMode.Off1x
            };
            PushVisualUpdate(vs => vs with { TopDownSuperSample = mode });
        };

        var aaChecks = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(6, 4, 0, 0) };
        _antiSparkleCheck = new CheckBox { Content = "3D Mip/Anti-Sparkle", Margin = new Thickness(0, 0, 0, 3) };
        _antiSparkleCheck.Click += (_, _) =>
        {
            if (_isSyncingFromSnapshot) return;
            bool enabled = _antiSparkleCheck.IsChecked == true;
            PushVisualUpdate(vs => vs with { AntiSparkleEnabled = enabled });
        };
        aaChecks.Children.Add(_antiSparkleCheck);

        var progRow = new DockPanel();
        _progAaReadout = new TextBlock
        {
            Text = "Off",
            Foreground = HintBrush,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(_progAaReadout, Dock.Right);
        progRow.Children.Add(_progAaReadout);

        _progAaCheck = new CheckBox { Content = "Progressive Idle AA" };
        _progAaCheck.Click += (_, _) =>
        {
            if (_isSyncingFromSnapshot) return;
            bool enabled = _progAaCheck.IsChecked == true;
            PushVisualUpdate(vs => vs with { ProgressiveAAEnabled = enabled });
        };
        progRow.Children.Add(_progAaCheck);
        aaChecks.Children.Add(progRow);
        PlaceInGrid(aaGrid, aaChecks, 0, 1);

        var actionGrid = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        for (int i = 0; i < 4; i++)
            actionGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        AddActionButton(actionGrid, 0, "PNG (F12)", static a => a.TriggerScreenshot(supersampled: false), new Thickness(0, 0, 4, 0));
        AddActionButton(actionGrid, 1, "2x PNG (Sh+F12)", static a => a.TriggerScreenshot(supersampled: true), new Thickness(0, 0, 4, 0));
        AddActionButton(actionGrid, 2, "Save Mark (B)", static a => a.TriggerSaveBookmark(), new Thickness(0, 0, 4, 0));
        AddActionButton(actionGrid, 3, "Load Mark (F9)", static a => a.TriggerLoadNextBookmark(), new Thickness(0));

        Grid.SetRow(actionGrid, 1);
        Grid.SetColumnSpan(actionGrid, 2);
        aaGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        aaGrid.Children.Add(actionGrid);

        root.Children.Add(CreateCard("Anti-Aliasing (2D) & Capture", aaGrid, new Thickness(10, 6, 10, 7), new Thickness(0, 0, 0, 6), 13));

        // Compact footer quick-reference
        root.Children.Add(new TextBlock
        {
            Text = "Mouse: L-drag Orbit | M-drag Pan | Wheel Zoom | Sh+Click Center | 2xClick Zoom | WASD/Arrows Move | +/- Zoom | Esc Exit",
            Foreground = LabelBrush,
            FontSize = 10.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 0, 2, 0)
        });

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

    private void PushVisualUpdate(Func<VisualSettings, VisualSettings> updater)
    {
        App.EnqueueUiAction(a => a.SetVisualSettings(updater(a.CurrentVisualSettings)));
    }

    private void UpdateData(object? sender, EventArgs e)
    {
        HudSnapshot snapshot = App.GetHudSnapshot();
        PerformanceSettings perf = snapshot.PerformanceSettings;
        VisualSettings vs = snapshot.VisualSettings;

        _isSyncingFromSnapshot = true;
        try
        {
            if (!_fractalCombo.IsDropDownOpen)
                _fractalCombo.SelectedIndex = snapshot.FractalIndex;

            if (_populatedPresetFractalIndex != snapshot.FractalIndex && !_presetCombo.IsDropDownOpen)
            {
                _presetCombo.ItemsSource = App.GetPresetNamesForFractal(snapshot.FractalIndex);
                _populatedPresetFractalIndex = snapshot.FractalIndex;
            }
            if (!_presetCombo.IsDropDownOpen)
                _presetCombo.SelectedIndex = snapshot.PresetIndex;

            if (!_iterationsSlider.IsMouseCaptureWithin)
                _iterationsSlider.Value = Math.Clamp(Math.Log(Math.Max(snapshot.MaxIterations, IterationController.MinIterationLimit)), _iterationsSlider.Minimum, _iterationsSlider.Maximum);
            _iterationsReadout.Text = snapshot.MaxIterations.ToString("N0");

            _autoIterCheck.IsChecked = snapshot.AutoIterationsEnabled;
            _viewToggleBtn.Content = snapshot.CameraViewMode.StartsWith("2D", StringComparison.OrdinalIgnoreCase)
                ? "Switch 3D (Space)"
                : "Switch 2D (Space)";

            bool isJulia = snapshot.FractalName.Contains("Julia", StringComparison.OrdinalIgnoreCase);
            _juliaSeedBtn.Content = isJulia ? "Next Seed (J)" : "To Julia (J)";
            _juliaAnimCheck.IsEnabled = isJulia;
            _juliaAnimCheck.IsChecked = snapshot.JuliaAnimationEnabled;
            _juliaParamReadout.Text = isJulia ? snapshot.FractalParameterSummary : string.Empty;

            if (!_profileCombo.IsDropDownOpen)
                _profileCombo.SelectedIndex = (int)perf.Profile;
            if (!_precisionCombo.IsDropDownOpen)
                _precisionCombo.SelectedIndex = (int)snapshot.PrecisionMode;
            if (!_resolutionCombo.IsDropDownOpen)
                _resolutionCombo.SelectedIndex = Math.Clamp(snapshot.ResolutionTierIndex, 0, Math.Max(0, App.ResolutionTierLabels.Count - 1));
            _adaptiveResCheck.IsChecked = snapshot.AdaptiveResolutionEnabled;
            _vsyncCheck.IsChecked = perf.VSyncEnabled;

            if (!_paletteCombo.IsDropDownOpen)
                _paletteCombo.SelectedIndex = snapshot.PaletteIndex;
            if (!_toneMapCombo.IsDropDownOpen)
                _toneMapCombo.SelectedIndex = (int)vs.ToneMapping;
            if (!_colorModeCombo.IsDropDownOpen)
                _colorModeCombo.SelectedIndex = (int)vs.ColoringMode;
            if (!_interiorCombo.IsDropDownOpen)
                _interiorCombo.SelectedIndex = (int)vs.InteriorMode;

            if (!_cyclesSlider.IsMouseCaptureWithin)
                _cyclesSlider.Value = vs.PaletteCyclesMultiplier;
            _cyclesReadout.Text = $"{vs.PaletteCyclesMultiplier:F2}x";

            if (!_phaseSlider.IsMouseCaptureWithin)
                _phaseSlider.Value = vs.PalettePhase;
            _phaseReadout.Text = $"{vs.PalettePhase:F2}";
            _phaseAnimCheck.IsChecked = vs.PaletteAnimate;

            if (!_shadingCombo.IsDropDownOpen)
                _shadingCombo.SelectedIndex = (int)perf.ShadingMode;
            if (!_materialCombo.IsDropDownOpen)
                _materialCombo.SelectedIndex = (int)vs.SurfaceMaterial;
            if (!_heightSourceCombo.IsDropDownOpen)
                _heightSourceCombo.SelectedIndex = (int)vs.HeightSource;

            _shadowsCheck.IsChecked = vs.HeightShadowsEnabled;
            _skyCheck.IsChecked = vs.SkyGradientEnabled;
            _wireframeCheck.IsChecked = snapshot.WireframeMode;
            _gridCheck.IsChecked = snapshot.GridVisible;

            if (!_heightScaleSlider.IsMouseCaptureWithin)
                _heightScaleSlider.Value = snapshot.HeightScale;
            _heightScaleReadout.Text = $"{snapshot.HeightScale:F2}";

            if (!_heightCurveSlider.IsMouseCaptureWithin)
                _heightCurveSlider.Value = vs.HeightCurvePower;
            _heightCurveReadout.Text = $"{vs.HeightCurvePower:F2}";

            if (!_waterSlider.IsMouseCaptureWithin)
                _waterSlider.Value = vs.WaterLevel;
            _waterReadout.Text = $"{vs.WaterLevel:F2}";

            if (!_sunAzSlider.IsMouseCaptureWithin)
                _sunAzSlider.Value = vs.LightAzimuthDegrees;
            _sunAzReadout.Text = $"{vs.LightAzimuthDegrees:F0}°";

            if (!_sunElSlider.IsMouseCaptureWithin)
                _sunElSlider.Value = vs.LightElevationDegrees;
            _sunElReadout.Text = $"{vs.LightElevationDegrees:F0}°";

            if (!_topDownAaCombo.IsDropDownOpen)
            {
                _topDownAaCombo.SelectedIndex = vs.TopDownSuperSample switch
                {
                    TopDownSuperSampleMode.Grid2x2 => 1,
                    TopDownSuperSampleMode.Grid4x4 => 2,
                    _ => 0
                };
            }

            _antiSparkleCheck.IsChecked = vs.AntiSparkleEnabled;
            _progAaCheck.IsChecked = vs.ProgressiveAAEnabled;
            _progAaReadout.Text = vs.ProgressiveAAEnabled
                ? $"{snapshot.ProgressiveSampleCount}/{snapshot.ProgressiveMaxSamples}"
                : "Off";
        }
        finally
        {
            _isSyncingFromSnapshot = false;
        }
    }

    private static Grid CreateTwoColumnGrid()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        return grid;
    }

    private static void PlaceInGrid(Grid grid, FrameworkElement element, int row, int column)
    {
        while (grid.RowDefinitions.Count <= row)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }

    private ComboBox AddLabeledComboBox(Grid grid, int row, int column, string label, IEnumerable<string> items)
    {
        Thickness margin = column == 0 ? new Thickness(0, 1, 6, 3) : new Thickness(6, 1, 0, 3);
        var panel = new StackPanel { Orientation = Orientation.Vertical, Margin = margin };
        panel.Children.Add(new TextBlock
        {
            Text = label,
            Foreground = LabelBrush,
            FontSize = 11,
            Margin = new Thickness(0, 0, 0, 2)
        });
        var combo = new ComboBox { ItemsSource = items };
        panel.Children.Add(combo);
        PlaceInGrid(grid, panel, row, column);
        return combo;
    }

    private (Slider Slider, TextBlock Readout) AddLabeledSlider(
        Grid grid,
        int row,
        int column,
        string label,
        double min,
        double max,
        double initial,
        Func<double, string> formatter)
    {
        Thickness margin = column == 0 ? new Thickness(0, 2, 6, 2) : new Thickness(6, 2, 0, 2);
        var panel = new StackPanel { Orientation = Orientation.Vertical, Margin = margin };

        var header = new DockPanel();
        var readout = new TextBlock
        {
            Text = formatter(initial),
            Foreground = ValueBrush,
            FontFamily = new FontFamily("Consolas"),
            FontWeight = FontWeights.SemiBold,
            FontSize = 11
        };
        DockPanel.SetDock(readout, Dock.Right);
        header.Children.Add(readout);
        header.Children.Add(new TextBlock { Text = label, Foreground = LabelBrush, FontSize = 11 });
        panel.Children.Add(header);

        var slider = new Slider
        {
            Minimum = min,
            Maximum = max,
            Value = initial
        };
        panel.Children.Add(slider);
        PlaceInGrid(grid, panel, row, column);
        return (slider, readout);
    }

    private (Slider Slider, TextBlock Readout) BuildMiniSliderPanel(
        string label,
        double min,
        double max,
        double initial,
        Func<double, string> formatter,
        out StackPanel panel)
    {
        panel = new StackPanel { Orientation = Orientation.Vertical };
        var header = new DockPanel();
        var readout = new TextBlock
        {
            Text = formatter(initial),
            Foreground = ValueBrush,
            FontFamily = new FontFamily("Consolas"),
            FontWeight = FontWeights.SemiBold,
            FontSize = 10.5
        };
        DockPanel.SetDock(readout, Dock.Right);
        header.Children.Add(readout);
        header.Children.Add(new TextBlock { Text = label, Foreground = LabelBrush, FontSize = 10.5 });
        panel.Children.Add(header);

        var slider = new Slider
        {
            Minimum = min,
            Maximum = max,
            Value = initial
        };
        panel.Children.Add(slider);
        return (slider, readout);
    }

    private void AddActionButton(Grid grid, int column, string caption, Action<MandelbrotApp> action, Thickness margin)
    {
        var btn = new Button
        {
            Content = caption,
            Margin = margin,
            Padding = new Thickness(3, 4, 3, 4),
            FontSize = 11
        };
        btn.Click += (_, _) => App.EnqueueUiAction(action);
        Grid.SetColumn(btn, column);
        grid.Children.Add(btn);
    }
}
