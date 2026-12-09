using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Par2Manager.Core.Engine;

/// <summary>
/// Runs par2cmdline-turbo (or par2cmdline) as a child process. Output is parsed into structured results;
/// progress is reported as the engine prints it.
/// </summary>
public sealed class Par2Engine(string executablePath)
{
    public string ExecutablePath { get; } = executablePath;

    /// <summary>
    /// CPU priority of every engine process. Default <see cref="ProcessPriorityClass.Idle"/> ("Low" in Task Manager,
    /// nice 19 on Linux): parity work uses all cores, so it must give way to whatever the user is doing. It still gets
    /// the whole CPU when nothing else wants it.
    /// </summary>
    public ProcessPriorityClass Priority { get; init; } = ProcessPriorityClass.Idle;

    /// <summary>Folder name of the current platform as used by tools/build-par2.*: win-x64, linux-arm64, ...</summary>
    public static string PlatformFolder
    {
        get
        {
            string os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
            string arch = RuntimeInformation.OSArchitecture switch
            {
                Architecture.X64 => "x64",
                Architecture.Arm64 => "arm64",
                var a => a.ToString().ToLowerInvariant(),
            };
            return $"{os}-{arch}";
        }
    }

    public static string ExecutableName => OperatingSystem.IsWindows() ? "par2.exe" : "par2";

    /// <summary>
    /// Finds the engine: <paramref name="configured"/>, then PAR2_EXE, then next to the application, then
    /// tools/par2/&lt;platform&gt;/ of the source tree the application runs from, then PATH.
    /// </summary>
    public static Par2Engine? Locate(string? configured = null)
    {
        foreach (var candidate in Candidates(configured))
            if (!string.IsNullOrEmpty(candidate) && File.Exists(candidate))
                return new Par2Engine(Path.GetFullPath(candidate));
        return null;
    }

