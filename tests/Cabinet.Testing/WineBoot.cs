namespace Cabinet.Core.Tests;

public static class WineBoot
{
    public static void Finish(IReadOnlyList<string> args, IReadOnlyDictionary<string, string>? env)
    {
        if (args is ["wineboot", "--init"] && env?.GetValueOrDefault("WINEPREFIX") is { } prefix)
        {
            Populate(prefix);
        }
    }

    public static Action<IReadOnlyList<string>> FinishingOnly(string prefix, int boot)
    {
        var boots = 0;
        return args =>
        {
            if (args is ["wineboot", "--init"] && ++boots == boot)
            {
                Populate(prefix);
            }
        };
    }

    private static void Populate(string prefix)
    {
        foreach (var system in new[] { "system32", "syswow64" })
        {
            var directory = Path.Combine(prefix, "drive_c", "windows", system);
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "kernel32.dll"), "");
        }
    }
}
