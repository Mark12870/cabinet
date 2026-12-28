using Cabinet.Core;

namespace Cabinet.Core.Tests;

public sealed class RunnerIndexTests : IDisposable
{
    private readonly string root = TestRoot.Create("runner-index");

    private const string Index = """
        # -----------------------
        # THIS FILE HAS BEEN GENERATED AUTOMATICALLY
        # -----------------------

        # ./input_files/3-soda.yml
        soda-mcsoda-11.0-4:
          Category: runners
          Sub-category: wine
          Channel: stable
          Date: '1786812163'
        soda-11.0-5:
          Category: runners
          Sub-category: wine
          Channel: stable
          Date: '1786362735'
        soda-experimental_8.0:
          Category: runners
          Sub-category: wine
          Channel: stable
        soda-12.0-1:
          Category: runners
          Sub-category: wine
          Channel: unstable
          Date: '1786912163'
        soda-9.0-1:
          Category: runners
          Sub-category: wine
          Channel: stable
        kron4ek-wine-11.15-staging-tkg-amd64:
          Category: runners
          Sub-category: wine
          Channel: stable
          Date: '1786533303'
        kron4ek-wine-9.21-staging-tkg-amd64:
          Category: runners
          Sub-category: wine
          Channel: stable
          Date: '1731238804'
        kron4ek-wine-9.21-staging-amd64:
          Category: runners
          Sub-category: wine
          Channel: stable
          Date: '1731238804'
        kron4ek-wine-proton-9.0-3-amd64:
          Category: runners
          Sub-category: wine
          Channel: stable
        dxvk-2.7.1:
          Category: dxvk
          Channel: stable
        """;

    private const string Manifest = """
        Name: soda-11.0-5
        Provider: bottlesdevs
        Channel: stable
        File:
        - file_name: soda-11.0-5-x86_64.tar.xz
          url: https://github.com/bottlesdevs/wine/releases/download/soda-11.0-5/soda-11.0-5-x86_64.tar.xz
          file_checksum: 2dfc9cc56cee4b0874269e6dbc91c2f2
          file_size: 154580296
          rename: soda-11.0-5-x86_64.tar.xz
        Post:
        - action: rename
        """;

    private static IReadOnlyList<RunnerRelease> Releases(RunnerFamily family) =>
        RunnerIndex.ReleasesFrom(family, Components.Entries(Index));

    private static RunnerIndex Answering(string status, string body) =>
        new(new StubRunner(new ProcessResult(0, body, $"HTTP/2 {status} \ncontent-type: text/plain\n")));

    [Fact]
    public void TheOtherBottlesFamiliesAreNotSoda()
    {
        Assert.Equal(["11.0-5", "9.0-1"], Releases(RunnerFamily.Soda).Select(release => release.Version));
    }

    [Fact]
    public void OnlyTheStagingTkgMultilibBuildIsOffered()
    {
        Assert.Equal(
            ["11.15", "9.21"],
            Releases(RunnerFamily.Kron4ek).Select(release => release.Version));
    }

    [Fact]
    public void AnUnstableChannelIsNotOffered()
    {
        Assert.DoesNotContain(Releases(RunnerFamily.Soda), release => release.Version == "12.0-1");
    }

    [Fact]
    public void AReleaseKeepsTheNameItsArchiveGivesIt()
    {
        var release = Releases(RunnerFamily.Kron4ek).Single(found => found.Version == "9.21");

        Assert.Equal("wine-9.21-staging-tkg-amd64.tar.xz", release.Asset);
        Assert.Equal("wine-9.21-staging-tkg", release.Name);
        Assert.Equal(
            "https://raw.githubusercontent.com/bottlesdevs/components/main/runners/wine/"
            + "kron4ek-wine-9.21-staging-tkg-amd64.yml",
            release.ManifestUrl);
    }

    [Fact]
    public void ASodaEntryKeepsItsPrefixInTheArchive()
    {
        var release = Releases(RunnerFamily.Soda).Single(found => found.Version == "11.0-5");

        Assert.Equal("soda-11.0-5-x86_64.tar.xz", release.Asset);
        Assert.Equal("soda-11.0-5", release.Name);
        Assert.Null(release.Family.SumsFile);
    }

    [Fact]
    public void AManifestCarriesTheDownloadAndItsChecksum()
    {
        var listed = Components.Manifest(Manifest);

        Assert.Equal("soda-11.0-5-x86_64.tar.xz", listed.FileName);
        Assert.Equal(
            "https://github.com/bottlesdevs/wine/releases/download/soda-11.0-5/soda-11.0-5-x86_64.tar.xz",
            listed.Url);
        Assert.Equal("2dfc9cc56cee4b0874269e6dbc91c2f2", listed.Checksum);
    }

    [Fact]
    public void BothFamiliesComeFromOneRequest()
    {
        var available = Answering("200", Index).Available(TestContext.Current.CancellationToken);

        Assert.Equal(11, available.Count);
        Assert.Equal("wine-9.21-staging-tkg", Answering("200", Index).Find("9.21").Name);
    }

    [Fact]
    public void EveryFamilyIsOfferedNewestFirst()
    {
        var available = Answering("200", Index).Available(TestContext.Current.CancellationToken);

        Assert.Equal(
            ["11.0-5", "9.0-1", "11.17", "11.15", "9.21", "d2d1-dcomp-11.0-1653", "d2d1-dcomp-11.0-1386-p5", "d2d1-dcomp-11.0-887-p4", "d2d1-dcomp-11.0-887-p3",
                "d2d1-dcomp-11.0-887-p2", "d2d1-dcomp-11.0-777"],
            available.Select(release => release.Version));
    }

