using System;
using System.Buffers;
using System.Collections.Generic;
using System.Text;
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

[Arguments("Identifies file content in the virtual filesystem.", ShortOptionSyntax = ShortOptionSyntax.AttachedValues, AllowSingleDashLongOptions = false)]
public partial record FileInspectionArgs
{
    [Argument("Inspect a gzip or zlib sample and report its wrapper.", Short = 'z', Long = "uncompress", AllowRepeated = true)]
    public bool Uncompress { get; init; }

    [Argument("Inspect a gzip or zlib sample without reporting its wrapper.", Short = 'Z', Long = "uncompress-noreport", AllowRepeated = true)]
    public bool UncompressNoReport { get; init; }

    [Argument("Print the MIME type and character set.", Short = 'i', Long = "mime", AllowRepeated = true)]
    public bool Mime { get; init; }

    [Argument("Print the MIME type.", Long = "mime-type", AllowRepeated = true)]
    public bool MimeType { get; init; }

    [Argument("Print the character set.", Long = "mime-encoding", AllowRepeated = true)]
    public bool MimeEncoding { get; init; }

    [Argument("Omit file names. Twice selects brief output only for a single operand.", Short = 'b', Long = "brief", AllowRepeated = true)]
    public bool Brief { get; init; }

    [Argument("Terminate names with NUL. Twice also terminates descriptions with NUL.",
        Short = '0', Long = "print0", AllowRepeated = true)]
    public bool PrintZero { get; init; }

    [Argument("Separate the name and description with this string.",
        Short = 'F', Long = "separator", ConsumeNextValueVerbatim = true)]
    public string[] Separators { get; init; } = [];

    [Argument("Do not pad names.", Short = 'N', Long = "no-pad", AllowRepeated = true)]
    public bool NoPad { get; init; }

    [Argument("Read one file name per line. Use - for stdin.",
        Short = 'f', Long = "files-from", ConsumeNextValueVerbatim = true)]
    public string[] Lists { get; init; } = [];

    [Argument("Fail for absent paths or non-directory ancestors.", Short = 'E', AllowRepeated = true)]
    public bool FailOnMissing { get; init; }

    [Argument("Follow symbolic links.", Short = 'L', Long = "dereference", AllowRepeated = true)]
    public bool Dereference { get; init; }

    [Argument("Inspect links themselves (default).", Short = 'h', Long = "no-dereference", AllowRepeated = true)]
    public bool NoDereference { get; init; }

    [Argument("Display help.", Long = "help", IsHelp = true)]
    public bool ShowHelp { get; init; }

    [Argument("Files to inspect. Use - for standard input.", Name = "file")]
    public RawShellPath[] Files { get; init; } = [];
}

/// <summary>Identifies common text, archive, image, document, and table formats.</summary>
public sealed partial class FileInspection : IShellTool
{
    private const int SampleSize = 8192;

    private static readonly byte[] Utf16LittleEndianBom = [0xFF, 0xFE];
    private static readonly byte[] Utf16BigEndianBom = [0xFE, 0xFF];

    private static readonly ReadOnlyMemory<byte> StdinName = "/dev/stdin"u8.ToArray();
    private readonly record struct FileList(TextInputOperand Source, FileLinkFollowing Links, Presentation Format);

    private readonly ShellPath _directory;
    private readonly IReadOnlyList<FileList> _lists;
    private readonly IReadOnlyList<TextInputOperand?> _inputs;
    private readonly FileDescriptor _stdIn;
    [Flags]
    private enum MimeParts { None = 0, Type = 1, Encoding = 2, Both = Type | Encoding }

    private enum Inspection { Raw, WithWrapper, Contents }

    private readonly record struct Presentation(
        bool Brief, bool FailOnMissing, bool NoPad, string Separator, int Nuls, MimeParts Mime, Inspection Inspection)
    {
        public bool Pad => !Brief && !NoPad && Nuls < 2;
        public byte Terminator => Nuls < 2 ? (byte)'\n' : (byte)0;
    }

