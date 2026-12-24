using System;
using System.Globalization;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

/// <summary>Shared names-only and detailed listings over the bounded ZIP reader.</summary>
internal sealed class ZipArchiveListing(
    ZipinfoListingOptions args, FileDescriptor standardOutput,
    string? zipinfoCommand, UnzipConversion lowercase)
{
    public async Task<int> ListAsync(
        ZipArchive archive, ZipArchiveInput input,
        ShellDiagnosticWriter diagnostics, ResolvedPath? archivePath, CancellationToken ct)
    {
        await using var output = diagnostics.CreateOutputStream(standardOutput, ct);
        // Only zipinfo-style listings diagnose individual missing patterns.
        // They may also be invoked as unzip -Z, with that command name.
        var unzip = zipinfoCommand == null;
        var detailed = args.Format == ZipinfoFormat.Long;
        if (args.ShowHeader)
        {
            await WriteAsync($"Archive:  {(archivePath is { } path ? Utf8Text.Decode(path.Display) : "-")}\n").ConfigureAwait(false);
            if (!unzip)
                await WriteAsync(FormattableString.Invariant(
                    $"Zip file size: {input.Stream.Length} bytes, number of entries: {archive.Entries.Count}\n")).ConfigureAwait(false);
        }
        if (args.Format != ZipinfoFormat.NamesOnly
            && (args.Comment || args.Format == ZipinfoFormat.Verbose) && archive.Comment.Length > 0)
            await WriteAsync(archive.Comment + (archive.Comment.EndsWith('\n') ? "" : "\n")).ConfigureAwait(false);

        if (unzip && args.ShowTotals)
        {
            var title = detailed ? " Length   Method    Size  Cmpr    Date    Time   CRC-32   Name"
                : "  Length      Date    Time    Name";
            var rule = detailed ? "--------  ------  ------- ---- ---------- ----- --------  ----"
                : "---------  ---------- -----   ----";
            await WriteAsync(lowercase == UnzipConversion.None ? $"{title}\n{rule}\n"
                : $"{title} (\"^\" ==> case\n{rule}   conversion)\n").ConfigureAwait(false);
        }

        var count = 0;
        var selection = new ZipMemberSelection(args.Paths, args.ExcludedPaths, args.IgnoreCase, ct);
        // Decimal totals cannot overflow when summing up to 10,000 Int64 entry sizes.
        decimal uncompressed = 0, compressed = 0;
        for (var index = 0; index < archive.Entries.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var entry = archive.Entries[index];
            var metadata = input.Entries[index];
            var name = Unzip.MemberName(entry.FullName, metadata, lowercase, out var converted);
            if (!selection.Select(name, ct))
                continue;

            count++;
            // Traditional ZIP encryption includes a 12-byte header in each compressed size.
            var size = entry.CompressedLength - (entry.IsEncrypted && metadata.CompressionMethod != 99 ? 12 : 0);
            if (args.ShowTotals)
            {
                uncompressed += entry.Length;
                compressed += size;
            }
            if (unzip)
            {
                var marker = converted ? '^' : ' ';
                var date = entry.LastWriteTime.ToString("MM-dd-yyyy HH:mm", CultureInfo.InvariantCulture);
                var row = detailed
                    ? FormattableString.Invariant($"{entry.Length,8}  {UnzipMethod(metadata),-6}  {size,7} {FormatPercent(entry.Length, size, "0"),3}% {date} {entry.Crc32:x8} {marker}{name}\n")
                    : FormattableString.Invariant($"{entry.Length,9}  {date}  {marker}{name}\n");
                await WriteAsync(row).ConfigureAwait(false);
                continue;
            }
            if (args.Format == ZipinfoFormat.Summary)
                continue;
            if (args.Format is ZipinfoFormat.NamesOnly or ZipinfoFormat.Names)
            {
                await WriteAsync(entry.FullName + "\n").ConfigureAwait(false);
                continue;
            }

            var permissions = FormatPermissions(entry);
            var timestamp = entry.LastWriteTime.ToString(args.DecimalTime ? "yyMMdd.HHmmss" : "dd-MMM-yy HH:mm", CultureInfo.InvariantCulture);
            var method = FormatMethod(metadata);
            var version = FormattableString.Invariant($"{metadata.VersionMadeBy / 10}.{metadata.VersionMadeBy % 10}");
            var origin = metadata.HostSystem switch
            {
                0 => "fat", 3 => "unx", 6 => "hpf", 7 => "mac", 10 => "ntf", 19 => "osx",
                _ => metadata.HostSystem.ToString(CultureInfo.InvariantCulture)
            };
            if (args.Format == ZipinfoFormat.Verbose)
            {
                await WriteAsync(FormattableString.Invariant($"\nCentral directory entry #{index + 1}:\n\n  {entry.FullName}\n\n"))
                    .ConfigureAwait(false);
                await WriteAsync(FormattableString.Invariant($"""
                      file system or operating system of origin:      {origin}
                      version of encoding software:                   {version}
                      minimum software version required to extract:   {metadata.VersionRequired / 10}.{metadata.VersionRequired % 10}
                      compression method:                             {method}
                      file security status:                           {(entry.IsEncrypted ? "encrypted" : "not encrypted")}
                      extended local header:                          {((metadata.Flags & 8) != 0 ? "yes" : "no")}
                      file last modified on (DOS date/time):           {timestamp}
                      32-bit CRC value (hex):                          {entry.Crc32:x8}
                      compressed size:                                {entry.CompressedLength} bytes
                      uncompressed size:                              {entry.Length} bytes
                      length of extra field:                          {metadata.ExtraFieldBytes} bytes
                      file attributes:                                {permissions} ({(uint)entry.ExternalAttributes:x8} hex)
                    """) + "\n").ConfigureAwait(false);
                if (entry.Comment.Length > 0)
                    await WriteAsync("  file comment:\n" + entry.Comment + "\n").ConfigureAwait(false);
            }
            else
            {
                var type = (metadata.InternalAttributes & 1) != 0 ? 't' : 'b';
                if (entry.IsEncrypted) type = char.ToUpperInvariant(type);
                var extra = (metadata.ExtraFieldBytes > 0, (metadata.Flags & 8) != 0) switch
                {
                    (true, true) => 'X', (true, false) => 'x', (false, true) => 'l', _ => '-'
                };
                var compression = args.Format switch
                {
                    ZipinfoFormat.Medium => " " + FormatPercent(entry.Length, entry.CompressedLength, "0") + "%",
                    ZipinfoFormat.Long => entry.CompressedLength.ToString(CultureInfo.InvariantCulture).PadLeft(9),
                    _ => ""
                };
                await WriteAsync(FormattableString.Invariant(
                    $"{permissions,-10} {version,3} {origin,3} {entry.Length,8} {type}{extra}{compression} {method} {timestamp} {entry.FullName}\n"))
                    .ConfigureAwait(false);
            }
        }
        if (unzip && args.ShowTotals)
        {
            var files = count == 1 ? "1 file" : FormattableString.Invariant($"{count} files");
            var totals = detailed
                ? FormattableString.Invariant($"--------          -------  ---                            -------\n{uncompressed,8}          {compressed,7} {FormatPercent(uncompressed, compressed, "0"),3}%                            {files}\n")
                : FormattableString.Invariant($"---------                     -------\n{uncompressed,9}                     {files}\n");
            await WriteAsync(totals).ConfigureAwait(false);
        }
        else if (args.ShowTotals)
            await WriteAsync(FormattableString.Invariant(
                $"{count} {(count == 1 ? "file" : "files")}, {uncompressed} bytes uncompressed, {compressed} bytes compressed:  {FormatPercent(uncompressed, compressed, "0.0")}%\n"))
                .ConfigureAwait(false);
        if (zipinfoCommand is { } command)
            await selection.ReportMissingAsync(command, diagnostics, ct).ConfigureAwait(false);
        return (args.Paths.Count != 0 || args.ExcludedPaths.Count != 0) && count == 0 ? 11 : 0;

        async ValueTask WriteAsync(string text) =>
            await output.WriteAsync(Utf8Text.Encode(text), ct).ConfigureAwait(false);

        static string FormatPermissions(ZipArchiveEntry entry)
        {
            // PermissionFormatting describes the host's effective access; ZIPs store
            // separate owner/group/other mode bits, which must be preserved here.
            var mode = (uint)entry.ExternalAttributes >> 16;
            var directory = entry.FullName.EndsWith('/');
            if (mode == 0)
            {
                var attributes = (uint)entry.ExternalAttributes;
                return $"{(directory ? 'd' : '-')}r{((attributes & 1) == 0 ? 'w' : '-')}"
                    + $"-{((attributes & 32) != 0 ? 'a' : '-')}{((attributes & 2) != 0 ? 'h' : '-')}{((attributes & 4) != 0 ? 's' : '-')}";
            }
            var type = (mode & 0xf000) switch
            {
                0x4000 => 'd', 0xa000 => 'l', 0x1000 => 'p', 0x2000 => 'c',
                0x6000 => 'b', 0xc000 => 's', _ => directory ? 'd' : '-'
            };
            return ArchivePermissions.Format(type, mode);
        }

        static string UnzipMethod(ZipEntryMetadata metadata) => metadata.CompressionMethod switch
        {
            0 => "Stored", 1 => "Shrunk", >= 2 and <= 5 => $"Reduc{metadata.CompressionMethod - 1}",
            6 => "Implod", 8 => "Defl:" + "NXFS"[(metadata.Flags >> 1) & 3],
            9 => "Def64N", 12 => "BZip2", 14 => "LZMA", 98 => "PPMd", _ => $"Unk:{metadata.CompressionMethod:D3}"
        };

        static string FormatMethod(ZipEntryMetadata metadata) => metadata.CompressionMethod switch
        {
            0 => "stor", 1 => "shrk", >= 2 and <= 5 => $"re:{metadata.CompressionMethod - 1}",
            6 => "impl", 8 => "def" + "NXFS"[(metadata.Flags >> 1) & 3],
            9 => "d64" + "NXFS"[(metadata.Flags >> 1) & 3], 12 => "bzp2", 14 => "lzma",
            93 => "zstd", 98 => "ppmd", 99 => "aes", _ => $"method-{metadata.CompressionMethod}"
        };
    }

    private static string FormatPercent(decimal length, decimal compressed, string format) =>
        (length == 0 ? 0 : 100 * (length - compressed) / length).ToString(format, CultureInfo.InvariantCulture);
}