    private static IEnumerable<string?> Candidates(string? configured)
    {
        yield return configured;
        yield return Environment.GetEnvironmentVariable("PAR2_EXE");
        yield return Path.Combine(AppContext.BaseDirectory, ExecutableName);
        yield return Path.Combine(AppContext.BaseDirectory, "par2", ExecutableName);
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (!File.Exists(Path.Combine(dir.FullName, "Par2Manager.slnx"))) continue;
            yield return Path.Combine(dir.FullName, "tools", "par2", PlatformFolder, ExecutableName);
            break;
        }
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            if (dir.Length > 0) yield return Path.Combine(dir, ExecutableName);
    }

    /// <summary>Engine version line, e.g. "par2cmdline-turbo version 1.5.0".</summary>
    public async Task<string> VersionAsync(CancellationToken ct = default)
    {
        var (_, output) = await RunAsync(["-V"], null, null, null, ct);
        return output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
    }

    /// <summary>Verifies the set of <paramref name="par2File"/>. Exit code 0 = all files correct.</summary>
    /// <param name="extraFiles">Absolute paths of other files to scan: a member found in one under another name is
    /// reported as a match (<see cref="Par2RunResult.Matches"/>), so renamed files are recognised.</param>
    public Task<Par2RunResult> VerifyAsync(string par2File, string? basePath = null, int? memoryMB = null,
        IProgress<Par2Progress>? progress = null, CancellationToken ct = default, IReadOnlyList<string>? extraFiles = null) =>
        RunParsedAsync(BuildArgs("v", par2File, basePath, memoryMB, extraFiles, renameOnly: false),
            Path.GetDirectoryName(Path.GetFullPath(par2File)), progress, ct);

    /// <summary>
    /// Repairs the set of <paramref name="par2File"/>. The engine keeps a damaged file as "&lt;name&gt;.1" next to the
    /// repaired one (no purge). An extra file that is a perfect copy of a member is renamed back to the member's name;
    /// with extra files the engine runs with -O, so it takes only perfect matches from them and never harvests blocks
    /// from an unrelated file of the same size.
    /// </summary>
    public Task<Par2RunResult> RepairAsync(string par2File, string? basePath = null, int? memoryMB = null,
        IProgress<Par2Progress>? progress = null, CancellationToken ct = default, IReadOnlyList<string>? extraFiles = null) =>
        RunParsedAsync(BuildArgs("r", par2File, basePath, memoryMB, extraFiles, renameOnly: extraFiles is { Count: > 0 }),
            Path.GetDirectoryName(Path.GetFullPath(par2File)), progress, ct);

    /// <summary>Extra files beyond this many characters of command line are left out (Windows allows 32,767).</summary>
    internal const int ExtraFilesMaxChars = 24_000;

    /// <summary>Creates a set. The file list is passed on stdin, so any number of files fits.</summary>
    public async Task<Par2RunResult> CreateAsync(Par2CreateRequest request, IProgress<Par2Progress>? progress = null,
        CancellationToken ct = default)
    {
        var basePath = Path.GetFullPath(request.BasePath);
        foreach (var f in request.Files)
            if (!Path.GetFullPath(f).StartsWith(basePath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                throw new ArgumentException($"{f} is not under the base path {basePath}.", nameof(request));
        if (request.Files.Count == 0) throw new ArgumentException("No files to protect.", nameof(request));

        var args = new List<string> { "c" };
        args.Add(request.RecoveryBlockCount is { } c ? $"-c{c}" : $"-r{request.RedundancyPercent}");
        if (request.BlockCount is { } bc) args.Add($"-b{bc}");
        else if (request.BlockSize is { } bs) args.Add($"-s{bs}");
        if (request.RecoveryFileCount is { } n) args.Add($"-n{n}");
        if (request.UniformRecoveryFiles && request.RecoveryFileCount is not null) args.Add("-u");
        if (request.MemoryMB is { } mem) args.Add($"-m{mem}");
        args.Add($"-B{basePath}");
        // No "--" here: after it, "@" would be taken as a file name. The index path is absolute, so it
        // cannot be mistaken for an option.
        args.Add(Path.GetFullPath(request.Par2Path));
        args.Add("@"); // read the file list from stdin

        var list = string.Join('\n', request.Files.Select(Path.GetFullPath)) + "\n";
        var parser = new Par2OutputParser();
        var sw = Stopwatch.StartNew();
        var (exit, output) = await RunAsync(args, Path.GetDirectoryName(Path.GetFullPath(request.Par2Path)), list,
            line => { if (parser.Feed(line) is { } p) progress?.Report(p); }, ct);
        return parser.Result(exit, output, sw.Elapsed);
    }

    internal static List<string> BuildArgs(string command, string par2File, string? basePath, int? memoryMB,
        IReadOnlyList<string>? extraFiles = null, bool renameOnly = false)
    {
        var args = new List<string> { command };
        if (memoryMB is { } m) args.Add($"-m{m}");
        if (renameOnly) args.Add("-O");
        if (basePath is not null) args.Add($"-B{Path.GetFullPath(basePath)}");
        args.Add("--");
        args.Add(Path.GetFullPath(par2File));
        int chars = 0;
        foreach (var extra in extraFiles ?? [])
        {
            var full = Path.GetFullPath(extra);
            if ((chars += full.Length + 3) > ExtraFilesMaxChars) break;
            args.Add(full);
        }
        return args;
    }

    private async Task<Par2RunResult> RunParsedAsync(List<string> args, string? workDir, IProgress<Par2Progress>? progress,
        CancellationToken ct)
    {
        var parser = new Par2OutputParser();
        var sw = Stopwatch.StartNew();
        var (exit, output) = await RunAsync(args, workDir, null,
            line => { if (parser.Feed(line) is { } p) progress?.Report(p); }, ct);
        return parser.Result(exit, output, sw.Elapsed);
    }

    /// <summary>Runs the engine; output lines are split on '\r' and '\n'. Cancelling kills the process.</summary>
    private async Task<(int ExitCode, string Output)> RunAsync(IEnumerable<string> args, string? workDir, string? stdin,
        Action<string>? onLine, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(ExecutablePath)
        {
            WorkingDirectory = workDir ?? Environment.CurrentDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = stdin is not null,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (stdin is not null) psi.StandardInputEncoding = new UTF8Encoding(false);
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var process = new Process { StartInfo = psi };
        var all = new StringBuilder();
        var gate = new object();
        void Line(string l)
        {
            lock (gate) all.Append(l).Append('\n');
            onLine?.Invoke(l);
        }

        process.Start();
        SetPriority(process);
        using var reg = ct.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
        });

        var outTask = Pump(process.StandardOutput, Line);
        var errTask = Pump(process.StandardError, Line);
        if (stdin is not null)
        {
            await process.StandardInput.WriteAsync(stdin);
            process.StandardInput.Close();
        }
        await Task.WhenAll(outTask, errTask);
        await process.WaitForExitAsync(CancellationToken.None);
        ct.ThrowIfCancellationRequested();
        return (process.ExitCode, all.ToString());
    }

    /// <summary>
    /// Set right after start; the engine's threads inherit it. A process that already exited, or a platform that
    /// refuses (raising priority needs rights, lowering never does), just runs at normal priority.
    /// </summary>
    private void SetPriority(Process process)
    {
        if (Priority == ProcessPriorityClass.Normal) return;
        try { process.PriorityClass = Priority; }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    private static async Task Pump(StreamReader reader, Action<string> onLine)
    {
        var buf = new char[4096];
        var line = new StringBuilder();
        int n;
        while ((n = await reader.ReadAsync(buf)) > 0)
        {
            for (int i = 0; i < n; i++)
            {
                char c = buf[i];
                if (c is '\r' or '\n')
                {
                    if (line.Length > 0) { onLine(line.ToString()); line.Clear(); }
                }
                else line.Append(c);
            }
        }
        if (line.Length > 0) onLine(line.ToString());
    }

    public override string ToString() => ExecutablePath;

    internal static string Format(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);
}
