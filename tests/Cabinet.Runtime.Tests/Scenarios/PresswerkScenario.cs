namespace Cabinet.Runtime.Tests.Scenarios;

public sealed class PresswerkScenario(PresswerkScenario.Installed installed)
    : IClassFixture<PresswerkScenario.Installed>
{
    private const string Id = "presswerk";

    private const string Mix = "Mix 1";

    private static readonly Dictionary<string, string> Bridges = new()
    {
        ["VST3"] = "Presswerk.vst3",
    };

    public static TheoryData<string> Formats => InstalledEntry.Formats(Id);

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task OpensItsEditorAndPassesAudio(string format)
    {
        Assert.True(
            Bridges.ContainsKey(format),
            $"{Id} declares {format}, which this scenario does not say how to find");
        var bridge = installed.Harness.Plugin(format, Bridges[format]);

        installed.Harness.VerifyEditor(bridge);
        var audio = await installed.Harness.Render(bridge, Mix, installed.Display);

        Assert.True(audio.Parameters > 0, $"{installed.Entry.Name} exposed no parameters");
        Assert.True(audio.MixChanged, $"{installed.Entry.Name}'s {Mix} did not hold at its maximum");
        Assert.InRange(audio.Before, 0, 0.00001);
        Assert.InRange(audio.Tail, 0, 1);
        Assert.InRange(audio.Peak, 0.025, 1);
    }

    public sealed class Installed() : InstalledEntry(Id);
}
