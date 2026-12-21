using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

/// <summary>Matches whole ZIP names under a shared work allowance for all members and filters.</summary>
internal sealed class ZipMemberSelection
{
    private readonly IReadOnlyList<string> _original;
    private readonly IReadOnlyList<string> _includes;
    private readonly IReadOnlyList<string> _excludes;
    private readonly bool[] _matched;
    private readonly IReadOnlyList<string> _originalExclusions;
    private readonly bool[] _excluded;
    private readonly bool _ignoreCase;
    private long _remaining = 1_000_000;

    public ZipMemberSelection(IReadOnlyList<string> includes, IReadOnlyList<string> excludes,
        bool ignoreCase, CancellationToken ct)
    {
        _original = includes;
        _originalExclusions = excludes;
        _excluded = new bool[excludes.Count];
        _includes = Prepare(includes);
        _excludes = Prepare(excludes);
        _ignoreCase = ignoreCase;
        _matched = new bool[includes.Count];

        IReadOnlyList<string> Prepare(IReadOnlyList<string> source)
        {
            if (!ignoreCase)
                return source;
            var prepared = new string[source.Count];
            for (var index = 0; index < source.Count; index++)
            {
                ct.ThrowIfCancellationRequested();
                prepared[index] = source[index].ToUpperInvariant();
            }
            return prepared;
        }
    }

    public bool Select(string name, CancellationToken ct)
    {
        if (_ignoreCase)
            name = name.ToUpperInvariant();
        if (_includes.Count != 0)
        {
            var index = FirstMatch(_includes);
            if (index < 0)
                return false;
            // Info-ZIP credits only the first matching pattern for a given member.
            _matched[index] = true;
        }
        var excluded = FirstMatch(_excludes);
        if (excluded < 0)
            return true;
        _excluded[excluded] = true;
        return false;

        int FirstMatch(IReadOnlyList<string> filters)
        {
            var mask = default(GlobMaskSpan);
            for (var index = 0; index < filters.Count; index++)
            {
                var result = TextGlobMatcher.MatchText(filters[index], in mask, name, ref _remaining, ct);
                if (result == GlobMatchResult.LimitExceeded)
                    throw new InvalidDataException("member pattern matching exceeds its work limit");
                if (result == GlobMatchResult.Match)
                    return index;
            }
            return -1;
        }
    }

    public IEnumerable<string> UnmatchedExclusions()
    {
        for (var index = 0; index < _excluded.Length; index++)
            if (!_excluded[index])
                yield return _originalExclusions[index];
    }

    public async Task<bool> ReportMissingAsync(string command, ShellDiagnosticWriter diagnostics, CancellationToken ct)
    {
        var missing = false;
        for (var index = 0; index < _matched.Length; index++)
        {
            if (_matched[index])
                continue;
            missing = true;
            await diagnostics.WriteAsync($"{command}: filename not matched: {_original[index]}\n", ct).ConfigureAwait(false);
        }
        return missing;
    }
}
