using Cabinet.Core;

namespace Cabinet.Core.Tests;

public sealed class PrefixesTests : IDisposable
{
    private readonly string root = TestRoot.Create("prefixes");

    private Layout Layout => new(root, "/run/user/1000", Path.Combine(root, "data"));

    private Prefixes Subject => new(Layout, new UnusedRunner());

    [Fact]
    public void DeleteTakesThePrefixAndEverythingUnderIt()
    {
        var plugin = Path.Combine(
            Layout.PrefixPath("gadget"), "drive_c", "Program Files", "Gadget.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(plugin)!);
        File.WriteAllText(plugin, "");

        var bridged = Assert.Throws<InvalidOperationException>(() => Subject.Delete("gadget"));

        Assert.Contains("yabridgectl", bridged.Message);
        Assert.False(Directory.Exists(Layout.PrefixPath("gadget")));
    }

    [Fact]
    public void RunningInAPrefixThatIsNotThereLeavesNoPrefixBehind()
    {
        Assert.Throws<DirectoryNotFoundException>(() => Subject.RunInExisting("never-existed", "reg", ["query", "HKCU"]));
        Assert.Throws<DirectoryNotFoundException>(() => Subject.Start("never-existed", Path.Combine(root, "setup.exe")));

        Assert.False(Directory.Exists(Layout.PrefixPath("never-existed")));
    }

    [Fact]
    public void ANameThatWalksOutOfThePrefixesDirectoryIsRefused()
    {
        var outsider = Path.Combine(root, "data", "keep-me");
        Directory.CreateDirectory(outsider);

        Assert.Throws<ArgumentException>(() => Subject.Delete("../keep-me"));
        Assert.True(Directory.Exists(outsider));
    }

    [Fact]
    public void DeletingAPrefixThatIsNotThereSaysSo()
    {
        Assert.Throws<DirectoryNotFoundException>(() => Subject.Delete("never-existed"));
    }

    [Fact]
    public void AProfileLinkOutOfThePrefixBecomesADirectoryInsideIt()
    {
        var documents = Profile("gadget", "testuser", "Documents");
        var host = Path.Combine(root, "Documents");
        Directory.CreateDirectory(host);
        File.WriteAllText(Path.Combine(host, "keep-me"), "");
        Directory.CreateSymbolicLink(documents, host);

        Subject.ContainProfile("gadget");

        Assert.Null(new DirectoryInfo(documents).LinkTarget);
        Assert.True(Directory.Exists(documents));
        Assert.True(File.Exists(Path.Combine(host, "keep-me")));
    }

    [Fact]
    public void EveryProfileInThePrefixIsContained()
    {
        var mine = Profile("gadget", "testuser", "Music");
        var everyone = Profile("gadget", "Public", "Music");
        Directory.CreateDirectory(Path.Combine(root, "Music"));
        Directory.CreateSymbolicLink(mine, Path.Combine(root, "Music"));
        Directory.CreateSymbolicLink(everyone, Path.Combine(root, "Music"));

        Subject.ContainProfile("gadget");

        Assert.Null(new DirectoryInfo(mine).LinkTarget);
        Assert.Null(new DirectoryInfo(everyone).LinkTarget);
    }

    [Fact]
    public void ALinkThatStaysInsideThePrefixIsLeftAlone()
    {
        var appData = Profile("gadget", "testuser", "AppData");
        var target = Path.Combine(Layout.PrefixPath("gadget"), "drive_c", "shared");
        Directory.CreateDirectory(target);
        Directory.CreateSymbolicLink(appData, target);

        Subject.ContainProfile("gadget");

        Assert.Equal(target, new DirectoryInfo(appData).LinkTarget);
    }

    [Fact]
    public void ContainingAProfileTwiceChangesNothingTheSecondTime()
    {
        var documents = Profile("gadget", "testuser", "Documents");
        Directory.CreateDirectory(Path.Combine(root, "Documents"));
        Directory.CreateSymbolicLink(documents, Path.Combine(root, "Documents"));

        Subject.ContainProfile("gadget");
        File.WriteAllText(Path.Combine(documents, "written-after"), "");
        Subject.ContainProfile("gadget");

        Assert.True(File.Exists(Path.Combine(documents, "written-after")));
    }

    [Fact]
    public void APrefixWithNoProfileYetIsNotAnError()
    {
        Directory.CreateDirectory(Layout.PrefixPath("gadget"));

        Subject.ContainProfile("gadget");
    }

    [Fact]
    public void APrefixRecordsNoRunnerUntilItIsGivenOne()
    {
        Directory.CreateDirectory(Layout.PrefixPath("gadget"));

        Assert.Equal(Layout.BundledRunner, Subject.RunnerOf("gadget"));
    }

    [Fact]
    public void CreatingAPrefixReportsItsCompleteState()
    {
        var path = Layout.PrefixPath("gadget");
        Directory.CreateDirectory(Path.Combine(path, "dosdevices"));
        File.WriteAllText(Layout.PrefixDxvkFile("gadget"), "2.7.1");
        File.WriteAllText(Layout.PrefixSyncFile("gadget"), "fsync");
        File.WriteAllText(
            Layout.PrefixUserReg("gadget"),
            "[Software\\\\Wine\\\\Explorer]\n\"Desktop\"=\"Default\"\n"
            + "[Software\\\\Wine\\\\Explorer\\\\Desktops]\n\"Default\"=\"1280x720\"\n");
        File.WriteAllText(Layout.PrefixSystemReg("gadget"), SavedWebView2Baseline);

        var expected = new Prefix(
            "gadget", path, true, Layout.BundledRunner, "2.7.1", null, SyncMode.Fsync, true);

        Assert.Equal(expected, Subject.Prepare("gadget", null, null));
        Assert.Equal(expected, Assert.Single(Subject.List()));
    }

    private const string SavedWebView2Baseline =
        "[Software\\\\Policies\\\\Microsoft\\\\Edge\\\\WebView2\\\\AdditionalBrowserArguments] 1730000000\n"
        + $"\"yabridge-host.exe\"=\"{WebView2.BrowserFlags}\"\n"
        + "[System\\\\ControlSet001\\\\Services\\\\edgeupdate] 1730000000\n"
        + "\"Start\"=dword:00000004\n";

    [Fact]
    public void APreparedPrefixGetsTheWebView2SettingsItIsMissing()
    {
        Directory.CreateDirectory(Path.Combine(Layout.PrefixPath("gadget"), "dosdevices"));
        var recorder = new RecordingRunner();

        new Prefixes(Layout, recorder).Prepare("gadget", null, null);

        Assert.Equal(
            [
                ["reg", "add", WebView2.BrowserFlagsKey, "/v", "yabridge-host.exe", "/d", WebView2.BrowserFlags, "/f"],
                ["reg", "add", @"HKLM\System\CurrentControlSet\Services\edgeupdate", "/v", "Start", "/t", "REG_DWORD",
                    "/d", "4", "/f"],
            ],
            recorder.Ran.Select(call => call.Arguments).Where(arguments => arguments[0] == "reg"));
    }

    [Fact]
    public void APrefixKeepsItsOwnValuesForTheWebView2Settings()
    {
        Directory.CreateDirectory(Path.Combine(Layout.PrefixPath("gadget"), "dosdevices"));
        File.WriteAllText(
            Layout.PrefixSystemReg("gadget"),
            SavedWebView2Baseline.Replace(WebView2.BrowserFlags, "--own-flag").Replace("00000004", "00000002"));
        var recorder = new RecordingRunner();

        new Prefixes(Layout, recorder).Prepare("gadget", null, null);

        Assert.DoesNotContain(recorder.Ran, call => call.Arguments[0] == "reg");
    }

    [Fact]
    public void CancellingAnInstallerEndsTheWineItStartedInThePrefix()
    {
        Directory.CreateDirectory(Path.Combine(Layout.PrefixPath("gadget"), "dosdevices"));
        var installer = Path.Combine(root, "setup.exe");
        File.WriteAllText(installer, "");
        using var cancellation = new CancellationTokenSource();
        var recorder = new RecordingRunner(acts: _ => cancellation.Cancel());

        new Prefixes(Layout, recorder).RunInstaller("gadget", installer, null, cancellation.Token);

        Assert.Equal(
            [[installer], ["-k"]],
            recorder.Ran.Take(2).Select(call => call.Arguments));
        Assert.Equal("wineserver", Path.GetFileName(recorder.Ran[1].File));
    }

    [Fact]
    public void InitialisingAPrefixUsesLoggedWinebootWithUnattendedMode()
    {
        Directory.CreateDirectory(Layout.PrefixPath("gadget"));
        var recorder = new RecordingRunner();

        new Prefixes(Layout, recorder).Prepare("gadget", null, null);

        var initialise = Assert.Single(recorder.Ran, call => call.Arguments.Contains("--init"));
        Assert.NotNull(initialise.LogTo);
        Assert.Equal("mscoree=d;mshtml=d", initialise.Environment["WINEDLLOVERRIDES"]);
    }

    [Fact]
    public void AFirstBootThatStopsHalfwayIsEndedAndBootedAgainFromTheStart()
    {
        Directory.CreateDirectory(Layout.PrefixPath("gadget"));
        File.WriteAllText(Layout.PrefixUpdateStamp("gadget"), "");
        var recorder = new RecordingRunner(acts: WineBoot.FinishingOnly(Layout.PrefixPath("gadget"), boot: 2), finishesBoots: false);

        new Prefixes(Layout, recorder).Prepare("gadget", null, null);

        Assert.Equal(
            [["wineboot", "--init"], ["-k"], ["-w"], ["wineboot", "--init"]],
            recorder.Ran.Take(4).Select(call => call.Arguments));
        Assert.False(File.Exists(Layout.PrefixUpdateStamp("gadget")));
    }

    [Fact]
    public void APrefixWineCannotFinishSettingUpTwiceIsReportedAsSuch()
    {
        Directory.CreateDirectory(Layout.PrefixPath("gadget"));
        var recorder = new RecordingRunner(finishesBoots: false);

        var thrown = Assert.Throws<InvalidOperationException>(
            () => new Prefixes(Layout, recorder).Prepare("gadget", null, null));

        Assert.Equal("Wine could not finish setting up 'gadget'", thrown.Message);
        Assert.Equal(2, recorder.Ran.Count(call => call.Arguments.Contains("--init")));
    }

    [Fact]
    public void CreatingAPrefixThatIsAlreadyThereLeavesItsRunnerAlone()
    {
        Directory.CreateDirectory(Layout.PrefixPath("gadget"));
        File.WriteAllText(Layout.PrefixRunnerFile("gadget"), "wine-9.21\n");

        Assert.Equal(
            "a prefix named gadget is already there",
            Assert.Throws<InvalidOperationException>(
                () => Subject.Create("gadget", Layout.BundledRunner)).Message);
        Assert.Equal("wine-9.21\n", File.ReadAllText(Layout.PrefixRunnerFile("gadget")));
    }

    [Theory]
    [InlineData("", "A new prefix needs a name")]
    [InlineData("../escape", "One word of a path, not starting with a dot")]
    [InlineData(".probe", "One word of a path, not starting with a dot")]
    [InlineData("gadget", "A prefix named gadget is already there")]
    public void ANewPrefixNameSaysWhatIsWrongWithIt(string name, string problem)
    {
        Directory.CreateDirectory(Layout.PrefixPath("gadget"));

        Assert.Equal(problem, Subject.NewNameProblem(name));
    }

    [Fact]
    public void AFreeNameIsFineForANewPrefix() => Assert.Null(Subject.NewNameProblem("widget"));

    [Theory]
    [InlineData("../escape")]
    [InlineData("/etc")]
    [InlineData(".probe")]
    [InlineData(" padded")]
    [InlineData("")]
    public void ANameThatIsNotOneWordOfAPathTouchesNothing(string name)
    {
        Assert.Throws<ArgumentException>(() => Subject.Create(name));
        Assert.False(Directory.Exists(Layout.PrefixesDir));
    }

    [Theory]
    [InlineData("bundled")]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("../../escape")]
    [InlineData(".probe")]
    [InlineData("a\u0001b")]
    public void AMarkerThatIsNotARunnerNameMeansTheBundledWineAsInTheShim(string marker)
    {
        Directory.CreateDirectory(Layout.PrefixPath("gadget"));
        File.WriteAllText(Layout.PrefixRunnerFile("gadget"), marker);

        Assert.Equal(Layout.BundledRunner, Subject.RunnerOf("gadget"));
    }

