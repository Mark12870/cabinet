---
name: plugin-scenario
description: Write, run or debug an end-to-end runtime scenario for one Cabinet catalogue entry. Use when adding a test under `tests/Cabinet.Runtime.Tests/Scenarios/`, when an entry's version, URL or formats change, or when a scenario fails. The goal is to be sure that the plugin works for the end user.
---

# Plugin scenarios

1. Prepare the isolated runtime as `runtime-test` step 2 describes. Install, open and remove the entry only there, and
   leave every DAW alone.

2. Create `tests/Cabinet.Runtime.Tests/Scenarios/<Entry>Scenario.cs`. The entry id appears only as `Id`. The download,
   the pinned version and the formats come from the `.yml` through `InstalledEntry`.

   Only the file name and class name, `Id`, `Mix`, `Bridges`, the test name and the audio floors change between
   scenarios. `Mix` names the parameter the render drives to its maximum. Keep the test free of conditions and loops.
   `Harness.Plugin` knows `VST3`, `VST2` and `LV2`, where an LV2 bridge is the plugin's URI; a format it does not know
   has to be added to
   `ScenarioHarness.Formats` first. The origin assertion is for bridged plugins only. A plugin that has no editor of its
   own skips `VerifyEditor` altogether and says so in its test name.

3. Fill `Bridges` with one bridged file name for each format the scenario tests: the entry's VST3 and LV2, its VST2
   only when it has neither, and never its CLAP. To find the names, run the scenario once with `Bridges` empty and
   list what the install left:

   ```sh
   ROOT="${CABINET_RUNTIME_ROOT:-${XDG_CACHE_HOME:-$HOME/.cache}/cabinet-rt}"
   ls "$ROOT/tmp/scenarios/<id>/home/.vst3/cabinet/windows" \
      "$ROOT/tmp/scenarios/<id>/home/.vst/cabinet/windows"
   ```

