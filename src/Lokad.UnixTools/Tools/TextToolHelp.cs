using Lokad.Cli;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

/// <summary>Writes one tool's help text.</summary>
internal sealed class TextToolHelp(ReadOnlyMemory<byte> message, FileDescriptor standardOutput, int failureExitCode) : IShellTool
{
    /// <summary>Generates help from argument metadata with LF line endings.</summary>
    public static TextToolHelp FromArguments<TArgs>(string commandName, FileDescriptor standardOutput, int failureExitCode)
        where TArgs : ICliParsed<TArgs>
        => FromArgumentsWithNotes<TArgs>(commandName, string.Empty, standardOutput, failureExitCode);

    /// <summary>Appends command-specific syntax and behavior notes to generated argument help.</summary>
    public static TextToolHelp FromArgumentsWithNotes<TArgs>(
        string commandName, string notes, FileDescriptor standardOutput, int failureExitCode)
        where TArgs : ICliParsed<TArgs>
    {
        var documentation = Parser.Document<TArgs>(commandName).Replace(Environment.NewLine, "\n", StringComparison.Ordinal);
        return new TextToolHelp(Utf8Text.EncodeLine(notes.Length == 0 ? documentation : documentation + "\n\n" + notes),
            standardOutput, failureExitCode);
    }

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        return (await host.WriteAsync(standardOutput, message, cancellationToken).ConfigureAwait(false)).IsError ? failureExitCode : 0;
    }
}
