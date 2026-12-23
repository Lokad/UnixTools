using System.Text;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Tools;

public sealed partial class Tar
{
    // Each literal can credit just its first request. The remaining requests
    // must still be tried in order, until we reach an earlier literal hit.
    internal sealed class MemberIndex(MemoryCapacity memory)
    {
        private Dictionary<string, int>? _literal;
        private List<int>? _fallback;

        internal void AddLiteral(string name, int index)
        {
            memory.Grow(128L + (name.EndsWith('/') ? name.Length * 2L : 0));
            (_literal ??= new(StringComparer.Ordinal)).TryAdd(name.TrimEnd('/'), index);
        }

        internal void AddFallback(int index)
        {
            memory.Grow(16);
            (_fallback ??= []).Add(index);
        }

        internal int FirstLiteral(ReadOnlySpan<char> name) =>
            _literal != null && _literal.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(name, out var index)
                ? index : -1;

        internal ReadOnlySpan<int> Fallback => System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_fallback);
    }

    private sealed class MemberMatcher
    {
        private readonly ReadSelection _selection;
        private readonly long _occurrence;
        private readonly CancellationToken _token;
        private readonly long[] _matched;
        private readonly MemberIndex _index;
        private readonly bool _hasWildcards;

        internal MemberMatcher(ReadSelection selection, long occurrence, MemoryCapacity memory, CancellationToken token)
        {
            _selection = selection;
            _occurrence = occurrence;
            _token = token;
            memory.Grow(sizeof(long) * (long)selection.Requests.Count);
            _matched = new long[selection.Requests.Count];
            _index = new MemberIndex(memory);
            for (var i = 0; i < _matched.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var request = selection.Requests[i];
                var options = request.Matching;
                _hasWildcards |= options.Wildcards == true;
                if (!request.Recursive && options.Wildcards != true && !options.IgnoreCase && options.Anchored != false)
                    _index.AddLiteral(request.Name, i);
                else
                    _index.AddFallback(i);
            }
        }

        private int _previousRequest = -1;

        internal bool Selected(string name, out ResolvedPath directory)
        {
            directory = _selection.DefaultDirectory;
            if (_matched.Length == 0)
                return true;
            var member = name.AsSpan().TrimEnd('/');
            var index = _index.FirstLiteral(member);
            var child = false;
            var length = _hasWildcards ? Encoding.UTF8.GetByteCount(member) : 0;
            Span<byte> bytes = length <= 512 ? stackalloc byte[length] : new byte[length];
            if (_hasWildcards)
                Encoding.UTF8.GetBytes(member, bytes);
            foreach (var candidate in _index.Fallback)
            {
                if (index >= 0 && candidate > index)
                    break;
                _token.ThrowIfCancellationRequested();
                if (_selection.Requests[candidate].Matches(member, bytes, _token, out var descendant))
                {
                    index = candidate;
                    child = descendant;
                    break;
                }
            }

            var continuing = _previousRequest == index;
            _previousRequest = index;
            if (index < 0)
                return false;
            directory = _selection.Requests[index].Directory;
            // Directory children belong to the same occurrence.
            if (_matched[index] == 0 || !child)
                _matched[index]++;
            else if (!continuing && _occurrence != 0)
                return false;
            return _occurrence == 0 || _matched[index] == _occurrence;
        }

        internal async Task<bool> ReportMissingAsync(ShellDiagnosticWriter diagnostics)
        {
            var failed = false;
            for (var i = 0; i < _matched.Length; i++)
            {
                if (_matched[i] >= Math.Max(1, _occurrence))
                    continue;
                failed = true;
                var reason = _matched[i] == 0 ? "Not found in archive" : "Required occurrence not found in archive";
                await diagnostics.WriteAsync($"tar: {_selection.Requests[i].Name}: {reason}\n", _token).ConfigureAwait(false);
            }
            return failed;
        }
    }
}
