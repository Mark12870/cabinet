namespace Cabinet.Runtime.Tests.Scenarios;

internal static class D16
{
    public sealed record Dialog(
        (int X, int Y) Evaluate,
        (int X, int Y) Activate,
        (int X, int Y) Email,
        (int X, int Y) Password,
        (int X, int Y) SignIn);

    public static readonly Dialog Wide = new((55, 32), (143, 32), (66, -60), (66, -29), (157, 2));

    public static readonly Dialog Short = new((42, 26), (102, 26), (53, -50), (53, -25), (125, 0));

    public static string ContinueEvaluation((int Width, int Height) editor, Dialog dialog) =>
        At(editor, dialog.Evaluate);

    public static void Evaluate(ScenarioHarness harness, Bridge bridge, (int Width, int Height) editor, Dialog dialog) =>
        SignIn(harness, bridge, editor, dialog, dialog.Evaluate);

    public static void Activate(ScenarioHarness harness, Bridge bridge, (int Width, int Height) editor, Dialog dialog) =>
        SignIn(harness, bridge, editor, dialog, dialog.Activate);

    private static void SignIn(
        ScenarioHarness harness,
        Bridge bridge,
        (int Width, int Height) editor,
        Dialog dialog,
        (int X, int Y) start)
    {
        var credentials = Credentials.Read("EMAIL", "PASSWORD");
        var account =
            $"{At(editor, start)}\n"
            + $"{At(editor, dialog.Email)}\t{credentials["EMAIL"]}\n"
            + $"{At(editor, dialog.Password)}\t{credentials["PASSWORD"]}";

        harness.VerifyEditor(
            bridge, controlsAreParameters: false, type: account, click: At(editor, dialog.SignIn), still: 15);
    }

    private static string At((int Width, int Height) editor, (int X, int Y) offset) =>
        $"{editor.Width / 2 + offset.X} {editor.Height / 2 + offset.Y}";
}
