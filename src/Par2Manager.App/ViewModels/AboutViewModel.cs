using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace Par2Manager.App.ViewModels;

/// <summary>One row of the components table in THIRD-PARTY-NOTICES.md.</summary>
public sealed record NoticeComponent(string Name, string? Url, string Version, string Licence)
{
    public bool HasUrl => Url is not null;
    public bool NoUrl => Url is null;
}

/// <summary>The About window: version, licence, project link and the third-party notices shipped next to the app.</summary>
public sealed partial class AboutViewModel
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

    public IReadOnlyList<NoticeComponent> Components { get; }

    /// <summary>The licence texts as plain text (headings, notices and licences, no Markdown syntax).</summary>
    public string LicenceTexts { get; }

    public bool HasLicensesFolder => Directory.Exists(LicensesFolder);

    public string ProjectLink => ProjectUrl;

    public AboutViewModel()
    {
        FullVersion = typeof(AboutViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                      ?? typeof(AboutViewModel).Assembly.GetName().Version?.ToString() ?? "unknown";
        Version = FullVersion.Split('+')[0];
        if (File.Exists(NoticesPath))
            (Components, LicenceTexts) = Parse(File.ReadAllText(NoticesPath));
        else
        {
            Components = [];
            LicenceTexts = $"THIRD-PARTY-NOTICES.md was not found next to the program ({AppContext.BaseDirectory}). "
                           + $"It is also in the repository: {ProjectUrl}";
        }
    }

    [GeneratedRegex(@"\[([^\]]+)\]\(([^)]+)\)")]
    private static partial Regex Link();

    /// <summary>Splits THIRD-PARTY-NOTICES.md into its components table and the licence texts after it.</summary>
    internal static (IReadOnlyList<NoticeComponent>, string) Parse(string markdown)
    {
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var components = new List<NoticeComponent>();
        foreach (var line in lines.SkipWhile(l => !l.StartsWith("| Component", StringComparison.Ordinal)).Skip(2)
                     .TakeWhile(l => l.StartsWith('|')))
        {
            var cells = line.Trim().Trim('|').Split('|').Select(c => c.Trim().Replace("`", "")).ToArray();
            if (cells.Length < 3) continue;
            var link = Link().Match(cells[0]);
            components.Add(new NoticeComponent(Link().Replace(cells[0], "$1"), link.Success ? link.Groups[2].Value : null,
                cells[1], cells[2]));
        }

        var text = new StringBuilder();
        foreach (var line in lines.SkipWhile(l => !l.StartsWith("## ", StringComparison.Ordinal)))
        {
            if (line.StartsWith("```", StringComparison.Ordinal)) continue;
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                if (text.Length > 0) text.AppendLine();
                var heading = line[3..];
                text.AppendLine(heading).AppendLine(new string('─', heading.Length));
                continue;
            }
            text.AppendLine(Link().Replace(line, "$1 ($2)").Replace("`", ""));
        }
        return (components, text.ToString().TrimEnd());
    }
}