    [Fact]
    public void SettingARunnerRecordsItWhereTheShimLooks()
    {
        Directory.CreateDirectory(Layout.PrefixPath("gadget"));
        Directory.CreateDirectory(Path.GetDirectoryName(Layout.RunnerWine("wine-9.21"))!);
        File.WriteAllText(Layout.RunnerWine("wine-9.21"), "");

        Subject.SetRunner("gadget", "wine-9.21");

        Assert.Equal("wine-9.21", Subject.RunnerOf("gadget"));
        Assert.Equal(
            "wine-9.21", File.ReadAllText(Layout.PrefixRunnerFile("gadget")).Trim());
    }

    [Fact]
    public void GoingBackToBundledRemovesTheMarker()
    {
        Directory.CreateDirectory(Layout.PrefixPath("gadget"));
        File.WriteAllText(Layout.PrefixRunnerFile("gadget"), "wine-9.21");

        Subject.SetRunner("gadget", Layout.BundledRunner);

        Assert.False(File.Exists(Layout.PrefixRunnerFile("gadget")));
    }

    [Fact]
    public void MovingToARunnerRecordsItBeforeUpdatingThePrefixWithWineboot()
    {
        Directory.CreateDirectory(Layout.PrefixPath("gadget"));
        Directory.CreateDirectory(Path.GetDirectoryName(Layout.RunnerWine("wine-9.21"))!);
        File.WriteAllText(Layout.RunnerWine("wine-9.21"), "");
        var recordedFirst = new List<string>();
        var recorder = new RecordingRunner(acts: _ =>
            recordedFirst.Add(File.ReadAllText(Layout.PrefixRunnerFile("gadget")).Trim()));

        new Prefixes(Layout, recorder).MoveToRunner("gadget", "wine-9.21");

        var updated = recorder.Ran[0];
        Assert.Equal(Layout.RunnerWine("wine-9.21"), updated.File);
        Assert.Equal(["wineboot", "--update", "--restart"], updated.Arguments);
        Assert.Equal("mscoree=d;mshtml=d", updated.Environment["WINEDLLOVERRIDES"]);
        Assert.NotNull(updated.LogTo);
        Assert.Equal("wine-9.21", recordedFirst[0]);
    }

