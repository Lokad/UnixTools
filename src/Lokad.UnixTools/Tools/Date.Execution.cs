using System;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

public sealed partial class Date
{
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var exitCode = 0;
        var outputOpen = true;
        var diagnostics = new ShellDiagnosticWriter(host, _invocation.StdErr);
        using var formattingMemory = new MemoryCapacity(host.MemoryBudget, 0);
        if (_source is Reference reference)
        {
            FilePathInfo info;
            try
            {
                info = await host.GetPathInfoAsync(reference.File.Lookup, FilePathInfoRequest.Metadata, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (ShellPathInfoException exception)
            {
                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("date", reference.File.Display, exception.Error), cancellationToken)
                    .ConfigureAwait(false);
                return 1;
            }
            if (info.Kind == FilePathKind.Missing)
                await ReportAsync($"{Utf8Text.Decode(reference.File.Display)}: No such file or directory").ConfigureAwait(false);
            else
                await WriteDateAsync(new NanosecondTimestamp(info.Metadata.ModifiedAt.ToUniversalTime())).ConfigureAwait(false);
            return exitCode;
        }

        // All relative expressions in one invocation share the execution-time clock reading.
        var now = _clock.GetUtcNow().ToUniversalTime();
        if (_source is CurrentTime)
            await WriteDateAsync(new NanosecondTimestamp(now)).ConfigureAwait(false);
        else if (_source is Expression expression)
            await WriteExpressionAsync(expression.Text).ConfigureAwait(false);
        else if (_source is BatchInput batch)
        {
            var descriptor = _invocation.StdIn;
            if (batch.File is { } file)
            {
                var opened = await host.OpenFileAsync(file.Lookup, cancellationToken)
                    .ConfigureAwait(false);
                if (opened.FileDescriptor is not { } actualDescriptor)
                {
                    await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("date", file.Display, opened.Error), cancellationToken)
                        .ConfigureAwait(false);
                    return 1;
                }
                descriptor = actualDescriptor;
            }

            Exception? failure = null;
            try
            {
                using var inputMemory = new MemoryCapacity(host.MemoryBudget, 0);
                using var reader = new DelimitedRecordReader(host, descriptor, (byte)'\n',
                    DelimitedRecordStorage.Reusable, inputMemory.Grow,
                    keepBorrow: descriptor != _invocation.StdOut && descriptor != _invocation.StdErr, cancellationToken);
                while (outputOpen && await reader.ReadNextBoundedAsync(DateExpression.MaximumInputCharacters).ConfigureAwait(false) is { } line)
                {
                    try
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        inputMemory.Grow(24L + 2L * line.Content.Length);
                        if (line.ExceedsLimit)
                        {
                            await ReportAsync("input line exceeds 4096 bytes").ConfigureAwait(false);
                            continue;
                        }
                        if (!ShellValue.FromBytes(line.Content).TryGetUtf8Text(out var input))
                        {
                            await ReportAsync("invalid UTF-8 input line").ConfigureAwait(false);
                            continue;
                        }
                        await WriteExpressionAsync(input).ConfigureAwait(false);
                    }
                    finally { inputMemory.Resize(DelimitedRecordReader.RawReadBufferMemoryBytes); }
                }
                if (reader.ReadFailure.Error is { } readError)
                {
                    exitCode = 1;
                    await diagnostics.WriteAsync(ShellToolErrors.FormatReadError("date",
                        batch.File?.Display ?? ReadOnlyMemory<byte>.Empty, readError), cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception exception)
            {
                failure = exception;
                throw;
            }
            finally
            {
                if (batch.File is { } inputPath)
                {
                    var closeError = await host.CloseOwnedDescriptorAsync(descriptor, operationFailed: failure != null || exitCode != 0)
                        .ConfigureAwait(false);
                    if (closeError is { } error)
                    {
                        exitCode = 1;
                        await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("date", inputPath.Display, error), cancellationToken).ConfigureAwait(false);
                    }
                }
            }
        }
        return exitCode;

        async Task WriteExpressionAsync(string input)
        {
            if (!DateExpression.TryParse(input, now, out var value))
                await ReportAsync(input.Length > DateExpression.MaximumInputCharacters ? "expression exceeds 4096 characters" : $"invalid date '{input}'")
                    .ConfigureAwait(false);
            else
                await WriteDateAsync(new NanosecondTimestamp(value.Value.ToUniversalTime(), value.NanosecondsWithinTick))
                    .ConfigureAwait(false);

        }

        async Task ReportAsync(string message)
        {
            exitCode = 1;
            await diagnostics.WriteAsync(Utf8Text.Encode($"date: {message}\n"), cancellationToken).ConfigureAwait(false);
            outputOpen &= diagnostics.CanWriteTo(_invocation.StdOut);
        }

        async Task WriteDateAsync(NanosecondTimestamp value)
        {
            cancellationToken.ThrowIfCancellationRequested();
            formattingMemory.Resize(0);
            string text;
            try
            {
                if (!GnuDateFormatting.TryFormat(value, _format, GnuDateFormatDialect.Date,
                    int.MaxValue, out text, count => formattingMemory.Grow(GnuDateFormatting.EstimatedBytesPerCharacter * count)))
                {
                    await ReportAsync("formatted output exceeds the string length limit").ConfigureAwait(false);
                    outputOpen = false;
                    return;
                }
            }
            catch (MemoryBudgetExceededException)
            {
                await ReportAsync("shared memory budget exhausted").ConfigureAwait(false);
                outputOpen = false;
                return;
            }
            catch (GnuDateFormatException ex)
            {
                await ReportAsync(ex.Message).ConfigureAwait(false);
                outputOpen = false;
                return;
            }

            var appended = await host.WriteAsync(_invocation.StdOut, Utf8Text.EncodeLine(text), cancellationToken).ConfigureAwait(false);
            outputOpen = appended.CanAcceptMore;
            diagnostics.Observe(_invocation.StdOut, appended);
            if (appended.IsError)
            {
                exitCode = 1;
                await diagnostics.ReportOutputFailureAsync("date", _invocation.StdOut, appended, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
