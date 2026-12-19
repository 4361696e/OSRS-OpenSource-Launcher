using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using OSRSLauncher.Models;
using OSRSLauncher.Services;

namespace OSRSLauncher;

public partial class MainWindow : Window
{
    private static readonly (string Label, int Minutes)[] AutoLockOptions =
        [("Never", 0), ("5 minutes", 5), ("15 minutes", 15), ("30 minutes", 30), ("1 hour", 60)];

    private readonly ObservableCollection<Account> _accounts = new();
    private readonly CredentialsImporter _importer = new();
    private readonly DispatcherTimer _idleTimer = new() { Interval = TimeSpan.FromSeconds(15) };

    private Vault? _vault;
    private AppSettings Settings => _vault!.Data.Settings;
    private bool _loading;
    private bool _importing;
    private DateTime _lastActivityUtc = DateTime.UtcNow;
    private Account? _dragAccount;

    public MainWindow()
    {
        InitializeComponent();

        AccountsList.ItemsSource = _accounts;
        _accounts.CollectionChanged += (_, _) => RefreshListState();
        AutoLockCombo.ItemsSource = AutoLockOptions.Select(o => o.Label).ToList();

        LockScreen.Unlocked += OnUnlocked;

        // Drag-to-reorder: the pointer is captured by the list itself, so it survives rows being moved.
        AccountsList.PointerMoved += OnDragMoved;
        AccountsList.PointerReleased += (_, e) => EndDrag(e.Pointer);
        AccountsList.PointerCaptureLost += (_, _) => EndDrag(null);

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && SettingsOverlay.IsVisible) { CloseSettings(); e.Handled = true; }
        };

        // The watcher runs all the time, but files are only imported while unlocked.
        // A file written while locked is picked up right after unlocking.
        _importer.CredentialsFileChanged += () => Dispatcher.UIThread.Post(() => _ = ImportAsync());
        _importer.StartWatching();

        // Idle tracking for auto-lock.
        AddHandler(PointerMovedEvent, (_, _) => _lastActivityUtc = DateTime.UtcNow, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, (_, _) => _lastActivityUtc = DateTime.UtcNow, RoutingStrategies.Tunnel, handledEventsToo: true);
        _idleTimer.Tick += (_, _) => CheckIdle();

        Opened += (_, _) => LockScreen.Show();
        Closed += (_, _) =>
        {
            Lock(null);
            _importer.Dispose();
        };
    }

    // ---- Lock / unlock --------------------------------------------------------------------

    private async void OnUnlocked(Vault vault, string? message)
    {
        _vault = vault;
        _loading = true;

        if (string.IsNullOrWhiteSpace(Settings.RuneLitePath))
            Settings.RuneLitePath = RuneLiteService.FindRuneLite() ?? "";

        foreach (var account in vault.Data.Accounts)
            _accounts.Add(account);

        RuneLitePathBox.Text = Settings.RuneLitePath;
        ImportModeCheck.IsChecked = RuneLiteService.IsImportModeEnabled();
        RefreshImportGuide();
        var lockIndex = Array.FindIndex(AutoLockOptions, o => o.Minutes == Settings.AutoLockMinutes);
        AutoLockCombo.SelectedIndex = lockIndex >= 0 ? lockIndex : 2;
        _loading = false;

        LockScreen.IsVisible = false;
        MainView.IsVisible = true;
        RefreshListState();
        StatusText.Text = "";
        if (message != null) SetStatus(message);

        _lastActivityUtc = DateTime.UtcNow;
        _idleTimer.Start();

        await ImportAsync();
    }

    /// <summary>Saves, wipes the vault key and all decrypted data, and shows the lock screen.</summary>
    private void Lock(string? reason)
    {
        _idleTimer.Stop();
        if (_vault != null)
        {
            Save();
            _vault.Lock();
            _vault = null;
        }

        _dragAccount = null;
        _accounts.Clear();
        SearchBox.Text = "";
        SettingsOverlay.IsVisible = false;
        RuneLitePathBox.Text = "";
        CurrentPwBox.Text = NewPwBox.Text = ConfirmPwBox.Text = "";
        ChangePasswordPanel.IsVisible = false;
        StatusText.Text = "";

        MainView.IsVisible = false;
        LockScreen.IsVisible = true;
        LockScreen.Show(reason);
    }

    private void OnLockClick(object? sender, RoutedEventArgs e) => Lock(null);

    private void CheckIdle()
    {
        if (_vault == null || Settings.AutoLockMinutes <= 0) return;
        if (DateTime.UtcNow - _lastActivityUtc >= TimeSpan.FromMinutes(Settings.AutoLockMinutes))
            Lock($"Locked after {Settings.AutoLockMinutes} minutes of inactivity.");
    }

    // ---- Import ---------------------------------------------------------------------------

    /// <summary>
    /// Imports ~/.runelite/credentials.properties if it exists. Runs automatically: when the file appears,
    /// after unlocking, and before each launch.
    /// </summary>
    private async Task ImportAsync()
    {
        if (_importing || _vault == null) return;
        _importing = true;
        try
        {
            var creds = await CredentialsImporter.ReadAsync();
            if (_vault == null) return; // locked while reading
            if (creds == null) return;

            var existing = _accounts.FirstOrDefault(a => a.CharacterId == creds.CharacterId);
            var account = existing ?? new Account { CharacterId = creds.CharacterId };
            account.DisplayName = creds.DisplayName;
            account.SessionId = creds.SessionId;
            account.ImportedUtc = DateTime.UtcNow;

            if (existing == null)
                _accounts.Add(account);

            Save();
            CredentialsImporter.DeleteFile();

            SetStatus(existing == null
                ? $"Imported {creds.DisplayName}."
                : $"Updated session for {creds.DisplayName}.");
        }
        catch (Exception ex)
        {
            SetStatus("Import failed: " + ex.Message);
        }
        finally
        {
            _importing = false;
        }
    }

    // ---- Launch ---------------------------------------------------------------------------

    private async Task<bool> LaunchAsync(Account account)
    {
        // If a credentials file is sitting in ~/.runelite, take it first so it can't override this launch.
        await ImportAsync();
        if (_vault == null) return false;
        try
        {
            RuneLiteService.Launch(Settings.RuneLitePath, account);
            account.LastLaunchedUtc = DateTime.UtcNow;
            Save();
            SetStatus($"Launched {account.DisplayName}.");
            return true;
        }
        catch (Exception ex)
        {
            SetStatus($"Could not launch {account.DisplayName}: {ex.Message}");
            return false;
        }
    }

    private async void OnLaunchClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: Account account })
            await LaunchAsync(account);
    }

    private async void OnLaunchAllClick(object? sender, RoutedEventArgs e)
    {
        LaunchAllButton.IsEnabled = false;
        try
        {
            var list = _accounts.ToList();
            for (int i = 0; i < list.Count; i++)
            {
                if (!await LaunchAsync(list[i])) break;
                // Stagger so the clients don't all hit the launcher/updater at the same moment.
                if (i < list.Count - 1) await Task.Delay(TimeSpan.FromSeconds(3));
            }
        }
        finally
        {
            LaunchAllButton.IsEnabled = _accounts.Count > 0;
        }
    }

    // ---- Account rows ---------------------------------------------------------------------

    private void OnRowEdited(object? sender, RoutedEventArgs e) => Save();

    // ---- Drag to reorder ------------------------------------------------------------------

    private void OnGripPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { Tag: Account account } || IsSearching) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        _dragAccount = account;
        account.IsDragging = true;
        e.Pointer.Capture(AccountsList);
        e.Handled = true;
    }

    private void OnDragMoved(object? sender, PointerEventArgs e)
    {
        if (_dragAccount == null) return;

        // New index = how many of the *other* rows have their middle above the pointer.
        double y = e.GetPosition(AccountsList).Y;
        int target = 0;
        for (int i = 0; i < _accounts.Count; i++)
        {
            if (_accounts[i] == _dragAccount) continue;
            if (AccountsList.ContainerFromIndex(i) is not Control row) continue;
            var top = row.TranslatePoint(new Point(0, 0), AccountsList)?.Y ?? 0;
            if (top + row.Bounds.Height / 2 < y) target++;
        }

        int from = _accounts.IndexOf(_dragAccount);
        if (from >= 0 && target != from)
            _accounts.Move(from, target);

        // Scroll when dragging near the top or bottom edge of the list.
        double viewY = e.GetPosition(AccountsScroll).Y;
        const double edge = 40, step = 12;
        if (viewY < edge)
            AccountsScroll.Offset = AccountsScroll.Offset.WithY(Math.Max(0, AccountsScroll.Offset.Y - step));
        else if (viewY > AccountsScroll.Bounds.Height - edge)
            AccountsScroll.Offset = AccountsScroll.Offset.WithY(AccountsScroll.Offset.Y + step);
    }

    private void EndDrag(IPointer? pointer)
    {
        if (_dragAccount == null) return;
        _dragAccount.IsDragging = false;
        _dragAccount = null;
        pointer?.Capture(null);
        Save(); // the order is saved, and Launch all follows it
    }

    // ---- Search ---------------------------------------------------------------------------

    private bool IsSearching => !string.IsNullOrWhiteSpace(SearchBox.Text);

    private void OnSearchChanged(object? sender, TextChangedEventArgs e) => ApplyFilter();

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && IsSearching) { SearchBox.Text = ""; e.Handled = true; }
    }

    /// <summary>Shows all accounts, or only those whose name or profile contains the search text.</summary>
    private void ApplyFilter()
    {
        if (!IsSearching)
        {
            if (!ReferenceEquals(AccountsList.ItemsSource, _accounts))
                AccountsList.ItemsSource = _accounts;
            AccountsList.Classes.Set("searching", false);
            NoMatchesText.IsVisible = false;
            return;
        }

        var query = SearchBox.Text!.Trim();
        var matches = _accounts.Where(a =>
            a.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            a.Profile.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

        AccountsList.ItemsSource = matches;
        AccountsList.Classes.Set("searching", true); // hides drag handles while filtered
        NoMatchesText.Text = $"No accounts match \"{query}\".";
        NoMatchesText.IsVisible = matches.Count == 0 && _accounts.Count > 0;
    }

    // ---- Settings pop-up ------------------------------------------------------------------

    private void OnOpenSettingsClick(object? sender, RoutedEventArgs e)
    {
        SettingsOverlay.IsVisible = true;
        ChangePasswordError.IsVisible = false;
    }

    private void OnCloseSettingsClick(object? sender, RoutedEventArgs e) => CloseSettings();

    /// <summary>Clicking the dimmed backdrop (not the panel itself) closes settings.</summary>
    private void OnOverlayPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ReferenceEquals(e.Source, SettingsOverlay)) CloseSettings();
    }

    private void CloseSettings()
    {
        // Commit a path that was typed but not yet saved (LostFocus may not fire when the panel hides).
        OnRuneLitePathChanged(null, new RoutedEventArgs());
        SettingsOverlay.IsVisible = false;
        CurrentPwBox.Text = NewPwBox.Text = ConfirmPwBox.Text = "";
        ChangePasswordPanel.IsVisible = false;
    }

    private void OnRemoveClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: Account account } button) return;

        // Two-click confirm, since there's no built-in message box.
        if (!Equals(button.Content, "Confirm?"))
        {
            button.Content = "Confirm?";
            DispatcherTimer.RunOnce(() => button.Content = "Remove", TimeSpan.FromSeconds(3));
            return;
        }

        _accounts.Remove(account);
        Save();
        SetStatus($"Removed {account.DisplayName}.");
    }

    // ---- Settings -------------------------------------------------------------------------

    private void OnRuneLitePathChanged(object? sender, RoutedEventArgs e)
    {
        if (_vault == null) return;
        Settings.RuneLitePath = RuneLitePathBox.Text?.Trim() ?? "";
        Save();
    }

    private async void OnBrowseClick(object? sender, RoutedEventArgs e)
    {
        var storage = GetTopLevel(this)?.StorageProvider;
        if (storage == null) return;

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select RuneLite.exe",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("RuneLite") { Patterns = ["RuneLite.exe", "*.exe"] }],
        });

        if (_vault != null && files.Count > 0 && files[0].TryGetLocalPath() is { } path)
        {
            RuneLitePathBox.Text = path;
            Settings.RuneLitePath = path;
            Save();
        }
    }

    private void OnImportModeChanged(object? sender, RoutedEventArgs e)
    {
        if (_loading || _vault == null) return;
        var enabled = ImportModeCheck.IsChecked == true;
        try
        {
            RuneLiteService.SetImportMode(enabled);
            RefreshImportGuide();
            SetStatus(enabled
                ? "Import Mode on. Press Play in the Jagex Launcher to add an account. Turn it off when you're done."
                : "Import Mode off.");
        }
        catch (Exception ex)
        {
            SetStatus("Could not change RuneLite settings: " + ex.Message);
            _loading = true;
            ImportModeCheck.IsChecked = !enabled;
            _loading = false;
        }
    }

    /// <summary>The header eye and the button on the no-accounts page both just flip the Settings checkbox.</summary>
    private void OnImportModeGuideClick(object? sender, RoutedEventArgs e) =>
        ImportModeCheck.IsChecked = ImportModeCheck.IsChecked != true;

    private void RefreshImportGuide()
    {
        bool on = ImportModeCheck.IsChecked == true;
        ImportModeGuideButton.Content = on ? "Import Mode is on ✓" : "Turn on Import Mode";
        WaitingText.IsVisible = on;

        // Header eye toggle: dimmed when off, lit up when on, with a tooltip for each state.
        ImportModeToggle.Classes.Set("on", on);
        ToolTip.SetTip(ImportModeToggle, MakeTip(
            on ? "Import Mode Enabled" : "Import Mode Disabled",
            on
                ? "Open RuneLite through the Jagex Launcher and we will detect the account and import it. Make sure you disable Import Mode when you are done importing. Click to turn it off."
                : "Click to turn on Import Mode. It must be on for the launcher to detect an account when you open RuneLite through the Jagex Launcher."));
    }

    private static Control MakeTip(string title, string body)
    {
        var panel = new StackPanel { MaxWidth = 300, Spacing = 4 };
        panel.Children.Add(new TextBlock { Text = title, FontWeight = Avalonia.Media.FontWeight.Bold });
        panel.Children.Add(new TextBlock { Text = body, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        return panel;
    }

    private void OnAutoLockChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading || _vault == null || AutoLockCombo.SelectedIndex < 0) return;
        Settings.AutoLockMinutes = AutoLockOptions[AutoLockCombo.SelectedIndex].Minutes;
        Save();
    }

    private void OnChangePasswordToggle(object? sender, RoutedEventArgs e)
    {
        ChangePasswordPanel.IsVisible = !ChangePasswordPanel.IsVisible;
        ChangePasswordError.IsVisible = false;
        if (ChangePasswordPanel.IsVisible) CurrentPwBox.Focus();
    }

    private async void OnChangePasswordSave(object? sender, RoutedEventArgs e)
    {
        var vault = _vault;
        if (vault == null) return;

        string current = CurrentPwBox.Text ?? "", next = NewPwBox.Text ?? "";
        void Fail(string msg) { ChangePasswordError.Text = msg; ChangePasswordError.IsVisible = true; }

        if (next.Length < 8) { Fail("Use at least 8 characters."); return; }
        if (next != ConfirmPwBox.Text) { Fail("New passwords don't match."); return; }

        ChangePasswordSave.IsEnabled = false;
        try
        {
            Save(); // make sure the current contents are on disk first
            if (!await Task.Run(() => vault.VerifyPassword(current))) { Fail("Current password is wrong."); return; }
            await Task.Run(() => vault.ChangePassword(next));

            CurrentPwBox.Text = NewPwBox.Text = ConfirmPwBox.Text = "";
            ChangePasswordPanel.IsVisible = false;
            ChangePasswordError.IsVisible = false;
            SetStatus("Master password changed.");
        }
        catch (Exception ex)
        {
            Fail("Could not change password: " + ex.Message);
        }
        finally
        {
            ChangePasswordSave.IsEnabled = true;
        }
    }

    // ---- Helpers --------------------------------------------------------------------------

    private void RefreshListState()
    {
        bool empty = _accounts.Count == 0;
        EmptyState.IsVisible = empty;
        AccountsScroll.IsVisible = !empty;
        SearchBox.IsVisible = !empty;
        LaunchAllButton.IsVisible = !empty;
        LaunchAllButton.IsEnabled = !empty;
        SubtitleText.Text = _accounts.Count switch
        {
            0 => "No accounts imported yet",
            1 => "1 account",
            var n => $"{n} accounts",
        };
        ApplyFilter(); // keep search results current when accounts are added or removed
    }

    private void Save()
    {
        if (_vault == null || _vault.IsLocked) return;
        _vault.Data.Accounts = _accounts.ToList();
        try { _vault.Save(); }
        catch (Exception ex) { SetStatus("Could not save: " + ex.Message); }
    }

    private void SetStatus(string message) => StatusText.Text = $"{DateTime.Now:t}  {message}";
}
