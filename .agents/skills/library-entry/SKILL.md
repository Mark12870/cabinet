---
name: library-entry
description: Add a plugin to Cabinet's bundled Library catalogue, or retire one. Use when adding a VST, CLAP, LV2, or other catalogue entry under `data/library`, or when a vendor withdraws one.
---

# Adding a plugin to the Library

An entry is one flat `.yml` in its vendor's directory — `data/library/<vendor>/<id>.yml`,
installed to `/app/share/cabinet/library/<vendor>/` — beside that vendor's install script and
its plugins' artwork:

```
data/library/u-he/podolski.yml      the entry
data/library/u-he/podolski.jpg      screenshot, ≤1000px
data/library/u-he/podolski.png      icon, 192×192
data/library/u-he/u-he.sh           the install script its entries name
data/library/<vendor>/prefix-2.1.yml Windows only: the prefix settings for software version 2.1
data/library/u-he/logo.png          the vendor's mark, 192×192, shown on every page of theirs
```

Ids stay unique across the whole catalogue — they are what `cabinet library install <id>` takes
— and two vendors shipping the same one is refused when the library is read. `Library.Install`
does the whole install from the entry: download, checksum, unpack, link, record, bridge. Only
the unpack-or-install step in the middle is replaceable, by naming a shipped `sh` script;
everything else is fields, and a plugin needing more of them is a gap in `Library.Install` to
raise. `data/library/surge-synth-team/surge-xt.yml` is the worked example — copy it.

## Add one, step by step

