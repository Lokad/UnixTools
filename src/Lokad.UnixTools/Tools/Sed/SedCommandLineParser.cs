using System;
using System.Buffers.Text;
using System.Collections.Generic;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

internal static class SedCommandLineParser
{
    private static readonly ShellValue[] LongNames = TextToolIO.ByteOptionNames(
        "debug", "expression", "file", "follow-symlinks", "help", "in-place", "line-length", "null-data", "posix",
        "quiet", "regexp-extended", "sandbox", "separate", "silent", "unbuffered", "version", "zero-terminated");

    internal static SedInvocation Parse(CommandInvocation invocation)
    {
        var paths = new List<ResolvedPath?>();
        var scripts = new List<SedScriptSource>();
        var error = ReadOnlyMemory<byte>.Empty;
        var errorStatus = 1;
        var currentDirectory = invocation.CurrentDirectory;
        var suppressAutoPrint = false;
        string? backupSuffix = null;
        var regexMode = UnixRegexSyntax.Basic;
        var showHelp = false;
        var separate = false;
        var sandbox = false;
        var unbuffered = false;
        long listWidth = 70;
        var terminator = (byte)'\n';

        var parser = new CommandLineOptionParser(invocation.Arguments, allowSingleDashLongOptions: false);
        while (parser.TryRead(out var item))
        {
            TextToolIO.ExpandLongOption(ref item, LongNames);
            if (item.Kind == CommandLineOptionKind.Argument)
            {
                if (scripts.Count == 0)
                    scripts.Add(SedScriptSource.Inline(item.ArgumentValue.Bytes));
                else
                {
                    if (!invocation.TryDecodeArgument(item.ArgumentValue, out var argument, out error))
                        break;
                    paths.Add(PathResolution.TryResolveReadArgument(argument, currentDirectory, out var resolved)
                        ? resolved : null);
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
                    "line-length" => 'l',
                    "unbuffered" => 'u',
                    "sandbox" => 'S',
                    "separate" => 's',
                    "null-data" or "zero-terminated" => 'z',
                    _ => '\0'
                });
                if (item.HasValue && option is not ((byte)'e' or (byte)'f' or (byte)'i' or (byte)'l'))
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
                case (byte)'u':
                    unbuffered = true;
                    continue;
                case (byte)'S' when !shortOption:
                    sandbox = true;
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
                case (byte)'l':
                case (byte)'e':
                case (byte)'f':
                    var value = item.Value;
                    if (!(shortOption ? parser.TryReadShortGroupRemainder(out value) : item.HasValue)
                        && !parser.TryReadRaw(out value))
                    {
                        error = SedMessages.ErrorMissingValue;
                        break;
                    }
                    if (option == (byte)'l')
                    {
                        // GNU sed uses the initial decimal prefix. Zero disables wrapping.
                        var width = value.Bytes.Span.TrimStart(" \t\n\r\f\v"u8);
                        if (!Utf8Parser.TryParse(width, out listWidth, out _) || listWidth < 0)
                            listWidth = 0;
                    }
                    else if (option == (byte)'e')
                        scripts.Add(SedScriptSource.Inline(value.Bytes));
                    else
                    {
                        if (!invocation.TryDecodeArgument(value, out var path, out error))
                            break;
                        if (!PathResolution.TryResolveReadArgument(path, currentDirectory, out var script))
                        {
                            error = "sed: invalid script file path\n"u8.ToArray();
                            errorStatus = 4;
                            break;
                        }
                        scripts.Add(SedScriptSource.File(script));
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
        return new SedInvocation(paths, scripts, new SedScriptError(error, errorStatus),
            invocation.StdIn, invocation.StdOut, invocation.StdErr,
            currentDirectory, sandbox, edit, separate, terminator, listWidth, unbuffered, suppressAutoPrint, regexMode, showHelp);
    }

    private static ReadOnlyMemory<byte> FormatLongOptionName(ShellValue name) =>
        name.IsEmpty ? ReadOnlyMemory<byte>.Empty : ByteMemoryBuilder.CreateUnaccounted(0).Append("--"u8).Append(name.Bytes).ToMemory();
}
