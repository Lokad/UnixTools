using System.Collections.Frozen;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools;

/// <summary>Immutable command factories for a host to register.</summary>
public sealed class UnixToolRegistry
{
    private UnixToolRegistry(Dictionary<string, Func<CommandInvocation, IShellTool>> factories)
    {
        Factories = factories.ToFrozenDictionary(StringComparer.Ordinal);
    }

    /// <summary>All commands with default options.</summary>
    public static UnixToolRegistry All { get; } = CreateAll(UnixToolOptions.Default);

    /// <summary>Factories keyed by bare, case-sensitive command name.</summary>
    public IReadOnlyDictionary<string, Func<CommandInvocation, IShellTool>> Factories { get; }

    /// <summary>All commands with application-supplied options.</summary>
    public static UnixToolRegistry CreateAll(UnixToolOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var factories = new Dictionary<string, Func<CommandInvocation, IShellTool>>(StringComparer.Ordinal);
        Add("basename", static invocation => Basename.TryParse(invocation));
        Add("cat", static invocation => Cat.TryParse(invocation));
        Add("chmod", static invocation => Chmod.TryParse(invocation));
        Add("cmp", static invocation => Cmp.TryParse(invocation));
        Add("column", static invocation => Column.TryParse(invocation));
        Add("comm", static invocation => Comm.TryParse(invocation));
        Add("cp", static invocation => Cp.TryParse(invocation));
        Add("cut", static invocation => Cut.TryParse(invocation));
        Add("date", static invocation => Date.TryParse(invocation, TimeProvider.System));
        Add("diff", invocation => Diff.TryParse(invocation, options.RegexEngine, options.RegexTextMode));
        Add("dirname", static invocation => Dirname.TryParse(invocation));
        Add("du", static invocation => Du.TryParse(invocation));
        Add("echo", static invocation => Echo.TryParse(invocation));
        Add("expr", invocation => Expr.TryParse(invocation, options.RegexEngine, options.RegexTextMode));
        Add("file", invocation => FileInspection.TryParse(invocation, options));
        Add("find", invocation => Find.TryParse(invocation, options.RegexEngine, options.RegexTextMode));
        Add("fold", static invocation => Fold.TryParse(invocation));
        Add("grep", invocation => Grep.TryParse(invocation, options));
        Add("gunzip", static invocation => Gzip.TryParse(invocation));
        Add("gzip", static invocation => Gzip.TryParse(invocation));
        Add("head", static invocation => Head.TryParse(invocation));
        Add("iconv", static invocation => Iconv.TryParse(invocation));
        Add("join", static invocation => Join.TryParse(invocation));
        Add("ls", static invocation => Ls.TryParse(invocation));
        Add("mkdir", static invocation => Mkdir.TryParse(invocation));
        Add("mv", static invocation => Mv.TryParse(invocation));
        Add("nl", invocation => Nl.TryParse(invocation, options.RegexEngine, options.RegexTextMode));
        Add("paste", static invocation => Paste.TryParse(invocation));
        Add("printf", static invocation => Printf.TryParse(invocation));
        Add("readlink", static invocation => Readlink.TryParse(invocation));
        Add("rg", invocation => Tools.Rg.Rg.TryParse(invocation, options));
        Add("rm", static invocation => Rm.TryParse(invocation));
        Add("rmdir", static invocation => Rmdir.TryParse(invocation));
        Add("sdiff", invocation => Sdiff.TryParse(invocation, options.RegexEngine, options.RegexTextMode));
        Add("sed", invocation => Sed.TryParse(invocation, options.RegexEngine, options.RegexTextMode));
        Add("seq", static invocation => Seq.TryParse(invocation));
        Add("sort", static invocation => Sort.TryParse(invocation));
        Add("split", static invocation => Split.TryParse(invocation));
        Add("stat", static invocation => Stat.TryParse(invocation));
        Add("tail", static invocation => Tail.TryParse(invocation));
        Add("tar", invocation => Tar.TryParse(invocation, options));
        Add("tee", static invocation => Tee.TryParse(invocation));
        Add("tr", static invocation => Tr.TryParse(invocation));
        Add("tree", static invocation => Tools.Tree.TryParse(invocation));
        Add("uniq", static invocation => Uniq.TryParse(invocation));
        Add("unzip", static invocation => Unzip.TryParse(invocation));
        Add("wc", static invocation => Wc.TryParse(invocation));
        Add("which", static invocation => Which.TryParse(invocation));
        Add("xargs", static invocation => Xargs.TryParse(invocation));
        Add("zip", invocation => Zip.TryParse(invocation, options));
        Add("zipinfo", static invocation => Zipinfo.TryParse(invocation));
        return new UnixToolRegistry(factories);

        void Add(string name, Func<CommandInvocation, IShellTool?> parse)
        {
            factories.Add(name, invocation => parse(invocation)
                ?? throw new ArgumentException($"The '{name}' factory does not accept '{invocation.CommandName}'.", nameof(invocation)));
        }
    }

    /// <summary>Returns the requested names; aliases are selected individually.</summary>
    /// <exception cref="ArgumentException">A name is unknown or repeated.</exception>
    public UnixToolRegistry Select(params string[] names)
    {
        var selected = new Dictionary<string, Func<CommandInvocation, IShellTool>>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            if (!Factories.TryGetValue(name, out var factory))
                throw new ArgumentException($"Unknown command '{name}'.", nameof(names));
            selected.Add(name, factory);
        }
        return new UnixToolRegistry(selected);
    }
}
