using Lokad.Cli;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

internal enum TransferKind { Copy, Move }

internal enum TransferUpdate { All, Older, None, NoneFail }

internal enum CopyLinks { Default, Physical, Roots, Logical }

internal enum BackupMode { Simple, Existing, Numbered, FirstFree }

internal readonly record struct BackupOptions(BackupMode Mode, string Suffix);

internal readonly record struct TransferPolicy(TransferUpdate Update, CopyLinks Links, BackupOptions? Backup, bool Interactive);

internal static class TransferOptions
{
    // GNU accepts a unique value prefix, with exact matches taking priority
    // (notably "none" alongside "none-fail"). Option names stay exact.
    private static string? ResolveValue(string value, ReadOnlySpan<string> choices, out string problem)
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

    private enum Overwrite { Replace, Skip, Prompt }

    // -n overrides update modes. Only mv treats a later -f as cancelling -n or -i.
    internal static bool TryRead(CommandInvocation invocation, TokenizedArguments tokens, TransferKind kind, out TransferPolicy policy,
        out TokenizedArguments arguments, out string error)
    {
        var overwrite = Overwrite.Replace;
        var parsed = new List<ITokenizedArguments>();
        var update = TransferUpdate.All;
        var links = CopyLinks.Default;
        var backup = false;
        string? control = null;
        string? suffix = null;
        error = string.Empty;
        while (tokens.Shift() is { } token)
        {
            parsed.Add(token);
            switch (token)
            {
                case ShortArgSet flags:
                    foreach (var flag in flags.Options)
                    {
                        if (kind == TransferKind.Copy)
                            links = flag switch
                            {
                                'P' => CopyLinks.Physical,
                                'H' => CopyLinks.Roots,
                                'L' => CopyLinks.Logical,
                                _ => links
                            };
                        if (flag == 'b')
                            backup = true;
                        else if (flag == 'i')
                            overwrite = Overwrite.Prompt;
                        else if (flag == 'n')
                            overwrite = Overwrite.Skip;
                        else if (flag == 'f' && kind == TransferKind.Move)
                            overwrite = Overwrite.Replace;
                        else if (flag == 'u')
                            update = TransferUpdate.Older;
                    }
                    break;
                case LongArg { Name: "backup" }: backup = true; break;
                case LongArgWithValue { Name: "backup" } value: backup = true; control = value.Value; break;
                case ShortArgWithValue { Name: 'S' } value: backup = true; suffix = value.Value; break;
                case LongArgWithValue { Name: "suffix" } value: backup = true; suffix = value.Value; break;
                case LongArg { Name: "dereference" }: links = CopyLinks.Logical; break;
                case LongArg { Name: "no-dereference" }: links = CopyLinks.Physical; break;
                case LongArg { Name: "interactive" }: overwrite = Overwrite.Prompt; break;
                case LongArg { Name: "no-clobber" }: overwrite = Overwrite.Skip; break;
                case LongArg { Name: "force" } when kind == TransferKind.Move: overwrite = Overwrite.Replace; break;
                case LongArg { Name: "update" }: update = TransferUpdate.Older; break;
                case LongArgWithValue { Name: "update" } option:
                    switch (ResolveValue(option.Value, ["all", "older", "none", "none-fail"], out var issue))
                    {
                        case "all": update = TransferUpdate.All; break;
                        case "older": update = TransferUpdate.Older; break;
                        case "none": update = TransferUpdate.None; break;
                        case "none-fail": update = TransferUpdate.NoneFail; break;
                        default: error = $"{issue} argument '{option.Value}' for '--update'"; break;
                    }
                    break;
                case LongArgWithValue { Name: not "target-directory" } option:
                    error = $"option '--{option.Name}' does not accept a value";
                    break;
            }
            if (error.Length != 0)
                break;
        }
        arguments = new TokenizedArguments(parsed);
        if (overwrite == Overwrite.Skip)
            update = TransferUpdate.None;
        BackupOptions? options = null;
        if (backup && error.Length == 0)
        {
            if (update is TransferUpdate.None or TransferUpdate.NoneFail)
                error = "cannot combine --backup with no-clobber";
            else
                options = ReadBackup(invocation, control, suffix, out error);
        }
        policy = new TransferPolicy(update, links, options, overwrite == Overwrite.Prompt && update is TransferUpdate.All or TransferUpdate.Older);
        return error.Length == 0;
    }

