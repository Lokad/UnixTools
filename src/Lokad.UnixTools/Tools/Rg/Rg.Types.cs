using System.Text;
using Lokad.UnixTools.Helpers;

namespace Lokad.UnixTools.Tools.Rg;

public sealed partial class Rg
{
    private enum TypeAction { Add, Clear, Include, Exclude }
    private readonly record struct TypeOption(TypeAction Action, string Value);

    private string? BuildTypes(SearchBudget budget, List<RgGlob> selected, CancellationToken token,
        out SortedDictionary<string, List<string>> definitions)
    {
        const string invalid = "invalid definition (expected type:glob or type:include:other,...)";
        const string limit = "type patterns exceed the limit of 1MiB or 4096 patterns";
        // Definitions are private to the invocation. Prepay parsing the fixed table,
        // ordered map, each list and its temporary split strings.
        budget.Charge(24L * BuiltInTypes.Length);
        definitions = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var line in BuiltInTypes.AsSpan().EnumerateLines())
        {
            var separator = line.IndexOf(':');
            definitions.Add(line[..separator].ToString(), [.. line[(separator + 2)..].ToString().Split(", ")]);
        }

        // Include copies the current definition. A later clear must not affect
        // earlier includes. Bound even self-includes before expanding the lists.
        var remaining = SearchPatternLoader.MaximumCount;
        var bytes = SearchPatternLoader.MaximumBytes;
        foreach (var (action, value) in _typeOptions)
        {
            token.ThrowIfCancellationRequested();
            if (action == TypeAction.Clear)
            {
                definitions.Remove(value);
                continue;
            }
            if (action != TypeAction.Add)
                continue;
            if (value.Length > bytes || remaining == 0)
                return limit;
            budget.Charge(320L + 32L * value.Length);
            var colon = value.IndexOf(':');
            if (colon < 1 || colon == value.Length - 1)
                return invalid;
            var name = value[..colon];
            if (name == "all" || !name.All(char.IsLetterOrDigit))
                return invalid;
            var addition = value[(colon + 1)..];
            var globs = new List<string>();
            if (addition.StartsWith("include:", StringComparison.Ordinal))
            {
                foreach (var other in addition["include:".Length..].Split(','))
                {
                    if (!definitions.TryGetValue(other, out var included))
                        return invalid;
                    if (included.Count > remaining - globs.Count)
                        return limit;
                    globs.AddRange(included);
                }
            }
            else if (addition.Contains(':'))
                return invalid;
            else
                globs.Add(addition);
            remaining -= globs.Count;
            foreach (var pattern in globs)
                if ((bytes -= Encoding.UTF8.GetByteCount(pattern)) < 0)
                    return limit;
            budget.Charge(64L * globs.Count);
            if (!definitions.TryGetValue(name, out var previous))
                definitions.Add(name, globs);
            else
                previous.AddRange(globs);
        }

        // Select against the final definitions, preserving the interleaving of
        // positive and negative selectors for files matching more than one type.
        remaining = SearchPatternLoader.MaximumCount;
        bytes = SearchPatternLoader.MaximumBytes;
        foreach (var (action, name) in _typeOptions)
        {
            token.ThrowIfCancellationRequested();
            if (action is not (TypeAction.Include or TypeAction.Exclude))
                continue;
            var choice = action == TypeAction.Include ? RgGlobAction.Include : RgGlobAction.Exclude;
            if (name == "all")
            {
                foreach (var group in definitions.Values)
                    if (AddPatterns(group, choice) is { } problem)
                        return problem;
            }
            else if (!definitions.TryGetValue(name, out var patterns))
                return $"unrecognized file type: {name}";
            else if (AddPatterns(patterns, choice) is { } problem)
                return problem;
        }
        return null;

        string? AddPatterns(IReadOnlyList<string> patterns, RgGlobAction choice)
        {
            var pending = new Stack<string>();
            foreach (var pattern in patterns)
            {
                pending.Push(pattern);
                while (pending.TryPop(out var glob))
                {
                    token.ThrowIfCancellationRequested();
                    var length = Encoding.UTF8.GetByteCount(glob);
                    if (--remaining < 0 || (bytes -= length) < 0)
                        return limit;
                    budget.Charge(320L + 96L * length);
                    var open = glob.IndexOf('{');
                    if (open >= 0)
                    {
                        var close = glob.IndexOf('}', open + 1);
                        if (close < 0 || glob.AsSpan(open + 1, close - open - 1).Contains('{'))
                            return $"invalid type glob '{pattern}'";
                        var alternatives = glob.AsSpan(open + 1, close - open - 1);
                        var count = alternatives.Count(',') + 1;
                        var expanded = (long)count * (open + glob.Length - close - 1) + alternatives.Length;
                        if (count > remaining - pending.Count || expanded > bytes)
                            return limit;
                        budget.Charge(64L * count + 2L * expanded);
                        foreach (var range in alternatives.Split(','))
                            pending.Push(string.Concat(glob.AsSpan(0, open), alternatives[range], glob.AsSpan(close + 1)));
                        continue;
                    }
                    if (glob.Contains('}') || glob.LastIndexOf('[') > glob.LastIndexOf(']'))
                        return $"invalid type glob '{pattern}'";
                    // Unlike -g, file types are always matched against the basename.
                    selected.Add(CompileGlob(glob, choice, ignoreCase: false) with { Target = RgGlobTarget.Basename });
                }
            }
            return null;
        }
    }

    private async Task<int> WriteTypesAsync(IShellHost host, IReadOnlyDictionary<string, List<string>> definitions,
        SearchBudget budget, CancellationToken token)
    {
        var output = budget.GetOutput(host, _stdOut, token);
        foreach (var (name, patterns) in definitions)
        {
            token.ThrowIfCancellationRequested();
            patterns.Sort(StringComparer.Ordinal);
            await output.WriteUtf8Async(name.AsMemory()).ConfigureAwait(false);
            for (var index = 0; index < patterns.Count && output.IsOpen; index++)
            {
                await output.WriteUtf8Async((index == 0 ? ": " : ", ").AsMemory()).ConfigureAwait(false);
                await output.WriteUtf8Async(patterns[index].AsMemory()).ConfigureAwait(false);
            }
            await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
            if (!output.IsOpen)
                break;
        }
        await output.FlushAsync().ConfigureAwait(false);
        return output.Result.IsError ? 2 : 0;
    }
}
