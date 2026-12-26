using Avalonia;
using PulseFeedback;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using MemPulse.Core;
using PCPulse.Contracts;

namespace MemPulse.PulseModule.UI;

internal sealed class MemPulseRootView : UserControl
{
    private enum ModuleTab
    {
        Overview,
        Processes,
        Settings,
        About
    }

    private const int PageSize = 16;

    private readonly MemPulseController _controller;
    private readonly RamDonutGauge _donutGauge = new();
    private readonly RamHistoryChart _historyChart = new();

    private readonly Button[] _tabButtons = new Button[4];
    private readonly ContentControl _pageHost = new();
    private readonly ScrollViewer _scrollViewer = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

    private readonly TextBlock _headerStatusBadge = new()
    {
        FontSize = 12,
        FontWeight = FontWeight.SemiBold,
        Foreground = ModuleTheme.TextPrimary
    };
    private readonly Border _headerBadgeBorder = new()
    {
        Background = ModuleTheme.CardBackground,
        BorderBrush = ModuleTheme.BorderBrush,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(999),
        Padding = new Thickness(10, 5),
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Button _quickCleanButton = ModuleTheme.CreatePrimaryButton("Выбрать процесс");

    // Overview elements
    private readonly TextBlock _overviewRamHeadline = new() { FontSize = 24, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap, Foreground = ModuleTheme.TextPrimary };
    private readonly TextBlock _overviewRamSubline = ModuleTheme.CreateMutedLabel("—", 13);
    private readonly TextBlock _historyCurrent = new() { FontSize = 16, FontWeight = FontWeight.SemiBold, Foreground = ModuleTheme.TextPrimary };
    private readonly TextBlock _historyPeak = new() { FontSize = 16, FontWeight = FontWeight.SemiBold, Foreground = ModuleTheme.TextPrimary };
    private readonly TextBlock _historyCount = ModuleTheme.CreateMutedLabel("Нет замеров", 12);
    private readonly ProgressBar _commitUsage = new() { Minimum = 0, Maximum = 100, Height = 6, Foreground = ModuleTheme.AccentBrush, Background = ModuleTheme.TrackBrush, IsVisible = false };
    private readonly ProgressBar _compositionBar = new() { Minimum = 0, Maximum = 100, Height = 12, Foreground = ModuleTheme.AccentBrush, Background = ModuleTheme.SuccessBrush, IsVisible = false };
    private readonly TextBlock _compositionUsed = ModuleTheme.CreateMutedLabel("Занято —", 13);
    private readonly TextBlock _compositionAvailable = ModuleTheme.CreateMutedLabel("Доступно —", 13);
    private readonly TextBlock _metricUsed = new() { FontSize = 21, FontWeight = FontWeight.SemiBold, Foreground = ModuleTheme.TextPrimary };
    private readonly TextBlock _metricAvailable = new() { FontSize = 21, FontWeight = FontWeight.SemiBold, Foreground = ModuleTheme.SuccessBrush };
    private readonly TextBlock _metricPageFile = new() { FontSize = 21, FontWeight = FontWeight.SemiBold, Foreground = ModuleTheme.TextPrimary };
    private readonly TextBlock _metricProcessCount = new() { FontSize = 21, FontWeight = FontWeight.SemiBold, Foreground = ModuleTheme.TextPrimary };
    private readonly TextBlock _statusBanner = ModuleTheme.CreateMutedLabel("Готово к работе", 13);
    private readonly StackPanel _historyRows = new() { Spacing = 6 };
    private readonly StackPanel _topProcessRows = new() { Spacing = 6 };

    // Processes elements
    private readonly TextBox _searchBox = new() { PlaceholderText = "Поиск процесса по имени или PID...", Width = 280 };
    private readonly ComboBox _sortCombo = new() { Width = 210 };
    private readonly TextBlock _processSummaryLabel = ModuleTheme.CreateMutedLabel("Процессы загружаются...", 12);
    private readonly StackPanel _processListPanel = new() { Spacing = 6 };
    private readonly Button _prevPageButton = ModuleTheme.CreateCompactButton("← Назад");
    private readonly Button _nextPageButton = ModuleTheme.CreateCompactButton("Вперёд →");
    private readonly TextBlock _pageLabel = ModuleTheme.CreateMutedLabel("1 / 1", 12);

    // Settings controls
    private readonly Slider _refreshSlider = new() { Minimum = 1, Maximum = 10, Value = 2, Width = 190, IsSnapToTickEnabled = true, TickFrequency = 1 };
    private readonly TextBlock _refreshValueLabel = new() { FontWeight = FontWeight.SemiBold, Foreground = ModuleTheme.AccentBrush, VerticalAlignment = VerticalAlignment.Center };
    private readonly ToggleSwitch _autoCleanToggle = new() { OnContent = "Вкл", OffContent = "Выкл" };
    private readonly Slider _thresholdSlider = new() { Minimum = AutoCleanupPolicy.MinThreshold, Maximum = AutoCleanupPolicy.MaxThreshold, Value = 85, Width = 190, IsSnapToTickEnabled = true, TickFrequency = 1 };
    private readonly TextBlock _thresholdValueLabel = new() { FontWeight = FontWeight.SemiBold, Foreground = ModuleTheme.AccentBrush, VerticalAlignment = VerticalAlignment.Center };
    private readonly Slider _cooldownSlider = new() { Minimum = AutoCleanupPolicy.MinCooldownMinutes, Maximum = AutoCleanupPolicy.MaxCooldownMinutes, Value = 15, Width = 190, IsSnapToTickEnabled = true, TickFrequency = 5 };
    private readonly TextBlock _cooldownValueLabel = new() { FontWeight = FontWeight.SemiBold, Foreground = ModuleTheme.AccentBrush, VerticalAlignment = VerticalAlignment.Center };
    private readonly ToggleSwitch _fullscreenToggle = new() { OnContent = "Вкл", OffContent = "Выкл" };
    private readonly TextBox _autoTargetsBox = new() { PlaceholderText = "Например, chrome, Code", Height = 60, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _whitelistBox = new() { PlaceholderText = "chrome, Code, Telegram", Height = 72, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };

    // Standalone-only settings controls
    private readonly ToggleSwitch _startupToggle = new() { OnContent = "Вкл", OffContent = "Выкл" };
    private readonly ToggleSwitch _minimizeTrayToggle = new() { OnContent = "Вкл", OffContent = "Выкл" };
    private readonly ToggleSwitch _closeTrayToggle = new() { OnContent = "Вкл", OffContent = "Выкл" };
    private readonly ToggleSwitch _hotkeyToggle = new() { OnContent = "Вкл", OffContent = "Выкл" };
    private readonly ToggleSwitch _checkUpdatesToggle = new() { OnContent = "Вкл", OffContent = "Выкл" };

    private readonly Dictionary<string, Bitmap?> _iconCache = new(StringComparer.Ordinal);
    private readonly HashSet<string> _expandedGroups = new(StringComparer.OrdinalIgnoreCase);

    private Control? _overviewView;
    private Control? _processesView;
    private Control? _settingsView;
    private Control? _aboutView;

    private ModuleTab _activeTab = ModuleTab.Overview;
    private int _currentPage = 1;
    private bool _suppressSettingsEvents;
    private IReadOnlyList<ProcessGroupUsage>? _renderedGroups;
    private CleanupHistoryEntry? _renderedHistory;
    private bool _historyRendered;

    public MemPulseRootView(MemPulseController controller)
    {
        _controller = controller;
        Background = ModuleTheme.SurfaceBackground;

        _controller.StateChanged += OnControllerStateChanged;
        Unloaded += OnViewUnloaded;
        Loaded += OnViewLoaded;

        _headerBadgeBorder.Child = _headerStatusBadge;
        _quickCleanButton.Click += (_, _) => SwitchTab(ModuleTab.Processes);

        _sortCombo.Items.Add("По физической памяти (RAM)");
        _sortCombo.Items.Add(OperatingSystem.IsLinux() ? "По VmData" : "По Private Bytes");
        _sortCombo.Items.Add("По имени (А–Я)");
        _sortCombo.Items.Add("По числу процессов");
        _sortCombo.SelectedIndex = 0;
        _sortCombo.SelectionChanged += (_, _) =>
        {
            _currentPage = 1;
            RenderProcessesList();
        };

        _searchBox.TextChanged += (_, _) =>
        {
            _currentPage = 1;
            RenderProcessesList();
        };

        _prevPageButton.Margin = new Thickness(0, 0, 8, 4);
        _nextPageButton.Margin = new Thickness(8, 0, 0, 4);
        _pageLabel.VerticalAlignment = VerticalAlignment.Center;
        _prevPageButton.Click += (_, _) =>
        {
            if (_currentPage > 1)
            {
                _currentPage--;
                RenderProcessesList();
            }
        };
        _nextPageButton.Click += (_, _) =>
        {
            _currentPage++;
            RenderProcessesList();
        };

        WireSettingsEvents();
        Content = new ThemeVariantScope
        {
            RequestedThemeVariant = ThemeVariant.Dark,
            Child = BuildShellLayout()
        };
        SyncSettingsControlsFromModel();
        SwitchTab(ModuleTab.Overview);
        RefreshAllViews();
    }

    private Control BuildShellLayout()
    {
        var tabTitles = new[] { "Обзор", "Процессы", "Настройки", "О программе" };
        var tabsPanel = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };

        for (int i = 0; i < tabTitles.Length; i++)
        {
            int index = i;
            var btn = new Button
            {
                Content = tabTitles[i],
                Padding = new Thickness(12, 7),
                Margin = new Thickness(0, 0, 6, 4),
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                FontSize = 13,
                FontWeight = FontWeight.Medium
            };
            btn.Click += (_, _) => SwitchTab((ModuleTab)index);
            _tabButtons[i] = btn;
            tabsPanel.Children.Add(btn);
        }

        var titleStack = new StackPanel
        {
            Spacing = 2,
            Children =
            {
                new TextBlock
                {
                    Text = "MemPulse",
                    FontSize = 24,
                    FontWeight = FontWeight.Bold,
                    Foreground = ModuleTheme.TextPrimary
                },
                ModuleTheme.CreateMutedLabel("Контроль оперативной памяти и процессов", 12)
            }
        };

        var rightActions = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { _headerBadgeBorder, _quickCleanButton }
        };
        _headerBadgeBorder.Margin = new Thickness(0, 0, 10, 4);

        var headerRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            Margin = new Thickness(0, 0, 0, 4),
            RowSpacing = 8
        };
        headerRow.Children.Add(titleStack);
        Grid.SetColumn(titleStack, 0);

