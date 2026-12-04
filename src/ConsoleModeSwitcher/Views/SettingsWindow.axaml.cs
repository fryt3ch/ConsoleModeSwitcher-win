using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ConsoleModeSwitcher.Localization;

namespace ConsoleModeSwitcher.Views;

public sealed partial class SettingsWindow : Window
{
    private const int MaxLogLines = 2000;

    private readonly Func<AppSettings, bool, Task> _onSave;
    private readonly Func<string, Task> _onLanguageChanged;
    private readonly Func<string, Task> _onThemeChanged;
    private readonly Func<Task> _onToggleMonitoring;
    private readonly Func<Dictionary<string, string>, Task> _onGameRulesChanged;
    private readonly Func<bool, Task<string?>> _onSteamIntroChanged;
    private readonly IEngineStatusProvider _engineStatus;
    private readonly Dictionary<string, string> _allRules;
    private readonly ConcurrentQueue<string> _logQueue = new();
    private readonly List<string> _logLines = new();
    private readonly SemaphoreSlim _saveGate = new(1, 1);

    private AppSettings _working;
    private List<SteamGame> _steamGames = new();
    private DispatcherTimer? _refreshTimer;
    private DispatcherTimer? _statusTimer;
    private DispatcherTimer? _statusFadeTimer;
    private DispatcherTimer? _logFlushTimer;
    private bool _isClosed;
    private bool _initialized;
    private bool _suppressLanguageChange = true;
    private bool _suppressAutoSave;
    private bool _refreshingGames;
    private bool _refreshingProfiles;
    private bool _gamesLoaded;
    private bool _logSubscribed;
    private bool _refreshingProfileList;
    private bool _suppressProfileSelection;
    private bool _togglingMonitoring;
    private bool _togglingSteamIntro;
    private List<ProfileListItem> _profileItems = new();

    private string? _editingId;
    private bool _editorDirty;
    private bool _suppressEditorEvents;
    private bool _refreshingMonitors;
    private bool _layoutInitialized;
    private List<MonitorOption> _monitors = new();

    private const string NoAudioDeviceId = "";
    private bool _refreshingAudio;
    private bool _suppressAudioEvents;
    private List<AudioDeviceInfo> _audioDevices = new();
    private List<AudioDeviceOption> _audioOptions = new();
    private List<AudioDeviceChoice> _audioChoices = new();

    public SettingsWindow(
        AppSettings settings,
        Func<AppSettings, bool, Task> onSave,
        Func<string, Task> onLanguageChanged,
        Func<string, Task> onThemeChanged,
        Func<Task> onToggleMonitoring,
        Func<Dictionary<string, string>, Task> onGameRulesChanged,
        Func<bool, Task<string?>> onSteamIntroChanged,
        IEngineStatusProvider engineStatus)
    {
        _working = settings;
        _allRules = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (settings.GameProfiles is not null)
        {
            foreach (var pair in settings.GameProfiles)
            {
                _allRules[pair.Key] = DisplayProfileStore.ResolveId(pair.Value) ?? pair.Value;
            }
        }
        _onSave = onSave;
        _onLanguageChanged = onLanguageChanged;
        _onThemeChanged = onThemeChanged;
        _onToggleMonitoring = onToggleMonitoring;
        _onGameRulesChanged = onGameRulesChanged;
        _onSteamIntroChanged = onSteamIntroChanged;
        _engineStatus = engineStatus;

        InitializeComponent();

        Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://ConsoleModeSwitcher/Assets/app.ico")));
        TransparencyLevelHint = new[]
        {
            WindowTransparencyLevel.Mica,
            WindowTransparencyLevel.AcrylicBlur,
            WindowTransparencyLevel.Blur,
        };

        Opened += OnOpened;
        Closed += OnClosed;

        TVControlCheck.Click += (_, _) =>
        {
            UpdateTvEnabled();
            QueueAutoSave();
        };

        AutoSwitchCheck.Click += (_, _) => QueueAutoSave();
        RequireSteamCheck.Click += (_, _) => QueueAutoSave();
        ApplyDesktopOnStartCheck.Click += (_, _) => QueueAutoSave();
        AutostartCheck.Click += (_, _) => QueueAutoSave();
        HideSteamOnDesktopExitCheck.Click += (_, _) => QueueAutoSave();
        DisableBigPictureIntroCheck.Click += DisableBigPictureIntroCheck_Click;
        TVAutoHomeCheck.Click += (_, _) => QueueAutoSave();
        TVAutoOffCheck.Click += (_, _) => QueueAutoSave();

        ProfileNameBox.TextChanged += (_, _) => MarkEditorDirty();
        LayoutEditor.Changed += (_, _) => MarkEditorDirty();

        GracePeriodBox.ValueChanged += (_, _) => QueueAutoSave();
        WinHoldBox.ValueChanged += (_, _) => QueueAutoSave();
        TVStartupBox.ValueChanged += (_, _) => QueueAutoSave();

        HAServerBox.LostFocus += (_, _) => QueueAutoSave();
        HATokenBox.LostFocus += (_, _) => QueueAutoSave();
        TVEntityBox.LostFocus += (_, _) => QueueAutoSave();
        TVSourceBox.LostFocus += (_, _) => QueueAutoSave();
        TVHdmiUriBox.LostFocus += (_, _) => QueueAutoSave();

        PropertyChanged += OnWindowPropertyChanged;

        LoadSettings();
        _suppressLanguageChange = false;
        _initialized = true;
        UpdateThemeIcon();
        UpdateNavSelection();
        UpdateHeaderSubtitle();
        UpdateMaximizeIcon();

        _engineStatus.StateChanged += OnEngineStatusChanged;
        UpdateMonitoringStatus();
        UpdateModeStatus();
        UpdateGamepadStatus();
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _refreshTimer.Tick += (_, _) => RefreshTimer_Tick();
        _refreshTimer.Start();

        SubscribeLog();
        _logFlushTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _logFlushTimer.Tick += (_, _) => FlushLogBuffer();
        _logFlushTimer.Start();

        if (Application.Current is not null)
        {
            Application.Current.ActualThemeVariantChanged += OnActualThemeVariantChanged;
        }

        UpdateWindowBackground();
        ApplyWindowChrome();
        UpdateNavSelection();
        UpdateHeaderSubtitle();
        RefreshProfiles();
        RefreshProfileList();
        _ = RefreshGamesAsync();
        _ = RefreshMonitorsAsync();
        _ = RefreshAudioDevicesAsync();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _isClosed = true;

        _refreshTimer?.Stop();
        _refreshTimer = null;

        _logFlushTimer?.Stop();
        _logFlushTimer = null;

        _statusTimer?.Stop();
        _statusTimer = null;

        _statusFadeTimer?.Stop();
        _statusFadeTimer = null;

        PropertyChanged -= OnWindowPropertyChanged;
        _engineStatus.StateChanged -= OnEngineStatusChanged;

        if (Application.Current is not null)
        {
            Application.Current.ActualThemeVariantChanged -= OnActualThemeVariantChanged;
        }

        if (_logSubscribed)
        {
            AppLogger.LineWritten -= OnLogLine;
            _logSubscribed = false;
        }
    }

