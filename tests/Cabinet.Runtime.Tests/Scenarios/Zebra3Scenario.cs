namespace Cabinet.Runtime.Tests.Scenarios;

public sealed class Zebra3Scenario(Zebra3Scenario.Installed installed)
    : IClassFixture<Zebra3Scenario.Installed>
{
    private const string Id = "zebra3";

    private const int Note = 60;

    private static readonly Dictionary<string, string> Bridges = new()
    {
        ["VST3"] = "Zebra3.vst3",
    };

    public static TheoryData<string> Formats => InstalledEntry.Formats(Id);

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task OpensItsEditorAndPlaysANote(string format)
    {
        Assert.True(
            Bridges.ContainsKey(format),
            $"{Id} declares {format}, which this scenario does not say how to find");
        var bridge = installed.Harness.Plugin(format, Bridges[format]);

        installed.Harness.VerifyEditor(bridge);
        var audio = await installed.Harness.Play(bridge, Note, installed.Display);

        Assert.True(audio.Parameters > 0, $"{installed.Entry.Name} exposed no parameters");
        Assert.InRange(audio.Before, 0, 0.00001);
        Assert.InRange(audio.Tail, 8.8e-05, 1);
        Assert.InRange(audio.Peak, 0.00056, 1);
    }

    public sealed class Installed() : InstalledEntry(Id);
}
