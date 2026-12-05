# external

Third-party source code vendored into this repository with **git subtree**. Each folder is a full copy
of an upstream project at a release tag: a plain folder of plain files, no submodule, nothing extra
to fetch after cloning.

| Folder | Upstream | Version | Licence |
| --- | --- | --- | --- |
| `par2cmdline-turbo/` | https://github.com/animetosho/par2cmdline-turbo | v1.5.0 (`3e60f6f`) | GPL-2.0, see its `COPYING` |

par2cmdline-turbo is the PAR2 engine (create, verify, repair). The app runs it as a separate process;
it is not linked into the .NET code.

## Updating par2cmdline-turbo

1. Find the release tag to move to:

   ```
   git ls-remote --tags --refs https://github.com/animetosho/par2cmdline-turbo.git
   ```

2. From the repository root, with a clean working tree:

   ```
   git subtree pull --prefix external/par2cmdline-turbo https://github.com/animetosho/par2cmdline-turbo.git <tag> --squash
   ```

3. Update the version row in the table above, rebuild the engine and run the tests.

Rules:

- **Always `--squash`**, and always the same `--prefix`. Mixing squashed and unsquashed pulls makes
  later pulls fail or pull in upstream's whole history.
- **Do not delete upstream files** (for example `tests/`) to save space. Deleted files conflict on every
  later pull.
- **Never renormalize** this folder (`git add --renormalize`). Upstream's own `.gitattributes` applies inside it,
  and renormalizing rewrites vendored files (for example the `.sln` line endings).
- **Local patches** are allowed: commit them as normal commits touching only this folder, with a message
  starting `par2cmdline-turbo:`. `subtree pull` merges upstream changes with them; resolve conflicts
  like any merge.

## Which version is in the repo

The squash commits record the upstream commit:

```
git log --grep "git-subtree-dir: external/par2cmdline-turbo" --format="%h %ad %s" --date=short
```

The `git-subtree-split:` line in the newest of those commits is the upstream commit currently vendored.
