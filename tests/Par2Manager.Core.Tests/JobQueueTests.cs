using Par2Manager.Core.Engine;
using Par2Manager.Core.Indexing;
using Par2Manager.Core.Jobs;

namespace Par2Manager.Core.Tests;

[TestClass]
public sealed class JobQueueTests
{
    /// <summary>A job that runs until released, recording how many ran at the same time.</summary>
    private sealed class Probe
    {
        private readonly Lock _gate = new();
        private int _running;
        public int MaxConcurrent { get; private set; }
        public List<string> Started { get; } = [];
        public Dictionary<string, TaskCompletionSource> Release { get; } = [];

        public Func<JobContext, Task<JobOutcome>> Work(string name, JobOutcome? outcome = null)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate) Release[name] = tcs;
            return async ctx =>
            {
                lock (_gate)
                {
                    Started.Add(name);
                    MaxConcurrent = Math.Max(MaxConcurrent, ++_running);
                }
                try
                {
                    ctx.Progress.Report(new Par2Progress("Scanning", 50));
                    await tcs.Task.WaitAsync(ctx.Token);
                    return outcome ?? JobOutcome.Ok($"{name} done");
                }
                finally { lock (_gate) _running--; }
            };
        }

        public void Finish(string name) => Release[name].TrySetResult();
    }

    private static async Task Until(Func<bool> condition)
    {
        for (int i = 0; i < 500 && !condition(); i++) await Task.Delay(10);
        Assert.IsTrue(condition(), "timed out");
    }

    [TestMethod]
    public async Task Verifies_run_as_many_at_a_time_as_the_slots_allow()
    {
        var probe = new Probe();
        using var queue = new JobQueue(() => 2);
        var jobs = Enumerable.Range(1, 5).Select(i => queue.Enqueue(JobKind.Verify, $"v{i}", probe.Work($"v{i}"))).ToList();
        await Until(() => queue.RunningCount == 2 && probe.Started.Count == 2);
        await Task.Delay(50);
        Assert.AreEqual(2, probe.Started.Count, "a third does not start");
        Assert.AreEqual(3, queue.QueuedCount);
        foreach (var j in jobs) probe.Finish(j.Title);
        await queue.WhenIdleAsync();
        Assert.AreEqual(2, probe.MaxConcurrent);
        Assert.IsTrue(jobs.All(j => j.State == JobState.Succeeded && j.Percent == 100));
        CollectionAssert.AreEquivalent(new[] { "v1", "v2" }, probe.Started.Take(2).ToArray(), "the first two queued start first");
    }

    [TestMethod]
    public async Task Create_and_repair_run_alone_and_are_not_overtaken()
    {
        var probe = new Probe();
        using var queue = new JobQueue(() => 4);
        queue.Enqueue(JobKind.Verify, "v1", probe.Work("v1"));
        var create = queue.Enqueue(JobKind.Create, "c1", probe.Work("c1"));
        queue.Enqueue(JobKind.Verify, "v2", probe.Work("v2"));

        await Until(() => probe.Started.Count == 1);
        await Task.Delay(50);
        Assert.AreEqual(JobState.Queued, create.State, "waits for the running verify");
        CollectionAssert.AreEqual(new[] { "v1" }, probe.Started, "v2 does not overtake the create");

        probe.Finish("v1");
        await Until(() => create.State == JobState.Running);
        await Task.Delay(50);
        Assert.AreEqual(1, queue.RunningCount, "the create runs alone");

        probe.Finish("c1");
        probe.Finish("v2");
        await queue.WhenIdleAsync();
        CollectionAssert.AreEqual(new[] { "v1", "c1", "v2" }, probe.Started);
        Assert.AreEqual(1, probe.MaxConcurrent);
    }

    [TestMethod]
    public async Task Cancel_drops_a_queued_job_and_stops_a_running_one()
    {
        var probe = new Probe();
        using var queue = new JobQueue(() => 1);
        var running = queue.Enqueue(JobKind.Verify, "v1", probe.Work("v1"));
        var waiting = queue.Enqueue(JobKind.Verify, "v2", probe.Work("v2"));
        await Until(() => running.State == JobState.Running);

        queue.Cancel(waiting);
        Assert.AreEqual(JobState.Cancelled, waiting.State);
        queue.Cancel(running);
        await queue.WhenIdleAsync();
        Assert.AreEqual(JobState.Cancelled, running.State);
        CollectionAssert.AreEqual(new[] { "v1" }, probe.Started);
    }

    [TestMethod]
    public async Task Failures_and_attention_are_recorded_and_the_queue_goes_on()
    {
        var probe = new Probe();
        using var queue = new JobQueue(() => 1);
        var throws = queue.Enqueue(JobKind.Repair, "r1", _ => throw new IOException("disk gone"));
        var damaged = queue.Enqueue(JobKind.Verify, "v1", probe.Work("v1", new JobOutcome("3 damaged blocks", Attention: true)));
        probe.Finish("v1");
        await queue.WhenIdleAsync();
        Assert.AreEqual(JobState.Failed, throws.State);
        Assert.AreEqual("disk gone", throws.Result);
        Assert.IsTrue(throws.Attention);
        Assert.AreEqual(JobState.Succeeded, damaged.State);
        Assert.IsTrue(damaged.Attention);
    }

    [TestMethod]
    public async Task The_same_set_is_not_queued_twice()
    {
        var probe = new Probe();
        using var queue = new JobQueue(() => 1);
        var first = queue.Enqueue(JobKind.Verify, "a.par2", probe.Work("a"), target: "set-a");
        var again = queue.Enqueue(JobKind.Verify, "a.par2", probe.Work("a2"), target: "set-a");
        Assert.AreSame(first, again);
        Assert.AreEqual(1, queue.Jobs.Count);
        probe.Finish("a");
        await queue.WhenIdleAsync();
        queue.Enqueue(JobKind.Verify, "a.par2", probe.Work("a3"), target: "set-a");
        Assert.AreEqual(2, queue.Jobs.Count, "once finished, the set may be queued again");
        queue.CancelAll();
        await queue.WhenIdleAsync();
        queue.ClearFinished();
        Assert.AreEqual(0, queue.Jobs.Count);
    }

    [TestMethod]
    public async Task Progress_is_reported_and_changes_are_raised()
    {
        var probe = new Probe();
        using var queue = new JobQueue(() => 1);
        var events = new System.Collections.Concurrent.ConcurrentQueue<(JobState, double)>();
        queue.Changed += j => events.Enqueue((j.State, j.Percent));
        var job = queue.Enqueue(JobKind.Verify, "v", probe.Work("v"));
        await Until(() => job.Percent == 50);
        Assert.AreEqual("Checking", job.Phase, "par2's Scanning, as the job list names it");
        probe.Finish("v");
        await queue.WhenIdleAsync();
        var seen = events.ToArray();
        Assert.AreEqual(JobState.Queued, seen[0].Item1);
        Assert.IsTrue(seen.Any(e => e == (JobState.Running, 50)));
        Assert.AreEqual((JobState.Succeeded, 100.0), seen[^1]);
    }

    private static ParSet Set(string par2, string basePath, params (string Name, string? OnDisk)[] files) => new()
    {
        RecoverySetId = default,
        Par2Files = [par2],
        BasePath = basePath,
        Members = [.. files.Select(f => new SetMember(default, f.Name, false, 1, f.OnDisk,
            f.OnDisk is null ? MemberStatus.Missing : MemberStatus.Covered))],
    };

    private static RootIndex Index(params ParSet[] sets) => new()
    {
        RootPath = "root",
        Files = new Dictionary<string, FsFile>(),
        Sets = sets,
        Coverage = new Dictionary<string, IReadOnlyList<ParSet>>(),
        UnreadablePar2Files = [],
        Excluded = new HashSet<string>(),
    };

    private static string Place(string par2, RootIndex index, params string[] files)
    {
        using var queue = new JobQueue(() => 1);
        var job = queue.Enqueue(JobKind.Create, par2, _ => Task.FromResult(JobOutcome.Ok("")), files: files);
        return ParityJobs.PlaceInTree(job, index);
    }

    [TestMethod]
    public void A_job_is_placed_at_its_file_or_the_folder_of_all_its_files()
    {
        Assert.AreEqual("a/x.bin", Place("a/x.par2", Index(Set("a/x.par2", "a", ("x.bin", "a/x.bin")))));
        Assert.AreEqual("a", Place("a/a.par2", Index(Set("a/a.par2", "a", ("x.bin", "a/x.bin"), ("y.bin", "a/y.bin")))));
        Assert.AreEqual("a", Place("a/a.par2", Index(Set("a/a.par2", "a", ("b/x", "a/b/x"), ("bc/y", "a/bc/y")))),
            "whole folder names are compared, not letters");
        Assert.AreEqual("", Place("all.par2", Index(Set("all.par2", "", ("a/x", "a/x"), ("b/y", "b/y")))), "the root");
    }

    [TestMethod]
    public void A_job_is_placed_by_the_current_index_before_the_files_it_was_queued_with()
    {
        Assert.AreEqual("a/new.bin", Place("a/x.par2", Index(Set("a/x.par2", "a", ("x.bin", "a/new.bin"))), "a/x.bin"), "renamed");
        Assert.AreEqual("a/x.bin", Place("a/x.par2", Index(Set("a/x.par2", "a", ("x.bin", null))), "a/old.bin"), "gone from disk");
        Assert.AreEqual("a/x.bin", Place("a/x.par2", Index(), "a/x.bin"), "a create that has not run yet");
        Assert.AreEqual("a", Place("a/x.par2", Index()), "nothing known: the par2 file's folder");
    }

    private static List<Par2Progress> Map(JobKind kind, params (string Phase, double Percent)[] raw)
    {
        var seen = new List<Par2Progress>();
        var map = new JobProgress(kind, new Collect(seen));
        foreach (var (phase, pct) in raw) map.Report(new Par2Progress(phase, pct));
        return seen;
    }

    private sealed class Collect(List<Par2Progress> into) : IProgress<Par2Progress>
    {
        public void Report(Par2Progress value) => into.Add(value);
    }

    [TestMethod]
    public void Verify_progress_ignores_loading_and_follows_the_scan()
    {
        // As par2cmdline-turbo prints it: each par2 file is loaded 0-100%, then the data is scanned once.
        var seen = Map(JobKind.Verify, ("Loading", 0.7), ("Loading", 100), ("Loading", 1.2), ("Loading", 100),
            ("Scanning", 0.1), ("Scanning", 46.5), ("Scanning", 100));
        CollectionAssert.AreEqual(new[] { 0, 0, 0, 0, 0.1, 46.5, 100 }, seen.Select(p => p.Percent).ToArray());
        Assert.AreEqual("Loading", seen[1].Phase);
        Assert.AreEqual("Checking", seen[^1].Phase);
    }

    [TestMethod]
    public void Repair_progress_is_one_rising_line_over_its_stages()
    {
        var seen = Map(JobKind.Repair, ("Loading", 100), ("Scanning", 100), ("Constructing", 0), ("Solving", 25),
            ("Repairing", 0.1), ("Repairing", 100), ("Scanning", 0.4), ("Scanning", 100));
        var pct = seen.Select(p => p.Percent).ToArray();
        for (int i = 1; i < pct.Length; i++) Assert.IsTrue(pct[i] >= pct[i - 1], $"falls at {i}: {string.Join(", ", pct)}");
        Assert.AreEqual(30, pct[1]);
        Assert.AreEqual(80, pct[5]);
        Assert.AreEqual(100, pct[^1]);
        CollectionAssert.AreEqual(new[] { "Loading", "Checking", "Solving", "Solving", "Rebuilding", "Rebuilding", "Re-checking", "Re-checking" },
            seen.Select(p => p.Phase).ToArray());
    }

    [TestMethod]
    public void Create_progress_follows_processing()
    {
        var seen = Map(JobKind.Create, ("Opening", 0), ("Processing", 0.1), ("Processing", 50), ("Processing", 100));
        CollectionAssert.AreEqual(new[] { 0, 0.1, 50, 100 }, seen.Select(p => p.Percent).ToArray());
        Assert.AreEqual("Computing", seen[^1].Phase);
    }

    [TestMethod]
    public void Two_pass_create_shares_the_bar_between_reading_and_computing()
    {
        var seen = Map(JobKind.Create, ("Opening", 0), ("Hashing", 1), ("Hashing", 100), ("Processing", 1), ("Processing", 100));
        CollectionAssert.AreEqual(new[] { 0, 0.5, 50, 50.5, 100 }, seen.Select(p => p.Percent).ToArray());
        CollectionAssert.AreEqual(new[] { "Opening", "Reading", "Reading", "Computing", "Computing" }, seen.Select(p => p.Phase).ToArray());
    }

    [TestMethod]
    public void Unlabelled_percentages_are_the_hashing_pass()
    {
        var parser = new Par2OutputParser();
        Assert.AreEqual(new Par2Progress("Hashing", 42.3), parser.Feed("42.3%"));
        Assert.AreEqual(new Par2Progress("Processing", 7.5), parser.Feed("Processing: 7.5%"));
        Assert.IsNull(parser.Feed("Wrote 366240 bytes to disk"));
    }
}
