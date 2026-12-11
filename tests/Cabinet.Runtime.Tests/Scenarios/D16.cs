namespace Cabinet.Runtime.Tests.Scenarios;

internal static class D16
{
    public sealed record Dialog(string Evaluate, string Activate, string Email, string Password, string SignIn);

    public static readonly Dialog Standard = new("+55 +32", "+143 +32", "+66 -60", "+66 -29", "+157 +2");

    public static readonly string ContinueEvaluation = Standard.Evaluate;

    public static void Evaluate(ScenarioHarness harness, Bridge bridge) => Evaluate(harness, bridge, Standard);

    public static void Evaluate(ScenarioHarness harness, Bridge bridge, Dialog dialog) =>
        SignIn(harness, bridge, dialog, dialog.Evaluate);

    public static void Activate(ScenarioHarness harness, Bridge bridge) =>
        SignIn(harness, bridge, Standard, Standard.Activate);

    private static void SignIn(ScenarioHarness harness, Bridge bridge, Dialog dialog, string start)
    {
        var credentials = Credentials.Read("EMAIL", "PASSWORD");
        var account =
            $"{start}\n"
            + $"{dialog.Email}\t{credentials["EMAIL"]}\n"
            + $"{dialog.Password}\t{credentials["PASSWORD"]}";

        harness.VerifyEditor(bridge, controlsAreParameters: false, type: account, click: dialog.SignIn, still: 15);
    }
}
