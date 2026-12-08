namespace Cabinet.Runtime.Tests.Scenarios;

public sealed class Lush2Scenario(Lush2Scenario.Installed installed)
    : IClassFixture<Lush2Scenario.Installed>
{
    private const string Id = "lush-2";

    private const int Note = 60;

    private const string InvertToggle = "552 600";

    private static readonly (int Width, int Height) Editor = (1550, 945);

    private static readonly Dictionary<string, string> Bridges = new()
    {
        ["VST3"] = "D16 Group/Lush2.vst3",
    };

    public static TheoryData<string> Formats => InstalledEntry.Formats(Id);

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task OpensItsEditorAndPlaysANoteThoughItsControlsAreNotParameters(string format)
    {
        Assert.True(
            Bridges.ContainsKey(format),
            $"{Id} declares {format}, which this scenario does not say how to find");
        var bridge = installed.Harness.Plugin(format, Bridges[format]);

        D16.Evaluate(installed.Harness, bridge, Editor, D16.Wide);
        var editor = installed.Harness.VerifyEditor(
            bridge, controlsAreParameters: false, click: D16.ContinueEvaluation(Editor, D16.Wide), press: InvertToggle);
        Assert.True(
            editor.Wine != "none" && editor.Wine == editor.Told,
            $"Wine places the editor at {editor.Wine} but was told {editor.Told}, so clicks land that far away");
        var audio = await installed.Harness.Play(bridge, Note, installed.Display);

        Assert.True(audio.Parameters > 0, $"{installed.Entry.Name} exposed no parameters");
        Assert.InRange(audio.Before, 0, 0.00001);
        Assert.InRange(audio.Tail, 0.0024, 1);
        Assert.InRange(audio.Peak, 0.019, 1);
    }

    public sealed class Installed() : InstalledEntry(Id);
}
