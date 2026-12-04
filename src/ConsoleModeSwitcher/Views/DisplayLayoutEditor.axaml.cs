using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using ConsoleModeSwitcher.Localization;

namespace ConsoleModeSwitcher.Views;

public sealed partial class DisplayLayoutEditor : UserControl
{
    private readonly ObservableCollection<LayoutMonitorItem> _items = new();
    private readonly Dictionary<LayoutMonitorItem, Border> _borders = new();

    private List<MonitorOption> _connected = new();
    private LayoutMonitorItem? _selected;
    private bool _suppressItemEvents;
    private bool _suppressModeEvents;

    private double _scale = 1;
    private int _originX;
    private int _originY;
    private double _renderPad = 20;

    private bool _dragging;
    private LayoutMonitorItem? _dragItem;
    private Border? _dragBorder;
    private Point _dragStart;
    private int _dragStartX;
    private int _dragStartY;
    private double _dragScale = 1;
    private int _dragOriginX;
    private int _dragOriginY;
    private double _dragPad = 20;

    public DisplayLayoutEditor()
    {
        InitializeComponent();
        MonitorChips.ItemsSource = _items;
    }

    public event EventHandler? Changed;

    public void SetMonitors(IReadOnlyList<MonitorOption> monitors)
    {
        _connected = monitors.ToList();

        foreach (var item in _items)
        {
            var match = _connected.FirstOrDefault(monitor =>
                MonitorDisplayService.IsSameMonitor(item.Monitor, monitor));

            if (match is null)
            {
                continue;
            }

            item.Device = match;
            item.IsConnected = true;
            item.DisplayName = match.DisplayName;
        }

        foreach (var monitor in _connected)
        {
            if (_items.Any(item => MonitorDisplayService.IsSameMonitor(item.Monitor, monitor)))
            {
                continue;
            }

            var item = CreateItemFromMonitor(monitor);
            AttachItem(item);
            _items.Add(item);
        }

        if (_selected is null || !_items.Contains(_selected))
        {
            _selected = _items.FirstOrDefault(item => item.Enabled) ?? _items.FirstOrDefault();
        }

        RebuildCanvas();
        UpdateSelectionPanel();
    }

    public void LoadProfile(MonitorProfileFile profile)
    {
        _suppressItemEvents = true;

        try
        {
            _items.Clear();
            _borders.Clear();

            var used = new HashSet<MonitorOption>();
            foreach (var config in profile.Monitors ?? new List<MonitorConfigFile>())
            {
                var match = _connected.FirstOrDefault(monitor =>
                    MonitorDisplayService.IsSameMonitor(config.Monitor, monitor));

                if (match is not null)
                {
                    used.Add(match);
                }

                var item = new LayoutMonitorItem
                {
                    Monitor = config.Monitor,
                    DisplayName = match?.DisplayName ?? BuildDisplayName(config.Monitor),
                    IsConnected = match is not null,
                    Device = match,
                    Width = config.Width,
                    Height = config.Height,
                    RefreshHz = config.RefreshHz,
                    X = config.X,
                    Y = config.Y,
                    Primary = config.Primary,
                    Enabled = config.Enabled,
                    HdrEnabled = config.HdrEnabled ?? (match?.Identity.HdrEnabled ?? false),
                };

                AttachItem(item);
                _items.Add(item);
            }

            foreach (var monitor in _connected.Where(monitor => !used.Contains(monitor)))
            {
                var item = CreateItemFromMonitor(monitor);
                AttachItem(item);
                _items.Add(item);
            }
        }
        finally
        {
            _suppressItemEvents = false;
        }

        NormalizeAroundPrimary();
        _selected = _items.FirstOrDefault(item => item.Primary && item.Enabled) ??
                    _items.FirstOrDefault(item => item.Enabled) ??
                    _items.FirstOrDefault();

        RebuildCanvas();
        UpdateSelectionPanel();
    }

    public void LoadCurrent()
    {
        if (MonitorDisplayService.TryCaptureCurrent(out var draft) && draft is not null)
        {
            LoadProfile(draft);
            return;
        }

        Clear();
    }