    [Fact]
    public void AChangeEndsTheWineItStartedBeforeItLetsThePrefixGo()
    {
        Directory.CreateDirectory(Layout.PrefixPath("gadget"));
        Directory.CreateDirectory(Path.GetDirectoryName(Layout.RunnerWine("wine-9.21"))!);
        File.WriteAllText(Layout.RunnerWine("wine-9.21"), "");
        var recorder = new RecordingRunner();

        new Prefixes(Layout, recorder).MoveToRunner("gadget", "wine-9.21");

        Assert.Equal(
            [["wineboot", "--update", "--restart"], ["-k"], ["-w"]],
            recorder.Ran.Select(run => run.Arguments));
        Assert.EndsWith("wineserver", recorder.Ran[1].File, StringComparison.Ordinal);
    }

    [Fact]
    public void AChangeThatFailsAfterStartingWineStillEndsIt()
    {
        Directory.CreateDirectory(Layout.PrefixPath("gadget"));
        var recorder = new RecordingRunner();
        var prefixes = new Prefixes(Layout, recorder);

        void FailingChange()
        {
            using var claim = prefixes.Claim("gadget", "change gadget");
            prefixes.Run("gadget", "wine", ["cmd"]);
            throw new InvalidOperationException("the change failed");
        }

        Assert.Throws<InvalidOperationException>(FailingChange);

        Assert.Equal([["cmd"], ["-k"], ["-w"]], recorder.Ran.Select(run => run.Arguments));
    }

