using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

public sealed partial class Find
{
    private static readonly OperationError UnknownIdentity = new("File identity unavailable for -samefile\n");

    private static OperationError UnknownTime(FileTimeField field) =>
        new(field == FileTimeField.Accessed ? "Access time unavailable\n" : "Status change time unavailable\n");

    private sealed record RegexTerm(string Text, bool IgnoreCase) : Term
    {
        public bool Matches(EvaluationContext context)
        {
            // Use the provider's leftmost-longest match. Wrapping the pattern in a
            // capturing group would change the numbering of backreferences.
            UnixRegexCapture first = default;
            context.VisitCache.Facts.Patterns[this].VisitMatches(context.Path, ref first,
                static (ReadOnlySpan<UnixRegexCapture> captures, ref UnixRegexCapture match) =>
                {
                    match = captures[0];
                    return false;
                }, context.CancellationToken);
            return first.Success && first.ByteIndex == 0 && first.ByteLength == context.Path.Length;
        }
    }

    private sealed class SearchSetup(IReadOnlyList<ExpressionToken> tokens, IUnixRegexEngine? engine, UnixRegexTextMode mode)
    {
        // These predicates and actions need no host operation between sibling files.
        public bool CanBatchNames { get; } = tokens.All(token => token.Term is null or PatternTerm
            or TypeTerm { Complementary: false }
            or SimpleTerm { Kind: SimpleKind.True or SimpleKind.False or SimpleKind.Print or SimpleKind.Print0 });

        public ReferenceTerm[] References { get; } = tokens.Select(token => token.Term).OfType<ReferenceTerm>().ToArray();
        public TimestampTerm[] Timestamps { get; } = tokens.Select(token => token.Term).OfType<TimestampTerm>().DistinctBy(term => term.Text).ToArray();
        public NamedOutput[] Reports { get; } = tokens.Select(token => token.Term).OfType<ReportTerm>()
            .Select(print => print.Report).OfType<NamedOutput>().ToArray();
        public RegexTerm[] Patterns { get; } = tokens.Select(token => token.Term).OfType<RegexTerm>().Distinct().ToArray();

        public IUnixCompiledRegex? Compile(RegexTerm term, IShellHost host, CancellationToken token)
        {
            var bytes = Utf8Text.Encode(term.Text).Span;
            if (term.IgnoreCase)
                return engine is IUnixCaseInsensitiveRegexEngine insensitive &&
                    insensitive.TryCompileIgnoreCase(bytes, UnixRegexSyntax.Extended, mode, true,
                        host.MemoryBudget, token, out var folded) ? folded : null;
            return engine != null && engine.TryCompile(bytes, UnixRegexSyntax.Extended, mode, true,
                host.MemoryBudget, token, out var pattern) ? pattern : null;
        }
    }

    private sealed class SearchFacts(DateTimeOffset startTime, IShellHost host) : IDisposable
    {
        public DateTimeOffset StartTime { get; } = startTime;
        public NamedOutputs Reports { get; } = new(host);
        public Dictionary<RegexTerm, IUnixCompiledRegex> Patterns { get; } = [];
        public Dictionary<string, DateTimeOffset> Timestamps { get; } = new(StringComparer.Ordinal);
        public Dictionary<FilePathLookup, FileMetadata> References { get; } = [];

        public void Dispose()
        {
            foreach (var pattern in Patterns.Values)
                pattern.Dispose();
        }
    }

    // Reference operands are statted before traversal, even for predicates
    // hidden behind a short circuit. Their values remain fixed across -exec.
    private async Task<bool> ReadReferencesAsync(IShellHost host, SearchFacts facts,
        ShellOutputBuffer output, ShellDiagnosticWriter diagnostics, CancellationToken token)
    {
        if (_setup.References.Length == 0)
            return true;
        foreach (var batch in _setup.References.DistinctBy(reference => reference.Path.Lookup).Chunk(128))
        {
            var results = await host.ResolvePathsAsync(batch.Select(reference => reference.Path.Lookup).ToArray(),
                FilePathInfoRequest.Metadata, FileSnapshotRequest.None, token).ConfigureAwait(false);
            for (var index = 0; index < batch.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                var path = batch[index].Path;
                var result = results[index];
                if (result.Error == null && result.Info.Kind == FilePathKind.Missing
                    && path.Lookup.LinkFollowing == FileLinkFollowing.Follow)
                {
                    // A dangling reference still denotes the link itself.
                    var link = path.WithLinkFollowing(FileLinkFollowing.NoFollow);
                    result = (await host.ResolvePathsAsync([link.Lookup], FilePathInfoRequest.Metadata,
                        FileSnapshotRequest.None, token).ConfigureAwait(false))[0];
                }
                if (result.Error != null || !result.Info.HasMetadata)
                {
                    await ReportPathErrorAsync(diagnostics, output, path.Display, result.Error, token).ConfigureAwait(false);
                    return false;
                }
                facts.References.Add(path.Lookup, result.Info.Metadata);
            }
        }
        foreach (var reference in _setup.References)
        {
            var metadata = facts.References[reference.Path.Lookup];
            OperationError? failure = reference switch
            {
                SameFileTerm when metadata.Identity == null => UnknownIdentity,
                NewerTerm newer when newer.Reference.Select(metadata) == null => UnknownTime(newer.Reference),
                _ => null
            };
            if (failure.HasValue)
            {
                await ReportPathErrorAsync(diagnostics, output, reference.Path.Display, failure, token)
                    .ConfigureAwait(false);
                return false;
            }
        }
        return true;
    }
}