        tabsPanel.HorizontalAlignment = HorizontalAlignment.Center;
        headerRow.Children.Add(tabsPanel);
        Grid.SetColumn(tabsPanel, 1);

        headerRow.Children.Add(rightActions);
        Grid.SetColumn(rightActions, 2);
        int headerMode = 0;
        headerRow.SizeChanged += (_, e) =>
        {
            int mode = e.NewSize.Width < 560 ? 2 : e.NewSize.Width < 880 ? 1 : 0;
            if (mode == headerMode) return;
            headerMode = mode;
            headerRow.ColumnDefinitions = new ColumnDefinitions(mode == 2 ? "*" : mode == 1 ? "*,Auto" : "Auto,*,Auto");
            headerRow.RowDefinitions = new RowDefinitions(mode == 2 ? "Auto,Auto,Auto" : mode == 1 ? "Auto,Auto" : "Auto");
            Grid.SetColumn(tabsPanel, mode == 0 ? 1 : 0);
            Grid.SetColumnSpan(tabsPanel, mode == 1 ? 2 : 1);
            Grid.SetColumn(rightActions, mode == 2 ? 0 : mode == 1 ? 1 : 2);
            Grid.SetRow(tabsPanel, mode == 0 ? 0 : mode == 1 ? 1 : 2);
            Grid.SetRow(rightActions, mode == 2 ? 1 : 0);
            tabsPanel.HorizontalAlignment = mode == 0 ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            rightActions.HorizontalAlignment = mode == 2 ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        };

        var headerBorder = new Border
        {
            Background = ModuleTheme.PanelBackground,
            BorderBrush = ModuleTheme.BorderBrush,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(20, 12),
            Child = new StackPanel { Spacing = 4, Children = { headerRow, _statusBanner } }
        };

        _scrollViewer.Content = new Border
        {
            MaxWidth = 1440,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(20, 16, 20, 24),
            Child = _pageHost
        };

