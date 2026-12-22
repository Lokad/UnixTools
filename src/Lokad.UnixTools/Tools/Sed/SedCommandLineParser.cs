using System;
using System.Collections.Generic;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

internal static class SedCommandLineParser
{
    internal static SedInvocation Parse(CommandInvocation invocation)
    {
        var paths = new List<ResolvedPath>();
        var scripts = new List<SedScriptSource>();
        var error = ReadOnlyMemory<byte>.Empty;
        var currentDirectory = invocation.CurrentDirectory;
        var suppressAutoPrint = false;
        string? backupSuffix = null;
        var regexMode = UnixRegexSyntax.Basic;
        var showHelp = false;
        var separate = false;
        var terminator = (byte)'\n';

        var parser = new CommandLineOptionParser(invocation.Arguments, allowSingleDashLongOptions: false);
        while (parser.TryRead(out var item))
        {
            if (item.Kind == CommandLineOptionKind.Argument)
            {
                if (scripts.Count == 0)
                    scripts.Add(SedScriptSource.Inline(item.ArgumentValue.Bytes));
                else
                {
                    if (!invocation.TryDecodeArgument(item.ArgumentValue, out var argument, out error))
                        break;
                    paths.Add(PathResolution.ResolveReadArgument(argument, currentDirectory));
                }
                continue;
            }

            var shortOption = item.Kind == CommandLineOptionKind.ShortOption;
            var option = item.ShortName;
            if (!shortOption)
            {
                if (!invocation.TryDecodeArgument(item.LongName, out var name, out error))
                    break;
                option = (byte)(name switch
                {
                    "help" => '?',
                    "quiet" or "silent" => 'n',
                    "expression" => 'e',
                    "file" => 'f',
                    "in-place" => 'i',
                    "regexp-extended" => 'E',
                    "separate" => 's',
                    "null-data" => 'z',
                    _ => '\0'
                });
                if (item.HasValue && option is not ((byte)'e' or (byte)'f' or (byte)'i'))
                    option = 0;
            }

            switch (option)
            {
                case (byte)'?' when !shortOption:
                    showHelp = true;
                    break;
                case (byte)'n':
                    suppressAutoPrint = true;
                    continue;
                case (byte)'s':
                    separate = true;
                    continue;
                case (byte)'z':
                    terminator = 0;
                    continue;
                case (byte)'E':
                case (byte)'r':
                    regexMode = UnixRegexSyntax.Extended;
                    continue;
                case (byte)'i':
                    var suffix = item.Value;
                    backupSuffix = string.Empty;
                    if ((shortOption ? parser.TryReadShortGroupRemainder(out suffix) : item.HasValue)
                        && !invocation.TryDecodeArgument(suffix, out backupSuffix, out error))
                        break;
                    continue;
                case (byte)'e':
                case (byte)'f':
                    var value = item.Value;
                    if (!(shortOption ? parser.TryReadShortGroupRemainder(out value) : item.HasValue)
                        && !parser.TryReadRaw(out value))
                    {
                        error = SedMessages.ErrorMissingValue;
                        break;
                    }
                    if (option == (byte)'e')
                        scripts.Add(SedScriptSource.Inline(value.Bytes));
                    else
                    {
                        if (!invocation.TryDecodeArgument(value, out var path, out error))
                            break;
                        scripts.Add(SedScriptSource.File(PathResolution.ResolveReadArgument(path, currentDirectory)));
                    }
                    continue;
                default:
                    error = SedMessages.FormatInvalidOption(shortOption
                        ? new byte[] { (byte)'-', option }
                        : FormatLongOptionName(item.LongName));
                    break;
            }
            break;
        }

        if (error.IsEmpty && !showHelp && scripts.Count == 0)
            error = SedMessages.ErrorMissingScript;
        var edit = backupSuffix == null ? null : new SedInPlaceEdit(backupSuffix, currentDirectory);
        return new SedInvocation(paths, scripts, error, invocation.StdIn, invocation.StdOut, invocation.StdErr,
            edit, separate, terminator, suppressAutoPrint, regexMode, showHelp);
    }

    private static ReadOnlyMemory<byte> FormatLongOptionName(ShellValue name) =>
        name.IsEmpty ? ReadOnlyMemory<byte>.Empty : ByteMemoryBuilder.CreateUnaccounted(0).Append("--"u8).Append(name.Bytes).ToMemory();
}
