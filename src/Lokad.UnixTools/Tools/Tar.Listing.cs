using System;
using System.Formats.Tar;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

public sealed partial class Tar
{
    private enum Detail { Silent, Name, Verbose, FullTime }

    private async ValueTask<DescriptorWriteResult> ReportEntryAsync(
        IShellHost host, ShellDiagnosticWriter diagnostics, TarEntry entry, CancellationToken token)
    {
        if (_detail == Detail.Silent)
            return DescriptorWriteResult.Open;
        var line = _detail == Detail.Name ? entry.Name + "\n" : Describe(entry);
        if (_mode == Mode.Create ? _archive == null : _extraction.ToStdout)
            return await diagnostics.WriteAsync(line, token).ConfigureAwait(false);

        var result = await host.WriteAsync(_stdOut, Utf8Text.Encode(line), token).ConfigureAwait(false);
        if (!result.CanAcceptMore)
            await diagnostics.ReportOutputFailureAsync("tar", _stdOut, result, token).ConfigureAwait(false);
        return result;
    }

    private string Describe(TarEntry entry)
    {
        var type = entry.EntryType switch
        {
            TarEntryType.Directory => 'd',
            TarEntryType.SymbolicLink => 'l',
            TarEntryType.HardLink => 'h',
            TarEntryType.BlockDevice => 'b',
            TarEntryType.CharacterDevice => 'c',
            TarEntryType.Fifo => 'p',
            _ => '-'
        };
        var mode = ArchivePermissions.Format(type, (uint)entry.Mode);
        var posix = entry as PosixTarEntry;
        var user = posix?.UserName is { Length: > 0 } owner ? owner : entry.Uid.ToString(CultureInfo.InvariantCulture);
        var group = posix?.GroupName is { Length: > 0 } name ? name : entry.Gid.ToString(CultureInfo.InvariantCulture);
        var size = type is 'b' or 'c' && posix != null
            ? FormattableString.Invariant($"{posix.DeviceMajor},{posix.DeviceMinor}")
            : entry.Length.ToString(CultureInfo.InvariantCulture);
        var padding = new string(' ', Math.Max(1, 18 - user.Length - group.Length - size.Length));
        var link = type switch { 'l' => " -> " + entry.LinkName, 'h' => " link to " + entry.LinkName, _ => "" };
        var timestamp = entry.ModificationTime.UtcDateTime.ToString(
            _detail == Detail.FullTime ? "yyyy-MM-dd HH:mm:ss.FFFFFFF" : "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        return $"{mode} {user}/{group}{padding}{size} {timestamp} {entry.Name}{link}\n";
    }
}