        var root = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*")
        };
        root.Children.Add(headerBorder);
        Grid.SetRow(headerBorder, 0);

        root.Children.Add(_scrollViewer);
        Grid.SetRow(_scrollViewer, 1);
        return root;
    }

    private void SwitchTab(ModuleTab tab)
    {
        _activeTab = tab;
        _headerBadgeBorder.IsVisible = tab != ModuleTab.Overview;
        _controller.SetProcessViewMode(tab == ModuleTab.Processes ? 2 : tab == ModuleTab.Overview ? 1 : 0);
        for (int i = 0; i < _tabButtons.Length; i++)
        {
            bool active = i == (int)tab;
            _tabButtons[i].Background = active ? ModuleTheme.AccentSoftBrush : Brushes.Transparent;
            _tabButtons[i].BorderBrush = active ? ModuleTheme.AccentBrush : ModuleTheme.BorderSubtleBrush;
            _tabButtons[i].Foreground = active ? ModuleTheme.TextPrimary : ModuleTheme.TextMuted;
        }

        _pageHost.Content = tab switch
        {
            ModuleTab.Overview => _overviewView ??= BuildOverviewPage(),
            ModuleTab.Processes => _processesView ??= BuildProcessesPage(),
            ModuleTab.Settings => _settingsView ??= BuildSettingsPage(),
            _ => _aboutView ??= BuildAboutPage()
        };

        if (tab == ModuleTab.Settings)
            SyncSettingsControlsFromModel();
        else if (tab == ModuleTab.Processes)
            RenderProcessesList();

        _scrollViewer.Offset = Vector.Zero;
    }

    private Control BuildOverviewPage()
    {
        // Контур физической памяти и история используют только реальные замеры.
        _overviewRamHeadline.HorizontalAlignment = HorizontalAlignment.Center;
        _overviewRamSubline.HorizontalAlignment = HorizontalAlignment.Center;
        var memoryCard = ModuleTheme.CreateCard(new StackPanel
        {
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                ModuleTheme.CreateSectionTitle("Оперативная память"),
                _donutGauge,
                _overviewRamHeadline,
                _overviewRamSubline
            }
        });
        memoryCard.Name = "MemPulseOverviewMemory";

        var chartMetrics = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*,1.2*"),
            ColumnSpacing = 14,
            RowSpacing = 8
        };
        chartMetrics.Children.Add(MetricLine("Занято", _metricUsed));
        var availableMetric = MetricLine("Доступно", _metricAvailable);
        chartMetrics.Children.Add(availableMetric);
        Grid.SetColumn(availableMetric, 1);
        var commitMetric = new StackPanel
        {
            Spacing = 4,
            Children = { MetricLine(OperatingSystem.IsLinux() ? "Swap" : "Фиксация (Commit)", _metricPageFile), _commitUsage }
        };
        chartMetrics.Children.Add(commitMetric);
        Grid.SetColumn(commitMetric, 2);
        // Узкий встроенный модуль не должен обрезать длинные значения.
        MakeResponsive(chartMetrics, 3, 480);

        var chartStats = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                new Border { Margin = new Thickness(0, 0, 16, 4), Child = MetricLine("Последний замер", _historyCurrent) },
                new Border { Margin = new Thickness(0, 0, 8, 4), Child = MetricLine("Максимум замеров", _historyPeak) }
            }
        };
        var chartCard = ModuleTheme.CreateCard(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                ModuleTheme.CreateSectionTitle("Динамика использования ОЗУ"),
                chartStats,
                _historyChart,
                _historyCount,
                new Border { Height = 1, Background = ModuleTheme.BorderSubtleBrush },
                chartMetrics
            }
        });
        chartCard.Name = "MemPulseOverviewHistoryChart";

        var topGrid = OverviewPair(memoryCard, chartCard, 0.85 / 3.0);

        _compositionUsed.Foreground = ModuleTheme.AccentBrush;
        _compositionAvailable.Foreground = ModuleTheme.SuccessBrush;
        _compositionUsed.Margin = new Thickness(0, 0, 24, 0);
        var compositionCard = ModuleTheme.CreateCard(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                ModuleTheme.CreateSectionTitle("Распределение физической памяти"),
                _compositionBar,
                new WrapPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children = { _compositionUsed, _compositionAvailable }
                }
            }
        }, new Thickness(16, 12));
        compositionCard.Name = "MemPulseOverviewComposition";

        var topProcsCard = ModuleTheme.CreateCard(new StackPanel
        {
            Spacing = 10,
            Children =
            {
                ModuleTheme.CreateSectionTitle("Топ потребителей памяти"),
                MetricLine("Процессов", _metricProcessCount),
                ModuleTheme.CreateMutedLabel("Полосы относительно крупнейшей группы по физической памяти", 12),
                _topProcessRows,
                ModuleTheme.CreateMutedLabel("Для точечной очистки выберите процесс. Сжатие может вызвать повторное чтение страниц.", 12)
            }
        });
        topProcsCard.Name = "MemPulseOverviewProcesses";

        var clearHistoryBtn = ModuleTheme.CreateCompactButton("Очистить журнал");
        clearHistoryBtn.Click += async (_, _) => await _controller.ClearHistoryAsync();
        clearHistoryBtn.Margin = new Thickness(0, 0, 0, 4);
        var historyCard = ModuleTheme.CreateCard(new StackPanel
        {
            Spacing = 10,
            Children =
            {
                new WrapPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new Border
                        {
                            Margin = new Thickness(0, 0, 16, 4),
                            VerticalAlignment = VerticalAlignment.Center,
                            Child = ModuleTheme.CreateSectionTitle("Журнал очисток")
                        },
                        clearHistoryBtn
                    }
                },
                _historyRows
            }
        });
        historyCard.Name = "MemPulseOverviewCleanupHistory";

        var bottomGrid = OverviewPair(topProcsCard, historyCard, 1.0 / 2.25);

        return new StackPanel
        {
            Spacing = 12,
            Children = { topGrid, compositionCard, bottomGrid }
        };
    }

    private static Control MetricLine(string label, TextBlock value)
    {
        value.TextWrapping = TextWrapping.Wrap;
        var line = new StackPanel
        {
            Spacing = 2,
            Children = { ModuleTheme.CreateMutedLabel(label, 12), value }
        };
        return line;
    }

    private static Control OverviewPair(Control left, Control right, double leftShare) =>
        new OverviewPairPanel(leftShare) { Children = { left, right } };

    // Выбор раскладки в самом Measure/Arrange: первая отрисовка, изменение
    // ширины и появление скроллбара не зависят от отложенного SizeChanged.
    private sealed class OverviewPairPanel(double leftShare) : Panel
    {
        private const double Gap = 12;

        private static Size ChildConstraint(double width) => new(Math.Max(0, width), double.PositiveInfinity);
        private double LeftWidth(double width) => Math.Max(0, width - Gap) * leftShare;

        protected override Size MeasureOverride(Size availableSize)
        {
            if (Children.Count != 2) throw new InvalidOperationException("Overview pair requires two cards.");
            var left = Children[0];
            var right = Children[1];
            double width = availableSize.Width;
            if (double.IsPositiveInfinity(width))
            {
                left.Measure(ChildConstraint(width));
                right.Measure(ChildConstraint(width));
                width = left.DesiredSize.Width + Gap + right.DesiredSize.Width;
            }
            return MeasureAtWidth(left, right, width);
        }

        private Size MeasureAtWidth(Control left, Control right, double width)
        {
            width = Math.Max(0, width);
            bool stacked = OverviewColumnCount(width) == 1;
            double leftWidth = stacked ? width : LeftWidth(width);
            double rightWidth = stacked ? width : Math.Max(0, width - Gap - leftWidth);
            left.Measure(ChildConstraint(leftWidth));
            right.Measure(ChildConstraint(rightWidth));
            return new Size(width, stacked
                ? left.DesiredSize.Height + Gap + right.DesiredSize.Height
                : Math.Max(left.DesiredSize.Height, right.DesiredSize.Height));
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var left = Children[0];
            var right = Children[1];
            double width = Math.Max(0, finalSize.Width);
            bool stacked = OverviewColumnCount(width) == 1;
            // При изменении ширины между Measure и Arrange пересчитываем
            // высоту текста для фактической ширины (Measure кэширует совпадения).
            MeasureAtWidth(left, right, width);
            if (stacked)
            {
                double leftHeight = left.DesiredSize.Height;
                left.Arrange(new Rect(0, 0, width, leftHeight));
                right.Arrange(new Rect(0, leftHeight + Gap, width, right.DesiredSize.Height));
            }
            else
            {
                double leftWidth = LeftWidth(width);
                left.Arrange(new Rect(0, 0, leftWidth, finalSize.Height));
                right.Arrange(new Rect(leftWidth + Gap, 0,
                    Math.Max(0, width - Gap - leftWidth), finalSize.Height));
            }
            return finalSize;
        }
    }

    internal static int OverviewColumnCount(double width) => width < 800 ? 1 : 2;

    private static void MakeResponsive(Grid grid, int columns, double threshold)
    {
        int count = columns;
        grid.SizeChanged += (_, e) =>
        {
            int next = ResponsiveColumnCount(e.NewSize.Width, columns, threshold);
            if (next == count) return;
            count = next;
            grid.ColumnDefinitions = new ColumnDefinitions(string.Join(",", Enumerable.Repeat("*", count)));
            grid.RowDefinitions = new RowDefinitions(string.Join(",", Enumerable.Repeat("Auto", (grid.Children.Count + count - 1) / count)));
            for (int i = 0; i < grid.Children.Count; i++)
            {
                Grid.SetColumn(grid.Children[i], i % count);
                Grid.SetRow(grid.Children[i], i / count);
            }
        };
    }

    // Узкая колонка в оболочке PCPulse не должна обрезать метрики.
    internal static int ResponsiveColumnCount(double width, int columns, double threshold) =>
        width >= threshold ? columns : columns == 4 && width >= 360 ? 2 : 1;

    private Control BuildProcessesPage()
    {
        var refreshBtn = ModuleTheme.CreateSecondaryButton("Обновить");
        ActionFeedback.Bind(refreshBtn, "Обновляю…", () => _controller.RefreshOnceAsync(), _statusBanner);

        var toolbar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*,*,Auto"),
            ColumnSpacing = 12,
            RowSpacing = 12
        };
        toolbar.Children.Add(_searchBox);
        Grid.SetColumn(_searchBox, 0);
        toolbar.Children.Add(_sortCombo);
        Grid.SetColumn(_sortCombo, 1);
        toolbar.Children.Add(_processSummaryLabel);
        _processSummaryLabel.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_processSummaryLabel, 2);
        toolbar.Children.Add(refreshBtn);
        Grid.SetColumn(refreshBtn, 3);
        _searchBox.Width = double.NaN;
        _sortCombo.Width = double.NaN;
        int toolbarColumns = 4;
        toolbar.SizeChanged += (_, e) =>
        {
            int next = e.NewSize.Width >= 800 ? 4 : e.NewSize.Width >= 420 ? 2 : 1;
            if (next == toolbarColumns) return;
            toolbarColumns = next;
            toolbar.ColumnDefinitions = new ColumnDefinitions(next == 4 ? "*,*,*,Auto" : next == 2 ? "*,*" : "*");
            toolbar.RowDefinitions = new RowDefinitions(string.Join(",", Enumerable.Repeat("Auto", 4 / next)));
            for (int i = 0; i < toolbar.Children.Count; i++)
            {
                Grid.SetColumn(toolbar.Children[i], i % next);
                Grid.SetRow(toolbar.Children[i], i / next);
            }
        };

        var pager = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { _prevPageButton, _pageLabel, _nextPageButton }
        };

        return new StackPanel
        {
            Spacing = 12,
            Children =
            {
                ModuleTheme.CreateCard(toolbar, new Thickness(12)),
                _processListPanel,
                pager
            }
        };
    }

    private Control BuildSettingsPage()
    {
        var saveWhitelistBtn = ModuleTheme.CreateSecondaryButton("Сохранить список исключений");
        saveWhitelistBtn.Margin = new Thickness(0, 0, 8, 4);
        saveWhitelistBtn.Click += async (_, _) => await SaveWhitelistAsync();

        var resetBtn = ModuleTheme.CreateCompactButton("Сбросить по умолчанию");
        resetBtn.Margin = new Thickness(0, 0, 0, 4);
        resetBtn.Click += async (_, _) => await _controller.ResetSettingsAsync();

        var monitoringCard = ModuleTheme.CreateCard(new StackPanel
        {
            Spacing = 12,
            Children =
            {
                ModuleTheme.CreateSectionTitle("Мониторинг"),
                CreateSettingRow(
                    "Интервал обновления",
                    "Частота опроса памяти и списка процессов.",
                    new WrapPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Children = { _refreshSlider, _refreshValueLabel }
                    }),
                CreateSettingRow(
                    "Не запускать автоочистку в полноэкранном режиме",
                    "Пропускает автоматическую очистку во время игр и полноэкранных приложений.",
                    _fullscreenToggle)
            }
        });

        string autoCleanNote = "Помощник запрашивает права один раз за сеанс. Обрабатываются только выбранные неактивные процессы при нехватке памяти.";

        var autoCleanCard = ModuleTheme.CreateCard(new StackPanel
        {
            Spacing = 12,
            Children =
            {
                ModuleTheme.CreateSectionTitle("Автоматическая очистка"),
                ModuleTheme.CreateMutedLabel(autoCleanNote, 12),
                ModuleTheme.CreateMutedLabel("Имена процессов для автоочистки через запятую или с новой строки.", 12),
                _autoTargetsBox,
                CreateSaveTargetsButton(),
                CreateSettingRow(
                    "Включить автоочистку",
                    "Автоматический запуск очистки при высокой нагрузке ОЗУ.",
                    _autoCleanToggle),
                CreateSettingRow(
                    "Порог срабатывания ОЗУ",
                    "Минимальный процент занятой памяти для запуска автоочистки.",
                    new WrapPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Children = { _thresholdSlider, _thresholdValueLabel }
                    }),
                CreateSettingRow(
                    "Пауза между срабатываниями",
                    "Минимальный интервал между автоматическими очистками.",
                    new WrapPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Children = { _cooldownSlider, _cooldownValueLabel }
                    })
            }
        });

        var whitelistCard = ModuleTheme.CreateCard(new StackPanel
        {
            Spacing = 10,
            Children =
            {
                ModuleTheme.CreateSectionTitle("Белый список процессов (исключения)"),
                ModuleTheme.CreateMutedLabel("Имена процессов через запятую или с новой строки. Эти процессы не сжимаются при очистке Working Sets.", 12),
                _whitelistBox,
                new WrapPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children = { saveWhitelistBtn, resetBtn }
                }
            }
        });

        var cards = new StackPanel
        {
            Spacing = 14,
            Children = { monitoringCard, autoCleanCard, whitelistCard }
        };

        if (_controller.StandaloneBridge is { } bridge)
        {
            var standaloneStack = new StackPanel { Spacing = 12 };
            standaloneStack.Children.Add(ModuleTheme.CreateSectionTitle("Интеграция автономной версии"));

            if (bridge.SupportsWindowsStartup)
            {
                standaloneStack.Children.Add(CreateSettingRow(
                    "Запускать вместе с Windows",
                    "Регистрирует автозапуск в реестре текущего пользователя (HKCU).",
                    _startupToggle));
            }

            if (bridge.SupportsTrayAndHotkey)
            {
                standaloneStack.Children.Add(CreateSettingRow(
                    "Сворачивать в системный трей",
                    "При сворачивании окно скрывается в область уведомлений.",
                    _minimizeTrayToggle));
                standaloneStack.Children.Add(CreateSettingRow(
                    "Закрывать в трей вместо выхода",
                    "Кнопка закрытия окна оставляет мониторинг в трее.",
                    _closeTrayToggle));

                if (OperatingSystem.IsWindows())
                {
                    standaloneStack.Children.Add(CreateSettingRow(
                        "Глобальная клавиша Ctrl+Alt+M",
                        "Быстрый вызов или скрытие окна MemPulse из любого приложения.",
                        _hotkeyToggle));
                }
            }

            if (bridge.SupportsSelfUpdate)
            {
                standaloneStack.Children.Add(CreateSettingRow(
                    "Проверять обновления на GitHub",
                    "Проверяет наличие новых релизов MemPulse при запуске и по кнопке.",
                    _checkUpdatesToggle));
            }

            cards.Children.Add(ModuleTheme.CreateCard(standaloneStack));
        }

        return cards;
    }

    private Control BuildAboutPage()
    {
        var version = typeof(MemPulseModule).Assembly.GetName().Version?.ToString(3) ?? "0.2.42";
        var stack = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new TextBlock
                {
                    Text = $"MemPulse v{version}",
                    FontSize = 18,
                    FontWeight = FontWeight.Bold,
                    Foreground = ModuleTheme.TextPrimary
                },
                ModuleTheme.CreateMutedLabel(
                    "Кроссплатформенный модуль и автономный инструмент контроля оперативной памяти для Windows и Linux на Avalonia 12.",
                    13),
                ModuleTheme.CreateMutedLabel($"Идентификатор модуля: {_controller.Context.ModuleId}", 12),
                ModuleTheme.CreateMutedLabel($"Версия контракта PCPulse: {_controller.Context.ContractVersion}", 12),
                ModuleTheme.CreateMutedLabel($"Каталог данных модуля: {_controller.Context.ModuleDataDirectory}", 12),
                ModuleTheme.CreateMutedLabel($"Повышенные права процесса: {(_controller.Context.Elevation.IsElevated ? "Да" : "Нет (используется helper по запросу)")}", 12)
            }
        };

        if (_controller.StandaloneBridge is { } bridge)
        {
            var buttons = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 4, 0, 0)
            };

            if (bridge.SupportsSelfUpdate)
            {
                var checkUpdatesBtn = ModuleTheme.CreatePrimaryButton("Проверить обновления");
                checkUpdatesBtn.Margin = new Thickness(0, 0, 8, 4);
                ActionFeedback.Bind(checkUpdatesBtn, "Проверяю обновления…", () => bridge.CheckForUpdatesAsync(), _statusBanner);
                buttons.Children.Add(checkUpdatesBtn);
            }

            var logsBtn = ModuleTheme.CreateSecondaryButton("Открыть папку логов");
            logsBtn.Margin = new Thickness(0, 0, 0, 4);
            logsBtn.Click += async (_, _) => await bridge.OpenLogsDirectoryAsync();
            buttons.Children.Add(logsBtn);

            stack.Children.Add(buttons);
        }

        return ModuleTheme.CreateCard(stack);
    }

    private void WireSettingsEvents()
    {
        _refreshSlider.PropertyChanged += async (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty)
            {
                int sec = (int)Math.Round(_refreshSlider.Value);
                _refreshValueLabel.Text = $"{sec} с";
                if (!_suppressSettingsEvents)
                    await UpdateSettingAsync(s => s.RefreshSeconds = sec);
            }
        };

        _thresholdSlider.PropertyChanged += async (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty)
            {
                int threshold = (int)Math.Round(_thresholdSlider.Value);
                _thresholdValueLabel.Text = $"{threshold}%";
                if (!_suppressSettingsEvents)
                    await UpdateSettingAsync(s => s.AutoCleanThreshold = threshold);
            }
        };

        _cooldownSlider.PropertyChanged += async (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty)
            {
                int minutes = (int)Math.Round(_cooldownSlider.Value);
                _cooldownValueLabel.Text = $"{minutes} мин";
                if (!_suppressSettingsEvents)
                    await UpdateSettingAsync(s => s.AutoCleanCooldownMinutes = minutes);
            }
        };

        _autoCleanToggle.IsCheckedChanged += async (_, _) =>
        {
            if (!_suppressSettingsEvents)
            {
                bool enabled = _autoCleanToggle.IsChecked == true;
                await UpdateSettingAsync(s => s.AutoClean = enabled);
            }
        };

        _fullscreenToggle.IsCheckedChanged += async (_, _) =>
        {
            if (!_suppressSettingsEvents)
            {
                bool enabled = _fullscreenToggle.IsChecked == true;
                await UpdateSettingAsync(s => s.SkipAutoCleanInFullscreen = enabled);
            }
        };

        _startupToggle.IsCheckedChanged += async (_, _) =>
        {
            if (!_suppressSettingsEvents)
            {
                bool enabled = _startupToggle.IsChecked == true;
                await UpdateSettingAsync(s => s.StartWithWindows = enabled);
            }
        };

        _minimizeTrayToggle.IsCheckedChanged += async (_, _) =>
        {
            if (!_suppressSettingsEvents)
            {
                bool enabled = _minimizeTrayToggle.IsChecked == true;
                await UpdateSettingAsync(s => s.MinimizeToTray = enabled);
            }
        };

        _closeTrayToggle.IsCheckedChanged += async (_, _) =>
        {
            if (!_suppressSettingsEvents)
            {
                bool enabled = _closeTrayToggle.IsChecked == true;
                await UpdateSettingAsync(s => s.CloseToTray = enabled);
            }
        };

        _hotkeyToggle.IsCheckedChanged += async (_, _) =>
        {
            if (!_suppressSettingsEvents)
            {
                bool enabled = _hotkeyToggle.IsChecked == true;
                await UpdateSettingAsync(s => s.GlobalHotkeyEnabled = enabled);
            }
        };

        _checkUpdatesToggle.IsCheckedChanged += async (_, _) =>
        {
            if (!_suppressSettingsEvents)
            {
                bool enabled = _checkUpdatesToggle.IsChecked == true;
                await UpdateSettingAsync(s => s.CheckForUpdates = enabled);
            }
        };
    }

    private void SyncSettingsControlsFromModel()
    {
        _suppressSettingsEvents = true;
        try
        {
            var s = _controller.Settings;
            _refreshSlider.Value = s.RefreshSeconds;
            _refreshValueLabel.Text = $"{s.RefreshSeconds} с";
            _autoCleanToggle.IsChecked = s.AutoClean;
            _thresholdSlider.Value = s.AutoCleanThreshold;
            _thresholdValueLabel.Text = $"{s.AutoCleanThreshold}%";
            _cooldownSlider.Value = s.AutoCleanCooldownMinutes;
            _cooldownValueLabel.Text = $"{s.AutoCleanCooldownMinutes} мин";
            _fullscreenToggle.IsChecked = s.SkipAutoCleanInFullscreen;
            _whitelistBox.Text = ProcessExclusion.FormatList(s.ExcludedProcesses);
            _autoTargetsBox.Text = ProcessExclusion.FormatList(s.AutoCleanProcesses);

            _startupToggle.IsChecked = s.StartWithWindows;
            _minimizeTrayToggle.IsChecked = s.MinimizeToTray;
            _closeTrayToggle.IsChecked = s.CloseToTray;
            _hotkeyToggle.IsChecked = s.GlobalHotkeyEnabled;
            _checkUpdatesToggle.IsChecked = s.CheckForUpdates;
        }
        finally
        {
            _suppressSettingsEvents = false;
        }
    }

    private Task UpdateSettingAsync(Action<AppSettings> mutate) => _controller.UpdateSettingsAsync(mutate);

    private async Task SaveWhitelistAsync()
    {
        var processes = ProcessExclusion.ParseList(_whitelistBox.Text);
        await UpdateSettingAsync(s => s.ExcludedProcesses = processes);
        await _controller.Context.Dialogs.ShowInfoAsync(
            "Исключения сохранены",
            processes.Count > 0
                ? $"Исключённые процессы ({processes.Count}): {ProcessExclusion.FormatList(processes)}"
                : "Белый список процессов очищен.");
    }

    private Button CreateSaveTargetsButton()
    {
        var button = ModuleTheme.CreateSecondaryButton("Сохранить процессы");
        button.Click += async (_, _) =>
        {
            var targets = AutoCleanupPolicy.NormalizeTargets(ProcessExclusion.ParseList(_autoTargetsBox.Text));
            await UpdateSettingAsync(s => s.AutoCleanProcesses = targets);
        };
        return button;
    }

    private void OnControllerStateChanged()
    {
        RefreshAllViews();
    }

    private void RefreshAllViews()
    {
        var mem = _controller.LatestMemory;
        var groups = _controller.LatestGroups;

        _quickCleanButton.IsEnabled = !_controller.IsCleaning;
        _quickCleanButton.Content = "Выбрать процесс";

        bool memoryValid = mem.Total > 0 && mem.Available <= mem.Total;
        if (memoryValid)
        {
            _headerStatusBadge.Text = $"ОЗУ: {mem.UsedPercent:F0}%";
            _headerStatusBadge.Foreground = ModuleTheme.SeverityBrush(mem.UsedPercent);
            _donutGauge.Update(mem.UsedPercent, "занято");

            _overviewRamHeadline.Text = $"{Format.Bytes(mem.Used)} / {Format.Bytes(mem.Total)}";
            _overviewRamSubline.Text = "Используется из всего объёма";
            UpdateComposition(mem);
            _metricUsed.Text = Format.Bytes(mem.Used);
            _metricAvailable.Text = Format.Bytes(mem.Available);
            _metricAvailable.Foreground = ModuleTheme.SuccessBrush;
            if (OperatingSystem.IsLinux())
            {
                _metricPageFile.Text = mem.SwapTotal > 0
                    ? $"{Format.Bytes(mem.SwapUsed)} / {Format.Bytes(mem.SwapTotal)}"
                    : "Откл. / 0 Б";
                UpdateCommitUsage(mem.SwapUsed, mem.SwapTotal);
            }
            else
            {
                _metricPageFile.Text = mem.CommitLimit > 0
                    ? $"{Format.Bytes(mem.Committed)} / {Format.Bytes(mem.CommitLimit)}"
                    : "—";
                UpdateCommitUsage(mem.Committed, mem.CommitLimit);
            }
        }
        else
        {
            _headerStatusBadge.Text = "Нет замера ОЗУ";
            _headerStatusBadge.Foreground = ModuleTheme.TextMuted;
            _donutGauge.Update(null, "нет замера");
            _overviewRamHeadline.Text = "Нет данных о памяти";
            _overviewRamSubline.Text = "Ожидание фактического замера";
            UpdateComposition(mem);
            _metricUsed.Text = "—";
            _metricAvailable.Text = "—";
            _metricAvailable.Foreground = ModuleTheme.TextMuted;
            _metricPageFile.Text = "—";
            _commitUsage.IsVisible = false;
        }

        int totalProcessCount = groups.Sum(g => g.Count);
        _metricProcessCount.Text = groups.Count > 0 ? $"{totalProcessCount} ({groups.Count} групп)" : "—";
        _statusBanner.Text = _controller.StatusBannerText;

        var samples = _controller.RamHistorySamples;
        _historyCurrent.Text = memoryValid ? $"{mem.UsedPercent:F1}%" : "—";
        _historyPeak.Text = samples.Count > 0 ? $"{samples.Max():F1}%" : "—";
        _historyCount.Text = samples.Count > 0 ? $"{samples.Count} фактических замеров · справа новее" : "Нет фактических замеров";
        _historyChart.Update(samples, memoryValid ? mem.UsedPercent : null);
        if (!ReferenceEquals(_renderedGroups, groups))
        {
            _renderedGroups = groups;
            RenderTopProcesses(groups);
            if (_activeTab == ModuleTab.Processes) RenderProcessesList();
        }
        var history = _controller.HistoryEntries;
        if (!_historyRendered || _renderedHistory != history.FirstOrDefault())
        {
            _historyRendered = true;
            _renderedHistory = history.FirstOrDefault();
            RenderHistoryEntries(history);
        }
    }

    private void UpdateComposition(MemoryUsage mem)
    {
        double? ratio = mem.Available <= mem.Total ? UsagePercent(mem.Used, mem.Total) : null;
        _compositionBar.IsVisible = ratio.HasValue;
        if (ratio is double percent)
        {
            _compositionBar.Value = percent;
            _compositionUsed.Text = $"Занято · {Format.Bytes(mem.Used)} ({percent:F1}%)";
            _compositionAvailable.Text = $"Доступно · {Format.Bytes(mem.Available)} ({100 - percent:F1}%)";
            _compositionUsed.Foreground = ModuleTheme.AccentBrush;
            _compositionAvailable.Foreground = ModuleTheme.SuccessBrush;
        }
        else
        {
            _compositionUsed.Text = "Занято —";
            _compositionAvailable.Text = "Доступно —";
            _compositionUsed.Foreground = ModuleTheme.TextMuted;
            _compositionAvailable.Foreground = ModuleTheme.TextMuted;
        }
    }

    private void UpdateCommitUsage(ulong used, ulong total)
    {
        double? ratio = UsagePercent(used, total);
        _commitUsage.IsVisible = ratio.HasValue;
        if (ratio is double percent) _commitUsage.Value = percent;
    }

    internal static double? UsagePercent(ulong used, ulong total) =>
        total == 0 || used > total ? null : 100d * used / total;

    private void RenderTopProcesses(IReadOnlyList<ProcessGroupUsage> groups)
    {
        _topProcessRows.Children.Clear();
        if (groups.Count == 0)
        {
            _topProcessRows.Children.Add(ModuleTheme.CreateMutedLabel("Список процессов загружается..."));
            return;
        }

        foreach (var group in groups.Take(5))
        {
            var bar = new ProgressBar
            {
                Minimum = 0,
                Maximum = 100,
                Value = group.RelativeLoad,
                Height = 7,
                Foreground = ModuleTheme.AccentBrush,
                Background = ModuleTheme.TrackBrush
            };

            var rowHeader = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
                ColumnSpacing = 8
            };

            var icon = CreateGroupIconControl(group, 20);
            rowHeader.Children.Add(icon);
            Grid.SetColumn(icon, 0);

            var nameText = new TextBlock
            {
                Text = group.DisplayName,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 14,
                FontWeight = FontWeight.Medium,
                Foreground = ModuleTheme.TextPrimary,
                VerticalAlignment = VerticalAlignment.Center
            };
            rowHeader.Children.Add(nameText);
            Grid.SetColumn(nameText, 1);

            var memText = new TextBlock
            {
                Text = group.WorkingText,
                FontSize = 12.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = ModuleTheme.AccentBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            rowHeader.Children.Add(memText);
            Grid.SetColumn(memText, 2);

            _topProcessRows.Children.Add(new StackPanel
            {
                Spacing = 3,
                Children = { rowHeader, bar }
            });
        }
    }

    private void RenderHistoryEntries(IReadOnlyList<CleanupHistoryEntry> entries)
    {
        _historyRows.Children.Clear();
        if (entries.Count == 0)
        {
            _historyRows.Children.Add(ModuleTheme.CreateMutedLabel("Очисток в истории пока нет."));
            return;
        }

        foreach (var entry in entries.Take(6))
        {
            var badgeBrush = entry.Success ? ModuleTheme.SuccessBrush : ModuleTheme.DangerBrush;
            var grid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                ColumnSpacing = 8
            };

            var left = new StackPanel
            {
                Spacing = 1,
                Children =
                {
                    new TextBlock
                    {
                        Text = $"{entry.Timestamp.LocalDateTime:dd.MM HH:mm:ss} · {entry.Reason}",
                        TextWrapping = TextWrapping.Wrap,
                        FontSize = 13,
                        FontWeight = FontWeight.Medium,
                        Foreground = ModuleTheme.TextPrimary
                    },
                    ModuleTheme.CreateMutedLabel(entry.Details, 11.5)
                }
            };
            grid.Children.Add(left);
            Grid.SetColumn(left, 0);

            var freed = new TextBlock
            {
                Text = $"Δ ОЗУ {entry.FreedText}",
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                FontWeight = FontWeight.SemiBold,
                Foreground = badgeBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            grid.Children.Add(freed);
            Grid.SetColumn(freed, 1);
            bool compactHistory = false;
            grid.SizeChanged += (_, e) =>
            {
                bool next = e.NewSize.Width < 440;
                if (next == compactHistory) return;
                compactHistory = next;
                grid.ColumnDefinitions = new ColumnDefinitions(next ? "*" : "*,Auto");
                grid.RowDefinitions = new RowDefinitions(next ? "Auto,Auto" : "Auto");
                Grid.SetColumn(freed, next ? 0 : 1);
                Grid.SetRow(freed, next ? 1 : 0);
            };

            _historyRows.Children.Add(new Border
            {
                Background = ModuleTheme.PanelBackground,
                BorderBrush = ModuleTheme.BorderSubtleBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 6),
                Child = grid
            });
        }
    }

    private void RenderProcessesList()
    {
        var sortOrder = _sortCombo.SelectedIndex switch
        {
            1 => ProcessSortOrder.PrivateMemory,
            2 => ProcessSortOrder.Name,
            3 => ProcessSortOrder.ProcessCount,
            _ => ProcessSortOrder.WorkingMemory
        };

        var filtered = ProcessGrouping.Filter(_controller.LatestGroups, _searchBox.Text);
        var sorted = ProcessGrouping.Sort(filtered, sortOrder);

        int totalGroups = sorted.Count;
        int totalPages = Math.Max(1, (totalGroups + PageSize - 1) / PageSize);
        if (_currentPage > totalPages)
            _currentPage = totalPages;

        _prevPageButton.IsEnabled = _currentPage > 1;
        _nextPageButton.IsEnabled = _currentPage < totalPages;
        _pageLabel.Text = $"{_currentPage} / {totalPages}";
        _processSummaryLabel.Text = $"Групп: {totalGroups} · процессов: {sorted.Sum(g => g.Count)}";

        _processListPanel.Children.Clear();
        var pageItems = sorted.Skip((_currentPage - 1) * PageSize).Take(PageSize).ToList();

        if (pageItems.Count == 0)
        {
            _processListPanel.Children.Add(ModuleTheme.CreateCard(
                ModuleTheme.CreateMutedLabel("По вашему запросу процессы не найдены.", 13)));
            return;
        }

        foreach (var group in pageItems)
            _processListPanel.Children.Add(BuildProcessGroupCard(group));
    }

    private Control BuildProcessGroupCard(ProcessGroupUsage group)
    {
        bool isExcluded = ProcessExclusion.IsExcluded(group.Name, _controller.Settings.ExcludedProcesses);
        bool isExpanded = _expandedGroups.Contains(group.Name);

        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"),
            ColumnSpacing = 12,
            RowSpacing = 8
        };

        var icon = CreateGroupIconControl(group, 28);
        row.Children.Add(icon);
        Grid.SetColumn(icon, 0);

        var nameStack = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock
                {
                    Text = isExcluded ? $"{group.DisplayName}  [в исключениях]" : group.DisplayName,
                    FontSize = 14,
                    TextWrapping = TextWrapping.Wrap,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = isExcluded ? ModuleTheme.SuccessBrush : ModuleTheme.TextPrimary
                },
                ModuleTheme.CreateMutedLabel($"PID: {group.PidsText}", 11.5)
            }
        };
        row.Children.Add(nameStack);
        Grid.SetColumn(nameStack, 1);

        var memStack = new StackPanel
        {
            Spacing = 1,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock
                {
                    Text = group.WorkingText,
                    FontSize = 13.5,
                    FontWeight = FontWeight.Bold,
                    Foreground = ModuleTheme.AccentBrush,
                    HorizontalAlignment = HorizontalAlignment.Right
                },
                ModuleTheme.CreateMutedLabel($"{(OperatingSystem.IsLinux() ? "VmData" : "Private Bytes")}: {group.PrivateText}", 11)
            }
        };
        row.Children.Add(memStack);
        Grid.SetColumn(memStack, 2);

        var whitelistBtn = ModuleTheme.CreateCompactButton(isExcluded ? "Убрать из искл." : "В исключения");
        whitelistBtn.Click += async (_, _) => await _controller.ToggleProcessExclusionAsync(group.Name);
        whitelistBtn.Margin = new Thickness(0, 0, 6, 4);

        var trimTarget = group.Members[0];
        var trimBtn = ModuleTheme.CreateCompactButton("Сжать RAM");
        trimBtn.IsEnabled = !_controller.IsCleaning;
        ActionFeedback.Bind(trimBtn, "Очищаю…", () => _controller.TrimProcessAsync(trimTarget), _statusBanner);
        trimBtn.Margin = new Thickness(0, 0, 0, 4);
        var actions = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { whitelistBtn, trimBtn }
        };
        row.Children.Add(actions);
        Grid.SetColumn(actions, 3);
        bool compactRow = false;
        row.SizeChanged += (_, e) =>
        {
            bool next = e.NewSize.Width < 680;
            if (next == compactRow) return;
            compactRow = next;
            row.ColumnDefinitions = new ColumnDefinitions(next ? "Auto,*" : "Auto,*,Auto,Auto");
            row.RowDefinitions = new RowDefinitions(next ? "Auto,Auto,Auto" : "Auto");
            Grid.SetColumn(memStack, next ? 1 : 2);
            Grid.SetRow(memStack, next ? 1 : 0);
            memStack.HorizontalAlignment = next ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            Grid.SetColumn(actions, next ? 1 : 3);
            Grid.SetRow(actions, next ? 2 : 0);
        };

        var cardStack = new StackPanel { Spacing = 8 };
        cardStack.Children.Add(row);

        if (group.Members.Count > 1)
        {
            var expandToggle = ModuleTheme.CreateCompactButton(isExpanded ? "Скрыть PID ▲" : $"Показать PID ({group.Members.Count}) ▼");
            expandToggle.HorizontalAlignment = HorizontalAlignment.Left;
            expandToggle.Click += (_, _) =>
            {
                if (!_expandedGroups.Add(group.Name))
                    _expandedGroups.Remove(group.Name);
                RenderProcessesList();
            };
            cardStack.Children.Add(expandToggle);

            if (isExpanded)
            {
                var membersPanel = new StackPanel { Spacing = 4, Margin = new Thickness(38, 4, 0, 0) };
                foreach (var member in group.Members)
                {
                    var memberGrid = new Grid
                    {
                        ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
                        ColumnSpacing = 10,
                        RowSpacing = 6
                    };
                    memberGrid.Children.Add(ModuleTheme.CreateMutedLabel($"PID {member.Pid}", 12));

                    var memberMem = new TextBlock
                    {
                        Text = $"{Format.Bytes(member.WorkingBytes)} · {(OperatingSystem.IsLinux() ? "VmData" : "Private Bytes")} {Format.Bytes(member.PrivateBytes)}",
                        TextWrapping = TextWrapping.Wrap,
                        FontSize = 12,
                        Foreground = ModuleTheme.TextSecondary,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    memberGrid.Children.Add(memberMem);
                    Grid.SetColumn(memberMem, 1);

                    var memberTrim = ModuleTheme.CreateCompactButton("Сжать PID");
                    memberTrim.IsEnabled = !_controller.IsCleaning;
                    ActionFeedback.Bind(memberTrim, "Очищаю…", () => _controller.TrimProcessAsync(member), _statusBanner);
                    memberGrid.Children.Add(memberTrim);
                    Grid.SetColumn(memberTrim, 2);
                    bool compactMember = false;
                    memberGrid.SizeChanged += (_, e) =>
                    {
                        bool next = e.NewSize.Width < 450;
                        if (next == compactMember) return;
                        compactMember = next;
                        memberGrid.ColumnDefinitions = new ColumnDefinitions(next ? "*,Auto" : "Auto,*,Auto");
                        memberGrid.RowDefinitions = new RowDefinitions(next ? "Auto,Auto" : "Auto");
                        Grid.SetColumn(memberTrim, next ? 1 : 2);
                        Grid.SetRow(memberMem, next ? 1 : 0);
                        Grid.SetColumn(memberMem, next ? 0 : 1);
                        Grid.SetColumnSpan(memberMem, next ? 2 : 1);
                    };

                    membersPanel.Children.Add(memberGrid);
                }
                cardStack.Children.Add(membersPanel);
            }
        }

        return ModuleTheme.CreateCard(cardStack, new Thickness(12, 10));
    }

    private Control CreateGroupIconControl(ProcessGroupUsage group, double size)
    {
        if (group.IconBytes is { Length: > 0 } bytes)
        {
            if (!_iconCache.TryGetValue(group.Name, out var bitmap))
            {
                try
                {
                    using var ms = new MemoryStream(bytes);
                    bitmap = new Bitmap(ms);
                }
                catch
                {
                    bitmap = null;
                }
                _iconCache[group.Name] = bitmap;
            }

            if (bitmap is not null)
            {
                return new Image
                {
                    Source = bitmap,
                    Width = size,
                    Height = size,
                    VerticalAlignment = VerticalAlignment.Center
                };
            }
        }

        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 3.0),
            Background = ModuleTheme.AccentSoftBrush,
            BorderBrush = ModuleTheme.BorderBrush,
            BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                Text = group.Monogram,
                FontSize = Math.Max(10, size * 0.45),
                FontWeight = FontWeight.Bold,
                Foreground = ModuleTheme.AccentBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
    }

    private static Control CreateSettingRow(string title, string description, Control editor)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 16,
            RowSpacing = 8
        };

        var labels = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = title, FontSize = 14, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.Medium, Foreground = ModuleTheme.TextPrimary },
                ModuleTheme.CreateMutedLabel(description, 12)
            }
        };
        grid.Children.Add(labels);
        Grid.SetColumn(labels, 0);

        editor.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(editor);
        Grid.SetColumn(editor, 1);
        bool compact = false;
        grid.SizeChanged += (_, e) =>
        {
            bool next = e.NewSize.Width < 580;
            if (next == compact) return;
            compact = next;
            grid.ColumnDefinitions = new ColumnDefinitions(next ? "*" : "*,Auto");
            grid.RowDefinitions = new RowDefinitions(next ? "Auto,Auto" : "Auto");
            Grid.SetColumn(editor, next ? 0 : 1);
            Grid.SetRow(editor, next ? 1 : 0);
        };

        return new Border
        {
            Background = ModuleTheme.PanelBackground,
            BorderBrush = ModuleTheme.BorderSubtleBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(12, 10),
            Child = grid
        };
    }

    private void OnViewLoaded(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => _controller.ActivateView();

    private void OnViewUnloaded(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        _controller.DeactivateView();
    }

    internal void DetachForDispose()
    {
        _controller.StateChanged -= OnControllerStateChanged;
        Unloaded -= OnViewUnloaded;
        Loaded -= OnViewLoaded;
        foreach (var bitmap in _iconCache.Values)
            bitmap?.Dispose();
        _iconCache.Clear();
    }
}
