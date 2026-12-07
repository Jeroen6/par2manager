#!/usr/bin/env dotnet
// Builds a small demonstration root for Par2 Manager that shows every health state, every set layout and the planner.
//
//   dotnet run tools/make-demo.cs                      → <temp>/par2manager-demo
//   dotnet run tools/make-demo.cs -- D:\demo           → another folder
//   dotnet run tools/make-demo.cs -- D:\demo --force   → replace an earlier demo there
//
// About 20 MB of generated files; it takes a few seconds. Needs the engine built (tools/build-par2.*) or PAR2_EXE.
// An existing folder is only replaced when it holds the marker file this script writes, so --force cannot wipe
// anything else.
//
// What it shows (doc/spec.md, Health):
//   Photos/2016   folder set, heavily damaged          → damaged, not repairable
//   Photos/2017   folder set, one photo damaged        → damaged, repairable
//   Photos/2018   folder set, verified 3 weeks ago     → intact
//   Photos/2019   folder set, verified 7 months ago    → verify overdue
//   Music         one set over two album folders       → never verified (multi-folder set, non-ASCII names)
//   Videos        per-file sets: one intact, one edited after its parity was made → intact / changed
//   Documents     folder set, one file deleted, one new file → file gone / no parity
//   Disk images   one file, no parity                  → no parity
//   Projects      ~300 small files in nested folders, no parity → what "Protect all" turns into folder sets
//   Thumbs.db, desktop.ini, empty files               → excluded, never counted
//
// Verify dates in the past are written to the catalog after a real verify of the set (the engine has to report it
// OK); only the date is set back, so the tree shows "3 weeks ago" or "7 months ago" instead of "today".

#:property PublishAot=false
#:project ../src/Par2Manager.Core/Par2Manager.Core.csproj
#:project ../src/Par2Manager.Catalog.Sqlite/Par2Manager.Catalog.Sqlite.csproj

using System.Runtime.CompilerServices;
using Par2Manager.Catalog.Sqlite;
using Par2Manager.Core.Catalog;
using Par2Manager.Core.Engine;
using Par2Manager.Core.Indexing;
using Par2Manager.Core.Operations;

const string Marker = ".par2manager-demo";
const int KB = 1024, MB = 1024 * 1024;

var positional = args.Where(a => !a.StartsWith("--")).ToList();
bool force = args.Contains("--force");
var root = Path.GetFullPath(positional.FirstOrDefault() ?? Path.Combine(Path.GetTempPath(), "par2manager-demo"));

var engine = Par2Engine.Locate(Path.Combine(RepoRoot(), "tools", "par2", Par2Engine.PlatformFolder, Par2Engine.ExecutableName));
if (engine is null)
{
    Console.Error.WriteLine("par2 not found: run tools/build-par2.ps1 (Windows) or tools/build-par2.sh (Linux), or set PAR2_EXE.");
    return 2;
}

if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any())
{
    // .par2ide-demo: the marker before the program was renamed from Par2 IDE.
    if (!File.Exists(Path.Combine(root, Marker)) && !File.Exists(Path.Combine(root, ".par2ide-demo")))
    {
        Console.Error.WriteLine($"{root} exists and is not a demo root made by this script; choose another folder.");
        return 2;
    }
    if (!force)
    {
        Console.Error.WriteLine($"{root} already holds a demo; add --force to replace it.");
        return 2;
    }
    Directory.Delete(root, recursive: true);
}
Directory.CreateDirectory(root);
File.WriteAllText(Path.Combine(root, Marker), "Made by tools/make-demo.cs; safe to delete.\n");
if (OperatingSystem.IsWindows()) File.SetAttributes(Path.Combine(root, Marker), FileAttributes.Hidden);

var now = DateTime.UtcNow;
var rng = new Random(2041); // same bytes every run
var sw = System.Diagnostics.Stopwatch.StartNew();
Console.WriteLine($"Demo root  {root}");
Console.WriteLine($"Engine     {engine.ExecutablePath}");

// ---- data -----------------------------------------------------------------------------------------------------
string[] Photos(string folder, int count, DateTime taken) =>
    Enumerable.Range(1, count)
        .Select(i => Write($"Photos/{folder}/IMG_{folder[^2..]}{i:000}.jpg", rng.Next(40, 140) * KB, taken.AddHours(i)))
        .ToArray();

var p2016 = Photos("2016", 8, now.AddYears(-10));
var p2017 = Photos("2017", 12, now.AddYears(-9));
var p2018 = Photos("2018", 10, now.AddYears(-8));
var p2019 = Photos("2019", 10, now.AddYears(-7));
Write("Photos/2018/Thumbs.db", 6 * KB, now.AddYears(-8));
Write("Photos/2019/desktop.ini", 120, now.AddYears(-7));

