using System.Diagnostics;

namespace Par2Ide.Core.Tests.Fixtures;

/// <summary>
/// Builds a small temporary root (well under 1 MB) with every layout and problem the indexer
/// must handle, using the par2 executable. Content is deterministic; par2 output is not
/// (recovery set IDs depend on it, so tests never assert on IDs).
/// Set PAR2_EXE to point at par2 / par2.exe, otherwise it is looked up on PATH.
/// </summary>
public sealed class FixtureRoot : IDisposable
{
    public string Path { get; }
    private readonly string _par2;
    private readonly Random _random = new(20261205);

    private FixtureRoot(string par2)
    {
        _par2 = par2;
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "par2ide-fx-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path);
    }

    /// <summary>The par2 executable, or null when none is installed.</summary>
    /// <summary>
    /// PAR2_EXE, then the engine built from external/ (tools/par2/&lt;platform&gt;/), then PATH.
    /// par2cmdline syntax only; MultiPar's par2j uses different arguments.
    /// </summary>
    public static string? FindPar2()
    {
        var env = Environment.GetEnvironmentVariable("PAR2_EXE");
        if (!string.IsNullOrEmpty(env) && File.Exists(env)) return env;
        string name = OperatingSystem.IsWindows() ? "par2.exe" : "par2";

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (!File.Exists(System.IO.Path.Combine(dir.FullName, "Par2Ide.slnx"))) continue;
            var built = System.IO.Path.Combine(dir.FullName, "tools", "par2", PlatformFolder(), name);
            if (File.Exists(built)) return built;
            break;
        }

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(System.IO.Path.PathSeparator))
        {
            if (dir.Length == 0) continue;
            var candidate = System.IO.Path.Combine(dir, name);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    /// <summary>Folder name used by tools/build-par2.*: win-x64, linux-arm64, ...</summary>
    public static string PlatformFolder()
    {
        string os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
        string arch = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture switch
        {
            System.Runtime.InteropServices.Architecture.X64 => "x64",
            System.Runtime.InteropServices.Architecture.Arm64 => "arm64",
            var a => a.ToString().ToLowerInvariant(),
        };
        return $"{os}-{arch}";
    }

    public static FixtureRoot Create(string par2)
    {
        var fx = new FixtureRoot(par2);
        fx.Build();
        return fx;
    }

    private void Build()
    {
        // 1. per file
        Blob("video/movie.bin", 200_000);
        Par2("video", "movie.bin.par2", "movie.bin");

        // 2. per folder, plus an overlapping per-file set on a.jpg
        foreach (var f in new[] { "a", "b", "c", "d", "e" }) Blob($"photos/{f}.jpg", 20_000);
        Par2("photos", "photos.par2", "a.jpg", "b.jpg", "c.jpg", "d.jpg", "e.jpg");
        Par2("photos", "a.jpg.par2", "a.jpg");

        // 3. multi-folder: names carry subfolder paths
        Blob("music/A/x.mp3", 30_000);
        Blob("music/B/y.mp3", 30_000);
        Blob("music/B/z.mp3", 30_000);
        Par2("music", "music.par2", "A/x.mp3", "B/y.mp3", "B/z.mp3");

        // 4. par2 stored below the folder its names are relative to (par2cmdline -B)
        Blob("docs/a.txt", 5_000);
        Blob("docs/b.txt", 5_000);
        Directory.CreateDirectory(Full("docs/parity"));
        Run("docs", "create", "-q", "-q", "-s4096", "-r10", "-n1", "-B", Full("docs"), "parity/docs.par2", "a.txt", "b.txt");

        // 5. non-ASCII names
        Blob("ünïcode/café.txt", 4_000);
        Blob("ünïcode/日本.txt", 4_000);
        Par2("ünïcode", "set.par2", "café.txt", "日本.txt");

        // 6. missing member
        Blob("gone/keep.dat", 8_000);
        Blob("gone/lost.dat", 8_000);
        Par2("gone", "gone.par2", "keep.dat", "lost.dat");
        File.Delete(Full("gone/lost.dat"));

        // 7. changed: size differs / same size but modified after the set
        Blob("changed/grown.dat", 8_000);
        Blob("changed/touched.dat", 8_000);
        Par2("changed", "grown.dat.par2", "grown.dat");
        Par2("changed", "touched.dat.par2", "touched.dat");
        var old = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        foreach (var p in Directory.GetFiles(Full("changed"), "*.par2")) File.SetLastWriteTimeUtc(p, old);
        using (var s = File.Open(Full("changed/grown.dat"), FileMode.Append)) s.Write(Bytes(10));
        File.WriteAllBytes(Full("changed/touched.dat"), Bytes(8_000));

        // 8. orphan: all data deleted
        Blob("orphan/old.bin", 6_000);
        Par2("orphan", "old.bin.par2", "old.bin");
        File.Delete(Full("orphan/old.bin"));

        // 9. not covered, and an excluded file
        Blob("loose/new.bin", 3_000);
        Blob("loose/Thumbs.db", 100);

        // 10. damaged index file; the volume carries copies of the critical packets
        Blob("damaged/data.bin", 40_000);
        Par2("damaged", "data.bin.par2", "data.bin");
        using (var s = File.Open(Full("damaged/data.bin.par2"), FileMode.Open, FileAccess.Write))
        {
            s.Position = 100;
            s.Write("XXXXXXXXXXXXXXXX"u8);
        }

        // 11. a catalog folder that must never be walked
        Blob(".paride/root.json", 10);
    }

    private void Blob(string rel, int size)
    {
        var full = Full(rel);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, Bytes(size));
    }

    private byte[] Bytes(int n)
    {
        var b = new byte[n];
        _random.NextBytes(b);
        return b;
    }

    private void Par2(string dir, string par2Name, params string[] files) =>
        Run(dir, ["create", "-q", "-q", "-s4096", "-r10", "-n1", par2Name, .. files]);

    private void Run(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo(_par2)
        {
            WorkingDirectory = Full(dir),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        string err = p.StandardError.ReadToEnd();
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0)
            throw new InvalidOperationException($"par2 {string.Join(' ', args)} failed ({p.ExitCode}): {err}");
    }

    public string Full(string rel) => System.IO.Path.Combine(Path, rel.Replace('/', System.IO.Path.DirectorySeparatorChar));

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); } catch (IOException) { }
    }
}
