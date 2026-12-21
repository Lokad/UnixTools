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

[Arguments("Displays file status.", ShortOptionSyntax = ShortOptionSyntax.AttachedValues, AllowSingleDashLongOptions = false)]
public partial record StatArgs
{
    [Argument("Display help.", Long = "help", IsHelp = true, AllowRepeated = true)]
    public bool Help { get; init; }

    [Argument("Format string.", Short = 'c', Long = "format", ConsumeNextValueVerbatim = true)] public string? Format { get; init; }
    [Argument("File-system mode (unsupported).", Short = 'f', Long = "file-system", AllowRepeated = true)] public bool FileSystem { get; init; }
    [Argument("Terse output.", Short = 't', Long = "terse", AllowRepeated = true)] public bool Terse { get; init; }
    [Argument("Printf format string.", Long = "printf", ConsumeNextValueVerbatim = true)] public string? Printf { get; init; }
    [Argument("Cache hint (always, never or default), accepted and ignored.", Long = "cached", ConsumeNextValueVerbatim = true)] public string? Cached { get; init; }
    [Argument("Follow the final symbolic link.", Short = 'L', Long = "dereference", AllowRepeated = true)]
    public bool Dereference { get; init; }
    [Argument("Files to stat.", Name = "file")] public RawShellPath[] Files { get; init; } = [];
}

/// <summary>
/// Displays a constrained subset of file status information.
/// </summary>
/// <remarks>Unknown access times print as '-' for both %x and %X, including default and terse output.</remarks>
public sealed class Stat : IShellTool
{
    private const string DefaultFormat = "  File: %n\n  Size: %s\n  Type: %F\nAccess: (%A/%a)\n"
        + "Owner: %U:%G\nAccess: %x\nModify: %y\nChange: %z\n";
    private const string TerseFormat = "%n %s %F %a %U %G %X %Y %Z";
    private static readonly ReadOnlyMemory<byte> ErrorNoSuchFilePrefix = Utf8Text.Encode("stat: cannot stat ");
    private static readonly ReadOnlyMemory<byte> ErrorNoSuchFileSuffix = Utf8Text.Encode(": No such file or directory\n");

    private readonly IReadOnlyList<ResolvedPath> _paths;
    private readonly string _format;
    private readonly OutputMode _outputMode;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;

    private Stat(
        IReadOnlyList<ResolvedPath> paths,
        string format,
        OutputMode outputMode,
        FileDescriptor stdOut,
        FileDescriptor stdErr)
    {
        _paths = paths;
        _format = format;
        _outputMode = outputMode;
        _stdOut = stdOut;
        _stdErr = stdErr;
    }

    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (!IsStatName(invocation.CommandName))
        {
            return null;
        }

        StatArgs args;
        var outputMode = OutputMode.Default;
        try
        {
            if (!invocation.TryGetTextArguments(out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            var tokens = TextToolIO.TokenizeArguments<StatArgs>(textArguments);
            if (Parser.IsHelpRequested<StatArgs>(tokens))
                return TextToolHelp.FromArguments<StatArgs>("stat", invocation.StdOut, failureExitCode: 1);
            var arguments = new List<ITokenizedArguments>(textArguments.Count);
            while (tokens.Shift() is { } token)
            {
                switch (token)
                {
                    case ShortArgWithValue { Name: 'c' } or LongArgWithValue { Name: "format" }:
                        outputMode = OutputMode.Format;
                        break;
                    case LongArgWithValue { Name: "printf" }:
                        outputMode = OutputMode.Printf;
                        break;
                    case LongArgWithValue { Name: "cached" } cached when !IsCacheMode(cached.Value):
                        return new Error(Utf8Text.Encode($"stat: invalid argument '{cached.Value}' for '--cached'\n"), invocation, 1);
                }
                arguments.Add(token);
            }
            args = Parser.ParseTokenized<StatArgs>(new TokenizedArguments(arguments));
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"stat: {ex.Message}\n"), invocation, 1);
        }

        if (args.FileSystem)
        {
            return new Error(Utf8Text.Encode("stat: file system status is not supported on this system.\n"), invocation, 1);
        }

