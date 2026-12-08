using Par2Manager.Core.Engine;

namespace Par2Manager.Core.Tests;

/// <summary>Parser tests on output captured from par2cmdline-turbo 1.5.0; no engine needed.</summary>
[TestClass]
public sealed class Par2OutputParserTests
{
    private static Par2RunResult Parse(string output, int exit)
    {
        var p = new Par2OutputParser();
        foreach (var line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)) p.Feed(line);
        return p.Result(exit, output, TimeSpan.Zero);
    }

    private const string NotRepairable = """
        Loading "set.par2".
        Loading: 8.5%Loading: 100.0%Loaded 8 new packets
        There are 3 recoverable files and 0 other files.
        The block size used was 4096 bytes.

        Verifying source files:

        Target: "b.bin" - missing.
        Opening: "a.bin"
        Scanning: 5.1%Opening: "sub\c.bin"
        Target: "sub\c.bin" - found.
        Scanning: 100.0%Target: "a.bin" - damaged. Found 9 of 10 data blocks.

        Repair is required.
        1 file(s) are missing.
        1 file(s) exist but are damaged.
        1 file(s) are ok.
        You have 19 out of 30 data blocks available.
        You have 3 recovery blocks available.
        Repair is not possible.
        You need 8 more recovery blocks to be able to repair.
        """;

    [TestMethod]
    public void Parses_verify_with_missing_and_damaged_files()
    {
        // Progress fragments arrive glued together on the console; the engine separates them with '\r'.
        var r = Parse(NotRepairable.Replace("%Loading", "%\rLoading").Replace("%Opening", "%\rOpening").Replace("%Target", "%\rTarget"), 2);
        Assert.AreEqual(Par2ExitCode.RepairNotPossible, r.ExitCode);
        Assert.AreEqual(3, r.Files.Count);
        Assert.AreEqual(Par2FileStatus.Missing, r.Files.Single(f => f.Name == "b.bin").Status);
        Assert.AreEqual(Par2FileStatus.Found, r.Files.Single(f => f.Name == "sub/c.bin").Status);
        var a = r.Files.Single(f => f.Name == "a.bin");
        Assert.AreEqual(Par2FileStatus.Damaged, a.Status);
        Assert.AreEqual(9, a.BlocksFound);
        Assert.AreEqual(10, a.BlocksTotal);
        Assert.AreEqual(19, r.DataBlocksAvailable);
        Assert.AreEqual(30, r.DataBlocksTotal);
        Assert.AreEqual(11, r.DamagedBlocks);
        Assert.AreEqual(3, r.RecoveryBlocksAvailable);
        Assert.AreEqual(8, r.RecoveryBlocksShort);
        Assert.IsFalse(r.AllCorrect);
    }

    [TestMethod]
    public void Repair_section_replaces_earlier_verdicts()
    {
        var output = """
            Target: "b.bin" - missing.
            Target: "a.bin" - damaged. Found 9 of 10 data blocks.
            You have 19 out of 30 data blocks available.
            You have 15 recovery blocks available.
            Repair is possible.
            Verifying repaired files:
            Target: "b.bin" - found.
            Target: "a.bin" - found.
            Repair complete.
            """;
        var r = Parse(output, 0);
        Assert.IsTrue(r.RepairComplete);
        Assert.IsTrue(r.Files.All(f => f.Status == Par2FileStatus.Found));
        Assert.IsTrue(r.AllCorrect);
    }

    [TestMethod]
    public void Reports_progress()
    {
        var p = new Par2OutputParser();
        Assert.AreEqual(new Par2Progress("Scanning", 42.5), p.Feed("Scanning: 42.5%"));
        Assert.IsNull(p.Feed("Target: \"x\" - found."));
    }
}

/// <summary>Create, verify, damage and repair with the real engine.</summary>
[TestClass]
public sealed class Par2EngineTests
{
    private static Par2Engine? _engine;
    private string _dir = null!;

    [ClassInitialize]
    public static void Setup(TestContext _)
    {
        _engine = Par2Engine.Locate();
        if (_engine is null) Assert.Inconclusive("par2 not found: run tools/build-par2.* or set PAR2_EXE.");
    }