    private readonly Presentation _presentation;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;

    private readonly UnixToolOptions _options;

    private FileInspection(
        IReadOnlyList<TextInputOperand?> inputs,
        IReadOnlyList<FileList> lists,
        CommandInvocation invocation,
        Presentation presentation,
        UnixToolOptions options)
    {
        _options = options;
        _inputs = inputs;
        _directory = invocation.CurrentDirectory;
        _lists = lists;
        _presentation = presentation;
        _stdIn = invocation.StdIn;
        _stdOut = invocation.StdOut;
        _stdErr = invocation.StdErr;
    }

    public static IShellTool? TryParse(CommandInvocation invocation) =>
        TryParse(invocation, UnixToolOptions.Default);

    internal static IShellTool? TryParse(CommandInvocation invocation, UnixToolOptions options)
    {
        if (invocation.CommandName is not ("file" or "/usr/bin/file"))
        {
            return null;
        }

        var policy = FileLinkFollowing.NoFollow;
        var briefCount = 0;
        var lists = new List<FileList>();
        var format = new Presentation(false, false, false, ":", 0, MimeParts.None, Inspection.Raw);
        FileInspectionArgs args;
        try
        {
            if (!TextToolIO.TryTokenizeOptions<FileInspectionArgs>(invocation, "file", [('F', "separator"), ('f', "files-from")],
                out var arguments, out var error))
                return new Error(error.Message, invocation, error.InvalidOption ? 1 : 2);
            foreach (var token in arguments)
            {
                switch (token)
                {
                    case ShortArgSet flags:
                        foreach (var flag in flags.Options)
                            Apply(flag);
                        break;
                    case LongArg { Name: "mime-type" } when lists.Count == 0:
                        format = format with { Mime = format.Mime | MimeParts.Type };
                        break;
                    case LongArg { Name: "mime-encoding" } when lists.Count == 0:
                        format = format with { Mime = format.Mime | MimeParts.Encoding };
                        break;
                    case LongArg option:
                        Apply(option.Name switch
                        {
                            "uncompress" => 'z', "uncompress-noreport" => 'Z',
                            "mime" => 'i', "brief" => 'b', "print0" => '0', "dereference" => 'L',
                            "no-dereference" => 'h', "no-pad" => 'N', _ => default
                        });
                        break;
                    case ShortArgWithValue { Name: 'F' } separator:
                        format = format with { Separator = separator.Value };
                        break;
                    case LongArgWithValue { Name: "separator" } separator:
                        format = format with { Separator = separator.Value };
                        break;
                    case ShortArgWithValue { Name: 'f' } list:
                        AddList(list.Value);
                        break;
                    case LongArgWithValue { Name: "files-from" } list:
                        AddList(list.Value);
                        break;
                }
            }
            args = Parser.ParseTokenized<FileInspectionArgs>(new TokenizedArguments(arguments));
        }
        catch (Exception ex) when (ex is ParseException or ShellPathException)
        {
            return new Error(Utf8Text.Encode($"file: {ex.Message}\n"), invocation, 1);
        }

        if (args.ShowHelp)
            return TextToolHelp.FromArguments<FileInspectionArgs>("file", invocation.StdOut, failureExitCode: 1);
        if (args.Files.Length == 0 && lists.Count == 0)
            return new Error(Utf8Text.Encode("file: missing operand\n"), invocation, 1);

        var inputs = new List<TextInputOperand?>(args.Files.Length);
        try
        {
            foreach (var file in args.Files)
                inputs.Add(file.Raw == "-" ? TextInputOperand.StandardInput
                    : new TextInputOperand(PathResolution.ResolveReadArgument(file.Raw, invocation.CurrentDirectory)
                        .WithLinkFollowing(policy)));
        }
        catch (ShellPathException ex)
        {
            return new Error(Utf8Text.Encode($"file: {ex.Message}\n"), invocation, 1);
        }

        if (briefCount == 2)
            format = format with { Brief = inputs.Count == 1 };
        return new FileInspection(inputs, lists, invocation, format, options);

        void Apply(char flag)
        {
            switch (flag)
            {
                case 'b':
                    briefCount++;
                    format = format with { Brief = true };
                    break;
                // libmagic fixes the inspection mode when the first list begins.
                case 'z' when lists.Count == 0 && format.Inspection == Inspection.Raw:
                    format = format with { Inspection = Inspection.WithWrapper };
                    break;
                case 'Z' when lists.Count == 0: format = format with { Inspection = Inspection.Contents }; break;
                case 'i' when lists.Count == 0: format = format with { Mime = MimeParts.Both }; break;
                case '0': format = format with { Nuls = Math.Min(2, format.Nuls + 1) }; break;
                case 'N': format = format with { NoPad = true }; break;
                case 'E': format = format with { FailOnMissing = true }; break;
                case 'L': policy = FileLinkFollowing.Follow; break;
                case 'h': policy = FileLinkFollowing.NoFollow; break;
            }
        }

        // file fixes the classifier (MIME and decompression) on the first -f.
        // Label formatting still changes between lists and positional inputs.
        void AddList(string name)
        {
            var operand = name == "-" ? TextInputOperand.StandardInput
                : new TextInputOperand(PathResolution.ResolveReadArgument(name, invocation.CurrentDirectory));
            lists.Add(new FileList(operand, policy, format));
        }
    }

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        var hadError = false;
        var diagnosticOutput = DescriptorWriteResult.Open;
        using var output = new ShellOutputBuffer(host, _stdOut, cancellationToken);
        // An extra byte distinguishes a complete unknown-size file from a truncated sample.
        using var sampleMemory = host.MemoryBudget.Reserve(SampleSize + 1 + 32);
        var sample = new byte[SampleSize + 1];
        byte[]? decoded = null;
        var budgetExhausted = false;
        var format = _presentation;
        var width = 0;
        var listOpenFailed = false;
        foreach (var list in _lists)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var memory = new MemoryCapacity(host.MemoryBudget, 0);
            format = list.Format;
            var inputs = new List<TextInputOperand?>();
            var error = await ReadListAsync(host, list, inputs, memory, cancellationToken).ConfigureAwait(false);
            if (inputs.Count != 0)
                await InspectAsync(inputs).ConfigureAwait(false);
            if (_stdErr == _stdOut && !diagnosticOutput.CanAcceptMore)
                return 1;
            await output.FlushAsync().ConfigureAwait(false);
            if (error is { } failure)
            {
                if (diagnosticOutput.CanAcceptMore && (_stdErr != _stdOut || output.IsOpen))
                    diagnosticOutput = await host.WriteAsync(_stdErr, failure.Message, cancellationToken).ConfigureAwait(false);
                if (failure.Kind != ListFailureKind.Open || !diagnosticOutput.CanAcceptMore || !output.IsOpen)
                    return 1;
                // file processes each -f as encountered. A failed open still
                // permits later lists, but suppresses all positional inputs.
                listOpenFailed = true;
            }
            if (!output.IsOpen || budgetExhausted)
                return GetExitCode();
        }

        if (listOpenFailed)
            return 1;
        format = _presentation;
        if (_inputs.Count != 0)
            await InspectAsync(_inputs).ConfigureAwait(false);
        if (_stdErr != _stdOut || diagnosticOutput.CanAcceptMore)
            await output.FlushAsync().ConfigureAwait(false);
        return GetExitCode();

        int GetExitCode() => listOpenFailed || hadError || output.Result.IsError ? 1 : 0;

        async Task InspectAsync(IReadOnlyList<TextInputOperand?> inputs)
        {
            var paths = new PathLookupBatch<FilePathLookup>();
            width = 0;
            foreach (var input in inputs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (input?.Path is { } path)
                    paths.Add(path.Lookup);
                if (format.Pad)
                    width = Math.Max(width, input.HasValue ? NameWidth(input.Value.Path?.Display ?? StdinName) : 0);
            }
            IReadOnlyList<FilePathResolutionResult> infos = paths.Paths.Count == 0 ? []
                : await host.ResolvePathsAsync(paths.Paths, FilePathInfoRequest.KindOnly, FileSnapshotRequest.Capture,
                    cancellationToken).ConfigureAwait(false);
            foreach (var operand in inputs)
            {
                if (!output.IsOpen || _stdErr == _stdOut && !diagnosticOutput.CanAcceptMore)
                    break;
                cancellationToken.ThrowIfCancellationRequested();
                if (operand is not { } input)
                {
                    await MissingAsync(ReadOnlyMemory<byte>.Empty, OperationErrorKind.NotFound).ConfigureAwait(false);
                    continue;
                }
                var display = StdinName;
                var descriptor = _stdIn;
                long? size = null;
                if (input.Path is { } path)
                {
                    display = path.Display;
                    var info = infos[paths[path.Lookup]];
                    if (info.Error?.Kind is OperationErrorKind.NotFound or OperationErrorKind.NotDirectory ||
                        (info.Error == null && info.Info.Kind == FilePathKind.Missing))
                    {
                        // These lookup failures describe the operand. Preserve other
                        // host errors, including errors opening a selected snapshot.
                        await MissingAsync(display, info.Error?.Kind).ConfigureAwait(false);
                        continue;
                    }
                    if (info.Error is { } error)
                    {
                        await ReportErrorAsync(display, error).ConfigureAwait(false);
                        continue;
                    }
                    if (info.Info.Kind != FilePathKind.File)
                    {
                        await WriteDescriptionAsync(display, Classification.ForEntry(info.Info.Kind).Render(format.Mime)).ConfigureAwait(false);
                        continue;
                    }

                    var opened = await host.OpenFileAsync(path.Lookup, info.File, cancellationToken).ConfigureAwait(false);
                    if (opened.FileDescriptor is not { } owned)
                    {
                        await ReportErrorAsync(display, opened.Error).ConfigureAwait(false);
                        continue;
                    }
                    descriptor = owned;
                    size = opened.ReadSize;
                }

                ByteReadResult sampled;
                var readFailed = false;
                OperationError? closeError = null;
                try
                {
                    sampled = await ReadSampleAsync(descriptor, size).ConfigureAwait(false);
                    readFailed = sampled.IsError;
                }
                catch
                {
                    readFailed = true;
                    throw;
                }
                finally
                {
                    if (!input.IsStandardInput)
                        closeError = await host.CloseOwnedDescriptorAsync(descriptor, operationFailed: readFailed).ConfigureAwait(false);
                }
                if ((sampled.Error ?? closeError) is { } failure)
                {
                    await ReportErrorAsync(display, failure).ConfigureAwait(false);
                    continue;
                }

                var length = sampled.BytesRead;
                var complete = (sampled.ReachedEoF || size <= length) && length <= SampleSize;
                length = Math.Min(length, SampleSize);
                var bytes = sample.AsSpan(0, length);
                var signature = FileContentDetector.Detect(bytes);
                string description;
                if (format.Inspection != Inspection.Raw && CompressionOf(signature, bytes) is { } wrapper)
                {
                    if (decoded == null)
                    {
                        // Reuse a single bounded output sample. Include the inflater's
                        // window, scratch and temporary strings in the reservation.
                        if (!sampleMemory.TryResize(sampleMemory.Bytes + 160 * 1024))
                        {
                            budgetExhausted = true;
                            await ReportErrorAsync(display, new OperationError("shared memory budget exhausted\n"))
                                .ConfigureAwait(false);
                            return;
                        }
                        decoded = new byte[SampleSize + 1];
                    }
                    description = InspectCompressed(sample, length, complete, decoded, wrapper, format, cancellationToken);
                }
                else
                    description = Identify(input.Path?.Absolute.FileName ?? "", input.IsStandardInput,
                        bytes, signature, complete).Render(format.Mime);
                await WriteDescriptionAsync(display, description).ConfigureAwait(false);
            }
        }

        async ValueTask MissingAsync(ReadOnlyMemory<byte> display, OperationErrorKind? kind)
        {
            var reason = kind == OperationErrorKind.NotDirectory
                ? "' (Not a directory)" : "' (No such file or directory)";
            hadError |= format.FailOnMissing;
            await WriteLabelAsync(display).ConfigureAwait(false);
            await output.WriteUtf8Async((format.FailOnMissing ? "ERROR: cannot stat `" : "cannot open `").AsMemory())
                .ConfigureAwait(false);
            await output.WriteAsync(display).ConfigureAwait(false);
            await output.WriteUtf8Async(reason.AsMemory()).ConfigureAwait(false);
            await output.WriteByteAsync(format.Terminator).ConfigureAwait(false);
            await output.FlushIfFullAsync().ConfigureAwait(false);
        }

        async ValueTask<ByteReadResult> ReadSampleAsync(FileDescriptor descriptor, long? size)
        {
            if (size == 0)
                return ByteReadResult.EndOfFile;
            var limit = size == null ? SampleSize + 1 : SampleSize;
            using var read = await host.ReadAsync(descriptor, new DescriptorReadRequest(limit, limit), cancellationToken)
                .ConfigureAwait(false);
            read.Content.CopyTo(sample);
            read.Consume(read.Content.Length);
            return read.Result;
        }

        static int NameWidth(ReadOnlyMemory<byte> display)
        {
            if (display.Equals(StdinName))
                return 1; // The original operand was "-".
            var width = 0;
            var bytes = display.Span;
            while (!bytes.IsEmpty)
            {
                var status = Rune.DecodeFromUtf8(bytes, out var rune, out var consumed);
                width += status == OperationStatus.Done ? TextDisplayWidth.GetWidth(rune) : 1;
                bytes = bytes[Math.Max(1, consumed)..];
            }
            return width;
        }

        async ValueTask WriteLabelAsync(ReadOnlyMemory<byte> display)
        {
            if (format.Brief)
                return;
            await output.WriteAsync(display).ConfigureAwait(false);
            if (format.Nuls > 0)
                await output.WriteByteAsync(0).ConfigureAwait(false);
            if (format.Nuls == 2)
                return;
            await output.WriteUtf8Async(format.Separator.AsMemory()).ConfigureAwait(false);
            var padding = format.Pad ? width - NameWidth(display) : 0;
            await output.WriteRepeatedByteAsync((byte)' ', padding + 1).ConfigureAwait(false);
        }

        async ValueTask WriteDescriptionAsync(ReadOnlyMemory<byte> display, string description)
        {
            await WriteLabelAsync(display).ConfigureAwait(false);
            await output.WriteUtf8Async(description.AsMemory()).ConfigureAwait(false);
            await output.WriteByteAsync(format.Terminator).ConfigureAwait(false);
            await output.FlushIfFullAsync().ConfigureAwait(false);
        }

        async ValueTask ReportErrorAsync(
            ReadOnlyMemory<byte> displayPath,
            OperationError? error)
        {
            hadError = true;
            if (!diagnosticOutput.CanAcceptMore)
                return;
            if (_stdErr == _stdOut)
            {
                // Publish earlier descriptions before their following diagnostic.
                await output.FlushAsync().ConfigureAwait(false);
                if (!output.IsOpen)
                    return;
            }
            diagnosticOutput = await host.WriteAsync(_stdErr,
                ShellToolErrors.FormatPathError("file", displayPath, error), cancellationToken).ConfigureAwait(false);
        }
    }
}
