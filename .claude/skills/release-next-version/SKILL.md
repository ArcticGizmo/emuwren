---
name: release-next-version
description: Ship the current branch as the next Emuwren release. Opens (or reuses) a PR for the current branch, gates it on the tests (the PR's checks if it has any, otherwise a local build + test run, since Emuwren has no PR CI), stops and reports a FAIL if they fail, otherwise squash-merges it, then tags the new main head with the csproj version (vX.Y.Z) and pushes the tag, which kicks off the Release workflow — and watches that workflow until the GitHub Release is published or the build fails. Use when the user says "release next version", "release this", "/release-next-version", or wants to merge the current branch and cut the tagged release.
---

# Release Next Version

Takes the current branch from "done" to "published release": PR → green tests → squash-merge → tag the
new `main` head → push the tag → watch the Release workflow to completion. Pushing a `v*` tag triggers
`.github/workflows/release.yml`, which builds, packs with Velopack and publishes the GitHub Release.

Invoking this skill is the user's go-ahead for the outward-facing steps (pushing the branch, opening the
PR, merging, pushing the tag). Anything *not* listed here (force-pushes, bypassing checks, deleting
branches, re-tagging) is out of scope — stop and ask.

## Repo facts this relies on

- Repo is `ArcticGizmo/emuwren`; **squash-merge only** (merge commits and rebase are disabled). The remote
  branch is **not** auto-deleted on merge — leave it; deleting it is the user's call.
- Tags are **lightweight**, `vMAJOR.MINOR.PATCH`, and must match `<Version>` in
  `src/Emuwren.App/Emuwren.App.csproj`. The release build takes its version from the tag
  (`-p:Version=`), so a mismatch ships a binary whose About page disagrees with the csproj.
- **There is no PR CI.** `release.yml` is the only workflow, so a PR normally has **no checks**. The gate
  is therefore a local `dotnet build` + `dotnet test` on the branch (step 3). If a PR workflow is ever
  added and reports checks, wait on those instead.
- The Release workflow has **one job**, `release` (windows-latest): test → `dotnet publish` → `vpk pack`
  → generate and verify `SHA256SUMS.txt` → create the GitHub Release. It runs the tests again, and a
  failure at any step means no Release is published at all. A tag-triggered run's `headBranch` is the
  tag name (e.g. `v0.2.3`). A healthy run takes about 2 minutes.
- Use the Bash tool (Git Bash) for the snippets below.

## Steps

### 1. Preflight — gather everything in one batch

```bash
BRANCH=$(git rev-parse --abbrev-ref HEAD); echo "BRANCH=$BRANCH"
echo "=== status ==="; git status --porcelain
git fetch origin --tags --quiet
VERSION=$(sed -n 's/.*<Version>\(.*\)<\/Version>.*/\1/p' src/Emuwren.App/Emuwren.App.csproj | head -1); echo "VERSION=$VERSION"
echo "LAST_TAG=$(git tag --sort=-v:refname | head -1)"
echo "TAG_EXISTS_LOCAL=$(git tag -l "v$VERSION")"
echo "TAG_EXISTS_REMOTE=$(git ls-remote --tags origin "refs/tags/v$VERSION")"
echo "=== commits on $BRANCH not on origin/main ==="
git log origin/main..HEAD --no-merges --pretty=format:'%h %s'
echo; echo "=== existing PR ==="; gh pr view --json number,state,url,title 2>&1
```

