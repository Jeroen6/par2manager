using CommunityToolkit.Mvvm.ComponentModel;
using Par2Manager.Core.Catalog;
using Par2Manager.Core.Updates;

namespace Par2Manager.App.ViewModels;

/// <summary>The "new version available" icon in the header: hidden until a newer release is known.</summary>
public sealed partial class UpdateViewModel : ObservableObject
{
    private readonly UpdateConfig _config = UpdateCheck.LoadConfig(Path.Combine(AppContext.BaseDirectory, UpdateCheck.ConfigName));

    [ObservableProperty] private bool _isAvailable;
    [ObservableProperty] private string _tip = "";

    /// <summary>The page with the releases (update.json).</summary>
    public Uri? ReleasesPage => _config.ReleasesPage;

    /// <summary>Called at start. Asks the network at most once per interval, in the background.</summary>
    public async Task CheckAsync()
    {
        var check = new UpdateCheck(_config, Path.Combine(AppDataFolder.Path, "update-check.json"), UpdateCheck.HttpFetchAsync);
        if (await Task.Run(() => check.NewerThanAsync(AboutViewModel.AppVersion, DateTime.UtcNow)) is not { } latest) return;
        Tip = $"Par2 Manager {latest} is available. Click to open the releases page.";
        IsAvailable = true;
    }
}
