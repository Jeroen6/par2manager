# Par2 Manager screen design

The tree view is the current direction; a "formal archive" layout was explored and rejected.

## About

Opened by clicking the app icon and name at the left of the header. Shows the version (without build metadata; the
full version with branch and commit as a tooltip), the copyright and MIT licence, and a link to the project on GitHub.
Below that, the third-party notices: the `THIRD-PARTY-NOTICES.md` shipped next to the program, as selectable text. A
button opens the `licenses/` folder with the longer upstream notice files.

## Principles

- **Light and dark:** the app follows the system theme. Surfaces, lines and text are theme resources (`App.axaml`);
  colours drawn in code (health icons, set colours, diagrams, job states) have a lighter dark variant
  (`ThemeColors.cs`), so dots, strokes and coloured text stay readable. Health icons keep their white glyphs, so
  their dark fills stay mid-tone. Switching the system theme re-colours open windows.
- **App icon:** a teal shield holding a grid of data blocks, one hit by bitrot (amber), above a row of parity blocks
  (`src/Par2Manager.App/Assets/icon.svg`; 16 and 24 px use a simpler 2×2 version, `icon-small.svg`). Used for the
  executable, every window and the header.

- **The tree shows only what needs a glance**: the node, its health, and two relative dates. Everything else
  (coverage numbers, set details, exact dates) is in the detail pane.
- **One health icon per node**, the same everywhere. Folders show the worst state below them.
- **Relative dates** in the tree ("today", "3 weeks ago", "7 years ago"); exact dates in the detail pane.
- **Status first, actions second**: the detail pane offers the one action that fits the selected node.
- **Never destructive by default**: no source file is overwritten without a verified replacement and a kept original.

## Start

- A root given on the command line opens at once.
- Otherwise the window shows the **start page**, *Recent archives*: the last 10 opened roots, newest first, with name,
  path and when each was last opened. A click opens one; Enter opens the first, the last one used. No root is opened
  unasked: another instance may be working in it, or the user wants another disk.
- A root that is not there now (USB disk unplugged, share offline) is dimmed and says *not available*. It stays
  clickable: opening it looks again, so a disk plugged in meanwhile just opens.
- ✕ takes a root off the list; nothing on the disk changes. *Open another…* picks a folder.
- The start page is also what remains when opening a root fails or is cancelled at the question below. On a first
  start it only offers *Open root…*.
- A root open in another instance or on another computer (see spec.md, *Several instances*): "*E:\ is already
  open in Par2 Manager on DESKTOP (since 20:10). Close it there first…*", with *Cancel* (the default) and *Open
  anyway*, for a lock a network share keeps after a computer dropped off. Opened anyway, the status bar says so in
  red.

## Main window: tree view

- **New version:** when a newer release is known, a small teal download arrow appears after the app name, with the
  version in its tooltip; a click opens the releases page. No dialog, badge or text. Nothing shows while checking, or
  when a check fails.
- **Header:** app icon and name, *Open root…*, the root name (`ARCHIVE-2TB  (E:\)`), *Settings*, *Re-index*,
  *Verify all*, and the primary action *Protect all unprotected*. The root name is selectable text (to copy the
  path); a double-click opens the root in the file manager.
- **Tree:** columns *Name*, *Made*, *Checked*. Each row: expand arrow (folders), health icon, name (folders bold,
  files in monospace), made date, last-checked date. Clicking a row selects it; the arrow expands or collapses.
  A file that its set knows under another name gets a small grey *renamed* badge after its name (tooltip
  "was: <original>"); the folder that holds such a set gets the same badge. Grey, because the data is intact.
- **Context menu** on a tree row (right-click selects the row first): *Verify*, *Repair…*, *Create parity…*,
  *Expand all below*, *Collapse all below*, *Show in file manager*, *Copy path*, *Re-index*. Items that do not apply
  to the node are disabled, not hidden.
