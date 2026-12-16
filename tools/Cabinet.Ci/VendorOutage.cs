using System.Net;
using System.Security.Authentication;
using System.Text.RegularExpressions;

namespace Cabinet.Ci;

internal static partial class VendorOutage
{
    public const string Record = "unavailable.txt";

    public static string? InInstall(string said) =>
        said.Contains("could not download", StringComparison.Ordinal) && CurlFailure().Match(said) is { Success: true } found
            ? found.Value.Trim()
            : said.Contains("Winetricks dependencies exited", StringComparison.Ordinal)
              && UnreachableMirror().Match(said) is { Success: true } mirror
                ? $"Winetricks could not reach {mirror.Groups[1].Value}"
                : null;

    public static string? InPlugin(string wineLog) =>
        UnreachableServer().Match(wineLog) is { Success: true } found ? found.Value.Trim() : null;

    public static string? Of(Exception exception) => exception switch
    {
        HttpRequestException { StatusCode: null, InnerException: not AuthenticationException } refused => refused.Message,
        HttpRequestException { StatusCode: { } status } answered when Transient(status) => answered.Message,
        TaskCanceledException { InnerException: TimeoutException } => "the vendor's server did not answer in time",
        _ => null,
    };

    private static bool Transient(HttpStatusCode status) =>
        status == HttpStatusCode.TooManyRequests || (int)status >= 500;

    [GeneratedRegex(@"err:wininet:[^\n]*failed: 12029[^\n]*")]
    private static partial Regex UnreachableServer();

    [GeneratedRegex(@"Failed to connect \(hostname='([^']+)', errno=\d+\)")]
    private static partial Regex UnreachableMirror();

    [GeneratedRegex(@"curl: \((?:6|7|28|35|52|56)\)[^\n]*|curl: \(22\)[^\n]*error: (?:429|5\d\d)[^\n]*|curl: \(60\)[^\n]*certificate has expired[^\n]*")]
    private static partial Regex CurlFailure();
}
