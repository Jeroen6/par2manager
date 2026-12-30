using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Par2Manager.Core.Jobs;

namespace Par2Manager.App.ViewModels;

/// <summary>
/// The job list (doc/ui.md, Jobs): every verify, create and repair of the open root, queued, running or finished.
/// The queue raises its changes on worker threads; they are applied on the UI thread.
/// </summary>
public sealed partial class JobsViewModel : ObservableObject
{
    private readonly JobQueue _queue;
    private readonly Action<Job> _finished;
    private readonly Action<Job> _showInTree;
    private readonly Dictionary<int, JobViewModel> _byId = [];

    public ObservableCollection<JobViewModel> Items { get; } = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Summary), nameof(HasActive))] private int _running;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Summary), nameof(HasActive))] private int _queued;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Summary))] private int _attention;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Summary))] private int _done;

    /// <summary>The panel is shown.</summary>
    [ObservableProperty] private bool _isOpen;

    public JobsViewModel(JobQueue queue, Action<Job> finished, Action<Job> showInTree)
    {
        _showInTree = showInTree;
        _queue = queue;
        _finished = finished;
        _queue.Changed += job => Dispatcher.UIThread.Post(() => Apply(job));
    }

    public bool HasActive => Running + Queued > 0;
    public bool HasItems => Items.Count > 0;

    public string Summary
    {
        get
        {
            var parts = new List<string>();
            if (Running > 0) parts.Add($"{Running} running");
            if (Queued > 0) parts.Add($"{Queued} queued");
            if (Attention > 0) parts.Add($"{Attention} need{(Attention == 1 ? "s" : "")} attention");
            if (parts.Count == 0) parts.Add(Done == 0 ? "no jobs" : $"{Done} done");
            return "Jobs: " + string.Join(" · ", parts);
        }
    }

    private void Apply(Job job)
    {
        if (!_byId.TryGetValue(job.Id, out var vm))
        {
            vm = new JobViewModel(job, _queue, _showInTree);
            _byId[job.Id] = vm;
            Items.Add(vm);
            OnPropertyChanged(nameof(HasItems));
        }
        bool wasFinished = vm.IsFinished, wasRunning = vm.IsRunning;
        vm.Refresh();
        Recount();
        if (!wasRunning && vm.IsRunning) JobStarted?.Invoke(vm);
        if (!wasFinished && vm.IsFinished) _finished(job);
    }

    /// <summary>A job began to run; the list scrolls to keep the running work in view.</summary>
    public event Action<JobViewModel>? JobStarted;

    /// <summary>The first running job in list order, which the list keeps at its top.</summary>
    public JobViewModel? FirstRunning => Items.FirstOrDefault(i => i.IsRunning);

    /// <summary>The theme changed: state colours are picked again.</summary>
    public void Recolour()
    {
        foreach (var vm in Items) vm.Refresh();
    }

    private void Recount()
    {
        Running = Items.Count(i => i.Job.State == JobState.Running);
        Queued = Items.Count(i => i.Job.State == JobState.Queued);
        Attention = Items.Count(i => i.IsFinished && i.Job.Attention);
        Done = Items.Count(i => i.IsFinished);
    }

    [RelayCommand]
    private void ClearFinished()
    {
        _queue.ClearFinished();
        foreach (var vm in Items.Where(i => i.IsFinished).ToList())
        {
            Items.Remove(vm);
            _byId.Remove(vm.Job.Id);
        }
        Recount();
        OnPropertyChanged(nameof(HasItems));
    }

    [RelayCommand]
    private void CancelAll() => _queue.CancelAll();

    [RelayCommand]
    private void Toggle() => IsOpen = !IsOpen;
}

public sealed partial class JobViewModel(Job job, JobQueue queue, Action<Job> showInTree) : ObservableObject
{
    private static IBrush Running => ThemeColors.Accent;
    private static IBrush Ok => ThemeColors.Ok;
    private static IBrush Warn => ThemeColors.Bad;
    private static IBrush Grey => ThemeColors.Faint;

    public Job Job { get; } = job;
    public string Title => Job.Title;
    public string Kind => Job.Kind.ToString();

    [ObservableProperty] private string _state = "";
    [ObservableProperty] private IBrush _stateBrush = Grey;
    [ObservableProperty] private double _percent;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private bool _isFinished;
    [ObservableProperty] private string _detail = "";

    public void Refresh()
    {
        IsRunning = Job.State == JobState.Running;
        IsFinished = Job.IsFinished;
        Percent = Job.Percent;
        (State, StateBrush) = Job.State switch
        {
            JobState.Queued => ("Queued", Grey),
            JobState.Running when Job.Phase.Length == 0 => ("Starting…", Running),
            JobState.Running when Job.Percent <= 0 => ($"{Job.Phase}…", Running),
            JobState.Running => ($"{Job.Phase} {Job.Percent:0}%", Running),
            JobState.Succeeded when Job.Attention => ("Needs attention", Warn),
            JobState.Succeeded => ("Done", Ok),
            JobState.Failed => ("Failed", Warn),
            _ => ("Cancelled", Grey),
        };
        Detail = Job.IsFinished
            ? $"{Job.Result}  ·  {Elapsed(Job.FinishedUtc!.Value - (Job.StartedUtc ?? Job.FinishedUtc!.Value))}"
            : Job.State == JobState.Running ? $"started {Job.StartedUtc!.Value.ToLocalTime():HH:mm}" : "";
        CancelCommand.NotifyCanExecuteChanged();
    }

    private bool CanCancel() => !Job.IsFinished;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel() => queue.Cancel(Job);

    public string TitleTip => $"{Title}\nClick to show it in the tree";

    [RelayCommand]
    private void ShowInTree() => showInTree(Job);

    private static string Elapsed(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} min"
        : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} min {t.Seconds} s"
        : $"{t.TotalSeconds:0.0} s";
}