var music = new[]
{
    Write("Music/Album A/01 Opening.flac", 420 * KB, now.AddYears(-6)),
    Write("Music/Album A/02 Interlude.flac", 260 * KB, now.AddYears(-6)),
    Write("Music/Album A/03 Finale.flac", 510 * KB, now.AddYears(-6)),
    Write("Music/Album B – Café/01 Señorita.mp3", 180 * KB, now.AddYears(-6)),
    Write("Music/Album B – Café/02 Ærø.mp3", 210 * KB, now.AddYears(-6)),
    Write("Music/Album B – Café/cover.jpg", 60 * KB, now.AddYears(-6)),
};

var holiday = Write("Videos/Holiday 2021.mkv", 6 * MB, now.AddYears(-5));
var wedding = Write("Videos/Wedding.mkv", 4 * MB, now.AddYears(-4));

var docs = new[]
{
    Write("Documents/taxes-2022.pdf", 90 * KB, now.AddYears(-3)),
    Write("Documents/contract.pdf", 140 * KB, now.AddYears(-3)),
    Write("Documents/letter.docx", 35 * KB, now.AddYears(-3)),
    Write("Documents/old-scan.pdf", 220 * KB, now.AddYears(-3)),
};

Write("Disk images/backup.img", 2 * MB, now.AddMonths(-2));

for (int p = 1; p <= 3; p++)
    for (int d = 1; d <= 4; d++)
        for (int f = 1; f <= 25; f++)
            Write($"Projects/project-{p}/src/module-{d}/file{f:00}.cs", rng.Next(1, 9) * KB, now.AddDays(-30 - p));
Write("Projects/project-1/.keep", 0, now.AddDays(-31));
Write("Projects/project-2/notes.txt", 0, now.AddDays(-32));

// ---- parity ---------------------------------------------------------------------------------------------------
await Folder("Photos/2016/2016.par2", p2016, redundancy: 5, made: now.AddYears(-10).AddDays(2));
await Folder("Photos/2017/2017.par2", p2017, redundancy: 10, made: now.AddYears(-9).AddDays(2));
await Folder("Photos/2018/2018.par2", p2018, redundancy: 10, made: now.AddYears(-8).AddDays(2));
await Folder("Photos/2019/2019.par2", p2019, redundancy: 10, made: now.AddYears(-7).AddDays(2));
await Create("Music/Music.par2", "Music", music, 10, blockSize: 16 * KB, made: now.AddYears(-6).AddDays(1));
await Create("Videos/Holiday 2021.mkv.par2", "Videos", [holiday], 5, blockSize: 64 * KB, made: now.AddYears(-5).AddDays(1));
await Create("Videos/Wedding.mkv.par2", "Videos", [wedding], 5, blockSize: 64 * KB, made: now.AddYears(-4).AddDays(1));
await Folder("Documents/Documents.par2", docs, redundancy: 15, made: now.AddYears(-3).AddDays(1));

// ---- history: verifies that went fine, dated in the past -------------------------------------------------------
var factory = new SqliteCatalogStoreFactory();
using (var catalog = CatalogFolder.Open(root, factory))
{
    var index = catalog.Index();
    await VerifiedOk(catalog, index, "Photos/2016/2016.par2", now.AddMonths(-14));
    await VerifiedOk(catalog, index, "Photos/2017/2017.par2", now.AddMonths(-11));
    await VerifiedOk(catalog, index, "Photos/2018/2018.par2", now.AddDays(-21));
    await VerifiedOk(catalog, index, "Photos/2019/2019.par2", now.AddMonths(-7));
    await VerifiedOk(catalog, index, "Videos/Holiday 2021.mkv.par2", now.AddDays(-9));
    await VerifiedOk(catalog, index, "Videos/Wedding.mkv.par2", now.AddYears(-1));
    await VerifiedOk(catalog, index, "Documents/Documents.par2", now.AddDays(-40));
}

// ---- what happened since ---------------------------------------------------------------------------------------
// Bitrot: a few bytes in one photo of 2017 (repairable), a large stretch of two photos of 2016 (not repairable).
Corrupt(p2017[4], offset: 20 * KB, length: 3 * KB);
Corrupt(p2016[1], offset: 4 * KB, length: 30 * KB);
Corrupt(p2016[5], offset: 2 * KB, length: 30 * KB);
// An edit: the wedding video was re-exported after its parity was made (same size, newer date).
Overwrite(wedding, offset: MB, length: 64 * KB, when: now.AddMonths(-3));
// A deleted file and a new one without parity.
File.Delete(Abs(docs[3]));
Write("Documents/scan-new.pdf", 75 * KB, now.AddDays(-5));

