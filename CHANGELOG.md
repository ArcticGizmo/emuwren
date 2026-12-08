# Changelog

All notable changes to Emuwren are documented here.
Format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

---

## [Unreleased]

---

## [v0.2.3] - 2026-12-08

### Added

- **Run doctor from Home** — the full `emuwren doctor` report, with a Copy button.
- **The doctor names the SDK folder Home checks** — and says when the CLI disagrees.

### Fixed

- **Installing platform-tools + emulator ticks off afterwards** (it had been checking a different folder).

---

## [v0.2.2] - 2026-08-04

### Changed

- **The About page's links read as words, not raw URLs** — "GitHub repository", "Report an issue on
  GitHub", "Android CLI documentation".

---

## [v0.2.1] - 2026-08-04

### Added

- **The SDK page shows whether the CLI is starting up or reading** — a long wait is the tool booting, not a hang.

### Changed

- **The SDK page trusts a recent cache instead of re-fetching** — the 600-package catalogue rarely moves.
- **The Android CLI is warmed at startup** — so the first SDK open skips its ~20-second cold start.

---

## [v0.2.0] - 2026-08-04

### Added

- **Projects** — the set of emulators a codebase needs, saved to an `emuwren.json` you commit to the repo.
- **Define an emulator for any API level** — you don't need the system image installed first, so a whole
  project can be authored before downloading anything.
- **Copy in devices you already have** — each becomes a prefixed `<project>_<name>` AVD, your originals
  left alone.
- **Import a project** — installs the missing SDK packages and creates the devices, behind the usual
  progress checklist. A device you've already tuned that *differs* is flagged, never overwritten.
- **Edit or remove emulator definitions**, the API list pulled from the SDK manager's catalogue.
- **Every device wears its project** — a chip in the Emulators list says which one it's from.

---

## [v0.1.4] - 2026-08-03

### Added

- **Empty Emulators page offers a centred "New device…" button** instead of a bare "pick a device" hint.

### Changed

- **Installing the CLI warms it up before finishing** — a "Prepare the CLI for first use" step runs the
  bundled-runtime download inside the progress window, so Home no longer hangs on "not installed" afterwards.
- **The starter-image picker shows a spinner while fetching**, not a greyed-out dropdown; the API list
  appears once there's something to pick.

---

## [v0.1.3] - 2026-08-03

### Changed

- **The "update available" notice is a blue button above Settings**, not a banner across the top — it takes
  you to the update.

---

## [v0.1.2] - 2026-08-03

### Added

- **"Add a system image" picker** — pick an API level; Emuwren installs the Google APIs x86_64 image, its
  platform and the newest build-tools to get you started.
- **"Delete the SDK" ticks and locks "Stop the adb server" for you** — adb runs from inside the SDK, so it
  has to go first.

### Changed

- **Home is a guided, numbered setup flow** — Java, the CLI, platform-tools + emulator, a system image,
  `ANDROID_HOME`, then PATH — each step knowing what's done, what's next, and what's still blocked. The old
  checks are folded in underneath.
- **The SDK manager stays hidden until platform-tools and the emulator are installed.** Six hundred packages
  are noise before then, and Home installs the two that matter.
- **The PATH-change confirmation is a side-by-side diff**, one entry per line, the single changed line
  highlighted.

### Fixed

- **"Delete the SDK" is selectable while adb is running from inside it** — it refused outright before, which
  was one catch-22 too many, since stopping adb was exactly what it wanted.

---

## [v0.1.1] - 2026-08-03

### Added

- **Teardown stops a running emulator before deleting its device** — a live one holds the disk images
  open, so the delete used to fail on locked files.
- **"Processes locking your virtual devices"** names the real handle-holder — the emulator, but equally
  Android Studio or an antivirus mid-scan — each with its own Kill button. Windows is asked who holds the
  file, rather than guessing from where a process runs.

### Fixed

- **Read-only files no longer defeat a delete.** A lone read-only `pstore.bin` used to half-delete an AVD
  and leave the remnant behind; the attribute is cleared first now. The same fix hardens "Delete the SDK",
  whose system images are read-only wholesale.
- **Teardown clears its own caches**, so the SDK page stops listing packages as "installed" seconds after
  they were deleted.

---

## [v0.1.0] - 2026-08-03

### Added

- **Install in one line of PowerShell** — `irm .../install.ps1 | iex` fetches the checksum-verified
  installer, per-user, no admin. Updates from there are in-app.
