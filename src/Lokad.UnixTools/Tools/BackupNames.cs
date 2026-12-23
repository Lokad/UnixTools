using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Tools;

internal readonly record struct BackupSuffix
{
    private readonly string? _value;
    private BackupSuffix(string value) => _value = value;
    internal string Value => _value ?? "~";

    internal static BackupSuffix FromOption(string? value) =>
        string.IsNullOrEmpty(value) || value.Contains('/') ? default : new(value);
}

internal enum BackupMode { Simple, Existing, Numbered }

internal readonly record struct BackupOptions(BackupMode Mode, BackupSuffix Suffix);

// One serialized invocation. Directory keys retain the host traversal. A listing
// is reusable only after every entry and the final listing status are valid.
internal sealed class BackupNames(BackupOptions options, IMemoryBudget budget) : IDisposable
{
    private readonly MemoryCapacity _memory = new(budget, 0);
    private Dictionary<string, DirectoryIndex>? _directories;
    private sealed class DirectoryIndex
    {
        internal readonly Dictionary<string, Series> Versions = new(StringComparer.Ordinal);
        internal long Charge;
    }

    internal sealed class Series(string largest)
    {
        public string Largest { get; set; } = largest;
        public string Next => Increment(Largest);
    }

    internal bool FirstFree { get; private init; }
    internal BackupMode Mode => options.Mode;
    internal string Suffix => options.Suffix.Value;

    // Info-ZIP names are independent of GNU version control.
    internal static BackupNames ForZip(bool overwrite, IMemoryBudget budget) =>
        new(new BackupOptions(BackupMode.Simple, default), budget) { FirstFree = !overwrite };

    public void Dispose() => _memory.Dispose();

    // A rollback can either restore the old file or leave the recovery copy.
    // Re-read on the next request instead of guessing which versions remain.
    internal void Invalidate()
    {
        if (_directories == null)
            return;
        _directories = null;
        _memory.Resize(0);
    }

    internal async ValueTask<(ResolvedPath Parent, Series? Series, OperationError? Error)> FindSeriesAsync(
        IShellHost host, ResolvedPath destination, bool refresh, CancellationToken token)
    {
        if (Mode == BackupMode.Simple)
            return (default, null, null);

        var path = destination.Lookup.Path.TrimEnd('/');
        var slash = path.LastIndexOf('/');
        var key = slash == 0 ? "/" : path[..slash];
        _directories ??= new(StringComparer.Ordinal);
        if (refresh && _directories.Remove(key, out var stale))
            _memory.Resize(_memory.Bytes - stale.Charge);

        if (!_directories.TryGetValue(key, out var index))
        {
            var parent = PathResolution.ResolveReadArgument(key, ShellPath.Root);
            var listing = await host.ListDirectoryAsync(parent.Lookup, DirectoryMetadataRequest.None,
                DirectorySnapshotRequest.None, DirectoryAccessPattern.SingleDirectory, token).ConfigureAwait(false);
            if (listing.Error is { } error)
                return (parent, null, error);
            var before = _memory.Bytes;
            try
            {
                _memory.Grow(512L + 2L * key.Length);
                index = new DirectoryIndex();
                foreach (var entry in listing.Entries)
                {
                    token.ThrowIfCancellationRequested();
                    if (entry.IsDot)
                        continue;
                    if (!entry.HasValidName)
                        return (parent, null, DirectoryEntry.InvalidName);
                    var name = entry.Name;
                    if (!name.EndsWith('~'))
                        continue;
                    var marker = name.LastIndexOf(".~", StringComparison.Ordinal);
                    if (marker <= 0 || marker + 3 >= name.Length)
                        continue;
                    var digits = name.AsSpan(marker + 2, name.Length - marker - 3);
                    if (digits[0] == '0' || digits.ContainsAnyExceptInRange('0', '9'))
                        continue;
                    var basename = name[..marker];
                    if (!index.Versions.TryGetValue(basename, out var series))
                    {
                        _memory.Grow(256L + 2L * name.Length);
                        index.Versions.Add(basename, new Series(digits.ToString()));
                    }
                    else if (digits.Length > series.Largest.Length ||
                             digits.Length == series.Largest.Length && digits.SequenceCompareTo(series.Largest) > 0)
                    {
                        _memory.Grow(2L * (digits.Length - series.Largest.Length));
                        series.Largest = digits.ToString();
                    }
                }
                index.Charge = _memory.Bytes - before;
                _directories.Add(key, index);
            }
            finally
            {
                if (!_directories.ContainsKey(key))
                    _memory.Resize(before);
            }
        }

        var file = destination.Absolute.FileName;
        if (!index.Versions.TryGetValue(file, out var result) && Mode == BackupMode.Numbered)
        {
            var charge = 256L + 2L * file.Length;
            _memory.Grow(charge);
            index.Charge += charge;
            index.Versions.Add(file, result = new Series("0"));
        }
        return (default, result, null);
    }

    // Do not impose an integer width on an existing series of decimal suffixes.
    private static string Increment(string digits)
    {
        var index = digits.Length - 1;
        while (index >= 0 && digits[index] == '9')
            index--;
        return index < 0 ? "1" + new string('0', digits.Length)
            : digits[..index] + (char)(digits[index] + 1) + new string('0', digits.Length - index - 1);
    }
}
