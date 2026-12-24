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

    private sealed class SearchSetup
    {
        private readonly IUnixRegexEngine? _engine;
        private readonly UnixRegexTextMode _mode;

        public bool CanBatchNames { get; } = true;
        public IReadOnlyList<ReferenceTerm> References { get; }
        public IReadOnlyList<ResolvedPath> ReferencePaths { get; }
        public IReadOnlyList<TimestampTerm> Timestamps { get; }
        public IReadOnlyList<NamedOutput> Reports { get; }
        public IReadOnlyList<RegexTerm> Patterns { get; }

        public SearchSetup(IReadOnlyList<ExpressionToken> tokens, IUnixRegexEngine? engine, UnixRegexTextMode mode)
        {
            _engine = engine;
            _mode = mode;
            List<ReferenceTerm>? references = null;
            List<ResolvedPath>? paths = null;
            List<TimestampTerm>? timestamps = null;
            List<NamedOutput>? reports = null;
            List<RegexTerm>? patterns = null;
            HashSet<FilePathLookup>? seenPaths = null;
            HashSet<string>? seenDates = null;
            HashSet<RegexTerm>? seenPatterns = null;

            foreach (var token in tokens)
            {
                // These predicates and actions need no host operation between sibling files.
                if (token.Term is null or PatternTerm or TypeTerm { Complementary: false }
                    or SimpleTerm { Kind: SimpleKind.True or SimpleKind.False or SimpleKind.Print or SimpleKind.Print0 })
                    continue;
                CanBatchNames = false;
                switch (token.Term)
                {
                    case ReferenceTerm reference:
                        // Share each lookup, but validate every use of its metadata.
                        (references ??= []).Add(reference);
                        if ((seenPaths ??= []).Add(reference.Path.Lookup))
                            (paths ??= []).Add(reference.Path);
                        break;
                    case TimestampTerm timestamp when (seenDates ??= []).Add(timestamp.Text):
                        (timestamps ??= []).Add(timestamp);
                        break;
                    case ReportTerm { Report: { } report }:
                        (reports ??= []).Add(report);
                        break;
                    case RegexTerm pattern when (seenPatterns ??= []).Add(pattern):
                        (patterns ??= []).Add(pattern);
                        break;
                }
            }

            References = references is null ? [] : references;
            ReferencePaths = paths is null ? [] : paths;
            Timestamps = timestamps is null ? [] : timestamps;
            Reports = reports is null ? [] : reports;
            Patterns = patterns is null ? [] : patterns;
        }

        public IUnixCompiledRegex? Compile(RegexTerm term, IShellHost host, CancellationToken token)
        {
            var bytes = Utf8Text.Encode(term.Text).Span;
            if (term.IgnoreCase)
                return _engine is IUnixCaseInsensitiveRegexEngine insensitive &&
                    insensitive.TryCompileIgnoreCase(bytes, UnixRegexSyntax.Extended, _mode, true,
                        host.MemoryBudget, token, out var folded) ? folded : null;
            return _engine != null && _engine.TryCompile(bytes, UnixRegexSyntax.Extended, _mode, true,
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
        const int batchSize = 128;
        var paths = _setup.ReferencePaths;
        for (var start = 0; start < paths.Count; start += batchSize)
        {
            var lookups = new FilePathLookup[Math.Min(batchSize, paths.Count - start)];
            for (var index = 0; index < lookups.Length; index++)
                lookups[index] = paths[start + index].Lookup;
            var results = await host.ResolvePathsAsync(lookups,
                FilePathInfoRequest.Metadata, FileSnapshotRequest.None, token).ConfigureAwait(false);
            for (var index = 0; index < lookups.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                var path = paths[start + index];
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
