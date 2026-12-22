using System.Text;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

public sealed partial class Tar
{
    // The caller reserves the match counters for the lifetime of the traversal.
    private sealed class MemberMatcher(ReadSelection selection, long occurrence, CancellationToken ct)
    {
        private readonly long[] _matched = new long[selection.Requests.Count];
        private readonly bool _hasWildcards = selection.Requests.Any(filter => filter.Matching.Wildcards == true);
        private int _previousRequest = -1;

        internal bool Selected(string name, out ResolvedPath directory)
        {
            directory = selection.DefaultDirectory;
            if (_matched.Length == 0)
                return true;
            var member = name.AsSpan().TrimEnd('/');
            var length = _hasWildcards ? Encoding.UTF8.GetByteCount(member) : 0;
            Span<byte> bytes = length <= 512 ? stackalloc byte[length] : new byte[length];
            if (_hasWildcards)
                Encoding.UTF8.GetBytes(member, bytes);
            // GNU tar credits the first matching request, including for overlapping directories.
            for (var i = 0; i < _matched.Length; i++)
            {
                if ((i & 255) == 0)
                    ct.ThrowIfCancellationRequested();
                if (selection.Requests[i].Matches(member, bytes, ct, out var child))
                {
                    directory = selection.Requests[i].Directory;
                    // Directory children belong to the same occurrence. Continue reading
                    // through the end of the archive for integrity and gzip checks.
                    var continuing = _previousRequest == i;
                    _previousRequest = i;
                    if (_matched[i] == 0 || !child)
                        _matched[i]++;
                    else if (!continuing && occurrence != 0)
                        return false;
                    return occurrence == 0 || _matched[i] == occurrence;
                }
            }
            _previousRequest = -1;
            return false;
        }

        internal async Task<bool> ReportMissingAsync(ShellDiagnosticWriter diagnostics)
        {
            var failed = false;
            for (var i = 0; i < _matched.Length; i++)
            {
                if (_matched[i] >= Math.Max(1, occurrence))
                    continue;
                failed = true;
                var reason = _matched[i] == 0 ? "Not found in archive" : "Required occurrence not found in archive";
                await diagnostics.WriteAsync($"tar: {selection.Requests[i].Name}: {reason}\n", ct).ConfigureAwait(false);
            }
            return failed;
        }
    }
}
