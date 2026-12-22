using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Tools;

internal interface IDiffOptions
{
    bool IgnoreCase { get; }
    bool IgnoreBlankLines { get; }
    bool IgnoreAllSpace { get; }
    bool IgnoreSpaceChange { get; }
    bool IgnoreTrailingSpace { get; }
    bool IgnoreTabExpansion { get; }
    bool StripTrailingCr { get; }
    string[] IgnoreMatchingLines { get; }
}

/// <summary>Shares comparison and change suppression between diff and sdiff.</summary>
internal sealed class DiffComparison(IDiffOptions options, int tabSize, CancellationToken token)
{
    private readonly List<IUnixCompiledRegex> _patterns = [];
    public DelimitedRecordEqualityComparer Comparer { get; } = new(
        options.IgnoreAllSpace ? TextWhitespaceComparison.IgnoreAll
        : options.IgnoreSpaceChange ? TextWhitespaceComparison.IgnoreChange
        : options.IgnoreTrailingSpace ? TextWhitespaceComparison.IgnoreTrailing
        : options.IgnoreTabExpansion ? TextWhitespaceComparison.IgnoreTabExpansion
        : TextWhitespaceComparison.Exact, options.StripTrailingCr, options.IgnoreCase, tabSize);

    public bool CanIgnore => options.IgnoreBlankLines || _patterns.Count != 0;

    public async Task<int> RunAsync(string command, IUnixRegexEngine? engine, UnixRegexTextMode textMode,
        IMemoryBudget budget, ShellDiagnosticWriter diagnostics, Func<DiffComparison, Task<int>> run)
    {
        try
        {
            foreach (var pattern in options.IgnoreMatchingLines)
            {
                token.ThrowIfCancellationRequested();
                if (engine == null)
                    return await FailAsync("a regular expression engine is required").ConfigureAwait(false);
                if (!engine.TryCompile(Utf8Text.Encode(pattern).Span, UnixRegexSyntax.Basic, textMode, false, budget,
                    token, out var regex))
                    return await FailAsync($"'{pattern}': Invalid regular expression").ConfigureAwait(false);
                _patterns.Add(regex);
            }
            return await run(this).ConfigureAwait(false);
        }
        catch (MemoryBudgetExceededException exception)
        {
            await diagnostics.WriteAsync(exception.Message, token).ConfigureAwait(false);
            return 2;
        }
        catch (UnixRegexMatchLimitException)
        {
            return await FailAsync("regular expression match limit exceeded").ConfigureAwait(false);
        }
        finally
        {
            foreach (var pattern in _patterns)
                pattern.Dispose();
        }

        async Task<int> FailAsync(string message)
        {
            await diagnostics.WriteAsync($"{command}: {message}\n", token).ConfigureAwait(false);
            return 2;
        }
    }

    public bool IgnoreChanges(IReadOnlyList<SequenceDiffOperation<DelimitedRecord>> operations, int start, int end)
    {
        if (!CanIgnore)
            return false;
        for (var index = start; index < end; index++)
        {
            token.ThrowIfCancellationRequested();
            var operation = operations[index];
            if (operation.Kind != SequenceDiffKind.Equal && !IgnoreLine(operation.Value))
                return false;
        }
        return true;
    }

    private bool IgnoreLine(DelimitedRecord line)
    {
        if (options.IgnoreBlankLines && Comparer.IsBlank(line))
            return true;
        var content = Comparer.GetLineContent(line);
        foreach (var pattern in _patterns)
            if (pattern.IsMatch(content.Span, token))
                return true;
        return false;
    }
}