    private void SubscribeLog()
    {
        if (_logSubscribed)
        {
            return;
        }

        AppLogger.LineWritten += OnLogLine;
        _logSubscribed = true;

        _logLines.Clear();
        _logLines.AddRange(AppLogger.GetRecentLines(500));
        UpdateLogView(scrollToEnd: true);
    }

    private void OnLogLine(string line)
    {
        _logQueue.Enqueue(line);
    }

    private void FlushLogBuffer()
    {
        if (_isClosed)
        {
            return;
        }

        var added = false;
        while (_logQueue.TryDequeue(out var line))
        {
            _logLines.Add(line);
            added = true;
        }

        if (!added)
        {
            return;
        }

        if (_logLines.Count > MaxLogLines)
        {
            _logLines.RemoveRange(0, _logLines.Count - MaxLogLines);
        }

        if (Tabs.SelectedItem == LogTab)
        {
            UpdateLogView(scrollToEnd: true);
        }
    }

    private void UpdateLogView(bool scrollToEnd)
    {
        if (_isClosed)
        {
            return;
        }

        LogTextBox.Text = _logLines.Count == 0
            ? Localizer.Get("NoLogEntries")
            : string.Join(Environment.NewLine, _logLines);

        if (scrollToEnd)
        {
            LogTextBox.CaretIndex = LogTextBox.Text?.Length ?? 0;
            LogTextBox.SelectionStart = LogTextBox.CaretIndex;
            LogTextBox.SelectionEnd = LogTextBox.CaretIndex;
        }
    }

    private void LoadSettings()
    {
        var profiles = DisplayProfileStore.ListProfileNames();

        RuleProfileCombo.ItemsSource = new List<string>(profiles);

        GracePeriodBox.Value = _working.GracePeriodSeconds;
        WinHoldBox.Value = _working.WinHoldSeconds;

        AutoSwitchCheck.IsChecked = _working.AutoSwitch;
        RequireSteamCheck.IsChecked = _working.RequireSteam;
        ApplyDesktopOnStartCheck.IsChecked = _working.ApplyDesktopOnStart;
        AutostartCheck.IsChecked = AutostartService.IsEnabled();
        DisableBigPictureIntroCheck.IsChecked = _working.DisableBigPictureIntro;
        HideSteamOnDesktopExitCheck.IsChecked = _working.HideSteamOnDesktopExit;

        TVControlCheck.IsChecked = _working.TVControl;
        HAServerBox.Text = _working.HAServer;
        HATokenBox.Text = _working.HAToken;
        TVEntityBox.Text = _working.TVEntity;
        TVSourceBox.Text = _working.TVSource;
        TVHdmiUriBox.Text = _working.TVHdmiUri;
        TVStartupBox.Value = _working.TVStartupSeconds;
        TVAutoHomeCheck.IsChecked = _working.TVAutoHome;
        TVAutoOffCheck.IsChecked = _working.TVAutoOff;

        _suppressLanguageChange = true;
        LanguageCombo.SelectedIndex = _working.Language switch
        {
            "ru" => 1,
            "en" => 2,
            _ => 0,
        };
        _suppressLanguageChange = false;

        UpdateTvEnabled();
        RebuildRulesList();
    }

    private static void UpdateProfileCombo(
        ComboBox combo,
        IReadOnlyList<string> profiles,
        string? fallbackReference = null)
    {
        if (combo.IsDropDownOpen)
        {
            return;
        }

        var current = (combo.ItemsSource as IEnumerable<string>)?.ToList() ?? new List<string>();
        if (current.SequenceEqual(profiles, StringComparer.OrdinalIgnoreCase))
        {
            return;
        }

        var currentText = combo.SelectedItem as string;
        if (string.IsNullOrWhiteSpace(currentText))
        {
            currentText = combo.Text;
        }

        var currentId = string.IsNullOrWhiteSpace(currentText)
            ? null
            : DisplayProfileStore.ResolveId(currentText);
        var reference = fallbackReference ?? currentId;

        combo.ItemsSource = new List<string>(profiles);

        if (!string.IsNullOrWhiteSpace(currentText) &&
            profiles.Contains(currentText, StringComparer.OrdinalIgnoreCase))
        {
            combo.SelectedItem = profiles.First(profile =>
                string.Equals(profile, currentText, StringComparison.OrdinalIgnoreCase));
            return;
        }

        if (!string.IsNullOrWhiteSpace(reference))
        {
            var fallbackName = DisplayProfileStore.GetDisplayName(reference);
            if (!string.IsNullOrWhiteSpace(fallbackName) &&
                profiles.Contains(fallbackName, StringComparer.OrdinalIgnoreCase))
            {
                combo.SelectedItem = profiles.First(profile =>
                    string.Equals(profile, fallbackName, StringComparison.OrdinalIgnoreCase));
                return;
            }
        }

        if (!string.IsNullOrWhiteSpace(currentText))
        {
            combo.Text = currentText;
        }
    }

    private void UpdateTvEnabled()
    {
        var enabled = TVControlCheck.IsChecked == true;

        HAServerBox.IsEnabled = enabled;
        HATokenBox.IsEnabled = enabled;
        TVEntityBox.IsEnabled = enabled;
        TVSourceBox.IsEnabled = enabled;
        TVHdmiUriBox.IsEnabled = enabled;
        TVStartupBox.IsEnabled = enabled;
        TVAutoHomeCheck.IsEnabled = enabled;
        TVAutoOffCheck.IsEnabled = enabled;
    }

    private void RefreshTimer_Tick()
    {
        if (_isClosed)
        {
            return;
        }

        UpdateGamepadStatus();

        if (Tabs.SelectedItem == GeneralTab)
        {
            RefreshProfiles();
        }
        else if (Tabs.SelectedItem == GamesTab)
        {
            RefreshProfiles();
            _ = RefreshGamesAsync();
        }
        else if (Tabs.SelectedItem == ProfilesTab)
        {
            RefreshProfileList();
        }
    }

    private void RefreshProfiles()
    {
        if (_refreshingProfiles || _isClosed)
        {
            return;
        }

        _refreshingProfiles = true;
        var previousSuppressAutoSave = _suppressAutoSave;
        _suppressAutoSave = true;

        try
        {
            var profiles = DisplayProfileStore.ListProfileNames();

            UpdateProfileCombo(RuleProfileCombo, profiles);
            UpdateComboProfileTooltip(RuleProfileCombo, string.Empty);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to refresh display profiles", ex);
        }
        finally
        {
            _suppressAutoSave = previousSuppressAutoSave;
            _refreshingProfiles = false;
        }
    }

    private void RefreshProfileList()
    {
        if (_refreshingProfileList || _isClosed)
        {
            return;
        }

        _refreshingProfileList = true;

        try
        {
            var items = DisplayProfileStore.GetProfileItems();
            ProfilesEmptyText.IsVisible = items.Count == 0;

            var consoleId = DisplayProfileStore.ResolveId(_working.ConsoleMode) ??
                            (string.IsNullOrWhiteSpace(_working.ConsoleMode) ? null : _working.ConsoleMode.Trim());
            var usedByGames = GetGameUsedProfiles();

            foreach (var item in items)
            {
                item.IsConsole = string.Equals(item.Id, consoleId, StringComparison.OrdinalIgnoreCase);
                item.IsUsed = usedByGames.Contains(item.Id);
            }

            if (SameProfileItems(_profileItems, items))
            {
                return;
            }

            var selectedId = (ProfilesList.SelectedItem as ProfileListItem)?.Id;

            _suppressProfileSelection = true;
            ProfilesList.ItemsSource = items;
            _profileItems = items.ToList();
            ProfilesEmptyText.IsVisible = _profileItems.Count == 0;

            if (!string.IsNullOrWhiteSpace(selectedId))
            {
                ProfilesList.SelectedItem = items.FirstOrDefault(item =>
                    string.Equals(item.Id, selectedId, StringComparison.OrdinalIgnoreCase));
            }

            _suppressProfileSelection = false;
            UpdateProfileActions();
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to refresh the display profile list", ex);
        }
        finally
        {
            _refreshingProfileList = false;
        }
    }

