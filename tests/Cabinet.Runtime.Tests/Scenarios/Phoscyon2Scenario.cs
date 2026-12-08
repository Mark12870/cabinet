namespace Cabinet.Runtime.Tests.Scenarios;

public sealed class Phoscyon2Scenario(Phoscyon2Scenario.Installed installed)
    : IClassFixture<Phoscyon2Scenario.Installed>
{
    private const string Id = "phoscyon-2";

    private const int Note = 48;

    private static readonly D16.Dialog Dialog = new((55, 32), (143, 32), (66, -79), (66, -50), (159, -19));

    private static readonly (int Width, int Height) Editor = (1180, 877);

    private static readonly Dictionary<string, string> Bridges = new()
    {
        ["VST3"] = "D16 Group/Phoscyon2.vst3",
    };

    public static TheoryData<string> Formats => InstalledEntry.Formats(Id);

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task OpensItsEditorAndPlaysItsPatternWithTheHost(string format)
    {
        Assert.True(
            Bridges.ContainsKey(format),
            $"{Id} declares {format}, which this scenario does not say how to find");
        var bridge = installed.Harness.Plugin(format, Bridges[format]);

        D16.Evaluate(installed.Harness, bridge, Editor, Dialog);
        var editor = installed.Harness.VerifyEditor(bridge, click: D16.ContinueEvaluation(Editor, Dialog));
        Assert.True(
            editor.Wine != "none" && editor.Wine == editor.Told,
            $"Wine places the editor at {editor.Wine} but was told {editor.Told}, so clicks land that far away");
        var audio = await installed.Harness.Play(bridge, Note, installed.Display);

        Assert.True(audio.Parameters > 0, $"{installed.Entry.Name} exposed no parameters");
        Assert.InRange(audio.Before, 0.0084, 1);
        Assert.InRange(audio.Tail, 0.0082, 1);
        Assert.InRange(audio.Peak, 0.058, 1);
    }

    public sealed class Installed() : InstalledEntry(Id);
}
