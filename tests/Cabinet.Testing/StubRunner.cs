using Cabinet.Core;

namespace Cabinet.Core.Tests;

public sealed class StubRunner(ProcessResult result) : IProcessRunner
{
    public ProcessResult Run(
        string file,
        IReadOnlyList<string> args,
        IReadOnlyDictionary<string, string>? env = null,
        Action<string>? onOutput = null,
        string? workingDirectory = null,
        string? logTo = null,
        IReadOnlySet<string>? blankEnvironment = null,
        bool interactive = false,
        CancellationToken cancellationToken = default)
    {
        if (args is [Prefixes.PathsMode])
        {
            return new ProcessResult(0, SessionFiles.Printed(env ?? new Dictionary<string, string>()), "");
        }

        if (result.Ok)
        {
            WineBoot.Finish(args, env);
        }

        return RecordingRunner.Logged(result, logTo);
    }
}
