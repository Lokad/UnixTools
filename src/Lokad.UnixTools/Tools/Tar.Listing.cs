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

    private readonly record struct Listing(Detail Detail, ListingStyle Style, bool NumericOwner)
    {
        public string FormatName(string name)
        {
            if (Style == ListingStyle.Literal || Style == ListingStyle.EscapeControls &&
                !name.Contains('\\') && !name.AsSpan().ContainsAnyInRange('\0', '\u001f') &&
                !name.AsSpan().ContainsAnyInRange('\u007f', '\u009f'))
                return name;
            return Utf8Text.Decode(UnixPathFormatting.ListingName(Utf8Text.Encode(name), Style, hideControls: false));
        }
    }

    private async ValueTask<DescriptorWriteResult> ReportEntryAsync(
        IShellHost host, ShellDiagnosticWriter diagnostics, TarEntry entry, CancellationToken token)
    {
        if (_listing.Detail == Detail.Silent)
            return DescriptorWriteResult.Open;
        var line = _listing.Detail == Detail.Name ? _listing.FormatName(entry.Name) + "\n" : Describe(entry);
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
        var user = !_listing.NumericOwner && posix?.UserName is { Length: > 0 } owner ? owner : entry.Uid.ToString(CultureInfo.InvariantCulture);
        var group = !_listing.NumericOwner && posix?.GroupName is { Length: > 0 } name ? name : entry.Gid.ToString(CultureInfo.InvariantCulture);
        var size = type is 'b' or 'c' && posix != null
            ? FormattableString.Invariant($"{posix.DeviceMajor},{posix.DeviceMinor}")
            : entry.Length.ToString(CultureInfo.InvariantCulture);
        var padding = new string(' ', Math.Max(1, 18 - user.Length - group.Length - size.Length));
        var link = type switch { 'l' => " -> " + _listing.FormatName(entry.LinkName), 'h' => " link to " + _listing.FormatName(entry.LinkName), _ => "" };
        var timestamp = entry.ModificationTime.UtcDateTime.ToString(
            _listing.Detail == Detail.FullTime ? "yyyy-MM-dd HH:mm:ss.FFFFFFF" : "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        return $"{mode} {user}/{group}{padding}{size} {timestamp} {_listing.FormatName(entry.Name)}{link}\n";
    }
}
