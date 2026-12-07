namespace Cabinet.Runtime.Tests.Scenarios;

public sealed class UjamAppScenario(UjamAppScenario.Installed installed)
    : IClassFixture<UjamAppScenario.Installed>
{
    private const string Id = "ujam-app";

    private const string Window = "UJAM";

    private const string SignInPage = "tests/Cabinet.Runtime.Tests/Scenarios/References/ujam-sign-in.png";

    private const string SignInHeading = "280,415 630,500";

    private static readonly TimeSpan Opening = TimeSpan.FromMinutes(3);

    [Fact]
    public async Task OpensItsSignInPageWithoutAskingForItsInstallService()
    {
        using var manager = installed.Harness.Open(installed.Display);
        var window = manager.Window(Window, Opening);
        manager.Until(() => manager.Shows(window, SignInPage, SignInHeading), window, "the sign-in page", Opening);
        manager.Capture(window, "sign-in");
        await manager.Close();
    }

    public sealed class Installed() : InstalledEntry(Id);
}
