using System;
using System.Collections.Generic;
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
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

[Arguments("Displays directory tree.", AllowSingleDashLongOptions = false)]
public partial record TreeArgs
{
    [Argument("Display help.", Long = "help", IsHelp = true, AllowRepeated = true)]
    public bool Help { get; init; }

    [Argument("Max depth.", Short = 'L')] public int? MaxDepth { get; init; }
    [Argument("Include hidden (dot) entries.", Short = 'a', AllowRepeated = true)] public bool IncludeDot { get; init; }
    [Argument("Directories only.", Short = 'd', AllowRepeated = true)] public bool DirsOnly { get; init; }
    [Argument("Full path.", Short = 'f', AllowRepeated = true)] public bool FullPath { get; init; }
    [Argument("Ignore patterns (pipe-separated).", Short = 'I')] public string[] IgnorePatterns { get; init; } = [];
    [Argument("Human-readable sizes.", Short = 'h', AllowRepeated = true)] public bool HumanSize { get; init; }
    [Argument("Color (ignored).", Short = 'C', AllowRepeated = true)] public bool Color { get; init; }
    [Argument("Directories first.", Long = "dirsfirst", AllowRepeated = true)] public bool DirsFirst { get; init; }
    [Argument("Paths to list.", Name = "path")] public RawShellPath[] Paths { get; init; } = [];
}

/// <summary> A minimal implementation of the tree tool. </summary>
/// <remarks>
/// Traverses directories using list operations, per requirements.
/// </remarks>
public sealed class Tree : IShellTool
{
    /// <summary> Default path used when none is provided. </summary>
    private static readonly ShellPath DefaultShellPath = ShellPath.Root;
    /// <summary> Error prefix for missing file messages. </summary>
    private static readonly ReadOnlyMemory<byte> ErrorNoSuchFilePrefix = Utf8Text.Encode("tree: ");
    /// <summary> Error suffix for missing file messages. </summary>
    private static readonly ReadOnlyMemory<byte> ErrorNoSuchFileSuffix = Utf8Text.Encode(": No such file or directory\n");

    /// <summary> Gets the input paths to traverse. </summary>
    private readonly IReadOnlyList<ResolvedPath> _paths;
    private readonly ResolvedPath _defaultPath;
    /// <summary> Gets the ignore patterns applied during traversal. </summary>
    private readonly IReadOnlyList<ReadOnlyMemory<byte>> _ignorePatterns;
    /// <summary> Gets the stdout descriptor used for output. </summary>
    private readonly FileDescriptor _stdOut;
    /// <summary> Gets the stderr descriptor used for errors. </summary>
    private readonly FileDescriptor _stdErr;
    /// <summary> Gets the maximum traversal depth. </summary>
    private readonly int _maxDepth;
    /// <summary> Gets the parsed arguments. </summary>
    private readonly TreeArgs _args;

    private Tree(
        IReadOnlyList<ResolvedPath> paths,
        ResolvedPath defaultPath,
        IReadOnlyList<ReadOnlyMemory<byte>> ignorePatterns,
        FileDescriptor stdOut,
        FileDescriptor stdErr,
        int maxDepth,
        TreeArgs args)
    {
        _paths = paths;
        _defaultPath = defaultPath;
        _ignorePatterns = ignorePatterns;
        _stdOut = stdOut;
        _stdErr = stdErr;
        _maxDepth = maxDepth;
        _args = args;
    }

    /// <summary>
    ///     If the provided command invocation is a 'tree' call, parse and return it,
    ///     otherwise return null.
    /// </summary>
    /// <remarks>
    ///     If the invocation is a 'tree' call but the arguments are invalid or the
    ///     parsing fails, returns a tool that emits its errors on stderr and exits 2.
    /// </remarks>
    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (invocation == null)
        {
            throw new ArgumentNullException(nameof(invocation));
        }

        if (!IsTreeName(invocation.CommandName))
        {
            return null;
        }

        TreeArgs args;
        try
        {
            if (!invocation.TryGetTextArguments(out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            var tokens = TextToolIO.TokenizeArguments<TreeArgs>(textArguments);
            if (Parser.IsHelpRequested<TreeArgs>(tokens))
                return TextToolHelp.FromArguments<TreeArgs>("tree", invocation.StdOut, failureExitCode: 1);
            args = Parser.ParseTokenized<TreeArgs>(tokens);
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"tree: {ex.Message}\n"), invocation, 2);
        }

