using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Cabinet.Ci;
using Cabinet.Core;
using Cabinet.Core.Tests;

namespace Cabinet.Runtime.Tests.Scenarios;

internal sealed class ScenarioHarness(LibraryEntry entry) : IDisposable
{
    private const string MachineGuid = "00000000-0000-4000-8000-00000000cab1";

    private static readonly TimeSpan InstallPatience = TimeSpan.FromMinutes(20);
    private static readonly TimeSpan ProbePatience = TimeSpan.FromMinutes(8);
    private static readonly TimeSpan Draining = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SessionPatience = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SessionTick = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan TakeAnalysis = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan TakeScan = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan TakePatience = TimeSpan.FromMinutes(6);
    private static readonly TimeSpan DragHover = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan DragSettle = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan DragStep = TimeSpan.FromSeconds(0.3);
    private const string Reaper = "fm.reaper.Reaper";
    private const string FlatpakSessionHelper = "/usr/share/dbus-1/services/org.freedesktop.Flatpak.service";
    private static readonly Dictionary<string, (string Extension, string Carla)> Formats = new()
    {
        ["VST3"] = (".vst3", "vst3"),
        ["VST2"] = (".vst", "vst2"),
        ["LV2"] = (".lv2", "lv2"),
    };
    private readonly string root = Path.Combine(RuntimeTestEnvironment.TemporaryDirectory, "scenarios", entry.Id);
    private static readonly HashSet<int> Slots = [];
    private int slot = -1;
    private List<string> typedFields = [];
    private string socket = "";

    public string Artefacts => Path.Combine(root, "artefacts");
    public string Home => Path.Combine(root, "home");
    private string Profiles => Path.Combine(root, "reaper");
    private string InstalledMarker => Path.Combine(Home, ".cabinet-scenario-installed");

    public bool Prepare()
    {
        var reused = RuntimeTestEnvironment.ReusesScenarioHomes && File.Exists(InstalledMarker);
        var earlierTry = SetAsideArtefacts();
        foreach (var stale in reused ? [Artefacts, Profiles] : new[] { root })
        {
            if (Directory.Exists(stale))
            {
                Directory.Delete(stale, recursive: true);
            }
        }

        Directory.CreateDirectory(Artefacts);
        if (earlierTry is not null)
        {
            Directory.Move(earlierTry, Path.Combine(Artefacts, "earlier"));
        }

        Directory.CreateDirectory(Data);
        if (!reused)
        {
            LinkInstalledRunners();
        }

        Directory.CreateDirectory(Path.Combine(Home, ".local", "share"));

        lock (Slots)
        {
            slot = Enumerable.Range(0, int.MaxValue).First(Slots.Add);
        }

        socket = Path.Combine(
            Path.GetDirectoryName(RuntimeTestEnvironment.SocketDirectory)!,
            slot.ToString(CultureInfo.InvariantCulture));
        Directory.CreateDirectory(socket);
        return reused;
    }

    private string? SetAsideArtefacts()
    {
        if (!Directory.Exists(Artefacts))
        {
            return null;
        }

        var aside = $"{root}.earlier";
        if (Directory.Exists(aside))
        {
            Directory.Delete(aside, recursive: true);
        }

        Directory.Move(Artefacts, aside);
        var older = Path.Combine(aside, "earlier");
        if (Directory.Exists(older))
        {
            Directory.Delete(older, recursive: true);
        }

        return aside;
    }

    public async Task Install(string download, Display display)
    {
        var said = await Install(display, download);
        Assert.Contains($"Downloading {download}", said, StringComparison.Ordinal);
    }

    public Task InstallFrom(string installer, Display display) => Install(display, null, installer);

    private async Task<string> Install(Display display, string? download, params string[] installer)
    {
        var phases = new InstallPhases(download);
        var result = await Run(
            "flatpak", Cabinet("install", installer), display, InstallPatience, onLine: phases.Heard);
        foreach (var (phase, taken) in phases.Finish())
        {
            Time(phase, taken);
        }

        File.WriteAllText(Path.Combine(Artefacts, "install.log"), result.Said);
        if (result.ExitCode != 0 && VendorOutage.InInstall(result.Said) is { } outage)
        {
            throw new VendorUnavailableException(outage);
        }

        Assert.True(result.ExitCode == 0, result.Said);
        BeTheOneMachine();
        File.WriteAllText(InstalledMarker, entry.Id);
        return result.Said;
    }

    private void BeTheOneMachine()
    {
        if (entry.Kind == PluginKind.Windows)
        {
            Merge($"[Software\\\\Microsoft\\\\Cryptography] 0\n\"MachineGuid\"=\"{MachineGuid}\"", "system.reg");
        }
    }

