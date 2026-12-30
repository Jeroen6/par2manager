using Par2Manager.Core.Engine;

namespace Par2Manager.Core.Jobs;

public enum JobKind { Verify, Create, Repair }

public enum JobState { Queued, Running, Succeeded, Failed, Cancelled }

/// <summary>What a job reports when it ends.</summary>
/// <param name="Attention">The result needs the user (damage found, a set that cannot be repaired).</param>
public sealed record JobOutcome(string Result, bool Failed = false, bool Attention = false)
{
    public static JobOutcome Ok(string result) => new(result);
}

/// <summary>Handed to a job's work: cancellation and progress.</summary>
public sealed record JobContext(CancellationToken Token, IProgress<Par2Progress> Progress);

/// <summary>One unit of work in a <see cref="JobQueue"/>: one par2 set verified, created or repaired.</summary>
public sealed class Job
{
    internal Job(int id, JobKind kind, string title, string? target, Func<JobContext, Task<JobOutcome>> work,
        IReadOnlyList<string>? touches, IReadOnlyList<string>? files)
    {
        Files = files ?? [];
        Id = id;
        Kind = kind;
        Title = title;
        Target = target;
        Work = work;
        Touches = touches ?? [];
    }

    public int Id { get; }
    public JobKind Kind { get; }

    /// <summary>What the job works on, usually the par2 file relative to the root.</summary>
    public string Title { get; }

    /// <summary>Identifies the work for de-duplication (the same set is not queued twice); null = never a duplicate.</summary>
    public string? Target { get; }

    /// <summary>Folders (relative to the root) whose files the job writes; refreshed in the index when it ends.</summary>
    public IReadOnlyList<string> Touches { get; }

    /// <summary>The data files (relative to the root) the job is about, as known when it was queued.</summary>
    public IReadOnlyList<string> Files { get; }

    public JobState State { get; internal set; }
    public double Percent { get; internal set; }
    public string Phase { get; internal set; } = "";
    public string Result { get; internal set; } = "";
    public bool Attention { get; internal set; }
    public DateTime QueuedUtc { get; } = DateTime.UtcNow;
    public DateTime? StartedUtc { get; internal set; }
    public DateTime? FinishedUtc { get; internal set; }

    /// <summary>Create and repair write next to the data: they run alone. Verify only reads.</summary>
    public bool IsExclusive => Kind != JobKind.Verify;

    public bool IsFinished => State is JobState.Succeeded or JobState.Failed or JobState.Cancelled;

    internal Func<JobContext, Task<JobOutcome>> Work { get; }
    internal CancellationTokenSource Cts { get; } = new();
}

/// <summary>
/// The jobs of one root (one disk or server, doc/spec.md, Concurrency). Jobs start in the order they were queued:
/// verifies run as many at a time as <c>verifySlots</c> allows; create and repair run alone. A job at the head that
/// cannot start yet waits, and the jobs behind it wait too, so an exclusive job is never starved by later verifies.
/// </summary>
public sealed class JobQueue(Func<int> verifySlots) : IDisposable
{
    private readonly Lock _gate = new();
    private readonly List<Job> _jobs = [];
    private int _nextId = 1;
    private bool _disposed;

    /// <summary>A job was queued, started, progressed or ended. Raised on worker threads, never under the lock.</summary>
    public event Action<Job>? Changed;

    public IReadOnlyList<Job> Jobs
    {
        get { lock (_gate) return [.. _jobs]; }
    }

    public int RunningCount { get { lock (_gate) return _jobs.Count(j => j.State == JobState.Running); } }
    public int QueuedCount { get { lock (_gate) return _jobs.Count(j => j.State == JobState.Queued); } }
    public bool IsIdle { get { lock (_gate) return !_jobs.Any(j => !j.IsFinished); } }

