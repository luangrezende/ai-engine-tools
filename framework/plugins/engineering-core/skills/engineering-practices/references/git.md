# Git
- Small, cohesive commit; imperative message with the why.
- Never `git add -A` with someone else's changes in the tree; name the files.
- Force push, reset --hard, clean, branch -D: critical operations (the guard asks for APPROVE).
- Worktree for isolated parallel work. Only `main` and `develop` are permanent: when done, merge and delete the
  worktree (`git worktree remove`) and the local and remote branch the session created (`git branch -d`).