- **Legend** under the tree with the seven icons.
- **Status bar:** progress, medium (*Stored on*), *Parallel verifies* (Auto, 1–8). While verifying: "Verifying 12
  set(s), 2 at a time: 5 done, 2 running". *Cancel* stops an index at once (between files); the tree keeps the
  last finished index and the catalog saves nothing.
- **Detail pane** (right), for the selected node:
  - kind (folder or file) and full path
  - health badge and a one-line summary ("IMG_2041.CR3 has 3 bad blocks; 201 recovery blocks available")
  - coverage ("1,812 of 1,820 files · 99.7%"), size, parity set (name, strategy, block size, recovery blocks,
    creator), made (exact, "file date" when approximate), last checked (exact)
  - primary action matching the state: *Repair*, *Restore*, *Verify*, *Verify set*, *Create parity*; plus
    *Show in file manager*

### Health icons

| Icon | State | Colour |
| --- | --- | --- |
| Filled circle with check | Intact | green |
| Filled circle with ? | Never verified | blue |
| Filled circle with an hourglass | Verify overdue | amber |
| Filled circle with Δ | Changed since parity was made | magenta |
| Dashed empty circle | No parity | grey |
| Ring with a slash (∅) | File gone from disk | slate |
| Filled circle with a crack | Damaged | red |

One icon and one colour per meaning. Shapes differ as well as colours, so the states are told apart without colour.

## Jobs

Verify, create and repair add jobs to the root's queue instead of blocking the window; the tree stays usable and
updates as each verify ends (after creates and repairs the root is re-indexed once none is left).

- **Status bar:** a *Jobs* toggle with a summary ("Jobs: 2 running · 14 queued · 1 needs attention").
- **Panel** above the status bar, opened when work is queued: one row per job with kind, par2 file, state
  (*Queued*, *Scanning 42%*, *Done*, *Needs attention*, *Failed*, *Cancelled*), a progress bar while running, the
  result line ("3 blocks damaged, 82 recovery blocks: repairable.", "Repaired photos/b.jpg; originals kept as
  .damaged.") with its duration, and ✕ to cancel. *Cancel all*, *Clear finished*, *Hide*.
- **Click a job's name** to select what it works on in the tree: the folders above it expand and the tree scrolls to
  it. The tree does not show par2 files, so that is the data file of a set of one, or the folder that holds all the
  files of a larger set. A file that is no longer in the tree leads to the nearest folder above it.
- A grip on the panel's top edge resizes it (90 px up to all but 200 px of the window); the height is remembered.
- **Follows the work:** when a job starts, the list scrolls so the first running job is at the top, with the queue
  below it. It does not scroll while the pointer is over the list.
- **Progress** is one rising percentage per job. par2 restarts at 0% for every stage, so the stages are mapped:
  verify = the data scan (*Loading…* before it); create = *Computing*; repair = *Checking* 0–30%, *Solving* 30–35%,
  *Rebuilding* 35–80%, *Re-checking* 80–100%.
- The same set is never queued twice for the same job kind.
- **Quitting or opening another root with jobs running or queued** asks first: "*2 jobs running and 3 queued for this
  root. Quitting stops them…*", with *Keep running* as the default answer and *Stop jobs and quit* (or *…and open*).
  Stopping cancels every job and waits for them to end (at most 15 s), so a cancelled create removes its partial par2
  files before the catalog closes. When a repair is running, the question says what stopping it halfway can leave.
  A system shutdown cannot be held up: the jobs are stopped and the app closes.
- **Tree updates per job:** a finished verify updates health at once; a finished create or repair re-reads the
  folders it wrote to, so its files turn *intact* (or *never verified* when the new par2 files did not read back intact) without waiting for the queue. The whole root
  is re-indexed once no create or repair is left.
- Opening another root while jobs are active asks first; closing the app cancels them.

## Create parity: plan preview

Opened from *Protect all unprotected*, from the detail pane, or from the context menu's *Create parity…*.

- Top: the title with an **ⓘ**; hovering or clicking it shows the explainer: both strategies side by side as
  strategy diagrams (below), planned with the current tickboxes and limits.
- Options in two compact rows, with redundancy and a *Tree / List* switch on the right:
  - **Per folder** — ☑ except for files of [16] GB or more · ☑ except for folders of [200] GB or more
  - **Per file** — ☑ use per folder if the folder is less than [500] MB

  The tickboxes of the other strategy are greyed out. Every change re-plans at once. Defaults come from Settings.
- **Tree** (default): the files to protect as a tree with sizes, a folder's own files before its subfolders and
  grouped by set. Each set gets a } bracket in its colour over its rows (a per-file set a straight stroke) leading
  to a tinted label: shield, par2 file name, "N files" or "a set per file", parity size. Files carry a dot in their
  set's colour; exceptions carry their size label (*≥ 16 GB*, *≥ 200 GB*, *< 500 MB*). Folders with more than 20
  files start collapsed (one row, with the bracket when their files make one set: "· 23 files", or "· 23 files in
  23 sets"); ▸/▾ toggles them.
- A long name is cut with an ellipsis (full name as a tooltip); the note and the exception tag stay visible.
- In *Per file* mode file rows get no stroke or label of their own (a grey dot); every folder row instead shows
  "N sets" and the parity for everything below it. A folder grouped by the < 500 MB rule keeps its bracket.
- **List:** one row per planned set: par2 file, kind (*File* or *Folder*), files, data, block size, parity.
- **Strategy diagram** (explainer and Settings): a skeleton file list without names: folders as a glyph and a dark
  bar, files as a light bar with a dot in their set's colour, and each par2 file as a tinted row (shield, bar in the
  set's colour, one dot per file it covers) where it would be written. The example (a small folder, a folder with a
  large file, an ordinary folder, a large folder) is planned by the real planner, so each exception shows. The three
  exception cases carry a size label from the dialog's limits; the diagram has no other text.
