namespace Cabinet.Core;

public sealed record Prefix(
    string Name, string Path, bool Initialised, string Runner, string? Dxvk, string? Ilok,
    SyncMode Sync, bool Desktop, string? WebView2 = null)
{
    public IReadOnlyList<string> Traits
    {
        get
        {
            List<string> traits = [Initialised ? Runner : "not initialised"];

            if (Sync != SyncMode.System)
            {
                traits.Add(PrefixSettings.Word(Sync));
            }

            if (Dxvk is not null)
            {
                traits.Add($"DXVK {Dxvk}");
            }

            if (Ilok is not null)
            {
                traits.Add($"iLok {Ilok}");
            }

            return traits;
        }
    }

    public bool Matches(string? search) => TextSearch.Matches(search, [Name]);
}

public sealed partial class Prefixes(Layout layout, IProcessRunner runner)
{
    private readonly Runners runners = new(layout, runner);
    private readonly Dxvk dxvk = new(layout, runner);
    private readonly Ilok ilok = new(layout, runner);
    private readonly WebView2 webView2 = new(layout, runner);
    private readonly VirtualDesktop desktop = new(layout, runner);
    private readonly PrefixSettings settings = new(layout);

    private const string Unattended = "mscoree=d;mshtml=d";

    private static readonly string[] UpdateWithoutStartupPrograms = ["--update", "--restart"];

    private static readonly IReadOnlyList<string> NoCrashDialog =
        ["reg", "add", @"HKCU\Software\Wine\WineDbg", "/v", "ShowCrashDialog", "/t", "REG_DWORD", "/d", "0", "/f"];

    public IReadOnlyList<Prefix> List() => [.. Names().Select(Describe)];

    public IReadOnlyList<string> Names() => [.. Directories().Where(Layout.IsName)];

    public IReadOnlyList<string> Unnamed() =>
        [.. Directories().Where(name => !Layout.IsName(name) && !Staging.Owns(name))];

    private IEnumerable<string> Directories() =>
        Directory.Exists(layout.PrefixesDir)
            ? Directory.EnumerateDirectories(layout.PrefixesDir)
                .OrderBy(path => path, StringComparer.Ordinal)
                .Select(path => Path.GetFileName(path))
            : [];

    public string RunnerOf(string name)
    {
        var marker = layout.PrefixRunnerFile(name);

        return File.Exists(marker)
            ? File.ReadAllText(marker).Trim() is var recorded && Layout.IsName(recorded)
                ? recorded
                : Layout.BundledRunner
            : Layout.BundledRunner;
    }

    public void SetRunner(string name, string runnerName)
    {
        RequireExisting(name);

        using var claim = Claim(name, $"give {name} a different Wine");
        var resolved = runners.Resolve(runnerName);
        var marker = layout.PrefixRunnerFile(name);

        if (resolved.Bundled)
        {
            File.Delete(marker);
            return;
        }

        File.WriteAllText(marker, resolved.Name + Environment.NewLine);
    }

    public void MoveToRunner(string name, string runnerName, Action<string>? onOutput = null)
    {
        using var claim = Claim(name, $"give {name} a different Wine");
        var marker = layout.PrefixRunnerFile(name);
        var previous = File.Exists(marker) ? File.ReadAllText(marker) : null;
        SetRunner(name, runnerName);

        try
        {
            var updated = Update(name, onOutput);
            if (!updated.Ok)
            {
                throw new InvalidOperationException($"wineboot exited with {updated.ExitCode}");
            }
        }
        catch
        {
            try
            {
                Run(name, "wineserver", ["-k"]);
            }
            finally
            {
                if (previous is null)
                {
                    File.Delete(marker);
                }
                else
                {
                    File.WriteAllText(marker, previous);
                }
            }

            throw;
        }
    }

    public string? NewNameProblem(string name) =>
        name.Length == 0 ? "A new prefix needs a name"
        : !Layout.IsName(name) ? "One word of a path, not starting with a dot"
        : Directory.Exists(layout.PrefixPath(name)) ? $"A prefix named {name} is already there"
        : null;

    public Prefix Create(string name, string? runnerName = null, Action<string>? onOutput = null)
    {
        if (Directory.Exists(layout.PrefixPath(name)))
        {
            throw new InvalidOperationException($"a prefix named {name} is already there");
        }

        return Prepare(name, runnerName, onOutput);
    }

    private bool Boot(string name, Action<string>? onOutput) =>
        RunMaintenance(name, "wineboot", ["--init"], onOutput, Unattended).Ok &&
        File.Exists(Path.Combine(layout.PrefixSystem32(name), "kernel32.dll")) &&
        File.Exists(Path.Combine(layout.PrefixSysWow64(name), "kernel32.dll"));

