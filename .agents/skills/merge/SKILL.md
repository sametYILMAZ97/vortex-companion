---
name: merge
description: >-
  Land the requested Vortex Companion changes on GitHub's default branch. Invoke
  only when the user has explicitly requested merging, not for review,
  preparation, passing checks, or skill installation.
disable-model-invocation: true
metadata:
  delta-action: land
---

# Merge Vortex Companion changes

An explicit merge request, including `/merge`, authorizes this workflow for the requested change. Proceed without asking for the same permission again. Stop if the scope is unclear or a prerequisite cannot be satisfied.

## Establish the destination and candidate

1. Inspect `git status --short --branch`, staged and unstaged diffs, untracked files, and the commits to land. Check the fetch and push URLs for `origin`; use the project's GitHub repository (`sametYILMAZ97/vortex-companion`), not a local backlink. Use `git ls-remote --symref origin HEAD` to identify and pin the current remote default branch and its exact tip. The expected branch is `feature/vortex-companion`, not `main`; stop if it differs rather than switching destinations silently.
2. Verify GitHub destination rules and write access before publishing anything. Use authenticated GitHub REST requests from PowerShell: inspect the repository and destination branch, applicable branch protection, and effective rulesets (`GET /repos/sametYILMAZ97/vortex-companion/rules/branches/feature%2Fvortex-companion`). Use the configured Git credential helper or an existing GitHub token that has access to this repository. Never print credentials, pass them as command-line arguments, or write them to files. A successful `git push --dry-run` can help check Git access but does not establish GitHub rules or required checks. If the API cannot show applicable rules, obtain confirmation of the current requirements from someone who can inspect repository settings; don't infer that a `403` or `404` means no rules. Stop if direct updates aren't allowed, a PR review or merge queue is required, or the applied requirements or permissions can't be verified. Do not use administrator bypass.
3. Fetch the destination and check which commits and files would land. Reuse the current commit when it is a fast-forward of the pinned tip and contains exactly the requested work. Otherwise construct the candidate on a separate local branch or worktree based on that tip, taking only the requested commits and edits. Review staged content before creating any commit, use a descriptive commit message with `git commit -m`, and respect applicable signing requirements. Do not stage unrelated changes, discard edits, include secrets, or rewrite a shared branch. Resolve conflicts only when the intended result is clear and unrelated work is preserved; otherwise report the conflict and pause for the user. Record the exact candidate SHA and verify the pinned tip is its ancestor.

## Verify the candidate

4. Run these commands from a checkout of the exact candidate on Windows with the .NET 8 SDK and PowerShell 7, in order. Both must succeed. Ensure an installed SDK is suitable (`dotnet --version`); do not install or switch tools silently. If the active environment cannot run them, obtain a fresh run of both commands on a compatible Windows checkout of that SHA before proceeding.

   ```powershell
   dotnet build VortexCompanion.csproj --configuration Release --warnaserror
   pwsh -NoProfile -STA -File ./Test-Companion.ps1
   ```

   Source: `.github/workflows/build.yml` defines the exact commands, Windows runner, and .NET 8 SDK. `VortexCompanion.csproj` targets `net8.0-windows`; `Test-Companion.ps1` loads the Release assembly and exercises the UI using synthetic data. Do not substitute live Vortex or Nexus workflows.

5. After local checks pass, publish the exact candidate SHA with a normal, non-force push to a unique, previously unused temporary branch on `origin`. Confirm the temporary branch points to that SHA. Use GitHub's Actions API for `build.yml`, filtered by the temporary branch, push event, and candidate `head_sha`, and inspect check runs and commit statuses for any other applicable requirements. Verify the latest applicable **Windows build** run completed with `success`, including its `build` job, and that all other required checks passed for this same candidate under the destination's rules. Source: `.github/workflows/build.yml` enables the workflow on `push` and `pull_request` and defines the `build` job. Pending checks must be awaited; failing, missing, skipped without a verified exemption, or unverifiable required checks block landing. If the candidate changes, repeat verification for the new SHA.

## Land and confirm

6. Recheck the default branch, its current tip, and applicable rules immediately before landing. If the tip differs from the pinned tip, stop rather than applying the old verification to a new base. Confirm the candidate and passing checks are unchanged. Push the candidate SHA to `refs/heads/feature/vortex-companion` without force or bypass. If the server rejects the update, report the blocker; do not retry with weaker safeguards.
7. Read the destination ref from `origin` and verify that it points to the tested SHA. Do not report success unless verified. After confirming landing, delete only the temporary remote branch created for this run, and only if it still points to the candidate. Report a cleanup failure separately from a verified landing. If blocked before landing, state that the change has not merged, explain why, and identify any temporary branch left behind.