    public void Clear()
    {
        _suppressItemEvents = true;

        try
        {
            _items.Clear();
            _borders.Clear();

            foreach (var monitor in _connected)
            {
                var item = CreateItemFromMonitor(monitor);
                AttachItem(item);
                _items.Add(item);
            }
        }
        finally
        {
            _suppressItemEvents = false;
        }

        var primary = _items.FirstOrDefault(item => item.Device?.IsActive == true) ?? _items.FirstOrDefault();

        if (primary is not null)
        {
            primary.Enabled = true;
            MakePrimaryInternal(primary);
        }

        _selected = primary;
        RebuildCanvas();
        UpdateSelectionPanel();
    }

    public bool TryBuild(out List<MonitorConfigFile> monitors, out string error)
    {
        monitors = new List<MonitorConfigFile>();
        error = string.Empty;

        var enabled = _items.Where(item => item.Enabled).ToList();

        if (enabled.Count == 0)
        {
            error = Localizer.Get("NoEnabledDisplays");
            return false;
        }

        var primary = enabled.FirstOrDefault(item => item.Primary);

        if (primary is null)
        {
            error = Localizer.Get("PrimaryRequired");
            return false;
        }

        if (enabled.Count(item => item.Primary) > 1)
        {
            error = Localizer.Get("PrimaryRequired");
            return false;
        }

        if (HasOverlap(enabled))
        {
            error = Localizer.Get("LayoutOverlap");
            return false;
        }

        if (!IsLayoutConnected(enabled))
        {
            error = Localizer.Get("LayoutDisconnected");
            return false;
        }

        var offsetX = primary.X;
        var offsetY = primary.Y;

        foreach (var item in _items)
        {
            monitors.Add(new MonitorConfigFile
            {
                Monitor = item.Monitor,
                Width = item.Width,
                Height = item.Height,
                RefreshHz = item.RefreshHz,
                X = item.X - offsetX,
                Y = item.Y - offsetY,
                Primary = item.Enabled && ReferenceEquals(item, primary),
                Enabled = item.Enabled,
                HdrEnabled = item.HdrSupported ? item.HdrEnabled : null,
            });
        }

        return true;
    }

    private LayoutMonitorItem CreateItemFromMonitor(MonitorOption monitor)
    {
        var mode = ResolveInitialMode(
            monitor,
            monitor.CurrentWidth,
            monitor.CurrentHeight,
            monitor.CurrentRefreshHz);

        return new LayoutMonitorItem
        {
            Monitor = monitor.Identity,
            DisplayName = monitor.DisplayName,
            IsConnected = true,
            Device = monitor,
            Width = mode.Width,
            Height = mode.Height,
            RefreshHz = mode.RefreshHz,
            Enabled = false,
            X = 0,
            Y = 0,
            HdrEnabled = monitor.Identity.HdrEnabled == true,
        };
    }

    private static DisplayModeOption ResolveInitialMode(
        MonitorOption monitor,
        uint width,
        uint height,
        uint refresh)
    {
        if (width >= 640 && height >= 480)
        {
            var exact = monitor.Modes.FirstOrDefault(mode =>
                mode.Width == width && mode.Height == height && mode.RefreshHz == refresh);

            if (exact is not null)
            {
                return exact;
            }

            var sameResolution = monitor.Modes.FirstOrDefault(mode =>
                mode.Width == width && mode.Height == height);

            if (sameResolution is not null)
            {
                return sameResolution;
            }
        }

        return monitor.Modes.FirstOrDefault() ?? new DisplayModeOption
        {
            Width = 1920,
            Height = 1080,
            RefreshHz = 60,
        };
    }

    private void AttachItem(LayoutMonitorItem item) =>
        item.PropertyChanged += Item_PropertyChanged;

