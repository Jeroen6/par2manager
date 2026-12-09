# Par2 Manager architecture

## Projects

| Project | Role | Depends on |
| --- | --- | --- |
| `src/Par2Manager.Core` | PAR2 packet reader, root indexer, coverage tree and health, `.par2manager` folder (config, event log, catalog interface), engine adapter, create planner, verify / repair / create services | .NET only |
| `src/Par2Manager.Catalog.Sqlite` | SQLite catalog store | Core, Microsoft.Data.Sqlite |
| `src/Par2Manager.Cli` | `par2manager` command line | Core, Catalog.Sqlite |
| `src/Par2Manager.App` | Avalonia 12 desktop app; engine copied to `par2/` next to it | Core, Catalog.Sqlite |
| `tests/Par2Manager.Core.Tests` | unit and integration tests | Core |
| `tests/Par2Manager.Catalog.Sqlite.Tests` | SQLite store and recovery tests | Catalog.Sqlite |
| `external/par2cmdline-turbo` | PAR2 engine source, git subtree | — |

Target: .NET 10. Core has no package dependencies, so it builds and tests anywhere.

## Engine

- **par2cmdline-turbo**, vendored as a squashed git subtree in `external/par2cmdline-turbo`
  (see `external/README.md`). Same command line and file format as par2cmdline, much faster create.
- Built from source by `tools/build-par2.ps1` (MSBuild, VS 2026, toolset v145 forced for all projects) and
  `tools/build-par2.sh` (autotools) into `tools/par2/<platform>/par2[.exe]`, from a copy of the source under
  `tools/par2/obj`. A build is skipped when the binary was built from the current subtree tree ID.
- `tools/par2.targets` runs the build before dependent projects build.
- The app runs the engine as a separate process: no linking, GPL-2.0 obligations limited to shipping its licence and
  source with the binary.
- Lookup order: configured path, `PAR2_EXE`, `tools/par2/<platform>/` next to the repo or the app, `PATH`.

## Engine adapter

`Par2Engine` runs the engine and parses its output (`Par2OutputParser`): per-file verdicts (found, missing, damaged
with block counts), data and recovery block totals, blocks short, "Repair complete", and progress lines
(`Scanning: 42.5%`) split on CR and LF. Exit codes follow par2cmdline: 0 success, 1 repair possible, 2 repair not
possible, 3 bad arguments, 4 insufficient critical data, 5 repair failed, 6 I/O error, 7 logic error, 8 out of memory.

## Operations

| Service | Does |
| --- | --- |
| `VerifyService` | verifies a set or every set under a path; records verify rows and log lines |
| `RepairService` | repairs a set; renames backups to `.damaged`, restores mtimes; logs repaired + verify |
| `CreatePlanner` | plans sets for uncovered files (auto, per file, per folder), regroups on toggle |
| `CreateService` | writes a plan's sets, refuses stale plans, logs created events |

The CLI (`par2manager index | verify | repair | plan | create | config`) is a thin layer over these.

## Indexing

`RootIndexer` walks the root (no links, `.par2manager` skipped), reads every `*.par2` with `Par2FileReader`, groups sets by
recovery set ID, resolves names against the best base folder and classifies the set. Data files are never read.
`CoverageTree` turns the index plus verify history (`HealthContext`) into a folder tree with health and roll-ups.

## Catalog

`CatalogFolder.Open(root, factory)` creates or opens `.par2manager` (falling back to app data when the root is read-only),
takes the root lock (`RootLock`, `RootInUseException` when another instance holds it; spec.md, *Several instances*),
loads or creates `root.json`, reads `events.jsonl`, and opens the store through `ICatalogStoreFactory`, recovering
from the backup or the log when needed. `Index()` saves a fresh index and logs it; `RecordVerify()` writes to the store
and the log; `RecordRenames()` stores the renames par2 confirmed (see `RenameCandidates`) and `Index()` passes them
to the indexer, dropping those whose file changed; disposing a healthy session refreshes `catalog.db.bak`.

`ICatalogStore` has an in-memory implementation (tests, and builds without NuGet via `-p:NoSqlite=true`) and the
SQLite implementation.

## Tests

- MSTest. Integration tests build a fixture root of well under 1 MB with the engine: per-file, per-folder and
  multi-folder sets, a set made with `-B`, non-ASCII names, missing, changed and orphaned files, an overlap, an
  excluded file and a damaged index file.
- The engine for tests is found in `PAR2_EXE`, `tools/par2/<platform>/` or `PATH`; without one the integration tests
  are inconclusive.