// ---- today's verify finds the bitrot ---------------------------------------------------------------------------
using (var catalog = CatalogFolder.Open(root, factory))
{
    var index = catalog.Index();
    var service = new VerifyService(catalog, engine);
    foreach (var par2 in new[] { "Photos/2016/2016.par2", "Photos/2017/2017.par2" })
    {
        var run = await service.VerifySetAsync(index.Sets.Single(s => s.Par2Files[0] == par2));
        Console.WriteLine($"Verified   {par2}: {run.Record.Outcome}, {run.Record.DamagedBlocks} bad block(s), " +
                          $"{run.Record.RecoveryBlocksAvailable} recovery block(s)");
    }
    catalog.Index(); // store the final index so the app opens on a current catalog

    var tree = CoverageTree.Build(catalog.Index(), catalog.HealthContext());
    Console.WriteLine();
    Console.WriteLine($"Done in {sw.Elapsed.TotalSeconds:0.0} s: {tree.FileCount} files, {tree.SetCount} sets, " +
                      $"{Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length) / (double)MB:0.0} MB.");
    foreach (var (name, folder) in tree.Folders.OrderBy(kv => kv.Key))
        Console.WriteLine($"  {folder.Health,-10} {name}");
}
return 0;

// ---- helpers ---------------------------------------------------------------------------------------------------
string Abs(string rel) => Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));

string Write(string rel, int size, DateTime modifiedUtc)
{
    var path = Abs(rel);
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    var bytes = new byte[size];
    rng.NextBytes(bytes);
    File.WriteAllBytes(path, bytes);
    File.SetLastWriteTimeUtc(path, modifiedUtc);
    return rel;
}

void Corrupt(string rel, int offset, int length)
{
    var path = Abs(rel);
    var stamp = File.GetLastWriteTimeUtc(path);
    using (var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite))
    {
        fs.Position = offset;
        var junk = new byte[length];
        rng.NextBytes(junk);
        fs.Write(junk);
    }
    File.SetLastWriteTimeUtc(path, stamp); // bitrot does not touch the modification time
}

void Overwrite(string rel, int offset, int length, DateTime when)
{
    Corrupt(rel, offset, length);
    File.SetLastWriteTimeUtc(Abs(rel), when);
}

Task Folder(string par2Rel, string[] files, int redundancy, DateTime made) =>
    Create(par2Rel, Path.GetDirectoryName(par2Rel)!, files, redundancy, blockSize: 4 * KB, made);

async Task Create(string par2Rel, string baseRel, string[] files, int redundancy, int blockSize, DateTime made)
{
    var r = await engine.CreateAsync(new Par2CreateRequest
    {
        Par2Path = Abs(par2Rel),
        BasePath = Abs(baseRel),
        Files = files.Select(Abs).ToList(),
        RedundancyPercent = redundancy,
        BlockSize = blockSize,
        RecoveryFileCount = 2,
    });
    if (r.ExitCode != Par2ExitCode.Success)
        throw new InvalidOperationException($"par2 create {par2Rel} failed ({r.ExitCode}):\n{r.Output}");
    // The set's "made" date is the date of its par2 files.
    var stem = Path.GetFileNameWithoutExtension(Abs(par2Rel));
    foreach (var p in Directory.EnumerateFiles(Path.GetDirectoryName(Abs(par2Rel))!, stem + "*.par2"))
        File.SetLastWriteTimeUtc(p, made);
    Console.WriteLine($"Created    {par2Rel} ({files.Length} file(s), {redundancy}%)");
}

async Task VerifiedOk(CatalogFolder catalog, RootIndex index, string par2Rel, DateTime whenUtc)
{
    var set = index.Sets.Single(s => s.Par2Files[0] == par2Rel);
    var r = await engine.VerifyAsync(Abs(par2Rel), Abs(set.BasePath));
    if (r.ExitCode != Par2ExitCode.Success)
        throw new InvalidOperationException($"par2 verify {par2Rel} failed ({r.ExitCode}):\n{r.Output}");
    catalog.RecordVerify(new VerifyRecord(set.RecoverySetId, whenUtc.AddMinutes(-1), whenUtc, VerifyOutcome.Ok, 0,
        set.RecoveryBlocks, []), par2Rel);
}

static string RepoRoot([CallerFilePath] string script = "") => Path.GetDirectoryName(Path.GetDirectoryName(script)!)!;