**1. Look for a Linux build, and prefer it.** Find out first whether the vendor ships a manager or
installer app; if it does, say so before adding its plugins one by one. If the plugin has one that works, add that and do
**not** add the Windows one. Not a tie-break: a Windows entry costs a Wine prefix, a pinned old
runner, a DXVK install, a yabridge bridge on the audio path, and the editor click-offset bug
([yabridge#382](https://github.com/robbert-vdh/yabridge/issues/382)) that the pinned runner only
works around. Two entries for one plugin also put the same name in both sections of the page,
which reads as a choice the user has to make and is not one. Check for a `-linux`, `-lnx`,
`.tar.gz` or AppImage asset on the same release page and confirm it carries a `.vst3`, `.clap`
or `.lv2`. *Working* is the qualifier, decided the same way as everything else here — a build
that crashes, has no GUI, or ships only a standalone binary is not one, and the Windows entry is
then right. Run `scripts/plugin-opens.sh <bundle>` on it before anything else: a build that reads a
path Cabinet cannot fill, such as `/opt/<vendor>` or `/usr/share/<vendor>`, is not one either. Say
so in the commit message when that happens, so nobody re-litigates it.

**2. Pin the download.**

```sh
url=https://github.com/<owner>/<repo>/releases/download/<tag>/<asset>
curl -sSfL -O "$url" && sha256sum "$(basename "$url")"
```

- Take the asset URL for a **tag** — a moving URL turns a pinned checksum into
  a download that fails for everyone the day upstream ships.
- Compute the SHA-256 **from the file you downloaded**, never from a number the release page
  quotes. A checksum copied from the same page that served a bad file proves nothing.
- Keep the version in the filename. That is what makes a stale entry visible in a diff.
- Windows entries take an **installer `.exe`**; `Prefixes.Install` runs it under Wine. A zip of
  loose plugin files is not something an entry can install. An `.msi` is, but only through a
  `Script:` — `"$WINE" msiexec /i "$CABINET_ARCHIVE" /qn`, since `Prefixes.Install` would hand
  the database to `wine` as an executable.

Two vendors do not allow a pinned file at all — see *an account-gated download* and *one
always-current URL* below.

**3. Prefer a silent install, and measure which switch works.** Run `file` on the `.exe`: NSIS
takes `/S`, Inno `/VERYSILENT`, MSI-based ones `/qn`. Where one works, give the entry a
`Script:` that passes it — `xfer-records/serum.sh` installs all 1.9 GB of Serum 2 with nothing
to click. Measure rather than trusting the family: FabFilter's own installer supports
`/Unattended`, which needs no clicks but still shows its window. A wizard is the fallback, not
the default. A silent install takes the vendor's default paths, so **check the prefix afterwards** —
the script is the place to fail loudly when the plugin or its content did not land.

**4. Fill in the fields.** The Library page lists rows; a row opens a page of its own, and these
are what it shows. `cabinet library show <id>` renders the same facts.

```yaml
Developer: u-he              # who made it, shown under the name
Version: 1.2.3               # the pinned release, not "latest"
Licence: Freeware            # Freeware, GPL-3.0, Commercial
Licensing:                   # optional; one sentence, where the word alone would mislead
  Every download is a free, fully functional 30-day trial version.
Formats: VST3, CLAP          # what a DAW will actually find after installing
Summary: One-oscillator synth with an arpeggiator   # the row's subtitle
Description:                 # indented block, blank line between paragraphs
  Made in 2005 and still shipping. One oscillator, one filter, one envelope
  and an arpeggiator; the Linux build is u-he's own, and they call it beta.
```

`Formats` is what the plugin *installs as here*, not what the vendor's box says: u-he's freeware
ships one binary that is a VST3 for every product and also a CLAP for two of them, so
`grep -qa clap_entry` on the binary decides it, and AU and AAX never appear.

Write `Summary`, `Description` and `Licensing` by the rules in [`TEXTS.md`](TEXTS.md).

**5. Decide the prefix settings.** Everything above is a lookup; these are
decisions, and getting one wrong shows up much later as a plugin that installs and then cannot
be used. For a Windows entry they go in the vendor's `prefix-<version>.yml`, never in the entry,
which may carry none of them, nor a `Prefix:`: the prefix is named after the vendor directory,
and several Windows entries there share it with its newest config. Name each `prefix-<version>.yml` after the
version the installed software reports as `DisplayVersion` in its prefix's uninstall registry
key, open it with `Version: <that version>`, and start it at `Revision: 1`. Raise `Revision` when you edit that
file; add a new `prefix-<version>.yml` when newer software needs other settings.

- **`Runner:`** comes from the vendor's existing `prefix-<version>.yml` when there is one. Otherwise use the newest
  pinned runner that works for it: start from the runner of the nearest working entry, one on the same framework or
  installer family, since every working prefix is kept on the newest runner, and change it only for a reason the
  step 9 editor check shows. The known cases: a JUCE 8 editor needs the newest `d2d1-dcomp-*`
  runner (https://github.com/Mark12870/wine-d2d1-dcomp); from Wine 9.22 on, clicks land offset by the window's
  distance from the screen origin (yabridge#382), which `9.21` avoids. Leave `Runner` out only for a plugin with no
  editor at all.
- **`Dxvk: true`** for a JUCE editor on a *stock* runner. The symptom without it is a UI that
  draws once and then only when the window is moved; Surge XT and Dexed both need it, and DXVK
  backs up the DLLs it replaces, so the switch reverses. It is an **alternative** to the
  `d2d1-dcomp-*` runner, never a pair: DXVK replaces the `d3d11` and `dxgi` that build's
  Direct2D sits on, and together they stop the editor painting at all.
- **`Sync: esync`** on the TkG `9.21`, never `fsync`: its fsync turns every short timed wait into a busy loop that
  burns a core per waiting thread. Soda reports `( TkG Plain )` and has neither. Leave it out to inherit whatever
  launched the DAW.
- **`Env: KEY=VALUE`** for a variable the plugin needs in its Wine environment; indent one a
  line under a bare `Env:` for several. Cabinet sets it on the prefix before the installer runs,
  so it reaches the install too. Prefer it to a script writing
  `HKCU\Software\Wine\DllOverrides`.
- **`Ilok: true`** when the vendor licenses through PACE's iLok: Cabinet installs iLok License
  Manager and fails the install unless its service runs. A manager that installs License Support
  itself then finds it already there.
- **`WebView2: true`** when the installer or app embeds Edge WebView2.
- **`Winetricks: verb, verb`** for a Windows component the software needs, such as `powershell`,
  `corefonts` or `vcrun2022`.
- **`Registry:`** for `HKCU` or `HKLM` values the software reads, one `KEY\NAME=DATA` a line.
- **`Desktop: true`** for a Wine virtual desktop, when windows misplace or lose input without one.
- `SettingKeys` in `src/Cabinet.Library/LibraryEntryParser.cs` lists every prefix key; weigh each
  one against the vendor's software before settling the file.
- Put whatever the prefix should hold in a config key rather than the script: `library update`
  re-applies a changed key to installed prefixes, and a script never runs again. A script keeps
  only the steps that depend on what its install did.

`Kind: native` refuses every one of those outright: a Linux plugin is loaded by the DAW
directly, so there is no prefix, runner, DXVK, sync or environment to set.

**6. Add the artwork.** `<vendor>/<id>.png` is a 192×192 icon for the row, `<id>.jpg` a
screenshot no wider than 1000px, and `<vendor>/logo.png` the vendor's own mark, shown in a
plugin page's top-left corner — falling back to a symbolic icon when a vendor has none, not to
the plugin's own artwork.

```sh
magick shot.jpg -strip -resize '1000x600>' -quality 80 data/library/<vendor>/<id>.jpg
magick shot.jpg -strip -gravity center -crop 1:1 +repage -resize 192x192 data/library/<vendor>/<id>.png
```

An Electron app keeps its icon inside `resources/app.asar`; take it out with
`dotnet run --project tools/Cabinet.Probes -- asar-extract <app.asar> <dir>`.

Take the logo from the highest-quality image the vendor publishes, preferably one without a background; key out a
background where there is one, and recolour the mark (usually to white) where it lacks contrast against `#222226`.

Record where every image came from in `SOURCES.md` at the repo root. Give the entry a row
naming the URL the screenshot was taken from, or `captured here` and what was running; add the
id to an existing row where a vendor's entries share one source rather than opening a
near-copy. A new vendor takes a row in the second table too, naming what was keyed off or
recoloured out of its logo.

**7. Check the entry, then install it and read what landed.** `scripts/checks.sh` reads the
real `data/library`; `CatalogueTests` fails an entry before you spend an install on it. Then
install it with `scripts/rt.sh` from `runtime-test` step 4, on a headless display:

```sh
CABINET_RUNTIME_DISPLAY=<headless weston display> scripts/rt.sh library install <id>
```

An installer that never ran still exits 0, so read the prefix or the links rather than the
status. For a native entry check both directions:

```sh
ROOT="${CABINET_RUNTIME_ROOT:-${XDG_CACHE_HOME:-$HOME/.cache}/cabinet-rt}"
ls -l "$ROOT/home/.vst3" "$ROOT/home/.clap" "$ROOT/home/.vst"
scripts/rt.sh library remove <id>
```

Removal must take its own links and its `Data:` directory and leave every other one alone.

**8. Write its end-to-end scenario.** Every entry gets one. Load the `plugin-scenario` skill and
add `tests/Cabinet.Runtime.Tests/Scenarios/<Entry>Scenario.cs`, naming the entry by its id and
the bridged file each format in `Formats:` leaves. It runs in the isolated runtime, never against
your own Cabinet data. Until it exists, `scripts/scenario-coverage.sh` lists the entry and the daily
run warns about it.

**9. Prove it works.** The entry is done when its scenario's editor and audio probes pass locally
on a licensed or trial copy, as `plugin-scenario` runs them; a plugin that installs but whose
editor cannot be clicked is a broken entry. A manager entry is done when its scenario installs a
plugin through the manager and that plugin passes the same probes. Name every format or plugin you
left unproven in the hand-over, and for each the blocker that stopped it, such as a trial behind a
card.

**10. Install it.** Build the Flatpak and install it to the host as `build-and-test` describes.

## For these cases

### A withdrawn entry

Delete the entry's files, its scenario and its references; nothing migrates. Cabinet already
turns an install whose id the catalogue lost into a retired entry (`Library.Retired`): its
plugins keep working, the Library lists it under "No longer in the catalogue", `doctor` warns,
it can be removed, and it can never be installed again.

### An account-gated download

Anything behind a login is `Source: byo`.
The vendor's `prefix-<version>.yml` still carries the prefix, runner, DXVK and sync knowledge — that is most of its value —
and only the file comes from the user. **Do not try to script a login.** Omit `Url` and `Sha256`;
the error `Library.Install` raises already tells the user exactly what to pass.

```yaml
Source: byo
Account: https://account.vital.audio   # byo only; refused where Cabinet downloads it itself
```

`Account:` is the page to log in on, and both front ends offer it before asking for the file —
the CLI in the message it raises, the GUI as a row in the install dialog that opens a browser.
Leave it out when there is nothing to log into and the user simply owns an installer. A native
plugin may be `byo` too — Vital's download exists only behind an account — and then the file the
user picks is the archive Cabinet unpacks and links, with no checksum, because they fetched it
from the vendor themselves.

### One always-current URL

`Source: rolling`, and **no `Sha256` — the parser refuses one.** FabFilter serves the whole Total
Bundle from `cdn-b.fabfilter.com/downloads/fftotalbundlex64.exe`, a path with no version in it
whose bytes move with every plugin update, and publishes no checksum of its own. A number
computed here would be neither a pin (it fails every install between an upstream update and the
next release) nor a verification (it is only what one person happened to download). So a rolling
entry says so instead: both front ends warn, before the download starts, that nothing can verify
what arrives — only that it came from the vendor over HTTPS. Leave `Version` out too; there is no
pinned release to name. Use it only where the vendor really does serve one moving URL; anything
with a version in its filename stays `download`, where the checksum is real and a mismatch stops
the install.

### A native archive

Look inside before pinning it:

```sh
tar -tzf <archive> | awk -F/ 'NF<=3'     # or: unzip -Z1 <archive> | awk -F/ 'NF<=3'
```

`Library` links a `.vst3`, `.clap`, `.lv2` or `.so` found in the **top two levels**, into
`~/.vst3`, `~/.clap`, `~/.lv2` and `~/.vst` respectively, and never descends into a bundle
directory. An archive whose plugins sit deeper than that cannot be linked, and one with none at
all fails with a message saying so. LV2 is native-only: yabridge bridges VST2, VST3 and CLAP, so
`.lv2` never appears under a `Kind: windows` entry.

### An archive `tar -xf` cannot finish

When unpacking alone does not leave a loadable plugin in the top two levels, name a script.
u-he is the worked example — one `.so`, no bundle at all, and the VST3 has to be assembled — so
the seven u-he entries share `data/library/u-he/u-he.sh`. Write a new script only when an
existing one does not fit; a shared one is better than a near-copy.

```yaml
Script: u-he.sh          # a filename, not a path; it sits in the entry's own vendor directory
Data: .u-he/Podolski     # native only: a directory of the plugin's own under $HOME
```

The script is `sh -e`, run **in the destination directory**, and given:

| | |
| --- | --- |
| `CABINET_ARCHIVE` | the downloaded file, checksum already verified |
| `CABINET_DEST` | native: the empty `data/native/<id>/` it must fill |
| `CABINET_DATA` | native: `$HOME/<Data>`, created, when the entry names one |
| `CABINET_PREFIX`, `WINE` | windows: the prefix and its own Wine, plus everything `Prefixes.Wine` sets |
| `CABINET_WORK` | scratch, deleted afterwards |
| `CABINET_ID`, `CABINET_NAME` | the entry's id and display name |

A script may **not** download anything (the checksummed archive is the only input), write
outside those directories, or link into `~/.vst3` and friends — Cabinet does the linking, the
recording and the removal, which is what keeps uninstall predictable. `Data:` exists for plugins
that hardcode a path under `$HOME`: Cabinet creates it, refuses to install over one it did not
create, and deletes it on removal, so the script only fills it. A new `Data:` directory needs a
**`--filesystem=~/<dir>:create` in the manifest** beside `~/.u-he` — Cabinet holds `$HOME`
read-only, so without the grant the install fails on the first write.
