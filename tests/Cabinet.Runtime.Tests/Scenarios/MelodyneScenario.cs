namespace Cabinet.Runtime.Tests.Scenarios;

public sealed class MelodyneScenario(MelodyneScenario.Installed installed)
    : IClassFixture<MelodyneScenario.Installed>
{
    private const string Id = "melodyne";

    private const string MelodynePlayerThenClose = "441 246 595 306";

    private const string InspectorToggle = "22 41";

    private static readonly TakeDrag HeldNote = new(MelodynePlayerThenClose, "560 334", "570 310", TimeSpan.FromSeconds(8));

    private const string Effect = "VST3: Melodyne (Celemony)";

    private static readonly Dictionary<string, string> Bridges = new()
    {
        ["VST3"] = "Celemony/Melodyne/Melodyne.vst3",
    };

    public static TheoryData<string> Formats => InstalledEntry.Formats(Id);

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task OpensItsEditorAsAPlayerAndPassesAudioThrough(string format)
    {
        Assert.True(
            Bridges.ContainsKey(format),
            $"{Id} declares {format}, which this scenario does not say how to find");
        var bridge = installed.Harness.Plugin(format, Bridges[format]);

        var editor = installed.Harness.VerifyEditor(
            bridge, controlsAreParameters: false, click: MelodynePlayerThenClose, press: InspectorToggle);
        Assert.True(
            editor.Wine != "none" && editor.Wine == editor.Told,
            $"Wine places the editor at {editor.Wine} but was told {editor.Told}, so clicks land that far away");
        var audio = await installed.Harness.Render(bridge, "", installed.Display);

        Assert.True(audio.Parameters > 0, $"{installed.Entry.Name} exposed no parameters");
        Assert.InRange(audio.Before, 0, 0.00001);
        Assert.InRange(audio.Tail, 0, 0.00001);
        Assert.InRange(audio.Peak, 0.2, 0.3);
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task PassesAVoiceTakeThroughUnchangedAsTakeFx(string format)
    {
        Assert.True(
            Bridges.ContainsKey(format),
            $"{Id} declares {format}, which this scenario does not say how to find");
        var bridge = installed.Harness.Plugin(format, Bridges[format]);

        var take = await installed.Harness.RenderAsTake(bridge, Effect, installed.Display);

        Assert.InRange(take.NoiseReduction, -1, 1);
        Assert.InRange(take.VoiceChange, -1, 1);
        Assert.InRange(take.Difference, -180, -60);
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task KeepsReaperRespondingWhileANoteIsHeld(string format)
    {
        Assert.True(
            Bridges.ContainsKey(format),
            $"{Id} declares {format}, which this scenario does not say how to find");
        var bridge = installed.Harness.Plugin(format, Bridges[format]);

        var stall = await installed.Harness.LongestStallWhileDragging(bridge, Effect, installed.Display, HeldNote);

        Assert.InRange(stall.TotalSeconds, 0, 2);
    }

    public sealed class Installed() : InstalledEntry(Id);
}
