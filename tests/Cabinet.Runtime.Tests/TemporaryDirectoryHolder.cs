using System.Diagnostics;

namespace Cabinet.Runtime.Tests;

public sealed class TemporaryDirectoryHolder : IDisposable
{
    private readonly Process holder;

    public TemporaryDirectoryHolder()
    {
        var info = new ProcessStartInfo("flatpak", ["run", "--command=sleep", Host.App, "infinity"]) { UseShellExecute = false };
        RuntimeTestEnvironment.Apply(info);

        holder = Process.Start(info) ?? throw new InvalidOperationException("could not start the instance holding Cabinet's /tmp");
    }

    public void Dispose()
    {
        holder.Kill(entireProcessTree: true);
        holder.WaitForExit();
        holder.Dispose();
    }
}
