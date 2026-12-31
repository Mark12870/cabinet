using System.Text.RegularExpressions;
using System.Xml.Linq;

using Cabinet.Core;

namespace Cabinet.Core.Tests;

public class ManifestTests
{
    private static readonly string[] Lines =
        Repo.Lines("flatpak/io.github.mark12870.cabinet.yml");

    private static readonly XDocument WindowSchema =
        XDocument.Load(Repo.Path("flatpak/io.github.mark12870.cabinet.gschema.xml"));

    private static readonly HashSet<string> FinishArgs = Lines
        .Select(line => line.Trim())
        .Where(line => line.StartsWith("- --", StringComparison.Ordinal))
        .Select(line => line[2..].Split('#')[0].Trim())
        .ToHashSet(StringComparer.Ordinal);

    [Fact]
    public void TheAudioBuffersCanCrossTheBoundary()
    {
        Assert.Contains("--device=shm", FinishArgs);
    }

    [Fact]
    public void WineCanSetTheDebugRegistersIlokChecks()
    {
        Assert.Contains("--allow=devel", FinishArgs);
    }

    [Fact]
    public void DxvkSeesEachGpuOnce()
    {
        Assert.Contains(
            "--env=VK_DRIVER_FILES=/usr/lib/x86_64-linux-gnu/GL/vulkan/icd.d:/usr/lib/i386-linux-gnu/GL/vulkan/icd.d",
            FinishArgs);
    }

    [Fact]
    public void ASandboxedDawCanActivateTheBridge()
    {
        var service = $"{Layout.BridgeBusName}.service";

        Assert.Contains(
            $"- install -Dm644 {service} ${{FLATPAK_DEST}}/share/dbus-1/services/{service}",
            Lines.Select(line => line.Trim()));
    }

    [Fact]
    public void TheWrapperFallsBackToTheShimAndNotToABareWine()
    {
        var text = string.Join('\n', Lines);

        Assert.Contains(
            """sed -i 's|WINELOADER="wine"|WINELOADER="$appdir/cabinet-wine"|'""", text);
        Assert.Contains("""grep -q 'WINELOADER="$appdir/cabinet-wine"'""", text);
    }

    [Fact]
    public void TheBaseIsTheWineThatStillRunsAThirtyTwoBitWinelibHost()
    {
        Assert.Equal("org.winehq.Wine", Field("base"));
        Assert.StartsWith("stable-", Field("base-version"));
    }

    [Fact]
    public void TheRuntimeIsTheOneThatCarriesGtkFourAndLibadwaita()
    {
        Assert.Equal("org.gnome.Platform", Field("runtime"));
        Assert.Equal("org.gnome.Sdk", Field("sdk"));
    }

    [Fact]
    public void WinetricksGuiBackendIsPackaged()
    {
        Assert.Contains(Lines, line => line.Trim() == "- name: zenity");
        Assert.Contains(Lines, line => line.Trim() == "- -Dmanpage=false");
    }

    [Fact]
    public void TheExtensionsBaseDoesNotCopyAreDeclaredAgain()
    {
        string[] required =
        [
            "org.winehq.Wine.gecko",
            "org.winehq.Wine.mono",
            "org.freedesktop.Platform.Compat.i386",
            "org.freedesktop.Platform.GL32",
        ];

        var declared = Lines
            .Select(line => line.Trim().TrimEnd(':'))
            .ToHashSet(StringComparer.Ordinal);

        var undeclared = required.Where(name => !declared.Contains(name)).ToList();

        Assert.Empty(undeclared);
    }