        var currentDirectory = invocation.CurrentDirectory;
        var defaultPath = PathResolution.ResolveReadArgument(".", currentDirectory);
        var paths = args.Paths
            .Select(p => PathResolution.ResolveReadArgument(p.Raw, currentDirectory))
            .ToList();

        var maxDepth = args.MaxDepth ?? -1;
        var ignorePatterns = args.IgnorePatterns
            .SelectMany(p => p.Split('|', StringSplitOptions.RemoveEmptyEntries))
            .Select(Utf8Text.Encode)
            .ToList<ReadOnlyMemory<byte>>();

        return new Tree(paths, defaultPath, ignorePatterns, invocation.StdOut, invocation.StdErr, maxDepth, args);
    }

    /// <summary>
    /// Executes the tree tool using the provided host.
    /// </summary>
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        using var outputBuffer = new ShellOutputBuffer(host, _stdOut, cancellationToken);
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);

        var hadError = false;
        var paths = _paths.Count == 0 ? [_defaultPath] : _paths;

        for (var index = 0; index < paths.Count && outputBuffer.IsOpen; index++)
        {
            var path = paths[index];
            if (!await TraversePathAsync(host, outputBuffer, diagnostics, path, 0, cancellationToken)
                    .ConfigureAwait(false))
            {
                hadError = true;
            }

            if (index < paths.Count - 1)
            {
                await outputBuffer.WriteByteAsync((byte)'\n').ConfigureAwait(false);
                await outputBuffer.FlushAsync().ConfigureAwait(false);
            }
        }

        return hadError || outputBuffer.Result.IsError ? 1 : 0;
    }

    private async Task<bool> TraversePathAsync(
        IShellHost host,
        ShellOutputBuffer outputBuffer,
        ShellDiagnosticWriter diagnostics,
        ResolvedPath path,
        int depth,
        CancellationToken cancellationToken)
    {
        if (!outputBuffer.IsOpen || _maxDepth >= 0 && depth > _maxDepth)
        {
            return true;
        }

        var result = (await host.ResolvePathsAsync([path.Lookup],
            _args.HumanSize ? FilePathInfoRequest.MetadataWithExactSize : FilePathInfoRequest.KindOnly,
            FileSnapshotRequest.None, cancellationToken).ConfigureAwait(false))[0];
        if (result.Error is { } error)
        {
            await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("tree", path.Display, error), outputBuffer, cancellationToken)
                .ConfigureAwait(false);
            return false;
        }
        var kind = result.Info.Kind;
        if (kind == FilePathKind.Missing)
        {
            await diagnostics.WriteAsync(FormatPathError(Utf8Text.Decode(path.Display)), outputBuffer, cancellationToken)
                .ConfigureAwait(false);
            return false;
        }

        var displayName = _args.FullPath ? path.Display : GetFileName(path.Display);
        if (displayName.IsEmpty)
        {
            displayName = path.Display;
        }
        var output = FormatEntry(displayName, _args.HumanSize ? result.Info.Metadata.GetRequiredSize() : null);
        await outputBuffer.WriteAsync(output).ConfigureAwait(false);
        await outputBuffer.FlushAsync().ConfigureAwait(false);

        if (kind != FilePathKind.Directory)
        {
            return true;
        }

        return await TraverseDirectoryAsync(host, outputBuffer, diagnostics, path, depth, cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> TraverseDirectoryAsync(
        IShellHost host,
        ShellOutputBuffer outputBuffer,
        ShellDiagnosticWriter diagnostics,
        ResolvedPath path,
        int depth,
        CancellationToken cancellationToken)
    {
        if (!outputBuffer.IsOpen || _maxDepth >= 0 && depth >= _maxDepth)
        {
            return true;
        }

        var listing = await host.ListDirectoryAsync(path.Lookup,
            _args.HumanSize ? DirectoryMetadataRequest.Available : DirectoryMetadataRequest.None,
            DirectorySnapshotRequest.None, DirectoryAccessPattern.SingleDirectory, cancellationToken)
            .ConfigureAwait(false);
        if (listing.Error is { } error)
        {
            await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("tree", path.Display, error), outputBuffer, cancellationToken).ConfigureAwait(false);
            if (!listing.HasListing || !outputBuffer.IsOpen)
                return false;
        }
        var success = listing.IsComplete;
        var entries = listing.Entries;
        var listed = new List<TreeEntry>();

        for (var index = 0; index < entries.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = entries[index];
            if (entry.IsDot)
                continue;
            if (!entry.HasValidName)
            {
                success = false;
                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("tree", path.Display, DirectoryEntry.InvalidName),
                    outputBuffer, cancellationToken).ConfigureAwait(false);
                continue;
            }
            if (!_args.IncludeDot && entry.Name.Length > 0 && entry.Name[0] == '.')
            {
                continue;
            }

            var entryName = Utf8Text.Encode(entry.Name);
            if (IsIgnored(entryName))
            {
                continue;
            }

            if (_args.DirsOnly && !entry.IsDirectory)
            {
                continue;
            }

            listed.Add(new TreeEntry(entryName, entry.IsDirectory, index));
        }

        listed.SortWithCancellation(_args.DirsFirst ? CompareDirectoriesFirst : CompareEntries, cancellationToken);
        var order = _args.HumanSize ? listed.Select(entry => entry.ListingIndex).ToArray() : [];
        IReadOnlyDictionary<int, FilePathResolutionResult> sizes = new Dictionary<int, FilePathResolutionResult>();

        for (var index = 0; index < listed.Count && outputBuffer.IsOpen; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = listed[index];
            var childPath = path.Child(entries[entry.ListingIndex].Name, FileLinkFollowing.NoFollow);
            var displayName = _args.FullPath ? childPath.Display : entry.Name;
            var indent = BuildIndent(depth + 1);
            long? size = null;
            if (_args.HumanSize)
            {
                size = listing.Metadata?[entry.ListingIndex]?.Size;
                if (size == null)
                {
                    if (!sizes.TryGetValue(entry.ListingIndex, out var result))
                    {
                        sizes = await DirectorySizeBatch.ResolveAsync(host, path, listing, order, index, followLinks: false, cancellationToken)
                            .ConfigureAwait(false);
                        result = sizes[entry.ListingIndex];
                    }
                    if (result.Error is { } metadataError)
                    {
                        success = false;
                        await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("tree", childPath.Display, metadataError),
                            outputBuffer, cancellationToken).ConfigureAwait(false);
                        continue;
                    }
                    // A listed entry that disappears still prints with a zero size.
                    size = result.Info.Kind == FilePathKind.Missing ? 0 : result.Info.Metadata.GetRequiredSize();
                }
            }
            var line = FormatEntry(displayName, size);

            var buffer = new byte[indent.Length + line.Length];
            indent.CopyTo(buffer.AsMemory());
            line.CopyTo(buffer.AsMemory(indent.Length));
            await outputBuffer.WriteAsync(buffer).ConfigureAwait(false);
            await outputBuffer.FlushAsync().ConfigureAwait(false);

            if (entry.IsDirectory)
            {
                success &= await TraverseDirectoryAsync(host, outputBuffer, diagnostics, childPath, depth + 1, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        return success;
    }

    private static ReadOnlyMemory<byte> FormatEntry(ReadOnlyMemory<byte> name, long? size)
    {
        if (size is not { } bytes)
        {
            return ByteLines.EnsureNewline(name);
        }

        var formattedSize = NumberFormatting.FormatHumanSize(bytes);
        var buffer = new byte[formattedSize.Length + 1 + name.Length + 1];
        formattedSize.CopyTo(buffer.AsMemory());
        buffer[formattedSize.Length] = (byte)' ';
        name.CopyTo(buffer.AsMemory(formattedSize.Length + 1));
        buffer[^1] = (byte)'\n';
        return buffer;
    }

    /// <summary>
    /// Compares entries using the configured sort rules.
    /// </summary>
    private int CompareEntries(TreeEntry left, TreeEntry right)
    {
        return ByteMemoryComparer.Compare(left.Name.Span, right.Name.Span);
    }

    /// <summary>
    /// Orders directories before files, falling back to name comparisons.
    /// </summary>
    private int CompareDirectoriesFirst(TreeEntry left, TreeEntry right)
    {
        if (left.IsDirectory != right.IsDirectory)
        {
            return left.IsDirectory ? -1 : 1;
        }

        return ByteMemoryComparer.Compare(left.Name.Span, right.Name.Span);
    }

    /// <summary>
    /// Returns true when a name matches any ignore pattern.
    /// </summary>
    private bool IsIgnored(ReadOnlyMemory<byte> name)
    {
        if (_ignorePatterns.Count == 0)
        {
            return false;
        }

        for (var index = 0; index < _ignorePatterns.Count; index++)
        {
            if (IsMatch(_ignorePatterns[index].Span, name.Span))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Builds indentation spacing for a tree depth level.
    /// </summary>
    private static ReadOnlyMemory<byte> BuildIndent(int depth)
    {
        if (depth <= 0)
        {
            return ReadOnlyMemory<byte>.Empty;
        }

        var buffer = new byte[depth * 2];
        for (var index = 0; index < depth; index++)
        {
            buffer[index * 2] = (byte)' ';
            buffer[(index * 2) + 1] = (byte)' ';
        }

        return buffer;
    }

    /// <summary>
    /// Extracts the final segment from a UTF-8 path.
    /// </summary>
    private static ReadOnlyMemory<byte> GetFileName(ReadOnlyMemory<byte> path)
    {
        var span = path.Span;
        for (var index = span.Length - 1; index >= 0; index--)
        {
            if (span[index] == (byte)'/')
            {
                return path[(index + 1)..];
            }
        }

        return path;
    }

    /// <summary>
    /// Formats a path error message for missing input files.
    /// </summary>
    private static ReadOnlyMemory<byte> FormatPathError(string path)
    {
        var pathBytes = string.IsNullOrEmpty(path) ? ReadOnlyMemory<byte>.Empty : Utf8Text.Encode(path);
        var buffer = new byte[ErrorNoSuchFilePrefix.Length + pathBytes.Length + ErrorNoSuchFileSuffix.Length];
        var offset = 0;
        ErrorNoSuchFilePrefix.CopyTo(buffer.AsMemory(offset));
        offset += ErrorNoSuchFilePrefix.Length;
        pathBytes.CopyTo(buffer.AsMemory(offset));
        offset += pathBytes.Length;
        ErrorNoSuchFileSuffix.CopyTo(buffer.AsMemory(offset));
        return buffer;
    }

    /// <summary>
    /// Returns true when the invocation name refers to tree.
    /// </summary>
    private static bool IsTreeName(string name) => name is "tree" || name.EndsWith("/tree");

    /// <summary> Captures a tree entry and its display metadata. </summary>
    private readonly struct TreeEntry
    {
        public TreeEntry(ReadOnlyMemory<byte> name, bool isDirectory, int listingIndex)
        {
            Name = name;
            IsDirectory = isDirectory;
            ListingIndex = listingIndex;
        }

        public ReadOnlyMemory<byte> Name { get; }

        public bool IsDirectory { get; }

        public int ListingIndex { get; }
    }

    /// <summary> Enumerates the path kinds discovered during traversal. </summary>

    /// <summary>
    /// Matches a glob-style pattern against text.
    /// </summary>
    private static bool IsMatch(ReadOnlySpan<byte> pattern, ReadOnlySpan<byte> text)
    {
        var p = 0;
        var t = 0;
        var star = -1;
        var match = 0;

        while (t < text.Length)
        {
            if (p < pattern.Length && (pattern[p] == (byte)'?' || pattern[p] == text[t]))
            {
                p++;
                t++;
                continue;
            }

            if (p < pattern.Length && pattern[p] == (byte)'*')
            {
                star = p++;
                match = t;
                continue;
            }

            if (p < pattern.Length && pattern[p] == (byte)'[')
            {
                if (TryMatchBracket(pattern, ref p, text[t]))
                {
                    t++;
                    continue;
                }
            }

            if (star >= 0)
            {
                p = star + 1;
                t = ++match;
                continue;
            }

            return false;
        }

        while (p < pattern.Length && pattern[p] == (byte)'*')
        {
            p++;
        }

        return p == pattern.Length;
    }

    /// <summary>
    /// Parses and matches a bracket expression, advancing the pattern position on success.
    /// </summary>
    private static bool TryMatchBracket(ReadOnlySpan<byte> pattern, ref int position, byte value)
    {
        var start = position;
        position++;
        if (position >= pattern.Length)
        {
            position = start;
            return false;
        }

        var negate = false;
        if (pattern[position] == (byte)'!' || pattern[position] == (byte)'^')
        {
            negate = true;
            position++;
        }

        var matched = false;
        for (; position < pattern.Length && pattern[position] != (byte)']'; position++)
        {
            var current = pattern[position];
            if (position + 2 < pattern.Length && pattern[position + 1] == (byte)'-' && pattern[position + 2] != (byte)']')
            {
                var startRange = current;
                var endRange = pattern[position + 2];
                if (value >= startRange && value <= endRange)
                {
                    matched = true;
                }

                position += 2;
                continue;
            }

            if (current == value)
            {
                matched = true;
            }
        }

        if (position >= pattern.Length || pattern[position] != (byte)']')
        {
            position = start;
            return false;
        }

        position++;
        return negate ? !matched : matched;
    }
}
