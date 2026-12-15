using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Cabinet.Core.Tests;

namespace Cabinet.Runtime.Tests.Scenarios;

internal sealed class Manager(
    Process launch, Display display, string shots, List<string> typedFields, Func<Task<ScenarioProcessResult>> stop)
    : IDisposable
{
    private const double Likeness = 0.05;

    private const int Drift = 8;

    private static readonly TimeSpan Beat = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Draining = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Answer = TimeSpan.FromSeconds(30);

    private readonly Task<string> said = launch.StandardOutput.ReadToEndAsync();
    private readonly Task<string> complained = launch.StandardError.ReadToEndAsync();
    private int taken;

    public string Window(string title, TimeSpan patience) =>
        WindowMatching($"^{Regex.Escape(title)}$", patience);

    public string VersionedWindow(string title, TimeSpan patience) =>
        WindowMatching($@"^{Regex.Escape(title)} [0-9]+(\.[0-9]+)+$", patience);

    public string UntitledWindow(string program, TimeSpan patience) =>
        WindowMatching($"^{Regex.Escape(program)}$", patience, "--classname");

    private string WindowMatching(string pattern, TimeSpan patience, string field = "--name")
    {
        var deadline = DateTime.UtcNow + patience;
        while (DateTime.UtcNow < deadline)
        {
            var found = Xdotool("search", "--onlyvisible", field, pattern).Output.Trim();
            if (found.Length > 0)
            {
                return found.Split('\n')[0];
            }

            Thread.Sleep(Beat);
        }

        var shown = Xdotool("search", "--onlyvisible", "--name", ".+", "getwindowname", "%@").Output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        throw new TimeoutException($"no window matching {pattern} appeared within {patience}; the display showed [{string.Join(", ", shown)}]");
    }

    public void Click(string window, int x, int y) =>
        Xdotool("mousemove", "--window", window, $"{x}", $"{y}", "click", "1", "mousemove", "restore");

    public void Choose(string window, int x, int y)
    {
        Xdotool("mousemove", "--window", window, $"{x}", $"{y}");
        Thread.Sleep(Beat);
        Click(window, x, y);
    }

    public void HoldClick(string window, int x, int y) =>
        Xdotool("windowfocus", window, "mousemove", "--window", window, $"{x}", $"{y}", "mousedown", "1", "sleep", "0.2", "mouseup", "1", "mousemove", "restore");

    public void HoverClick(string window, int x, int y)
    {
        Xdotool("mousemove", "--window", window, $"{x}", $"{y}");
        Thread.Sleep(Beat);
        HoldClick(window, x, y);
    }

    public void Resize(string window, int width, int height) =>
        Xdotool("windowsize", window, $"{width}", $"{height}");

    public void Type(string window, int x, int y, string text)
    {
        Click(window, x, y);
        Thread.Sleep(Beat);
        Xdotool("key", "ctrl+a", "BackSpace");
        Run("xdotool", text, "type", "--file", "-");
        typedFields.AddRange(text.Length > 0 ? [FieldAround(x, y)] : []);
    }

    public static string FieldAround(int x, int y) => $"{x - 220},{y - 28} {x + 220},{y + 28}";

    public void Press(string key) => Xdotool("key", key);

    public void Press(string window, string key) => Xdotool("key", "--window", window, key);

    public void ScrollDown(string window, int x, int y, int steps) =>
        Xdotool("mousemove", "--window", window, $"{x}", $"{y}", "click", "--repeat", $"{steps}", "--delay", "100", "5");

    public string Capture(string window, string name, string hidden = "")
    {
        var raw = Path.Combine(shots, $"{++taken:00}-{name}.xwd");
        var png = Path.ChangeExtension(raw, ".png");
        Run("xwd", null, "-id", window, "-silent", "-out", raw);
        var covered = typedFields.Prepend(hidden).Where(region => region.Length > 0).Select(region => $"rectangle {region}");
        Run("magick", null, [raw, .. covered.SelectMany(rectangle => new[] { "-fill", "black", "-draw", rectangle }), png]);
        File.Delete(raw);
        return png;
    }

    public bool Shows(string window, string reference, string region)
    {
        var corners = region.Split(' ', ',').Select(int.Parse).ToArray();
        var raw = Path.Combine(Path.GetTempPath(), $"cabinet-{Guid.NewGuid():N}.xwd");
        var crop = Path.ChangeExtension(raw, ".png");
        var expected = Path.ChangeExtension(raw, ".reference.png");
        try
        {
            Run("xwd", null, "-id", window, "-silent", "-out", raw);
            Run("magick", null, Repo.Path(reference), "PNG24:" + expected);
            var left = Math.Max(0, corners[0] - Drift);
            var top = Math.Max(0, corners[1] - Drift);
            Run("magick", null, raw, "-crop", $"{corners[2] + Drift - left}x{corners[3] + Drift - top}+{left}+{top}", "+repage", "PNG24:" + crop);
            var compared = Run("magick", null, "compare", "-metric", "RMSE", "-subimage-search", "-alpha", "off", crop, expected, "null:");
            var distance = Regex.Match(compared.Error, @"\(([0-9.e+-]+)\)");
            return distance.Success && double.Parse(distance.Groups[1].Value, CultureInfo.InvariantCulture) < Likeness;
        }
        finally
        {
            File.Delete(raw);
            File.Delete(crop);
            File.Delete(expected);
        }
    }

    public (int X, int Y)? Find(string window, string reference, string region, string hidden = "")
    {
        var corners = region.Split(' ', ',').Select(int.Parse).ToArray();
        var left = Math.Max(0, corners[0] - Drift);
        var top = Math.Max(0, corners[1] - Drift);
        var raw = Path.Combine(Path.GetTempPath(), $"cabinet-{Guid.NewGuid():N}.xwd");
        var crop = Path.ChangeExtension(raw, ".png");
        var expected = Path.ChangeExtension(raw, ".reference.png");
        try
        {
            Run("xwd", null, "-id", window, "-silent", "-out", raw);
            var arguments = new List<string> { raw };
            if (hidden.Length > 0)
            {
                arguments.AddRange(["-fill", "black", "-draw", $"rectangle {hidden}"]);
            }

            arguments.AddRange(
            [
                "-crop",
                $"{corners[2] + Drift - left}x{corners[3] + Drift - top}+{left}+{top}",
                "+repage",
                "-colorspace",
                "Gray",
                "-threshold",
                "50%",
                "PNG24:" + crop,
            ]);
            Run("magick", null, arguments.ToArray());
            Run(
                "magick",
                null,
                Repo.Path(reference),
                "-colorspace",
                "Gray",
                "-threshold",
                "50%",
                "PNG24:" + expected);
            var compared = Run("magick", null, "compare", "-metric", "RMSE", "-subimage-search", "-alpha", "off", crop, expected, "null:");
            var distance = Regex.Match(compared.Error, @"\(([0-9.e+-]+)\) @ (\d+),(\d+)");
            if (!distance.Success || double.Parse(distance.Groups[1].Value, CultureInfo.InvariantCulture) >= Likeness)
            {
                return null;
            }

            var x = int.Parse(distance.Groups[2].Value, CultureInfo.InvariantCulture);
            var y = int.Parse(distance.Groups[3].Value, CultureInfo.InvariantCulture);
            return (left + x, top + y);
        }
        finally
        {
            File.Delete(raw);
            File.Delete(crop);
            File.Delete(expected);
        }
    }

    public void Until(Func<bool> done, string window, string what, TimeSpan patience, string? hidden = "")
    {
        var deadline = DateTime.UtcNow + patience;
        while (!done())
        {
            if (DateTime.UtcNow >= deadline)
            {
                if (hidden is not null)
                {
                    Capture(window, "gave-up", hidden);
                }

                throw new TimeoutException($"{what} did not happen within {patience}");
            }

            Thread.Sleep(Beat);
        }
    }

    public void UntilServedBy(Uri service, Func<bool> done, string window, string what, TimeSpan patience)
    {
        try
        {
            Until(done, window, what, patience);
        }
        catch (TimeoutException)
        {
            using var client = new HttpClient { Timeout = Answer };
            using var response = client.GetAsync(service).GetAwaiter().GetResult();

            if ((int)response.StatusCode >= 500)
            {
                response.EnsureSuccessStatusCode();
            }

            throw;
        }
    }

    public async Task<string> Close()
    {
        var stopped = await stop();
        using var deadline = new CancellationTokenSource(Patience);
        await launch.WaitForExitAsync(deadline.Token);
        await Task.WhenAll(said, complained);
        var log = Keep($"stop:\n{stopped.Said}");
        Assert.True(stopped.ExitCode == 0, log);
        return log;
    }

    public async Task WaitForExit(TimeSpan patience, string logName)
    {
        using var deadline = new CancellationTokenSource(patience);
        try
        {
            await launch.WaitForExitAsync(deadline.Token);
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException($"the manager did not exit within {patience}");
        }

        await Task.WhenAll(said, complained);
        Keep("exited", logName);
    }

    public void Dispose()
    {
        if (!launch.HasExited)
        {
            launch.Kill(entireProcessTree: true);
            launch.WaitForExit();
            if (Task.WaitAll([said, complained], Draining))
            {
                Keep("killed before it closed");
            }
        }

        launch.Dispose();
    }

    private string Keep(string ending, string name = "launch")
    {
        var log = $"{said.Result}\nstderr:\n{complained.Result}\nexit: {launch.ExitCode}\n{ending}";
        File.WriteAllText(Path.Combine(shots, $"{name}.log"), log);
        return log;
    }

    private ScenarioProcessResult Xdotool(params string[] arguments) => Run("xdotool", null, arguments);

    private ScenarioProcessResult Run(string file, string? input, params string[] arguments)
    {
        var info = new ProcessStartInfo(file)
        {
            RedirectStandardInput = input is not null,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        display.Configure(info);
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info) ?? throw new InvalidOperationException($"could not start {file}");
        if (input is not null)
        {
            process.StandardInput.Write(input);
            process.StandardInput.Close();
        }

        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return new ScenarioProcessResult(process.ExitCode, output, error);
    }
}
