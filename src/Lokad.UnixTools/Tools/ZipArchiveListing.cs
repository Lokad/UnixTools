using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

internal enum ZipArchiveListingKind { Unzip, Zipinfo }

/// <summary>Shared names-only and detailed listings over the bounded ZIP reader.</summary>
internal sealed class ZipArchiveListing(
    ZipinfoListingOptions args, ReadOnlyMemory<byte> archiveName, FileDescriptor standardOutput,
    ZipArchiveListingKind kind, string command)
{
    public async Task<int> ListAsync(
        IShellHost host, ZipArchive archive, ZipArchiveInput input,
        ShellDiagnosticWriter diagnostics, CancellationToken ct)
    {
        await using var output = diagnostics.CreateOutputStream(standardOutput, ct);
        if (args.ShowHeader)
        {
            await WriteAsync($"Archive:  {Utf8Text.Decode(archiveName)}\n").ConfigureAwait(false);
            await WriteAsync(FormattableString.Invariant(
                $"Zip file size: {input.Stream.Length} bytes, number of entries: {archive.Entries.Count}\n")).ConfigureAwait(false);
        }
        if (args.Format != ZipinfoFormat.NamesOnly
            && (args.Comment || args.Format == ZipinfoFormat.Verbose) && archive.Comment.Length > 0)
            await WriteAsync(archive.Comment + (archive.Comment.EndsWith('\n') ? "" : "\n")).ConfigureAwait(false);

        var count = 0;
        var includedFilters = PrepareFilters(args.Paths);
        var excludedFilters = PrepareFilters(args.ExcludedPaths);
        var matchedFilters = new bool[includedFilters.Count];
        // One allowance covers all entries, include filters, and exclusion filters.
        var remainingMatchSteps = 1_000_000L;
        // Decimal totals cannot overflow when summing up to 10,000 Int64 entry sizes.
        decimal uncompressed = 0, compressed = 0;
        for (var index = 0; index < archive.Entries.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var entry = archive.Entries[index];
            if (kind == ZipArchiveListingKind.Unzip)
            {
                if (!ArchiveMemberPath.MatchesMember(entry.FullName, args.Paths))
                    continue;
            }
            else
            {
                var name = entry.FullName;
                if (args.IgnoreCase) name = name.ToUpperInvariant();
                var included = includedFilters.Count == 0 ? GlobMatchResult.Match
                    : MatchFilters(name, includedFilters, matchedFilters);
                var excluded = included == GlobMatchResult.Match
                    ? MatchFilters(name, excludedFilters, matched: null) : GlobMatchResult.NoMatch;
                if (included == GlobMatchResult.LimitExceeded || excluded == GlobMatchResult.LimitExceeded)
                    return await ZipArchiveOperations.ErrorAsync(diagnostics,
                        $"{command}: member pattern matching exceeds its work limit\n", ct).ConfigureAwait(false);
                if (included != GlobMatchResult.Match || excluded == GlobMatchResult.Match)
                    continue;
            }

            count++;
            if (args.ShowTotals)
            {
                uncompressed += entry.Length;
                // Traditional ZIP encryption includes a 12-byte header in each compressed size.
                compressed += entry.CompressedLength - (entry.IsEncrypted && input.Entries[index].CompressionMethod != 99 ? 12 : 0);
            }
            if (args.Format == ZipinfoFormat.Summary)
                continue;
            if (args.Format is ZipinfoFormat.NamesOnly or ZipinfoFormat.Names)
            {
                await WriteAsync(entry.FullName + "\n").ConfigureAwait(false);
                continue;
            }

            var metadata = input.Entries[index];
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
        if (args.ShowTotals)
            await WriteAsync(FormattableString.Invariant(
                $"{count} {(count == 1 ? "file" : "files")}, {uncompressed} bytes uncompressed, {compressed} bytes compressed:  {FormatPercent(uncompressed, compressed, "0.0")}%\n"))
                .ConfigureAwait(false);
        if (kind == ZipArchiveListingKind.Zipinfo)
        {
            for (var index = 0; index < matchedFilters.Length; index++)
            {
                if (!matchedFilters[index])
                    await diagnostics.WriteAsync($"{command}: filename not matched: {args.Paths[index]}\n", ct).ConfigureAwait(false);
            }
            if (args.Paths.Count > 0 && count == 0)
                return 11;
        }
        return 0;

        IReadOnlyList<MemberFilter> PrepareFilters(IReadOnlyList<string> source)
        {
            var prepared = new MemberFilter[source.Count];
            for (var index = 0; index < source.Count; index++)
            {
                ct.ThrowIfCancellationRequested();
                var filter = args.IgnoreCase ? source[index].ToUpperInvariant() : source[index];
                prepared[index] = new MemberFilter(filter, filter.AsSpan().IndexOfAny('*', '?', '[') >= 0);
            }
            return prepared;
        }

        GlobMatchResult MatchFilters(string name, IReadOnlyList<MemberFilter> filters, bool[]? matched)
        {
            var result = GlobMatchResult.NoMatch;
            var mask = default(GlobMaskSpan);
            var literalName = name.AsSpan().Trim('/');
            for (var index = 0; index < filters.Count; index++)
            {
                ct.ThrowIfCancellationRequested();
                if (--remainingMatchSteps < 0)
                    return GlobMatchResult.LimitExceeded;
                var filter = filters[index];
                GlobMatchResult match;
                if (filter.HasWildcards)
                {
                    // Slashes are part of the pattern: */ must match directory entries only.
                    match = TextGlobMatcher.MatchText(filter.Pattern, in mask, name, ref remainingMatchSteps, ct);
                }
                else
                {
                    // Charge trimming and literal scans too, including successful exact and prefix matches.
                    remainingMatchSteps -= (long)filter.Pattern.Length + Math.Min(literalName.Length, filter.Pattern.Length);
                    if (remainingMatchSteps < 0)
                        return GlobMatchResult.LimitExceeded;
                    var literalFilter = filter.Pattern.AsSpan().Trim('/');
                    if (literalFilter.IsEmpty) continue;
                    match = ArchiveMemberPath.MatchesNormalizedMember(literalName, literalFilter)
                        ? GlobMatchResult.Match : GlobMatchResult.NoMatch;
                }
                if (match == GlobMatchResult.LimitExceeded)
                    return match;
                if (match != GlobMatchResult.Match) continue;
                if (matched is null) return match;
                matched[index] = true;
                result = match;
            }
            return result;
        }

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
            Span<char> result = stackalloc char[10];
            result[0] = (mode & 0xf000) switch
            {
                0x4000 => 'd', 0xa000 => 'l', 0x1000 => 'p', 0x2000 => 'c',
                0x6000 => 'b', 0xc000 => 's', _ => directory ? 'd' : '-'
            };
            for (var bit = 0; bit < 9; bit++)
                result[9 - bit] = (mode & (1u << bit)) == 0 ? '-' : "xwr"[bit % 3];
            if ((mode & 0x800) != 0) result[3] = result[3] == 'x' ? 's' : 'S';
            if ((mode & 0x400) != 0) result[6] = result[6] == 'x' ? 's' : 'S';
            if ((mode & 0x200) != 0) result[9] = result[9] == 'x' ? 't' : 'T';
            return new string(result);
        }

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

    private readonly record struct MemberFilter(string Pattern, bool HasWildcards);
}
