# Decision log

| # | Decision | Reason |
| --- | --- | --- |
| 1 | Scope v1 to one root: index, show, create, verify, repair | The first design (dashboard, scheduler, agent, notifications) was more than needed |
| 2 | Catalog in `<root>/.par2manager/`, SQLite plus `events.jsonl` plus `.bak` | Travels with the disk; only verify history is irreplaceable and it is kept twice |
| 3 | SQLite `DELETE` journal + exclusive lock on network roots, WAL locally | SQLite locking over SMB/NFS is unreliable; WAL needs shared memory |
| 4 | Sets grouped by recovery set ID, names resolved by best base folder | Existing sets use every layout, including multi-folder sets and `-B` |
| 5 | Index never reads protected data | Indexing a multi-TB disk must take seconds, not hours |
| 6 | ~~Auto rule: ≥ 512 MB per file, folder sets capped at 8 GB~~, replaced by 33 | |
| 7 | One heavy job per physical disk; network: one per server | Hard disks and shares are the bottleneck; parallel reads only add seeks |
| 8 | Always pass `-m` (recovery data + 64 MB, capped); about 2,000 blocks for per-file sets | A small memory limit turns sequential reads into scattered ones; turbo's default (half of RAM) does not budget for several jobs |
| 9 | Engine: par2cmdline-turbo, run as a process | Same CLI and format as par2cmdline, much faster; process boundary keeps GPL separate |
| 10 | Engine vendored as squashed git subtree in `external/`, built from source | Full source in the repo, no submodule, no third-party binaries; no NuGet package exists |
| 11 | Windows engine build forces toolset v145 | Upstream ParPar projects still target v143 (VS 2022) |
| 12 | ~~Health states intact / dirty / missing parity / damaged~~, replaced by 20 | |
| 13 | Tree shows node, health icon, relative made/checked dates; details in a side pane | The dense tree with coverage and set columns was too much |
| 14 | Integration tests create their own par2 fixtures (< 1 MB) | No real user data in tests |
| 15 | .NET 10, Avalonia for the UI, MSTest | Cross-platform with one C# codebase; matches existing skills |
| 16 | Repair keeps `<name>.damaged` and restores the original modification time | Never lose the user's bytes; a repaired file must not look edited |
| 17 | A newer mtime is not a change when an OK verify followed it | Restored and touched files would otherwise stay dirty forever |
| 18 | Oversized folders split into `<Folder>.partN.par2` | The cap must hold even when one folder alone exceeds it |
| 19 | Engine file lists on stdin (`@`) | A folder set of 10,000 files does not fit a Windows command line |
| 20 | Seven health states, one icon and colour each: intact, unverified, overdue, changed, no parity, gone, damaged | "Dirty" meant three things and red meant two; each meaning needs its own icon |
| 21 | Verify runs in parallel per root: 2 on SSD, 1 otherwise, overridable (`parallelJobs`) | Verify only reads; SSDs gain from a second reader, hard disks only seek more. Create and repair stay one at a time |
| 22 | Tree context menu with disabled (not hidden) items | Actions on any node without selecting and looking for the detail pane; disabled items show what exists |
| 23 | Empty files are excluded like `Thumbs.db` | par2 skips them, so they stayed *no parity* forever and turned every parent folder grey |
| 24 | Engine runs at idle CPU priority | Creating or verifying parity must not make the computer sluggish; it still gets idle cores |
| 25 | Four grouping strategies (auto, per folder, per subfolder with depth, per file) | Per-folder-recursive without merging was missing; *one set* equals auto without the large-file split |
| 26 | ~~Default redundancy 5%~~ (see 29), one recovery file per set | One `.vol` file keeps folders tidy |
| 27 | Settings per root in `root.json`, edited in a Settings window | They describe the disk and must travel with it |
| 28 | Exclusions accept wildcards and root-relative paths | Release notes (`info.txt`, `*.nfo`) should not turn folders grey |
| 29 | Defaults 0.25% redundancy, 32,768 blocks per file set; recovery count passed as `-c` | The owner's practice for bitrot: many small blocks make a small redundancy go far; `-c` makes fractional percentages exact |
| 30 | Folder rules remembered per folder | Movies are grouped per movie and series per season on the same disk; *Protect all* must do both |
| 31 | Strategy diagrams computed by the real planner on an example | A drawn picture could drift from what the planner does |
| 32 | Explicit strategies keep folders together; only Auto applies size limits | A season folder of REMUX episodes (130 GB) must be one set when the user asks per folder; only PAR2's block limit may split |
| 33 | Auto: pack small folders up to a 512 MB merge target; a folder over 16 GB gets a set per file. Replaces the per-file size rule and the 8 GB cap | Folder size, not file size, decides: a movie folder (one large file and subtitles) is one set, a 130 GB season is per episode, and many small folders end up in a few reasonably sized sets |
| 34 | Strategy diagram as a skeleton tree: placeholder bars, no names, no size column | Names were read instead of the structure; without them only the coloured par2 rows stand out |
| 35 | Job queue per root, strict order, verifies parallel and create/repair exclusive | The window stays usable during hours of work; strict order keeps creates from being starved; one queue per root matches one disk or server |
| 36 | A cancelled or failed create removes the par2 files it wrote | A half-written set would show up as a broken set at the next index |
| 37 | Create memory covers par2's single-pass requirement, not just the recovery data | Below it the engine reads the data twice (once silently); for network seasons that doubled the time and showed no progress |
| 38 | Auto: a file of 16 GB or more alone; a folder over 200 GB per file (corrects 33, which applied 16 GB to folders) | The owner meant a file-size rule plus a separate folder limit; 200 GB keeps a REMUX season together and still splits very large folders |
| 39 | Two strategies, per folder and per file, with tickbox exceptions (files ≥ 16 GB, folders ≥ 200 GB; small folders < 500 MB); Auto, per subfolder, folder rules, per-row regroup and the context-menu strategy submenu dropped | The strategies had become too complicated to predict; per folder already gives a set per movie folder and per season folder |
| 40 | Create dialog shows the real plan as a file tree with a } per set; the strategy examples move into an ⓘ explainer | The tree answers "what happens to my files"; the example diagram explains the rules and is only needed until they are known |
| 41 | After a create or repair, re-read only the folders it wrote to; full re-index once the queue has no create or repair left | The tree should show each finished set at once; a full re-index of a network share per job would take longer than many of the jobs |
| 42 | Follow the system theme; colours as named theme resources, code colours with a dark variant | Dark mode without a setting to forget; a single place per colour keeps light and dark in step |
| 43 | App icon: shield with data blocks, one rotten, above parity blocks; simpler art at 16 and 24 px | The shield already marks par2 sets in the app; the grid at small sizes turned to noise |
| 44 | Root name in the header is selectable; double-click opens the file manager | Copying the root path and opening it are the two things people do with it |
| 45 | A create whose par2 files read back intact (every packet's MD5, recovery data included) counts as a check, kind *at creation*; otherwise the set stays never verified | The engine read all data to make the parity, so a verify right after would only repeat it; reading back the parity alone (0.25% of the data) covers the one thing a create does not prove. par2cmdline cannot check par2 files without the data |
| 46 | The program is called Par2 Manager: projects, namespaces and the executable are Par2Manager, the catalog folder on disks is `.par2manager` and the app-data folder `Par2Manager` | Final product name, used the same way everywhere |
| 47 | Version from git tags with GitVersion.MsBuild (GitHub Flow, `v` tags), in every build of a git checkout (dotnet CLI and Visual Studio 2026); otherwise `0.0.0-dev` | One version source for every release; a source archive has no history to compute from |
| 48 | Releases are self-contained and trimmed, one per platform, without the debug symbols packages ship; JSON is source-generated and the settings types have settable properties | 211 MB became 51 MB (22 MB zipped). Trimming needs reflection-free JSON; init-only properties made the generated reader set every missing key to 0/null instead of its default |
| 49 | GitHub Actions: CI on Windows (Visual Studio 2026 image) and Ubuntu 22.04; a v* tag makes a draft release with a Windows zip, a Linux tarball and a .deb | The engine needs toolset v145; an older glibc keeps the Linux par2 running on Debian 12 and later; a draft lets the release be checked before it is public |
| 50 | ~~Ask at start before continuing with the last root~~ (see 53); one instance per root, enforced by a `lock` file held open without sharing in the catalog folder (holder named in `lock.info`), with *Open anyway* | Real-world testing: every start reopened the last root, so a second instance opened the same root and both wrote its catalog and queued the same work. A lock the system holds is released when the process ends, even after a crash, so it needs no expiry; *Open anyway* covers a share that keeps the lock of a computer that dropped off |
| 51 | Renames: same-size unprotected files in a set's folders go to par2 as extra files; only par2-confirmed matches are stored (with size and modification time); a rename alone is intact, shown with a grey *renamed* badge; repair uses `-O` to give the set's names back | Guessing by name fails in folders of episodes that differ by a few characters; par2 checks the data, so a stored match is proof. Size-matching keeps the extra files few |
| 52 | Windows installer made with Inno Setup from the same publish folder as the zip, which stays as the portable download; installs per user without admin rights unless all users is chosen; Setup and uninstall ask to close a running app and never close it; uninstall keeps settings and catalogs | One small script and one extra release step, and Inno Setup is on the GitHub image. The build is not signed, so no admin prompt by default. A running app may be creating or repairing parity; the app-data folder holds verify history that cannot be rebuilt |
| 53 | Start page in the main window lists the last 10 opened roots; replaces the question about the last root (50) | With several disks the last root is often not the one wanted next. A page instead of a dialog has room for the list, needs no answer, and still opens nothing unasked. Unavailable roots stay listed, since disks come and go. The list is kept in the per-user settings, not on the roots |
| 54 | Clicking a job's name selects its data file in the tree, or the folder that holds all files of a larger set | Jobs are named after their par2 file, which the tree does not show; the data is what the user wants to look at |
