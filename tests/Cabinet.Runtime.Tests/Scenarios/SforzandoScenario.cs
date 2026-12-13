namespace Cabinet.Runtime.Tests.Scenarios;

public sealed class SforzandoScenario(SforzandoScenario.Installed installed)
    : IClassFixture<SforzandoScenario.Installed>
{
    private const string Id = "sforzando";

    private const int Note = 60;

    private const string ControlsTab = "114 88";

    private const string TableWarp2 =
        "<?xml version=\"1.0\" ?><AriaSave version=\"1982\" productID=\"1014\">"
        + "<Slot id=\"0\" name=\"TableWarp2\" bankId=\"3103\" version=\"1000\" channel=\"-1\" poly=\"32\">"
        + "<Main id=\"0\" value=\"1\" /></Slot></AriaSave>";

    private static readonly Dictionary<string, string> Bridges = new()
    {
        ["VST3"] = "sforzando.vst3",
    };

    public static TheoryData<string> Formats => InstalledEntry.Formats(Id);

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task OpensItsEditorAndPlaysTheSynthItShips(string format)
    {
        Assert.True(
            Bridges.ContainsKey(format),
            $"{Id} declares {format}, which this scenario does not say how to find");
        var bridge = installed.Harness.Plugin(format, Bridges[format]);
        var state = Content.ChunkState(
            Path.Combine(installed.Harness.Artefacts, $"{format}.carxs"),
            format,
            bridge.Plugin,
            Content.Plogue(TableWarp2));

        installed.Harness.VerifyEditor(bridge, controlsAreParameters: false, press: ControlsTab);
        var audio = await installed.Harness.Play(bridge, Note, installed.Display, state: state);

        Assert.True(audio.Parameters > 0, $"{installed.Entry.Name} exposed no parameters");
        Assert.InRange(audio.Before, 0, 0.00001);
        Assert.InRange(audio.Tail, 0.000015, 1);
        Assert.InRange(audio.Peak, 0.027, 1);
    }

    public sealed class Installed() : InstalledEntry(Id);
}
