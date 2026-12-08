namespace Cabinet.Runtime.Tests.Scenarios;

public sealed class TwangstromScenario(TwangstromScenario.Installed installed)
    : IClassFixture<TwangstromScenario.Installed>
{
    private const string Id = "twangstrom";

    private const string Mix = "Mix";

    private static readonly Dictionary<string, string> Bridges = new()
    {
        ["VST3"] = "Twangstrom.vst3",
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
        Assert.InRange(audio.Tail, 0.0031, 1);
        Assert.InRange(audio.Peak, 0.027, 1);
    }

    public sealed class Installed() : InstalledEntry(Id);
}
