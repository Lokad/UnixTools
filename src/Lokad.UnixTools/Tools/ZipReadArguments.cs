namespace Lokad.UnixTools.Tools;

/// <summary>Separate the option prefix from literal archive patterns before CLI tokenization.</summary>
internal sealed record ZipReadArguments(
    IReadOnlyList<string> Command,
    IReadOnlyList<string> Members,
    IReadOnlyList<string>? Exclusions)
{
    internal bool MissingDirectory { get; private init; }

    internal static ZipReadArguments Split(IReadOnlyList<string> words, bool unzip)
    {
        var command = new List<string>();
        var members = new List<string>();
        List<string>? exclusions = null;
        var overwrite = new OverwriteOptions();
        var hasDirectory = false;
        var literal = false;
        var hasArchive = false;
        for (var index = 0; index < words.Count; index++)
        {
            var word = words[index];
            if (!hasArchive && !literal && word == "--")
            {
                literal = true;
                command.Add(word);
                continue;
            }

            if (!hasArchive)
            {
                if (literal || word.Length < 2 || word[0] != '-')
                {
                    command.Add(word);
                    hasArchive = true;
                }
                else if (unzip)
                {
                    if (!overwrite.TryConsume(word, out var remaining))
                        return new ZipReadArguments(command, members, exclusions) { InvalidReversal = true };
                    if (remaining == null)
                        continue;
                    word = remaining;
                    command.Add(word);
                    // -d is the only value option. Its argument can itself look like an option.
                    var directory = word[1] == '-' ? -1 : word.IndexOf('d');
                    if (directory >= 0 || word == "--directory" || word.StartsWith("--directory=", StringComparison.Ordinal))
                    {
                        hasDirectory = true;
                        if ((directory == word.Length - 1 || word == "--directory") && index + 1 < words.Count)
                            command.Add(words[++index]);
                    }
                }
                else
                    command.Add(word);
                continue;
            }

            // Only the first -d can name a directory. Further occurrences after
            // ARCHIVE, including their apparent values, are member patterns.
            if (unzip && !hasDirectory && word.StartsWith("-d", StringComparison.Ordinal))
            {
                hasDirectory = true;
                command.Add(word);
                if (word == "-d")
                {
                    if (++index == words.Count)
                        return new ZipReadArguments(command, members, exclusions) { MissingDirectory = true };
                    command.Add(words[index]);
                }

                // Info-ZIP terminates the current pattern list at the destination.
                // A new exclusion list may still follow a completed member list.
                if (exclusions != null || members.Count != 0 && (index + 1 == words.Count || words[index + 1] != "-x"))
                    break;
            }
            else if (exclusions == null && word == "-x")
                exclusions = [];
            else
                (exclusions ?? members).Add(word);
        }

        overwrite.Apply(command);
        return new ZipReadArguments(command, members, exclusions);
    }

    internal bool InvalidReversal { get; private init; }

    // Only the unzip option prefix reaches this parser. Never scan a directory
    // value or a member pattern for permission to replace existing files.
    private struct OverwriteOptions
    {
        private int _overwrite;
        private bool _skip;
        private bool _backup;
        private int _negations;

        public void Apply(List<string> command)
        {
            if (_backup)
                command.Insert(0, "-B");
            if (_overwrite > 0)
                command.Insert(0, "-o");
            if (_skip)
                command.Insert(0, "-n");
        }

        public bool TryConsume(string word, out string? remaining)
        {
            remaining = word;
            // Keep long names for the CLI binder. Accept an explicit reversal
            // of one switch, never reinterpret an unknown long name as consent.
            if (word[1] == '-' && word.AsSpan().TrimStart('-') is not ("o" or "n" or "x" or "B"))
                return _negations == 0;
            var end = word.IndexOf('d');
            if (end < 0)
                end = word.Length;
            System.Text.StringBuilder? rest = null;
            var start = 0;
            for (var index = 1; index < end; index++)
            {
                switch (word[index])
                {
                    case '-':
                        _negations++;
                        break;
                    case 'o':
                        _overwrite = _negations == 0 ? _overwrite + 1 : Math.Max(0, _overwrite - _negations);
                        _negations = 0;
                        break;
                    case 'B':
                        _backup = _negations == 0;
                        _negations = 0;
                        break;
                    case 'n':
                        _skip = _negations == 0;
                        _negations = 0;
                        break;
                    case 'x':
                        // Pre-archive -x is extraction, already the default.
                        break;
                    default:
                        if (_negations > 0)
                            return false;
                        continue;
                }
                rest ??= new System.Text.StringBuilder(word.Length);
                rest.Append(word, start, index - start);
                start = index + 1;
            }
            if (_negations != 0 && end != word.Length)
                return false;
            if (rest != null)
            {
                rest.Append(word, start, word.Length - start);
                remaining = rest.Length > 1 ? rest.ToString() : null;
            }
            return true;
        }
    }
}
