using System.Reflection;

namespace Par2Manager.App.ViewModels;

/// <summary>The About window: version, licence, project link and the third-party notices shipped next to the app.</summary>
public sealed class AboutViewModel
{
    public const string ProjectUrl = "https://github.com/Jeroen6/par2manager";

    /// <summary>The notices file every build puts next to the app (THIRD-PARTY-NOTICES.md).</summary>
    public static string NoticesPath => Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.md");

    /// <summary>The upstream notice files every build puts in licenses/.</summary>
    public static string LicensesFolder => Path.Combine(AppContext.BaseDirectory, "licenses");

    /// <summary>The version without build metadata, e.g. 0.1.0 or 0.1.0-67.</summary>
    public string Version { get; }

    /// <summary>The full informational version, with branch and commit.</summary>
    public string FullVersion { get; }

    public string Notices { get; }

    public bool HasLicensesFolder => Directory.Exists(LicensesFolder);

    public string ProjectLink => ProjectUrl;

    public AboutViewModel()
    {
        FullVersion = typeof(AboutViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                      ?? typeof(AboutViewModel).Assembly.GetName().Version?.ToString() ?? "unknown";
        Version = FullVersion.Split('+')[0];
        Notices = File.Exists(NoticesPath)
            ? File.ReadAllText(NoticesPath)
            : $"THIRD-PARTY-NOTICES.md was not found next to the program ({AppContext.BaseDirectory}). It is also in the repository: {ProjectUrl}";
    }
}
