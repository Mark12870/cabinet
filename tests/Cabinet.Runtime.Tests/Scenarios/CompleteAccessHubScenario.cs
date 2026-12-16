using System.Formats.Tar;
using System.IO.Compression;

namespace Cabinet.Runtime.Tests.Scenarios;

public sealed class CompleteAccessHubScenario(CompleteAccessHubScenario.Installed installed)
    : IClassFixture<CompleteAccessHubScenario.Installed>
{
    private const string Id = "complete-access-hub";

    private const string Mix = "Trim";

    private static readonly Dictionary<string, string> Bridges = new()
    {
        ["VST3"] = "Slate Digital/VM Trimmer.vst3",
        ["VST2"] = "Slate Digital/VM Trimmer.so",
    };

    public static TheoryData<string> Formats => InstalledEntry.Formats(Id);

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task InstallsTrimmerFromARestoredSessionAndItsTrimHoldsWithAWorkingEditor(string format)
    {
        Assert.True(Bridges.ContainsKey(format), $"{Id} declares {format}, which this scenario does not say how to find");
        var bridge = installed.Harness.Plugin(format, Bridges[format]);
        var audio = await installed.Harness.Render(bridge, Mix, installed.Display);

        Assert.True(audio.Parameters > 0, "Trimmer exposed no parameters");
        Assert.True(audio.MixChanged, $"Trimmer's {Mix} did not hold at its highest");
        Assert.InRange(audio.Before, 0, 0.00001);
        Assert.InRange(audio.Peak, 2, 8);

        var editor = installed.Harness.VerifyEditor(bridge);
        Assert.True(
            editor.Wine != "none" && editor.Wine == editor.Told,
            $"Wine places the editor at {editor.Wine} but was told {editor.Told}, so clicks land that far away");
    }

    public sealed class Installed() : InstalledEntry(Id)
    {
        private const string Program = "complete access hub.exe";

        private const string References = "tests/Cabinet.Runtime.Tests/Scenarios/References/";

        private const string HomePage = References + "complete-access-home.png";

        private const string ProductsLink = "950,365 1110,411";

        private const string ProductsPage = References + "complete-access-trimmer.png";

        private const string TrimmerCard = "290,465 570,515";

        private const string Settings =
            """{"analyticsPreference":{"OptIn":false,"IncludeUserId":false},"hasAcknowledgedAnalytics":true,"formatPreference_v2":{"AAX":false,"VST2":true,"VST3":true}}""";

        private static readonly TimeSpan Opening = TimeSpan.FromMinutes(3);

        private static readonly TimeSpan Answering = TimeSpan.FromMinutes(1);

        private static readonly TimeSpan Installing = TimeSpan.FromMinutes(5);

        private static readonly TimeSpan Step = TimeSpan.FromSeconds(8);

        private protected override async Task Install(Display display)
        {
            await base.Install(display);
            RestoreSession();
            using var hub = Harness.Open(display);
            var window = hub.UntitledWindow(Program, Opening);
            hub.Until(() => hub.Shows(window, HomePage, ProductsLink), window, "the signed-in home page", Opening);
            hub.Until(
                () =>
                {
                    hub.Click(window, 1028, 388);
                    Thread.Sleep(Step);
                    return hub.Shows(window, ProductsPage, TrimmerCard);
                },
                window,
                "Trimmer among the account's products",
                Answering);
            hub.Click(window, 478, 630);
            hub.Until(
                () => Harness.Holds("VST3", Bridges["VST3"]) && Harness.Holds("VST2", Bridges["VST2"]),
                window,
                "Trimmer installed and bridged",
                Installing);
            hub.Capture(window, "installed");
            await hub.Close();
        }

        private void RestoreSession()
        {
            var user = Directory.GetDirectories(Path.Combine(Harness.Prefix, "drive_c", "users"))
                .Single(directory => Path.GetFileName(directory) != "Public");
            var data = Path.Combine(user, "AppData", "Roaming", "Complete Access Hub");
            var storage = Path.Combine(data, "Local Storage");
            Directory.CreateDirectory(storage);
            File.WriteAllText(Path.Combine(data, "config.json"), Settings);
            using var archive = new GZipStream(
                new MemoryStream(Convert.FromBase64String(Credentials.Read("COMPLETE_ACCESS")["COMPLETE_ACCESS"])),
                CompressionMode.Decompress);
            TarFile.ExtractToDirectory(archive, storage, overwriteFiles: true);
        }
    }
}