- **Setup checks with fixes attached.** Home reports the Android CLI, `ANDROID_HOME`, `platform-tools`
  on your PATH, and adb — each with a button that fixes it. And they're quick: `android info` launches the
  CLI's bundled JRE — about a second — so its result is cached against the executable it came from and
  re-read on the next load instead of paid for again. A CLI update (which moves the launcher) refreshes it.
- **Installs the Android CLI for you**, via winget or Google's own installer. No admin rights either way.
- **Sets `ANDROID_HOME` and extends your PATH.** User scope by default, so no UAC prompt; tick "for
  everyone" to set it machine-wide and Windows will ask. Both PATH edits show you the full before and
  after first.
- **A real SDK manager.** All ~600 packages, grouped by category and API level, searchable, with
  multi-select install and remove and live download progress. `platform-tools` and `emulator` lead the
  list and are tagged *essential* — nothing else works without them, and neither is findable among 604 rows.
  Every row shows its full package id, which is what search matches and what you'd type. Ids written the
  old `sdkmanager` way — `system-images;android-36;google_apis;x86_64` — find the package too, so a path
  pasted from an existing script doesn't come back empty.
- **The SDK page opens on the last list it read**, then refreshes behind it. Reading the whole repository
  index takes seconds, and the page used to spend them empty. It says how old the list is, and if the
  refresh fails you keep the old one rather than losing the page.
- **Every package operation stops the adb server first.** adb is started implicitly by almost any adb
  command, and it holds `platform-tools` open. A server that won't stop is a warning, not a dead end.
- **Packages in use are refused before the CLI sees them.** Replacing a package deletes its folder first,
  and Windows won't delete a running executable — so updating `platform-tools` with adb up made the Android
  CLI throw and write a crash report saying nothing useful. Emuwren checks first and names the process.
- **Output and errors are selectable**, so a failure can be copied out rather than retyped.
- **Create AVDs the old AVD-Manager way.** The Android CLI's `emulator create` takes only a profile name —
  no image, API, form factor, name or resources — so Emuwren builds the device itself instead: pick an
  installed system image, a form factor (phone, tablet, foldable, Wear, TV, desktop), a name, and RAM /
  heap / cores, and it writes the AVD's `config.ini` and pointer directly. No download, no `avdmanager`
  required, and it confirms the device by reading it back off disk.
- **Emulators you can configure.** RAM, VM heap, cores, resolution, density and GPU mode per AVD, plus an
  **Advanced editor for any `config.ini` key** — edit a value, add a key, remove one — written straight
  into the file. Every key Emuwren doesn't touch, and every comment, is left exactly as it was, and the
  original is kept as `config.ini.emuwren.bak`.
- **Start, cold boot, stop, wipe, screenshot and delete** your virtual devices. Deleting asks first and
  says which folder is about to go and how big it is — an AVD's disk images and user data don't come back.
- **A live logcat** with a severity floor and a tag/message filter. Stack frames survive the filter,
  which is the point of having one.
- **Teardown.** A Danger section that undoes setup — clears the environment variables (yours or everyone's)
  and the PATH entry, uninstalls the CLI, deletes its data, deletes the SDK, and deletes every virtual
  device — so setting things up can be tested more than once. Needs a tick *and* a typed confirmation, and
  it tells you what it can't undo rather than pretending.
- **Sizes on the destructive actions**, because "delete the SDK" is a different decision at 200 MB and at
  8 GB. Your `debug.keystore` and `adbkey` are never touched.
- **Teardown stops the adb server first, and refuses to delete anything a running process is holding open** —
  naming the process and its PID. adb runs out of `platform-tools`, so without this a "delete the SDK" removes
  everything except the running `adb.exe`, which is a confusing way to find out.
- **The Emulators page shows whether the adb server is running**, with a Stop button. Checking never starts
  one, which is more than can be said for `adb devices`.
- **`emuwren doctor`** prints the same setup checks headlessly and exits with the problem count.
- **`emuwren teardown-status`** prints what teardown would find, and nothing else.
- **A "what's new" window** after an update, and update notifications with in-app install.

### Notes

- Windows only, and unsigned for now.
- Codename API levels (`android-CANARY`) and dotted ones (`android-36.1`) sort where you'd expect,
  which took more effort than it sounds like it should have.

---
