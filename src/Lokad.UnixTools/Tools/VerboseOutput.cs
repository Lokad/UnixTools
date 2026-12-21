using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

/// <summary>Publish individual operation reports and stop further effects on terminal output.</summary>
internal sealed class VerboseOutput(IShellHost host, string command, FileDescriptor output,
    ShellDiagnosticWriter diagnostics, bool enabled)
{
    private DescriptorWriteResult _result = DescriptorWriteResult.Open;
    public bool Enabled => enabled;
    public bool CanContinue => !enabled || _result.CanAcceptMore && diagnostics.CanWriteTo(output);
    public bool Failed => _result.IsError;

    public async ValueTask WriteLineAsync(string message, CancellationToken token)
    {
        if (!enabled || !CanContinue)
            return;
        _result = await host.WriteAsync(output, Utf8Text.EncodeLine(message), token).ConfigureAwait(false);
        diagnostics.Observe(output, _result);
        if (_result.IsError)
            await diagnostics.ReportOutputFailureAsync(command, output, _result, token).ConfigureAwait(false);
    }
}
