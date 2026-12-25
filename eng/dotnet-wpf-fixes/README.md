# Fixes from dotnet/wpf

This repository started from dotnet/wpf at `1131ae499` (2026-07-10). This tool shows which of its fixes we do not have
yet, and `ledger.json` says what we decided about each one, and why. It needs Python 3 and a signed-in GitHub CLI.

```
python3 eng/dotnet-wpf-fixes/dotnet_wpf_fixes.py check            # what waits for a decision
python3 eng/dotnet-wpf-fixes/dotnet_wpf_fixes.py check --offline  # only check that the ledger is complete
python3 eng/dotnet-wpf-fixes/dotnet_wpf_fixes.py update           # record the state after the decisions
```

`check` exits with 0 when nothing waits, 1 when something does, and 2 when the comparison could not be made.
The `Fixes from dotnet/wpf` workflow runs it every Monday and keeps one issue open while something waits.

## What is reported

- A new commit on one of the branches in `reviewedThrough`. Commits of bots, and commits that change nothing under
  `src/Microsoft.DotNet.Wpf/src`, are left out.
- An open pull request that got its first approval, or one more approval after we decided. An approval counts when it is
  the last word of a reviewer whom dotnet/wpf lists as member, collaborator or contributor, and nobody requests changes.
- A decided pull request whose code changed: always when we ported it, otherwise when it is approved.
- A ported pull request that was merged or closed.

## How to decide

A **merged commit** is ported when its code runs here. Its state in the ledger:

| State | Meaning |
|---|---|
| `ported` | it is in this repository |
| `waiting` | we want it, but something else has to come first; the reason says what |
| `not-built` | OpenAvalon builds no package from that code |
| `not-needed` | build infrastructure or comments of dotnet/wpf |

An **open pull request** is ported only when it is beyond doubt; the state is `ported` or `not-selected`:

- it fixes a defect that a user can meet. Performance, cleanup and new API wait for the merge;
- it is approved, nobody requests changes, and no question about its behavior is open;
- the change is small, and that it is right can be seen in the code or shown by a test;
- it is safe outside Windows, where dotnet/wpf is never tested.

The smallest doubt means `not-selected`. A pull request without approval, or a draft, is not selected and needs no entry.
`open-pull-requests.txt` lists every open pull request with its verdict.

## When something is reported

1. Port it with its tests, or decide not to. For a commit, `git fetch https://github.com/dotnet/wpf main` and
   `git cherry-pick -n <commit>`.
2. Add the entry to `ledger.json`: `state`, `title`, `reason`, and for a pull request `head` and `approvals` as well.
3. When a ported pull request was merged, compare our code with the merged version and add the commit. When it was closed
   without a merge, find out why. Then remove the entry, or keep it with `"closed": "<the reason>"`.
4. Run `update` and commit the ledger together with the port.