    public void Time(string step, TimeSpan taken) =>
        File.AppendAllText(
            Path.Combine(Artefacts, "timing.txt"),
            string.Create(CultureInfo.InvariantCulture, $"{step} {taken.TotalSeconds:F1}\n"));

    public Manager Open(Display display)
    {
        var shots = Path.Combine(Artefacts, "manager");
        Directory.CreateDirectory(shots);
        var info = Prepared("flatpak", Cabinet("launch"), display);
        var launch = Process.Start(info) ?? throw new InvalidOperationException("could not launch the manager");
        typedFields = [];
        return new Manager(
            launch,
            display,
            shots,
            typedFields,
            () => Run("flatpak", Cabinet("stop"), display, ProbePatience));
    }

    public string Prefix => Path.Combine(Data, "prefixes", entry.Prefix);

    public async Task OpenLink(string link, Display display)
    {
        var result = await Run(
            "flatpak", [.. Sandboxed(), "library", "open", link], display, ProbePatience);
        Assert.True(result.ExitCode == 0, result.Said.Replace(link, "<link>", StringComparison.Ordinal));
    }

    public async Task<string?> InstalledVersion(Display display)
    {
        var result = await Run("flatpak", Cabinet("show"), display, ProbePatience);
        Assert.True(result.ExitCode == 0, result.Said);
        var field = Regex.Match(result.Said, @"^\s*Installed version\s+(.+?)\s*$", RegexOptions.Multiline);
        return field.Success ? field.Groups[1].Value : null;
    }

    public async Task Set(Display display, params string[] arguments)
    {
        var result = await Run(
            "flatpak", [.. Sandboxed(), "set", entry.Prefix, .. arguments], display, ProbePatience);
        Assert.True(result.ExitCode == 0, result.Said);
    }

    public async Task Sync(Display display)
    {
        var result = await Run("flatpak", [.. Sandboxed(), "sync"], display, ProbePatience);
        Assert.True(result.ExitCode == 0, result.Said);
    }

    public async Task<string> RunInPrefix(string probe, Display display)
    {
        var executable = Path.Combine(Home, $".{probe}.exe");
        File.Copy(WineProbes.Path(probe), executable, overwrite: true);

        return await RunProgram(display, Windows(executable));
    }

    public async Task SendText(Display display, string title, int x, int y, string text)
    {
        var executable = Path.Combine(Home, ".send-input.exe");
        File.Copy(WineProbes.Path("send-input"), executable, overwrite: true);

        var input = Path.Combine(Home, $".input-{Guid.NewGuid():N}");
        await File.WriteAllBytesAsync(input, Encoding.Unicode.GetBytes(text));
        try
        {
            var result = await Run(
                "flatpak",
                [
                    .. Sandboxed(),
                    "run",
                    entry.Prefix,
                    Windows(executable),
                    Windows(input),
                    title,
                    x.ToString(CultureInfo.InvariantCulture),
                    y.ToString(CultureInfo.InvariantCulture),
                ],
                display,
                ProbePatience);
            Assert.True(result.ExitCode == 0, result.Said);
            typedFields.AddRange(text.Length > 0 ? [Manager.FieldAround(x, y)] : []);
        }
        finally
        {
            File.Delete(input);
        }
    }

    public async Task<string> RunProgram(Display display, string program, params string[] arguments)
    {
        var result = await Run(
            "flatpak", [.. Sandboxed(), "run", entry.Prefix, program, .. arguments], display, ProbePatience);
        Assert.True(
            result.ExitCode == 0,
            arguments.Aggregate(result.Said, (said, argument) => said.Replace(argument, "<argument>", StringComparison.Ordinal)));
        return result.Output;
    }

    public void Restore(string registry) => Merge(Encoding.UTF8.GetString(Convert.FromBase64String(registry)));

    public void Merge(string registry, string hive = "user.reg")
    {
        var user = Path.Combine(Prefix, hive);
        var restored = Sections(registry);
        var replaced = restored.Select(Key).ToHashSet(StringComparer.Ordinal);
        var kept = Sections(File.ReadAllText(user)).Where(section => !replaced.Contains(Key(section)));
        File.WriteAllText(user, string.Join("\n\n", [.. kept, .. restored]) + "\n");
    }

    private static List<string> Sections(string registry) =>
        [.. Regex.Split(registry, @"\n(?=\[)").Select(section => section.TrimEnd()).Where(section => section.Length > 0)];

    private static string Key(string section) => section.Split("] ", 2)[0];

    public static string Windows(string path) => @"Z:" + path.Replace('/', '\\');

    private List<string> Cabinet(string verb, params string[] arguments) =>
        [.. Sandboxed(), "library", verb, entry.Id, .. arguments];

