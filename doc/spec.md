# Par2 IDE v1 specification

Par2 IDE v1 indexes the PAR2 sets under one root folder (local disk, USB disk or network share) and shows which
files are covered, when their parity was made, when it was last checked, and what still has no parity. From the
tree you create parity per node or for everything that remains, with a per-file or per-folder strategy, and you
verify or repair on demand.

## Scope

| In v1 | Later |
| --- | --- |
| Open a root (local disk, USB disk, network share) | Several roots in one window |
| Index existing PAR2 sets in any layout: per file, per folder, multi-folder | Convert a set to another strategy (file ↔ folder) |
| Catalog in `<root>/.paride/` (SQLite + event log) | Scheduled background verification |
| Tree with health, made and last-checked dates | Headless agent / service on Debian |
| Create parity per node, or *auto* for everything without parity | Notifications, reports, shell integration |
| Strategies: auto (merge target, large-file and folder limits), per folder, per subfolder, per file | Bitrot-versus-edit automatic repair |
| Verify and repair a node on demand | Job history across sessions |
| Concurrency by physical disk / server | Incremental re-index (cache parsed par2 files) |
| Settings per root, folder rules, strategy diagrams | Dark mode (follow the system theme; health colours and diagram tuned for a dark background) |
| Job queue with progress and cancel | Estimated time per job, for the queue and for a plan (see *Planned: estimated time*) |
| | App icon (window, taskbar, installer) |
| | Root name in the header: selectable text; double-click opens the root in the file manager |

## The `.paride` folder

The catalog lives on the root itself, so it travels with an external disk and works the same from Windows and
Debian. It is mostly a cache: everything except the verify history can be rebuilt by re-indexing the par2 files.

```text
E:\
├─ .paride\
│  ├─ root.json        root ID, format version, media type, thresholds, redundancy, verify interval
│  ├─ catalog.db       SQLite: sets, covered files, scanned files, verify history
│  ├─ catalog.db.bak   copy refreshed when a session closes with a healthy catalog
│  └─ events.jsonl     append-only log: indexed, created, verified, repaired
├─ Photos\
└─ Archive\
```

| Table | Holds | Rebuildable from par2 files |
| --- | --- | --- |
| `par_set` | recovery set ID, index file, base path, strategy, block size, source/recovery blocks, sizes, created date, creator | yes |
| `par_file` | the par2 files of each set | yes |
| `set_file` | per covered file: par2 file ID, name, length, resolved path, status | yes |
| `fs_file` | per scanned file: path, size, mtime, excluded | yes, by rescanning |
| `verify` | per set and run: start, end, outcome, damaged blocks, recovery blocks available, damaged files | **no**: history |