- Footer: block and recovery-file settings; totals (sets, files, data, parity at N%); *Cancel*, *Create N sets*.
- Free space is checked when *Create* is pressed ("not enough free space: N short").

## Settings

Header button *Settings*. Per root, stored in `.par2manager/root.json` so they travel with the disk.

- **Protection:** redundancy, blocks per file set, recovery files per set, equal or doubling sizes; a line computes
  what they mean for a 10 GB file (block size, recovery blocks, parity size including checksums).
- **Sets:** the strategy and tickboxes the create dialog starts with, with their limits; with the strategy diagram.
- **Verification:** verify again after N days, medium, parallel verifies.
- **Never needs parity:** exclusion patterns, one per line. Saving re-indexes when they changed.

## Repair

Opened from *Repair…* on a damaged node (context menu or detail pane). It covers every set below the node with a
damaged last verify or a missing file.

- **Opens with the last recorded verify and checks again at once** (cancellable, *Check again* to repeat), so the
  verdict and block counts are current, not those of a verify months ago.
- **Per set:** par2 file, *Repairable* (blocks damaged vs. recovery blocks available) or *Not repairable, N blocks
  short* (with "copy from a backup instead"), when it was checked.
- **Per file:** why it is damaged — *looks like bitrot* (same size and date as when protected), *possibly edited*
  (size changed, or modified after the set was made), or *gone from disk* — and a bar of intact vs. damaged blocks.
  par2 reports blocks per file but not their positions, so it is a bar, not a map.
- **What repair does:** rebuild, check the result, give the repaired file its original date; sets that cannot be
  repaired are left untouched.
- **Option:** *Keep damaged originals* as `<name>.damaged` (on by default). When a file looks edited, a warning says
  repair will put back the protected version, and that with the option off the edited version is gone for good.
- **Actions:** *Cancel*, *Repair N sets* (only the repairable ones).
- **Later:** *Mark as expected change* (re-create parity for an edited file instead of repairing it); re-verify
  other sets on the same disk after bitrot was found.

## Rejected

- **Dense tree** with coverage, set, created and last-checked columns: too much information per row.
- **Formal archive look** (paper ground, serif type, ledger tables, ink stamps): not the desired feel.
