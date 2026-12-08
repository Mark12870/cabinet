namespace Cabinet.Runtime.Tests.Scenarios;

public sealed class Sigmund2Scenario(Sigmund2Scenario.Installed installed)
    : IClassFixture<Sigmund2Scenario.Installed>
{
    private const string Id = "sigmund-2";

    private const string Mix = "FX Amount";

    private static readonly (int Width, int Height) Editor = (1500, 596);

    private static readonly Dictionary<string, string> Bridges = new()
    {
        ["VST3"] = "D16 Group/Sigmund2.vst3",
    };

    public static TheoryData<string> Formats => InstalledEntry.Formats(Id);

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task OpensItsEditorAndEchoes(string format)
    {
        Assert.True(
            Bridges.ContainsKey(format),
            $"{Id} declares {format}, which this scenario does not say how to find");
        var bridge = installed.Harness.Plugin(format, Bridges[format]);

        D16.Evaluate(installed.Harness, bridge, Editor, D16.Wide);
        var editor = installed.Harness.VerifyEditor(bridge, click: D16.ContinueEvaluation(Editor, D16.Wide));
        Assert.True(
            editor.Wine != "none" && editor.Wine == editor.Told,
            $"Wine places the editor at {editor.Wine} but was told {editor.Told}, so clicks land that far away");
        var audio = await installed.Harness.Render(bridge, Mix, installed.Display);

        Assert.True(audio.Parameters > 0, $"{installed.Entry.Name} exposed no parameters");
        Assert.True(audio.MixChanged, $"{installed.Entry.Name}'s {Mix} did not hold at its maximum");
        Assert.InRange(audio.Before, 0, 0.00001);
        Assert.InRange(audio.Tail, 0.0045, 1);
        Assert.InRange(audio.Peak, 0.026, 1);
    }

    public sealed class Installed() : InstalledEntry(Id);
}