    /// <summary>Queues work; returns the job already waiting or running for the same target instead of a duplicate.</summary>
    public Job Enqueue(JobKind kind, string title, Func<JobContext, Task<JobOutcome>> work, string? target = null,
        IReadOnlyList<string>? touches = null, IReadOnlyList<string>? files = null)
    {
        Job job;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (target is not null && _jobs.FirstOrDefault(j => !j.IsFinished && j.Kind == kind && j.Target == target) is { } existing)
                return existing;
            job = new Job(_nextId++, kind, title, target, work, touches, files);
            _jobs.Add(job);
        }
        Changed?.Invoke(job);
        Pump();
        return job;
    }

    /// <summary>A queued job is dropped at once; a running one is asked to stop (its engine process is killed).</summary>
    public void Cancel(Job job)
    {
        bool raise = false;
        lock (_gate)
        {
            if (job.IsFinished) return;
            if (job.State == JobState.Queued)
            {
                job.State = JobState.Cancelled;
                job.FinishedUtc = DateTime.UtcNow;
                job.Result = "Cancelled before it started.";
                raise = true;
            }
        }
        job.Cts.Cancel();
        if (raise)
        {
            Changed?.Invoke(job);
            Pump();
        }
    }

    public void CancelAll()
    {
        foreach (var job in Jobs.Where(j => !j.IsFinished).Reverse()) Cancel(job);
    }

    public void ClearFinished()
    {
        lock (_gate) _jobs.RemoveAll(j => j.IsFinished);
    }

    /// <summary>Completes when nothing is queued or running.</summary>
    public async Task WhenIdleAsync(CancellationToken ct = default)
    {
        while (!IsIdle) await Task.Delay(20, ct);
    }

    /// <summary>Starts every job that may start now, in queue order.</summary>
    private void Pump()
    {
        var started = new List<Job>();
        lock (_gate)
        {
            if (_disposed) return;
            int slots = Math.Max(1, verifySlots());
            foreach (var job in _jobs.Where(j => j.State == JobState.Queued))
            {
                var running = _jobs.Where(j => j.State == JobState.Running).ToList();
                bool canStart = job.IsExclusive
                    ? running.Count == 0
                    : !running.Any(r => r.IsExclusive) && running.Count < slots;
                if (!canStart) break; // strict order: nothing overtakes the head
                job.State = JobState.Running;
                job.StartedUtc = DateTime.UtcNow;
                started.Add(job);
            }
        }
        foreach (var job in started)
        {
            Changed?.Invoke(job);
            _ = Task.Run(() => RunAsync(job));
        }
    }

    private async Task RunAsync(Job job)
    {
        JobOutcome outcome;
        JobState state;
        try
        {
            outcome = await job.Work(new JobContext(job.Cts.Token, new JobProgress(job.Kind, new QueueProgress(this, job))));
            state = outcome.Failed ? JobState.Failed : JobState.Succeeded;
        }
        catch (OperationCanceledException) when (job.Cts.IsCancellationRequested)
        {
            outcome = new JobOutcome("Cancelled; nothing was recorded for this set.");
            state = JobState.Cancelled;
        }
        catch (Exception e)
        {
            outcome = new JobOutcome(e.Message, Failed: true, Attention: true);
            state = JobState.Failed;
        }
        lock (_gate)
        {
            job.State = state;
            job.Result = outcome.Result;
            job.Attention = outcome.Attention || state == JobState.Failed;
            job.FinishedUtc = DateTime.UtcNow;
            if (state == JobState.Succeeded) job.Percent = 100;
        }
        Changed?.Invoke(job);
        Pump();
    }

    private void Report(Job job, Par2Progress p)
    {
        lock (_gate)
        {
            if (job.State != JobState.Running) return;
            // Throttle: the engine reports often; the list needs whole percents and stage changes.
            if (job.Phase == p.Phase && Math.Abs(job.Percent - p.Percent) < 1 && p.Percent < 100) return;
            job.Phase = p.Phase;
            job.Percent = p.Percent;
        }
        Changed?.Invoke(job);
    }

    public void Dispose()
    {
        CancelAll();
        lock (_gate) _disposed = true;
    }

    private sealed class QueueProgress(JobQueue queue, Job job) : IProgress<Par2Progress>
    {
        public void Report(Par2Progress value) => queue.Report(job, value);
    }
}
