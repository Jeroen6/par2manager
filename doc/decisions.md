# Decision log

| # | Decision | Reason |
| --- | --- | --- |
| 1 | Scope v1 to one root: index, show, create, verify, repair | The first design (dashboard, scheduler, agent, notifications) was more than needed |
| 2 | Catalog in `<root>/.paride/`, SQLite plus `events.jsonl` plus `.bak` | Travels with the disk; only verify history is irreplaceable and it is kept twice |
| 3 | SQLite `DELETE` journal + exclusive lock on network roots, WAL locally | SQLite locking over SMB/NFS is unreliable; WAL needs shared memory |
| 4 | Sets grouped by recovery set ID, names resolved by best base folder | Existing sets use every layout, including multi-folder sets and `-B` |
| 5 | Index never reads protected data | Indexing a multi-TB disk must take seconds, not hours |
| 6 | Auto rule: ≥ 512 MB per file; smaller files per folder, recursive, capped at 8 GB / 10,000 files | Movies want their own set; small files want few sets; the PAR2 32,768-block limit makes oversized sets wasteful |
| 7 | One heavy job per physical disk; network: one per server | Hard disks and shares are the bottleneck; parallel reads only add seeks |
| 8 | Always pass `-m`; 2,000–4,000 blocks for large per-file sets | A small memory limit turns sequential reads into scattered ones |
| 9 | Engine: par2cmdline-turbo, run as a process | Same CLI and format as par2cmdline, much faster; process boundary keeps GPL separate |
| 10 | Engine vendored as squashed git subtree in `external/`, built from source | Full source in the repo, no submodule, no third-party binaries; no NuGet package exists |
| 11 | Windows engine build forces toolset v145 | Upstream ParPar projects still target v143 (VS 2022) |
| 12 | Health states intact / dirty / missing parity / damaged, worst rolls up | Matches the four tree icons; dirty covers changed, never verified and overdue |
| 13 | Tree shows node, health icon, relative made/checked dates; details in a side pane | The dense tree with coverage and set columns was too much |
| 14 | Integration tests create their own par2 fixtures (< 1 MB) | No real user data in tests |
| 15 | .NET 10, Avalonia for the UI, MSTest | Cross-platform with one C# codebase; matches existing skills |
