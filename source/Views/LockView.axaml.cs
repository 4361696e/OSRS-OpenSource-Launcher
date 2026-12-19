using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using OSRSLauncher.Services;

namespace OSRSLauncher.Views;

/// <summary>
/// First run: create the launcher password (setup panel).
/// After that, and straight after creating it: log in (login panel).
/// </summary>
public partial class LockView : UserControl
{
    private const int MinPasswordLength = 8;
    private const string ResetLabel = "Forgot password? Reset vault";
    private const string ResetConfirmLabel = "Click again to delete all saved accounts";

    private int _failedAttempts;

    /// <summary>A message to show in the main window after the next login (e.g. migration results).</summary>
    private string? _pendingStatus;

    /// <summary>Raised with the open vault, and a status message to show, once login succeeds.</summary>
    public event Action<Vault, string?>? Unlocked;

    public LockView()
    {
        InitializeComponent();
    }

    /// <summary>Shows setup if no vault exists yet, otherwise the login screen.</summary>
    public void Show(string? message = null)
    {
        NewPasswordBox.Text = ConfirmBox.Text = PasswordBox.Text = "";
        ResetButton.Content = ResetLabel;
        SetError(SetupErrorText, null);
        SetError(LoginErrorText, null);

        bool setup = !Vault.Exists;
        SetupPanel.IsVisible = setup;
        LoginPanel.IsVisible = !setup;

        if (setup)
        {
            SetError(SetupErrorText, message);
            Dispatcher.UIThread.Post(() => NewPasswordBox.Focus(), DispatcherPriority.Input);
        }
        else
        {
            LoginSubtitle.Text = "Enter your launcher password to open the vault.";
            SetError(LoginErrorText, message);
            Dispatcher.UIThread.Post(() => PasswordBox.Focus(), DispatcherPriority.Input);
        }
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (sender == NewPasswordBox) ConfirmBox.Focus();
        else if (sender == ConfirmBox) OnCreateClick(sender, e);
        else OnUnlockClick(sender, e);
    }

    // ---- Setup ----------------------------------------------------------------------------

    private async void OnCreateClick(object? sender, RoutedEventArgs e)
    {
        if (!CreateButton.IsEnabled) return;
        var password = NewPasswordBox.Text ?? "";

        if (password.Length < MinPasswordLength) { SetError(SetupErrorText, $"Use at least {MinPasswordLength} characters."); return; }
        if (password != ConfirmBox.Text) { SetError(SetupErrorText, "Passwords don't match."); return; }

        SetBusy(true);
        SetError(SetupErrorText, null);
        try
        {
            _pendingStatus = await Task.Run(() => CreateVault(password));

            // Go to the login screen rather than straight in: proves the password was saved correctly.
            Show();
            LoginSubtitle.Text = "Vault created. Log in with your new launcher password to continue.";
        }
        catch (Exception ex)
        {
            SetError(SetupErrorText, "Could not create the vault: " + ex.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private static string CreateVault(string password)
    {
        if (!AppStore.HasLegacyData)
        {
            Vault.Create(password, new AppData()).Lock();
            return "Vault created.";
        }

        var data = AppStore.LoadLegacy(out int skipped);
        Vault.Create(password, data).Lock();
        AppStore.DeleteLegacy();
        var message = $"Vault created. Moved {data.Accounts.Count} account(s) into it.";
        if (skipped > 0) message += $" {skipped} couldn't be decrypted and need importing again.";
        return message;
    }

    // ---- Login ----------------------------------------------------------------------------

    private async void OnUnlockClick(object? sender, RoutedEventArgs e)
    {
        if (!UnlockButton.IsEnabled) return;
        var password = PasswordBox.Text ?? "";
        if (password.Length == 0) return;

        SetBusy(true);
        SetError(LoginErrorText, null);
        try
        {
            // Key derivation is deliberately slow; keep it off the UI thread.
            var vault = await Task.Run(() => Vault.Unlock(password));
            _failedAttempts = 0;
            PasswordBox.Text = "";
            var status = _pendingStatus;
            _pendingStatus = null;
            Unlocked?.Invoke(vault, status);
        }
        catch (WrongPasswordException)
        {
            _failedAttempts++;
            // Slows down someone guessing at the keyboard. (Offline guessing is limited by the key derivation.)
            await Task.Delay(TimeSpan.FromSeconds(Math.Min(_failedAttempts, 5)));
            SetError(LoginErrorText, "Wrong password.");
            PasswordBox.Text = "";
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            SetError(LoginErrorText, ex.Message);
        }
        finally
        {
            SetBusy(false);
            PasswordBox.Focus();
        }
    }

    private void OnResetClick(object? sender, RoutedEventArgs e)
    {
        if (!Equals(ResetButton.Content, ResetConfirmLabel))
        {
            ResetButton.Content = ResetConfirmLabel;
            DispatcherTimer.RunOnce(() => ResetButton.Content = ResetLabel, TimeSpan.FromSeconds(4));
            return;
        }

        try
        {
            Vault.Delete();
            _pendingStatus = null;
            Show("Vault deleted. Create a new launcher password, then import your accounts again.");
        }
        catch (Exception ex)
        {
            SetError(LoginErrorText, "Could not delete vault: " + ex.Message);
        }
    }

    // ---- Helpers --------------------------------------------------------------------------

    private void SetBusy(bool busy)
    {
        CreateButton.IsEnabled = UnlockButton.IsEnabled = ResetButton.IsEnabled = !busy;
        NewPasswordBox.IsEnabled = ConfirmBox.IsEnabled = PasswordBox.IsEnabled = !busy;
        CreateButton.Content = busy ? "Creating…" : "Create vault";
        UnlockButton.Content = busy ? "Opening vault…" : "Log in";
    }

    private static void SetError(TextBlock target, string? message)
    {
        target.Text = message;
        target.IsVisible = !string.IsNullOrEmpty(message);
    }
}
