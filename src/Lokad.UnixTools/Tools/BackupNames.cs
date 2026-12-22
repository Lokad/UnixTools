using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

internal static class BackupNames
{
    // Do not impose an integer width on an existing series of decimal suffixes.
    internal static async Task<(ResolvedPath Parent, string? Version, OperationError? Error)> FindVersionAsync(
        IShellHost host, ResolvedPath destination, BackupMode mode, CancellationToken token)
    {
        string? version = null;
        var path = destination.Lookup.Path.TrimEnd('/');
        var slash = path.LastIndexOf('/');
        var parent = PathResolution.ResolveReadArgument(slash == 0 ? "/" : path[..slash], ShellPath.Root);
        var listing = await host.ListDirectoryAsync(parent.Lookup, DirectoryMetadataRequest.None,
            DirectorySnapshotRequest.None, DirectoryAccessPattern.SingleDirectory, token).ConfigureAwait(false);
        if (listing.Error is { } error)
            return (parent, null, error);
        var prefix = destination.Absolute.FileName + ".~";
        foreach (var entry in listing.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry.IsDot)
                continue;
            if (!entry.HasValidName)
                return (parent, null, DirectoryEntry.InvalidName);
            var name = entry.Name;
            if (name.Length <= prefix.Length + 1 || !name.EndsWith('~') ||
                !name.StartsWith(prefix, StringComparison.Ordinal))
                continue;
            var digits = name.AsSpan(prefix.Length, name.Length - prefix.Length - 1);
            if (digits[0] == '0' || digits.ContainsAnyExceptInRange('0', '9'))
                continue;
            if (version == null || digits.Length > version.Length ||
                digits.Length == version.Length && digits.SequenceCompareTo(version) > 0)
                version = digits.ToString();
        }
        if (version == null && mode == BackupMode.Numbered)
            version = "0";
        return (parent, version, null);
    }

    internal static string Increment(string digits)
    {
        var index = digits.Length - 1;
        while (index >= 0 && digits[index] == '9')
            index--;
        return index < 0 ? "1" + new string('0', digits.Length)
            : digits[..index] + (char)(digits[index] + 1) + new string('0', digits.Length - index - 1);
    }
}
