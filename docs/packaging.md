# Packaging & updates

Emuwren is packaged for Windows with [Velopack](https://velopack.io). The build produces an installer
(`Setup.exe`), a portable zip, and a release feed. Updates are **notify-then-opt-in**: the launch banner
only tells you a newer version exists; the About page can download and install it. Builds are **not
code-signed** yet.

## Prerequisites

- .NET 10 SDK
- The `vpk` CLI, matching the `Velopack` NuGet version referenced by `Emuwren.App` (currently 1.2.0):
  ```sh
  dotnet tool install -g vpk
  ```

## Build a release locally

From the repo root, publish a self-contained build and pack it:

```sh
dotnet publish src/Emuwren.App/Emuwren.App.csproj -c Release -r win-x64 --self-contained true -o ./publish

vpk pack --packId Emuwren --packVersion 0.1.0 --packDir ./publish \
  --mainExe emuwren.exe --packTitle Emuwren -o ./feed
```

`./feed` then contains `Emuwren-win-Setup.exe`, `Emuwren-<version>-full.nupkg`, a portable zip, and a
`RELEASES` index. Packing a later `--packVersion` into the same `-o` directory appends to the feed and
generates a delta.

> `vpk` verifies that `VelopackApp.Build().Run()` is the first call in `Program.Main` — that hook
> handles the install/update lifecycle and must stay first.

## Cutting a release (CI)

Releases are automated by [`.github/workflows/release.yml`](../.github/workflows/release.yml), triggered
by **pushing a `v*` tag**. On a `windows-latest` runner it runs the tests, derives the version from the
tag, publishes, `vpk pack`s, generates a `SHA256SUMS.txt` describing every packed asset, and creates the
GitHub Release with the Velopack feed attached. The manual `dotnet publish` + `vpk pack` above is the
local equivalent (minus the manifest).

The `SHA256SUMS.txt` step runs **after** the pack, so it hashes exactly the bytes being uploaded, and it
fails the build if `Emuwren-win-Setup.exe` is missing or the manifest doesn't match it — a release without
a matching manifest can't be installed by the one-liner, so it's caught before publish. The manifest is
sha256sum's own format (lower-case hex, two spaces, filename), so `sha256sum -c SHA256SUMS.txt` validates a
downloaded release directory as-is.

The flow for a release:

1. Run the **`/bump-version`** skill — it bumps `<Version>` in `src/Emuwren.App/Emuwren.App.csproj` and
   writes a new `CHANGELOG.md` section from the commits since the last tag. It does not commit or tag.
2. Commit those two files.
3. Tag and push: `git tag vX.Y.Z && git push origin vX.Y.Z`. The tag is the source of truth for the
   version — the skill derives the next version from the last tag, so keep the tag and the csproj in step.

From a feature branch, the **`/release-next-version`** skill does step 3 for you. It opens the PR, gates
it on the tests (run locally, since there's no PR CI), squash-merges it, tags the new `main` head and
watches the Release workflow until the GitHub Release is published.

## Changelog

`CHANGELOG.md` (repo root, [Keep a Changelog](https://keepachangelog.com/) format) is **embedded** into
the app (`Emuwren.CHANGELOG.md`) at build time. On the first launch after an update, the app shows a
"What's new" window listing the entries newer than the version that last ran — driven by the
`LastSeenVersion` setting and toggleable from **Settings → Changelog**. It's also viewable any time from
**About → View changelog**. Parsing lives in `Emuwren.Core/Changelog/ChangelogParser.cs`.

## Install

The primary install path is the PowerShell one-liner ([`install.ps1`](../install.ps1) at the repo root):

```powershell
irm https://raw.githubusercontent.com/ArcticGizmo/emuwren/main/install.ps1 | iex
```

It resolves the latest GitHub release, fetches `SHA256SUMS.txt` + `Emuwren-win-Setup.exe`, verifies the
installer against the manifest (deleting it rather than running it on any mismatch), then hands off to
Velopack's setup. Downloading via PowerShell rather than a browser skips the mark-of-the-web, so it avoids
the SmartScreen "Windows protected your PC" dialog. Pin a version with `$env:EMUWREN_VERSION = '0.1.0'`
before the pipe, or a fork with `$env:EMUWREN_REPO`.

> **`install.ps1` must stay pure ASCII** (no BOM) — Windows PowerShell 5.1 decodes it as the system
> codepage, and a stray em dash becomes a curly quote that silently terminates a string. Run
> `tools/test-install.ps1` after editing it; it asserts ASCII purity and exercises the manifest parsing.

`Setup.exe` itself installs per-user to `%LocalAppData%\Emuwren` (no admin needed) with Start Menu + Desktop
shortcuts. `--silent` installs without UI. Uninstall via `%LocalAppData%\Emuwren\Update.exe --uninstall`
(or Add/Remove Programs).

## Update notifications

On launch the app checks a release feed and, if a newer version exists, shows a dismissible "Update
available" bar — notification only. The **About** page adds the manual path: the installed version, a
**Check for updates** button, and a **Download & install** button that applies the update and restarts.
Both surfaces share `UpdateChecker`.

- The feed defaults to Emuwren's GitHub Releases. `EMUWREN_UPDATE_FEED` (a directory path or a URL)
  overrides it, which is how you test the flow against a local folder. If the app wasn't installed via
  Velopack (e.g. run from the build output), the check is a no-op. See
  `src/Emuwren.App/Updates/UpdateChecker.cs`.
- Verify the path headlessly without launching the UI:
  ```sh
  EMUWREN_UPDATE_FEED=./feed "%LocalAppData%\Emuwren\current\emuwren.exe" check-update
  # -> "Update available: v0.2.0 — you have v0.1.0"  (when the feed has a newer release)
  ```

## Headless commands

All three are **read-only** — none of them writes to the environment or the filesystem outside the output
directory.

```sh
emuwren doctor            # the setup checks Home shows; exit code = number of problems
emuwren teardown-status   # what teardown would find; exit code = number of available actions
emuwren render <dir>      # every page, both emulator tabs, the changelog + checklist, to PNG
```

`render` uses a headless Skia platform, so the UI can be reviewed without a display:

```sh
dotnet run --project src/Emuwren.App -- render ./captures/render
```

> There is deliberately **no** `emuwren teardown`, and none may be added. Teardown runs only from a click in
> the app with a typed confirmation — a headless entry point is exactly how it would get run by accident.
> See [CLAUDE.md](../CLAUDE.md#-the-teardown-page-must-never-be-automation-tested).

## Dev vs installed

A Debug build writes to `%LOCALAPPDATA%\emuwren (Dev)` and wears a pink `DEV` badge, so running from
source can't clobber your installed copy's settings. `EMUWREN_DEV=0` forces a Debug build onto the real
store; any other value forces dev. See `Emuwren.Core/Store/AppProfile.cs`.

## Not yet done

- **Code signing** — `vpk pack` currently warns that files are unsigned. Add `--signParams` once a
  certificate is available.
- **An app icon** — `--icon` is deliberately absent from `vpk pack` until one exists.
