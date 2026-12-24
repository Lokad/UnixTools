using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Lokad.UnixTools.Benchmarks.Tests")]

namespace Lokad.UnixTools.Benchmarks;

internal enum Input
{
    Events, Compressed, Join, Columns, Services, SortedServices, Requests, Equal, LastEdit, SparseEdits,
    Keys, Parts, Pending, SourceTree, Wide, Usage, Reports, Archive, Selection
}
internal enum OutputStorage { Cas, Tmpfs }
internal enum Output { Text, Files, Gzip, Tar }

internal abstract record Command
{
    internal string Display => this switch
    {
        Pipeline pipeline => pipeline.Script,
        Tool tool => string.Join(' ', tool.Arguments.Prepend(tool.Name).Select(Quote)),
        _ => throw new InvalidOperationException()
    };

    private static string Quote(string word) =>
        word.Any(c => char.IsWhiteSpace(c) || "|*".Contains(c)) ? $"'{word}'" : word;

    internal sealed record Tool(string Name, params string[] Arguments) : Command;
    internal sealed record Pipeline(string Script) : Command;
}

internal sealed record Workload(string Id, Input Input, Command Command, Output Output, int ExitCode)
{
    internal Workload(string id, Input input, Command command) : this(id, input, command, Output.Text, 0) { }
    internal Workload(string id, Command command) : this(id, Input.Events, command, Output.Text, 0) { }
}

internal static class Catalog
{
    // Copies and renames reuse existing content in the host tree.
    internal static bool WritesFileContents(Workload job) => job.Id is "split" or "archive" or "extract-selected";

    internal static bool IsPilot(Workload job) => job.Id is
        "rows" or "recent" or "error-count" or "error-rows" or "error-sed" or "regexp" or "rg-count" or
        "project" or "project-count" or "transfer-count" or "error-summary" or "top-services" or "compressed";

    internal static IReadOnlyList<Workload> Jobs { get; } =
    [
        new("rows", new Command.Tool("wc", "-l", "events.tsv")),
        new("recent", new Command.Tool("tail", "-n", "100", "events.tsv")),
        new("error-count", new Command.Tool("grep", "-Fc", "ERROR", "events.tsv")),
        new("error-rows", new Command.Tool("grep", "-F", "ERROR", "events.tsv")),
        new("error-sed", new Command.Tool("sed", "-n", "/ERROR/p", "events.tsv")),
        new("regexp", new Command.Tool("grep", "-Ec", "ERROR|WARN", "events.tsv")),
        new("rg-count", new Command.Tool("rg", "-Fc", "ERROR", "events.tsv")),
        new("context", new Command.Tool("grep", "-F", "-C2", "ERROR", "events.tsv")),
        new("project", new Command.Tool("cut", "-f3,5", "events.tsv")),
        new("project-count", new Command.Pipeline("cut -f3,5 events.tsv | wc -l")),
        new("rewrite", new Command.Tool("sed", "s/WARN/WARNING/g", "events.tsv")),
        new("numeric-sort", new Command.Tool("sort", "-k5,5n", "events.tsv")),
        new("join", Input.Join, new Command.Tool("join", "by-service.txt", "owners.txt")),
        new("paste", Input.Columns, new Command.Tool("paste", "services.txt", "durations.txt")),
        new("services", new Command.Tool("cut", "-f3", "events.tsv")),
        new("service-sort", Input.Services, new Command.Tool("sort", "services.txt")),
        new("service-counts", Input.SortedServices, new Command.Tool("uniq", "-c", "services.sorted")),
        new("distinct", Input.Requests, new Command.Tool("sort", "-u", "requests.txt")),
        new("error-summary", new Command.Pipeline(
            "grep -F ERROR events.tsv | cut -f3 | sort | uniq -c | sort -nr | head -10")),
        new("top-services", new Command.Pipeline("cut -f3 events.tsv | sort | uniq -c | sort -nr | head -10")),
        new("discover", Input.SourceTree, new Command.Pipeline("find src -type f -name '*.cs' -print0 | sort -z")),
        new("search-tree", Input.SourceTree, new Command.Tool("rg", "-n", "-F", "--sort=path", "-g", "*.cs", "TODO", "src")),
        new("list-tree", Input.SourceTree, new Command.Pipeline("rg --files src | sort")),
        new("list-wide", Input.Wide, new Command.Tool("ls", "-1", "exports")),
        new("usage", Input.Usage, new Command.Tool("du", "-bc", "--files0-from=paths.nul")),
        new("equal", Input.Equal, new Command.Tool("cmp", "-s", "old.tsv", "same.tsv")),
        new("late-change", Input.LastEdit, new Command.Tool("cmp", "-s", "old.tsv", "last-edit.tsv"), Output.Text, 1),
        new("patch", Input.SparseEdits, new Command.Tool("diff", "-u", "-L", "old", "-L", "new", "old.tsv", "new.tsv"), Output.Text, 1),
        new("added", Input.Keys, new Command.Tool("comm", "-13", "old.keys", "new.keys")),
        new("compress", Input.Events, new Command.Tool("gzip", "-c", "events.tsv"), Output.Gzip, 0),
        new("archive", Input.Reports, new Command.Tool("tar", "--sort=name", "-cf", "bundle.tar", "reports"), Output.Tar, 0),
        new("members", Input.Archive, new Command.Tool("tar", "-tf", "input.tar")),
        new("extract-selected", Input.Selection, new Command.Tool("tar", "-xf", "input.tar", "--no-recursion", "-T", "selected.txt"), Output.Files, 0),
        new("compressed", Input.Compressed, new Command.Pipeline("gzip -dc events.tsv.gz | wc -l"), Output.Text, 0),
        new("transfer-count", new Command.Pipeline("cat events.tsv | wc -l")),
        new("concatenate", Input.Parts, new Command.Tool("cat", "part-1.tsv", "part-2.tsv", "part-3.tsv")),
        new("split", Input.Events, new Command.Tool("split", "-l", "10000", "events.tsv", "batch-"), Output.Files, 0),
        new("move", Input.Pending, new Command.Tool("mv", "pending.tsv", "complete.tsv"), Output.Files, 0),
        new("copy-tree", Input.Reports, new Command.Tool("cp", "-R", "reports", "snapshot"), Output.Files, 0),
        new("copy", Input.Events, new Command.Tool("cp", "events.tsv", "copy.tsv"), Output.Files, 0)
    ];
}