Stop and report (don't try to fix it yourself) if any of these hold:

- `BRANCH` is `main` (or detached `HEAD`) — there's nothing to PR. Say so.
- The working tree is dirty — uncommitted changes wouldn't be in the release. List them and ask
  whether to commit them first. (Untracked files under `captures/` are renderer output, not release
  content — mention them but don't treat them as blocking.)
- There are no commits on the branch ahead of `origin/main`.
- `v$VERSION` already exists (locally or on the remote), or `VERSION` isn't greater than `LAST_TAG` —
  the version hasn't been bumped. Suggest running `/bump-version` (and committing its csproj +
  `CHANGELOG.md` edits) first. Never move or overwrite an existing tag.
- An existing PR for the branch is `CLOSED` or `MERGED` — ask rather than open a second one.

### 2. Push the branch and open (or reuse) the PR

```bash
git push -u origin HEAD
```

If step 1 found an `OPEN` PR, reuse it. Otherwise create one against `main`:

- **Title:** a concise summary of the branch's net change (if the branch is a single feature, its name;
  otherwise the headline items), ending with `; bump to $VERSION` when the branch carries the bump.
- **Body:** a short `## Summary` of the user-facing changes (from the commit list in step 1 and, if
  present, the new `## [v$VERSION]` section in `CHANGELOG.md`), a `## Test plan` noting the local test
  run from step 3 and anything still unverified live, then the PR attribution line.

Write the body to a temp file and pass it with `--body-file` (avoids quoting trouble):

```bash
gh pr create --base main --head "$BRANCH" --title "<title>" --body-file <file>
```

Record the PR number and URL.

### 3. Gate on the tests

First see whether the PR has any checks. They can take a few seconds to register, hence the short
lead-in loop:

```bash
PR=<number>
found=0
for i in $(seq 1 6); do
  if gh pr checks "$PR" 2>&1 | grep -q 'no checks reported'; then sleep 10; else found=1; break; fi
done
echo "CHECKS_FOUND=$found"
```

**`CHECKS_FOUND=0` — the normal case.** Run the gate locally on the branch. The build and tests take a
minute or two; give the Bash call a 10-minute timeout (`600000` ms):

```bash
dotnet build emuwren.slnx --nologo 2>&1 | tail -5; echo "BUILD=EXIT_${PIPESTATUS[0]}"
dotnet test emuwren.slnx --nologo 2>&1 | grep -E 'error |Failed |Passed!|Failed!' | tail -40; echo "TEST=EXIT_${PIPESTATUS[0]}"
```

Never run `emuwren render` or any Teardown surface as part of this gate (see CLAUDE.md) — the test suite
is the gate.

**`CHECKS_FOUND=1`** — a PR workflow exists. Wait on it with the Bash tool's `run_in_background: true` and
a timeout of about 45 minutes (`2700000` ms), then wait for the completion notification — don't poll:

```bash
gh pr checks "$PR" --watch --fail-fast --interval 30
echo "RESULT=EXIT_$?"
```

Then branch on the result:

- **Both `EXIT_0`** (or `RESULT=EXIT_0`) — continue to step 4.
- **Anything else** — **Stop: this is a FAIL that needs fixing.** Do not merge, do not tag. Report back
  headed **`RELEASE FAILED — tests did not pass`**, with the PR URL, whether the build or the tests
  failed, and the failing test names / compiler errors (for PR checks, add
  `gh run view <id> --log-failed | tail -80` and the run URL). Leave the PR open. Don't attempt a fix
  unless the user asks.

### 4. Squash-merge

```bash
gh pr merge "$PR" --squash
```

Don't pass `--delete-branch`, `--admin` or `--auto`. Leave both the remote and local branch alone. If
the merge is refused (required review, branch protection, merge conflict), stop and report the message.

Then confirm the merge and capture the squash commit:

```bash
gh pr view "$PR" --json state,mergeCommit -q '.state + " " + .mergeCommit.oid'
git fetch origin --tags --quiet
git checkout main && git pull --ff-only origin main
echo "MAIN_HEAD=$(git rev-parse HEAD)"
```

`state` must be `MERGED`. Normally `MAIN_HEAD` equals the merge commit. If it doesn't, something else
landed on `main` in the meantime — stop and ask which commit to tag rather than guessing.

If `git pull --ff-only` fails (local `main` had diverged), stop and report — don't reset it.

