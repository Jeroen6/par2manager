using Par2Ide.Core.Engine;
using Par2Ide.Core.Jobs;

namespace Par2Ide.Core.Tests;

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
        Assert.AreEqual("Scanning", job.Phase);
        probe.Finish("v");
        await queue.WhenIdleAsync();
        var seen = events.ToArray();
        Assert.AreEqual(JobState.Queued, seen[0].Item1);
        Assert.IsTrue(seen.Any(e => e == (JobState.Running, 50)));
        Assert.AreEqual((JobState.Succeeded, 100.0), seen[^1]);
    }
}
