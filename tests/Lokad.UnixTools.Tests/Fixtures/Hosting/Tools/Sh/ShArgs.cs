using Lokad.Cli;

namespace Lokad.UnixTools.Tools;

[Arguments("Runs a hosted Lokad.UnixTools script.")]
public partial record ShArgs
{
    [Argument("Parse only; do not execute.", Short = 'n')]
    public bool NoExec { get; init; }

    [Argument("Accepted as a no-op for sh -lc compatibility.", Short = 'l')]
    public bool Login { get; init; }

    [Argument("Shell option. Only 'noexec' is supported.", Short = 'o')]
    public string[] ShellOptions { get; init; } = [];

    [Argument("Display help.", Long = "help")]
    public bool Help { get; init; }

    [Argument("Display version.", Long = "version")]
    public bool Version { get; init; }
}