    [TestInitialize]
    public void Init()
    {
        _dir = Path.Combine(Path.GetTempPath(), "par2manager-eng-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(_dir, "sub"));
        var rnd = new Random(7);
        foreach (var name in new[] { "a.bin", "café.bin", "sub/c.bin" })
        {
            var b = new byte[40_000];
            rnd.NextBytes(b);
            File.WriteAllBytes(Path.Combine(_dir, name), b);
        }
    }

    [TestCleanup]
    public void Clean() => Directory.Delete(_dir, recursive: true);

    private string P(string rel) => Path.Combine(_dir, rel.Replace('/', Path.DirectorySeparatorChar));

    private async Task<string> CreateSet(int redundancy)
    {
        var par2 = P("set.par2");
        var result = await _engine!.CreateAsync(new Par2CreateRequest
        {
            Par2Path = par2,
            BasePath = _dir,
            Files = [P("a.bin"), P("café.bin"), P("sub/c.bin")],
            RedundancyPercent = redundancy,
            BlockSize = 4096,
            RecoveryFileCount = 2,
            MemoryMB = 64,
        });
        Assert.AreEqual(Par2ExitCode.Success, result.ExitCode, result.Output);
        Assert.IsTrue(File.Exists(par2));
        return par2;
    }

    [TestMethod]
    public async Task Created_set_verifies_and_is_indexed_as_multi_folder()
    {
        var par2 = await CreateSet(10);
        var v = await _engine!.VerifyAsync(par2);
        Assert.IsTrue(v.AllCorrect, v.Output);
        CollectionAssert.AreEquivalent(new[] { "a.bin", "café.bin", "sub/c.bin" }, v.Files.Select(f => f.Name).ToArray());

        var index = Indexing.RootIndexer.Index(_dir);
        var set = index.Sets.Single();
        Assert.AreEqual(Indexing.SetStrategy.MultiFolder, set.Strategy);
        Assert.IsTrue(set.Members.All(m => m.Status == Indexing.MemberStatus.Covered));
    }

    [TestMethod]
    public async Task Damage_is_reported_and_repaired_keeping_the_original()
    {
        var par2 = await CreateSet(50);
        using (var fs = File.OpenWrite(P("a.bin"))) { fs.Position = 5000; fs.Write(new byte[200]); }
        File.Delete(P("café.bin"));

        var progress = new List<Par2Progress>();
        var v = await _engine!.VerifyAsync(par2, progress: new SyncProgress(progress));
        Assert.AreEqual(Par2ExitCode.RepairPossible, v.ExitCode, v.Output);
        Assert.AreEqual(Par2FileStatus.Damaged, v.Files.Single(f => f.Name == "a.bin").Status);
        Assert.AreEqual(Par2FileStatus.Missing, v.Files.Single(f => f.Name == "café.bin").Status);
        Assert.IsTrue(v.DamagedBlocks > 0);
        Assert.IsTrue(progress.Count > 0);

        var r = await _engine.RepairAsync(par2);
        Assert.AreEqual(Par2ExitCode.Success, r.ExitCode, r.Output);
        Assert.IsTrue(r.RepairComplete);
        Assert.IsTrue(File.Exists(P("a.bin.1")), "damaged original kept");
        Assert.IsTrue((await _engine.VerifyAsync(par2)).AllCorrect);
    }

    [TestMethod]
    public async Task Not_repairable_reports_how_many_blocks_short()
    {
        var par2 = await CreateSet(5);
        File.Delete(P("a.bin"));
        File.Delete(P("café.bin"));
        var v = await _engine!.VerifyAsync(par2);
        Assert.AreEqual(Par2ExitCode.RepairNotPossible, v.ExitCode, v.Output);
        Assert.IsTrue(v.RecoveryBlocksShort > 0);
    }

    [TestMethod]
    public async Task Version_is_reported() =>
        StringAssert.Contains(await _engine!.VersionAsync(), "par2cmdline");

    /// <summary>Progress&lt;T&gt; posts to the thread pool; tests need the reports synchronously.</summary>
    private sealed class SyncProgress(List<Par2Progress> sink) : IProgress<Par2Progress>
    {
        public void Report(Par2Progress value) { lock (sink) sink.Add(value); }
    }
}

[TestClass]
public sealed class Par2EnginePriorityTests
{
    [TestMethod]
    public async Task Engine_processes_run_at_low_priority()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Checked through nice on Linux; Windows uses the same API.");
            return; // for the platform analyser: SetUnixFileMode below runs on Linux only
        }
        // A stand-in engine that reports its own nice value once the priority has been applied.
        var dir = Directory.CreateTempSubdirectory("catalog-nice-").FullName;
        try
        {
            var script = Path.Combine(dir, "par2");
            File.WriteAllText(script, "#!/bin/sh\nsleep 0.3\nps -o ni= -p $$\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            Assert.AreEqual("19", await new Par2Engine(script).VersionAsync());
            Assert.AreEqual("0", await new Par2Engine(script) { Priority = System.Diagnostics.ProcessPriorityClass.Normal }.VersionAsync());
        }
        finally { Directory.Delete(dir, true); }
    }
}
