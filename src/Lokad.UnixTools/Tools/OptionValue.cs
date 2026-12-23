namespace Lokad.UnixTools.Tools;

internal static class OptionValue
{
    // GNU accepts a unique value prefix, with exact matches taking priority
    // (notably "none" alongside "none-fail"). Option names stay exact.
    internal static string? Resolve(string value, ReadOnlySpan<string> choices, out string problem)
    {
        problem = "invalid";
        string? match = null;
        foreach (var choice in choices)
        {
            if (choice == value)
                return choice;
            if (!choice.StartsWith(value, StringComparison.Ordinal))
                continue;
            if (match != null)
                problem = "ambiguous";
            match = choice;
        }
        return problem == "ambiguous" ? null : match;
    }
}