    private void Item_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_suppressItemEvents || sender is not LayoutMonitorItem item)
        {
            return;
        }

        if (e.PropertyName == nameof(LayoutMonitorItem.Enabled))
        {
            if (item.Enabled)
            {
                PlaceNewItem(item);
                if (!_items.Any(candidate => candidate.Enabled && candidate.Primary))
                {
                    MakePrimaryInternal(item);
                }
            }
            else if (item.Primary)
            {
                item.Primary = false;
                var next = _items.FirstOrDefault(candidate => candidate.Enabled && !ReferenceEquals(candidate, item));

                if (next is not null)
                {
                    MakePrimaryInternal(next);
                }
            }

            _selected = item;
            RaiseChanged();
            RebuildCanvas();
            UpdateSelectionPanel();
        }
    }

    private void NormalizeAroundPrimary()
    {
        var primary = _items.FirstOrDefault(item => item.Primary && item.Enabled) ??
                      _items.FirstOrDefault(item => item.Enabled);

        if (primary is null)
        {
            _suppressItemEvents = true;
            try
            {
                foreach (var item in _items)
                {
                    item.Primary = false;
                }
            }
            finally
            {
                _suppressItemEvents = false;
            }

            return;
        }

        MakePrimaryInternal(primary);
    }

    private void MakePrimary(LayoutMonitorItem item)
    {
        if (!item.Enabled)
        {
            item.Enabled = true;
        }

        MakePrimaryInternal(item);
        _selected = item;
        RaiseChanged();
        RebuildCanvas();
        UpdateSelectionPanel();
    }

    private void MakePrimaryInternal(LayoutMonitorItem primary)
    {
        _suppressItemEvents = true;

        try
        {
            var offsetX = primary.X;
            var offsetY = primary.Y;

            foreach (var item in _items)
            {
                item.Primary = ReferenceEquals(item, primary);
                item.X -= offsetX;
                item.Y -= offsetY;
            }
        }
        finally
        {
            _suppressItemEvents = false;
        }
    }

    private void PlaceNewItem(LayoutMonitorItem item)
    {
        var others = _items.Where(candidate => candidate.Enabled && !ReferenceEquals(candidate, item)).ToList();

        if (others.Count == 0)
        {
            item.X = 0;
            item.Y = 0;
            return;
        }

        if (!OverlapsAny(item, others))
        {
            return;
        }

        var primary = others.FirstOrDefault(candidate => candidate.Primary) ?? others[0];
        var right = others.Max(candidate => (long)candidate.X + candidate.Width);
        item.X = (int)right;
        item.Y = primary.Y;

        var guard = 0;
        while (OverlapsAny(item, others) && guard++ < 64)
        {
            item.Y += (int)Math.Max(1, item.Height);
        }
    }

    private void EnsureNoOverlap(LayoutMonitorItem item)
    {
        var others = _items.Where(candidate => candidate.Enabled && !ReferenceEquals(candidate, item)).ToList();

        if (others.Count > 0 && OverlapsAny(item, others))
        {
            PlaceNewItem(item);
        }
    }

    private static bool IsLayoutConnected(IReadOnlyList<LayoutMonitorItem> items)
    {
        if (items.Count <= 1)
        {
            return true;
        }

        var visited = new HashSet<LayoutMonitorItem> { items[0] };
        var queue = new Queue<LayoutMonitorItem>();
        queue.Enqueue(items[0]);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var candidate in items)
            {
                if (visited.Contains(candidate) || !Touches(current, candidate))
                {
                    continue;
                }

                visited.Add(candidate);
                queue.Enqueue(candidate);
            }
        }

        return visited.Count == items.Count;
    }

    private static bool Touches(LayoutMonitorItem left, LayoutMonitorItem right)
    {
        var leftRight = (long)left.X + Math.Max(1, left.Width);
        var rightRight = (long)right.X + Math.Max(1, right.Width);
        var leftBottom = (long)left.Y + Math.Max(1, left.Height);
        var rightBottom = (long)right.Y + Math.Max(1, right.Height);

        var horizontalTouch = leftRight == right.X || rightRight == left.X;
        var horizontalOverlap = Math.Min(leftBottom, rightBottom) - Math.Max(left.Y, right.Y);
        if (horizontalTouch && horizontalOverlap > 0)
        {
            return true;
        }

        var verticalTouch = leftBottom == right.Y || rightBottom == left.Y;
        var verticalOverlap = Math.Min(leftRight, rightRight) - Math.Max(left.X, right.X);
        return verticalTouch && verticalOverlap > 0;
    }

    private static bool HasOverlap(IReadOnlyList<LayoutMonitorItem> items)
    {
        for (var i = 0; i < items.Count; i++)
        {
            for (var j = i + 1; j < items.Count; j++)
            {
                if (Overlaps(items[i], items[j]))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool OverlapsAny(LayoutMonitorItem item, IReadOnlyList<LayoutMonitorItem> others) =>
        others.Any(other => Overlaps(item, other));

    private static bool Overlaps(LayoutMonitorItem left, LayoutMonitorItem right)
    {
        var leftRight = (long)left.X + Math.Max(1, left.Width);
        var rightRight = (long)right.X + Math.Max(1, right.Width);
        var leftBottom = (long)left.Y + Math.Max(1, left.Height);
        var rightBottom = (long)right.Y + Math.Max(1, right.Height);

        return left.X < rightRight &&
               right.X < leftRight &&
               left.Y < rightBottom &&
               right.Y < leftBottom;
    }

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    private void LayoutCanvas_SizeChanged(object? sender, SizeChangedEventArgs e) => RebuildCanvas();

    private void RebuildCanvas()
    {
        LayoutCanvas.Children.Clear();
        _borders.Clear();

        var enabled = _items.Where(item => item.Enabled).ToList();
        if (enabled.Count == 0)
        {
            return;
        }

        var minX = enabled.Min(item => item.X);
        var minY = enabled.Min(item => item.Y);
        var maxX = enabled.Max(item => (long)item.X + Math.Max(1, item.Width));
        var maxY = enabled.Max(item => (long)item.Y + Math.Max(1, item.Height));

        var canvasWidth = LayoutCanvas.Bounds.Width;
        var canvasHeight = LayoutCanvas.Bounds.Height;

        if (canvasWidth < 40)
        {
            canvasWidth = 520;
        }

        if (canvasHeight < 40)
        {
            canvasHeight = 200;
        }

        const double padding = 18;
        var contentWidth = Math.Max(1, maxX - minX);
        var contentHeight = Math.Max(1, maxY - minY);
        var scale = Math.Min(
            (canvasWidth - padding * 2) / contentWidth,
            (canvasHeight - padding * 2) / contentHeight);
        scale = Math.Clamp(scale, 0.01, 1.0);

        _scale = scale;
        _originX = minX;
        _originY = minY;
        _renderPad = padding;

        foreach (var item in enabled)
        {
            var border = CreateMonitorVisual(item, scale);
            var left = padding + (item.X - minX) * scale;
            var top = padding + (item.Y - minY) * scale;
            Canvas.SetLeft(border, left);
            Canvas.SetTop(border, top);
            LayoutCanvas.Children.Add(border);
            _borders[item] = border;
        }
    }

    private Border CreateMonitorVisual(LayoutMonitorItem item, double scale)
    {
        var width = Math.Max(40, item.Width * scale);
        var height = Math.Max(30, item.Height * scale);

        var border = new Border
        {
            Width = width,
            Height = height,
            Padding = new Thickness(6),
            ClipToBounds = true,
            Cursor = new Cursor(StandardCursorType.SizeAll),
            Tag = item,
        };

        border.Classes.Add("layoutMonitor");

        if (item.Primary)
        {
            border.Classes.Add("primary");
        }

        if (ReferenceEquals(item, _selected))
        {
            border.Classes.Add("selected");
        }

        var stack = new StackPanel { Spacing = 2 };
        stack.Children.Add(new TextBlock
        {
            Text = item.DisplayName,
            FontWeight = FontWeight.SemiBold,
            FontSize = 11,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        stack.Children.Add(new TextBlock
        {
            Text = $"{item.Width} × {item.Height} @ {item.RefreshHz} Hz",
            FontSize = 10,
            Opacity = 0.8,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        if (item.Primary)
        {
            stack.Children.Add(new TextBlock
            {
                Text = Localizer.Get("ProfileTooltipPrimary"),
                FontSize = 10,
                FontWeight = FontWeight.SemiBold,
                Foreground = this.FindResource("SystemControlForegroundAccentBrush") as IBrush,
            });
        }

        border.Child = stack;
        border.PointerPressed += MonitorBorder_PointerPressed;
        border.PointerMoved += MonitorBorder_PointerMoved;
        border.PointerReleased += MonitorBorder_PointerReleased;
        border.PointerCaptureLost += MonitorBorder_PointerCaptureLost;

        return border;
    }

    private void SelectItem(LayoutMonitorItem item, bool rebuild)
    {
        _selected = item;

        if (rebuild)
        {
            RebuildCanvas();
        }
        else
        {
            ApplySelectionClasses();
        }

        UpdateSelectionPanel();
    }

    private void ApplySelectionClasses()
    {
        foreach (var child in LayoutCanvas.Children)
        {
            if (child is not Border border || border.Tag is not LayoutMonitorItem item)
            {
                continue;
            }

            border.Classes.Set("selected", ReferenceEquals(item, _selected));
        }
    }

    private void UpdateSelectionPanel()
    {
        SelectionPanel.IsVisible = true;
        var item = _selected;

        _suppressModeEvents = true;

        try
        {
            if (item is null)
            {
                SelectedName.Text = Localizer.Get("SelectMonitor");
                ResolutionCombo.ItemsSource = null;
                RefreshCombo.ItemsSource = null;
                ResolutionCombo.IsEnabled = false;
                RefreshCombo.IsEnabled = false;
                HdrCheck.IsChecked = false;
                HdrCheck.IsEnabled = false;
                PrimaryCheck.IsChecked = false;
                PrimaryCheck.IsEnabled = false;
                SelectionHint.Text = string.Empty;
                return;
            }

            var suffix = item.Primary ? $" — {Localizer.Get("ProfileTooltipPrimary")}" : string.Empty;
            var disconnected = item.IsConnected ? string.Empty : $" — {Localizer.Get("DisplayNotConnected")}";
            SelectedName.Text = item.DisplayName + suffix + disconnected;

            var modes = GetModeOptions(item);
            var resolutions = modes
                .GroupBy(mode => (mode.Width, mode.Height))
                .Select(group => group.First())
                .OrderByDescending(mode => mode.Width)
                .ThenByDescending(mode => mode.Height)
                .ToList();

            ResolutionCombo.ItemsSource = resolutions;
            ResolutionCombo.SelectedItem = resolutions.FirstOrDefault(mode =>
                mode.Width == item.Width && mode.Height == item.Height) ?? resolutions.FirstOrDefault();

            var refreshes = modes
                .Where(mode => mode.Width == item.Width && mode.Height == item.Height)
                .OrderByDescending(mode => mode.RefreshHz)
                .ToList();

            RefreshCombo.ItemsSource = refreshes;
            RefreshCombo.SelectedItem = refreshes.FirstOrDefault(mode =>
                mode.RefreshHz == item.RefreshHz) ?? refreshes.FirstOrDefault();

            HdrCheck.IsChecked = item.HdrEnabled;
            HdrCheck.IsEnabled = item.HdrSupported;
            PrimaryCheck.IsChecked = item.Primary;
            PrimaryCheck.IsEnabled = item.Enabled && !item.Primary;
            ResolutionCombo.IsEnabled = item.IsConnected && resolutions.Count > 0;
            RefreshCombo.IsEnabled = item.IsConnected && refreshes.Count > 0;
            SelectionHint.Text = item.IsConnected ? string.Empty : Localizer.Get("DisplayNotConnected");
        }
        finally
        {
            _suppressModeEvents = false;
        }
    }

    private static IReadOnlyList<DisplayModeOption> GetModeOptions(LayoutMonitorItem item)
    {
        if (item.Modes.Count > 0)
        {
            return item.Modes;
        }

        return new[]
        {
            new DisplayModeOption
            {
                Width = item.Width,
                Height = item.Height,
                RefreshHz = item.RefreshHz,
            },
        };
    }

    private void ResolutionCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressModeEvents || _selected is null ||
            ResolutionCombo.SelectedItem is not DisplayModeOption resolution)
        {
            return;
        }

        var item = _selected;
        _suppressModeEvents = true;

        try
        {
            item.Width = resolution.Width;
            item.Height = resolution.Height;

            var refreshes = GetModeOptions(item)
                .Where(mode => mode.Width == resolution.Width && mode.Height == resolution.Height)
                .OrderByDescending(mode => mode.RefreshHz)
                .ToList();

            RefreshCombo.ItemsSource = refreshes;
            var current = refreshes.FirstOrDefault(mode => mode.RefreshHz == item.RefreshHz) ??
                          refreshes.FirstOrDefault();
            RefreshCombo.SelectedItem = current;

            if (current is not null)
            {
                item.RefreshHz = current.RefreshHz;
            }
        }
        finally
        {
            _suppressModeEvents = false;
        }

        EnsureNoOverlap(item);
        RaiseChanged();
        RebuildCanvas();
        UpdateSelectionPanel();
    }

    private void RefreshCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressModeEvents || _selected is null ||
            RefreshCombo.SelectedItem is not DisplayModeOption refresh)
        {
            return;
        }

        _selected.RefreshHz = refresh.RefreshHz;
        RaiseChanged();
        UpdateSelectionPanel();
    }

    private void HdrCheck_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null)
        {
            return;
        }

        _selected.HdrEnabled = HdrCheck.IsChecked == true;
        RaiseChanged();
    }

    private void PrimaryCheck_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null || _selected.Primary)
        {
            PrimaryCheck.IsChecked = true;
            return;
        }

        if (PrimaryCheck.IsChecked == true)
        {
            MakePrimary(_selected);
        }
        else
        {
            PrimaryCheck.IsChecked = true;
        }
    }

    private void Chip_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Border { DataContext: LayoutMonitorItem item })
        {
            SelectItem(item, rebuild: true);
        }
    }

    private void MonitorBorder_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Border border || border.Tag is not LayoutMonitorItem item)
        {
            return;
        }

        SelectItem(item, rebuild: false);

        if (!item.Enabled || item.Primary)
        {
            e.Handled = true;
            return;
        }

        if (!e.GetCurrentPoint(border).Properties.IsLeftButtonPressed)
        {
            return;
        }

        _dragging = true;
        _dragItem = item;
        _dragBorder = border;
        _dragStart = e.GetPosition(LayoutCanvas);
        _dragStartX = item.X;
        _dragStartY = item.Y;
        _dragScale = _scale;
        _dragOriginX = _originX;
        _dragOriginY = _originY;
        _dragPad = _renderPad;

        e.Pointer.Capture(border);
        e.Handled = true;
    }

    private void MonitorBorder_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_dragging || _dragItem is null || _dragBorder is null)
        {
            return;
        }

        var point = e.GetPosition(LayoutCanvas);
        var dx = (point.X - _dragStart.X) / Math.Max(0.0001, _dragScale);
        var dy = (point.Y - _dragStart.Y) / Math.Max(0.0001, _dragScale);

        var rawX = _dragStartX + (int)Math.Round(dx);
        var rawY = _dragStartY + (int)Math.Round(dy);

        var (x, y) = ResolveDragPosition(_dragItem, rawX, rawY, _dragScale);

        _dragItem.X = x;
        _dragItem.Y = y;

        Canvas.SetLeft(_dragBorder, _dragPad + (x - _dragOriginX) * _dragScale);
        Canvas.SetTop(_dragBorder, _dragPad + (y - _dragOriginY) * _dragScale);
        e.Handled = true;
    }

    private void MonitorBorder_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        CompleteDrag(e.Pointer);
    }

    private void MonitorBorder_PointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        CompleteDrag(null);
    }

    private void CompleteDrag(IPointer? pointer)
    {
        if (!_dragging)
        {
            return;
        }

        _dragging = false;
        pointer?.Capture(null);
        _dragItem = null;
        _dragBorder = null;

        RaiseChanged();
        RebuildCanvas();
        UpdateSelectionPanel();
    }

    private (int X, int Y) ResolveDragPosition(
        LayoutMonitorItem item,
        int rawX,
        int rawY,
        double scale)
    {
        var others = _items
            .Where(candidate => candidate.Enabled && !ReferenceEquals(candidate, item))
            .ToList();

        if (others.Count == 0)
        {
            return (rawX, rawY);
        }

        var threshold = Math.Max(1, (int)Math.Round(16 / Math.Max(0.0001, scale)));
        var xSegments = others
            .Select(other => (Start: other.X, Size: (int)Math.Max(1, other.Width)))
            .ToList();
        var ySegments = others
            .Select(other => (Start: other.Y, Size: (int)Math.Max(1, other.Height)))
            .ToList();

        var snappedX = SnapAxis(rawX, item.Width, xSegments, threshold);
        var snappedY = SnapAxis(rawY, item.Height, ySegments, threshold);

        var candidateX = snappedX;
        var candidateY = snappedY;

        if (!OverlapsAt(item, candidateX, candidateY, others))
        {
            return (candidateX, candidateY);
        }

        var candidates = new List<(int X, int Y)>
        {
            (rawX, rawY),
            (snappedX, snappedY),
        };

        foreach (var other in others)
        {
            candidates.Add((other.X + (int)Math.Max(1, other.Width), snappedY));
            candidates.Add((other.X - (int)Math.Max(1, item.Width), snappedY));
            candidates.Add((snappedX, other.Y + (int)Math.Max(1, other.Height)));
            candidates.Add((snappedX, other.Y - (int)Math.Max(1, item.Height)));
        }

        var bestX = item.X;
        var bestY = item.Y;
        var bestDistance = double.MaxValue;

        foreach (var candidate in candidates)
        {
            if (OverlapsAt(item, candidate.X, candidate.Y, others))
            {
                continue;
            }

            var distance = Math.Pow(candidate.X - rawX, 2) + Math.Pow(candidate.Y - rawY, 2);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                bestX = candidate.X;
                bestY = candidate.Y;
            }
        }

        return (bestX, bestY);
    }

    private static int SnapAxis(
        int value,
        uint size,
        IReadOnlyList<(int Start, int Size)> others,
        int threshold)
    {
        var best = value;
        var bestDistance = threshold + 1;
        var itemSize = (int)Math.Max(1, size);

        foreach (var other in others)
        {
            Consider(other.Start);
            Consider(other.Start + other.Size);
            Consider(other.Start - itemSize);
            Consider(other.Start + other.Size - itemSize);
        }

        return best;

        void Consider(int candidate)
        {
            var distance = Math.Abs(candidate - value);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = candidate;
            }
        }
    }

    private static bool OverlapsAt(
        LayoutMonitorItem item,
        int x,
        int y,
        IReadOnlyList<LayoutMonitorItem> others)
    {
        var itemRight = (long)x + Math.Max(1, item.Width);
        var itemBottom = (long)y + Math.Max(1, item.Height);

        foreach (var other in others)
        {
            var otherRight = (long)other.X + Math.Max(1, other.Width);
            var otherBottom = (long)other.Y + Math.Max(1, other.Height);

            if (x < otherRight &&
                other.X < itemRight &&
                y < otherBottom &&
                other.Y < itemBottom)
            {
                return true;
            }
        }

        return false;
    }

    private static string BuildDisplayName(DisplayMonitorModel monitor)
    {
        if (!string.IsNullOrWhiteSpace(monitor.FriendlyName))
        {
            return monitor.FriendlyName;
        }

        return !string.IsNullOrWhiteSpace(monitor.DevicePath)
            ? monitor.DevicePath
            : Localizer.Get("MonitorLabel");
    }
}
