using System.Collections.Concurrent;
using System.Diagnostics;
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
    private readonly Dictionary<string, string> _allRules;
    private readonly ConcurrentQueue<string> _logQueue = new();
    private readonly List<string> _logLines = new();

    private AppSettings _working;
    private List<SteamGame> _steamGames = new();
    private DispatcherTimer? _refreshTimer;
    private DispatcherTimer? _statusTimer;
    private DispatcherTimer? _logFlushTimer;
    private bool _isClosed;
    private bool _initialized;
    private bool _suppressLanguageChange = true;
    private bool _refreshingGames;
    private bool _refreshingProfiles;
    private bool _gamesLoaded;
    private bool _logSubscribed;
    private bool _refreshingProfileList;
    private bool _suppressProfileSelection;
    private List<ProfileListItem> _profileItems = new();

    public SettingsWindow(
        AppSettings settings,
        Func<AppSettings, bool, Task> onSave,
        Func<string, Task> onLanguageChanged)
    {
        _working = settings;
        _allRules = new Dictionary<string, string>(
            settings.GameProfiles ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);
        _onSave = onSave;
        _onLanguageChanged = onLanguageChanged;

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
        TVControlCheck.Click += (_, _) => UpdateTvEnabled();

        LoadSettings();
        _suppressLanguageChange = false;
        _initialized = true;
        UpdateFooterActions();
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

        RefreshProfiles();
        RefreshProfileList();
        _ = RefreshGamesAsync();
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

        PopulateProfileCombo(ConsoleProfileCombo, profiles, _working.ConsoleMode);
        PopulateProfileCombo(DesktopProfileCombo, profiles, _working.DesktopMode);
        RuleProfileCombo.ItemsSource = new List<string>(profiles);

        GracePeriodBox.Value = _working.GracePeriodSeconds;
        WinHoldBox.Value = _working.WinHoldSeconds;

        AutoSwitchCheck.IsChecked = _working.AutoSwitch;
        RequireSteamCheck.IsChecked = _working.RequireSteam;
        AutostartCheck.IsChecked = AutostartService.IsEnabled();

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

    private static void PopulateProfileCombo(ComboBox combo, IReadOnlyList<string> profiles, string value)
    {
        combo.ItemsSource = new List<string>(profiles);

        var match = profiles.FirstOrDefault(profile =>
            string.Equals(profile, value, StringComparison.OrdinalIgnoreCase));

        if (match is not null)
        {
            combo.SelectedItem = match;
        }
        else
        {
            combo.Text = value;
        }
    }

    private static void UpdateProfileCombo(ComboBox combo, IReadOnlyList<string> profiles)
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

        combo.ItemsSource = new List<string>(profiles);

        if (!string.IsNullOrWhiteSpace(currentText) &&
            profiles.Contains(currentText, StringComparer.OrdinalIgnoreCase))
        {
            combo.SelectedItem = profiles.First(profile =>
                string.Equals(profile, currentText, StringComparison.OrdinalIgnoreCase));
        }
        else if (!string.IsNullOrWhiteSpace(currentText))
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

        try
        {
            var profiles = DisplayProfileStore.ListProfileNames();

            UpdateProfileCombo(ConsoleProfileCombo, profiles);
            UpdateProfileCombo(DesktopProfileCombo, profiles);
            UpdateProfileCombo(RuleProfileCombo, profiles);

            UpdateComboProfileTooltip(ConsoleProfileCombo, _working.ConsoleMode);
            UpdateComboProfileTooltip(DesktopProfileCombo, _working.DesktopMode);
            UpdateComboProfileTooltip(RuleProfileCombo, string.Empty);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to refresh display profiles", ex);
        }
        finally
        {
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
            if (SameProfileItems(_profileItems, items))
            {
                return;
            }

            var selectedName = (ProfilesList.SelectedItem as ProfileListItem)?.Name;

            _suppressProfileSelection = true;
            ProfilesList.ItemsSource = items;
            _profileItems = items.ToList();

            if (!string.IsNullOrWhiteSpace(selectedName))
            {
                ProfilesList.SelectedItem = items.FirstOrDefault(item =>
                    string.Equals(item.Name, selectedName, StringComparison.OrdinalIgnoreCase));
            }

            _suppressProfileSelection = false;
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
            if (!string.Equals(left[i].Name, right[i].Name, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(left[i].Summary, right[i].Summary, StringComparison.Ordinal))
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
            ProfileNameBox.Text = item.Name;
        }
    }

    private void CreateProfile_Click(object? sender, RoutedEventArgs e)
    {
        if (DisplayProfileStore.TryCreateFromCurrent(ProfileNameBox.Text, out var errorKey))
        {
            SetStatus(Localizer.Get("ProfileCreated"), isError: false);
            ProfileNameBox.Text = string.Empty;
            RefreshProfileList();
            RefreshProfiles();
            return;
        }

        SetStatus(Localizer.Get(errorKey ?? "ProfileSaveFailed"), isError: true);
    }

    private void RenameProfile_Click(object? sender, RoutedEventArgs e)
    {
        if (ProfilesList.SelectedItem is not ProfileListItem selected)
        {
            SetStatus(Localizer.Get("SelectProfile"), isError: true);
            return;
        }

        if (IsProfileInUse(selected.Name))
        {
            SetStatus(Localizer.Get("ProfileInUse"), isError: true);
            return;
        }

        if (DisplayProfileStore.TryRename(selected.Name, ProfileNameBox.Text, out var errorKey))
        {
            SetStatus(Localizer.Get("ProfileRenamed"), isError: false);
            ProfileNameBox.Text = string.Empty;
            RefreshProfileList();
            RefreshProfiles();
            return;
        }

        SetStatus(Localizer.Get(errorKey ?? "ProfileRenameFailed"), isError: true);
    }

    private void DeleteProfile_Click(object? sender, RoutedEventArgs e)
    {
        if (ProfilesList.SelectedItem is not ProfileListItem selected)
        {
            SetStatus(Localizer.Get("SelectProfile"), isError: true);
            return;
        }

        if (IsProfileInUse(selected.Name))
        {
            SetStatus(Localizer.Get("ProfileInUse"), isError: true);
            return;
        }

        if (DisplayProfileStore.TryDelete(selected.Name, out var errorKey))
        {
            SetStatus(Localizer.Get("ProfileDeleted"), isError: false);
            ProfileNameBox.Text = string.Empty;
            RefreshProfileList();
            RefreshProfiles();
            return;
        }

        SetStatus(Localizer.Get(errorKey ?? "ProfileDeleteFailed"), isError: true);
    }

    private async void ApplyProfile_Click(object? sender, RoutedEventArgs e)
    {
        if (ProfilesList.SelectedItem is not ProfileListItem selected)
        {
            SetStatus(Localizer.Get("SelectProfile"), isError: true);
            return;
        }

        var (success, errorKey) = await Task.Run(() =>
        {
            var ok = DisplayProfileStore.TryApply(selected.Name, out var error);
            return (ok, error);
        });

        SetStatus(
            success ? Localizer.Get("ProfileApplied") : Localizer.Get(errorKey ?? "ProfileApplyFailed"),
            isError: !success);
    }

    private bool IsProfileInUse(string name)
    {
        if (string.Equals(
                GetComboText(ConsoleProfileCombo, _working.ConsoleMode),
                name,
                StringComparison.OrdinalIgnoreCase) ||
            string.Equals(
                GetComboText(DesktopProfileCombo, _working.DesktopMode),
                name,
                StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return _allRules.Values.Any(profile =>
            string.Equals(profile, name, StringComparison.OrdinalIgnoreCase));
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
            .Select(pair => new GameRuleItem(pair.Key, ResolveGameDisplay(pair.Key), pair.Value))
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
        UpdateFooterActions();

        if (Tabs.SelectedItem == ProfilesTab)
        {
            RefreshProfileList();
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

    private void RefreshDynamicTexts()
    {
        ClearStatus();
        AddStatusText.Text = string.Empty;

        DisplayProfileStore.InvalidateSummaryCache();
        RefreshProfiles();
        RefreshProfileList();

        UpdateFooterActions();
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

    private void UpdateFooterActions()
    {
        if (ResetButton is null || SaveButton is null)
        {
            return;
        }

        var hideActions = Tabs.SelectedItem == ProfilesTab || Tabs.SelectedItem == LogTab;

        ResetButton.IsVisible = !hideActions;
        SaveButton.IsVisible = !hideActions;

        ResetButton.Content = Tabs.SelectedItem == GamesTab
            ? Localizer.Get("ClearList")
            : Localizer.Get("ResetTab");
    }

    private void AddRule_Click(object? sender, RoutedEventArgs e)
    {
        AddStatusText.Text = string.Empty;

        var profile = GetComboText(RuleProfileCombo, string.Empty);
        if (string.IsNullOrWhiteSpace(profile))
        {
            AddStatusText.Text = Localizer.Get("AddRuleNeedProfile");
            return;
        }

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
            AddStatusText.Text = Localizer.Get("AddRuleNeedGame");
            return;
        }

        if (string.IsNullOrWhiteSpace(key))
        {
            AddStatusText.Text = Localizer.Get("AddRuleUnknownGame");
            return;
        }

        _allRules[key] = profile;
        RebuildRulesList();

        ManualProcessBox.Text = string.Empty;
        SteamGameCombo.SelectedItem = null;
        AddStatusText.Text = Localizer.Format("AddRuleAdded", key, profile);
    }

    private void RemoveRule_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: GameRuleItem item })
        {
            _allRules.Remove(item.Key);
            RebuildRulesList();
        }
    }

    private async void Reset_Click(object? sender, RoutedEventArgs e)
    {
        if (Tabs.SelectedItem == GamesTab)
        {
            _allRules.Clear();
            RebuildRulesList();
            ManualProcessBox.Text = string.Empty;
            SteamGameCombo.SelectedItem = null;
            RuleProfileCombo.SelectedIndex = -1;
            RuleProfileCombo.Text = string.Empty;
            AddStatusText.Text = string.Empty;
            SetStatus(Localizer.Get("Cleared"), isError: false);
            return;
        }

        if (Tabs.SelectedItem == TvTab)
        {
            var defaults = new AppSettings();
            TVControlCheck.IsChecked = false;
            HAServerBox.Text = defaults.HAServer;
            HATokenBox.Text = string.Empty;
            TVEntityBox.Text = defaults.TVEntity;
            TVSourceBox.Text = string.Empty;
            TVHdmiUriBox.Text = string.Empty;
            TVStartupBox.Value = defaults.TVStartupSeconds;
            TVAutoHomeCheck.IsChecked = false;
            TVAutoOffCheck.IsChecked = false;
            UpdateTvEnabled();
            SetStatus(Localizer.Get("ResetDone"), isError: false);
            return;
        }

        var generalDefaults = new AppSettings();
        var profiles = DisplayProfileStore.ListProfileNames();

        PopulateProfileCombo(ConsoleProfileCombo, profiles, generalDefaults.ConsoleMode);
        PopulateProfileCombo(DesktopProfileCombo, profiles, generalDefaults.DesktopMode);
        RuleProfileCombo.ItemsSource = new List<string>(profiles);

        GracePeriodBox.Value = generalDefaults.GracePeriodSeconds;
        WinHoldBox.Value = generalDefaults.WinHoldSeconds;
        AutoSwitchCheck.IsChecked = false;
        RequireSteamCheck.IsChecked = false;
        AutostartCheck.IsChecked = false;

        _suppressLanguageChange = true;
        LanguageCombo.SelectedIndex = 0;
        _suppressLanguageChange = false;

        await ApplyLanguageAsync("system");
        SetStatus(Localizer.Get("ResetDone"), isError: false);
    }

    private async void Save_Click(object? sender, RoutedEventArgs e)
    {
        ClearStatus();

        var settings = _working.Clone();
        settings.GameProfiles = new Dictionary<string, string>(_allRules, StringComparer.OrdinalIgnoreCase);
        settings.Language = _working.Language;
        settings.ConsoleMode = GetComboText(ConsoleProfileCombo, _working.ConsoleMode);
        settings.DesktopMode = GetComboText(DesktopProfileCombo, _working.DesktopMode);

        if (string.IsNullOrWhiteSpace(settings.ConsoleMode) ||
            string.IsNullOrWhiteSpace(settings.DesktopMode))
        {
            SetStatus(Localizer.Get("ValidationProfilesRequired"), isError: true);
            return;
        }

        if (!DisplayProfileStore.Exists(settings.ConsoleMode))
        {
            SetStatus(Localizer.Format("ProfileNotFound", settings.ConsoleMode), isError: true);
            return;
        }

        if (!DisplayProfileStore.Exists(settings.DesktopMode))
        {
            SetStatus(Localizer.Format("ProfileNotFound", settings.DesktopMode), isError: true);
            return;
        }

        settings.GracePeriodSeconds = ToInt(GracePeriodBox.Value, _working.GracePeriodSeconds);
        settings.WinHoldSeconds = ToInt(WinHoldBox.Value, _working.WinHoldSeconds);
        settings.AutoSwitch = AutoSwitchCheck.IsChecked == true;
        settings.RequireSteam = RequireSteamCheck.IsChecked == true;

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
            SetStatus(Localizer.Get("ValidationTokenRequired"), isError: true);
            return;
        }

        if (settings.TVControl && string.IsNullOrWhiteSpace(settings.HAServer))
        {
            SetStatus(Localizer.Get("ValidationServerRequired"), isError: true);
            return;
        }

        SetBusy(true);

        try
        {
            await _onSave(settings, AutostartCheck.IsChecked == true);

            _working = settings;
            SetStatus(Localizer.Get("Saved"), isError: false);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to apply settings", ex);
            SetStatus(Localizer.Format("SaveError", ex.Message), isError: true);
        }
        finally
        {
            if (!_isClosed)
            {
                SetBusy(false);
            }
        }
    }

    private void SetStatus(string text, bool isError)
    {
        _statusTimer?.Stop();

        StatusText.Text = text;
        StatusText.Foreground = isError ? Brushes.Firebrick : Brushes.ForestGreen;

        if (isError || string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        _statusTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _statusTimer.Tick -= OnStatusTimerTick;
        _statusTimer.Tick += OnStatusTimerTick;
        _statusTimer.Start();
    }

    private void OnStatusTimerTick(object? sender, EventArgs e)
    {
        _statusTimer?.Stop();

        if (!_isClosed)
        {
            StatusText.Text = string.Empty;
        }
    }

    private void ClearStatus()
    {
        _statusTimer?.Stop();
        StatusText.Text = string.Empty;
    }

    private void SetBusy(bool busy)
    {
        SaveButton.IsEnabled = !busy;
        Tabs.IsEnabled = !busy;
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
