using System.Text;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Tools;

/// <summary>Resolves labels across all script sources before the first input is opened.</summary>
internal sealed class SedProgramBuilder(IMemoryBudget memory, SedInvocation invocation)
{
    internal IMemoryBudget Memory { get; } = memory;
    private readonly List<SedCommand?> _slots = [];
    private readonly Dictionary<string, int> _labels = new(StringComparer.Ordinal);
    private readonly List<PendingBranch> _branches = [];

    private readonly record struct PendingBranch(int Index, SedSelector Selector, SedBranch Condition, string Label);

    internal bool TryFile(string argument, out ResolvedPath path, out SedScriptError error)
    {
        path = default;
        if (invocation.Sandbox)
        {
            error = SedScriptError.Syntax("sed: file commands disabled in sandbox mode\n"u8.ToArray());
            return false;
        }
        var name = argument.TrimStart(' ', '\t');
        Memory.Reserve(128L + 16L * (name.Length + invocation.Directory.Path.Length));
        var bytes = ShellValue.FromBytes(Encoding.Latin1.GetBytes(name));
        if (name.Length == 0 || !bytes.TryGetUtf8Text(out var text)
            || !PathResolution.TryResolveArgument(text, invocation.Directory, out path))
        {
            error = SedScriptError.Syntax("sed: missing or invalid filename\n"u8.ToArray());
            return false;
        }
        error = default;
        return true;
    }

    internal void Add(SedCommand command) => _slots.Add(command);

    internal void DefineLabel(string name) => _labels[name] = _slots.Count;

    internal int BeginGroup()
    {
        _slots.Add(null);
        return _slots.Count - 1;
    }

    internal void EndGroup(int index, SedSelector selector) =>
        _slots[index] = new SedCommand.Group(selector, _slots.Count);

    internal void Branch(SedSelector selector, SedBranch condition, string label)
    {
        _branches.Add(new PendingBranch(_slots.Count, selector, condition, label));
        _slots.Add(null);
    }

    internal ReadOnlyMemory<byte> ResolveInto(List<SedCommand> commands, CancellationToken token)
    {
        foreach (var branch in _branches)
        {
            token.ThrowIfCancellationRequested();
            var target = _slots.Count;
            if (branch.Label.Length > 0 && !_labels.TryGetValue(branch.Label, out target))
                return Encoding.Latin1.GetBytes($"sed: undefined label: {branch.Label}\n");
            _slots[branch.Index] = new SedCommand.Jump(branch.Selector, branch.Condition, target);
        }

        commands.EnsureCapacity(_slots.Count);
        foreach (var command in _slots)
            commands.Add(command ?? throw new InvalidOperationException("Unresolved sed command."));
        return default;
    }
}