    [Fact]
    public void OnlyTheOutermostClaimEndsTheWineStartedUnderIt()
    {
        Directory.CreateDirectory(Layout.PrefixPath("gadget"));
        var recorder = new RecordingRunner();
        var prefixes = new Prefixes(Layout, recorder);

        using (prefixes.Claim("gadget", "change gadget"))
        {
            using (prefixes.Claim("gadget", "change gadget again"))
            {
                prefixes.Run("gadget", "wine", ["cmd"]);
            }

            Assert.Equal([["cmd"]], recorder.Ran.Select(run => run.Arguments));
        }

        Assert.Equal([["cmd"], ["-k"], ["-w"]], recorder.Ran.Select(run => run.Arguments));
    }

    [Fact]
    public void WineAChangeJoinedInALiveSessionIsLeftToThatSession()
    {
        Directory.CreateDirectory(Layout.PrefixPath("gadget"));
        var recorder = new RecordingRunner(dawSession: true);
        var prefixes = new Prefixes(Layout, recorder);

        using (prefixes.Claim("gadget", "change gadget"))
        {
            prefixes.RunJoined("gadget", ["cmd"]);
        }

        Assert.Equal([[Prefixes.JoinMode, "cmd"]], recorder.Ran.Select(run => run.Arguments));
    }

