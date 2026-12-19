---
type: gotcha
summary: A new git worktree has no submodules and only LFS pointers; the build fails on Spine and the goldens read as "Not a PNG file".
---

# A fresh worktree needs its submodules and LFS content

`git worktree add` (and the app's session worktrees) checks out the tree only:

- the submodules are empty, so `just build` fails with `MSB3202: The project file ".../Plugins/Spine/spine-csharp/spine-csharp.csproj" was not found`;
- the LFS files are pointers, so every golden comparison fails with `System.IO.InvalidDataException : Not a PNG file.`,
  which looks like a rendering regression but is not.

Run both once, in the worktree, before the first build:

```bash
git submodule update --init --recursive
git lfs pull
```

The render tests' lock (`build/render-lock.sh`) is machine-wide: a run in another worktree makes yours wait, printing
`waiting for render lock held by …`. That is a queue, not a hang.