4. Run the scenario on its own, or several together:

   ```sh
   scripts/run-scenarios.sh <Entry>Scenario [<Other>Scenario...]
   ```

   It builds, forwards every `CABINET_RUNTIME_*` and `CABINET_TRY_*` variable into the Toolbox, stops below 8 GB
   free, and prints the failed tests and totals.

   Run it in the background and wait for the completion event instead of polling. Each run downloads and installs the
   entry into a fresh home, once for the whole class. Set `CABINET_RUNTIME_REUSE_HOMES=1` on every run while you
   iterate: the next run skips the install when the kept home already holds the entry.

   To find a manager's path through sign-in, dialogs and installs, explore it in a home kept with
   `CABINET_RUNTIME_KEEP_HOMES=1` through `scripts/scenario-drive.sh <id> start <id>`, then `shot`, `click`,
   `type` (text on stdin, through Wine's own input) and `stop`. Each action takes seconds and the app stays open
   between them; write the scenario once the path is known. An Electron manager builds its sign-in and link URLs
   in its own code: `dotnet run --project tools/Cabinet.Probes -- asar-extract` on its `resources/app.asar`
   and search the extracted `build/main` script.

5. Set the audio floors from a measured run, not a guess. Start with loose floors and read each format's `render.log`,
   `parameters.txt` and `output.wav`:

   ```sh
   A="$ROOT/tmp/scenarios/<id>/artefacts"
   grep -h AUDIO_RENDER "$A"/audio/*/render.log
   grep -h EDITOR= "$A"/editor/*/probe.log
   ```

    - Confirm the `Mix` row in `parameters.txt` reads its maximum.
    - Put the `Tail` and `Peak` floors about 20 dB below the measured values, a tenth of each.
    - `signal_rms` can legitimately be near zero: a fully wet delay speaks only after the 100 ms input has ended.
    - `Render` feeds an effect a 100 ms sine and sends no MIDI. An instrument calls
      `Harness.Play(bridge, Note, display)` instead: silence in, one note held for the same 100 ms. It has no `Mix` and
      asserts no `MixChanged`. `Note` is the scenario's to choose; a drum plugin sounds only on the keys it maps, 36 for
      a General MIDI kick. An effect that needs a note as well, such as a vocoder whose carrier is a synth, calls
      `Harness.Render(bridge, Mix, Note, display)`: the sine and the note over the same 100 ms.
    - An ARA plugin, which does its work on a take, calls `Harness.RenderAsTake(bridge, Effect, display)`
      instead of `Render`. `Effect` is the name REAPER lists it under, `VST3: <name>`. Set the
      `TakeMeasurement` ranges from a measured run, and on a failure read `result.txt` and `reaper.log`
      in `$A/take/<format>/`.
    - An instrument that ships nothing to play gets content from `Content`: `Hit` writes a tone, and `Lv2State` or
      `ChunkState` writes the Carla state that points the plugin at it, passed as `Play(..., state: path)`. To learn
      what a plugin's state holds, load it in Carla with
      `PLUGIN_OPTION_USE_CHUNKS` set and `save_plugin_state` it; `DrumGizmoScenario` and
      `DecentSamplerScenario` are the two shapes, LV2 state and a JUCE chunk.
    - A plugin that stays silent until a button in its editor is pressed gets `click:` with the button's editor-relative
      positions, on `VerifyEditor` and on `Play` alike; `click.log` beside
      `render.log` shows where each press landed.

6. For a `Plugins` run, list every attempt that did not pass, a first try that a retry then passed included, with
   its reason; it works while the run is still going, and keeps those shards' artifacts in
   `~/.cache/cabinet-plugins/<run>/`:

   ```sh
   scripts/plugins-failures.sh [<run>]
   ```

   When a scenario fails on GitHub but passes in the Toolbox, reproduce it red in CI's own image at a runner's 4 CPUs
   first, and confirm it green there after the fix; the Toolbox's extra cores hide load races:

   ```sh
   scripts/runtime-ci-local.sh <Entry>Scenario [<Other>Scenario...]
   ```

   When a case fails, read that format's artefacts in `$A/editor/<format>/` and `$A/audio/<format>/`
   before changing anything. `yabridge.log`, `probe.log`, the captures and `render.log` hold the evidence. If the render
   exits with 139 (a segfault), rerun just that probe under
   `gdb -batch -ex run -ex bt` in the Toolbox. Use the scenario home and the environment that
   `ScenarioHarness.Render` sets, then map the faulting library offset with `objdump` inside the Toolbox.

   An editor that reacts to nothing, or whose presses never move a control, is often covered by something a first run
   shows: a language picker, a welcome screen, an update window. An update window is a window of its own, so
   `resting.png` may look clean while it takes every press. Look in the scenario home for what the plugin saved while it
   ran, and have the scenario's `Installed`
   override `Settle(home)` to write that answer before the editor opens. A dialog that asks for a licence, a sign-in or
   a key cannot be answered this way; that entry is set aside in `docs/TESTS.md`.

   A change to `tools/Cabinet.Probes/EditorInteraction.cs` reaches every scenario, so before it is pushed it passes
   the editor canaries, whose controls each press differently: a wide button that acts on release, a reversed knob,
   a checkbox that changes only a few pixels, an editor slow to take input. The run spends one Plugin Alliance
   activation:

   ```sh
   scripts/run-scenarios.sh PureDeessScenario InmusicSoftwareCenterScenario AtomsScenario PaInstallationManagerScenario HumanoidScenario
   ```

   `AIM=none` on an editor that draws and reacts can mean its knobs are the plugin's own settings rather than host
   parameters. Check `parameters.txt`: if nothing there is a control the editor shows, pass
   `controlsAreParameters: false` to `VerifyEditor` and say why in the scenario name.

7. Check that every scenario names a shipped entry, then run the full checks:

   ```sh
   dotnet test --project tests/Cabinet.Library.Tests --filter-class '*CatalogueTests'
   scripts/checks.sh
   ```

8. Confirm the entry has left the list of entries without a scenario:

   ```sh
   scripts/scenario-coverage.sh
   ```

9. Confirm no scenario sandbox is still running (`toolbox run --container cabinet-runtime flatpak ps`), then report the
   result. Commit only when the user asks.
