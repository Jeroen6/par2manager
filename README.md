# Par2 IDE

Desktop tool (Windows, Debian) to index, inspect and create PAR2 parity sets under a root folder.
Spec: (link removed)

## Layout

| Path | What |
| --- | --- |
| `src/Par2Ide.Core` | PAR2 packet reader, root indexer, coverage tree. No package dependencies. |
| `src/Par2Ide.Catalog.Sqlite` | SQLite catalog store (`Microsoft.Data.Sqlite`). |
| `src/Par2Ide.App` | Avalonia desktop app (`Par2Ide.exe`, engine copied to `par2/`) |
| `src/Par2Ide.Cli` | `par2ide index <root> [--sets] [--files]`, `par2ide config <root> [--media hdd\|ssd\|network] [--verify-days N]` |
| `tests/Par2Ide.Core.Tests` | MSTest. Integration tests build a small fixture root (< 1 MB) with par2. |
| `tests/Par2Ide.Catalog.Sqlite.Tests` | SQLite store and recovery tests. |
| `tests/fixtures/make-fixtures.sh` | Same fixture root from bash, for manual runs. |
| `tools/make-demo.cs` | Builds a demo root for trying the app (see below). |

## Build and test

```
dotnet build
dotnet test
dotnet run --project src/Par2Ide.Cli -- index E:\ --sets
```

The PAR2 engine is [par2cmdline-turbo](https://github.com/animetosho/par2cmdline-turbo), vendored as a git subtree in
`external/par2cmdline-turbo` (see `external/README.md`). Building the test project also builds the engine into
`tools/par2/<platform>/par2[.exe]` (git-ignored); the script returns at once when the binary is current.
Run it by hand with `tools/build-par2.ps1` (Windows) or `tools/build-par2.sh` (Linux), `-Force` / `--force` to rebuild.

| Platform | Needs |
| --- | --- |
| Windows | Visual Studio 2026 or Build Tools with "Desktop development with C++" (toolset v145) |
| Debian / Ubuntu | `sudo apt install build-essential autoconf automake` |

Integration tests look for the engine in `PAR2_EXE`, then `tools/par2/<platform>/`, then `PATH`; without one they are
reported inconclusive. `-p:SkipPar2Build=true` skips the engine build.

## Demo root

```
dotnet run tools/make-demo.cs                     # <temp>/par2ide-demo
dotnet run tools/make-demo.cs -- D:\demo --force  # elsewhere, replacing an earlier demo
```

About 20 MB, a few seconds: every health state (damaged repairable and not, gone, changed, overdue, never verified,
intact, no parity), per-file, folder and multi-folder sets, non-ASCII names, excluded files and ~300 small
unprotected files for the planner. Verify history is backdated so the tree shows a spread of dates.

Without NuGet access, `dotnet build src/Par2Ide.Cli -p:NoSqlite=true` builds the CLI with an in-memory catalog.

## .paride folder

| File | Purpose |
| --- | --- |
| `root.json` | root ID, media type, thresholds, redundancy, verify interval |
| `catalog.db` | SQLite: sets, covered files, scanned files, verify history (WAL locally, DELETE + exclusive lock on network) |
| `catalog.db.bak` | refreshed when a session closes with a healthy catalog |
| `events.jsonl` | append-only log; verify history is replayed from it when the catalog is lost or damaged |

If the root is not writable, the catalog goes to local app data (`Par2Ide/roots/<hash>`).

## Health

| State | Meaning |
| --- | --- |
| intact | verified OK within the interval (default 90 days) |
| dirty | changed since its parity was made, never verified, or verify overdue |
| missing parity | no set covers the file |
| damaged | last verify listed the file as damaged, or a set names it and it is gone |

Folders show the worst state below them (damaged > missing parity > dirty > intact).

## Status

- [x] Packet reader: Main, FileDesc, Creator, UniFileN; recovery slices skipped; damaged packets skipped by resync
- [x] Indexer: groups sets by recovery set ID, finds base path (also `-B` sets), per file / per folder / multi-folder
- [x] Status per member: covered, missing, size mismatch, modified after set; orphans, overlap, excluded names
- [x] Catalog in `.paride/`: root.json, SQLite, backup, events.jsonl, recovery from backup or log
- [x] Health per file and folder; relative dates
- [x] Media detection: Windows (seek penalty), Linux (rotational), network
- [x] Engine adapter, verify / repair / create services, auto planner, CLI
- [x] Desktop app: tree with health, detail pane, verify / repair / create with plan preview
- [ ] Incremental re-index (cache parsed par2 files by size + mtime)
- [ ] Repair screen with block map; scheduled verification; several roots
