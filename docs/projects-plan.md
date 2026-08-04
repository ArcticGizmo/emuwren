# Projects — phased implementation plan

> **Status (branch `projects`):** M1–M5 implemented and committed, milestone per commit, full suite green.
> M6 (drift / config stamp / polish) is deferred by design. "Copy into project" replaced the earlier
> rename/adopt decision — see M3.


A **project** is a named set of emulators (each with the SDK packages that back it) that round-trips through
an `emuwren.json` file. You author a project from devices you already have, commit the file to a repo, and a
teammate **imports** it — Emuwren downloads the missing packages, creates the missing AVDs, and leaves the
ones you've already got alone. Every device carries a tag saying which project it belongs to.

This replaces the earlier per-emulator "Export…" button, which has been removed. That version made the
*emulator* the unit and forced an awkward "add vs. overwrite" choice on every export; making the *project*
the unit dissolves it — you export the whole set, and the file is just that set.

> The companion artefact — `docs/projects-design.html` (published as an Artifact) — shows how this should
> **feel** to a user: the Projects page, authoring, import-reconcile, and the tagged Emulators list.

---

## Concepts & data model

### The project file — `emuwren.json`

Canonical name `emuwren.json` at the repo root (a visible, hand-editable manifest — `package.json`, not a
dotfile). A `*.emuwren.json` suffix is also recognised for variants (`staging.emuwren.json`).

```json
{
  "version": 1,
  "project": "acme-web",
  "emulators": [
    {
      "name": "pixel_7_api34",
      "displayName": "Pixel 7 · API 34",
      "device": "pixel_7",
      "systemImage": "system-images/android-34/google_apis_playstore/x86_64",
      "api": "34",
      "abi": "x86_64",
      "playStore": true,
      "hardware": {
        "ramMb": 2048, "heapMb": 256, "cores": 4,
        "screenWidth": 1080, "screenHeight": 2400, "density": 420,
        "gpuMode": "auto", "coldBoot": false
      },
      "packages": [
        "system-images/android-34/google_apis_playstore/x86_64",
        "platforms/android-34"
      ]
    }
  ]
}
```

- `project` — the project id. It becomes the **AVD-name prefix**, so it must be AVD-safe
  (`[A-Za-z0-9._-]`). Validated on creation.
- `name` — the emulator's **logical** name, unique within the project. Not the on-disk AVD name.
- `hardware` — the same editable `config.ini` subset the emulator editor already exposes.
- `packages` — the device-specific packages: its system image and `platforms/android-<api>`.
  `platform-tools` and `emulator` are **not** listed — they're a precondition for Emuwren running at all,
  not something a per-device entry should restate (mirrors `SdkPackage.EssentialPaths`).

### The prefix rule (collision-free by construction)

The physical AVD name is derived:

```
physical AVD name = "<project>_<name>"      e.g.  acme-web_pixel_7_api34
```

Two projects can both want a `pixel_7_api34` and never collide on disk, because the prefix keeps them
apart. Nothing ever has to *parse* a physical name back into (project, logical) — matching always goes the
safe direction: for each known project we compute its expected physical names and test them against the
AVDs that exist. Exact set membership, no guessing.

Physical names are **always** derived — both "copy into project" (M3) and a teammate's import (M4) create a
fresh, prefixed AVD, so a project emulator's on-disk name is always `<project>_<name>`. Nothing needs an
override, and nothing is ever renamed or moved.

---

## Principles

1. **The file is the project.** Emuwren remembers a list of *known project files* (their paths, in the
   settings store); opening one reads it. There is no parallel "projects database" that can drift from the
   files on disk. This keeps a single source of truth and makes the thing trivially git-shareable, which is
   the entire point.
2. **Import reconciles; it never clobbers.** Import makes the machine *match* the project — install missing
   packages, create missing AVDs — but an AVD that already exists and **differs** is reported, not
   overwritten. People will `git pull`, re-import, and would be furious if it silently reset an emulator
   they'd tuned. Think `npm install`: create what's missing, surface what's divergent.
3. **The tag is derived, not stored.** An AVD belongs to a project if its name is one of that project's
   expected physical names. Nothing is written into the AVD to mark it (at least not in the first build —
   see M6 for an optional `config.ini` stamp). Survives AVDs being created or deleted outside Emuwren.
4. **Drift is a later feature.** Once you import and then edit a device, the file and disk disagree. A
   `git status`-style drift view is powerful but a feature of its own (M6). Until then: re-export
   overwrites, re-import reconciles.
5. **Everything destructive stays confirmed and off the UI thread**, like the rest of the app, and none of
   this goes anywhere near Teardown.

---

## What was removed

The interim per-emulator export (Core `Loadout/` types, `LoadoutStore`, the `EmulatorsViewModel` export
command + inline merge/overwrite prompt, the save-file picker delegate, its tests, `docs/loadouts.md`, and
the `JsonFile` options overload) has been backed out — the tree is clean at `main`. The **design** survives
here; M1 re-introduces a better-shaped `Project` model in its place.

---

## Milestones

Each milestone is independently shippable and testable. Read each result before starting the next.

### M1 — Project file format + model *(Core only, no UI)*

**Goal:** the `emuwren.json` format exists, reads and writes, and is fully tested.

