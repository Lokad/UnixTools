using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Files;
using Lokad.Cli;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

[Arguments("Concatenates files to stdout.")]
public partial record CatArgs
{
    [Argument("Number all lines.", Short = 'n')] public bool NumberLines { get; private init; }
    [Argument("Number non-blank lines.", Short = 'b')] public bool NumberNonBlank { get; private init; }
    [Argument("Show non-printing characters.", Short = 'v')] public bool V { get; init; }
    [Argument("Show line endings as $.", Short = 'E')] public bool E { get; init; }
    [Argument("Show tabs as ^I.", Short = 'T')] public bool T { get; init; }
    [Argument("Squeeze blank lines.", Short = 's')] public bool SqueezeBlank { get; private init; }
    [Argument("Equiv -vE.", Short = 'e')] public bool LowerE { get; private init; }
    [Argument("Equiv -vT.", Short = 't')] public bool LowerT { get; private init; }
    [Argument("Equiv -vET.", Short = 'A')] public bool A { get; private init; }
    [Argument("Input files.", Name = "file")] public RawShellPath[] Files { get; private init; } = [];
}

/// <summary>Concatenates inputs with optional numbering and visible-character formatting.</summary>
public sealed class Cat : IShellTool
{
    private const int ReadBufferSize = 64 * 1024;

    /// <summary> Files and borrowed stdin occurrences, in operand order. </summary>
    private readonly IReadOnlyList<TextInputOperand> _inputs;
    /// <summary> Gets the stdin descriptor used for input. </summary>
    private readonly FileDescriptor _stdIn;
    /// <summary> Gets the stdout descriptor used for output. </summary>
    private readonly FileDescriptor _stdOut;
    /// <summary> Gets the stderr descriptor used for errors. </summary>
    private readonly FileDescriptor _stdErr;
    /// <summary> Gets the parsed arguments controlling which options are active. </summary>
    private readonly CatArgs _args;

    private Cat(
        IReadOnlyList<TextInputOperand> paths,
        FileDescriptor stdIn,
        FileDescriptor stdOut,
        FileDescriptor stdErr,
        CatArgs args)
    {
        _inputs = paths;
        _stdIn = stdIn;
        _stdOut = stdOut;
        _stdErr = stdErr;
        _args = args;
    }

    /// <summary>
    ///     If the provided command invocation is a 'cat' call, parse and return it,
    ///     otherwise return null.
    /// </summary>
    /// <remarks>
    ///     If the invocation is a 'cat' call but the arguments are invalid or the
    ///     parsing fails, returns a tool that emits its errors on stderr and exits 2.
    /// </remarks>
    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (!IsCatName(invocation.CommandName))
        {
            return null;
        }

        CatArgs args;
        try
        {
            if (!invocation.TryGetTextArguments(out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            args = Parser.Parse<CatArgs>(textArguments);
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"cat: {ex.Message}\n"), invocation, 2);
        }

        var showNonPrinting = args.V || args.LowerE || args.LowerT || args.A;
        var showEnds        = args.E || args.LowerE || args.A;
        var showTabs        = args.T || args.LowerT || args.A;
        args = args with { V = showNonPrinting, E = showEnds, T = showTabs };

        IReadOnlyList<TextInputOperand> paths = args.Files.Length == 0
            ? [TextInputOperand.StandardInput]
            : TextToolIO.ResolveOperands(args.Files, invocation.CurrentDirectory);

