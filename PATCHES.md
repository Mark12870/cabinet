# yabridge patches

Cabinet builds yabridge from a pinned commit and applies the files in `patches/yabridge/` in the
order the manifest lists them. Most work around a failure that kills the Wine plugin host. When the host
dies, yabridge's plugin side aborts the DAW, or the DAW waits forever. Each section below says
what would make the patch unnecessary.

When investigating any failure covered here, check the linked upstream issues and fixes to see
whether the patch can be retired, then verify against the pinned version before removing it.

## yabridge-teardown-guard.patch

[Related discussion: yabridge#492 — Splice on Linux](https://github.com/robbert-vdh/yabridge/issues/492)

**Failure.** Some plugins fault in their own code while the host destroys them. Splice
INSTRUMENT's `hurricane::api::adapters::LoginHandler` destructor calls into a service object that
has already been freed, in about a quarter of removals.

On Wine 11.0, dispatching that access violation fails too. The collided-unwind path in
`call_seh_handlers` passes a NULL `HandlerData` to `RtlVirtualUnwind2`, which writes through it,
and the dispatch recurses until the host's main thread overflows its stack. Upstream Wine fixed
that in a55cddce98 (Wine 11.7), but the JUCE 8 runner's Wine 11.0 base does not carry it.

**Patch.** On 64-bit hosts, a vectored exception handler covers VST3 instance and view
destruction. It acts only on access violations in native code, not in Wine builtins. It resumes
after the destructor and leaves the half-destroyed object in memory.

**When it can go.** Only when the plugins stop faulting in teardown. A runner can't retire it: with
the dispatcher fixed, the same fault is unhandled and still ends the host. No deterministic test
can show this, because the fault is a race inside the plugin.

## yabridge-foreign-drag-drop.patch

[WineHQ bug 60225](https://bugs.winehq.org/show_bug.cgi?id=60225)

**Failure.** `RegisterDragDrop` stores the raw `IDropTarget` pointer in a window
property. `RevokeDragDrop` releases that pointer even when the window belongs to another process,
where the pointer means nothing, and faults.

WebView2 editors hit this every time the editor opens or closes. The WebView2 browser process
registers drag-and-drop on its window, and the plugin then revokes it on every child window of
its own. Splice INSTRUMENT does this when logged in. On Wine 11.0 the fault then recurses as
described above.

**Patch.** After the plugin loads, the host redirects every native module's import of
`ole32!RevokeDragDrop` to a wrapper. The wrapper returns `DRAGDROP_E_INVALIDHWND` for another
process's window and calls the real function otherwise. Each module stays pinned while its image is
read: JUCE plugins such as ZENOLOGY load and free `iphlpapi.dll` on other threads during their load,
and reading a freed image overflowed the host's stack.

**When it can go.** Pinned runners never change, so the fix can only arrive in a new release.
`DragAndDropTests` in `Cabinet.Runtime.Tests` runs a small probe program on the newest release of
each runner family: the bundled Wine, Kron4ek and Soda. It asserts that each still crashes. A
failing case names the release that has the fix.

Every JUCE 8 runner from wine-d2d1-dcomp 11.0-777 on is built from giang17's `d2d1-dcomp-11.0` after the fix
(fafb443f85, 2026-07-23). Upstream Wine had not fixed this as of 2026-09.

## yabridge-editor-window-origin.patch

[Tracking issue: yabridge#409 — Wine editor embedding](https://github.com/robbert-vdh/yabridge/issues/409)

[Related report: yabridge#512 — editor coordinate offsets](https://github.com/robbert-vdh/yabridge/issues/512)

**Failure.** Every bridged editor is placed one monitor width across from the wrapper window
hosting it, so the frame the DAW shows is blank and clicks land offset. See the yabridge source
note below for the measurements.

yabridge already forces the Wine window back to `0,0` in its `XCB_CONFIGURE_REQUEST` handler, but
that handler never runs: an editor trace over a full session records **zero** `ConfigureRequest`
events, although the wrapper does select `XCB_EVENT_MASK_SUBSTRUCTURE_REDIRECT`.

**Patch.** Pins the same invariant at the three points a trace proves do fire: `Editor::resize`,
the `ReparentNotify` handler, and immediately after the synthetic `ConfigureNotify` that tells
Wine where its window is. The wrapper exists only to host that one window, so its origin is the
only correct position, and Wine's own idea of the position is the wrapper's absolute origin —
putting the window there makes the two agree, which is what mouse coordinates depend on.

**When it can go.** When `ConfigureRequest` reaches yabridge's handler, or upstream keeps the
window at the origin itself. `EditorTests` covers it, and is what to re-run to find out: building
this tree with only this patch unwired was measured on 2026-09-16, and all six cases failed by
exactly `+1920` in both geometry and click accuracy. The patch is load-bearing, not belt and
braces.

**A prefix setting can replace it, and was measured too.**
`HKCU\Software\Wine\X11 Driver` `UseXRandR=N` stops Wine enumerating monitors through XRandR, so
it sees one screen rather than a layout whose second origin is at 1920, and the constant it was
adding disappears — which is why the offset was 1920 wherever the window sat. On the unpatched
build, setting it in one prefix passed exactly that prefix's two cases and left the rest failing;
setting it in all three passed all six.

It was not taken, because it is per prefix rather than one place: every existing prefix would need
it and `Prefixes.Create` would have to set it for new ones, with a migration for the prefixes
already on disk. Turning XRandR off also costs Wine its display-mode and DPI handling, which three
editors opening at their natural size does not clear for a whole catalogue. Revisit it as a
considered change, not as a swap.

## yabridge-chainloader-cabinet-first.patch

[Related discussion: yabridge#135 — Flatpak compatibility](https://github.com/robbert-vdh/yabridge/issues/135)

**Failure.** A DAW outside Flatpak loads Cabinet's chainloader copies from `~/.vst*/cabinet`. The
chainloader finds `libyabridge-*.so` only through `yabridge-host.exe` on `$PATH` or in
`$XDG_DATA_HOME/yabridge`, then `dlopen` and `/usr/lib*`, and never beside itself. The library then
looks for `yabridge-host.exe` beside the plugin before that same search. Host links published beside
the plugins do not survive: `yabridgectl sync` prunes every `.so` without a `.dll`, including
`yabridge-host.exe.so`, and the host wrapper left behind starts Wine on a file that is gone, so
yabridge's watchdog aborts the DAW. Every yabridge
install puts the same file names in `~/.local/share/yabridge`, so Cabinet could only use that
directory by displacing another yabridge, or by letting another yabridge run Cabinet's prefixes
with its own Wine.

Not a setting: `yabridge.toml` has no library path, `yabridgectl set --path` only says where
yabridgectl copies chainloaders from, and the variables the search reads belong to the DAW. RUNPATH
on the copies reaches only the `dlopen` step, after another yabridge has already won.

**Patch.** `get_cabinet_yabridge_directories()` names Cabinet's installed library directory, the
user installation and then the system one, both through `current/active`. The chainloader looks
for the library there first, and the library for the host, and both otherwise search exactly as
upstream does.

**When it can go.** When upstream yabridge looks for its library beside the chainloader, or offers
a setting for it. `ManifestTests` keeps the path equal to `Layout.HostYabridgeDir`.
Unwiring it breaks every Windows plugin in a native DAW unless another yabridge happens to be
installed, and then those plugins run under that one's Wine.

## yabridge-state-per-interface.patch

**Failure.** `setState` and `getState` exist in both `IComponent` and `IEditController`, and
yabridge's proxy implements them once. The Wine host then calls the component's whenever the
object has one, on the assumption that no object implements both. Kontakt 8's object does, with
a controller that ignores an empty state. A DAW restoring a project restores the component, then
hands the controller its own state, which a project saved on Windows stores empty. yabridge passes
that empty stream to the component instead, and Kontakt clears the instrument it has just loaded.
Saves made through yabridge store the component's state for the controller too, which is why only
projects made on Windows open empty. A Phase Plant project saved on Windows reaches the same path
in Bitwig, where the component rejects the empty stream; that case was not tested.

**Patch.** Each interface forwards to its own function in the proxy, the message carries which one
the host called, and the Wine host calls that interface when the object has it. An object with
only one of the two, or with one class behind both, is called exactly as before. Projects saved
before the patch hand Kontakt's controller the component's state, which it ignores: on 2026-10-03
they reopened with the instrument in REAPER, and Carla, which always does this, restored a loop.

**When it can go.** When upstream yabridge tells the two interfaces apart.

## yabridge-short-socket-names.patch

[yabridge#387](https://github.com/robbert-vdh/yabridge/issues/387)

**Failure.** yabridge names each plugin's socket directory `yabridge-<plugin name>-<8 random
characters>` inside `YABRIDGE_TEMP_DIR`, which Cabinet sets to `/run/user/<uid>/yabridge`. A Unix
socket path holds at most 107 bytes, so a name over about 21 characters can push the longest socket
past it. `BBC Symphony Orchestra (64 Bit)` reached 108: the Wine host died with `File name too
long` before creating its audio processor socket, and REAPER froze waiting for it.

**Patch.** The name is only a label, so it is cut to whatever length keeps the longest socket
yabridge creates, `plugin_host_audio_thread_callback_<four digits>.sock`, within the limit for the
actual temporary directory, without splitting a UTF-8 character; the random characters still keep
each directory unique. Shorter names are unchanged. The Spitfire Audio scenario, whose socket
directory is two bytes longer than a DAW's, loads, plays and edits BBC Symphony Orchestra with it.

**When it can go.** When upstream yabridge keeps its socket paths within the limit.

## yabridge-ara-unique-buffers.patch

[ARA proposal: yabridge#500](https://github.com/robbert-vdh/yabridge/pull/500)

**Failure.** Each ARA controller starts its reader IDs at 1, but shared-memory names contain only
that ID. With `O_CREAT`, overlapping controllers open the same object. A controlled two-project
REAPER/Melodyne test confirmed the shared inode. Wine or prefix settings cannot change names
constructed inside the native DAW.

**Patch.** Add bridge and controller identities to the reader's name. The Wine host already opens
the name supplied in the reply, so no message format changes. Holding one reader open while
starting another now produces distinct names and inodes.

**When it can go.** When the pinned ARA branch names buffers uniquely. Native and Flatpak REAPER
also reopened and rendered the saved Player-mode ARA projects successfully.

## yabridge-ara-full-reads.patch

[ARA proposal: yabridge#500](https://github.com/robbert-vdh/yabridge/pull/500)

**Failure.** The Wine host's `readAudioSamples` cuts a request to its reader's shared buffer, 65,536
frames per channel, and copies only that much. It still reports success, so the
plugin uses buffers that are mostly unwritten. Auto-Align Post 2 asks 262,144 frames per overview
read, and its waveform showed separate bars where the audio was continuous. On a stereo 44.1 kHz
run its readers stopped 125,600 frames short of each source's end. Nothing outside yabridge
reaches that call.

**Patch.** Read in buffer-sized chunks until the request is filled, copying each to its offset.
Requests that fit the buffer still take one message, and no message format changes.

**When it can go.** When the pinned ARA branch fills a read larger than its buffer. With the patch,
the same Flatpak REAPER run read all twelve sources to their end, drew continuous overviews and
aligned all six lav clips.

## yabridge-modal-loop-host-calls.patch

[Upstream pull request: yabridge#538](https://github.com/robbert-vdh/yabridge/pull/538)

**Failure.** The Wine host runs host calls that need the GUI thread from its IO context. While a
plugin runs its own message loop on that thread, a menu, dialog or mouse drag, those calls wait
until it returns, and the DAW's thread waits with them. The pull request reports REAPER waiting
on `getState` while a plugin's menu is open.

**Patch.** The upstream pull request, unchanged: state, focus and sizing calls are posted to a
message-only window, which any message loop on the GUI thread dispatches.

**When it can go.** When the pinned yabridge contains #538.

## yabridge-ara-model-updates-in-modal-loops.patch

[Builds on: yabridge#538](https://github.com/robbert-vdh/yabridge/pull/538)

**Failure.** REAPER calls ARA's `notifyModelUpdates` several times a second from its main
thread. Melodyne runs its own message loop while a note is dragged, so each drag froze REAPER
for its full length, and GNOME offered to force-quit it. In Flatpak REAPER on the 9.21, 11.0
and 11.17 runners a 15.6 s drag stalled its main thread for 15.6 s. #538 leaves ARA calls on
the outer loop.

**Patch.** `notifyModelUpdates` takes #538's modal-loop path, as REAPER's own timer call would
run inside the plugin's loop on Windows. Other ARA calls are unchanged.

**When it can go.** When the pinned yabridge lets ARA model updates through a plugin's modal
loop.

# The yabridge Cabinet builds

The manifest pins one yabridge commit, and `ManifestTests` requires that commit to be named
here with a reason. Cabinet used to ship yabridge's prebuilt `5.1.1` release; `37a1dbe`
(2026-09-05) moved to a source build, which is what makes the patches above possible.

## 6b59b7af8e5f183481ccc559148d7a03f9e8673f

[`samuel-asleep/yabridge`, `ara2-support`](https://github.com/samuel-asleep/yabridge/tree/ara2-support),
the branch of [yabridge#500](https://github.com/robbert-vdh/yabridge/pull/500), adds VST3 ARA bridging for hosts such as REAPER. This experimental pin includes the former
`ba7022df0aee1e91cde62d7f0e940d3bc43a82b0` pin and upstream master up to 2026-11-08, and every
earlier Cabinet patch still applies.
The manifest enables ARA and bundles its pinned API with the fork's ABI-adjusted header.

[yabridge#409](https://github.com/robbert-vdh/yabridge/issues/409)

The former pin came from `robbert-vdh/yabridge`'s `new-wine10-embedding` branch:
`5.1.1` (Nov 2024) predates Wine 9.22's editor-embedding changes, and on
it a bridged editor drew but received absolute screen coordinates where it expected
client-relative ones, so clicks landed offset by the window's distance from the screen origin.
Cabinet's runners are Wine 9.21-tkg, 11.0 and 11.17-tkg.

**Defect found and fixed on 2026-09-16**, by
`patches/yabridge/yabridge-editor-window-origin.patch` above. Every bridged editor was placed one monitor
width across from the window hosting it — `+1920+0` on a 4480x1440 X screen, for VST2 and VST3
alike. The plugin rendered the whole time; it rendered off the frame, so the frame was flat grey,
and because Wine converts screen coordinates to client ones using the position it was given,
every click landed the same distance out.

Only **VST2** looked broken in a DAW, because `check_size_mismatch` is polled from `vst3.cpp` and
pulls a VST3 editor back into agreement. VST2 has no such path, and `Editor::resize` set the Wine
window's size but never its position. `EditorTests` covers both halves and both formats.

This is the same embedding problem the branch set out to fix, not a separate one and not
something Cabinet owns: the coordinate is still wrong, it now misplaces the window rather than
the clicks, and VST3 hides it. Aalto's editor drew on `5.1.1` on 2026-08-17, so what changed is
which symptom shows. Fixing it belongs upstream in #409, and the editor coverage in
`docs/TESTS.md` goes green once it is. Neither patch above applies to the `5.1.1` tree.

# Carla patches

The runtime tests build Carla from a pinned commit (`docs/TESTS.md`), and
`scripts/setup-runtime-tests.sh` applies every file in `patches/carla/` to it. They change the test
host only, never what Cabinet ships, and each brings it closer to what a DAW does.

## carla-vst3-view-removed.patch

[Related report: Carla#1853 — crashes on close/removal](https://github.com/falkTX/Carla/issues/1853)

**Failure.** When Carla opens a VST3 editor in a window of its own, it never marks the view
attached, so removing the plugin skips `set_frame(nullptr)` and `IPlugView::removed()`, and the
plugin is destroyed with its editor still attached.

**Patch.** Marks the view attached once `attached()` succeeds, so removal detaches it first.

**When it can go.** When the pinned Carla sets the flag itself.

## carla-vst3-component-state.patch

[Related report: Carla#1614 — Roland VST3 editor crashes](https://github.com/falkTX/Carla/issues/1614)

**Failure.** Carla never calls `IEditController::setComponentState`, which DAWs call after
connecting a plugin's component and controller. ZENOLOGY links its controller to its processor
only there, so under Carla its editor dereferences null in `IPlugView::attached` and the Wine host
dies. Carla's state stream also refuses `seek` and `tell` while it is written, which Valhalla
Supermassive's and SINE Player's VST3 `getState` use.

**Patch.** After connecting the two halves, hands the component's state to the controller through
`setComponentState`, and makes the stream seekable while written, writing at its position.

**When it can go.** When the pinned Carla syncs component state on load. The Roland scenario's
editor check fails without it.
