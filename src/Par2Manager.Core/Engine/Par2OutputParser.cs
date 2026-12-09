using System.Globalization;
using System.Text.RegularExpressions;

namespace Par2Manager.Core.Engine;

/// <summary>
/// Parses par2cmdline(-turbo) console output. Lines arrive split on both '\r' (progress updates) and '\n'.
/// </summary>
public sealed partial class Par2OutputParser
{
    private readonly List<Par2FileResult> _files = [];
    private readonly Dictionary<string, int> _fileIndex = new(StringComparer.Ordinal);
    private readonly List<Par2Match> _matches = [];
    private int? _dataAvailable, _dataTotal, _recoveryAvailable, _short;
    private bool _repairComplete;
    private bool _inRepairedSection;

    [GeneratedRegex(@"^(Loading|Scanning|Processing|Repairing|Constructing|Solving|Opening|Hashing|Computing)\s*:\s*(\d+(?:\.\d+)?)%")]
    private static partial Regex ProgressLine();

    [GeneratedRegex(@"^(\d+(?:\.\d+)?)%$")]
    private static partial Regex BareProgressLine();

    [GeneratedRegex(@"^Target: ""(?<name>.+)"" - (?<verdict>found|missing|damaged)\.(?: Found (?<found>\d+) of (?<total>\d+) data blocks\.)?")]
    private static partial Regex TargetLine();

    [GeneratedRegex(@"^Target: ""(?<name>.+)"" - (?<detail>.+)$")]
    private static partial Regex OtherTargetLine();

    [GeneratedRegex(@"^File: ""(?<found>.+)"" - is a match for ""(?<target>.+)""\.$")]
    private static partial Regex MatchLine();

    [GeneratedRegex(@"^You have (\d+) out of (\d+) data blocks available\.")]
    private static partial Regex DataBlocksLine();

    [GeneratedRegex(@"^You have (\d+) recovery blocks? available\.")]
    private static partial Regex RecoveryBlocksLine();

    [GeneratedRegex(@"^You need (\d+) more recovery blocks?")]
    private static partial Regex NeedMoreLine();

    /// <summary>Feeds one line; returns progress when the line is a progress update.</summary>
    public Par2Progress? Feed(string line)
    {
        line = line.Trim();
        if (line.Length == 0) return null;

        var m = ProgressLine().Match(line);
        if (m.Success)
            return new Par2Progress(m.Groups[1].Value, double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));

        // Create without single-pass memory hashes every file first and prints its progress without a label.
        m = BareProgressLine().Match(line);
        if (m.Success)
            return new Par2Progress("Hashing", double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));

        if (line.StartsWith("Verifying repaired files", StringComparison.Ordinal)) { _inRepairedSection = true; return null; }
        if (line == "Repair complete.") { _repairComplete = true; return null; }

        m = TargetLine().Match(line);
        if (m.Success)
        {
            var status = m.Groups["verdict"].Value switch
            {
                "found" => Par2FileStatus.Found,
                "missing" => Par2FileStatus.Missing,
                _ => Par2FileStatus.Damaged,
            };
            Add(new Par2FileResult(
                Normalize(m.Groups["name"].Value), status,
                m.Groups["found"].Success ? int.Parse(m.Groups["found"].Value, CultureInfo.InvariantCulture) : null,
                m.Groups["total"].Success ? int.Parse(m.Groups["total"].Value, CultureInfo.InvariantCulture) : null));
            return null;
        }

        m = OtherTargetLine().Match(line);
        if (m.Success)
        {
            Add(new Par2FileResult(Normalize(m.Groups["name"].Value), Par2FileStatus.Other, Detail: m.Groups["detail"].Value));
            return null;
        }

        if ((m = MatchLine().Match(line)).Success)
        {
            var match = new Par2Match(Normalize(m.Groups["found"].Value), Normalize(m.Groups["target"].Value));
            if (!_matches.Contains(match)) _matches.Add(match); // a repair prints the scan twice
        }
        else if ((m = DataBlocksLine().Match(line)).Success)
        {
            _dataAvailable = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            _dataTotal = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        }
        else if ((m = RecoveryBlocksLine().Match(line)).Success)
            _recoveryAvailable = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        else if ((m = NeedMoreLine().Match(line)).Success)
            _short = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);

        return null;
    }

    /// <summary>
    /// A repair verifies first and then re-verifies the repaired files; the later verdict replaces the earlier one,
    /// so after a successful repair the files read as found.
    /// </summary>
    private void Add(Par2FileResult r)
    {
        if (_fileIndex.TryGetValue(r.Name, out int i))
        {
            if (_inRepairedSection || r.Status != Par2FileStatus.Found) _files[i] = r;
            return;
        }
        _fileIndex[r.Name] = _files.Count;
        _files.Add(r);
    }

    public Par2RunResult Result(int exitCode, string output, TimeSpan duration) => new()
    {
        ExitCode = Enum.IsDefined(typeof(Par2ExitCode), exitCode) ? (Par2ExitCode)exitCode : Par2ExitCode.LogicError,
        Files = _files.ToList(),
        Matches = _matches.ToList(),
        DataBlocksAvailable = _dataAvailable,
        DataBlocksTotal = _dataTotal,
        RecoveryBlocksAvailable = _recoveryAvailable,
        RecoveryBlocksShort = _short,
        RepairComplete = _repairComplete,
        Output = output,
        Duration = duration,
    };

    private static string Normalize(string name) => name.Replace('\\', '/');
}