    private List<string> Sandboxed() =>
    [
        "run",
        "--nofilesystem=home",
        $"--filesystem={Home}:create",
        $"--filesystem={InstalledApp}:ro",
        $"--env=HOME={Home}",
        $"--env=XDG_RUNTIME_DIR={RuntimeTestEnvironment.RuntimeDirectory}",
        $"--env=FLATPAK_USER_DIR={RuntimeTestEnvironment.FlatpakUserDirectory}",
        Host.App,
    ];

    public bool Holds(string format, string file)
    {
        var path = Path.Combine(ScanDir(Formats[format].Extension), file);
        return File.Exists(path) || Directory.Exists(path);
    }

    public Bridge Plugin(string format, string file) => format == "LV2"
        ? new(file, Formats[format].Carla)
        : new(Installed(Path.Combine(ScanDir(Formats[format].Extension), file)), Formats[format].Carla);

    public Task<AudioMeasurement> Render(Bridge bridge, string mix, Display display) =>
        Measure(bridge, mix, audio: true, note: -1, state: "", click: "", display);

    public Task<AudioMeasurement> Render(Bridge bridge, string mix, int note, Display display) =>
        Measure(bridge, mix, audio: true, note, state: "", click: "", display);

    public Task<AudioMeasurement> Play(
        Bridge bridge, int note, Display display, string state = "", string click = "") =>
        Measure(bridge, mix: "", audio: false, note, state, click, display);

    public async Task<TakeMeasurement> RenderAsTake(Bridge bridge, string effect, Display display)
    {
        var (input, said) = await PlayTake(bridge, effect, display, null);
        var rendered = Regex.Match(said, "^rendered (.+)$", RegexOptions.Multiline);
        return Take.Compare(input, rendered.Groups[1].Value);
    }

    public async Task<TimeSpan> LongestStallWhileDragging(Bridge bridge, string effect, Display display, TakeDrag drag)
    {
        var (_, said) = await PlayTake(bridge, effect, display, drag);
        var stall = Regex.Match(said, "^stall (.+)$", RegexOptions.Multiline);
        Assert.True(stall.Success, $"REAPER measured no stall while the note was dragged: {said}");
        return TimeSpan.FromSeconds(double.Parse(stall.Groups[1].Value, CultureInfo.InvariantCulture));
    }

    private async Task<(string Input, string Said)> PlayTake(Bridge bridge, string effect, Display display, TakeDrag? drag)
    {
        var run = drag is null ? "take" : "drag";
        var output = Path.Combine(Artefacts, run, bridge.Label);
        var profile = Path.Combine(Profiles, run, bridge.Label);
        var input = Path.Combine(output, "input.wav");
        var project = Path.Combine(output, "take.rpp");
        var script = Path.Combine(output, "render.lua");
        var said = Path.Combine(output, "result.txt");
        var watch = drag is null ? TimeSpan.Zero : drag.Hold + TakePatience / 2;
        Directory.CreateDirectory(output);
        Directory.CreateDirectory(Path.Combine(profile, ".vst3"));
        Directory.CreateDirectory(Path.Combine(profile, ".local", "share", "flatpak", "app"));
        File.CreateSymbolicLink(Path.Combine(profile, ".vst3", Path.GetFileName(bridge.Plugin)), bridge.Plugin);
        File.CreateSymbolicLink(Path.Combine(profile, ".local", "share", "flatpak", "app", Host.App), InstalledApp);
        Take.WriteVoice(input);
        File.WriteAllText(project, "<REAPER_PROJECT 0.1\n>\n");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Scenarios", "RenderTake.lua"), script, overwrite: true);

        var arguments = new List<string>
        {
            $"--config-file={FlatpakOnlyBus()}",
            "--",
            "flatpak",
            "run",
            "--no-documents-portal",
            $"--filesystem={RuntimeTestEnvironment.Root}:ro",
            $"--filesystem={root}",
            $"--filesystem={new Layout(RuntimeTestEnvironment.Home, RuntimeTestEnvironment.RuntimeDirectory).HostYabridgeDir}:ro",
            $"--env=CABINET_RUNTIME_ROOT={RuntimeTestEnvironment.Root}",
            $"--env=FLATPAK_USER_DIR={RuntimeTestEnvironment.FlatpakUserDirectory}",
            $"--filesystem={socket}:create",
            "--talk-name=org.freedesktop.Flatpak",
            $"--env=YABRIDGE_TEMP_DIR={socket}",
            $"--env=YABRIDGE_DEBUG_FILE={Path.Combine(output, "yabridge.log")}",
            $"--env=CABINET_TAKE_DIRECTORY={output}",
            $"--env=CABINET_TAKE_EFFECT={effect}",
            $"--env=CABINET_TAKE_ANALYSIS={TakeAnalysis.TotalSeconds.ToString(CultureInfo.InvariantCulture)}",
            $"--env=CABINET_TAKE_SCAN={TakeScan.TotalSeconds.ToString(CultureInfo.InvariantCulture)}",
            $"--env=CABINET_TAKE_WATCH={watch.TotalSeconds.ToString(CultureInfo.InvariantCulture)}",
            Reaper,
            "-newinst",
            "-nosplash",
            "-ignoreerrors",
            project,
            script,
        };

        ScenarioProcessResult? result = null;
        var reaper = Run(
            "dbus-run-session", arguments, display, TakePatience, info => info.Environment["HOME"] = profile);
        var dragged = drag is null ? Task.CompletedTask : Drag(display, effect, drag, said, reaper);
        try
        {
            await Task.WhenAll(dragged, reaper);
            result = await reaper;
        }
        catch (TimeoutException)
        {
        }
        finally
        {
            AwaitScenarioProcessesEnded();
            EndSession();
            File.WriteAllText(
                Path.Combine(output, "reaper.log"),
                reaper.IsCompletedSuccessfully ? reaper.Result.Said : $"REAPER did not quit within {TakePatience}");
        }

        var log = result?.Said ?? $"REAPER did not quit within {TakePatience}";
        var reported = File.Exists(said) ? File.ReadAllText(said) : "";
        Assert.True(
            Regex.IsMatch(reported, "^rendered ", RegexOptions.Multiline),
            $"REAPER rendered no take through {effect}: {reported}\n{log}");
        Assert.True(result?.ExitCode == 0, $"REAPER did not quit cleanly: {log}");
        return (input, reported);
    }

