using System;
using System.Buffers.Text;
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

[Arguments("Concatenates files to stdout.", AllowSingleDashLongOptions = false)]
public partial record CatArgs
{
    [Argument("Number all lines.", Short = 'n', Long = "number", AllowRepeated = true)] public bool NumberLines { get; private init; }
    [Argument("Number non-blank lines.", Short = 'b', Long = "number-nonblank", AllowRepeated = true)] public bool NumberNonBlank { get; private init; }
    [Argument("Show non-printing characters.", Short = 'v', Long = "show-nonprinting", AllowRepeated = true)] public bool V { get; init; }
    [Argument("Show line endings as $.", Short = 'E', Long = "show-ends", AllowRepeated = true)] public bool E { get; init; }
    [Argument("Show tabs as ^I.", Short = 'T', Long = "show-tabs", AllowRepeated = true)] public bool T { get; init; }
    [Argument("Squeeze blank lines.", Short = 's', Long = "squeeze-blank", AllowRepeated = true)] public bool SqueezeBlank { get; private init; }
    [Argument("Equiv -vE.", Short = 'e', AllowRepeated = true)] public bool LowerE { get; private init; }
    [Argument("Equiv -vT.", Short = 't', AllowRepeated = true)] public bool LowerT { get; private init; }
    [Argument("Equiv -vET.", Short = 'A', Long = "show-all", AllowRepeated = true)] public bool A { get; private init; }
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
            if (!TextToolIO.TryTokenizeFlags<CatArgs>(invocation, "cat", out var tokens, out var error))
                return new Error(error, invocation, 1);
            args = Parser.ParseTokenized<CatArgs>(new TokenizedArguments(tokens));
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
        var plain = _args is { NumberLines: false, NumberNonBlank: false, SqueezeBlank: false, V: false, T: false, E: false };
        byte[] buffer = [], formatted = [];
        using var memory = new MemoryCapacity(host.MemoryBudget, 0);
        // Operand boundaries do not end a line. Only -E without -v needs one
        // byte of lookahead to distinguish CRLF from an ordinary CR.
        var atStart = true;
        var previousBlank = false;
        var pendingCr = false;
        long lineNumber = 0;
        var result = await SequentialTextInputs.ProcessAsync(host, _inputs, _stdIn, _stdOut, _stdErr, "cat",
            ProcessAsync, cancellationToken).ConfigureAwait(false);
        if (result.OutputOpen && pendingCr &&
            (await host.WriteAsync(_stdOut, "\r"u8.ToArray(), cancellationToken).ConfigureAwait(false)).IsError)
            return 1;
        return result.ExitCode;

        async Task<TextInputProcessingResult> ProcessAsync(SequentialTextInput input)
        {
            if (buffer.Length == 0)
            {
                memory.Resize(plain ? ReadBufferSize : 2 * ReadBufferSize);
                buffer = new byte[ReadBufferSize];
                if (!plain)
                    formatted = new byte[ReadBufferSize];
            }
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var read = await host.ReadBytesAsync(input.Descriptor, buffer, cancellationToken).ConfigureAwait(false);
                var output = DescriptorWriteResult.Open;
                if (plain && read.BytesRead > 0)
                    output = await host.WriteAsync(_stdOut, buffer.AsMemory(0, read.BytesRead), cancellationToken).ConfigureAwait(false);
                else if (!plain)
                {
                    var offset = 0;
                    while (offset < read.BytesRead && output.CanAcceptMore)
                    {
                        var length = Format(buffer.AsSpan(0, read.BytesRead), ref offset, formatted);
                        if (length > 0)
                            output = await host.WriteAsync(_stdOut, formatted.AsMemory(0, length), cancellationToken).ConfigureAwait(false);
                    }
                    if (read.IsError && output.CanAcceptMore && pendingCr)
                    {
                        pendingCr = false;
                        output = await host.WriteAsync(_stdOut, "\r"u8.ToArray(), cancellationToken).ConfigureAwait(false);
                    }
                }
                if (read.IsError || read.ReachedEoF || !output.CanAcceptMore)
                    return new TextInputProcessingResult(read, output);
            }
        }

        int Format(ReadOnlySpan<byte> content, ref int offset, Span<byte> destination)
        {
            var count = 0;
            // Enough room for a pending CR, 20 digits, tab, and an M-^X escape.
            while (offset < content.Length && destination.Length - count >= 27)
            {
                if ((offset & 4095) == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                var value = content[offset++];
                var newline = value == '\n';
                if (pendingCr)
                {
                    pendingCr = false;
                    if (newline)
                    {
                        destination[count++] = (byte)'^';
                        destination[count++] = (byte)'M';
                    }
                    else
                        destination[count++] = (byte)'\r';
                }

                if (atStart)
                {
                    if (newline && previousBlank && _args.SqueezeBlank)
                        continue;
                    previousBlank = newline;
                    if (_args.NumberNonBlank ? !newline : _args.NumberLines)
                        count += WriteNumber(++lineNumber, destination[count..]);
                }
                atStart = newline;
                if (newline)
                {
                    if (_args.E)
                        destination[count++] = (byte)'$';
                    destination[count++] = value;
                    continue;
                }
                if (value == '\r' && _args.E && !_args.V)
                {
                    pendingCr = true;
                    continue;
                }
                if (value == '\t' && !_args.T)
                {
                    destination[count++] = value;
                    continue;
                }

                if (_args.V && value >= 128)
                {
                    destination[count++] = (byte)'M';
                    destination[count++] = (byte)'-';
                    value -= 128;
                }
                if ((_args.V && (value is < 32 or 127)) || (_args.T && value == '\t'))
                {
                    destination[count++] = (byte)'^';
                    value = value == 127 ? (byte)'?' : (byte)(value + 64);
                }
                destination[count++] = value;
            }
            return count;
        }
    }

    internal static int WriteNumber(long number, Span<byte> destination)
    {
        if (!Utf8Formatter.TryFormat(number, destination, out var length))
            throw new ArgumentException("Expected space for a line number.", nameof(destination));
        if (length < 6)
        {
            destination[..length].CopyTo(destination[(6 - length)..]);
            destination[..(6 - length)].Fill((byte)' ');
            length = 6;
        }
        destination[length] = (byte)'\t';
        return length + 1;
    }

    /// <summary>
    /// Returns true when the invocation name refers to cat.
    /// </summary>
    private static bool IsCatName(string name) => name is "cat" || name.EndsWith("/cat");
}
