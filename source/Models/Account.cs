using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace OSRSLauncher.Models;

/// <summary>One OSRS character on a Jagex account, as captured from RuneLite's credentials.properties.</summary>
public sealed class Account : INotifyPropertyChanged
{
    private string _profile = "";
    private DateTime? _lastLaunchedUtc;

    public string CharacterId { get; set; } = "";
    public string DisplayName { get; set; } = "";

    /// <summary>JX_SESSION_ID. Only ever written to disk inside the encrypted vault.</summary>
    public string SessionId { get; set; } = "";

    public DateTime ImportedUtc { get; set; }

    /// <summary>Optional RuneLite profile name, passed as --profile=NAME.</summary>
    public string Profile
    {
        get => _profile;
        set => Set(ref _profile, value ?? "");
    }

    public DateTime? LastLaunchedUtc
    {
        get => _lastLaunchedUtc;
        set
        {
            if (Set(ref _lastLaunchedUtc, value))
                OnPropertyChanged(nameof(LastLaunchedText));
        }
    }

    private bool _isDragging;

    /// <summary>UI only: true while this row is being dragged to a new position.</summary>
    [JsonIgnore]
    public bool IsDragging
    {
        get => _isDragging;
        set => Set(ref _isDragging, value);
    }

    [JsonIgnore]
    public string LastLaunchedText => LastLaunchedUtc is { } t
        ? $"Last launched {t.ToLocalTime():g}"
        : $"Imported {ImportedUtc.ToLocalTime():g}";

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
}