    private async Task Drag(Display display, string effect, TakeDrag drag, string said, Task<ScenarioProcessResult> reaper)
    {
        var deadline = DateTime.UtcNow + TakeScan + TakeAnalysis + DragSettle;
        while (!(File.Exists(said) && File.ReadAllText(said).Contains("watching", StringComparison.Ordinal)))
        {
            Assert.True(
                DateTime.UtcNow < deadline && !reaper.IsCompleted,
                $"REAPER never analysed the take: {(File.Exists(said) ? File.ReadAllText(said) : "")}");
            await Task.Delay(SessionTick);
        }

        var window = (await Xdotool(display, "search", "--name", Regex.Escape(effect))).Split('\n')[0];
        var editor = (await Xdotool(display, "search", "--name", "yabridge plugin")).Split('\n')[0];
        await Xdotool(display, "windowactivate", window);
        await Xdotool(display, "windowraise", window);
        await Xdotool(display, "mousemove", "0", "0");
        await Task.Delay(DragHover);
        var clicks = drag.Clicks.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (var at = 0; at < clicks.Length; at += 2)
        {
            await Xdotool(display, "mousemove", "--window", editor, clicks[at], clicks[at + 1]);
            await Task.Delay(DragHover);
            await Xdotool(display, "click", "1");
            await Task.Delay(DragHover * 2);
        }

        var output = Path.GetDirectoryName(said)!;
        var from = drag.From.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var to = drag.To.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var halfway = from.Zip(to, (start, end) => $"{(int.Parse(start, CultureInfo.InvariantCulture) + int.Parse(end, CultureInfo.InvariantCulture)) / 2}");
        await Xdotool(display, ["mousemove", "--window", editor, .. from]);
        await Task.Delay(DragHover);
        File.WriteAllText(Path.Combine(output, "dragging"), "");
        await Xdotool(display, "mousedown", "1");
        await Task.Delay(DragStep);
        await Xdotool(display, ["mousemove", "--window", editor, .. halfway]);
        await Task.Delay(DragStep);
        await Xdotool(display, ["mousemove", "--window", editor, .. to]);
        await Task.Delay(drag.Hold);
        await Run("xwd", ["-id", window, "-silent", "-out", Path.Combine(output, "held.xwd")], display, SessionPatience);
        await Xdotool(display, "mouseup", "1");
        File.WriteAllText(Path.Combine(output, "released"), "");
    }

    private async Task<string> Xdotool(Display display, params string[] arguments)
    {
        var result = await Run("xdotool", arguments, display, SessionPatience);
        Assert.True(result.ExitCode == 0, $"xdotool {string.Join(' ', arguments)} failed: {result.Said}");
        return result.Output.Trim();
    }

