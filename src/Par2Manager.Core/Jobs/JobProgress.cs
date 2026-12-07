using Par2Manager.Core.Engine;

namespace Par2Manager.Core.Jobs;

/// <summary>
/// Turns par2's stage-by-stage progress into one overall percentage per job that only goes up. par2 restarts at 0%
/// for every stage: verify loads each par2 file 0–100% before scanning the data 0–100%; repair loads, scans, solves,
/// rebuilds and scans again. Shown raw, the bar fills and empties several times.
/// </summary>
public sealed class JobProgress(JobKind kind, IProgress<Par2Progress> target) : IProgress<Par2Progress>
{
    private double _overall;
    private bool _rebuilt;
    private bool _hashed;

    public void Report(Par2Progress p)
    {
        (string label, double? overall) = kind switch
        {
            JobKind.Verify => p.Phase == "Scanning" ? ("Checking", p.Percent) : ("Loading", null),
            JobKind.Create => Create(p),
            _ => Repair(p),
        };
        if (overall is { } o) _overall = Math.Clamp(Math.Max(_overall, o), 0, 100);
        target.Report(new Par2Progress(label, Math.Round(_overall, 1)));
    }

    /// <summary>
    /// Create reads the data once ("Processing"), or, when the memory limit does not allow one pass, twice: first a
    /// hashing pass with unlabelled progress, then "Processing". Two passes share the bar half and half.
    /// </summary>
    private (string, double?) Create(Par2Progress p)
    {
        switch (p.Phase)
        {
            case "Hashing":
                _hashed = true;
                return ("Reading", p.Percent * 0.5);
            case "Processing": return ("Computing", _hashed ? 50 + p.Percent * 0.5 : p.Percent);
            default: return ("Opening", null);
        }
    }

    /// <summary>Repair stages and their share: check 30%, solve 5%, rebuild 45%, re-check 20%.</summary>
    private (string, double?) Repair(Par2Progress p)
    {
        switch (p.Phase)
        {
            case "Scanning" when !_rebuilt: return ("Checking", p.Percent * 0.30);
            case "Constructing" or "Solving": return ("Solving", 30 + p.Percent * 0.05);
            case "Repairing":
                _rebuilt = true;
                return ("Rebuilding", 35 + p.Percent * 0.45);
            case "Scanning": return ("Re-checking", 80 + p.Percent * 0.20);
            default: return ("Loading", null);
        }
    }
}