- New `Emuwren.Core/Projects/`: `Project` (id + emulators), `ProjectEmulator` (logical `name`, device,
  image, api, abi, playStore, `AvdHardware`, packages), `ProjectStore` (atomic read/write, camelCase,
  null-omitting — reuse `JsonFile` via an options overload), `ProjectEmulator`'s `PhysicalName(projectId)`
  helper, and project-id / logical-name validation.
- `ProjectBuilder.FromAvd(AvdInfo, projectId)` — derive a `ProjectEmulator` (packages from
  `SystemImage.FromPath`, logical name = the AVD name with the project prefix stripped if present).
- **Tests:** fixture round-trip, prefix derivation, `avdName` override, validation, corrupt/empty file.
- **User-visible:** nothing yet.

### M2 — Projects page: list · create · open · export *(App)*

**Goal:** a Projects section where you can create a project, see its emulators, and export it.

- New nav section **Projects** (`Navigator`, `MainWindowViewModel`, nav gating consistent with SDK/Emulators).
- `ProjectsViewModel` + `ProjectsView`: list **known projects** (paths persisted in the settings store),
  **New project** (name it), **Open…** (file picker), a detail pane listing the project's emulators, and
  **Export** (write the whole file — no merge prompt; the set *is* the file).
- **Tests:** create / open / export against temp files and fakes.
- **User-visible:** projects exist as first-class things you can create and export.

### M3 — Build membership: copy devices into a project *(App + Core)*

**Goal:** assemble a project from devices you already have — non-destructively.

- **Copy into, not move or rename.** Adding an existing device to a project **creates a new AVD** from its
  definition, named `<project>_<name>`. Your original is untouched — you keep your version *and* gain the
  project's copy. No rename operation, no moved directories, no `avdName` override to track.
- **Shared primitive with import.** "Copy into project" and a teammate's import (M4) both materialise a
  project emulator as a fresh prefixed AVD from the recipe, so they share one call:
  `EmulatorService.CreateProjectAvd(project, emulator)` = derive a blueprint → `Create` → `SaveEdit` for the
  full hardware. Both reuse code that already exists.
- **Spec-based, not a disk clone.** The copy carries the device, image and hardware, and starts clean — no
  snapshots or user data. Consistent with what import produces (a teammate only has the recipe), and cheap
  (a few KB of config, not gigabytes of qcow2).
- Emulators page: multi-select + **Copy into project…** (pick the target). Projects page: **Copy in a
  device…** and remove-from-project.
- **Tests:** copy-into creates the prefixed AVD and leaves the source intact (against `TempAvdHome`); a name
  collision is refused with a legible message.
- **User-visible:** you turn "the devices I have" into "the project's devices" without giving up your own.

### M4 — Import = reconcile *(App + Core)*

**Goal:** a teammate clones the repo, imports `emuwren.json`, and gets the project's emulators.

- Core `ProjectReconciler`: diff project vs machine — installed packages (`SdkCatalog` /
  `SystemImageStore`), existing AVDs (`AvdStore`) — into an ordered action plan: *install package*,
  *create AVD (+ apply hardware)*, *already matches*, *differs — review*.
- Import flow: **Open…** → reconcile **preview** → run behind the existing `OperationProgressViewModel`
  checklist → install packages (`SdkService`), create AVDs (`EmulatorService.Create` + `Store.SaveEdit` for
  the full hardware). Divergent AVDs are **listed, never changed**.
- **Tests:** reconciler diff cases; import against fakes (`RecordingProcessRunner` asserting the install +
  create calls); a divergent AVD is left untouched.
- **User-visible:** import turns a checkout into a working set of devices, downloads and all.

### M5 — Tags in the Emulators list *(App)*

**Goal:** every device shows which project it's from.

- Derived project tag per AVD (match expected physical names across all known projects), rendered as a chip
  in the list row and the detail header. A device in two projects shows both.
- **Tests:** tag derivation — matched shows the chip, unmatched shows none, multi-project handled.
- **User-visible:** the Emulators page stops being an undifferentiated soup of AVDs.

### M6 — Later: drift, stamp, polish *(explicitly out of the initial build)*

- **Drift detection** — "this AVD differs from its project"; offer re-apply (project → disk) or re-export
  (disk → project).
- Optional **`emuwren.project=` stamp** in `config.ini` for rename-proof tagging.
- Re-apply divergent hardware from a project.

---

## Reuse & risk notes

- **Reused wholesale:** `AvdHardware`, `SystemImage.FromPath`, `EmulatorService.Create`,
  `AvdStore.SaveEdit`, `SdkService` install, `SystemImageStore`, `OperationProgressViewModel`, the atomic
  `JsonFile` write, the settings store, nav gating.
- **New and load-bearing:** the reconciler (M4) is the one piece with real teeth — it drives package
  downloads (GBs), so it runs behind the progress checklist, never on the UI thread. "Copy into project"
  (M3) and import (M4) share one primitive (`CreateProjectAvd`) built on the existing `Create` + `SaveEdit`,
  so nothing on disk is ever moved or renamed — the risky rename operation is gone from the plan entirely.
- **Not touched, ever:** Teardown. Copy and import create and download; they never delete or overwrite. A
  divergent device is reported, not removed.
</content>
