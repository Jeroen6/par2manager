# Par2 IDE

Desktop tool (Windows, Debian) to index, inspect and create PAR2 parity sets under a root folder.
Spec: (link removed)

## Layout

| Path | What |
| --- | --- |
| `src/Par2Ide.Core` | PAR2 packet reader, root indexer, coverage tree. No package dependencies. |
| `src/Par2Ide.Cli` | `par2ide index <root> [--sets] [--files]` |
| `tests/Par2Ide.Core.Tests` | MSTest. Integration tests build a small fixture root (< 1 MB) with par2. |
| `tests/fixtures/make-fixtures.sh` | Same fixture root from bash, for manual runs. |

## Build and test

```
dotnet build
dotnet test
dotnet run --project src/Par2Ide.Cli -- index E:\ --sets
```

Integration tests need par2cmdline (or par2cmdline-turbo) as `par2` / `par2.exe` on `PATH`, or `PAR2_EXE`
pointing at it. Without it they are reported inconclusive.

## Status

- [x] Packet reader: Main, FileDesc, Creator, UniFileN; recovery slices skipped; damaged packets skipped by resync
- [x] Indexer: groups sets by recovery set ID, finds base path (also `-B` sets), per file / per folder / multi-folder
- [x] Status per member: covered, missing, size mismatch, modified after set; orphans, overlap, excluded names
- [ ] Catalog in `.paride/` (SQLite + events.jsonl)
- [ ] Create parity (per node, auto plan), verify, repair via par2cmdline-turbo
- [ ] Avalonia UI
