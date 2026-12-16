namespace Cabinet.Core;

public sealed class Layout
{
    public const string AppId = "io.github.mark12870.cabinet";
    public const string BridgeBusName = AppId + ".Bridge";
    public const string HostCommandBusName = "org.freedesktop.Flatpak";

    private const string DefaultYabridgeDir = "/app/lib/yabridge";

    public const string Wine = "/app/bin/wine";

    public const string Winetricks = "/app/bin/winetricks";

    public const string Gui = "/app/bin/cabinet-gui";

    public const string BundledRunner = "bundled";

    public const string BundledWineShare = "/app/share/wine";

    public const string WineDesktopTitle = "Wine Desktop";

    public const string MetainfoPath = "/app/share/metainfo/" + AppId + ".metainfo.xml";

    public const string RunnerMarker = ".cabinet-runner";

    public const string DxvkMarker = ".cabinet-dxvk";

    public const string DxvkBackupDir = ".cabinet-dxvk-backup";

    public const string IlokMarker = ".cabinet-ilok";

    public const string SyncMarker = ".cabinet-sync";

    public const string EnvMarker = ".cabinet-env";

    public const string PluginsMarker = ".cabinet-plugins";

    public const string SetupMarker = ".cabinet-setup.json";

    public const string WinetricksLog = "winetricks.log";

    public const string LaunchLog = ".cabinet-launch.log";

    public const string WineLog = ".cabinet-wine.log";

    public const string RuntimeLog = "yabridge.log";

    public const string InstallLog = ".cabinet-install.log";

    public const string InstallLock = ".cabinet-install.lock";

    public const string KeptMarker = ".cabinet-kept";

    public const string InstallingMarker = ".cabinet-installing";

    public const string OpenMarker = ".cabinet-open-";

    private const string StoppedMarker = ".cabinet-stopped-";

    public const string NativeInstallingMarker = InstallingMarker + "-";

    public const string StagingMarker = ".cabinet-staging-";

    public const string StagingLock = ".lock";

    public const string BundledLibraryDir = "/app/share/cabinet/library";

    public static readonly IReadOnlyList<string> PluginExtensions =
        [".vst3", ".clap", ".lv2", ".so"];

    public static readonly IReadOnlyList<string> ScanDirectories =
        [".vst3", ".clap", ".lv2", ".vst"];

    public static readonly IReadOnlyList<string> BridgedScanDirectories =
        [".vst3", ".clap", ".vst"];

    public Layout(
        string home,
        string runtimeDir,
        string? sandboxDataHome = null,
        string? hostAppFiles = null,
        string? libraryDir = null,
        string? yabridgeDir = null,
        string? tempDir = null)
    {
        Home = home;
        RuntimeDir = runtimeDir;
        SandboxDataHome = sandboxDataHome ?? Path.Combine(home, ".var", "app", AppId, "data");
        HostAppFiles = hostAppFiles ?? DefaultHostAppFiles(home);
        LibraryDir = libraryDir ?? BundledLibraryDir;
        BundledYabridgeDir = yabridgeDir ?? DefaultYabridgeDir;
        TempDir = tempDir ?? Path.Combine(SandboxDataHome, "tmp");
    }

    public static Layout FromEnvironment()
    {
        var home = Environment.GetEnvironmentVariable("HOME")
                   ?? throw new InvalidOperationException("HOME is not set");

        var runtimeDir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR")
                         ?? throw new InvalidOperationException("XDG_RUNTIME_DIR is not set");

        return new Layout(
            home,
            runtimeDir,
            Environment.GetEnvironmentVariable("XDG_DATA_HOME"),
            HostAppFilesFromFlatpakInfo());
    }

    public static IniFile FlatpakInfo => Info.Value;

    public static FileNotFoundException Missing(string path) => new(
        FlatpakInfo.Get("Application", "name") is null
            ? $"no such file: {path}"
            : $"no such file: {path} — Cabinet sees only its own directories and what you choose "
              + "in its window; to hand it this one, run `flatpak override --user "
              + $"--filesystem={Path.GetDirectoryName(Path.GetFullPath(path))}:ro {AppId}`",
        path);

    public string Home { get; }
    public string RuntimeDir { get; }
    public string SandboxDataHome { get; }

    public string HostAppFiles { get; }

    public string LibraryDir { get; }

    public string BundledYabridgeDir { get; }

    public string TempDir { get; }

    public string HostYabridgeDir => Path.Combine(HostAppFiles, "lib", "yabridge");

    public string ShimPath => Path.Combine(HostYabridgeDir, "cabinet-wine");

    public string BuildManifest => Path.Combine(HostAppFiles, "manifest.json");

    public string DeployFile =>
        Path.Combine(Path.GetDirectoryName(HostAppFiles) ?? HostAppFiles, "deploy");

    public string? RepoConfig =>
        InstallRoot is { } root ? Path.Combine(root, "repo", "config") : null;

    public string SandboxYabridgeLink => Path.Combine(SandboxDataHome, "yabridge");