    internal static BackupOptions? ReadBackup(CommandInvocation invocation, string? control, string? suffix, out string error)
    {
        error = string.Empty;
        BackupOptions? options = null;
        foreach (var variable in invocation.Environment)
        {
            var version = control == null && variable.Name == "VERSION_CONTROL";
            if (!version && (suffix != null || variable.Name != "SIMPLE_BACKUP_SUFFIX"))
                continue;
            if (!invocation.TryDecodeArgument(variable.Value, out var text, out var decodeError))
            {
                error = Utf8Text.Decode(decodeError).TrimEnd();
                break;
            }
            if (version)
                control = text;
            else
                suffix = text;
        }
        if (string.IsNullOrEmpty(suffix) || suffix.Contains('/'))
            suffix = "~";
        var choice = ResolveValue(string.IsNullOrEmpty(control) ? "existing" : control,
            ["none", "off", "simple", "never", "numbered", "t", "existing", "nil"], out var problem);
        switch (choice)
        {
            case "none" or "off": break;
            case "simple" or "never": options = new(BackupMode.Simple, suffix); break;
            case "numbered" or "t": options = new(BackupMode.Numbered, suffix); break;
            case "existing" or "nil": options = new(BackupMode.Existing, suffix); break;
            default: error = $"{problem} argument '{control}' for '--backup'"; break;
        }
        return options;
    }
}

/// <summary>The destination may be inferred, explicitly a directory (-t), or the exact target (-T).</summary>
internal enum TargetMode { Infer, Directory, Exact }

internal readonly record struct TransferOperands(
    IReadOnlyList<ResolvedPath> Sources, ResolvedPath Target, TargetMode Mode)
{
    internal static ResolvedPath StripTrailingSlashes(ResolvedPath operand)
    {
        if (!operand.Display.Span.EndsWith("/"u8))
            return operand;
        var length = operand.Display.Span.TrimEnd((byte)'/').Length;
        if (length == 0)
            return operand;
        var raw = RawShellPath.Parse(operand.Lookup.Path.TrimEnd('/'));
        return new ResolvedPath(operand.Display[..length], operand.Absolute,
            new FilePathLookup(raw, ShellPath.Root, operand.Lookup.LinkFollowing));
    }

    internal static bool TryResolve(
        IReadOnlyList<RawShellPath> paths, IReadOnlyList<RawShellPath> targets, bool exact, bool parents,
        ShellPath currentDirectory, out TransferOperands operands, out string error)
    {
        operands = default;
        if (targets.Count > 1)
            error = "multiple target directories specified";
        else if (targets.Count > 0 && exact)
            error = "cannot combine --target-directory and --no-target-directory";
        else if (paths.Count == 0)
            error = "missing file operand";
        else if (targets.Count == 0 && paths.Count == 1)
            error = $"missing destination file operand after {paths[0].Raw}";
        else if (exact && paths.Count > 2)
            error = $"extra operand '{paths[2].Raw}'";
        else if (parents && exact)
            error = "with --parents, the destination must be a directory";
        else
        {
            var sources = new ResolvedPath[targets.Count == 0 ? paths.Count - 1 : paths.Count];
            for (var index = 0; index < sources.Length; index++)
                sources[index] = PathResolution.ResolveReadArgument(paths[index].Raw, currentDirectory);
            var target = targets.Count == 0 ? paths[^1] : targets[0];
            var mode = exact ? TargetMode.Exact :
                targets.Count > 0 || sources.Length > 1 || parents ? TargetMode.Directory : TargetMode.Infer;
            operands = new TransferOperands(sources, PathResolution.ResolveReadArgument(target.Raw, currentDirectory), mode);
            error = string.Empty;
            return true;
        }
        return false;
    }
}
