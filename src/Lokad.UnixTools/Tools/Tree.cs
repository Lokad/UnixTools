using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Cli;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

[Arguments("Displays directory tree.", ShortOptionSyntax = ShortOptionSyntax.AttachedValues, AllowSingleDashLongOptions = false)]
public partial record TreeArgs
{
    [Argument("Display help.", Long = "help", IsHelp = true, AllowRepeated = true)]
    public bool Help { get; init; }

    [Argument("Max depth.", Short = 'L', ConsumeNextValueVerbatim = true)] public int? MaxDepth { get; init; }
    [Argument("Include hidden (dot) entries.", Short = 'a', AllowRepeated = true)] public bool IncludeDot { get; init; }
    [Argument("Directories only.", Short = 'd', AllowRepeated = true)] public bool DirsOnly { get; init; }
    [Argument("Full path.", Short = 'f', AllowRepeated = true)] public bool FullPath { get; init; }
    [Argument("Ignore patterns (pipe-separated).", Short = 'I', ConsumeNextValueVerbatim = true)] public string[] IgnorePatterns { get; init; } = [];
    [Argument("Include matching files (pipe-separated).", Short = 'P', ConsumeNextValueVerbatim = true)]
    public string[] Patterns { get; init; } = [];
    [Argument("Include descendants of matching directories.", Long = "matchdirs", AllowRepeated = true)]
    public bool MatchDirectories { get; init; }
    [Argument("Reverse the sort order.", Short = 'r', AllowRepeated = true)]
    public bool Reverse { get; init; }
    [Argument("Use version order.", Short = 'v', AllowRepeated = true)]
    public bool Version { get; init; }
    [Argument("Sort by name, version, size or none.", Long = "sort", ConsumeNextValueVerbatim = true)]
    public string? Sort { get; init; }
    [Argument("Print control characters literally.", Short = 'N', AllowRepeated = true)] public bool Literal { get; init; }
    [Argument("Omit indentation and branches.", Short = 'i', AllowRepeated = true)] public bool NoIndent { get; init; }
    [Argument("Omit the final count.", Long = "noreport", AllowRepeated = true)] public bool NoReport { get; init; }
    [Argument("Show sizes in bytes.", Short = 's', AllowRepeated = true)] public bool ShowSize { get; init; }
    [Argument("Human-readable sizes.", Short = 'h', AllowRepeated = true)] public bool HumanSize { get; init; }
    [Argument("Color (ignored).", Short = 'C', AllowRepeated = true)] public bool Color { get; init; }
    [Argument("Directories first.", Long = "dirsfirst", AllowRepeated = true)] public bool DirsFirst { get; init; }
    [Argument("Paths to list.", Name = "path")] public RawShellPath[] Paths { get; init; } = [];
}

/// <summary>Lists a directory hierarchy, counting the visible entries across all operands.</summary>
public sealed class Tree : IShellTool
{
    private enum Order { Name, Version, Size, None }
    private readonly Order _order;
    private readonly TreeArgs _args;
    private readonly ResolvedPath[] _paths;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;
    private readonly Pattern[] _exclude;
    private readonly Pattern[] _include;
    private readonly bool _matchPaths;

    private Tree(TreeArgs args, Order order, CommandInvocation invocation)
    {
        _args = args;
        _order = order;
        _stdOut = invocation.StdOut;
        _stdErr = invocation.StdErr;
        _paths = args.Paths.Length == 0 ? [Resolve(".")] : args.Paths.Select(p => Resolve(p.Raw)).ToArray();
        _exclude = Compile(args.IgnorePatterns);
        _include = Compile(args.Patterns);
        _matchPaths = _exclude.Any(p => p.FullPath) || _include.Any(p => p.FullPath);

        ResolvedPath Resolve(string raw)
        {
            var path = PathResolution.ResolveReadArgument(raw, invocation.CurrentDirectory);
            if (!args.FullPath || !raw.EndsWith('/'))
                return path;
            var display = raw.TrimEnd('/');
            return path.WithDisplay(Utf8Text.Encode(display.Length == 0 ? "/" : display));
        }

        static Pattern[] Compile(string[] values) =>
            values.SelectMany(p => p.Length == 0 ? [""] : p.Split('|').Select(v => v.Length == 0 ? "*" : v))
                .Select(Pattern.Parse).ToArray();
    }

