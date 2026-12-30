# Par2 Manager

Desktop application to manage PAR2 parity sets for large archives.  
Easily protect your files against bitrot on subpar filesystems.

This application relies on existing, proven, parity tools such as [par2cmdline-turbo](https://github.com/animetosho/par2cmdline-turbo).
Any par2 file created by Par2 Manager is compatible with other parity tools like [QuickPar](http://www.quickpar.org.uk/).

Parity files are kept in the same folder as the files they protect, or in a subfolder. Meaning they will travel to backups or other media.  

> _Small note:_  
> For now this application will create a small hidden folder `.par2manager` in the root of your archive to store its catalog and configuration.  
> It is safe to delete this folder, but you will lose the verify history and any custom configuration, not the parity files themselves.

_Yes, this was made with Claude._

## Overview and Bulk Verify
![PAR2 Manager](./doc/img/Par2-Manager.png)

Get an overview of parity coverage in your archive and keep track when they are last verified.

## Bulk Create
![PAR2 Manager](./doc/img/Create-parity.png)

Bulk create parity files compatible with existing parity tools like [QuickPar](http://www.quickpar.org.uk/) according to simple rules.

## Repair
![PAR2 Manager](./doc/img/Repair.png)

Repair broken files.

## Download and Install

Releases are on the [releases page](https://github.com/Jeroen6/par2manager/releases); each includes its own par2 engine
and .NET, so nothing else needs to be installed.

| Platform | Download | Install |
| --- | --- | --- |
| Windows (x64) | `Par2Manager-<version>-win-x64-setup.exe` | Run it, then start *Par2 Manager* from the Start menu. Installs for you alone without admin rights, or for all users. Windows SmartScreen may warn about an unknown publisher: the build is not code-signed. |
| Windows (x64), portable | `Par2Manager-<version>-win-x64.zip` | Unzip anywhere and run `Par2Manager.exe`. |
| Debian / Ubuntu (x64) | `par2manager_<version>_amd64.deb` | `sudo apt install ./par2manager_<version>_amd64.deb`, then start *Par2 Manager* from the menu or `par2manager`. |
| Other Linux (x64) | `Par2Manager-<version>-linux-x64.tar.gz` | Unpack and run `Par2Manager/Par2Manager`. Needs ICU, OpenSSL, fontconfig and X11 libraries. |

To upgrade on Windows, close Par2 Manager and run the new setup. Uninstalling keeps your settings and verify history
(`%LOCALAPPDATA%\Par2Manager` and the `.par2manager` folders).

Or build from source (below).

### New versions

At start, at most once a day, Par2 Manager asks GitHub for the latest release; nothing about you or your files is sent.
When there is a newer one, a small icon next to the app name opens the releases page. `update.json`, next to the
program, sets this up:

| Key | Meaning |
| --- | --- |
| `checkUrl` | Address that answers with JSON holding the newest version in `tag_name`, like GitHub's `releases/latest`. Empty: never check |
| `releasesUrl` | Page the icon opens |
| `everyDays` | Days between checks |

The last check is kept in `update-check.json` in local app data (`Par2Manager`); delete it to check at the next start.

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

Publish one self-contained, trimmed build per platform, each with its own par2:

```
dotnet publish src/Par2Manager.App -c Release -r win-x64      # or -r linux-x64, on Linux
```

The engine for that platform must be in `tools/par2/<platform>/` first (the build makes it for the machine it runs on).
A Windows build is about 51 MB, 22 MB zipped.

The Windows installer is made from that publish folder with [Inno Setup](https://jrsoftware.org/isinfo.php) 6.6 or later
(`winget install JRSoftware.InnoSetup`):

```
dotnet publish src/Par2Manager.App -c Release -r win-x64 -o bin/publish
tools/package-installer.ps1 bin/publish 0.3.0 bin/dist        # publish folder, version, output folder
```

**Releasing:** push a tag such as `v0.1.0` on `main`. The *Release* workflow (`.github/workflows/release.yml`) tests
both platforms, publishes them, and creates a **draft** release with the installer, the zip, the tarball and the
`.deb`; review it on GitHub and publish it. The *CI* workflow builds and tests every push to `main` and every pull
request, and fails when the engine could not be built.

**Forking:** the app looks for new versions at the addresses in `src/Par2Manager.App/update.json`. Point both at your own
repository, otherwise your users are sent to the releases here (see [New versions](#new-versions)).

The version comes from git tags through [GitVersion](https://gitversion.net) (`GitVersion.yml`): tag a release
`v0.1.0` on `main`; until the first tag, builds are 0.1.0. It is computed in every build of a git checkout (the `dotnet`
CLI and Visual Studio 2026); a build from a source archive without `.git` is `0.0.0-dev`.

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
| `lock` | held open while the root is open, so a second instance or computer cannot work in it; empty |
| `lock.info` | who holds the lock (computer, process, since when), for the message the next instance shows |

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
- [x] Start page with the recently opened roots; a root lock keeps a second instance or computer out
- [ ] Incremental re-index (cache parsed par2 files by size + mtime)
- [ ] Repair screen with block map; scheduled verification; several roots
- [x] Deployment: binaries, Windows installer, `.deb`
- [ ] Deployment: Linux AppImage, macOS DMG

## Known issues

- **Linux: shares opened through the file manager (GVFS).** A share mounted by GNOME's file manager
  (`/run/user/1000/gvfs/smb-share:…`) cannot hold the catalog database: GVFS lacks the file locking SQLite needs, and
  opening the root fails with *SQLite Error 14: 'unable to open database file'*. Workaround: mount the share with CIFS,
  e.g. `sudo mount -t cifs //server/share /mnt/share -o username=…,uid=$(id -u)` or an `/etc/fstab` entry; it is
  also much faster for large files. Planned fix: keep `catalog.db` on the local computer when the root cannot hold it,
  with `root.json` and `events.jsonl` staying on the share (the database is rebuilt from the event log).

## Licences

Par2 Manager is released under the [MIT License](LICENSE).
The components it uses are listed, with their licence texts, in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md):
all permissive (MIT, BSD, Apache-2.0, OFL for the Inter font, public domain), except the par2 engine,
par2cmdline-turbo, which is GPL-2.0-or-later and runs as a separate program. Builds put `LICENSE` and `THIRD-PARTY-NOTICES.md` next
to the app and the longer upstream notice files in `licenses/`.
Full source of the par2 engine is in `external/par2cmdline-turbo/` (git subtree) as in compliance with the GPL.