        if (outputMode == OutputMode.Default && args.Terse)
            outputMode = OutputMode.Terse;
        var format = outputMode switch
        {
            OutputMode.Printf => args.Printf ?? "",
            OutputMode.Format => args.Format ?? "",
            OutputMode.Terse => TerseFormat,
            _ => DefaultFormat
        };

        var policy = args.Dereference ? FileLinkFollowing.Follow : FileLinkFollowing.NoFollow;
        var paths = args.Files
            .Select(f => PathResolution.ResolveReadArgument(f.Raw, invocation.CurrentDirectory).WithLinkFollowing(policy))
            .ToList();

        if (paths.Count == 0)
        {
            return new Error(Utf8Text.Encode("stat: missing operand\n"), invocation, 1);
        }

        return new Stat(paths, format, outputMode, invocation.StdOut, invocation.StdErr);

        // GNU accepts nonempty, unambiguous prefixes of the three hints.
        static bool IsCacheMode(string mode) => mode.Length != 0 &&
            ("always".StartsWith(mode, StringComparison.Ordinal)
                || "never".StartsWith(mode, StringComparison.Ordinal)
                || "default".StartsWith(mode, StringComparison.Ordinal));
    }

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var output = new ShellOutputBuffer(host, _stdOut, cancellationToken);
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        var hadError = false;
        string? formatError = null;
        var interpretEscapes = _outputMode == OutputMode.Printf;
        var sizeRequest = FileSizeRequest.KnownOnly;
        // Use the output parser to distinguish size directives from escaped literals.
        // Defer format diagnostics until after path lookup so missing operands keep theirs.
        var position = 0;
        while (position < _format.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryReadFormatPart(_format, interpretEscapes, ref position, out var part, out var error))
            {
                formatError = error;
                sizeRequest = FileSizeRequest.KnownOnly;
                break;
            }
            if (part.SizeRequest == FileSizeRequest.Exact)
                sizeRequest = FileSizeRequest.Exact;
        }

        foreach (var path in _paths)
        {
            if (!output.IsOpen)
                break;
            cancellationToken.ThrowIfCancellationRequested();
            FilePathInfo pathInfo;
            try
            {
                pathInfo = await host.GetPathInfoAsync(path.Lookup, sizeRequest == FileSizeRequest.Exact
                    ? FilePathInfoRequest.MetadataWithExactSize : FilePathInfoRequest.Metadata, cancellationToken).ConfigureAwait(false);
            }
            catch (ShellPathInfoException exception)
            {
                hadError = true;
                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("stat", path.Display, exception.Error),
                    output, cancellationToken).ConfigureAwait(false);
                continue;
            }
            if (pathInfo.Kind == FilePathKind.Missing)
            {
                hadError = true;
                await diagnostics.WriteAsync(FormatMissingPath(path.Display), output, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (formatError is { } message)
            {
                hadError = true;
                await diagnostics.WriteAsync(Utf8Text.EncodeLine(message), output, cancellationToken).ConfigureAwait(false);
                continue;
            }

            var entry = new StatEntry(Utf8Text.Decode(path.Display), pathInfo.Kind, pathInfo.Metadata);
            var offset = 0;
            while (output.IsOpen && offset < _format.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // The immutable format has already passed the same parser above.
                TryReadFormatPart(_format, interpretEscapes, ref offset, out var part, out _);
                var text = part.Directive is { } directive ? directive(entry).AsMemory() : part.Literal;
                await output.WriteUtf8Async(text).ConfigureAwait(false);
            }
            if (_outputMode is OutputMode.Terse or OutputMode.Format)
                await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
            // Observe closure or failure before querying the next operand.
            await output.FlushAsync().ConfigureAwait(false);
        }

        if (output.Result.IsError)
        {
            await diagnostics.ReportOutputFailureAsync("stat", _stdOut, output.Result, cancellationToken).ConfigureAwait(false);
            return 1;
        }
        return hadError ? 1 : 0;

        static bool TryReadFormatPart(
            string format,
            bool interpretEscapes,
            ref int position,
            out FormatPart part,
            out string error)
        {
            part = default;
            error = "";
            if (format[position] == '%')
            {
                if (++position == format.Length)
                {
                    error = "dangling '%' in format";
                    return false;
                }

                var specifier = format[position++];
                Func<StatEntry, string>? directive = specifier switch
                {
                    '%' => static _ => "%",
                    'A' => static entry => entry.SymbolicPermission,
                    'a' => static entry => entry.OctalPermission,
                    'F' => static entry => entry.FileType,
                    'G' => static _ => UnixMetadataFormatting.GroupName,
                    'n' => static entry => entry.Path,
                    's' => static entry => entry.Metadata.GetRequiredSize().ToString(System.Globalization.CultureInfo.InvariantCulture),
                    'U' => static _ => UnixMetadataFormatting.OwnerName,
                    'X' => static entry => entry.Metadata.AccessedAt is { } time
                        ? time.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture) : "-",
                    'x' => static entry => entry.Metadata.AccessedAt is { } time
                        ? UnixMetadataFormatting.FormatTimestamp(time, UnixTimestampStyle.Detailed) : "-",
                    'Y' => static entry => entry.Metadata.ModifiedAt.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture),
                    'y' => static entry => UnixMetadataFormatting.FormatTimestamp(entry.Metadata.ModifiedAt, UnixTimestampStyle.Detailed),
                    'Z' => static entry => entry.Metadata.StatusChangedAt is { } time
                        ? time.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture) : "-",
                    'z' => static entry => entry.Metadata.StatusChangedAt is { } time
                        ? UnixMetadataFormatting.FormatTimestamp(time, UnixTimestampStyle.Detailed) : "-",
                    _ => null
                };
                if (directive == null)
                {
                    error = $"'%{specifier}' is not supported on this system.";
                    return false;
                }
                part = new FormatPart(default, directive,
                    specifier == 's' ? FileSizeRequest.Exact : FileSizeRequest.KnownOnly);
                return true;
            }

            if (interpretEscapes && format[position] == '\\')
            {
                if (++position == format.Length)
                {
                    part = new FormatPart("\\".AsMemory(), null, FileSizeRequest.KnownOnly);
                    return true;
                }
                var escaped = format[position] switch
                {
                    '\\' => "\\",
                    '0' => "\0",
                    'n' => "\n",
                    'r' => "\r",
                    't' => "\t",
                    _ => null
                };
                if (escaped != null)
                {
                    position++;
                    part = new FormatPart(escaped.AsMemory(), null, FileSizeRequest.KnownOnly);
                    return true;
                }
                // Unknown escapes drop the backslash. Keep the escaped character with
                // the following literal run so a Unicode surrogate pair stays intact.
            }

            var start = position++;
            var next = interpretEscapes
                ? format.AsSpan(position).IndexOfAny('%', '\\')
                : format.AsSpan(position).IndexOf('%');
            position = next < 0 ? format.Length : position + next;
            part = new FormatPart(format.AsMemory(start, position - start), null, FileSizeRequest.KnownOnly);
            return true;
        }
    }

    private static ReadOnlyMemory<byte> FormatMissingPath(ReadOnlyMemory<byte> path)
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

    private static bool IsStatName(string name) => name is "stat" || name.EndsWith("/stat");

    private enum OutputMode
    {
        Default,
        Format,
        Printf,
        Terse
    }

    private readonly record struct FormatPart(
        ReadOnlyMemory<char> Literal, Func<StatEntry, string>? Directive, FileSizeRequest SizeRequest);

    private readonly record struct StatEntry(string Path, FilePathKind Kind, FileMetadata Metadata)
    {
        public string FileType => Kind == FilePathKind.File && Metadata.Size == 0
            ? "regular empty file" : UnixMetadataFormatting.DescribeKind(Kind);

        public string SymbolicPermission => PermissionFormatting.FormatSymbolic(Kind, Metadata.EffectiveAccess);

        public string OctalPermission => PermissionFormatting.FormatOctal(Metadata.EffectiveAccess);
    }
}