        return new Cat(paths, invocation.StdIn, invocation.StdOut, invocation.StdErr, args);
    }

    /// <summary>
    /// Executes the cat tool using the provided host.
    /// </summary>
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        var state = new CatState();
        byte[] buffer = [];
        using var formatted = new ByteMemoryBuilder(0, host.MemoryBudget);
        using var readMemory = new MemoryCapacity(host.MemoryBudget, 0);
        var result = await SequentialTextInputs.ProcessAsync(host, _inputs, _stdIn, _stdOut, _stdErr, "cat",
            ProcessAsync, cancellationToken).ConfigureAwait(false);
        return result.ExitCode;

        async Task<TextInputProcessingResult> ProcessAsync(SequentialTextInput input)
        {
            if (_args is { NumberLines: false, NumberNonBlank: false, SqueezeBlank: false, V: false, T: false, E: false })
            {
                // Plain cat needs no record framing; reuse bounded storage across all operands.
                if (buffer.Length == 0)
                {
                    readMemory.Resize(ReadBufferSize);
                    buffer = new byte[ReadBufferSize];
                }
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var read = await host.ReadBytesAsync(input.Descriptor, buffer, cancellationToken).ConfigureAwait(false);
                    var appended = read.BytesRead == 0 ? DescriptorWriteResult.Open
                        : await host.WriteAsync(_stdOut, buffer.AsMemory(0, read.BytesRead), cancellationToken).ConfigureAwait(false);
                    if (read.IsError || read.ReachedEoF || !appended.CanAcceptMore)
                        return new TextInputProcessingResult(read, appended);
                }
            }

            using var inputMemory = new MemoryCapacity(host.MemoryBudget, 0);
            using var reader = new DelimitedRecordReader(host, input.Descriptor, (byte)'\n',
                DelimitedRecordStorage.Reusable, inputMemory.Grow,
                keepBorrow: input.Descriptor != _stdOut && input.Descriptor != _stdErr, cancellationToken);
            var output = DescriptorWriteResult.Open;
            while (await reader.ReadNextAsync().ConfigureAwait(false) is { } line)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var isBlank = line.Content.IsEmpty;
                if (_args.SqueezeBlank && isBlank && state.PreviousBlank)
                    continue;
                state.PreviousBlank = isBlank;
                output = await host.WriteAsync(_stdOut, FormatLine(line, isBlank), cancellationToken).ConfigureAwait(false);
                inputMemory.Resize(DelimitedRecordReader.RawReadBufferMemoryBytes);
                if (!output.CanAcceptMore)
                    break;
            }
            return new TextInputProcessingResult(reader.ReadFailure, output);
        }

        ReadOnlyMemory<byte> FormatLine(DelimitedRecord input, bool isBlank)
        {
            var needsNumber = _args.NumberLines || (_args.NumberNonBlank && !isBlank);
            var needsVisible = _args.V || _args.T || _args.E;
            if (!needsNumber && !needsVisible && !input.HasTerminator)
                return input.Content;

            var number = needsNumber ? NumberFormatting.FormatNumber(++state.LineNumber) : ReadOnlyMemory<byte>.Empty;
            var prefixLength = needsNumber ? number.Length + 1 : 0; // Number followed by a tab.
            var suffixLength = _args.E ? 1 : 0; // End-of-line marker; LF is admitted separately.
            var buffer = formatted;
            buffer.Truncate(0);
            if (needsNumber)
                buffer.Append(number).Append((byte)'\t');
            if (!needsVisible)
            {
                buffer.Append(input.Content);
                if (input.HasTerminator)
                    buffer.Append((byte)'\n');
                return buffer.ToMemory();
            }

            foreach (var value in input.Content.Span)
            {
                if (value == (byte)'\t')
                {
                    if (_args.T)
                        buffer.Append("^I"u8);
                    else
                        buffer.Append(value);
                }
                else if (_args.V && (value is < 32 or 127))
                {
                    buffer.Append((byte)'^');
                    buffer.Append(value == 127 ? (byte)'?' : (byte)(value + 64));
                }
                else
                    buffer.Append(value);
            }

            if (_args.E)
                buffer.Append((byte)'$');
            if (input.HasTerminator)
                buffer.Append((byte)'\n');
            return buffer.ToMemory();
        }
    }

    /// <summary>
    /// Returns true when the invocation name refers to cat.
    /// </summary>
    private static bool IsCatName(string name) => name is "cat" || name.EndsWith("/cat");

    /// <summary> Tracks numbering and blank-line state across processed inputs. </summary>
    private sealed class CatState
    {
        public int LineNumber { get; set; }

        public bool PreviousBlank { get; set; }
    }
}