    [Fact]
    public void AChangeThatStartedNoWineEndsNone()
    {
        Directory.CreateDirectory(Layout.PrefixPath("gadget"));
        var recorder = new RecordingRunner();

        new Prefixes(Layout, recorder).SetSync("gadget", SyncMode.Fsync);

        Assert.Empty(recorder.Ran);
    }

    [Fact]
    public void UpdatingAPrefixReturnsWinebootsExitStatusFromItsLoggedRun()
    {
        var recorder = new RecordingRunner(exits: _ => 7);

        var result = new Prefixes(Layout, recorder).Update("gadget", null);

        Assert.Equal(7, result.ExitCode);
        var update = Assert.Single(recorder.Ran);
        Assert.Equal(["wineboot", "--update", "--restart"], update.Arguments);
        Assert.Equal("mscoree=d;mshtml=d", update.Environment["WINEDLLOVERRIDES"]);
        Assert.NotNull(update.LogTo);
    }

    [Fact]
    public void EveryWinebootCabinetRunsLeavesThePrefixStartupProgramsAlone()
    {
        var calls = Directory.EnumerateFiles(Repo.Path("src"), "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains("/obj/", StringComparison.Ordinal) && !file.Contains("/bin/", StringComparison.Ordinal))
            .SelectMany(File.ReadLines)
            .Where(line => line.Contains("\"wineboot\"", StringComparison.Ordinal))
            .ToList();

        Assert.NotEmpty(calls);
        Assert.All(calls, call => Assert.Matches("--init|--shutdown|UpdateWithoutStartupPrograms", call));
    }

    [Fact]
    public void AWinebootThatFailsAfterAMoveStopsItsWineAndRestoresThePreviousRunner()
    {
        Directory.CreateDirectory(Layout.PrefixPath("gadget"));
        File.WriteAllText(Layout.PrefixRunnerFile("gadget"), "wine-9.21");
        var recorder = new RecordingRunner(exits: _ => 3);

        var thrown = Assert.Throws<InvalidOperationException>(
            () => new Prefixes(Layout, recorder).MoveToRunner("gadget", Layout.BundledRunner));

        Assert.Equal("wineboot exited with 3", thrown.Message);
        Assert.Equal("wine-9.21", File.ReadAllText(Layout.PrefixRunnerFile("gadget")));
        var stopped = recorder.Ran.Last();
        Assert.Equal("wineserver", stopped.File);
        Assert.Equal(["-k"], stopped.Arguments);
        Assert.Equal(Layout.Wine, stopped.Environment["WINELOADER"]);
    }

    [Fact]
    public void ARunnerWithoutAWineBinaryIsRefused()
    {
        Directory.CreateDirectory(Layout.PrefixPath("gadget"));
        Directory.CreateDirectory(Layout.RunnerPath("empty"));

        Assert.Throws<InvalidOperationException>(() => Subject.SetRunner("gadget", "empty"));
        Assert.False(File.Exists(Layout.PrefixRunnerFile("gadget")));
    }

    [Fact]
    public void AProgramStartsThroughWineStartSoItRunsInItsOwnFolder()
    {
        var program = Path.Combine(Layout.PrefixDriveC("gadget"), "Gadget", "Gadget.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(program)!);
        File.WriteAllText(program, "");

        var recorder = new RecordingRunner();
        new Prefixes(Layout, recorder).Start("gadget", program);

        Assert.Equal(["start", "/wait", "/unix", program], recorder.Ran[^1].Arguments);
    }

    [Fact]
    public void AProgramThatIsNotThereIsNotStarted()
    {
        Directory.CreateDirectory(Layout.PrefixPath("gadget"));

        Assert.Throws<FileNotFoundException>(
            () => Subject.Start("gadget", Path.Combine(root, "Absent.exe")));
    }

    [Fact]
    public void APrefixVariableReachesTheWineItStarts()
    {
        Directory.CreateDirectory(Layout.PrefixPath("gadget"));
        new PrefixSettings(Layout).SetVariable("gadget", "MESA_LOADER_DRIVER_OVERRIDE", "zink");
        new PrefixSettings(Layout).SetSync("gadget", SyncMode.Fsync);

        var recorder = new RecordingRunner();
        new Prefixes(Layout, recorder).Run("gadget", "winecfg", []);

        Assert.Equal("zink", recorder.Environment["MESA_LOADER_DRIVER_OVERRIDE"]);
        Assert.Equal("1", recorder.Environment["WINEFSYNC"]);
        Assert.Equal("0", recorder.Environment["WINEESYNC"]);
        Assert.Equal(Layout.RuntimeLogPath, recorder.Environment["YABRIDGE_DEBUG_FILE"]);
    }

    [Fact]
    public void APrefixVariableCannotDisplaceWhatCabinetPins()
    {
        Directory.CreateDirectory(Layout.PrefixPath("gadget"));
        File.WriteAllLines(
            Layout.PrefixEnvFile("gadget"),
            ["WINEPREFIX=/elsewhere", "WINELOADER=/bin/false", "WAYLAND_DISPLAY=wayland-0"]);

        var recorder = new RecordingRunner();
        new Prefixes(Layout, recorder).Run("gadget", "winecfg", []);

        Assert.Equal(Layout.PrefixPath("gadget"), recorder.Environment["WINEPREFIX"]);
        Assert.Equal(Layout.Wine, recorder.Environment["WINELOADER"]);
        Assert.Equal("", recorder.Environment["WAYLAND_DISPLAY"]);
    }

    [Fact]
    public void SystemSyncLeavesTheSurroundingEnvironmentAlone()
    {
        Directory.CreateDirectory(Layout.PrefixPath("gadget"));

        var recorder = new RecordingRunner();
        new Prefixes(Layout, recorder).Run("gadget", "winecfg", []);

        Assert.DoesNotContain("WINEFSYNC", recorder.Environment.Keys);
        Assert.DoesNotContain("WINENTSYNC", recorder.Environment.Keys);
    }

    [Fact]
    public void CabinetsOwnJoinKeepsTheSessionLiveUntilItRetires()
    {
        var recorder = new RecordingRunner();
        var prefixes = new Prefixes(Layout, recorder);

        var before = prefixes.SessionLive("gadget");
        prefixes.RunJoined("gadget", ["cmd", "/c", "exit"]);
        var after = prefixes.SessionLive("gadget");
        recorder.Retire();
        var retired = prefixes.SessionLive("gadget");

        Assert.False(before);
        Assert.True(after);
        Assert.False(retired);
    }

    [Fact]
    public void ASessionCannotRetireWhileOneOfItsJobsRuns()
    {
        RecordingRunner recorder = null!;
        recorder = new RecordingRunner(acts: _ => recorder.Retire());

        Assert.Throws<InvalidOperationException>(
            () => new Prefixes(Layout, recorder).RunJoined("gadget", ["cmd", "/c", "exit"]));
    }

    [Fact]
    public void WhatCabinetRunsJoinsTheSessionADawAlreadyHas()
    {
        Directory.CreateDirectory(Layout.PrefixPath("gadget"));
        var installer = Path.Combine(root, "setup.exe");
        File.WriteAllText(installer, "");
        var recorder = new RecordingRunner(
            dawSession: true);
        var prefixes = new Prefixes(Layout, recorder);

        prefixes.Run("gadget", "winecfg", []);
        prefixes.Run("gadget", "wine", ["cmd", "/c", "exit"]);
        prefixes.RunInstaller("gadget", installer, null, cancellationToken: TestContext.Current.CancellationToken);
        prefixes.Run("gadget", "wineserver", ["-w"]);

        var ran = recorder.Ran.Select(call => call.Arguments).ToList();
        Assert.Equal([Prefixes.JoinMode, "winecfg"], ran[0]);
        Assert.Equal([Prefixes.JoinMode, "cmd", "/c", "exit"], ran[1]);
        Assert.Equal([Prefixes.JoinMode, installer], ran[2]);
        Assert.Equal(["-w"], ran[3]);
    }

    [Fact]
    public void ARunThatJoinsADawSessionStaysInteractive()
    {
        Directory.CreateDirectory(Layout.PrefixPath("gadget"));
        var recorder = new RecordingRunner(dawSession: true);

        new Prefixes(Layout, recorder).Run("gadget", "wine", ["cmd"], interactive: true);

        Assert.True(Assert.Single(recorder.Ran).Interactive);
    }

    [Fact]
    public void WithoutASessionCabinetRunsWineItself()
    {
        Directory.CreateDirectory(Layout.PrefixPath("gadget"));
        var recorder = new RecordingRunner();

        new Prefixes(Layout, recorder).Run("gadget", "winecfg", []);

        Assert.Equal(["winecfg"], recorder.LastArguments);
        Assert.Equal("wine", recorder.LastFile);
    }

    [Fact]
    public void AWindowsCommandWithNoWrapperBesideWineStillRunsWithoutASession()
    {
        Directory.CreateDirectory(Layout.PrefixPath("gadget"));
        File.WriteAllText(Layout.PrefixRunnerFile("gadget"), "wine-9.21");
        Directory.CreateDirectory(Path.GetDirectoryName(Layout.RunnerWine("wine-9.21"))!);
        File.WriteAllText(Layout.RunnerWine("wine-9.21"), "");
        var recorder = new RecordingRunner();

        new Prefixes(Layout, recorder).Run("gadget", "reg", ["query", @"HKCU\Software"]);

        Assert.Equal(Layout.RunnerWine("wine-9.21"), recorder.LastFile);
        Assert.Equal(["reg", "query", @"HKCU\Software"], recorder.LastArguments);
    }

    private string Profile(string prefix, string user, string folder)
    {
        var path = Path.Combine(
            Layout.PrefixPath(prefix), "drive_c", "users", user, folder);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        return path;
    }

    public void Dispose() => Directory.Delete(root, recursive: true);
}
