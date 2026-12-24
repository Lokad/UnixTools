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
    string[] ShowFunctionLine => [];
}

/// <summary>Shares comparison and change suppression between diff and sdiff.</summary>
internal sealed class DiffComparison(IDiffOptions options, int tabSize, CancellationToken token)
{
    private readonly List<IUnixCompiledRegex> _patterns = [];
    private readonly List<IUnixCompiledRegex> _functions = [];
    public DelimitedRecordEqualityComparer Comparer { get; } = new(
        options.IgnoreAllSpace ? TextWhitespaceComparison.IgnoreAll
        : options.IgnoreSpaceChange ? TextWhitespaceComparison.IgnoreChange
        : options.IgnoreTrailingSpace ? TextWhitespaceComparison.IgnoreTrailing
        : options.IgnoreTabExpansion ? TextWhitespaceComparison.IgnoreTabExpansion
        : TextWhitespaceComparison.Exact, options.StripTrailingCr, options.IgnoreCase, tabSize);

    public bool FoldsLines => options.IgnoreCase || options.IgnoreAllSpace || options.IgnoreSpaceChange
        || options.IgnoreTrailingSpace || options.IgnoreTabExpansion || options.StripTrailingCr;
    public bool CanIgnore => options.IgnoreBlankLines || _patterns.Count != 0;

    public async Task<int> RunAsync(string command, IUnixRegexEngine? engine, UnixRegexTextMode textMode,
        IMemoryBudget budget, ShellDiagnosticWriter diagnostics, Func<DiffComparison, Task<int>> run)
    {
        try
        {
            var error = Compile(options.IgnoreMatchingLines, _patterns) ?? Compile(options.ShowFunctionLine, _functions);
            if (error != null)
                return await FailAsync(error).ConfigureAwait(false);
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
            foreach (var pattern in _functions)
                pattern.Dispose();
        }

        string? Compile(IReadOnlyList<string> patterns, List<IUnixCompiledRegex> destination)
        {
            foreach (var pattern in patterns)
            {
                token.ThrowIfCancellationRequested();
                if (engine == null)
                    return "a regular expression engine is required";
                if (!engine.TryCompile(Utf8Text.Encode(pattern).Span, UnixRegexSyntax.Basic, textMode, false, budget,
                    token, out var regex))
                    return $"'{pattern}': Invalid regular expression";
                destination.Add(regex);
            }
            return null;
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
        return Matches(_patterns, Comparer.GetLineContent(line));
    }

    public bool MatchesFunction(ReadOnlyMemory<byte> line) => Matches(_functions, line);

    private bool Matches(List<IUnixCompiledRegex> patterns, ReadOnlyMemory<byte> content)
    {
        foreach (var pattern in patterns)
            if (pattern.IsMatch(content.Span, token))
                return true;
        return false;
    }
}
