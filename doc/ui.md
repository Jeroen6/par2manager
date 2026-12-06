# Par2 IDE screen design

Mock-ups: (link removed) (*Tree view* is the current direction; the
*formal archive* row was explored and rejected).

## Principles

- **The tree shows only what needs a glance**: the node, its health, and two relative dates. Everything else
  (coverage numbers, set details, exact dates) is in the detail pane.
- **One health icon per node**, the same everywhere. Folders show the worst state below them.
- **Relative dates** in the tree ("today", "3 weeks ago", "7 years ago"); exact dates in the detail pane.
- **Status first, actions second**: the detail pane offers the one action that fits the selected node.
- **Never destructive by default**: no source file is overwritten without a verified replacement and a kept original.

## Main window: tree view

- **Header:** app name, root selector (`E:\  ARCHIVE-2TB`), *Re-index*, and the primary action
  *Protect all unprotected*.
- **Tree:** columns *Name*, *Made*, *Checked*. Each row: expand arrow (folders), health icon, name (folders bold,
  files in monospace), made date, last-checked date. Clicking a row selects it; the arrow expands or collapses.
- **Context menu** on a tree row (right-click selects the row first): *Verify*, *Repair…*, *Create parity…*,
  *Expand all below*, *Collapse all below*, *Show in file manager*, *Copy path*, *Re-index*. Items that do not apply
  to the node are disabled, not hidden.
- **Legend** under the tree with the seven icons.
- **Status bar:** progress, medium (*Stored on*), *Parallel verifies* (Auto, 1–8). While verifying: "Verifying 12
  set(s), 2 at a time: 5 done, 2 running".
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
- A grip on the panel's top edge resizes it (90 px up to all but 200 px of the window); the height is remembered.
- **Progress** is one rising percentage per job. par2 restarts at 0% for every stage, so the stages are mapped:
  verify = the data scan (*Loading…* before it); create = *Computing*; repair = *Checking* 0–30%, *Solving* 30–35%,
  *Rebuilding* 35–80%, *Re-checking* 80–100%.
- The same set is never queued twice for the same job kind.
- Opening another root while jobs are active asks first; closing the app cancels them.

## Create parity: plan preview

Opened from *Protect all unprotected*, from the detail pane, or from the context menu's *Create parity ▸ Auto /
Per folder / Per subfolder / Per file*.

- Top: *Strategy* (with a one-line explanation), *Depth* for per subfolder, *Redundancy* (from Settings, changeable
  for this plan, in 0.25% steps), *Follow the strategies remembered
  for …* (when folder rules exist below), *Remember this strategy for <folder>* (or *Make this the default* at the
  root). Every change re-plans at once.
- **Strategy diagram** beside them: the planner runs on a small example tree with the root's settings, drawn as a
  skeleton file list without names: folders as a glyph and a dark bar, files as a light bar with a dot in their
  set's colour, and each par2 file as a tinted row (shield, bar in the set's colour, one dot per file it covers)
  where it would be written — after the file for a per-file set, at the end of the folder for a folder set. The
  example is sized from Auto's limits, so its three rules show.
- One row per planned set: par2 file, kind (*File*, *Folder*, *Folders* for a multi-folder set), files, data, parity,
  and *Regroup ▸ Split per file / per folder / per subfolder*; regrouped rows are marked.
- Footer: cap and recovery files from Settings; totals (sets, files, data, parity at N%); *Cancel*, *Create N sets*.
- Free space is checked when *Create* is pressed ("not enough free space: N short").

## Settings

Header button *Settings*. Per root, stored in `.paride/root.json` so they travel with the disk.

- **Protection:** redundancy, blocks per file set, recovery files per set, equal or doubling sizes; a line computes
  what they mean for a 10 GB file (block size, recovery blocks, parity size including checksums).
- **Sets:** default strategy and depth; Auto's merge target (MB), large-file size and folder limit (GB) and files per set; with the
  strategy diagram.
- **Folder rules:** strategies remembered per folder, with *Remove*.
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