    private string FlatpakOnlyBus()
    {
        var bus = Path.Combine(root, "bus");
        var services = Path.Combine(bus, "services");
        var config = Path.Combine(bus, "session.conf");
        Directory.CreateDirectory(services);
        File.Copy(FlatpakSessionHelper, Path.Combine(services, Path.GetFileName(FlatpakSessionHelper)), overwrite: true);
        File.WriteAllText(config, $"""
            <!DOCTYPE busconfig PUBLIC "-//freedesktop//DTD D-Bus Bus Configuration 1.0//EN"
              "http://www.freedesktop.org/standards/dbus/1.0/busconfig.dtd">
            <busconfig>
              <type>session</type>
              <listen>unix:tmpdir=/tmp</listen>
              <servicedir>{services}</servicedir>
              <policy context="default">
                <allow send_destination="*" eavesdrop="true"/>
                <allow eavesdrop="true"/>
                <allow own="*"/>
              </policy>
            </busconfig>
            """);
        return config;
    }

    private async Task<AudioMeasurement> Measure(
        Bridge bridge, string mix, bool audio, int note, string state, string click, Display display)
    {
        var (plugin, format) = bridge;
        var binaries = Path.Combine(EditorProbe.CarlaPrefix(), "lib", "carla");
        var output = Path.Combine(Artefacts, "audio", bridge.Label);
        Directory.CreateDirectory(output);
        var wrapper = EditorProbe.Wrapper(Path.Combine(root, "bin"), display, Home, socket);

        ScenarioProcessResult result;
        try
        {
            result = await Run(
                "dotnet",
                [
                    ProbeProgram.Path,
                    "audio-render",
                    plugin,
                    format,
                    mix,
                    output,
                    binaries,
                    audio ? "1" : "0",
                    note.ToString(CultureInfo.InvariantCulture),
                    state,
                    click,
                ],
                display,
                ProbePatience,
                info =>
                {
                    var yabridge = Path.Combine(Host.Location(), "files", "lib", "yabridge");
                    info.Environment["PATH"] = $"{wrapper}:{yabridge}:/usr/bin:/bin";
                    info.Environment["WINELOADER"] = Path.Combine(yabridge, "cabinet-wine");
                    info.Environment["YABRIDGE_TEMP_DIR"] = socket;
                    info.Environment["YABRIDGE_NO_WATCHDOG"] = "1";
                    RuntimeTestEnvironment.OwnHome(info, Home);
                });
        }
        finally
        {
            EndSession();
        }

        File.WriteAllText(Path.Combine(output, "render.log"), result.Said);
        Assert.True(result.ExitCode == 0, result.Said);

        var found = Regex.Match(
            result.Output,
            @"AUDIO_RENDER=ok peak=([0-9.eE+-]+) pre_rms=([0-9.eE+-]+) signal_rms=[0-9.eE+-]+ "
            + @"tail_rms=([0-9.eE+-]+) frames=\d+ params=(\d+) mix_changed=([01])");
        Assert.True(found.Success, result.Said);

        return new AudioMeasurement(
            Number(found, 1),
            Number(found, 2),
            Number(found, 3),
            int.Parse(found.Groups[4].Value, CultureInfo.InvariantCulture),
            found.Groups[5].Value == "1");
    }

    public EditorOrigin VerifyEditor(
        Bridge bridge,
        bool controlsAreParameters = true,
        string click = "",
        string control = "",
        string press = "",
        string type = "",
        int still = 0)
    {
        var (plugin, format) = bridge;
        var shots = Unused(Path.Combine(Artefacts, "editor", bridge.Label));
        Directory.CreateDirectory(shots);
        var result = EditorProbe.RunIn(
            Home,
            socket,
            Path.Combine(shots, "yabridge.log"),
            "editor-interaction",
            new Dictionary<string, string>
            {
                ["CABINET_PROBE_TYPE"] = type,
                ["CABINET_PROBE_STILL"] = still.ToString(CultureInfo.InvariantCulture),
            },
            plugin,
            format,
            shots,
            click,
            controlsAreParameters ? "aim" : "no-aim",
            control,
            press);
        File.WriteAllText(Path.Combine(shots, "probe.log"), result.Said);
        Assert.True(result.ExitCode == 0, result.Said);

        var found = Regex.Match(
            result.Said,
            @"EDITOR=(\S+) SIZE=(\S+) COLOURS=(\d+) REACTION=([0-9.]+) NOISE=([0-9.]+) "
            + @"IDLE_MS=(\d+) OPEN_MS=(\d+) CLOSE_MS=(\d+) REMOVE_MS=(\d+) SHUTDOWN_MS=(\d+) "
            + @"BLIND=(\d+) CLOSED=(yes|no) REOPEN=(yes|no) AIM=(\S+) WINE=(\S+) TOLD=(\S+)");
        Assert.True(found.Success, result.Said);

        var colours = int.Parse(found.Groups[3].Value, CultureInfo.InvariantCulture);
        var reaction = Number(found, 4);
        var noise = Number(found, 5);
        Assert.True(colours >= 16, $"the editor held only {colours} colours: {result.Said}");
        Assert.Equal("0", found.Groups[11].Value);
        Assert.Equal("yes", found.Groups[13].Value);
        Assert.DoesNotContain("crashed while being torn down", result.Trace, StringComparison.Ordinal);

        var reacted = reaction >= 0.0005 && reaction > noise;
        var aimed = !controlsAreParameters || found.Groups[14].Value != "none";
        if (!(reacted && aimed) && VendorOutage.InPlugin(result.Trace) is { } outage)
        {
            File.WriteAllText(Path.Combine(Artefacts, VendorOutage.Record), outage);
            Assert.Skip($"{entry.Name}'s vendor is unavailable: {outage}");
        }

        Assert.True(reacted, $"the editor did not react{UnderLoad(found)}: {result.Said}");
        Assert.True(aimed, $"no control moved under the pointer: {result.Said}");
        return new EditorOrigin(found.Groups[15].Value, found.Groups[16].Value, found.Groups[14].Value);
    }

