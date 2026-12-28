using System.Globalization;
using System.Text.RegularExpressions;

namespace Cabinet.Runtime.Tests.Scenarios;

public sealed class HumanoidScenario(HumanoidScenario.Installed installed)
    : IClassFixture<HumanoidScenario.Installed>
{
    private const string Id = "humanoid";

    private const string Mix = "Dry/Wet Mix";

    private const string ContinueTrial = "718 470";

    private const string Transform = "12 579 391";

    private static readonly Dictionary<string, string> Bridges = new()
    {
        ["VST3"] = "Humanoid.vst3",
    };

    public static TheoryData<string> Formats => InstalledEntry.Formats(Id);

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task OpensItsEditorAndResynthesises(string format)
    {
        Assert.True(
            Bridges.ContainsKey(format),
            $"{Id} declares {format}, which this scenario does not say how to find");
        var bridge = installed.Harness.Plugin(format, Bridges[format]);

        var editor = installed.Harness.VerifyEditor(bridge, click: ContinueTrial, control: Transform);
        Assert.True(
            editor.Wine != "none" && editor.Wine == editor.Told,
            $"Wine places the editor at {editor.Wine} but was told {editor.Told}, so clicks land that far away");
        var audio = await installed.Harness.Render(bridge, Mix, installed.Display);

        Assert.True(audio.Parameters > 0, $"{installed.Entry.Name} exposed no parameters");
        Assert.True(audio.MixChanged, $"{installed.Entry.Name}'s {Mix} did not hold fully wet");
        Assert.InRange(audio.Before, 0, 0.00001);
        Assert.InRange(audio.Peak, 0.2, 0.3);
    }

    [Fact]
    public async Task CompositionFramesWaitForTheDisplay()
    {
        var said = await installed.Harness.RunInPrefix("frame-latency", installed.Display);

        var paced = Regex.Match(said, @"frames_per_second=(\d+) refresh_rate=(\d+)");
        Assert.True(paced.Success, said);
        var framesPerSecond = int.Parse(paced.Groups[1].Value, CultureInfo.InvariantCulture);
        var refreshRate = int.Parse(paced.Groups[2].Value, CultureInfo.InvariantCulture);
        Assert.InRange(framesPerSecond, refreshRate / 4, refreshRate * 3 / 2);
    }

    public sealed class Installed() : BabyAudioEntry(Id);
}
