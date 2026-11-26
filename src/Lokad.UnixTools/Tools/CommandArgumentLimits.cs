namespace Lokad.UnixTools.Tools;

/// <summary>Bounds argument vectors constructed by find and xargs before dispatch.</summary>
internal static class CommandArgumentLimits
{
    public const int MaximumCount = 65536;
    public const int MaximumCharacters = 8 * 1024 * 1024; // 16 MiB of UTF-16.
}
