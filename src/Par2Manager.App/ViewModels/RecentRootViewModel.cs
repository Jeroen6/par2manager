using CommunityToolkit.Mvvm.ComponentModel;
using Par2Manager.Core;
using Par2Manager.Core.Catalog;

namespace Par2Manager.App.ViewModels;

/// <summary>One row of the start page: a root that was opened before.</summary>
public sealed partial class RecentRootViewModel(RecentRoot root, string name) : ObservableObject
{
    /// <summary>False when the folder was not found (USB disk unplugged, share offline). The row stays clickable:
    /// opening it looks again.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Note), nameof(NameOpacity))] private bool _isAvailable = true;

    public string Path { get; } = root.Path;
    public string Name { get; } = name;
    public string Note => !IsAvailable ? "not available"
        : root.OpenedUtc is { } t ? RelativeTime.Format(t, DateTime.UtcNow) : "";
    public double NameOpacity => IsAvailable ? 1 : 0.55;

    /// <summary>Looks for the folder off the UI thread: an offline share can take many seconds to answer.</summary>
    public async Task<bool> CheckAsync() => IsAvailable = await Task.Run(() => Directory.Exists(Path));
}