    [Fact]
    public void EveryExtensionDownloadedWithTheAppIsMirrored()
    {
        var block = Lines
            .SkipWhile(line => line != "add-extensions:")
            .Skip(1)
            .TakeWhile(line => line.Length == 0 || line.StartsWith(' '))
            .ToList();
        var starts = block
            .Select((line, index) => (line, index))
            .Where(entry => Regex.IsMatch(entry.line, @"^  [\w.]+:$"))
            .Select(entry => entry.index)
            .Append(block.Count)
            .ToList();

        var expected = starts
            .Zip(starts.Skip(1), (from, to) => block[from..to].Select(line => line.Trim()).ToList())
            .Where(extension => !extension.Contains("no-autodownload: true"))
            .Select(extension =>
                $"runtime/{extension[0].TrimEnd(':')}/x86_64/"
                + extension.Single(line => line.StartsWith("version: ", StringComparison.Ordinal))
                    ["version: ".Length..].Trim('\''))
            .Order(StringComparer.Ordinal);

        var mirrored = Repo.Lines("scripts/mirror-extensions.sh")
            .Select(line => line.Trim())
            .Where(line => line.StartsWith("runtime/", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal);

        Assert.Equal(expected, mirrored);
    }

    [Fact]
    public void EveryPathTheCodeReachesForIsGranted()
    {
        string[] required =
        [
            "--filesystem=~/.vst3:create",
            "--filesystem=~/.vst:create",
            "--filesystem=~/.clap:create",
            "--filesystem=~/.lv2:create",
            "--filesystem=~/.local/share/yabridge:create",
            "--filesystem=~/.local/share/flatpak/overrides:ro",
            "--filesystem=~/.local/share/flatpak/repo/config:ro",
            "--filesystem=xdg-run/yabridge:create",
        ];

        var ungranted = required.Where(grant => !FinishArgs.Contains(grant)).ToList();

        Assert.Empty(ungranted);
    }

    [Fact]
    public void NoGrantReachesAnotherAppsData()
    {
        var reaching = FinishArgs
            .Where(grant => grant.StartsWith("--filesystem=~/.var/app", StringComparison.Ordinal))
            .ToList();

        Assert.Empty(reaching);
    }

    [Fact]
    public void NothingGrantsTheWholeHome()
    {
        var whole = FinishArgs
            .Where(grant => grant.Split(':')[0] is "--filesystem=home" or "--filesystem=host"
                or "--filesystem=~" or "--filesystem=host-os")
            .ToList();

        Assert.Empty(whole);
    }

    [Fact]
    public void TheCommandIsTheOneGnomeSoftwareFallsBackTo()
    {
        Assert.Equal("cabinet", Field("command"));
    }

    [Fact]
    public void TheGuiPublishDisablesSharedCompilation()
    {
        Assert.Contains(
            Lines,
            line => line.Contains("dotnet publish src/Cabinet.Gui", StringComparison.Ordinal)
                    && line.Contains("-p:UseSharedCompilation=false", StringComparison.Ordinal));
    }

    [Fact]
    public void WindowSettingsAreCompiledIntoTheApplication()
    {
        var schema = WindowSchema.Root!.Element("schema")!;
        var keys = schema.Elements("key").ToDictionary(
            key => key.Attribute("name")!.Value,
            StringComparer.Ordinal);

        Assert.Equal("io.github.mark12870.cabinet", schema.Attribute("id")!.Value);
        Assert.Equal("i", keys["window-width"].Attribute("type")!.Value);
        Assert.Equal("1100", keys["window-width"].Element("default")!.Value.Trim());
        Assert.Equal("i", keys["window-height"].Attribute("type")!.Value);
        Assert.Equal("760", keys["window-height"].Element("default")!.Value.Trim());

        var install = Array.FindIndex(
            Lines,
            line => line.Contains(
                "install -Dm644 ${FLATPAK_ID}.gschema.xml", StringComparison.Ordinal));
        var compile = Array.FindIndex(
            Lines,
            line => line.Trim()
                == "- glib-compile-schemas ${FLATPAK_DEST}/share/glib-2.0/schemas");

        Assert.True(install >= 0);
        Assert.Equal(
            "${FLATPAK_DEST}/share/glib-2.0/schemas/${FLATPAK_ID}.gschema.xml",
            Lines[install + 1].Trim());
        Assert.True(compile > install);
    }

    [Fact]
    public void TheIconCacheIsRebuiltAfterTheAppIconIsInstalled()
    {
        var icon = Array.FindIndex(
            Lines,
            line => line.Trim() == "${FLATPAK_DEST}/share/icons/hicolor/scalable/apps/${FLATPAK_ID}.svg");
        var cache = Array.FindIndex(
            Lines,
            line => line.Trim() == "- gtk4-update-icon-cache -f -t ${FLATPAK_DEST}/share/icons/hicolor");

        Assert.True(icon >= 0);
        Assert.True(cache > icon);
    }

    [Fact]
    public void CataloguePayloadArchivesAreInstalled()
    {
        Assert.Contains(
            Lines,
            line => line.Contains("for payload in \"$vendor\"*.zip", StringComparison.Ordinal));
    }

    [Fact]
    public void YabridgectlIsInstalledWithTheBridges()
    {
        Assert.Contains(
            Lines,
            line => line.Contains(
                "install -Dm755 yabridgectl-release/yabridgectl "
                + "${FLATPAK_DEST}/lib/yabridge/yabridgectl", StringComparison.Ordinal));
    }

    [Fact]
    public void APluginThatCrashesInItsOwnTeardownDoesNotTakeTheHostWithIt()
    {
        const string patch = "patches/yabridge/yabridge-teardown-guard.patch";
        var archive = Array.FindIndex(
            Lines,
            line => line.Contains("/yabridge/archive/", StringComparison.Ordinal));
        var applied = Array.FindIndex(Lines, line => line.Trim() == "path: ../" + patch);
        var guard = File.ReadAllText(Repo.Path(patch));

        Assert.True(archive >= 0);
        Assert.Equal(archive + 4, applied);
        Assert.Contains("AddVectoredExceptionHandler", guard, StringComparison.Ordinal);
        Assert.Contains("survive_access_violation([doomed]", guard, StringComparison.Ordinal);
        Assert.Contains("survive_access_violation([view]", guard, StringComparison.Ordinal);
    }

    [Fact]
    public void APluginCannotRevokeDragAndDropOnAWindowOfAnotherProcess()
    {
        const string patch = "patches/yabridge/yabridge-foreign-drag-drop.patch";
        var guard = Array.FindIndex(
            Lines,
            line => line.Trim() == "path: ../patches/yabridge/yabridge-teardown-guard.patch");
        var applied = Array.FindIndex(Lines, line => line.Trim() == "path: ../" + patch);
        var redirect = File.ReadAllText(Repo.Path(patch));

        Assert.True(guard >= 0);
        Assert.Equal(guard + 2, applied);
        Assert.Contains("GetWindowThreadProcessId(window, &owner)", redirect, StringComparison.Ordinal);
        Assert.Contains("return DRAGDROP_E_INVALIDHWND;", redirect, StringComparison.Ordinal);
        Assert.Contains("+        redirect_foreign_drag_drop_revocations();", redirect, StringComparison.Ordinal);
        Assert.Contains("GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS", redirect, StringComparison.Ordinal);
        Assert.Contains("FreeLibrary(pinned);", redirect, StringComparison.Ordinal);
        Assert.Contains("reinterpret_cast<BYTE*>(pinned) != module.modBaseAddr", redirect, StringComparison.Ordinal);
    }

    [Fact]
    public void CabinetsChainloaderLoadsCabinetsOwnYabridgeFirst()
    {
        const string patch = "patches/yabridge/yabridge-chainloader-cabinet-first.patch";
        var origin = Array.FindIndex(
            Lines,
            line => line.Trim() == "path: ../patches/yabridge/yabridge-editor-window-origin.patch");
        var applied = Array.FindIndex(Lines, line => line.Trim() == "path: ../" + patch);
        var search = File.ReadAllText(Repo.Path(patch));
        var installation = Path.GetRelativePath(
            "/home/u/.local/share/flatpak", new Layout("/home/u", "/run/user/1000").HostYabridgeDir);

        Assert.True(origin >= 0);
        Assert.Equal(origin + 2, applied);
        Assert.Contains($"\"{installation}\"", search, StringComparison.Ordinal);
        Assert.Contains("\".local/share/flatpak\" / installation", search, StringComparison.Ordinal);
        Assert.Contains("fs::path(\"/var/lib/flatpak\") / installation", search, StringComparison.Ordinal);
        Assert.Contains("const fs::path candidate = directory / name;", search, StringComparison.Ordinal);
        Assert.Contains("const fs::path candidate = directory / host_name;", search, StringComparison.Ordinal);
    }

    [Fact]
    public void AStateIsRestoredToTheInterfaceTheHostGaveItTo()
    {
        const string patch = "patches/yabridge/yabridge-state-per-interface.patch";
        var chainloader = Array.FindIndex(
            Lines,
            line => line.Trim() == "path: ../patches/yabridge/yabridge-chainloader-cabinet-first.patch");
        var applied = Array.FindIndex(Lines, line => line.Trim() == "path: ../" + patch);
        var routing = File.ReadAllText(Repo.Path(patch));

        Assert.True(chainloader >= 0);
        Assert.Equal(chainloader + 2, applied);
        Assert.Contains("+        return edit_controller_set_state(state);", routing, StringComparison.Ordinal);
        Assert.Contains("+        return component_set_state(state);", routing, StringComparison.Ordinal);
        Assert.Contains("+                                      .edit_controller = edit_controller,", routing, StringComparison.Ordinal);
        Assert.Contains("+                        !(request.edit_controller &&", routing, StringComparison.Ordinal);
    }

    [Fact]
    public void ALongPluginNameIsCutToKeepItsSocketsWithinTheLimit()
    {
        const string patch = "patches/yabridge/yabridge-short-socket-names.patch";
        var state = Array.FindIndex(
            Lines,
            line => line.Trim() == "path: ../patches/yabridge/yabridge-state-per-interface.patch");
        var applied = Array.FindIndex(Lines, line => line.Trim() == "path: ../" + patch);
        var shortening = File.ReadAllText(Repo.Path(patch));

        Assert.True(state >= 0);
        Assert.Equal(state + 2, applied);
        Assert.Contains("+    \"plugin_host_audio_thread_callback_0000.sock\";", shortening, StringComparison.Ordinal);
        Assert.Contains("+constexpr size_t max_socket_path_length = sizeof(sockaddr_un::sun_path) - 1;", shortening, StringComparison.Ordinal);
        Assert.Contains("+        socket_name << \"yabridge-\" << truncated_plugin_name << \"-\"", shortening, StringComparison.Ordinal);
    }

    [Fact]
    public void EachAraAudioReaderGetsABufferOfItsOwn()
    {
        const string patch = "patches/yabridge/yabridge-ara-unique-buffers.patch";
        var sockets = Array.FindIndex(
            Lines,
            line => line.Trim() == "path: ../patches/yabridge/yabridge-short-socket-names.patch");
        var applied = Array.FindIndex(Lines, line => line.Trim() == "path: ../" + patch);
        var naming = File.ReadAllText(Repo.Path(patch));

        Assert.True(sockets >= 0);
        Assert.Equal(sockets + 2, applied);
        Assert.Contains("+                    cfg.name = sockets_.base_dir_.filename().string() +", naming, StringComparison.Ordinal);
        Assert.Contains("+                               \"-ara-\" + std::to_string(request.ara_dc_id) +", naming, StringComparison.Ordinal);
        Assert.Contains("+                               \"-\" + std::to_string(reader_id);", naming, StringComparison.Ordinal);
    }

    [Fact]
    public void AnAraReadLargerThanItsBufferIsReadInFull()
    {
        const string patch = "patches/yabridge/yabridge-ara-full-reads.patch";
        var buffers = Array.FindIndex(
            Lines,
            line => line.Trim() == "path: ../patches/yabridge/yabridge-ara-unique-buffers.patch");
        var applied = Array.FindIndex(Lines, line => line.Trim() == "path: ../" + patch);
        var reading = File.ReadAllText(Repo.Path(patch));

        Assert.True(buffers >= 0);
        Assert.Equal(buffers + 2, applied);
        Assert.Contains("+            static_cast<int64_t>(pos + done),", reading, StringComparison.Ordinal);
        Assert.Contains("+                            static_cast<size_t>(done) * bytes_per_sample,", reading, StringComparison.Ordinal);
        Assert.Contains("+    } while (done < count);", reading, StringComparison.Ordinal);
    }

    [Fact]
    public void HostCallsRunInsideAPluginsModalLoop()
    {
        const string patch = "patches/yabridge/yabridge-modal-loop-host-calls.patch";
        var reads = Array.FindIndex(
            Lines,
            line => line.Trim() == "path: ../patches/yabridge/yabridge-ara-full-reads.patch");
        var applied = Array.FindIndex(Lines, line => line.Trim() == "path: ../" + patch);
        var posting = File.ReadAllText(Repo.Path(patch));

        Assert.True(reads >= 0);
        Assert.Equal(reads + 2, applied);
        Assert.Contains("+        bool allow_in_modal_loop = false) {", posting, StringComparison.Ordinal);
        Assert.Contains("+            post_gui_task(std::move(call_fn));", posting, StringComparison.Ordinal);
    }

    [Fact]
    public void AraModelUpdatesRunInsideAPluginsModalLoop()
    {
        const string patch = "patches/yabridge/yabridge-ara-model-updates-in-modal-loops.patch";
        var modal = Array.FindIndex(
            Lines,
            line => line.Trim() == "path: ../patches/yabridge/yabridge-modal-loop-host-calls.patch");
        var applied = Array.FindIndex(Lines, line => line.Trim() == "path: ../" + patch);
        var updates = File.ReadAllText(Repo.Path(patch));

        Assert.True(modal >= 0);
        Assert.Equal(modal + 2, applied);
        Assert.Contains("+                allow_in_modal_loop)", updates, StringComparison.Ordinal);
        Assert.Contains("+                        iface->notifyModelUpdates(dcr);", updates, StringComparison.Ordinal);
        Assert.Contains("+                    true);", updates, StringComparison.Ordinal);
    }

    [Fact]
    public void TheSocketsLandWhereTheSandboxCanReachThem()
    {
        Assert.Contains("--filesystem=xdg-run/yabridge:create", FinishArgs);
    }

    [Fact]
    public void TheYabridgeItBuildsIsPinnedAndExplained()
    {
        var documented = File.ReadAllText(Repo.Path("PATCHES.md"));
        var source = Lines.Single(line =>
            line.Contains("/yabridge/archive/", StringComparison.Ordinal));
        var reference = source
            .Split('/')[^1]
            .Replace(".tar.gz", "", StringComparison.Ordinal)
            .Trim();

        Assert.Contains($"## {reference}", documented, StringComparison.Ordinal);
    }

    [Fact]
    public void TheForksAraDependencyIsPinnedAndUsesItsPackageFiles()
    {
        var manifest = string.Join('\n', Lines);
        var source = Array.FindIndex(
            Lines,
            line => line.Contains("github.com/Celemony/ARA_API/archive/", StringComparison.Ordinal));

        Assert.Contains(Lines, line => line.Contains("-Dara=true", StringComparison.Ordinal));
        Assert.True(source >= 0);
        Assert.Matches(
            @"^ *url: https://github\.com/Celemony/ARA_API/archive/[0-9a-f]{40}\.tar\.gz$",
            Lines[source]);
        Assert.Matches(@"^ *sha256: [0-9a-f]{64}$", Lines[source + 1]);
        Assert.Equal("dest: subprojects/ara", Lines[source + 2].Trim());
        Assert.Contains(Lines, line => line.Contains("for dependency in ara ", StringComparison.Ordinal));
        var packagefiles = Array.FindIndex(
            Lines,
            line => line.Contains("subprojects/packagefiles/$dependency/meson.build", StringComparison.Ordinal));
        var header = Array.FindIndex(
            Lines,
            line => line.Contains("subprojects/packagefiles/ara/ARAInterface.h", StringComparison.Ordinal));
        var setup = Array.FindIndex(Lines, line => line.Contains("meson setup build", StringComparison.Ordinal));

        Assert.Contains(
            "cp \"subprojects/packagefiles/$dependency/meson.build\" \"subprojects/$dependency/meson.build\"",
            manifest,
            StringComparison.Ordinal);
        Assert.Contains(
            "cp subprojects/packagefiles/ara/ARAInterface.h subprojects/ara/ARAInterface.h",
            manifest,
            StringComparison.Ordinal);
        Assert.InRange(packagefiles, 0, setup - 1);
        Assert.InRange(header, 0, setup - 1);
    }

    [Fact]
    public void EveryYabridgePatchIsAppliedAndDocumented()
    {
        var documented = File.ReadAllText(Repo.Path("PATCHES.md"));
        var patches = Directory.GetFiles(Repo.Path("patches/yabridge"), "*.patch")
            .Select(Path.GetFileName)
            .ToList();

        Assert.NotEmpty(patches);
        Assert.All(patches, patch => Assert.Contains(Lines, line => line.Trim() == $"path: ../patches/yabridge/{patch}"));
        Assert.All(patches, patch => Assert.Contains($"## {patch}", documented, StringComparison.Ordinal));
    }

    [Fact]
    public void EveryCarlaPatchIsDocumented()
    {
        var documented = File.ReadAllText(Repo.Path("PATCHES.md"));
        var patches = Directory.GetFiles(Repo.Path("patches/carla"), "*.patch")
            .Select(Path.GetFileName)
            .ToList();

        Assert.NotEmpty(patches);
        Assert.All(patches, patch => Assert.Contains($"## {patch}", documented, StringComparison.Ordinal));
    }

    [Fact]
    public void EveryPatchSitsInTheFolderOfTheProjectItPatches()
    {
        Assert.Empty(Directory.GetFiles(Repo.Path("patches"), "*.patch"));
    }

    [Fact]
    public void EveryDebianInputFallsBackToTheSameFileOnTheSnapshotArchive()
    {
        const string pool = "url: https://deb.debian.org/debian/";

        var inputs = Enumerable.Range(0, Lines.Length)
            .Where(index => Lines[index].Trim().StartsWith(pool, StringComparison.Ordinal))
            .ToList();

        Assert.Equal(5, inputs.Count);
        Assert.All(inputs, index =>
        {
            Assert.Equal("mirror-urls:", Lines[index + 1].Trim());
            Assert.Matches(
                $@"^- https://snapshot\.debian\.org/archive/debian/\d{{8}}T\d{{6}}Z/"
                + System.Text.RegularExpressions.Regex.Escape(Lines[index].Trim()[pool.Length..]) + "$",
                Lines[index + 2].Trim());
        });
    }

    [Fact]
    public void EveryFileALibraryScriptTakesFromBesideItselfIsShipped()
    {
        var missing = Directory.GetFiles(Repo.Path("data/library"), "*.sh", SearchOption.AllDirectories)
            .SelectMany(script => Regex.Matches(File.ReadAllText(script), @"\$\(dirname ""\$0""\)/([\w.-]+)")
                .Select(match => (Vendor: Path.GetFileName(Path.GetDirectoryName(script)!), File: match.Groups[1].Value)))
            .Where(taken => !File.Exists(Repo.Path($"data/library/{taken.Vendor}/{taken.File}"))
                && !Lines.Any(line => line.Contains(
                    $"${{FLATPAK_DEST}}/share/cabinet/library/{taken.Vendor}/{taken.File}", StringComparison.Ordinal)))
            .Select(taken => $"{taken.Vendor}/{taken.File}");

        Assert.Empty(missing);
    }

    [Fact]
    public void TheOfflineSourcesCarryEveryRuntimePackAtThePinnedRuntime()
    {
        var pinned = XDocument.Load(Repo.Path("src/Directory.Build.props"))
            .Descendants("RuntimeFrameworkVersion").Single().Value;
        var sources = System.Text.Json.JsonDocument.Parse(Repo.Read("flatpak/nuget-sources.json")).RootElement
            .EnumerateArray()
            .Select(source => source.GetProperty("dest-filename").GetString()!)
            .ToHashSet(StringComparer.Ordinal);

        string[] packs =
        [
            "microsoft.aspnetcore.app.runtime.linux-x64",
            "microsoft.dotnet.ilcompiler",
            "microsoft.net.illink.tasks",
            "microsoft.netcore.app.host.linux-x64",
            "microsoft.netcore.app.runtime.linux-x64",
            "microsoft.netcore.app.runtime.nativeaot.linux-x64",
            "runtime.linux-x64.microsoft.dotnet.ilcompiler",
        ];

        Assert.All(packs, pack => Assert.Contains($"{pack}.{pinned}.nupkg", sources));
        Assert.All(
            sources.Where(source => source.StartsWith("microsoft.", StringComparison.Ordinal)
                                    || source.StartsWith("runtime.", StringComparison.Ordinal)),
            source => Assert.EndsWith($".{pinned}.nupkg", source));
    }

    private static string Field(string key)
    {
        var prefix = key + ":";

        var line = Lines.FirstOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal))
                   ?? throw new InvalidOperationException($"the manifest has no {key}");

        return line[prefix.Length..].Split('#')[0].Trim().Trim('\'');
    }
}