- Paths are stored relative to the root with `/` separators, so `E:\` on Windows and `/media/user/archive` on
  Debian are the same root, identified by the root ID (GUID) in `root.json`.
- Times are stored as UTC ISO 8601.

### Redundancy of the catalog

Only the verify history exists nowhere else. It is kept twice, in two independent forms, plus a backup:

1. **`catalog.db`**, the working copy, opened with `PRAGMA quick_check`.
2. **`catalog.db.bak`**, refreshed after each session in which the catalog was healthy. Restoring it loses at most
   one session, and the newer events are replayed from the log.
3. **`events.jsonl`**, one JSON line per event. A torn or corrupt line costs one event, never the file.

Recovery order when the catalog fails its check: move it aside as `catalog.db.corrupt-<time>` (never delete),
restore the backup and replay newer log events; if the backup fails too, create a new catalog and replay the whole
log. A missing catalog with an existing log is rebuilt from the log.

Rules:

- **Network shares.** SQLite locking over SMB/NFS is unreliable and WAL needs shared memory. On network roots:
  `journal_mode=DELETE`, `locking_mode=EXCLUSIVE`, one writer at a time. Locally: WAL.
- **Read-only roots.** If `.paride` cannot be written, the catalog goes to the user's local app data
  (`Par2Ide/roots/<hash of root path>`), and the UI says so.
- **Case sensitivity.** NTFS compares names case-insensitively, ext4 does not; names are stored as found and
  compared by the platform's rules.
- **Visibility.** `.paride` is hidden on Windows and never indexed.

### Planned: catalog outside the root

Some roots should stay untouched (a shared disk, a share other people use, a disk that is mirrored elsewhere). A
root can then keep its catalog in app data instead of `.paride`. This is the read-only fallback made a choice.

- **Choice:** asked when a root is opened for the first time (*In the root (travels with the disk)* / *On this
  computer only*), changeable later; moving copies the four files and removes the old folder.
- **Remembered** in the app settings, not in the root (the root must stay clean). Key: the volume's ID plus the path
  inside the volume, not the drive letter, so a USB disk on another letter is still recognised (Windows: volume GUID
  or serial; Linux: file-system UUID from `/dev/disk/by-uuid`; network: normalised server + share).
- **Costs:** the history does not travel with the disk; a second computer starts without verify history. *Export
  catalog* / *Import catalog* (the event log is enough) covers moving it by hand.
- Par2 files are still written next to the data; only the catalog moves.

## Indexing

Indexing reads only the par2 files and the directory listing, never the protected data. Layout does not matter:
every set is resolved from what its own packets say it covers.

1. **Walk the root.** Record every file's relative path, size and mtime. Skip `.paride` and links.
2. **Group par2 files into sets by recovery set ID** from the packet headers, not by file name.
3. **Parse the critical packets**: Main (file IDs, block size), File Description (name, length, MD5s), Unicode
   file name, Creator. Recovery slices are skipped by packet length; only their exponents are read, to count
   recovery blocks. Packets with a wrong MD5 are skipped by scanning for the next packet header, so a damaged index
   file is survived using the copies in the volume files.
4. **Resolve names.** Names are relative to a base folder, normally the par2 file's own folder. Sets made with
   par2cmdline `-B` are found by trying ancestor folders up to the root and keeping the one where most names exist.
   Names that would escape the root are rejected.
5. **Classify**: one file → *per file*; all files in the base folder → *per folder*; files in subfolders →
   *multi-folder*.
6. **Member status** without reading data: missing; size differs → changed; mtime newer than the set → changed;
   otherwise covered.

Edge cases:

- A file in two sets is shown under both and counted as *overlap*; it is not an error.
- Orphan sets (no names resolve) are reported with their expected names.
- PAR2 records no creation date. The oldest mtime of the set's par2 files is used and shown as approximate; sets
  created by Par2 IDE record the real date.
- *Last checked* is unknown for imported sets (MultiPar keeps no log) until the first verify.
- Names are bytes in PAR2: decoded as UTF-8 (or from the Unicode packet), else Latin-1, and flagged.
- Excluded patterns (default `Thumbs.db`, `desktop.ini`, `.DS_Store`) and empty files never need parity; they are
  hidden from the tree and never affect a folder's state. A pattern is a name, a wildcard (`*.nfo`), or with a `/` a
  path from the root (`Videos/*/*.txt`); case-insensitive. par2 skips empty files, so they could never be covered.

## Health

Each file has one health state; a folder shows the worst state below it.

| State | Meaning | Severity |
| --- | --- | --- |
| **Damaged** | the last verify listed the file as damaged | 6 (worst) |
| **Gone** | a set names the file but it is not on disk | 5 |
| **No parity** | no set covers the file | 4 |
| **Changed** | size differs from the set, or modified after the set was made with no OK verify since | 3 |
| **Overdue** | last OK verify older than the interval (default 90 days) | 2 |
| **Unverified** | covered by a set, never verified | 1 |
| **Intact** | verified OK within the interval | 0 |

One state, one meaning: each has its own icon and colour (see `ui.md`). Folder summaries count each state separately.

- With overlapping sets the best-maintained set counts: one sound set is enough protection.
- A verify that found damage marks only the files it listed; the other files it checked are intact.
- Folders without data files (only par2 files) carry no state.

## Creating parity

Creation only adds sets for files no set covers yet; existing sets, including MultiPar's, are never touched.
Every create starts with a preview of the planned sets; nothing is written until confirmed.

| Strategy | Output | Use for |
| --- | --- | --- |
| Per file | `<file>.par2` + volumes next to the file | large files; unaffected when other files change |
| Per folder | `<Folder>.par2` + volumes in the folder, covering its uncovered small files and, up to the cap, those of its subfolders | many small files that rarely change |

Two ways to start: **per node** (choose strategy and redundancy; for a folder it applies to every uncovered file
below) or **auto for all uncovered**.

### Auto rule

Bottom-up over the folders, with three limits (Settings):

1. **Large file (16 GB).** A file of this size or more gets a set of its own (a 60 GB REMUX movie); the rest of its
   folder stays together.
2. **Folder limit (200 GB).** A folder whose own files add up to more than this gets a set per file: one set over
   hundreds of gigabytes is slow to compute and verify. A 140 GB season of 6 GB episodes stays one set.
3. **Merge target (512 MB).** Otherwise the folder's own files and the still-open groups of its subfolders are
   packed in order (subfolders by name, then the folder's own files) until a set reaches 512 MB; it closes there.
   A folder that reaches the target on its own is a set of its own, its small subfolders included. What stays below
   the target moves up to the parent. Packing stops at the folder limit and 10,000 files per set.
4. **Output:** one `<Folder>.par2` in the deepest folder that contains all files of the group, names relative to it
   (a multi-folder set when they sit in subfolders); several sets in one folder are `<Folder>.part1.par2`, … A group
   of a single file becomes a per-file set. A set at the root is named after the root folder.
5. **Block size:** per-file sets up to *Blocks per file set* (default 32,768); folder sets the smallest multiple of 4
   bytes (at least 4 KB) that keeps the set within 32,768 blocks.

Examples: a movie folder (4 GB `.mkv`, `Subs/`) is one set; a 60 GB REMUX movie is a set of its own plus one for its
subtitles and poster; a 140 GB season is one set; twenty 50 MB photo folders become two sets of about 500 MB.

### Grouping strategies

The create preview starts with the root's default strategy (*Settings*) and can switch at once; the context menu's
*Create parity* submenu opens it with a strategy chosen. Applied to the clicked node, or the whole root:

| Strategy | Sets made below the chosen folder | Typical layout |
| --- | --- | --- |
| **Auto** (default) | small files merged upward into as few capped folder sets as possible | mixed content |
| **Per folder** | one set per folder holding its own files only; subfolders get their own sets, never merged | MultiPar's usual layout; albums, shoots |
| **Per subfolder** | one set per subfolder at the chosen depth, covering its whole subtree; loose files above that depth get a set per folder | `Photos/2019/…`, one set per year; depth 2: `Music/<Artist>/<Album>` |
| **Per file** | one set per file | videos, disk images |

- **Auto** works bottom-up with two limits (Settings):
  - **Merge target, 512 MB.** Small folders are packed together (subfolders in name order, then the folder's own
    files) until a set reaches 512 MB; a folder that reaches it on its own is a set of its own, with its small
    subfolders (`Subs/`). What is left below the target moves up to the parent. Several sets in one folder are
    numbered `.part1`, `.part2`.
  - **Large file, 16 GB / folder limit, 200 GB.** A file of 16 GB or more is a set of its own; a folder whose own
    files exceed 200 GB gets a set per file. Auto packs at most 200 GB and 10,000 files into one set.
  - A group of one file is a per-file set.
- **Per folder** and **Per subfolder** are explicit groupings and keep a folder together however large: ten season
  folders of 130 GB give ten sets. Only PAR2's own limit (32,768 blocks, so at most that many files) can split one.
- **Depth 0** of *Per subfolder* is the chosen folder as one set.
- **Block size of folder sets:** the smallest multiple of 4 bytes (at least 4 KB) that keeps the set within 32,768
  blocks, found by search (each file rounds up to whole blocks): a 132 GB season gets 32,768 blocks of about 4 MB.
- A group of one file becomes a per-file set.
- **Per row** *Regroup ▸ Split per file / per folder / per subfolder* re-plans that row alone, relative to the
  deepest folder holding its files; such rows are marked *regrouped*.
- The rule replaces the earlier *large files on their own* (≥ 512 MB) and the 8 GB cap: file size alone does not
  decide; the size of a folder does.
- **Later:** follow the existing layout (suggest *Per folder* when most sibling folders have MultiPar per-folder
  sets); rules per pattern (`*.mkv` per file).

The cap exists because PAR2 allows at most 32,768 source blocks per set, so block size grows with set size:

| Set size | Smallest possible block | Consequence |
| --- | --- | --- |
| 8 GB | 256 KB | fine for photos and documents |
| 64 GB | 2 MB | a 20 KB file still takes a whole 2 MB block |
| 1 TB | 32 MB | small files mostly padding; one flipped bit costs 32 MB of recovery |

Rules:

- A per-folder set covers only uncovered files, so sets never overlap. If `<Folder>.par2` exists, the new set gets a
  date suffix: `<Folder>.2026-12-05.par2`.
- Skipped: `.paride`, `*.par2`, excluded names.
- Defaults in `root.json`, all editable in *Settings*: redundancy 0.25%, 32,768 blocks per file set, one recovery
  file per set, strategy auto, Auto limits 512 MB merge target / 16 GB large file / 200 GB folder / 10,000 files, verify interval 90 days.
- **Redundancy 0.25% with 32,768 blocks:** bitrot damages a few blocks at a time, so many small blocks and a fraction
  of a percent go far: a 10 GB file gets 320 KB blocks and 82 recovery blocks (26 MB), repairing up to 82 damaged
  blocks. The recovery block count is computed by the app (at least 1) and passed as `-c`, so fractions are exact.
  The cost of many blocks is the checksum table, 20 bytes per block (640 KB at 32,768) in the index file and in every
  recovery file; the parity estimate includes it.
- **Folder rules** (`folderRules` in `root.json`): a strategy remembered for a folder from the create preview, e.g.
  `Movies` per subfolder (a set per movie) and `Series` per subfolder depth 2 (a set per season). A plan of a folder
  at or above a rule groups the rule's subtree by it (optional in the preview); a folder below a rule starts from
  it, with a per-subfolder depth reduced by the levels in between.
- **Recovery files:** `-n` per set (1–31, default 1: an index file plus one `.vol` file, the fewest files on disk),
  equal (`-u`) or doubling sizes. Clamped to the set's recovery block count.
- Large per-file sets use 2,000–4,000 source blocks, not the maximum (see Memory and I/O).
- The plan is checked again before writing: a file that disappeared or changed size since planning stops that set.
- File lists go to the engine on stdin, so a set may hold any number of files.
- Afterwards the set is indexed with its real creation date and its files show *unverified* until the
  first verify. A `created` event with the new recovery set ID is logged.

## Storage media and concurrency

On first index the app guesses the medium and asks the user to confirm; the answer is saved in `root.json`.
Detection: Windows asks the volume's disk for its seek penalty (`IOCTL_STORAGE_QUERY_PROPERTY`, no administrator
rights needed); Linux reads `/proc/self/mountinfo` and `/sys/dev/block/<dev>/queue/rotational`; network roots are
recognised by UNC path, drive type or file system (`cifs`, `nfs`, …). USB enclosures often report the wrong type or
none, which is why the medium can be changed in the status bar.

**Create and repair: one job at a time per queue. Verify: as many at a time as the root allows. Different queues run
in parallel.**

| Medium | Parallel verifies (default) |
| --- | --- |
| SSD | 2 |
| HDD, network, unknown | 1 |

- Verify only reads, and an SSD has no seek penalty, so two verifies keep it busier than one. On a hard disk a second
  reader only adds seeks.
- `root.json` key `parallelJobs` (1–8) overrides the default; the status bar sets it ("Parallel verifies: Auto").
- Each set is still one engine process; the catalog and event log take one writer at a time inside the process.
- **Job queue** (`Par2Ide.Core.Jobs.JobQueue`, one per open root): one job per set. Jobs start in queue order;
  verifies run up to `parallelJobs` at a time, create and repair run alone. A job at the head that cannot start
  waits, and so do the jobs behind it, so later verifies never starve a create. A running job is cancelled by
  killing its engine process; a cancelled or failed create removes the par2 files it wrote.

| Root on | One queue per | Example |
| --- | --- | --- |
| Local disk: HDD or SSD, internal or USB | physical disk | `D:` and `F:` on the same disk share one queue |
| Network share | server | `\\nas\media` and `\\nas\photos` share one queue |

- The server key is normalised: `\\nas`, `\\nas.local`, its IP address and an NFS/CIFS mount of the same host are
  one key.
- Media type sets the read order (path order on hard disks) and the memory sizing.
- Storage is the bottleneck on hard disks, USB and network; the engine still uses all CPU cores inside a job.
- Indexing is light and runs regardless of queues.

### Planned: estimated time

Show how long work will take: on each running job, for the whole queue, and in the create preview before anything
starts. Always rounded and marked as an estimate ("about 25 min left", "about 3 h").

- **Running job:** from its own progress. The overall percentage (one rising line, see Jobs) and the time since
  the job started give the rate; remaining = elapsed × (100 − p) / p, shown once p ≥ 2% and 10 s have passed,
  smoothed so it does not jump with every progress line.
- **Queued jobs and the queue total:** from measured throughput, in bytes of data per second, per root and job kind
  (verify, create, repair differ: create also depends on the CPU). Each finished job adds a measurement (set data
  size / duration); the estimate uses the median of the recent ones, kept in the catalog so it survives restarts and
  travels with the disk. Until there are measurements: defaults by medium (SSD, hard disk, network).
- **Parallelism:** verifies running side by side share the disk, so the queue total divides their work by the
  parallel slots only as far as the measured throughput of parallel runs supports it; create and repair add up
  in sequence.
- **Where it shows:** job row ("Checking 42% · about 12 min left"), the status-bar summary ("Jobs: 2 running ·
  14 queued · about 3 h 20 min"), the create preview totals ("10 sets · 1.45 TB · about 4 h 10 min"), and the
  confirmation before *Verify all*.
- **Out of scope for the estimate:** other load on the disk or network; the estimate corrects itself from the
  running job's own progress.

## Memory and I/O

- **Always pass `-m`.** par2cmdline defaults to 16 MB; par2cmdline-turbo defaults to half of physical memory, which is
  fine for one job but not for several. Par2 IDE passes `recovery data + 64 MB`, capped at a budget of a quarter of
  available memory (256 MB – 4 GB): an 8 GB set at 10% needs about 800 MB and is then read in one sequential pass.
- **One pass needs more than the recovery data.** par2cmdline-turbo processes a set in one pass only when `-m` covers
  block size × (recovery blocks + 2 + up to 24 staging buffers); below that it first reads every file in full to
  hash it (progress printed without a label) and then reads everything again. The planner passes at least that
  much (plus 16 MB) within the budget: a 130 GB season with 4.9 MB blocks and 82 recovery blocks gets about 530 MB
  instead of 466 MB, and is read once instead of twice. Blocks over 32 MB always mean two passes.
- **Why:** when the recovery data does not fit, the engine works in slices of roughly `-m` ÷ recovery blocks, reading
  that much from every source block per step. At 16 MB and 3,277 recovery blocks that is about 5 KB per read,
  scattered over the whole set, which is very slow on a hard disk.
- **Per-file sets:** about 2,000 source blocks (the turbo default) instead of up to 32,768. Fewer recovery blocks means larger reads at
  the same memory, and hundreds of recovery blocks are still plenty for bitrot.
- **Low priority.** Every engine process runs at idle CPU priority ("Low" in Task Manager, nice 19 on Linux). It
  uses all cores but gives way to anything the user does. Disk I/O priority is not lowered yet.
- par2cmdline-turbo buffers differently from par2cmdline; throughput on a USB hard disk is to be measured for several
  `-m` values and block counts.

## Verify and repair

- **Verify** per node: a folder verifies every set below it, `parallelJobs` sets at a time. The tree updates as
  each set finishes; progress is the average over all sets. Each run writes a `verify`
  row and an `events.jsonl` line, including the list of damaged or missing files.
- **Repair** asks first. The engine keeps each damaged original as `<name>.1`; Par2 IDE renames it to
  `<name>.damaged` (`-2`, `-3` … when taken) and gives the repaired file the original's modification time, so it does
  not look edited. `*.damaged` files are excluded from coverage. A `repaired` event and the resulting verify are
  logged.
- A missing file restored by repair is newer than its set; it still counts as intact because an OK verify checked it
  afterwards (a modification time newer than the set only makes a file *changed* when no OK verify followed it).

## Open questions

- Catalog outside the root: should the choice also be a global default ("never write `.paride`")?
- Network shares: is one writer at a time acceptable (Windows and Debian never indexing the same share at once)?
- Default Auto limits (512 MB merge target, 16 GB large file, 200 GB folder limit): tune against a real disk.
