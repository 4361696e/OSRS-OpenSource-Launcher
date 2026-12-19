using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using OSRSLauncher.Models;

namespace OSRSLauncher.Services;

public sealed class AppSettings
{
    public string RuneLitePath { get; set; } = "";

    /// <summary>Lock the vault after this many idle minutes. 0 = never.</summary>
    public int AutoLockMinutes { get; set; } = 15;
}

/// <summary>Everything stored inside the encrypted vault.</summary>
public sealed class AppData
{
    public AppSettings Settings { get; set; } = new();
    public List<Account> Accounts { get; set; } = new();
}

[JsonSourceGenerationOptions(WriteIndented = false)]
[JsonSerializable(typeof(AppData))]
internal partial class AppDataJsonContext : JsonSerializerContext;

public static class AppStore
{
    /// <summary>%APPDATA%\OSRSLauncher, or OSRSLAUNCHER_DATA_DIR if set (handy for testing without touching real data).</summary>
    public static string DataDirectory { get; } =
        Environment.GetEnvironmentVariable("OSRSLAUNCHER_DATA_DIR") is { Length: > 0 } overrideDir
            ? overrideDir
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OSRSLauncher");

    /// <summary>The pre-vault data file (session IDs DPAPI-protected per account).</summary>
    public static string LegacyDataFile => Path.Combine(DataDirectory, "data.json");

    public static bool HasLegacyData => File.Exists(LegacyDataFile);

    /// <summary>
    /// Reads the old data.json so it can be moved into a new vault. Accounts whose session can't be
    /// decrypted are skipped and counted in <paramref name="skipped"/>.
    /// </summary>
    public static AppData LoadLegacy(out int skipped)
    {
        skipped = 0;
        var data = new AppData();
        if (JsonNode.Parse(File.ReadAllText(LegacyDataFile)) is not JsonObject root) return data;

        if (root["Settings"] is JsonObject s)
        {
            data.Settings.RuneLitePath = (string?)s["RuneLitePath"] ?? "";
        }

        if (root["Accounts"] is JsonArray accounts)
        {
            foreach (var node in accounts)
            {
                if (node is not JsonObject a) continue;
                try
                {
                    data.Accounts.Add(new Account
                    {
                        CharacterId = (string?)a["CharacterId"] ?? "",
                        DisplayName = (string?)a["DisplayName"] ?? "",
                        SessionId = Dpapi.Unprotect((string?)a["ProtectedSessionId"] ?? ""),
                        Profile = (string?)a["Profile"] ?? "",
                        ImportedUtc = (DateTime?)a["ImportedUtc"] ?? DateTime.UtcNow,
                        LastLaunchedUtc = (DateTime?)a["LastLaunchedUtc"],
                    });
                }
                catch { skipped++; }
            }
        }
        return data;
    }

    public static void DeleteLegacy()
    {
        File.Delete(LegacyDataFile);
        var corrupt = LegacyDataFile + ".corrupt";
        if (File.Exists(corrupt)) File.Delete(corrupt);
    }
}
