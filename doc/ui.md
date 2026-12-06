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
| Ring with a centre dot | Never verified | blue |
| Circle with a spiderweb | Verify overdue (dust) | amber |
| Filled circle with Δ | Changed since parity was made | magenta |
| Dashed empty circle | No parity | grey |
| Ring with a slash (∅) | File gone from disk | slate |
| Filled circle with a crack | Damaged | red |

One icon and one colour per meaning. Shapes differ as well as colours, so the states are told apart without colour.

## Later: job list

A panel listing queued, running and finished jobs (verify, create, repair) per queue, with progress, result and
cancel per job. For now the status bar shows one combined line.

### Dates

| Value | Tree shows |
| --- | --- |
| same day | today |
| 1 day | yesterday |
| < 14 days | N days ago |
| < 60 days | N weeks ago |
| < 24 months | N months ago |
| otherwise | N years ago |
| no value | never (checked) or — (no parity) |

## Create parity: plan preview

Opened from *Protect all unprotected* or *Create parity…* on a node.

- Settings: strategy (*Auto*, *Per folder*, *Per subfolder* with depth, *One set*, *Per file*; see spec, Grouping
  strategies), *Large files on their own* with its threshold (512 MB), folder-set cap (8 GB · 10,000 files),
  redundancy (10%), memory per job. Changing a setting re-plans at once.
- The context menu's *Create parity* becomes a submenu with the strategies, opening the plan with that strategy
  chosen.
- One row per planned set: folder, files, data size, a *File / Folder* toggle (marked *changed from auto* when
  flipped), the par2 files to write, parity size.
- Totals: number of sets, data read, parity written, free space afterwards (with a warning when it does not fit),
  medium and queue ("USB hard disk · 1 job at a time"), estimated time.
- Actions: *Cancel*, *Create N sets*.

## Repair

Opened from a damaged node.

- Verdict: *Repairable* (blocks needed vs. recovery blocks available) or *Not repairable, N blocks short*.
- Block map of the file, damaged blocks marked.
- Why it is bitrot and not an edit: size, modification time and hash, when protected and now.
- What repair does: rebuild into a temporary copy, verify it, swap it in with one rename, keep the damaged original
  as `<name>.damaged`.
- Options: keep the damaged original; re-verify neighbouring files on the same disk.
- Actions: *Cancel*, *Mark as expected change*, *Repair now*.

## Rejected

- **Dense tree** with coverage, set, created and last-checked columns: too much information per row.
- **Formal archive look** (paper ground, serif type, ledger tables, ink stamps): not the desired feel.
