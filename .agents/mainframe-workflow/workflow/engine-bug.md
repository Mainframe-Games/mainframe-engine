# Engine bug

Games file engine bugs and the engine features they need. They never patch the engine.

1. File a detailed issue on the engine repo: what happens, what should happen, and how to reproduce it. For a
   feature: what the game is blocked on, and the smallest engine hook that unblocks it.
2. File an issue titled `Engine: ...` in the game repo that links to the engine issue.
3. Edit the engine issue to link to the game issue. Each must link to the other.
4. Add a workaround only where it is cheap, with a comment citing both issues.
5. Remove the workaround when the engine release with the fix ships, and bump the game's engine package to it.