    public void VerifyPopup(Bridge bridge, (int X, int Y) open, (int X, int Y) away)
    {
        var (plugin, format) = bridge;
        var shots = Path.Combine(Artefacts, "popup", bridge.Label);
        Directory.CreateDirectory(shots);
        var result = EditorProbe.RunIn(
            Home,
            socket,
            Path.Combine(shots, "yabridge.log"),
            "editor-popup",
            plugin,
            format,
            shots,
            open.X.ToString(CultureInfo.InvariantCulture),
            open.Y.ToString(CultureInfo.InvariantCulture),
            away.X.ToString(CultureInfo.InvariantCulture),
            away.Y.ToString(CultureInfo.InvariantCulture));
        File.WriteAllText(Path.Combine(shots, "probe.log"), result.Said);
        Assert.True(result.ExitCode == 0, result.Said);

        var found = Regex.Match(
            result.Output,
            @"POPUP=(\S+) SIZE=(\d+)x(\d+) COLOURS=(\d+) CLOSED=(yes|no) EDITOR=(alive|dead)");
        Assert.True(found.Success, result.Said);
        var colours = int.Parse(found.Groups[4].Value, CultureInfo.InvariantCulture);
        Assert.True(colours >= 16, $"the popup held only {colours} colours: {result.Said}");
        Assert.Equal("yes", found.Groups[5].Value);
        Assert.Equal("alive", found.Groups[6].Value);
    }

    private static string Unused(string directory) =>
        Enumerable.Range(1, int.MaxValue)
            .Select(attempt => attempt == 1 ? directory : $"{directory}-{attempt}")
            .First(candidate => !Directory.Exists(candidate));

    private void EndSession()
    {
        Host.Retire(Host.App, socket);
        Host.Discard(socket);
    }

    private void AwaitScenarioProcessesEnded()
    {
        var deadline = DateTime.UtcNow + SessionPatience;
        while (ScenarioProcesses().Count > 0 && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(SessionTick);
        }

        foreach (var pid in ScenarioProcesses().Select(process => int.Parse(process.Split(' ')[0], CultureInfo.InvariantCulture)))
        {
            Kill(pid);
        }
    }

