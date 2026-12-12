namespace Cabinet.Runtime.Tests.Scenarios;

public sealed class AutoTuneCentralScenario(AutoTuneCentralScenario.Installed installed)
    : IClassFixture<AutoTuneCentralScenario.Installed>
{
    private const string Id = "auto-tune-central";

    private const string Title = "AutoTune Central";

    private const string WindowsPowerShell = @"C:\windows\system32\WindowsPowerShell\v1.0\powershell.exe";

    private const string Products = @"C:\Program Files\Auto-Tune Central\resources\getProducts.ps1";

    private const string References = "tests/Cabinet.Runtime.Tests/Scenarios/References/";

    private const string PluginsPage = References + "auto-tune-central-plugins.png";

    private const string Licences = "55,270 615,470";

    private static readonly TimeSpan Opening = TimeSpan.FromMinutes(3);

    private static readonly TimeSpan Settling = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task FindsItselfAmongAntaresProductsThroughWindowsPowerShell()
    {
        var listing = Path.Combine(installed.Harness.Home, ".antares-products.json");
        var batch = Path.Combine(installed.Harness.Home, ".antares-products.cmd");
        await File.WriteAllTextAsync(
            batch,
            $"\"{WindowsPowerShell}\" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{Products}\" \"[Aa]ntares\" > \"{ScenarioHarness.Windows(listing)}\"\r\n",
            TestContext.Current.CancellationToken);

        await installed.Harness.RunProgram(
            installed.Display, "wine", "cmd", "/c", "start", "/wait", "/min", "cmd", "/c", ScenarioHarness.Windows(batch));

        Assert.True(File.Exists(listing), $"{WindowsPowerShell} wrote no product list from {Products}");
        Assert.Contains(
            $"\"name\": \"{installed.Entry.Name} {installed.Entry.Version}\"",
            await File.ReadAllTextAsync(listing, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReopensSignedInAtItsPluginsPage()
    {
        using var manager = installed.Harness.Open(installed.Display);
        var window = manager.Window(Title, Opening);
        manager.Until(() => manager.Shows(window, PluginsPage, Licences), window, "the signed-in Plugins page", Opening);
        Thread.Sleep(Settling);
        manager.Until(
            () => manager.Shows(window, PluginsPage, Licences), window, "the Plugins page after it reloads", Opening);
        manager.Capture(window, "reopened");
        await manager.Close();
    }

    public sealed class Installed() : InstalledEntry(Id)
    {
        private const string SignInPage = References + "auto-tune-central-sign-in.png";

        private const string SignInForm = "645,295 1032,628";

        private const string LicencePage = References + "auto-tune-central-licence.png";

        private const string LicenceHeading = "380,370 635,530";

        private const string CredentialFields = "640,320 1040,500";

        private static readonly TimeSpan Answering = TimeSpan.FromMinutes(1);

        private protected override async Task Install(Display display)
        {
            await base.Install(display);
            using var manager = Harness.Open(display);
            var window = manager.Window(Title, Opening);
            manager.Until(() => manager.Shows(window, SignInPage, SignInForm), window, "the sign-in page", Opening);
            var credentials = Credentials.Read("EMAIL", "PASSWORD");
            await Harness.SendText(display, Title, 838, 355, credentials["EMAIL"]);
            await Harness.SendText(display, Title, 820, 467, credentials["PASSWORD"]);
            manager.HoverClick(window, 657, 527);
            await Harness.SendText(display, Title, 838, 604, "");
            manager.Until(
                () => manager.Shows(window, LicencePage, LicenceHeading),
                window, "the licence agreement", Answering, CredentialFields);
            manager.HoverClick(window, 530, 499);
            manager.Until(
                () => manager.Shows(window, PluginsPage, Licences),
                window, "the signed-in Plugins page", Opening, CredentialFields);
            await manager.Close();
        }
    }
}
