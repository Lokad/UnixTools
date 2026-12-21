using System;
using System.Collections.Generic;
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

namespace Lokad.UnixTools.Tools;

[Arguments("Filters or counts adjacent duplicate lines.", AllowSingleDashLongOptions = false)]
public partial record UniqArgs
{
    [Argument("Prefix each line with its count.", Short = 'c', Long = "count", AllowRepeated = true)]
    public bool Count { get; init; }
    [Argument("Print only duplicate lines.", Short = 'd', Long = "repeated", AllowRepeated = true)]
    public bool OnlyDuplicates { get; init; }
    [Argument("Print only unique lines.", Short = 'u', Long = "unique", AllowRepeated = true)]
    public bool OnlyUnique { get; init; }
    [Argument("Ignore ASCII case.", Short = 'i', Long = "ignore-case", AllowRepeated = true)]
    public bool IgnoreCase { get; init; }
    [Argument("Input files, or - for stdin.", Name = "file")]
    public IReadOnlyList<RawShellPath> Files { get; init; } = [];
}

/// <summary>Filters or counts adjacent duplicate lines.</summary>
public sealed class Uniq : IShellTool
{

    private readonly IReadOnlyList<TextInputOperand> _inputs;
    private readonly FileDescriptor _stdIn;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;
    private readonly bool _count;
    private readonly bool _onlyDuplicates;
    private readonly bool _onlyUnique;
    private readonly bool _ignoreCase;

    private Uniq(
        IReadOnlyList<TextInputOperand> paths,
        FileDescriptor stdIn,
        FileDescriptor stdOut,
        FileDescriptor stdErr,
        bool count,
        bool onlyDuplicates,
        bool onlyUnique,
        bool ignoreCase)
    {
        _inputs = paths;
        _stdIn = stdIn;
        _stdOut = stdOut;
        _stdErr = stdErr;
        _count = count;
        _onlyDuplicates = onlyDuplicates;
        _onlyUnique = onlyUnique;
        _ignoreCase = ignoreCase;
    }

    /// <summary>
    ///     If the provided command invocation is a 'uniq' call, parse and return it,
    ///     otherwise return null.
    /// </summary>
    /// <remarks>
    ///     If the invocation is a 'uniq' call but the arguments are invalid or the
    ///     parsing fails, returns a tool that emits its errors on stderr and exits 2.
    /// </remarks>
    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (!IsUniqName(invocation.CommandName))
        {
            return null;
        }

        try
        {
            if (!TextToolIO.TryTokenizeFlags<UniqArgs>(invocation, "uniq", out var arguments, out var error))
                return new Error(error, invocation, 2);
            var args = Parser.ParseTokenized<UniqArgs>(new TokenizedArguments(arguments));
            return new Uniq(TextToolIO.ResolveOperands(args.Files, invocation.CurrentDirectory),
                invocation.StdIn, invocation.StdOut, invocation.StdErr,
                args.Count, args.OnlyDuplicates, args.OnlyUnique, args.IgnoreCase);
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"uniq: {ex.Message}\n"), invocation, 2);
        }
    }

    /// <summary>
    /// Executes the uniq tool using the provided host.
    /// </summary>
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        var result = await SequentialTextInputs.ProcessAsync(host, _inputs, _stdIn, _stdOut, _stdErr, "uniq",
            ProcessAsync, cancellationToken).ConfigureAwait(false);
        return result.ExitCode;

        async Task<TextInputProcessingResult> ProcessAsync(SequentialTextInput input)
        {
            using var previous = new ByteMemoryBuilder(0, host.MemoryBudget);
            using var outputBuffer = new ByteMemoryBuilder(0, host.MemoryBudget);
            var count = 0;
            using var inputMemory = new MemoryCapacity(host.MemoryBudget, 0);
            using var reader = new DelimitedRecordReader(host, input.Descriptor, (byte)'\n',
                DelimitedRecordStorage.Reusable, inputMemory.Grow,
                keepBorrow: input.Descriptor != _stdOut && input.Descriptor != _stdErr, cancellationToken);
            while (await reader.ReadNextAsync().ConfigureAwait(false) is { } line)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (count == 0 || !Matches(previous.ToMemory(), line.Content))
                {
                    if (count != 0)
                    {
                        var output = await EmitGroupAsync(host, previous.ToMemory(), count, outputBuffer, cancellationToken).ConfigureAwait(false);
                        if (!output.CanAcceptMore)
                            return new TextInputProcessingResult(reader.ReadFailure, output);
                    }
                    // The record reader reuses its storage on the next read.
                    previous.Truncate(0);
                    previous.Append(line.Content);
                    count = 1;
                }
                else
                {
                    count++;
                }
                inputMemory.Resize(DelimitedRecordReader.RawReadBufferMemoryBytes);
            }
            // Completed groups remain useful even when the next input read failed.
            var finalOutput = count == 0 ? DescriptorWriteResult.Open
                : await EmitGroupAsync(host, previous.ToMemory(), count, outputBuffer, cancellationToken).ConfigureAwait(false);
            return new TextInputProcessingResult(reader.ReadFailure, finalOutput);
        }
    }

    private async Task<DescriptorWriteResult> EmitGroupAsync(
        IShellHost host,
        ReadOnlyMemory<byte> line,
        int count,
        ByteMemoryBuilder output,
        CancellationToken cancellationToken)
    {
        if (_onlyDuplicates && count < 2)
        {
            return DescriptorWriteResult.Open;
        }

        if (_onlyUnique && count != 1)
        {
            return DescriptorWriteResult.Open;
        }

        var countBytes = _count ? NumberFormatting.FormatNumber(count) : ReadOnlyMemory<byte>.Empty;
        output.Truncate(0);
        if (_count)
        {
            output.Append(countBytes).Append((byte)' ');
        }
        output.Append(line).Append((byte)'\n');
        return await host.WriteAsync(_stdOut, output.ToMemory(), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Determines whether two lines should be considered equal for uniq output.
    /// </summary>
    private bool Matches(ReadOnlyMemory<byte> left, ReadOnlyMemory<byte> right)
    {
        var leftSpan = left.Span;
        var rightSpan = right.Span;
        if (!_ignoreCase)
        {
            return leftSpan.SequenceEqual(rightSpan);
        }

        if (leftSpan.Length != rightSpan.Length)
        {
            return false;
        }

        for (var index = 0; index < leftSpan.Length; index++)
        {
            if (AsciiByte.ToLowerAscii(leftSpan[index]) != AsciiByte.ToLowerAscii(rightSpan[index]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Returns true when the invocation name refers to uniq.
    /// </summary>
    private static bool IsUniqName(string name) => name is "uniq" || name.EndsWith("/uniq");

}
