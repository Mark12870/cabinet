using Cabinet.Core;

namespace Cabinet.Core.Tests;

public sealed class StreamingRunner(params string[] lines) : IProcessRunner
{
    public IReadOnlyList<string> LastArguments { get; private set; } = [];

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
        LastArguments = args;

        foreach (var line in lines)
        {
            onOutput?.Invoke(line);
        }

        WineBoot.Finish(args, env);
        return new ProcessResult(0, "", "");
    }
}