### 5. Tag the new main head and push the tag

```bash
git tag "v$VERSION" "$MAIN_HEAD"
git push origin "v$VERSION"
```

(Lightweight tag, matching the existing ones.) Then find the Release run the tag triggered, filtering on
the tag so a stale or concurrent run can't be picked up. It can take a few seconds to register:

```bash
RUN=""
for i in $(seq 1 24); do
  RUN=$(gh run list --workflow release.yml --branch "v$VERSION" --event push --limit 1 --json databaseId -q '.[0].databaseId')
  [ -n "$RUN" ] && break
  sleep 5
done
echo "RUN=$RUN"
[ -n "$RUN" ] && gh run view "$RUN" --json url -q .url
```

If `RUN` is still empty after ~2 minutes, stop and report: the tag is pushed but no Release run started
(check the Actions tab — the workflow may be disabled). Don't re-push or re-tag.

### 6. Watch the Release workflow

A healthy run takes about 2 minutes, so run the watch with the Bash tool's `run_in_background: true` and a
timeout of 20 minutes (`1200000` ms), then wait for the completion notification — don't poll. The watch
output is redirected because `gh run watch` redraws the whole job table every interval; the summary after
it is what you read:

```bash
RUN=<id>
gh run watch "$RUN" --exit-status --interval 15 > /dev/null 2>&1
echo "RESULT=EXIT_$?"
gh run view "$RUN" --json status,conclusion,url,jobs \
  -q '"run: " + .status + " " + (.conclusion // "-") + "  " + .url, (.jobs[] | "  " + .name + ": " + .status + " " + (.conclusion // "-"))'
```

Then branch on the result:

- **`EXIT_0`** — the run succeeded. Confirm the Release really exists with the assets the install path
  depends on:

  ```bash
  gh release view "v$VERSION" --json url,isDraft,assets \
    -q '.url, ("draft: " + (.isDraft|tostring)), (.assets[] | "  " + .name)'
  ```

  `Emuwren-win-Setup.exe` and `SHA256SUMS.txt` must both be listed (`install.ps1` resolves the first and
  verifies it against the second), alongside the Velopack feed (`RELEASES`, the `-full.nupkg`). If either
  of the first two is missing, or the Release is a draft, report it as a problem — the run went green but
  the one-liner installer and in-app updates can't use this release.
- **Any other exit** — the job failed or was cancelled. **Stop: this is a RELEASE BUILD FAILURE.** The tag
  is pushed but **no GitHub Release was published**. Gather the evidence:

  ```bash
  gh run view "$RUN" --log-failed | tail -80
  ```

  Report back headed **`RELEASE BUILD FAILED — v$VERSION tagged, no Release published`**, with the run URL,
  which step failed, and the relevant tail of the failed log. Don't re-run, re-tag, delete the tag or
  push a fix on your own — say that the usual recovery once the cause is understood is
  `gh run rerun "$RUN" --failed` (a flaky runner) or a fix plus a new patch version (a real break), and
  let the user choose.
- **The background task timed out** (no `RESULT` line after 20 minutes) — the run is still going or stuck.
  Report the run URL and the current job status (the `gh run view` line above), and don't wait further
  unless asked.

### 7. Report back

Print, plainly:

- **`Released v$VERSION`**
- The PR URL (merged) and the squash commit SHA that was tagged.
- The Release workflow run URL and its outcome.
- The GitHub Release URL and confirmation that `Emuwren-win-Setup.exe` and `SHA256SUMS.txt` are attached.
- That local `main` is checked out and up to date, and that the branch `$BRANCH` still exists locally and
  on the remote (deleting either is the user's call).

On any stop in steps 1–6, report exactly which step stopped, why, and what state things were left in
(e.g. "PR #3 open, not merged, no tag", or "PR #3 merged, v0.2.3 tagged, Release build failed at Pack
with Velopack — no Release published").
