namespace Lokad.UnixTools.Tools;

/// <summary>Separate the option prefix from literal archive patterns before CLI tokenization.</summary>
internal sealed record ZipReadArguments(
    IReadOnlyList<string> Command,
    IReadOnlyList<string> Members,
    IReadOnlyList<string>? Exclusions)
{
    internal static ZipReadArguments Split(IReadOnlyList<string> words, bool unzip)
    {
        var command = new List<string>();
        var members = new List<string>();
        List<string>? exclusions = null;
        var hasDirectory = false;
        var literal = false;
        var hasArchive = false;
        for (var index = 0; index < words.Count; index++)
        {
            var word = words[index];
            if (!literal && word == "--" && exclusions == null)
            {
                literal = true;
                if (!hasArchive)
                    command.Add(word);
                continue;
            }

            if (!hasArchive)
            {
                command.Add(word);
                if (literal || word.Length < 2 || word[0] != '-')
                    hasArchive = true;
                else if (unzip)
                {
                    // -d is the only value option. Its argument can itself look like an option.
                    var directory = word[1] == '-' ? -1 : word.IndexOf('d');
                    if (directory >= 0 || word == "--directory" || word.StartsWith("--directory=", StringComparison.Ordinal))
                    {
                        hasDirectory = true;
                        if ((directory == word.Length - 1 || word == "--directory") && index + 1 < words.Count)
                            command.Add(words[++index]);
                    }
                }
                continue;
            }

            // Only the first -d can name a directory. Further occurrences after
            // ARCHIVE, including their apparent values, are member patterns.
            if (unzip && !literal && !hasDirectory && word.StartsWith("-d", StringComparison.Ordinal))
            {
                hasDirectory = true;
                command.Add(word);
                if (word == "-d" && index + 1 < words.Count)
                    command.Add(words[++index]);
            }
            else if (!literal && exclusions == null && word == "-x")
                exclusions = [];
            else
                (exclusions ?? members).Add(word);
        }

        return new ZipReadArguments(command, members, exclusions);
    }
}
