using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Cli;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

[Arguments("Lists directory entries.")]
public partial record LsArgs
{
    [Argument("Display help.", Long = "help", IsHelp = true, AllowRepeated = true)]
    public bool Help { get; init; }

    [Argument("Long format.", Short = 'l')] public bool LongFormat { get; init; }
    [Argument("List directories themselves, not their contents.", Short = 'd')] public bool DirectoryAsEntry { get; init; }
    [Argument("Include hidden entries.", Short = 'a', Long = "all")] public bool IncludeDot { get; init; }
    [Argument("Include hidden entries, excluding '.' and '..'.", Short = 'A', Long = "almost-all")] public bool AlmostAll { get; init; }
    [Argument("Human-readable sizes.", Short = 'h')] public bool HumanSize { get; init; }
    [Argument("Sort by modification time.", Short = 't')] public bool SortTime { get; init; }
    [Argument("Reverse sort.", Short = 'r')] public bool Reverse { get; init; }
    [Argument("Sort by size.", Short = 'S')] public bool SortSize { get; init; }
    [Argument("One entry per line (ignored).", Short = '1')] public bool OnePerLine { get; init; }
    [Argument("Recursive listing.", Short = 'R')] public bool Recursive { get; init; }
    [Argument("Escape nongraphic characters.", Short = 'b', Long = "escape")] public bool EscapeNames { get; init; }
    [Argument("Color output (ignored).", Long = "color")] public string? Color { get; init; }
    [Argument("Timestamp style.", Long = "time-style")] public string? TimeStyle { get; init; }
    [Argument("Long format with full timestamps (like -l --time-style=full-iso).", Long = "full-time", AllowRepeated = true)]
    public bool FullTime { get; init; }
    [Argument("Paths to list.", Name = "path")] public RawShellPath[] Paths { get; init; } = [];
}

/// <summary> A minimal implementation of the ls tool. </summary>
/// <remarks>
/// Lists directory entries using visitor operations, per requirements.
/// </remarks>
public sealed class Ls : IShellTool
{
    /// <summary> Default absolute path used when none is provided. </summary>
    private static readonly ShellPath DefaultShellPath = ShellPath.Root;
    /// <summary> Error prefix for missing file messages. </summary>
    private static readonly ReadOnlyMemory<byte> ErrorNoSuchFilePrefix = Utf8Text.Encode("ls: ");
    /// <summary> Error suffix for missing file messages. </summary>
    private static readonly ReadOnlyMemory<byte> ErrorNoSuchFileSuffix = Utf8Text.Encode(": No such file or directory\n");

    /// <summary> Gets the input paths to list. </summary>
    private readonly IReadOnlyList<ResolvedPath> _paths;
    /// <summary> Gets the default path used when no arguments were provided. </summary>
    private readonly ResolvedPath _defaultPath;
    /// <summary> Gets the stdout descriptor used for output. </summary>
    private readonly FileDescriptor _stdOut;
    /// <summary> Gets the stderr descriptor used for errors. </summary>
    private readonly FileDescriptor _stdErr;
    /// <summary> Gets the parsed arguments controlling which options are active. </summary>
    private readonly LsArgs _args;
    /// <summary> Gets the selected timestamp formatting style for long output. </summary>
    private readonly LsTimeStyle? _timeStyle;

    private Ls(
        IReadOnlyList<ResolvedPath> paths,
        ResolvedPath defaultPath,
        FileDescriptor stdOut,
        FileDescriptor stdErr,
        LsArgs args,
        LsTimeStyle? timeStyle)
    {
        _paths = paths;
        _defaultPath = defaultPath;
        _stdOut = stdOut;
        _stdErr = stdErr;
        _args = args;
        _timeStyle = timeStyle;
    }

    /// <summary>
    ///     If the provided command invocation is a 'ls' call, parse and return it,
    ///     otherwise return null.
    /// </summary>
    /// <remarks>
    ///     If the invocation is a 'ls' call but the arguments are invalid or the
    ///     parsing fails, returns a tool that emits its errors on stderr and exits 2.
    /// </remarks>
    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (!IsLsName(invocation.CommandName))
            return null;

        var currentDirectory = invocation.CurrentDirectory;
        var defaultPath = PathResolution.ResolveReadArgument(".", currentDirectory);