    private static void Kill(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            process.Kill();
        }
        catch (Exception gone) when (gone is ArgumentException or InvalidOperationException)
        {
        }
    }

    public void Dispose()
    {
        if (slot < 0)
        {
            return;
        }

        Host.KillAll(Host.App, socket);
        Host.Discard(socket);

        lock (Slots)
        {
            Slots.Remove(slot);
        }

        slot = -1;
        KeepLogs();

        if (!RuntimeTestEnvironment.KeepsScenarioHomes)
        {
            Directory.Delete(Home, recursive: true);
        }
    }

    private void KeepLogs()
    {
        var kept = Path.Combine(Artefacts, "logs");
        var logs = Path.Combine(Data, "logs");
        var prefixes = Path.Combine(Data, "prefixes");

        if (Directory.Exists(logs))
        {
            Directory.CreateDirectory(kept);
            foreach (var log in Directory.EnumerateFiles(logs, "*.log"))
            {
                File.Copy(log, Path.Combine(kept, Path.GetFileName(log)), overwrite: true);
            }
        }

        if (Directory.Exists(prefixes))
        {
            Directory.CreateDirectory(kept);
            foreach (var prefix in Directory.EnumerateDirectories(prefixes))
            {
                foreach (var log in Directory.EnumerateFiles(prefix, Layout.WineLog + "*")
                             .Concat(Directory.EnumerateFiles(prefix, Layout.LaunchLog + "*")))
                {
                    File.Copy(log, Path.Combine(kept, Path.GetFileName(prefix) + Path.GetFileName(log)), overwrite: true);
                }

                File.WriteAllText(Path.Combine(kept, Path.GetFileName(prefix) + ".boot.txt"), BootState(Path.GetFileName(prefix)));
            }
        }
    }

    private string Data => Path.Combine(Home, ".var", "app", Host.App, "data");

    private string BootState(string prefix)
    {
        var layout = new Layout(Home, RuntimeTestEnvironment.RuntimeDirectory);
        var stamp = layout.PrefixUpdateStamp(prefix);
        var shared = Path.Combine(RuntimeTestEnvironment.RuntimeDirectory, ".flatpak", Host.App, "tmp");
        string[] lines =
        [
            $"update stamp: {(File.Exists(stamp) ? File.ReadAllText(stamp).Trim() : "none")}",
            $"system32 kernel32: {File.Exists(Path.Combine(layout.PrefixSystem32(prefix), "kernel32.dll"))}",
            $"syswow64 kernel32: {File.Exists(Path.Combine(layout.PrefixSysWow64(prefix), "kernel32.dll"))}",
            $"shared tmp: {(Directory.Exists(shared) ? string.Join(' ', Directory.EnumerateFileSystemEntries(shared).Select(Path.GetFileName)) : "missing")}",
        ];
        return string.Join('\n', lines) + "\n";
    }

    private static string InstalledRunners =>
        Path.Combine(RuntimeTestEnvironment.Home, ".var", "app", Host.App, "data", "runners");

    private void LinkInstalledRunners()
    {
        var runners = Path.Combine(Data, "runners");
        Directory.CreateDirectory(runners);
        var installed = Directory.Exists(InstalledRunners)
            ? Directory.GetDirectories(InstalledRunners).Where(runner => !Path.GetFileName(runner).StartsWith('.')).ToList()
            : [];

        if (installed.Count == 0)
        {
            return;
        }

        using var link = Process.Start("cp", ["-al", .. installed, runners])
            ?? throw new InvalidOperationException("could not start cp");
        link.WaitForExit();

        if (link.ExitCode != 0)
        {
            throw new InvalidOperationException($"could not link the runners in {InstalledRunners} into {Data}");
        }
    }

    private string ScanDir(string extension)
    {
        var layout = new Layout(Home, RuntimeTestEnvironment.RuntimeDirectory);
        return entry.Kind == PluginKind.Windows ? layout.WindowsScanDir(extension) : layout.NativeScanDir(extension);
    }

    private async Task<ScenarioProcessResult> Run(
        string file,
        IReadOnlyList<string> arguments,
        Display? display,
        TimeSpan patience,
        Action<ProcessStartInfo>? configure = null,
        Action<string>? onLine = null)
    {
        var info = Prepared(file, arguments, display);
        configure?.Invoke(info);

        using var process = Process.Start(info)
            ?? throw new InvalidOperationException($"could not start {file}");
        return await Finished(process, file, patience, onLine);
    }

    private ProcessStartInfo Prepared(string file, IReadOnlyList<string> arguments, Display? display)
    {
        var info = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        RuntimeTestEnvironment.Apply(info);
        info.Environment["HOME"] = Home;
        info.Environment["XDG_DATA_HOME"] = Path.Combine(Home, ".local", "share");
        info.Environment["XDG_CONFIG_HOME"] = Path.Combine(Home, ".config");
        info.Environment["XDG_CACHE_HOME"] = Path.Combine(Home, ".cache");
        if (display is not null)
        {
            info.Environment["DISPLAY"] = display.Name;
            info.Environment.Remove("WAYLAND_DISPLAY");
        }

        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        return info;
    }

    private async Task<ScenarioProcessResult> Finished(
        Process process, string file, TimeSpan patience, Action<string>? onLine)
    {
        var output = Read(process.StandardOutput, onLine);
        var error = process.StandardError.ReadToEndAsync();
        using var deadline = new CancellationTokenSource(patience);
        try
        {
            await process.WaitForExitAsync(deadline.Token);
        }
        catch (OperationCanceledException)
        {
            var stillRunning = StillRunning();
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw new TimeoutException(
                $"{file} did not finish within {patience}; the scenario's processes still running:\n{stillRunning}\n"
                + await Leftover(process.ExitCode, output, error));
        }

        return new ScenarioProcessResult(process.ExitCode, await output, await error);
    }

    private string StillRunning()
    {
        var running = ScenarioProcesses();
        return running.Count == 0 ? "none" : string.Join('\n', running);
    }

    private List<string> ScenarioProcesses() =>
        Directory.GetDirectories("/proc")
            .Select(entry => (Pid: Path.GetFileName(entry), Environ: ProcFile(entry, "environ"), Cmdline: ProcFile(entry, "cmdline")))
            .Where(process => (process.Environ + process.Cmdline).Contains(Home, StringComparison.Ordinal))
            .Select(process => $"{process.Pid} {process.Cmdline.Replace('\0', ' ').Trim()}")
            .ToList();

    private static string ProcFile(string entry, string name)
    {
        try
        {
            return File.ReadAllText(Path.Combine(entry, name));
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    private static async Task<string> Leftover(int exitCode, Task<string> output, Task<string> error)
    {
        try
        {
            await Task.WhenAll(output, error).WaitAsync(Draining);
            return new ScenarioProcessResult(exitCode, output.Result, error.Result).Said;
        }
        catch (TimeoutException)
        {
            return "a process it started still holds its output open";
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            return $"its output could not be read: {exception.Message}";
        }
    }

    private static async Task<string> Read(StreamReader reader, Action<string>? onLine)
    {
        if (onLine is null)
        {
            return await reader.ReadToEndAsync();
        }

        var all = new StringBuilder();
        while (await reader.ReadLineAsync() is { } line)
        {
            onLine(line);
            all.AppendLine(line);
        }

        return all.ToString();
    }

    private static string InstalledApp =>
        Path.Combine(RuntimeTestEnvironment.FlatpakUserDirectory, "app", Host.App);

    private static string Installed(string path)
    {
        Require(path, "installed plugin");
        return path;
    }

    private static void Require(string path, string description)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            throw new FileNotFoundException($"{description} is missing: {path}", path);
        }
    }

    public Performance PlayThroughEditor(Bridge bridge, int note, string steps, string title, int release = 0) =>
        Played(PlayEditor(bridge, note, steps, title, "played", release), "PLAYED");

    public (Performance Played, Performance Restored) RestoreAfterPlayingThroughEditor(
        Bridge bridge, int note, string steps, string title, int release = 0)
    {
        var said = PlayEditor(bridge, note, steps, title, "restored", release, "restore");
        return (Played(said, "PLAYED"), Played(said, "RESTORED"));
    }

    private string PlayEditor(Bridge bridge, int note, string steps, string title, string label, int release, params string[] extra)
    {
        var (plugin, format) = bridge;
        var shots = Path.Combine(Artefacts, label, bridge.Label);
        Directory.CreateDirectory(shots);
        var result = EditorProbe.RunIn(
            Home,
            socket,
            Path.Combine(shots, "yabridge.log"),
            "editor-play",
            new Dictionary<string, string>
            {
                ["CABINET_PROBE_RELEASE"] = release.ToString(CultureInfo.InvariantCulture),
            },
            plugin,
            format,
            [shots, note.ToString(CultureInfo.InvariantCulture), steps, title, .. extra]);
        File.WriteAllText(Path.Combine(shots, "probe.log"), result.Said);
        Assert.True(result.ExitCode == 0, result.Said);
        return result.Said;
    }

    private static Performance Played(string said, string phase)
    {
        var found = Regex.Match(said, phase + @" BEFORE=([0-9.]+) HELD=([0-9.]+) AFTER=([0-9.]+)");
        Assert.True(found.Success, said);
        return new Performance(Number(found, 1), Number(found, 2), Number(found, 3));
    }

    private static double Number(Match found, int group) =>
        double.Parse(found.Groups[group].Value, CultureInfo.InvariantCulture);

    private static string UnderLoad(Match found)
    {
        var slowest = Math.Max(Number(found, 7), Number(found, 10)) / 1000;
        return slowest > SlowHostSeconds
            ? string.Create(CultureInfo.InvariantCulture, $" while the host was under load ({slowest:F0} s to open or shut the editor)")
            : "";
    }

    private const double SlowHostSeconds = 10;
}

internal sealed record TakeDrag(string Clicks, string From, string To, TimeSpan Hold);

internal sealed record ScenarioProcessResult(int ExitCode, string Output, string Error)
{
    public string Said => $"{Output}\nstderr:\n{Error}\nexit: {ExitCode}";
}

internal sealed record Bridge(string Plugin, string Format)
{
    public string Label { get; init; } = Format;
}

internal sealed record EditorOrigin(string Wine, string Told, string Aimed);

internal sealed record Performance(double Before, double Held, double After);

internal sealed record AudioMeasurement(
    double Peak,
    double Before,
    double Tail,
    int Parameters,
    bool MixChanged);
