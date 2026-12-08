namespace Cabinet.Runtime.Tests.Scenarios;

public sealed class Nepheton2Scenario(Nepheton2Scenario.Installed installed)
    : IClassFixture<Nepheton2Scenario.Installed>
{
    private const string Id = "nepheton-2";

    private const int Note = 36;

    private static readonly (int Width, int Height) Editor = (1290, 971);

    private static readonly Dictionary<string, string> Bridges = new()
    {
        ["VST3"] = "D16 Group/Nepheton2.vst3",
    };

    public static TheoryData<string> Formats => InstalledEntry.Formats(Id);

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task OpensItsEditorAndPlaysItsPatternWithTheHostThoughItsControlsAreNotParameters(string format)
    {
        Assert.True(
            Bridges.ContainsKey(format),
            $"{Id} declares {format}, which this scenario does not say how to find");
        var bridge = installed.Harness.Plugin(format, Bridges[format]);

        D16.Evaluate(installed.Harness, bridge, Editor, D16.Wide);
        var editor = installed.Harness.VerifyEditor(bridge, controlsAreParameters: false, click: D16.ContinueEvaluation(Editor, D16.Wide));
        Assert.True(
            editor.Wine != "none" && editor.Wine == editor.Told,
            $"Wine places the editor at {editor.Wine} but was told {editor.Told}, so clicks land that far away");
        var audio = await installed.Harness.Play(bridge, Note, installed.Display);

        Assert.True(audio.Parameters > 0, $"{installed.Entry.Name} exposed no parameters");
        Assert.InRange(audio.Before, 0.023, 1);
        Assert.InRange(audio.Tail, 0.021, 1);
        Assert.InRange(audio.Peak, 0.097, 1);
    }

    public sealed class Installed() : InstalledEntry(Id);
}