    [Fact]
    public void VersionsCompareTheirNumbersAsNumbers()
    {
        string[] versions = ["1.0-99", "1.0-100-p10", "1.0", "1.0-100", "1.0-100-p9", "10.2", "9.30"];

        Assert.Equal(
            ["10.2", "9.30", "1.0-100-p10", "1.0-100-p9", "1.0-100", "1.0-99", "1.0"],
            versions.OrderDescending(VersionOrder.Instance));
    }

    [Fact]
    public void TheD2D1DcompBuildIsOfferedWithoutTouchingBottlesAtAll()
    {
        var release = Answering("200", Index).Find("d2d1-dcomp-11.0-777");

        Assert.Equal(RunnerFamily.D2D1Dcomp, release.Family);
        Assert.Equal("wine-d2d1-dcomp-11.0-777-x86_64.tar.zst", release.Asset);
        Assert.Equal("wine-d2d1-dcomp-11.0-777", release.Name);
    }

    [Fact]
    public void TheChecksumIsReadForTheRightFile()
    {
        var sums = """
            aaa11  wine-9.21-amd64.tar.xz
            bbb22 *wine-9.21-staging-tkg-amd64.tar.xz
            ccc33  wine-9.21-staging-x86.tar.xz
            """;

        Assert.Equal("bbb22", RunnerIndex.ChecksumFor(sums, "wine-9.21-staging-tkg-amd64.tar.xz"));
        Assert.Null(RunnerIndex.ChecksumFor(sums, "wine-9.99-staging-amd64.tar.xz"));
    }

    [Theory]
    [InlineData("9.21", "wine-9.21-staging-tkg")]
    [InlineData("soda-11.0-5", "soda-11.0-5")]
    [InlineData("d2d1-dcomp-11.0-777", "wine-d2d1-dcomp-11.0-777")]
    [InlineData("d2d1-dcomp-11.0-887-p2", "wine-d2d1-dcomp-11.0-887-p2")]
    [InlineData("d2d1-dcomp-11.0-887-p3", "wine-d2d1-dcomp-11.0-887-p3")]
    [InlineData("d2d1-dcomp-11.0-887-p4", "wine-d2d1-dcomp-11.0-887-p4")]
    [InlineData("d2d1-dcomp-11.0-1386-p5", "wine-d2d1-dcomp-11.0-1386-p5")]
    [InlineData("d2d1-dcomp-11.0-1653", "wine-d2d1-dcomp-11.0-1653")]
    public void ARunnerTheCatalogueNamesIsFoundWithoutReadingTheIndex(string spec, string name)
    {
        var release = new RunnerIndex(new UnusedRunner()).Find(spec);

        Assert.Equal(name, release.Name);
        Assert.True(RunnerIndex.IsPinned(release));
    }

    [Fact]
    public void ThePinnedBuildStandsInForTheIndexListingOfIt()
    {
        var available = Answering("200", Index).Available(TestContext.Current.CancellationToken);

        Assert.Equal(11, available.Count);
        Assert.Equal(
            ["soda-11.0-5", "wine-11.17-staging-tkg", "wine-9.21-staging-tkg", "wine-d2d1-dcomp-11.0-1386-p5",
                "wine-d2d1-dcomp-11.0-1653", "wine-d2d1-dcomp-11.0-777", "wine-d2d1-dcomp-11.0-887-p2", "wine-d2d1-dcomp-11.0-887-p3", "wine-d2d1-dcomp-11.0-887-p4"],
            available.Where(RunnerIndex.IsPinned).Select(release => release.Name).Order(StringComparer.Ordinal));
        Assert.All(available.Where(RunnerIndex.IsPinned), release => Assert.Empty(release.ManifestUrl));
    }

    [Fact]
    public void APinnedBuildIsFetchedFromItsOwnReleaseAndCheckedAgainstCabinetsHash()
    {
        var runner = new RecordingRunner(acts: args => File.WriteAllText(args[^2], "not wine"));
        var release = new RunnerIndex(runner).Find("9.21");

        var refused = Assert.Throws<InvalidOperationException>(
            () => new RunnerIndex(runner).Download(
                release, root,
                cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(
            "https://github.com/Kron4ek/Wine-Builds/releases/download/9.21/wine-9.21-staging-tkg-amd64.tar.xz",
            Assert.Single(runner.Calls).Arguments[^1]);
        Assert.Contains("a9aaf78cc4453269e130edb299679d5fbf4756ebb5f0e75136e8e69e51a6bc11", refused.Message);
    }

    [Theory]
    [InlineData("/tmp/wine-9.21-staging-tkg-amd64.tar.xz", "wine-9.21-staging-tkg")]
    [InlineData("/tmp/soda-9.0-1-x86_64.tar.xz", "soda-9.0-1")]
    [InlineData("/tmp/vaniglia-10.19-x86_64.tar.gz", "vaniglia-10.19")]
    public void ALocalArchiveNamesItsRunner(string path, string expected)
    {
        Assert.Equal(expected, Runners.DeriveName(path));
    }

    public void Dispose() => Directory.Delete(root, recursive: true);
}