    private static bool SameProfileItems(
        IReadOnlyList<ProfileListItem> left,
        IReadOnlyList<ProfileListItem> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Count; i++)
        {
            if (!string.Equals(left[i].Id, right[i].Id, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(left[i].Name, right[i].Name, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(left[i].Summary, right[i].Summary, StringComparison.Ordinal) ||
                left[i].IsUsed != right[i].IsUsed ||
                left[i].IsConsole != right[i].IsConsole)
            {
                return false;
            }
        }

        return true;
    }

    private void UpdateComboProfileTooltip(ComboBox combo, string fallback)
    {
        var profile = GetComboText(combo, fallback);
        var summary = string.IsNullOrWhiteSpace(profile)
            ? string.Empty
            : DisplayProfileStore.GetProfileSummary(profile);

        ToolTip.SetTip(combo, string.IsNullOrWhiteSpace(summary) ? null : summary);
    }

    private void ProfilesList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressProfileSelection)
        {
            return;
        }

        if (ProfilesList.SelectedItem is ProfileListItem item)
        {
            LoadProfileIntoEditor(item.Id, asCopy: false);
        }

        UpdateProfileActions();
    }

    private void UpdateProfileActions()
    {
        if (ApplyProfileButton is null ||
            SetConsoleProfileButton is null ||
            ClearConsoleProfileButton is null ||
            DuplicateProfileButton is null ||
            DeleteProfileButton is null)
        {
            return;
        }

        var selected = ProfilesList.SelectedItem as ProfileListItem;
        var hasSelection = selected is not null;
        var isConsole = selected?.IsConsole == true;

        DuplicateProfileButton.IsVisible = hasSelection;
        SetConsoleProfileButton.IsVisible = hasSelection && !isConsole;
        ClearConsoleProfileButton.IsVisible = hasSelection && isConsole;
        DeleteProfileButton.IsVisible = hasSelection;
    }

    private void MarkEditorDirty()
    {
        if (_suppressEditorEvents)
        {
            return;
        }

        _editorDirty = true;
    }

    private async Task RefreshMonitorsAsync()
    {
        if (_refreshingMonitors || _isClosed)
        {
            return;
        }

        _refreshingMonitors = true;

        try
        {
            var monitors = await Task.Run(MonitorDisplayService.GetMonitors);
            if (_isClosed)
            {
                return;
            }

            _monitors = monitors.ToList();
            LayoutEditor.SetMonitors(_monitors);

            if (!_layoutInitialized && _monitors.Count > 0)
            {
                _layoutInitialized = true;
                LayoutEditor.LoadCurrent();
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to enumerate displays", ex);
        }
        finally
        {
            _refreshingMonitors = false;
        }
    }

    private async Task RefreshAudioDevicesAsync()
    {
        if (_refreshingAudio || _isClosed || AudioOutputCombo.IsDropDownOpen)
        {
            return;
        }

        _refreshingAudio = true;

        try
        {
            var devices = await Task.Run(AudioSwitchService.GetDevices);
            if (_isClosed || AudioOutputCombo.IsDropDownOpen)
            {
                return;
            }

            if (SameAudioDevices(_audioDevices, devices))
            {
                return;
            }

            var target = AudioOutputCombo.SelectedItem as AudioDeviceOption;
            var blacklist = _audioChoices
                .Where(choice => choice.IsBlacklisted)
                .Select(choice => new AudioEndpointRef { Id = choice.Id, Name = choice.Name })
                .ToList();

            _audioDevices = devices.ToList();
            BuildAudioLists(_audioDevices, target?.Id, blacklist, target?.Name);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to enumerate audio devices", ex);
        }
        finally
        {
            _refreshingAudio = false;
        }
    }

    private static bool SameAudioDevices(
        IReadOnlyList<AudioDeviceInfo> left,
        IReadOnlyList<AudioDeviceInfo> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Count; i++)
        {
            if (!string.Equals(left[i].Id, right[i].Id, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(left[i].Name, right[i].Name, StringComparison.Ordinal) ||
                left[i].State != right[i].State ||
                left[i].IsDefault != right[i].IsDefault)
            {
                return false;
            }
        }

        return true;
    }

    private void BuildAudioLists(
        IReadOnlyList<AudioDeviceInfo> devices,
        string? targetId,
        IReadOnlyList<AudioEndpointRef>? blacklist,
        string? targetNameFallback = null)
    {
        var knownIds = new HashSet<string>(
            devices.Select(device => device.Id),
            StringComparer.OrdinalIgnoreCase);

        var blockedIds = new HashSet<string>(
            blacklist?.Select(device => device.Id) ?? Enumerable.Empty<string>(),
            StringComparer.OrdinalIgnoreCase);

        var options = new List<AudioDeviceOption>
        {
            new()
            {
                Id = NoAudioDeviceId,
                Name = string.Empty,
                DisplayName = Localizer.Get("AudioDoNotChange"),
            },
        };

        foreach (var device in devices)
        {
            options.Add(new AudioDeviceOption
            {
                Id = device.Id,
                Name = device.Name,
                DisplayName = FormatAudioDeviceName(device.Name, device.State),
                IsAvailable = device.State == AudioDeviceState.Active,
            });
        }

        if (!string.IsNullOrWhiteSpace(targetId) && !knownIds.Contains(targetId))
        {
            var name = string.IsNullOrWhiteSpace(targetNameFallback) ? targetId : targetNameFallback;
            options.Add(new AudioDeviceOption
            {
                Id = targetId,
                Name = name,
                DisplayName = FormatAudioUnavailable(name),
                IsAvailable = false,
            });
        }

        var choices = devices
            .Select(device => new AudioDeviceChoice
            {
                Id = device.Id,
                Name = device.Name,
                DisplayName = FormatAudioDeviceName(device.Name, device.State),
                IsAvailable = device.State == AudioDeviceState.Active,
            })
            .ToList();

        if (blacklist is not null)
        {
            foreach (var device in blacklist)
            {
                if (string.IsNullOrWhiteSpace(device.Id) || knownIds.Contains(device.Id))
                {
                    continue;
                }

                choices.Add(new AudioDeviceChoice
                {
                    Id = device.Id,
                    Name = device.Name,
                    DisplayName = FormatAudioUnavailable(
                        string.IsNullOrWhiteSpace(device.Name) ? device.Id : device.Name),
                    IsAvailable = false,
                });
            }
        }

        foreach (var choice in choices)
        {
            choice.IsBlacklisted = blockedIds.Contains(choice.Id);
        }

        var editorOffset = ProfileEditorScroll.Offset;
        var audioOffset = AudioBlacklistScroll.Offset;

        _suppressAudioEvents = true;
        try
        {
            if (SameAudioOptions(_audioOptions, options))
            {
                AudioOutputCombo.SelectedItem = _audioOptions.FirstOrDefault(option =>
                    string.Equals(option.Id, targetId, StringComparison.OrdinalIgnoreCase)) ??
                    _audioOptions.FirstOrDefault();
            }
            else
            {
                _audioOptions = options;
                AudioOutputCombo.ItemsSource = options;
                AudioOutputCombo.SelectedItem = options.FirstOrDefault(option =>
                    string.Equals(option.Id, targetId, StringComparison.OrdinalIgnoreCase)) ?? options[0];
            }

            if (SameAudioChoices(_audioChoices, choices))
            {
                foreach (var choice in _audioChoices)
                {
                    choice.IsBlacklisted = blockedIds.Contains(choice.Id);
                }
            }
            else
            {
                _audioChoices = choices;
                AudioBlacklistList.ItemsSource = choices;
            }
        }
        finally
        {
            _suppressAudioEvents = false;
        }

        UpdateAudioEnabled();
        RestoreEditorScroll(editorOffset, audioOffset);
    }

    private static bool SameAudioOptions(
        IReadOnlyList<AudioDeviceOption> left,
        IReadOnlyList<AudioDeviceOption> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Count; i++)
        {
            if (!string.Equals(left[i].Id, right[i].Id, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(left[i].DisplayName, right[i].DisplayName, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static bool SameAudioChoices(
        IReadOnlyList<AudioDeviceChoice> left,
        IReadOnlyList<AudioDeviceChoice> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Count; i++)
        {
            if (!string.Equals(left[i].Id, right[i].Id, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(left[i].DisplayName, right[i].DisplayName, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private void RestoreEditorScroll(Vector editorOffset, Vector audioOffset)
    {
        if (editorOffset != default)
        {
            Dispatcher.UIThread.Post(
                () => ProfileEditorScroll.Offset = editorOffset,
                DispatcherPriority.Background);
        }

        if (audioOffset != default)
        {
            Dispatcher.UIThread.Post(
                () => AudioBlacklistScroll.Offset = audioOffset,
                DispatcherPriority.Background);
        }
    }

    private void AudioOutputCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressAudioEvents)
        {
            return;
        }

        if (AudioOutputCombo.SelectedItem is AudioDeviceOption selected &&
            selected.Id.Length > 0)
        {
            var choice = _audioChoices.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, selected.Id, StringComparison.OrdinalIgnoreCase));

            if (choice is { IsBlacklisted: true })
            {
                choice.IsBlacklisted = false;
            }
        }

        UpdateAudioEnabled();
        MarkEditorDirty();
    }

    private void UpdateAudioEnabled()
    {
        var target = AudioOutputCombo.SelectedItem as AudioDeviceOption;
        AudioBlacklistPanel.IsEnabled =
            target is not null && !string.Equals(target.Id, NoAudioDeviceId, StringComparison.Ordinal);
    }

    private static string FormatAudioDeviceName(string name, AudioDeviceState state)
    {
        var display = string.IsNullOrWhiteSpace(name) ? Localizer.Get("AudioDeviceFallback") : name;

        if (state == AudioDeviceState.Active)
        {
            return display;
        }

        var key = state switch
        {
            AudioDeviceState.Disabled => "AudioStateDisabled",
            AudioDeviceState.Unplugged => "AudioStateUnplugged",
            _ => "AudioStateNotPresent",
        };

        return $"{display} ({Localizer.Get(key)})";
    }

    private static string FormatAudioUnavailable(string name) =>
        $"{name} ({Localizer.Get("AudioStateNotPresent")})";

    private void LoadProfileIntoEditor(string id, bool asCopy)
    {
        if (!DisplayProfileStore.TryGetMonitorProfile(id, out var profile) || profile is null)
        {
            SetStatus(Localizer.Get("ProfileReadFailed"), isError: true);
            return;
        }

        _suppressEditorEvents = true;
        try
        {
            var name = profile.Name;
            if (asCopy)
            {
                name = BuildCopyName(name);
            }

            ProfileNameBox.Text = name;
            LayoutEditor.LoadProfile(profile);
            BuildAudioLists(
                _audioDevices,
                profile.AudioDevice?.Id,
                profile.AudioBlacklist,
                profile.AudioDevice?.Name);
        }
        finally
        {
            _suppressEditorEvents = false;
        }

        _editingId = asCopy ? null : id;
        _editorDirty = asCopy;
        _layoutInitialized = true;

        if (asCopy)
        {
            _suppressProfileSelection = true;
            ProfilesList.SelectedItem = null;
            _suppressProfileSelection = false;
        }

        UpdateProfileActions();
    }

    private void ClearEditor()
    {
        _suppressEditorEvents = true;
        try
        {
            ProfileNameBox.Text = string.Empty;
            LayoutEditor.LoadCurrent();
            BuildAudioLists(_audioDevices, null, null);
        }
        finally
        {
            _suppressEditorEvents = false;
        }

        _editingId = null;
        _editorDirty = false;
        _layoutInitialized = _monitors.Count > 0;

        _suppressProfileSelection = true;
        ProfilesList.SelectedItem = null;
        _suppressProfileSelection = false;

        UpdateProfileActions();
    }

    private string BuildCopyName(string name)
    {
        var baseName = string.IsNullOrWhiteSpace(name) ? "Profile" : name;
        var candidate = Localizer.Format("ProfileCopyName", baseName);
        var index = 2;

        while (DisplayProfileStore.Exists(candidate))
        {
            candidate = Localizer.Format("ProfileCopyNameNumbered", baseName, index);
            index++;
        }

        return candidate;
    }

    private bool TryBuildProfileFromEditor(out MonitorProfileFile profile, out string error)
    {
        profile = new MonitorProfileFile();
        error = string.Empty;

        if (!LayoutEditor.TryBuild(out var monitors, out var layoutError))
        {
            error = layoutError;
            return false;
        }

        profile.Version = 3;
        profile.Name = ProfileNameBox.Text?.Trim() ?? string.Empty;
        profile.Monitors = monitors;

        var audioTarget = AudioOutputCombo.SelectedItem as AudioDeviceOption;
        if (audioTarget is null || string.Equals(audioTarget.Id, NoAudioDeviceId, StringComparison.Ordinal))
        {
            profile.AudioDevice = null;
        }
        else
        {
            profile.AudioDevice = new AudioEndpointRef
            {
                Id = audioTarget.Id,
                Name = audioTarget.Name,
            };
        }

        var audioDeviceId = profile.AudioDevice?.Id;
        profile.AudioBlacklist = string.IsNullOrWhiteSpace(audioDeviceId)
            ? new List<AudioEndpointRef>()
            : _audioChoices
                .Where(choice => choice.IsBlacklisted &&
                                 !string.Equals(choice.Id, audioDeviceId, StringComparison.OrdinalIgnoreCase))
                .Select(choice => new AudioEndpointRef { Id = choice.Id, Name = choice.Name })
                .ToList();

        profile.CreatedUtc = DateTime.UtcNow;
        return true;
    }

    private bool TrySaveCurrentProfile(out string? savedId)
    {
        savedId = null;

        if (!TryBuildProfileFromEditor(out var draft, out var buildError))
        {
            SetStatus(buildError, isError: true);
            return false;
        }

        if (!DisplayProfileStore.TrySave(_editingId, ProfileNameBox.Text, draft, out savedId, out var errorKey))
        {
            SetStatus(Localizer.Get(errorKey ?? "ProfileSaveFailed"), isError: true);
            return false;
        }

        _editingId = savedId;
        _editorDirty = false;

        RefreshProfileList();
        RefreshProfiles();
        RebuildRulesList();

        if (!string.IsNullOrWhiteSpace(savedId))
        {
            SelectProfileById(savedId);
        }

        return true;
    }

    private void SelectProfileById(string id)
    {
        var item = _profileItems.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, id, StringComparison.OrdinalIgnoreCase));

        if (item is null)
        {
            return;
        }

        _suppressProfileSelection = true;
        ProfilesList.SelectedItem = item;
        _suppressProfileSelection = false;
        UpdateProfileActions();
    }

    private void NewProfile_Click(object? sender, RoutedEventArgs e)
    {
        ClearEditor();
        ProfileNameBox.Focus();
    }

    private void DuplicateProfile_Click(object? sender, RoutedEventArgs e)
    {
        if (ProfilesList.SelectedItem is not ProfileListItem selected)
        {
            SetStatus(Localizer.Get("SelectProfile"), isError: true);
            return;
        }

        LoadProfileIntoEditor(selected.Id, asCopy: true);
        ProfileNameBox.Focus();
    }

    private void SaveProfile_Click(object? sender, RoutedEventArgs e)
    {
        if (TrySaveCurrentProfile(out _))
        {
            SetStatus(Localizer.Get("ProfileSaved"), isError: false);
        }
    }

    private void DeleteProfile_Click(object? sender, RoutedEventArgs e)
    {
        if (ProfilesList.SelectedItem is not ProfileListItem selected)
        {
            SetStatus(Localizer.Get("SelectProfile"), isError: true);
            return;
        }

        if (IsProfileInUse(selected.Id))
        {
            SetStatus(Localizer.Get("ProfileInUse"), isError: true);
            return;
        }

        if (DisplayProfileStore.TryDelete(selected.Id, out var errorKey))
        {
            SetStatus(Localizer.Get("ProfileDeleted"), isError: false);

            if (string.Equals(_editingId, selected.Id, StringComparison.OrdinalIgnoreCase))
            {
                ClearEditor();
            }

            RefreshProfileList();
            RefreshProfiles();
            RebuildRulesList();
            return;
        }

        SetStatus(Localizer.Get(errorKey ?? "ProfileDeleteFailed"), isError: true);
    }

    private async void ApplyProfile_Click(object? sender, RoutedEventArgs e)
    {
        if (!TryBuildProfileFromEditor(out var profile, out var buildError))
        {
            SetStatus(buildError, isError: true);
            return;
        }

        var (success, errorKey) = await Task.Run(() =>
        {
            var ok = DisplayProfileStore.TryApplyDraft(profile, out var error);
            return (ok, error);
        });

        SetStatus(
            success
                ? Localizer.Get("ProfileApplied")
                : Localizer.Get(errorKey == "MonitorNotConnected" ? "MonitorNotConnected" : "ProfileApplyFailed"),
            isError: !success);
    }

    private async void SetConsoleProfile_Click(object? sender, RoutedEventArgs e)
    {
        if (_isClosed)
        {
            return;
        }

        if (!TrySaveCurrentProfile(out var savedId) || string.IsNullOrWhiteSpace(savedId))
        {
            return;
        }

        ClearStatus();
        await _saveGate.WaitAsync();

        var previous = _working.ConsoleMode;
        var displayName = DisplayProfileStore.GetDisplayName(savedId) ?? ProfileNameBox.Text?.Trim() ?? savedId;

        try
        {
            _working.ConsoleMode = savedId;
            _working.DesktopMode = DisplayProfileStore.DesktopProfileId;

            if (await PersistAsync())
            {
                RefreshProfileList();
                SelectProfileById(savedId);

                if (!_isClosed)
                {
                    SetStatus(Localizer.Format("ConsoleProfileAssigned", displayName), isError: false);
                }
            }
            else
            {
                _working.ConsoleMode = previous;
            }
        }
        catch (Exception ex)
        {
            _working.ConsoleMode = previous;
            AppLogger.Error("Failed to assign Console profile", ex);

            if (!_isClosed)
            {
                SetStatus(Localizer.Format("SaveError", ex.Message), isError: true);
            }
        }
        finally
        {
            _saveGate.Release();
        }
    }

    private async void ClearConsoleProfile_Click(object? sender, RoutedEventArgs e)
    {
        if (_isClosed)
        {
            return;
        }

        ClearStatus();
        await _saveGate.WaitAsync();

        var previous = _working.ConsoleMode;

        try
        {
            _working.ConsoleMode = string.Empty;

            if (await PersistAsync())
            {
                RefreshProfileList();

                if (!_isClosed)
                {
                    SetStatus(Localizer.Get("ConsoleProfileCleared"), isError: false);
                }
            }
            else
            {
                _working.ConsoleMode = previous;
            }
        }
        catch (Exception ex)
        {
            _working.ConsoleMode = previous;
            AppLogger.Error("Failed to clear Console profile", ex);

            if (!_isClosed)
            {
                SetStatus(Localizer.Format("SaveError", ex.Message), isError: true);
            }
        }
        finally
        {
            _saveGate.Release();
        }
    }

    private HashSet<string> GetUsedProfiles()
    {
        var used = GetGameUsedProfiles();
        AddProfileReference(used, _working.ConsoleMode);
        AddProfileReference(used, _working.DesktopMode);
        AddProfileReference(used, DisplayProfileStore.DesktopProfileId);
        return used;
    }

    private HashSet<string> GetGameUsedProfiles()
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var profile in _allRules.Values)
        {
            AddProfileReference(used, profile);
        }

        return used;
    }

    private static void AddProfileReference(HashSet<string> used, string? profile)
    {
        if (string.IsNullOrWhiteSpace(profile))
        {
            return;
        }

        used.Add(DisplayProfileStore.ResolveId(profile) ?? profile.Trim());
    }

    private bool IsProfileInUse(string id)
    {
        var normalized = DisplayProfileStore.ResolveId(id) ?? id;
        return GetUsedProfiles().Contains(normalized);
    }

    private async Task RefreshGamesAsync()
    {
        if (_refreshingGames || _isClosed)
        {
            return;
        }

        _refreshingGames = true;

        try
        {
            if (!_gamesLoaded)
            {
                GamesStatusText.Text = Localizer.Get("GamesSearching");
            }

            var games = await Task.Run(() => SteamGameScanner.ScanCached());
            if (_isClosed)
            {
                return;
            }

            var changed = !_steamGames.SequenceEqual(games);

            if (!SteamGameCombo.IsDropDownOpen)
            {
                if (changed)
                {
                    var selected = SteamGameCombo.SelectedItem as SteamGame;

                    _steamGames = games.ToList();
                    SteamGameCombo.ItemsSource = _steamGames;

                    if (selected is not null)
                    {
                        SteamGameCombo.SelectedItem = _steamGames
                            .FirstOrDefault(game => game.AppId == selected.AppId);
                    }

                    RebuildRulesList();
                }

                GamesStatusText.Text = _steamGames.Count == 0
                    ? Localizer.Get("GamesNotFound")
                    : Localizer.Format("GamesFound", _steamGames.Count);
            }

            _gamesLoaded = true;
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to load Steam games", ex);
            if (!_isClosed)
            {
                GamesStatusText.Text = Localizer.Get("GamesError");
            }
        }
        finally
        {
            _refreshingGames = false;
        }
    }

    private void RebuildRulesList()
    {
        var items = _allRules
            .Select(pair => new GameRuleItem(
                pair.Key,
                ResolveGameDisplay(pair.Key),
                DisplayProfileStore.GetDisplayName(pair.Value) ?? pair.Value,
                DisplayProfileStore.GetProfileSummary(pair.Value)))
            .ToList();

        RulesList.ItemsSource = items;
        RuleCountText.Text = items.Count == 0
            ? Localizer.Get("NoRules")
            : Localizer.Format("RulesCount", items.Count);
    }

    private string ResolveGameDisplay(string key)
    {
        if (key.StartsWith("appid:", StringComparison.OrdinalIgnoreCase) &&
            ulong.TryParse(key["appid:".Length..], out var appId))
        {
            var game = _steamGames.FirstOrDefault(candidate => candidate.AppId == appId);
            return game is null ? key : $"{game.Name} ({appId})";
        }

        return Localizer.Format("ProcessSuffix", key);
    }

    private async void ExportLog_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var target = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Localizer.Get("ExportLogTitle"),
                SuggestedFileName = $"ConsoleModeSwitcher-log-{DateTime.Now:yyyyMMdd-HHmmss}.log",
                DefaultExtension = "log",
                FileTypeChoices = new[]
                {
                    new FilePickerFileType("Log") { Patterns = new[] { "*.log", "*.txt" } },
                },
                ShowOverwritePrompt = true,
            });

            if (target is null)
            {
                return;
            }

            var content = File.Exists(AppPaths.LogPath)
                ? await File.ReadAllTextAsync(AppPaths.LogPath)
                : string.Join(Environment.NewLine, _logLines);

            await File.WriteAllTextAsync(target.Path.LocalPath, content);
            SetStatus(Localizer.Get("LogExported"), isError: false);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to export log", ex);
            SetStatus(Localizer.Format("LogExportError", ex.Message), isError: true);
        }
    }

    private void OpenDataFolder_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            AppPaths.EnsureCreated();
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{AppPaths.Root}\"",
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to open data folder", ex);
            SetStatus(Localizer.Get("OpenFolderError"), isError: true);
        }
    }

    private void Tabs_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_initialized)
        {
            return;
        }

        ClearStatus();
        UpdateNavSelection();
        UpdateHeaderSubtitle();

        if (Tabs.SelectedItem == ProfilesTab)
        {
            RefreshProfileList();
            _ = RefreshAudioDevicesAsync();

            if (_monitors.Count == 0)
            {
                _ = RefreshMonitorsAsync();
            }
        }
        else if (Tabs.SelectedItem == LogTab)
        {
            UpdateLogView(scrollToEnd: true);
        }
        else if (Tabs.SelectedItem == GeneralTab)
        {
            RefreshProfiles();
        }
    }

    private async void DisableBigPictureIntroCheck_Click(object? sender, RoutedEventArgs e)
    {
        if (_togglingSteamIntro || _suppressAutoSave || _isClosed)
        {
            return;
        }

        var desired = DisableBigPictureIntroCheck.IsChecked == true;
        _togglingSteamIntro = true;
        DisableBigPictureIntroCheck.IsEnabled = false;

        try
        {
            var errorKey = await _onSteamIntroChanged(desired);

            if (!string.IsNullOrWhiteSpace(errorKey))
            {
                DisableBigPictureIntroCheck.IsChecked = !desired;
                SetStatus(Localizer.Get(errorKey), isError: true);
                QueueAutoSave();
                return;
            }

            var status = Localizer.Get(desired ? "SteamIntroEnabled" : "SteamIntroDisabled");

            if (SteamIntroService.IsSteamRunning())
            {
                status += " " + Localizer.Get("SteamIntroRestartRequired");
                SetStatus(status, isError: false, duration: TimeSpan.FromSeconds(10));
            }
            else
            {
                SetStatus(status, isError: false);
            }

            QueueAutoSave();
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to change the Steam Big Picture intro state", ex);
            DisableBigPictureIntroCheck.IsChecked = !desired;
            SetStatus(Localizer.Format("SaveError", ex.Message), isError: true);
            QueueAutoSave();
        }
        finally
        {
            DisableBigPictureIntroCheck.IsEnabled = true;
            _togglingSteamIntro = false;
        }
    }

    private async void LanguageCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressLanguageChange || _isClosed)
        {
            return;
        }

        var language = LanguageCombo.SelectedIndex switch
        {
            1 => "ru",
            2 => "en",
            _ => "system",
        };

        await ApplyLanguageAsync(language);
    }

    private async Task ApplyLanguageAsync(string language)
    {
        var previous = _working.Language;
        _working.Language = language;

        try
        {
            await _onLanguageChanged(language);
            RefreshDynamicTexts();
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to change language", ex);
            _working.Language = previous;

            _suppressLanguageChange = true;
            LanguageCombo.SelectedIndex = previous switch
            {
                "ru" => 1,
                "en" => 2,
                _ => 0,
            };
            _suppressLanguageChange = false;

            SetStatus(Localizer.Format("SaveError", ex.Message), isError: true);
        }
    }

    private void OnActualThemeVariantChanged(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            UpdateThemeIcon();
            UpdateWindowBackground();
        });
    }

    private void UpdateWindowBackground()
    {
        var level = ActualTransparencyLevel;
        var needsSolidBackground =
            level == WindowTransparencyLevel.None ||
            level == WindowTransparencyLevel.Transparent;

        Background = needsSolidBackground
            ? this.FindResource("AppBackgroundBrush") as IBrush
            : Brushes.Transparent;
    }

    private void ApplyWindowChrome()
    {
        try
        {
            Win32Properties.SetWindowCornerPreference(
                this,
                Win32Properties.WindowCornerPreference.Round);
        }
        catch
        {
            // Older Windows versions do not support rounded corner preferences.
        }

        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            return;
        }

        try
        {
            var handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (handle == IntPtr.Zero)
            {
                return;
            }

            var borderColorNone = unchecked((int)DwmColorNone);
            _ = DwmSetWindowAttribute(
                handle,
                DwmBorderColor,
                ref borderColorNone,
                sizeof(int));

            var borderThickness = 0;
            _ = DwmSetWindowAttribute(
                handle,
                DwmVisibleFrameBorderThickness,
                ref borderThickness,
                sizeof(int));
        }
        catch
        {
            // Window frame customization is only available on Windows 11.
        }
    }

    private const uint DwmColorNone = 0xFFFFFFFE;
    private const int DwmBorderColor = 34;
    private const int DwmVisibleFrameBorderThickness = 37;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(
        IntPtr hwnd,
        int attribute,
        ref int value,
        int size);

    private async void ThemeButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_isClosed)
        {
            return;
        }

        var previous = _working.Theme;
        var next = ThemeService.IsDarkEffective() ? "light" : "dark";
        _working.Theme = next;

        try
        {
            await _onThemeChanged(next);
        }
        catch (Exception ex)
        {
            _working.Theme = previous;
            AppLogger.Error("Failed to change theme", ex);
            SetStatus(Localizer.Format("SaveError", ex.Message), isError: true);
        }

        UpdateThemeIcon();
    }

    private void UpdateThemeIcon()
    {
        if (ThemeIcon is null || ThemeButton is null)
        {
            return;
        }

        var isDark = ThemeService.IsDarkEffective();
        ThemeIcon.Data = this.FindResource(isDark ? "IconSun" : "IconMoon") as Geometry;
        ToolTip.SetTip(ThemeButton, Localizer.Get(isDark ? "SwitchToLight" : "SwitchToDark"));
    }

    private void OnEngineStatusChanged(EngineState state)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!_isClosed)
            {
                UpdateMonitoringStatus();
                UpdateModeStatus();
            }
        });
    }

    private void UpdateMonitoringStatus()
    {
        if (MonitoringStatusText is null || MonitoringStatusBadge is null)
        {
            return;
        }

        var active = _engineStatus.CurrentState.MonitoringEnabled;
        MonitoringStatusText.Text = Localizer.Get(active ? "ActiveStatus" : "InactiveStatus");
        MonitoringStatusBadge.Classes.Set("active", active);
        MonitoringStatusBadge.Classes.Set("inactive", !active);
    }

    private void UpdateModeStatus()
    {
        if (ModeStatusText is null || ModeStatusBadge is null)
        {
            return;
        }

        var isConsole = _engineStatus.CurrentState.IsConsole;
        ModeStatusText.Text = Localizer.Get(isConsole ? "ModeConsoleShort" : "ModeDesktopShort");
        ModeStatusBadge.Classes.Set("console", isConsole);
        ModeStatusBadge.Classes.Set("desktop", !isConsole);
    }

    private void UpdateGamepadStatus()
    {
        if (GamepadCountText is null || GamepadStatusBadge is null)
        {
            return;
        }

        var count = XInput.GetConnectedControllerCount();
        GamepadCountText.Text = count.ToString();
        GamepadStatusBadge.Classes.Set("empty", count == 0);
        ToolTip.SetTip(GamepadStatusBadge, Localizer.Format("GamepadsConnected", count));
    }

    private async void MonitoringStatusBadge_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_isClosed || _togglingMonitoring)
        {
            return;
        }

        var point = e.GetCurrentPoint(MonitoringStatusBadge);
        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        e.Handled = true;
        _togglingMonitoring = true;

        try
        {
            await _onToggleMonitoring();
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to toggle monitoring", ex);
            if (!_isClosed)
            {
                SetStatus(Localizer.Format("SaveError", ex.Message), isError: true);
            }
        }
        finally
        {
            _togglingMonitoring = false;
        }
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            Close();
            return;
        }

        if ((e.KeyModifiers & KeyModifiers.Control) != 0)
        {
            var index = e.Key switch
            {
                Key.D1 or Key.NumPad1 => 0,
                Key.D2 or Key.NumPad2 => 1,
                Key.D3 or Key.NumPad3 => 2,
                Key.D4 or Key.NumPad4 => 3,
                Key.D5 or Key.NumPad5 => 4,
                _ => -1,
            };

            if (index >= 0)
            {
                Tabs.SelectedIndex = index;
                e.Handled = true;
            }
        }
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == WindowStateProperty)
        {
            UpdateMaximizeIcon();
        }
    }

    private void UpdateMaximizeIcon()
    {
        if (MaximizeIcon is null || MaximizeButton is null)
        {
            return;
        }

        var maximized = WindowState == WindowState.Maximized;
        MaximizeIcon.Text = maximized ? "\uE923" : "\uE922";
        ToolTip.SetTip(MaximizeButton, Localizer.Get(maximized ? "Restore" : "Maximize"));
    }

    private void MinimizeButton_Click(object? sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void MaximizeButton_Click(object? sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private void CloseButton_Click(object? sender, RoutedEventArgs e)
    {
        Close();
    }

    private void Nav_Click(object? sender, RoutedEventArgs e)
    {
        var index = SectionIndex((sender as Control)?.Tag as string);
        if (index >= 0)
        {
            Tabs.SelectedIndex = index;
        }
    }

    private void UpdateNavSelection()
    {
        var buttons = GetNavButtons();
        for (var i = 0; i < buttons.Length; i++)
        {
            buttons[i].Classes.Set("selected", i == Tabs.SelectedIndex);
        }
    }

    private void UpdateHeaderSubtitle()
    {
        if (HeaderSubtitle is not null)
        {
            HeaderSubtitle.Text = Localizer.Get(SectionKey(Tabs.SelectedIndex));
        }
    }

    private Button[] GetNavButtons() =>
    [
        NavGeneralButton,
        NavProfilesButton,
        NavTvButton,
        NavGamesButton,
        NavLogButton,
    ];

    private static string SectionKey(int index) => index switch
    {
        0 => "TabGeneral",
        1 => "TabProfiles",
        2 => "TabTv",
        3 => "TabGames",
        4 => "TabLog",
        _ => "Settings",
    };

    private static int SectionIndex(string? key) => key switch
    {
        "TabGeneral" => 0,
        "TabProfiles" => 1,
        "TabTv" => 2,
        "TabGames" => 3,
        "TabLog" => 4,
        _ => -1,
    };

    private void RefreshDynamicTexts()
    {
        ClearStatus();

        DisplayProfileStore.InvalidateSummaryCache();
        RefreshProfiles();
        RefreshProfileList();

        UpdateThemeIcon();
        UpdateNavSelection();
        UpdateHeaderSubtitle();
        UpdateMaximizeIcon();
        UpdateMonitoringStatus();
        UpdateModeStatus();
        UpdateGamepadStatus();
        RebuildRulesList();

        if (_gamesLoaded)
        {
            GamesStatusText.Text = _steamGames.Count == 0
                ? Localizer.Get("GamesNotFound")
                : Localizer.Format("GamesFound", _steamGames.Count);
        }
        else
        {
            GamesStatusText.Text = Localizer.Get("GamesSearching");
        }

        if (Tabs.SelectedItem == LogTab)
        {
            UpdateLogView(scrollToEnd: true);
        }
    }

    private async void AddRule_Click(object? sender, RoutedEventArgs e)
    {
        ClearStatus();

        var profile = GetComboText(RuleProfileCombo, string.Empty);
        if (string.IsNullOrWhiteSpace(profile))
        {
            SetStatus(Localizer.Get("AddRuleNeedProfile"), isError: true);
            return;
        }

        var profileId = DisplayProfileStore.ResolveId(profile);
        if (profileId is null)
        {
            SetStatus(Localizer.Format("ProfileNotFound", profile), isError: true);
            return;
        }

        var profileName = DisplayProfileStore.GetDisplayName(profileId) ?? profile;

        string key;
        var manual = ManualProcessBox.Text?.Trim() ?? string.Empty;

        if (!string.IsNullOrWhiteSpace(manual))
        {
            if (manual.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                manual = manual[..^4];
            }

            key = manual;
        }
        else if (SteamGameCombo.SelectedItem is SteamGame game)
        {
            key = game.RuleKey;
        }
        else
        {
            SetStatus(Localizer.Get("AddRuleNeedGame"), isError: true);
            return;
        }

        if (string.IsNullOrWhiteSpace(key))
        {
            SetStatus(Localizer.Get("AddRuleUnknownGame"), isError: true);
            return;
        }

        var previous = new Dictionary<string, string>(_allRules, StringComparer.OrdinalIgnoreCase);
        _allRules[key] = profileId;
        RebuildRulesList();

        ManualProcessBox.Text = string.Empty;
        SteamGameCombo.SelectedItem = null;

        if (await SaveGameRulesAsync(previous))
        {
            SetStatus(Localizer.Format("AddRuleAdded", key, profileName), isError: false);
        }
    }

    private async void RemoveRule_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: GameRuleItem item } || _isClosed)
        {
            return;
        }

        ClearStatus();

        var previous = new Dictionary<string, string>(_allRules, StringComparer.OrdinalIgnoreCase);
        _allRules.Remove(item.Key);
        RebuildRulesList();

        await SaveGameRulesAsync(previous);
    }

    private void QueueAutoSave()
    {
        if (!_initialized || _suppressAutoSave || _isClosed)
        {
            return;
        }

        _ = AutoSaveAsync();
    }

    private async Task AutoSaveAsync()
    {
        await _saveGate.WaitAsync();

        try
        {
            if (_isClosed)
            {
                return;
            }

            if (await PersistAsync() && !_isClosed)
            {
                ClearStatus();
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to apply settings", ex);

            if (!_isClosed)
            {
                SetStatus(Localizer.Format("SaveError", ex.Message), isError: true);
            }
        }
        finally
        {
            _saveGate.Release();
        }
    }

    private async Task<bool> PersistAsync()
    {
        if (!TryBuildSettings(out var settings, out var error))
        {
            if (!_isClosed)
            {
                SetStatus(error, isError: true);
            }

            return false;
        }

        await _onSave(settings, AutostartCheck.IsChecked == true);
        _working = settings;
        return true;
    }

    private bool TryBuildSettings(out AppSettings settings, out string error)
    {
        settings = _working.Clone();
        settings.GameProfiles = new Dictionary<string, string>(_allRules, StringComparer.OrdinalIgnoreCase);
        settings.Language = _working.Language;

        var consoleReference = _working.ConsoleMode?.Trim() ?? string.Empty;
        settings.ConsoleMode = DisplayProfileStore.ResolveId(consoleReference) ?? consoleReference;
        settings.DesktopMode = DisplayProfileStore.DesktopProfileId;

        settings.GracePeriodSeconds = ToInt(GracePeriodBox.Value, _working.GracePeriodSeconds);
        settings.WinHoldSeconds = ToInt(WinHoldBox.Value, _working.WinHoldSeconds);
        settings.AutoSwitch = AutoSwitchCheck.IsChecked == true;
        settings.RequireSteam = RequireSteamCheck.IsChecked == true;
        settings.ApplyDesktopOnStart = ApplyDesktopOnStartCheck.IsChecked == true;
        settings.DisableBigPictureIntro = DisableBigPictureIntroCheck.IsChecked == true;
        settings.HideSteamOnDesktopExit = HideSteamOnDesktopExitCheck.IsChecked == true;

        settings.TVControl = TVControlCheck.IsChecked == true;
        settings.HAServer = HAServerBox.Text?.Trim() ?? string.Empty;
        settings.HAToken = HATokenBox.Text ?? string.Empty;
        settings.TVEntity = TVEntityBox.Text?.Trim() ?? string.Empty;
        settings.TVSource = TVSourceBox.Text?.Trim() ?? string.Empty;
        settings.TVHdmiUri = TVHdmiUriBox.Text?.Trim() ?? string.Empty;
        settings.TVStartupSeconds = ToInt(TVStartupBox.Value, _working.TVStartupSeconds);
        settings.TVAutoHome = TVAutoHomeCheck.IsChecked == true;
        settings.TVAutoOff = TVAutoOffCheck.IsChecked == true;

        if (settings.TVControl && string.IsNullOrWhiteSpace(settings.HAToken))
        {
            error = Localizer.Get("ValidationTokenRequired");
            return false;
        }

        if (settings.TVControl && string.IsNullOrWhiteSpace(settings.HAServer))
        {
            error = Localizer.Get("ValidationServerRequired");
            return false;
        }

        error = string.Empty;
        return true;
    }

    private async Task<bool> SaveGameRulesAsync(Dictionary<string, string> previousRules)
    {
        await _saveGate.WaitAsync();

        try
        {
            if (_isClosed)
            {
                return false;
            }

            var rules = new Dictionary<string, string>(_allRules, StringComparer.OrdinalIgnoreCase);
            await _onGameRulesChanged(rules);
            _working.GameProfiles = new Dictionary<string, string>(rules, StringComparer.OrdinalIgnoreCase);
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to save game profile rules", ex);

            _allRules.Clear();
            foreach (var pair in previousRules)
            {
                _allRules[pair.Key] = pair.Value;
            }

            RebuildRulesList();

            if (!_isClosed)
            {
                SetStatus(Localizer.Format("SaveError", ex.Message), isError: true);
            }

            return false;
        }
        finally
        {
            _saveGate.Release();
        }
    }

    private void SetStatus(string text, bool isError, TimeSpan? duration = null)
    {
        _statusTimer?.Stop();
        _statusFadeTimer?.Stop();

        var hasText = !string.IsNullOrWhiteSpace(text);

        StatusText.Text = text;
        StatusPanel.Classes.Set("success", hasText && !isError);
        StatusPanel.Classes.Set("error", hasText && isError);

        if (!hasText)
        {
            StatusPanel.IsVisible = false;
            return;
        }

        StatusPanel.Opacity = 1;
        StatusPanel.IsVisible = true;

        _statusTimer ??= new DispatcherTimer();
        _statusTimer.Interval = duration ?? TimeSpan.FromSeconds(isError ? 5 : 3);
        _statusTimer.Tick -= OnStatusTimerTick;
        _statusTimer.Tick += OnStatusTimerTick;
        _statusTimer.Start();
    }

    private void OnStatusTimerTick(object? sender, EventArgs e)
    {
        _statusTimer?.Stop();

        if (_isClosed)
        {
            return;
        }

        StatusPanel.Opacity = 0;

        _statusFadeTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _statusFadeTimer.Tick -= OnStatusFadeTimerTick;
        _statusFadeTimer.Tick += OnStatusFadeTimerTick;
        _statusFadeTimer.Start();
    }

    private void OnStatusFadeTimerTick(object? sender, EventArgs e)
    {
        _statusFadeTimer?.Stop();

        if (!_isClosed)
        {
            StatusPanel.IsVisible = false;
            StatusText.Text = string.Empty;
        }
    }

    private void ClearStatus()
    {
        _statusTimer?.Stop();
        _statusFadeTimer?.Stop();
        StatusText.Text = string.Empty;
        StatusPanel.IsVisible = false;
    }

    private static string GetComboText(ComboBox combo, string fallback)
    {
        if (combo.SelectedItem is string selected && !string.IsNullOrWhiteSpace(selected))
        {
            return selected.Trim();
        }

        if (!string.IsNullOrWhiteSpace(combo.Text))
        {
            return combo.Text!.Trim();
        }

        return fallback;
    }

    private static int ToInt(decimal? value, int fallback)
    {
        if (!value.HasValue)
        {
            return fallback;
        }

        return (int)Math.Round(value.Value, MidpointRounding.AwayFromZero);
    }
}