    internal Prefix Prepare(string name, string? runnerName, Action<string>? onOutput)
    {
        var path = layout.PrefixPath(name);
        Directory.CreateDirectory(path);

        using var claim = Claim(name, $"set {name} up");

        if (runnerName is not null)
        {
            SetRunner(name, runnerName);
        }

        if (!Directory.Exists(Path.Combine(path, "dosdevices")))
        {
            if (!Boot(name, onOutput))
            {
                Run(name, "wineserver", ["-k"]);
                Run(name, "wineserver", ["-w"]);
                File.Delete(layout.PrefixUpdateStamp(name));
                if (!Boot(name, onOutput))
                {
                    throw new InvalidOperationException($"Wine could not finish setting up '{name}'");
                }
            }

            var quiet = RunRegistry(name, NoCrashDialog, onOutput);
            if (!quiet.Ok)
            {
                throw new InvalidOperationException(
                    $"could not turn off Wine's crash dialog in '{name}' (exit code {quiet.ExitCode})");
            }
        }

        ContainProfile(name);
        HoldWebView2Baseline(name);

        foreach (var directory in layout.PrefixPluginDirs(name))
        {
            Directory.CreateDirectory(directory);
        }

        return Describe(name);
    }

    private void HoldWebView2Baseline(string name)
    {
        var saved = new PrefixRegistry(layout);

        foreach (var (path, data) in WebView2.Baseline.Where(pair => saved.Saved(name, pair.Key) is null))
        {
            PrefixRegistry.EnsureSet(RunRegistry(name, ["reg", .. PrefixRegistry.Adding(path, data)]), name, path);
        }
    }

    public void ContainProfile(string name)
    {
        var users = Path.Combine(layout.PrefixPath(name), "drive_c", "users");

        if (!Directory.Exists(users))
        {
            return;
        }

        var inside = Path.GetFullPath(layout.PrefixPath(name)) + Path.DirectorySeparatorChar;

        foreach (var profile in Directory.EnumerateDirectories(users))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(profile))
            {
                if (new DirectoryInfo(entry).LinkTarget is not { } target
                    || Resolve(entry, target).StartsWith(inside, StringComparison.Ordinal))
                {
                    continue;
                }

                File.Delete(entry);
                Directory.CreateDirectory(entry);
            }
        }
    }

    private static string Resolve(string link, string target) =>
        Path.GetFullPath(
            Path.IsPathRooted(target)
                ? target
                : Path.Combine(Path.GetDirectoryName(link)!, target));

    private Prefix Describe(string name) =>
        new(
            name,
            layout.PrefixPath(name),
            Directory.Exists(Path.Combine(layout.PrefixPath(name), "dosdevices")),
            RunnerOf(name),
            dxvk.InstalledIn(name),
            ilok.InstalledIn(name),
            settings.Sync(name),
            desktop.EnabledIn(name),
            webView2.InstalledIn(name));

    public void Delete(string name, Action<string>? onOutput = null)
    {
        RequireExisting(name);
        var path = layout.PrefixPath(name);
        using var claim = Claim(name, $"delete {name}");

        using (var deleting = Staging.Create(layout.PrefixesDir, "prefix"))
        {
            Directory.Move(path, Path.Combine(deleting.Path, name));
        }

        onOutput?.Invoke($"Deleted {path}");
        Bridge(onOutput);
    }

    private void RequireExisting(string name)
    {
        if (!Directory.Exists(layout.PrefixPath(name)))
        {
            throw new DirectoryNotFoundException($"no such prefix: {name}");
        }
    }

    public void Bridge(Action<string>? onOutput = null) =>
        new Yabridgectl(layout, runner).Bridge(List(), onOutput);

    public ProcessResult Install(
        string name, string installer, Action<string>? onOutput = null, CancellationToken cancellationToken = default)
    {
        var full = Path.GetFullPath(installer);
        if (!File.Exists(full))
        {
            throw Layout.Missing(full);
        }

        Prepare(name, null, onOutput);
        var result = RunInstaller(name, installer, onOutput, cancellationToken);
        Bridge(onOutput);

        return result;
    }

    internal ProcessResult Update(string name, Action<string>? onOutput) =>
        RunMaintenance(name, "wineboot", UpdateWithoutStartupPrograms, onOutput, Unattended);

    internal ProcessResult RunInstaller(
        string name, string installer, Action<string>? onOutput, CancellationToken cancellationToken = default)
    {
        using var claim = Claim(name, $"run an installer in {name}");

        return Wine(name, "wine", [Path.GetFullPath(installer)], onOutput, cancellationToken: cancellationToken);
    }

    public void SetSync(string name, SyncMode mode, Action<string>? onOutput = null)
    {
        using var claim = Claim(name, $"change how {name} synchronises");
        settings.SetSync(name, mode);
        onOutput?.Invoke($"{name} now waits on {PrefixSettings.Word(mode)}.");
    }
}