    /// <summary>Parses tree arguments, returning null for another command.</summary>
    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        ArgumentNullException.ThrowIfNull(invocation);
        if (invocation.CommandName != "tree" && !invocation.CommandName.EndsWith("/tree", StringComparison.Ordinal))
            return null;

        try
        {
            if (!invocation.TryGetTextArguments(out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 1);
            var tokens = TextToolIO.TokenizeArguments<TreeArgs>(textArguments);
            if (Parser.IsHelpRequested<TreeArgs>(tokens))
                return TextToolHelp.FromArguments<TreeArgs>("tree", invocation.StdOut, failureExitCode: 1);

            var order = Order.Name;
            var arguments = new List<ITokenizedArguments>(textArguments.Count);
            while (tokens.Shift() is { } token)
            {
                if (token is ShortArgWithValue { Name: 'L' } level &&
                    (!int.TryParse(level.Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture,
                        out var depth) || depth <= 0))
                    return new Error(Utf8Text.Encode("tree: Invalid level, must be greater than 0.\n"), invocation, 1);
                if (token is ShortArgSet flags && flags.Options.Contains('v'))
                    order = Order.Version;
                if (token is LongArgWithValue { Name: "sort" } sort)
                {
                    switch (sort.Value)
                    {
                        case "name": order = Order.Name; break;
                        case "size": order = Order.Size; break;
                        case "version": order = Order.Version; break;
                        case "none": order = Order.None; break;
                        default: return new Error(Utf8Text.Encode($"tree: invalid sort type '{sort.Value}'\n"), invocation, 1);
                    }
                }
                arguments.Add(token);
            }
            return new Tree(Parser.ParseTokenized<TreeArgs>(new TokenizedArguments(arguments)), order, invocation);
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"tree: {ex.Message}\n"), invocation, 1);
        }
    }

    /// <inheritdoc />
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        using var output = new ShellOutputBuffer(host, _stdOut, cancellationToken);
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        var sizesRequested = _args.HumanSize || _args.ShowSize;
        var needChildSizes = sizesRequested || _order == Order.Size;
        var ancestors = new List<bool>();
        long files = 0, directories = 0;
        var status = 0;
        foreach (var path in _paths)
        {
            if (!output.IsOpen)
                break;
            var result = (await host.ResolvePathsAsync([path.Lookup],
                sizesRequested ? FilePathInfoRequest.MetadataWithExactSize : FilePathInfoRequest.KindOnly,
                FileSnapshotRequest.None, cancellationToken).ConfigureAwait(false))[0];
            if (result.Error is { } error)
            {
                await DiagnoseAsync(path, error).ConfigureAwait(false);
                continue;
            }

            var kind = result.Info.Kind;
            var missing = kind == FilePathKind.Missing;
            if (missing)
                status = 2;
            else if (kind != FilePathKind.Directory)
                files++;
            await WriteEntryAsync(path.Display, sizesRequested && !missing ? result.Info.Metadata.GetRequiredSize() : null,
                kind != FilePathKind.Directory).ConfigureAwait(false);
            if (kind == FilePathKind.Directory && output.IsOpen)
                await VisitAsync(path, MatchesDirectory(path)).ConfigureAwait(false);
        }

        if (output.IsOpen && !_args.NoReport)
        {
            await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
            await output.WriteIntegerAsync(directories).ConfigureAwait(false);
            await output.WriteUtf8Async(directories == 1 ? " directory".AsMemory() : " directories".AsMemory()).ConfigureAwait(false);
            if (!_args.DirsOnly)
            {
                await output.WriteUtf8Async(", ".AsMemory()).ConfigureAwait(false);
                await output.WriteIntegerAsync(files).ConfigureAwait(false);
                await output.WriteUtf8Async(files == 1 ? " file".AsMemory() : " files".AsMemory()).ConfigureAwait(false);
            }
            await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
            await output.FlushAsync().ConfigureAwait(false);
        }
        return Math.Max(status, output.Result.IsError ? 1 : 0);

        async Task DiagnoseAsync(ResolvedPath path, OperationError error)
        {
            status = Math.Max(status, 1);
            await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("tree", path.Display, error), output,
                cancellationToken).ConfigureAwait(false);
        }

        bool MatchesDirectory(ResolvedPath path) =>
            _args.MatchDirectories && _include.Length > 0 && Matches(_include, true,
                Utf8Text.Encode(path.Absolute.FileName).Span, path.Display.Span, cancellationToken);

        async Task VisitAsync(ResolvedPath path, bool includeAll)
        {
            if (ancestors.Count >= _args.MaxDepth)
                return;
            var listing = await host.ListDirectoryAsync(path.Lookup,
                needChildSizes ? DirectoryMetadataRequest.Available : DirectoryMetadataRequest.None,
                DirectorySnapshotRequest.None, DirectoryAccessPattern.SingleDirectory, cancellationToken)
                .ConfigureAwait(false);
            if (listing.Error is { } error)
            {
                await DiagnoseAsync(path, error).ConfigureAwait(false);
                if (!listing.HasListing || !output.IsOpen)
                    return;
            }

            var entries = listing.Entries;
            using var storage = new MemoryCapacity(host.MemoryBudget, 0);
            var listed = new List<TreeEntry>();
            for (var index = 0; index < entries.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var entry = entries[index];
                if (entry.IsDot)
                    continue;
                if (!entry.HasValidName)
                {
                    await DiagnoseAsync(path, DirectoryEntry.InvalidName).ConfigureAwait(false);
                    if (!output.IsOpen)
                        return;
                    continue;
                }
                if (!_args.IncludeDot && entry.Name[0] == '.' || _args.DirsOnly && !entry.IsDirectory)
                    continue;

                var name = Utf8Text.Encode(entry.Name);
                var full = _matchPaths ? Utf8Text.AppendPath(path.Display.Span, entry.Name) : default;
                if (Matches(_exclude, entry.IsDirectory, name.Span, full.Span, cancellationToken) ||
                    !entry.IsDirectory && !includeAll && _include.Length > 0 &&
                    !Matches(_include, false, name.Span, full.Span, cancellationToken))
                    continue;

                storage.Grow(192L + name.Length);
                listed.Add(new TreeEntry(name, entry.Kind, index, listing.Metadata?[index]?.Size));
            }

            // Size order requires all visible sibling sizes before the first child is emitted.
            // Other orders keep the bounded, traversal-order fallback for -s and -h.
            if (_order != Order.Size)
                listed.SortWithCancellation(Compare, cancellationToken);
            var order = needChildSizes ? listed.Select(entry => entry.ListingIndex).ToArray() : [];
            IReadOnlyDictionary<int, FilePathResolutionResult>? sizes = null;
            if (_order == Order.Size)
            {
                for (var index = 0; index < listed.Count && output.IsOpen; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var entry = listed[index];
                    if (entry.Size == null)
                        listed[index] = entry with { Size = await ReadSizeAsync(entry, index).ConfigureAwait(false) };
                }
                listed.RemoveAll(static entry => entry.Size == null);
                listed.SortWithCancellation(Compare, cancellationToken);
            }

            // Like tree, only count a starting directory if it has visible children.
            if (ancestors.Count == 0 && listed.Count > 0)
                directories++;
            for (var index = 0; index < listed.Count && output.IsOpen; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var entry = listed[index];
                var name = entries[entry.ListingIndex].Name;
                long? size = null;
                if (sizesRequested)
                {
                    size = entry.Size ?? await ReadSizeAsync(entry, index).ConfigureAwait(false);
                    if (size == null)
                        continue;
                }

                var child = entry.IsDirectory || _args.FullPath
                    ? path.Child(name, FileLinkFollowing.NoFollow) : default;
                ancestors.Add(index + 1 < listed.Count);
                await WriteEntryAsync(_args.FullPath ? child.Display : entry.Name, size, false).ConfigureAwait(false);
                if (entry.IsDirectory)
                {
                    directories++;
                    if (output.IsOpen)
                        await VisitAsync(child, includeAll || MatchesDirectory(child)).ConfigureAwait(false);
                }
                else
                    files++;
                ancestors.RemoveAt(ancestors.Count - 1);
            }

            async ValueTask<long?> ReadSizeAsync(TreeEntry entry, int index)
            {
                if (sizes == null || !sizes.TryGetValue(entry.ListingIndex, out var result))
                {
                    sizes = await DirectorySizeBatch.ResolveAsync(host, path, listing, order, index,
                        followLinks: false, cancellationToken).ConfigureAwait(false);
                    result = sizes[entry.ListingIndex];
                }
                if (result.Error is { } failure)
                {
                    var child = path.Child(entries[entry.ListingIndex].Name, FileLinkFollowing.NoFollow);
                    await DiagnoseAsync(child, failure).ConfigureAwait(false);
                    return null;
                }
                return result.Info.Kind == FilePathKind.Missing ? 0 : result.Info.Metadata.GetRequiredSize();
            }
        }

        async ValueTask WriteEntryAsync(ReadOnlyMemory<byte> name, long? size, bool failed)
        {
            if (!_args.NoIndent && ancestors.Count > 0)
            {
                for (var index = 0; index < ancestors.Count - 1 && output.IsOpen; index++)
                    await output.WriteUtf8Async(ancestors[index] ? "│\u00a0\u00a0 ".AsMemory() : "    ".AsMemory()).ConfigureAwait(false);
                await output.WriteUtf8Async(ancestors[^1] ? "├── ".AsMemory() : "└── ".AsMemory()).ConfigureAwait(false);
            }
            if (size is { } bytes)
                await output.WriteUtf8Async(FormatSize(bytes, _args.HumanSize).AsMemory()).ConfigureAwait(false);
            await WriteNameAsync(name).ConfigureAwait(false);
            if (failed)
                await output.WriteUtf8Async("  [error opening dir]".AsMemory()).ConfigureAwait(false);
            await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
            await output.FlushAsync().ConfigureAwait(false);
        }

        async ValueTask WriteNameAsync(ReadOnlyMemory<byte> name)
        {
            // ShellPath rejects C0 and DEL. C1 control characters are valid and
            // tree prints their code point as a three-digit octal escape.
            var start = 0;
            while (!_args.Literal && output.IsOpen)
            {
                var offset = name.Span[start..].IndexOf((byte)0xc2);
                if (offset < 0 || start + offset + 1 >= name.Length)
                    break;
                var index = start + offset;
                var value = name.Span[index + 1];
                if (value is < 0x80 or >= 0xa0)
                {
                    start = index + 2;
                    continue;
                }
                await output.WriteAsync(name[..index]).ConfigureAwait(false);
                await output.WriteByteAsync((byte)'\\').ConfigureAwait(false);
                await output.WriteByteAsync((byte)'2').ConfigureAwait(false);
                await output.WriteByteAsync((byte)('0' + ((value >> 3) & 7))).ConfigureAwait(false);
                await output.WriteByteAsync((byte)('0' + (value & 7))).ConfigureAwait(false);
                name = name[(index + 2)..];
                start = 0;
            }
            await output.WriteAsync(name).ConfigureAwait(false);
        }
    }

    private static string FormatSize(long bytes, bool human)
    {
        if (!human)
            return FormattableString.Invariant($"[{bytes,11}]  ");
        double value = bytes;
        var unit = 0;
        while (value >= 1024)
        {
            value /= 1024;
            unit++;
        }
        if (unit == 0)
            return FormattableString.Invariant($"[{bytes,4}]  ");
        var digits = value < 9.95 ? "F1" : "F0";
        var number = value.ToString(digits, CultureInfo.InvariantCulture);
        return $"[{number,3}{" KMGTPE"[unit]}]  ";
    }

    private readonly record struct TreeEntry(ReadOnlyMemory<byte> Name, FilePathKind Kind, int ListingIndex, long? Size)
    {
        public bool IsDirectory => Kind == FilePathKind.Directory;
    }

    private int Compare(TreeEntry left, TreeEntry right)
    {
        if (_args.DirsFirst && left.IsDirectory != right.IsDirectory)
            return left.IsDirectory ? -1 : 1;
        if (_args.Reverse)
            (left, right) = (right, left);
        var order = _order switch
        {
            Order.Version => CompareVersions(left.Name.Span, right.Name.Span),
            Order.Size => Nullable.Compare(right.Size, left.Size),
            Order.None => left.ListingIndex.CompareTo(right.ListingIndex),
            _ => 0
        };
        return order != 0 ? order : ByteMemoryComparer.Compare(left.Name.Span, right.Name.Span);
    }

    // tree uses strverscmp ordering. Leading zeroes introduce fractional runs, so
    // a002 precedes a02 and a2, whereas unpadded runs compare by digit count.
    private static int CompareVersions(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
    {
        var prefix = left.CommonPrefixLength(right);
        var start = prefix;
        while (start > 0 && char.IsAsciiDigit((char)left[start - 1]))
            start--;
        var a = DigitCount(left[prefix..]);
        var b = DigitCount(right[prefix..]);
        if (start < prefix && left[start] == '0')
        {
            if ((a == 0) != (b == 0) && !left[start..prefix].ContainsAnyExcept((byte)'0'))
                return a == 0 ? 1 : -1;
        }
        else if (start < prefix || a > 0 && b > 0 && left[start] != '0' && right[start] != '0')
        {
            if (a != b)
                return a.CompareTo(b);
        }
        return left[prefix..].SequenceCompareTo(right[prefix..]);

        static int DigitCount(ReadOnlySpan<byte> bytes)
        {
            var end = bytes.IndexOfAnyExceptInRange((byte)'0', (byte)'9');
            return end < 0 ? bytes.Length : end;
        }
    }

    private readonly record struct Pattern(ByteGlobPattern Glob, bool DirectoriesOnly, bool FullPath)
    {
        public static Pattern Parse(string value)
        {
            var directoriesOnly = value.EndsWith('/');
            if (directoriesOnly)
                value = value[..^1];
            // A path pattern may begin at any component, but only ** can cross a slash.
            var full = value.Contains('/');
            if (full && !value.StartsWith('/'))
                value = "**/" + value;
            if (value.EndsWith("/**", StringComparison.Ordinal))
                value += "/*";
            return new Pattern(ByteGlobMatcher.CompileTree(Utf8Text.Encode(value)), directoriesOnly, full);
        }
    }

    private static bool Matches(Pattern[] patterns, bool directory, ReadOnlySpan<byte> name,
        ReadOnlySpan<byte> path, CancellationToken cancellationToken)
    {
        foreach (var pattern in patterns)
            if ((directory || !pattern.DirectoriesOnly) && ByteGlobMatcher.IsMatch(pattern.Glob,
                    pattern.FullPath ? path : name, ByteGlobCaseSensitivity.Sensitive,
                    ByteGlobSeparatorMode.RequireGlobStar, cancellationToken))
                return true;
        return false;
    }
}
