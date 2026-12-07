# Par2 Manager

Desktop tool (Windows, Debian) to index, inspect and create PAR2 parity sets under a root folder.
Specification and design notes: [doc/](doc/README.md).

## Layout

| Path | What |
| --- | --- |
| `src/Par2Manager.Core` | PAR2 packet reader, root indexer, coverage tree. No package dependencies. |
| `src/Par2Manager.Catalog.Sqlite` | SQLite catalog store (`Microsoft.Data.Sqlite`). |
| `src/Par2Manager.App` | Avalonia desktop app (`Par2Manager.exe`, engine copied to `par2/`) |
| `src/Par2Manager.Cli` | `par2manager index <root> [--sets] [--files]`, `par2manager config <root> [--media hdd\|ssd\|network] [--verify-days N]` |
| `tests/Par2Manager.Core.Tests` | MSTest. Integration tests build a small fixture root (< 1 MB) with par2. |
| `tests/Par2Manager.Catalog.Sqlite.Tests` | SQLite store and recovery tests. |
| `tests/fixtures/make-fixtures.sh` | Same fixture root from bash, for manual runs. |
| `tools/make-demo.cs` | Builds a demo root for trying the app (see below). |

## Build and test

```
dotnet build
dotnet test
dotnet run --project src/Par2Manager.Cli -- index E:\ --sets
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

`tools/make-demo.cs` builds a small root (about 20 MB, 2–3 seconds) for trying the app. It needs the .NET 10 SDK and
the built engine (`tools/build-par2.*`, or `PAR2_EXE`). Run it from the repository folder:

```
dotnet run tools/make-demo.cs                       # into <temp>/par2manager-demo (%TEMP% on Windows, /tmp on Linux)
dotnet run tools/make-demo.cs -- D:\demo            # into another folder
dotnet run tools/make-demo.cs -- --force            # rebuild: resets damage, deletions and verify history
dotnet run tools/make-demo.cs -- D:\demo --force    # both
```

The `--` separates the script's arguments from dotnet's. The first run takes longer while dotnet compiles the script.
Then open the folder in the app, or `dotnet run --project src/Par2Manager.Cli -- index <folder>`.

The script only replaces a folder that holds its hidden marker file (`.par2manager-demo`), so `--force` cannot wipe
anything else; an existing folder without the marker is refused. Rebuild with `--force` after trying repair or
*Protect all unprotected* on it.

| Folder | Shows |
| --- | --- |
| `Photos/2016` | damaged, not repairable (more bad blocks than recovery blocks) |
| `Photos/2017` | damaged, repairable |
| `Photos/2018` | intact, checked 3 weeks ago |
| `Photos/2019` | verify overdue, checked 7 months ago |
| `Music` | never verified; one set over two album folders, non-ASCII names |
| `Videos` | per-file sets: one intact, one changed after its parity was made |
| `Documents` | one file gone, one new file without parity |
| `Disk images` | no parity |
| `Projects` | ~300 small files without parity, for the create planner |

`Thumbs.db`, `desktop.ini` and empty files are included to show they are ignored. Verify dates in the past come
from a real verify that passed; only the recorded date is set back.

Without NuGet access, `dotnet build src/Par2Manager.Cli -p:NoSqlite=true` builds the CLI with an in-memory catalog.

## .par2manager folder

| File | Purpose |
| --- | --- |
| `root.json` | root ID, media type, thresholds, redundancy, verify interval |
| `catalog.db` | SQLite: sets, covered files, scanned files, verify history (WAL locally, DELETE + exclusive lock on network) |
| `catalog.db.bak` | refreshed when a session closes with a healthy catalog |
| `events.jsonl` | append-only log; verify history is replayed from it when the catalog is lost or damaged |

If the root is not writable, the catalog goes to local app data (`Par2Manager/roots/<hash>`).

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
- [x] Catalog in `.par2manager/`: root.json, SQLite, backup, events.jsonl, recovery from backup or log
- [x] Health per file and folder; relative dates
- [x] Media detection: Windows (seek penalty), Linux (rotational), network
- [x] Engine adapter, verify / repair / create services, auto planner, CLI
- [x] Desktop app: tree with health, detail pane, verify / repair / create with plan preview
- [ ] Incremental re-index (cache parsed par2 files by size + mtime)
- [ ] Repair screen with block map; scheduled verification; several roots

## Licences

Par2 Manager's own licence is still to be chosen (likely MIT); until a `LICENSE` file is added, all rights are reserved.
The components it uses are listed, with their licence texts, in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md):
all permissive (MIT, BSD, Apache-2.0, OFL for the Inter font, public domain), except the par2 engine,
par2cmdline-turbo, which is GPL-2.0-or-later and runs as a separate program. Builds put `THIRD-PARTY-NOTICES.md` next
to the app and the longer upstream notice files in `licenses/`.