        if (!invocation.TryGetTextArguments(out var textArguments, out var decodeError))
            return new Error(decodeError, invocation, 2);

        LsArgs args;
        try
        {
            if (textArguments.TakeWhile(argument => argument != "--").Contains("-all"))
                return new Error(Utf8Text.Encode("ls: ambiguous option \u0060-all\u0060; use \u0060-al\u0060 or \u0060--all\u0060\n"), invocation, 2);
            var tokens = TextToolIO.TokenizeArguments<LsArgs>(textArguments);
            if (Parser.IsHelpRequested<LsArgs>(tokens))
                return TextToolHelp.FromArguments<LsArgs>("ls", invocation.StdOut, failureExitCode: 1);
            var expanded = new List<ITokenizedArguments>();
            while (tokens.Shift() is { } token)
            {
                if (token is LongArgWithValue { Name: "full-time" })
                    return new Error(Utf8Text.Encode("ls: option \u0060--full-time\u0060 does not accept a value\n"), invocation, 2);
                expanded.Add(token);
                if (token is LongArg { Name: "full-time" })
                    expanded.Add(new LongArgWithValue("time-style", "full-iso"));
            }
            args = Parser.ParseTokenized<LsArgs>(new TokenizedArguments(expanded));
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"ls: {ex.Message}\n"), invocation, 2);
        }

        if (args.FullTime)
            args = args with { LongFormat = true };

        if (!TryParseTimeStyle(args.TimeStyle, out var timeStyle, out var error))
            return new Error(Utf8Text.Encode(error), invocation, 2);

        var paths = args.Paths
            .Select(p => PathResolution.ResolveReadArgument(p.Raw, currentDirectory))
            .ToList();

        return new Ls(paths, defaultPath, invocation.StdOut, invocation.StdErr, args, timeStyle);

        static bool TryParseTimeStyle(string? raw, out LsTimeStyle? timeStyle, out string error)
        {
            timeStyle = null;
            error = string.Empty;
            if (raw == null)
                return true;

            var style = raw.StartsWith("posix-", StringComparison.Ordinal)
                ? raw["posix-".Length..]
                : raw;

            var format = style switch
            {
                "full-iso" => "%Y-%m-%d %H:%M:%S.%N %z",
                "long-iso" => "%Y-%m-%d %H:%M",
                "iso" => "%Y-%m-%d \n%m-%d %H:%M",
                "locale" => "%b %e  %Y\n%b %e %H:%M",
                _ when style.StartsWith("+", StringComparison.Ordinal) => style[1..],
                _ => null
            };

            if (format == null)
            {
                error = $"ls: invalid time style '{raw}'\n";
                return false;
            }

            var newlineIndex = format.IndexOf('\n', StringComparison.Ordinal);
            var nonRecentFormat = newlineIndex < 0
                ? format
                : format[..newlineIndex];
            var recentFormat = newlineIndex < 0
                ? format
                : format[(newlineIndex + 1)..];

            try
            {
                GnuDateFormatting.Validate(nonRecentFormat);
                GnuDateFormatting.Validate(recentFormat);
            }
            catch (GnuDateFormatException ex)
            {
                error = $"ls: {ex.Message}\n";
                return false;
            }

            timeStyle = new LsTimeStyle(nonRecentFormat, recentFormat);
            return true;
        }
    }

    /// <summary>
    /// Executes the ls tool using the provided host.
    /// </summary>
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var output = new ShellOutputBuffer(host, _stdOut, cancellationToken);
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        var paths = _paths.Count == 0 ? [_defaultPath] : _paths;
        var showHeaders = _args.Recursive && !_args.DirectoryAsEntry;
        var knownPaths = new List<FilePathResolutionResult>();
        if (!_args.DirectoryAsEntry && !_args.Recursive && paths.Count > 1)
        {
            // A directory operand makes every operand receive a header. Look ahead only
            // until that decision is known, retaining metadata rather than directory contents.
            foreach (var path in paths)
            {
                var info = await GetOperandInfoAsync(path).ConfigureAwait(false);
                knownPaths.Add(info);
                if (info.Error is null && info.Info.Kind == FilePathKind.Directory)
                {
                    showHeaders = true;
                    break;
                }
            }
        }

        var hadError = false;
        for (var index = 0; index < paths.Count && output.IsOpen; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = paths[index];
            var result = index < knownPaths.Count
                ? knownPaths[index]
                : await GetOperandInfoAsync(path).ConfigureAwait(false);
            if (result.Error is { } error)
            {
                hadError = true;
                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("ls", path.Display, error), output, cancellationToken)
                    .ConfigureAwait(false);
                continue;
            }
            var info = result.Info;
            if (showHeaders)
            {
                await output.WriteAsync(FormatHeader(path.Display)).ConfigureAwait(false);
                await output.FlushAsync().ConfigureAwait(false);
                if (!output.IsOpen)
                    break;
            }

            if (info.Kind == FilePathKind.Missing)
            {
                hadError = true;
                await diagnostics.WriteAsync(FormatPathError(path.Display), output, cancellationToken).ConfigureAwait(false);
            }
            else if (info.Kind == FilePathKind.Directory && !_args.DirectoryAsEntry)
            {
                await WriteDirectoriesAsync(path).ConfigureAwait(false);
            }
            else
            {
                await output.WriteAsync(FormatEntry(
                    path.Display, info.Kind, _args.LongFormat ? info.Metadata : default)).ConfigureAwait(false);
            }

            if (showHeaders && index < paths.Count - 1)
                await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
            // Observe closure or failure before visiting another operand.
            await output.FlushAsync().ConfigureAwait(false);
        }

        if (output.Result.IsError)
        {
            await diagnostics.ReportOutputFailureAsync("ls", _stdOut, output.Result, cancellationToken).ConfigureAwait(false);
            return 1;
        }
        return hadError ? 1 : 0;

        async Task<FilePathResolutionResult> GetOperandInfoAsync(ResolvedPath path) =>
            (await host.ResolvePathsAsync([path.Lookup],
                _args.LongFormat ? FilePathInfoRequest.MetadataWithExactSize : FilePathInfoRequest.KindOnly,
                FileSnapshotRequest.None, cancellationToken).ConfigureAwait(false))[0];

        async Task WriteDirectoriesAsync(ResolvedPath root)
        {
            var needsMetadata = _args.LongFormat || _args.SortSize || _args.SortTime;
            var needsSize = _args.LongFormat || _args.SortSize;
            // Path headers and stack capacity, including overlap during growth.
            const int PendingDirectoryOverheadBytes = 512;
            const int MaximumCapacityPerEntry = 4;
            using var pendingMemory = new MemoryCapacity(host.MemoryBudget, 0);
            var pending = new Stack<(ResolvedPath Path, long MemoryBytes)>();
            pending.Push((root, 0)); // The caller already owns the operand.
            var firstDirectory = true;
            var listed = new List<DirectoryEntryInfo>();
            while (output.IsOpen && pending.TryPop(out var next))
            {
                await WriteDirectoryAsync(next.Path).ConfigureAwait(false);
                pendingMemory.Resize(pendingMemory.Bytes - next.MemoryBytes);
                if (pending.Count < pending.EnsureCapacity(0) / MaximumCapacityPerEntry)
                    pending.TrimExcess();
                pendingMemory.TrimExcess();
            }

            async Task WriteDirectoryAsync(ResolvedPath directory)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!firstDirectory)
                {
                    await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
                    await output.WriteAsync(FormatHeader(directory.Display)).ConfigureAwait(false);
                    await output.FlushAsync().ConfigureAwait(false);
                    if (!output.IsOpen)
                        return;
                }
                firstDirectory = false;

                var listing = await host.ListDirectoryAsync(directory.Lookup,
                    needsMetadata ? DirectoryMetadataRequest.Available : DirectoryMetadataRequest.None,
                    DirectorySnapshotRequest.None, DirectoryAccessPattern.SingleDirectory, cancellationToken).ConfigureAwait(false);
                if (listing.Error is { } error)
                {
                    await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("ls", directory.Display, error), output, cancellationToken)
                        .ConfigureAwait(false);
                    hadError = true;
                    if (!listing.HasListing || !output.IsOpen)
                        return;
                }
                var metadataEntries = new List<DirectoryEntry>();
                for (var index = 0; output.IsOpen && index < listing.Entries.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var entry = listing.Entries[index];
                    if (entry.IsDot)
                        continue;
                    if (!entry.HasValidName)
                    {
                        hadError = true;
                        await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("ls", directory.Display, DirectoryEntry.InvalidName),
                            output, cancellationToken).ConfigureAwait(false);
                        continue;
                    }
                    if (!_args.IncludeDot && !_args.AlmostAll && entry.Name.Length > 0 && entry.Name[0] == '.')
                        continue;

                    if (needsMetadata)
                    {
                        if (listing.Metadata?[index] is { } metadata && (!needsSize || metadata.Size.HasValue))
                        {
                            listed.Add(new DirectoryEntryInfo(entry, Utf8Text.Encode(entry.Name), metadata));
                            continue;
                        }
                        metadataEntries.Add(entry);
                        if (metadataEntries.Count == 256)
                            await LoadMetadataAsync().ConfigureAwait(false);
                    }
                    else
                        listed.Add(new DirectoryEntryInfo(entry, Utf8Text.Encode(entry.Name), default));
                }
                if (output.IsOpen && metadataEntries.Count > 0)
                    await LoadMetadataAsync().ConfigureAwait(false);

                listed.SortWithCancellation(CompareEntries, cancellationToken);
                if (_args.Reverse)
                    listed.Reverse();

                foreach (var entry in listed)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!output.IsOpen)
                        break;
                    await output.WriteAsync(FormatEntry(entry.DisplayName, entry.Entry.Kind, entry.Metadata))
                        .ConfigureAwait(false);
                }
                // Publish this directory before loading any descendants.
                await output.FlushAsync().ConfigureAwait(false);

                if (_args.Recursive && output.IsOpen)
                {
                    // Reverse the push order to keep depth-first traversal in display order.
                    // Retain only pending directory paths, never completed subtree listings.
                    for (var index = listed.Count - 1; index >= 0; index--)
                    {
                        var entry = listed[index];
                        if (entry.Entry.IsDirectory)
                        {
                            var bytes = PendingDirectoryOverheadBytes + directory.EstimateMemoryBytes(
                                checked(Encoding.UTF8.GetByteCount(entry.Entry.Name) + 1));
                            pendingMemory.Grow(bytes);
                            pending.Push((directory.Child(entry.Entry.Name), bytes));
                        }
                    }
                }
                listed.Clear();

                async Task LoadMetadataAsync()
                {
                    var results = await host.ResolvePathsAsync(
                        metadataEntries.Select(entry => directory.Child(entry.Name, FileLinkFollowing.NoFollow).Lookup).ToArray(),
                        needsSize ? FilePathInfoRequest.MetadataWithExactSize : FilePathInfoRequest.Metadata, FileSnapshotRequest.None,
                        cancellationToken).ConfigureAwait(false);
                    for (var i = 0; i < metadataEntries.Count; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var entry = metadataEntries[i];
                        if (results[i].Error is { } metadataError)
                        {
                            hadError = true;
                            await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("ls", directory.Child(entry.Name).Display, metadataError),
                                output, cancellationToken).ConfigureAwait(false);
                            continue;
                        }
                        var info = results[i].Info;
                        // Keep listed entries visible with zero/default metadata if they disappear.
                        var metadata = info.Kind == FilePathKind.Missing
                            ? new FileMetadata(0, default, FileAccessRights.Read | FileAccessRights.Write | FileAccessRights.Execute, null, null, specialModeBits: null, ownershipMatch: null, identity: null) : info.Metadata;
                        listed.Add(new DirectoryEntryInfo(entry, Utf8Text.Encode(entry.Name), metadata));
                    }
                    metadataEntries.Clear();
                }
            }
        }
    }

    /// <summary>
    /// Compares directory entries using the configured sort mode.
    /// </summary>
    private int CompareEntries(DirectoryEntryInfo left, DirectoryEntryInfo right)
    {
        if (_args.SortTime)
        {
            var compare = right.Metadata.ModifiedAt.CompareTo(left.Metadata.ModifiedAt);
            if (compare != 0) return compare;
        }

        if (_args.SortSize)
        {
            var compare = right.Metadata.GetRequiredSize().CompareTo(left.Metadata.GetRequiredSize());
            if (compare != 0) return compare;
        }

        return ByteMemoryComparer.Compare(left.DisplayName.Span, right.DisplayName.Span);
    }

    /// <summary>
    /// Formats a directory entry for output according to the current options.
    /// </summary>
    private ReadOnlyMemory<byte> FormatEntry(ReadOnlyMemory<byte> displayName, FilePathKind kind, FileMetadata metadata)
    {
        var displayNameLength = GetDisplayLength(displayName.Span);
        if (!_args.LongFormat)
        {
            var output = new byte[displayNameLength + 1];
            WriteDisplay(displayName.Span, output);
            output[^1] = (byte)'\n';
            return output;
        }

        var permission = Utf8Text.Encode(PermissionFormatting.FormatSymbolic(kind, metadata.EffectiveAccess));
        var size = _args.HumanSize
            ? NumberFormatting.FormatHumanSize(metadata.GetRequiredSize())
            : NumberFormatting.FormatNumber(metadata.GetRequiredSize());
        var timestamp = _timeStyle == null
            ? ReadOnlyMemory<byte>.Empty
            : Utf8Text.Encode(_timeStyle.Format(metadata.ModifiedAt));
        var timestampLength = _timeStyle == null ? 0 : timestamp.Length + 1;
        var buffer = new byte[permission.Length + 1 + size.Length + 1 + timestampLength + displayNameLength + 1];
        var offset = 0;
        permission.CopyTo(buffer.AsMemory(offset));
        offset += permission.Length;
        buffer[offset++] = (byte)' ';
        size.CopyTo(buffer.AsMemory(offset));
        offset += size.Length;
        buffer[offset++] = (byte)' ';
        if (_timeStyle != null)
        {
            timestamp.CopyTo(buffer.AsMemory(offset));
            offset += timestamp.Length;
            buffer[offset++] = (byte)' ';
        }

        WriteDisplay(displayName.Span, buffer.AsSpan(offset));
        buffer[^1] = (byte)'\n';
        return buffer;
    }

    /// <summary>
    /// Formats a path error message for missing entries.
    /// </summary>
    private static ReadOnlyMemory<byte> FormatPathError(ReadOnlyMemory<byte> path)
    {
        var buffer = new byte[ErrorNoSuchFilePrefix.Length + path.Length + ErrorNoSuchFileSuffix.Length];
        var offset = 0;
        ErrorNoSuchFilePrefix.CopyTo(buffer.AsMemory(offset));
        offset += ErrorNoSuchFilePrefix.Length;
        path.CopyTo(buffer.AsMemory(offset));
        offset += path.Length;
        ErrorNoSuchFileSuffix.CopyTo(buffer.AsMemory(offset));
        return buffer;
    }

    /// <summary>
    /// Formats a header line for directory listings.
    /// </summary>
    private ReadOnlyMemory<byte> FormatHeader(ReadOnlyMemory<byte> path)
    {
        var displayPathLength = GetDisplayLength(path.Span);
        var buffer = new byte[displayPathLength + 2];
        WriteDisplay(path.Span, buffer);
        buffer[^2] = (byte)':';
        buffer[^1] = (byte)'\n';
        return buffer;
    }

    private int GetDisplayLength(ReadOnlySpan<byte> value)
    {
        return _args.EscapeNames
            ? UnixPathFormatting.GetEscapedListingPathLength(value)
            : value.Length;
    }

    private void WriteDisplay(ReadOnlySpan<byte> value, Span<byte> destination)
    {
        if (_args.EscapeNames)
        {
            UnixPathFormatting.WriteEscapedListingPath(value, destination);
            return;
        }

        value.CopyTo(destination);
    }

    private sealed record LsTimeStyle(string NonRecentFormat, string RecentFormat)
    {
        public string Format(DateTimeOffset value)
        {
            var format = IsRecent(value) ? RecentFormat : NonRecentFormat;
            return GnuDateFormatting.Format(value, format);

            static bool IsRecent(DateTimeOffset value)
            {
                var now = DateTimeOffset.UtcNow;
                return value <= now && value >= now.AddMonths(-6);
            }
        }
    }

    /// <summary>
    /// Returns true when the invocation name refers to ls.
    /// </summary>
    private static bool IsLsName(string name) => name is "ls" || name.EndsWith("/ls");

    /// <summary>Retains one immediate child's name and sort metadata, without copying its full path.</summary>
    private readonly record struct DirectoryEntryInfo(
        DirectoryEntry Entry,
        ReadOnlyMemory<byte> DisplayName,
        FileMetadata Metadata);
}
