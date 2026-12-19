using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using OSRSLauncher.Models;

namespace OSRSLauncher.Services;

public static class RuneLiteService
{
    public const string WriteCredentialsArg = "--insecure-write-credentials";

    private static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    /// <summary>RuneLite launcher settings, the same file "RuneLite (configure)" edits.</summary>
    private static string LauncherSettingsFile => Path.Combine(LocalAppData, "RuneLite", "settings.json");

    public static string? FindRuneLite()
    {
        string[] candidates =
        [
            Path.Combine(LocalAppData, "RuneLite", "RuneLite.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Jagex Launcher", "Games", "RuneLite", "RuneLite.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "RuneLite", "RuneLite.exe"),
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>Starts RuneLite logged in as the given account, the same way the Jagex Launcher does.</summary>
    public static void Launch(string runeLitePath, Account account)
    {
        if (!File.Exists(runeLitePath))
            throw new FileNotFoundException("RuneLite.exe was not found. Set its path in Settings.", runeLitePath);

        var psi = new ProcessStartInfo(runeLitePath)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(runeLitePath)!,
        };

        // Don't let anything inherited from our own environment leak into the client.
        foreach (var key in new[] { "JX_ACCESS_TOKEN", "JX_REFRESH_TOKEN", "JX_SESSION_ID", "JX_CHARACTER_ID", "JX_DISPLAY_NAME" })
            psi.Environment.Remove(key);

        psi.Environment["JX_SESSION_ID"] = account.SessionId;
        psi.Environment["JX_CHARACTER_ID"] = account.CharacterId;
        psi.Environment["JX_DISPLAY_NAME"] = account.DisplayName;

        if (!string.IsNullOrWhiteSpace(account.Profile))
            psi.ArgumentList.Add("--profile=" + account.Profile.Trim());

        using var _ = Process.Start(psi);
    }

    /// <summary>Whether --insecure-write-credentials is in RuneLite's client arguments.</summary>
    public static bool IsImportModeEnabled()
    {
        try
        {
            return ReadClientArgs(out _) is { } args &&
                   args.Any(a => a?.GetValue<string>() == WriteCredentialsArg);
        }
        catch { return false; }
    }

    /// <summary>Adds or removes --insecure-write-credentials in RuneLite's settings.json, keeping everything else.</summary>
    public static void SetImportMode(bool enabled)
    {
        var args = ReadClientArgs(out var root)
                   ?? throw new FileNotFoundException("RuneLite settings.json not found. Run RuneLite once first.", LauncherSettingsFile);

        for (int i = args.Count - 1; i >= 0; i--)
            if (args[i]?.GetValue<string>() == WriteCredentialsArg)
                args.RemoveAt(i);
        if (enabled)
            args.Add((JsonNode)JsonValue.Create(WriteCredentialsArg)); // non-generic Add keeps this trim-safe

        File.WriteAllText(LauncherSettingsFile, root!.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private static JsonArray? ReadClientArgs(out JsonObject? root)
    {
        root = null;
        if (!File.Exists(LauncherSettingsFile)) return null;
        root = JsonNode.Parse(File.ReadAllText(LauncherSettingsFile)) as JsonObject;
        if (root == null) return null;
        if (root["clientArguments"] is not JsonArray args)
            root["clientArguments"] = args = new JsonArray();
        return args;
    }
}
