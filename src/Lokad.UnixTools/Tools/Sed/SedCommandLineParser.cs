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
        var hasScript = false;
        var inPlace = false;
        var inPlaceBackupSuffix = string.Empty;
        var regexMode = UnixRegexSyntax.Basic;
        var showHelp = false;

        var parser = new CommandLineOptionParser(invocation.Arguments, allowSingleDashLongOptions: false);
        while (parser.TryRead(out var item))
        {
            switch (item.Kind)
            {
                case CommandLineOptionKind.ShortOption:
                    if (!ParseShortOption(
                            invocation,
                            parser,
                            item.ShortName,
                            currentDirectory,
                            scripts,
                            ref suppressAutoPrint,
                            ref regexMode,
                            ref hasScript,
                            ref inPlace,
                            ref inPlaceBackupSuffix,
                            ref error))
                    {
                        return Build(invocation, paths, scripts, error, inPlace, inPlaceBackupSuffix, suppressAutoPrint, regexMode, showHelp);
                    }

                    continue;
                case CommandLineOptionKind.Argument:
                    if (!hasScript)
                    {
                        scripts.Add(SedScriptSource.Inline(item.ArgumentValue.Bytes));
                        hasScript = true;
                    }
                    else
                    {
                        if (!invocation.TryDecodeArgument(item.ArgumentValue, out var argument, out error))
                            return Build(invocation, paths, scripts, error, inPlace, inPlaceBackupSuffix, suppressAutoPrint, regexMode, showHelp);
                        paths.Add(PathResolution.ResolveReadArgument(argument, currentDirectory));
                    }

                    continue;
                case CommandLineOptionKind.LongOption:
                    if (!ParseLongOption(
                            invocation,
                            parser,
                            item,
                            currentDirectory,
                            scripts,
                            ref suppressAutoPrint,
                            ref regexMode,
                            ref hasScript,
                            ref inPlace,
                            ref inPlaceBackupSuffix,
                            ref showHelp,
                            ref error))
                    {
                        return Build(invocation, paths, scripts, error, inPlace, inPlaceBackupSuffix, suppressAutoPrint, regexMode, showHelp);
                    }

                    continue;
            }
        }

        if (!hasScript)
        {
            error = SedMessages.ErrorMissingScript;
            return Build(invocation, paths, scripts, error, inPlace, inPlaceBackupSuffix, suppressAutoPrint, regexMode, showHelp);
        }

        return Build(invocation, paths, scripts, ReadOnlyMemory<byte>.Empty, inPlace, inPlaceBackupSuffix, suppressAutoPrint, regexMode, showHelp);
    }

    private static bool ParseShortOption(
        CommandInvocation invocation,
        CommandLineOptionParser parser,
        byte option,
        ShellPath currentDirectory,
        List<SedScriptSource> scripts,
        ref bool suppressAutoPrint,
        ref UnixRegexSyntax regexMode,
        ref bool hasScript,
        ref bool inPlace,
        ref string inPlaceBackupSuffix,
        ref ReadOnlyMemory<byte> error)
    {
        switch (option)
        {
            case (byte)'n':
                suppressAutoPrint = true;
                return true;
            case (byte)'e':
            case (byte)'f':
                if (!TryReadShortOptionValue(parser, out var value))
                {
                    error = SedMessages.ErrorMissingValue;
                    return false;
                }

                if (option == (byte)'e')
                    scripts.Add(SedScriptSource.Inline(value.Bytes));
                else
                {
                    if (!invocation.TryDecodeArgument(value, out var path, out error))
                        return false;
                    scripts.Add(SedScriptSource.File(PathResolution.ResolveReadArgument(path, currentDirectory)));
                }
                hasScript = true;
                return true;
            case (byte)'i':
                inPlace = true;
                inPlaceBackupSuffix = string.Empty;
                if (parser.TryReadShortGroupRemainder(out var suffix))
                {
                    if (!invocation.TryDecodeArgument(suffix, out inPlaceBackupSuffix, out error))
                        return false;
                }

                return true;
            case (byte)'E':
            case (byte)'r':
                regexMode = UnixRegexSyntax.Extended;
                return true;
            default:
                error = SedMessages.FormatInvalidOption(new byte[] { (byte)'-', option });
                return false;
        }
    }

    private static bool ParseLongOption(
        CommandInvocation invocation,
        CommandLineOptionParser parser,
        CommandLineOptionItem item,
        ShellPath currentDirectory,
        List<SedScriptSource> scripts,
        ref bool suppressAutoPrint,
        ref UnixRegexSyntax regexMode,
        ref bool hasScript,
        ref bool inPlace,
        ref string inPlaceBackupSuffix,
        ref bool showHelp,
        ref ReadOnlyMemory<byte> error)
    {
        if (!invocation.TryDecodeArgument(item.LongName, out var name, out error))
            return false;
        switch (name)
        {
            case "help":
                if (item.HasValue)
                {
                    error = SedMessages.FormatInvalidOption(FormatLongOptionName(item.LongName));
                    return false;
                }

                showHelp = true;
                return false;
            case "quiet":
            case "silent":
                if (item.HasValue)
                {
                    error = SedMessages.FormatInvalidOption(FormatLongOptionName(item.LongName));
                    return false;
                }

                suppressAutoPrint = true;
                return true;
            case "expression":
            case "file":
                var rawValue = item.Value;
                if (!item.HasValue && !parser.TryReadRaw(out rawValue))
                {
                    error = SedMessages.ErrorMissingValue;
                    return false;
                }
                if (name == "expression")
                    scripts.Add(SedScriptSource.Inline(rawValue.Bytes));
                else
                {
                    if (!invocation.TryDecodeArgument(rawValue, out var scriptFile, out error))
                        return false;
                    scripts.Add(SedScriptSource.File(PathResolution.ResolveReadArgument(scriptFile, currentDirectory)));
                }
                hasScript = true;
                return true;
            case "in-place":
                inPlace = true;
                inPlaceBackupSuffix = string.Empty;
                if (item.HasValue && !invocation.TryDecodeArgument(item.Value, out inPlaceBackupSuffix, out error))
                    return false;
                return true;
            case "regexp-extended":
                if (item.HasValue)
                {
                    error = SedMessages.FormatInvalidOption(FormatLongOptionName(item.LongName));
                    return false;
                }

                regexMode = UnixRegexSyntax.Extended;
                return true;
            default:
                error = SedMessages.FormatInvalidOption(FormatLongOptionName(item.LongName));
                return false;
        }
    }

    private static bool TryReadShortOptionValue(CommandLineOptionParser parser, out ShellValue value) =>
        parser.TryReadShortGroupRemainder(out value) || parser.TryReadRaw(out value);

    private static SedInvocation Build(
        CommandInvocation invocation,
        IReadOnlyList<ResolvedPath> paths,
        IReadOnlyList<SedScriptSource> scripts,
        ReadOnlyMemory<byte> errorMessage,
        bool inPlace,
        string inPlaceBackupSuffix,
        bool suppressAutoPrint,
        UnixRegexSyntax regexMode,
        bool showHelp)
    {
        return new SedInvocation(
            paths,
            scripts,
            errorMessage,
            invocation.StdIn,
            invocation.StdOut,
            invocation.StdErr,
            inPlace,
            inPlaceBackupSuffix,
            suppressAutoPrint,
            regexMode,
            showHelp);
    }

    private static ReadOnlyMemory<byte> FormatLongOptionName(ShellValue name) =>
        name.IsEmpty ? ReadOnlyMemory<byte>.Empty : ByteMemoryBuilder.CreateUnaccounted(0).Append("--"u8).Append(name.Bytes).ToMemory();
}