    public string BridgeHome => Path.Combine(SandboxDataHome, "bridge");

    public string BridgeDataHome => Path.Combine(BridgeHome, ".local", "share");

    public string BridgeConfigHome => Path.Combine(BridgeHome, ".config");

    public string BridgeClapHome => Path.Combine(BridgeHome, ".clap");

    public string BridgeYabridgeLink => Path.Combine(BridgeDataHome, "yabridge");

    public string NativeYabridgeDir => Path.Combine(Home, ".local", "share", "yabridge");

    public string BridgeOutputDir(string directory) =>
        Path.Combine(BridgeHome, directory, "yabridge");

    public string CabinetScanDir(string directory) => Path.Combine(ScanDir(directory), "cabinet");

    public string WindowsScanDir(string directory) => Path.Combine(CabinetScanDir(directory), "windows");

    public string NativeScanDir(string extension) =>
        extension == ".lv2" ? ScanDir(extension) : Path.Combine(CabinetScanDir(extension), "native");

    public string NativePlacement(string bundle) =>
        Path.Combine(NativeScanDir(Path.GetExtension(bundle)), Path.GetFileName(bundle));

    public string PrefixesDir => Path.Combine(SandboxDataHome, "prefixes");

    public string SocketDir => Path.Combine(RuntimeDir, "yabridge");

    public string RuntimeLogPath => Path.Combine(SocketDir, RuntimeLog);

    public string InstallLogPath(string id) =>
        Path.Combine(SandboxDataHome, "logs", id + InstallLog);

    public string InstallLockPath(string id) =>
        Path.Combine(SandboxDataHome, "logs", Named(id, "plugin") + InstallLock);

    public string RunnersDir => Path.Combine(SandboxDataHome, "runners");

    public string NativeDir => Path.Combine(SandboxDataHome, "native");

    public string NativePath(string name) => Path.Combine(NativeDir, Named(name, "plugin"));

    public string NativeInstalling(string name) =>
        Path.Combine(NativeDir, NativeInstallingMarker + Named(name, "plugin"));

    public string LibraryScript(string vendor, string name) =>
        Path.Combine(LibraryDir, vendor, name);

    public string? LibraryIcon(string vendor, string id) => Media(vendor, id + ".png");

    public string? LibraryLogo(string vendor) => Media(vendor, "logo.png");

    public string? LibraryScreenshot(string vendor, string id) => Media(vendor, id + ".jpg");

    private string? Media(string vendor, string name)
    {
        var path = Path.Combine(LibraryDir, vendor, name);

        return File.Exists(path) ? path : null;
    }

    public string DataPath(string relative) => Path.Combine(Home, relative);

    public string ScanDir(string extension) => Path.Combine(Home, extension switch
    {
        ".vst3" => ".vst3",
        ".clap" => ".clap",
        ".lv2" => ".lv2",
        ".so" => ".vst",
        ".vst" => ".vst",
        _ => throw new ArgumentException($"not a plugin extension: '{extension}'", nameof(extension)),
    });

    public string RunnerPath(string name) => Path.Combine(RunnersDir, Named(name, "runner"));

    public string RunnerWine(string name) => Path.Combine(RunnerPath(name), "bin", "wine");

    public string PrefixPath(string name) => Path.Combine(PrefixesDir, Named(name, "prefix"));

    public static bool IsName(string name) =>
        name.Length > 0
        && name == name.Trim()
        && name[0] != '.'
        && !name.Any(character => character == '/' || char.IsControl(character));

    private static string Named(string name, string what) =>
        IsName(name)
            ? name
            : throw new ArgumentException(
                $"'{name}' is not a {what} name — one word of a path, not starting with a dot",
                nameof(name));

    public string PrefixRunnerFile(string name) =>
        Path.Combine(PrefixPath(name), RunnerMarker);

    public string PrefixSetupFile(string name) =>
        Path.Combine(PrefixPath(name), SetupMarker);

    public string PrefixWinetricksLog(string name) =>
        Path.Combine(PrefixPath(name), WinetricksLog);

    public string PrefixDxvkFile(string name) =>
        Path.Combine(PrefixPath(name), DxvkMarker);

    public string PrefixDxvkBackupDir(string name) =>
        Path.Combine(PrefixPath(name), DxvkBackupDir);

    public string PrefixDxvkBackup(string name, string windowsDir) =>
        Path.Combine(PrefixDxvkBackupDir(name), windowsDir);

    public string PrefixIlokFile(string name) =>
        Path.Combine(PrefixPath(name), IlokMarker);

    public string PrefixSyncFile(string name) =>
        Path.Combine(PrefixPath(name), SyncMarker);

    public string PrefixEnvFile(string name) =>
        Path.Combine(PrefixPath(name), EnvMarker);

    public string PrefixPluginsFile(string name) =>
        Path.Combine(PrefixPath(name), PluginsMarker);

    public string PrefixLaunchLog(string name) =>
        Path.Combine(PrefixPath(name), LaunchLog);

    public string PrefixWineLog(string name) =>
        Path.Combine(PrefixPath(name), WineLog);

    public string PrefixPreviousWineLog(string name) =>
        PrefixWineLog(name) + ".1";

    public string PrefixKeptDir(string name) =>
        Path.Combine(PrefixPath(name), KeptMarker);

    public string PrefixInstalling(string name) =>
        Path.Combine(PrefixPath(name), InstallingMarker);

    public string PrefixOpen(string name, string id) =>
        Path.Combine(PrefixPath(name), OpenMarker + Named(id, "plugin"));

    public string PrefixStopped(string name, string id) =>
        Path.Combine(PrefixPath(name), StoppedMarker + Named(id, "plugin"));

    public string PrefixSystemReg(string name) =>
        Path.Combine(PrefixPath(name), "system.reg");

    public string PrefixUserReg(string name) =>
        Path.Combine(PrefixPath(name), "user.reg");

    public string PrefixDriveC(string name) =>
        Path.Combine(PrefixPath(name), "drive_c");

    public string PrefixUpdateStamp(string name) =>
        Path.Combine(PrefixPath(name), ".update-timestamp");

    public string PrefixSystem32(string name) =>
        Path.Combine(PrefixPath(name), "drive_c", "windows", "system32");

    public string PrefixSysWow64(string name) =>
        Path.Combine(PrefixPath(name), "drive_c", "windows", "syswow64");

    public string PrefixVst3Dir(string name) =>
        Path.Combine(PrefixPath(name), "drive_c", ProgramFiles64, "Common Files", "VST3");

    public const string PackageRegistry = @"C:\windows\temp\cabinet-package.reg";

    public const string WebView2Dir = @"C:\Program Files (x86)\Microsoft\EdgeWebView\Application";

    public string PrefixWebView2Dir(string name) => PrefixWindowsPath(name, WebView2Dir);

    public string PrefixPackageRegistry(string name) => PrefixWindowsPath(name, PackageRegistry);

    public string PrefixWindowsPath(string name, string windowsPath)
    {
        var drive = char.ToLowerInvariant(windowsPath[0]);
        var rest = windowsPath[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries);

        return Path.Combine([
            drive switch
            {
                'c' => PrefixDriveC(name),
                'z' => "/",
                _ => Path.Combine(PrefixPath(name), "dosdevices", $"{drive}:"),
            },
            .. rest,
        ]);
    }

    public IEnumerable<string> PrefixPluginDirs(string name) =>
        PluginDirsIn(name, ProgramFiles64).Concat(PluginDirsIn(name, ProgramFiles32));

    public IEnumerable<(string Native, string Wow64)> PrefixPluginDirPairs(string name) =>
        PluginDirsIn(name, ProgramFiles64).Zip(PluginDirsIn(name, ProgramFiles32));

    private IEnumerable<string> PluginDirsIn(string name, string programFiles)
    {
        var root = Path.Combine(PrefixDriveC(name), programFiles);

        yield return Path.Combine(root, "Common Files", "VST2");
        yield return Path.Combine(root, "Common Files", "VST3");
        yield return Path.Combine(root, "Common Files", "CLAP");
        yield return Path.Combine(root, "Common Files", "Steinberg", "VST2");
        yield return Path.Combine(root, "VstPlugins");
        yield return Path.Combine(root, "Steinberg", "VstPlugins");
    }

    private const string ProgramFiles64 = "Program Files";
    private const string ProgramFiles32 = "Program Files (x86)";

    public string FlatpakOverridesDir => Path.Combine(Home, ".local", "share", "flatpak", "overrides");

    public string FlatpakOverride(string flatpakId) => Path.Combine(FlatpakOverridesDir, flatpakId);

    private string? InstallRoot
    {
        get
        {
            for (var dir = new DirectoryInfo(HostAppFiles); dir is not null; dir = dir.Parent)
            {
                if (dir.Name == "app" && dir.Parent is not null)
                {
                    return dir.Parent.FullName;
                }
            }

            return null;
        }
    }

    private static string DefaultHostAppFiles(string home) => Path.Combine(
        home, ".local", "share", "flatpak", "app", AppId, "current", "active", "files");

    private static readonly Lazy<IniFile> Info = new(() =>
        File.Exists("/.flatpak-info")
            ? IniFile.Parse(File.ReadAllLines("/.flatpak-info"))
            : IniFile.Empty);

    private static string? HostAppFilesFromFlatpakInfo()
    {
        var appPath = FlatpakInfo.Get("Instance", "app-path");

        return appPath is null ? null : StableAlias(appPath) ?? appPath;
    }

    private static string? StableAlias(string appPath)
    {
        for (var dir = new DirectoryInfo(appPath); dir is not null; dir = dir.Parent)
        {
            if (dir.Name == AppId)
            {
                return Path.Combine(dir.FullName, "current", "active", "files");
            }
        }

        return null;
    }
}
