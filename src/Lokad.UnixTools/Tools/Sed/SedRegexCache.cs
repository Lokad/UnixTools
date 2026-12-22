using System;
using System.Collections.Generic;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Helpers;
using System.Text;

namespace Lokad.UnixTools.Tools;

/// <summary>A compiled expression borrowed from the script cache. An empty pattern uses the previous expression.</summary>
internal sealed record SedRegex(IUnixCompiledRegex Compiled, int Captures);

/// <summary>Prepares, compiles, and owns each distinct sed expression once per execution.</summary>
internal sealed class SedRegexCache(IMemoryBudget memoryBudget, IUnixRegexEngine? engine, UnixRegexTextMode textMode,
    CancellationToken cancellationToken) : IDisposable
{
    internal UnixRegexTextMode TextMode => textMode;
    private readonly IMemoryScope _memory = memoryBudget.CreateScope();
    private readonly Dictionary<SedRegexCacheKey, SedRegex> _regexes = new();

    internal bool TryGet(string pattern, UnixRegexSyntax regexMode, SedRegexOptions options,
        out SedRegex? regex, out SedScriptError error)
    {
        error = default;
        if (pattern.Length == 0)
        {
            regex = null;
            if (options != default)
                error = SedScriptError.Syntax("sed: cannot specify modifiers on empty regexp\n"u8.ToArray());
            return options == default;
        }

        var cacheKey = new SedRegexCacheKey(regexMode, pattern, options);
        if (_regexes.TryGetValue(cacheKey, out regex))
            return true;

        if (engine is null)
        {
            error = SedScriptError.Failure(SedMessages.ErrorRegexEngineRequired);
            return false;
        }

        var bytes = Encoding.Latin1.GetBytes(pattern);
        IUnixCompiledRegex? compiled;
        bool success;
        if (engine is IUnixSedRegexEngine sed)
        {
            success = sed.TryCompileSed(bytes, regexMode, textMode, options, _memory, cancellationToken, out compiled);
        }
        else if (options.Multiline)
        {
            error = SedScriptError.Failure("sed: regex provider does not support multiline matching\n"u8.ToArray());
            return false;
        }
        else if (options.IgnoreCase)
        {
            if (engine is not IUnixCaseInsensitiveRegexEngine supported)
            {
                error = SedScriptError.Failure("sed: regex provider does not support case-insensitive matching\n"u8.ToArray());
                return false;
            }
            success = supported.TryCompileIgnoreCase(bytes, regexMode, textMode, dotMatchesNewline: true,
                _memory, cancellationToken, out compiled);
        }
        else
        {
            success = engine.TryCompile(bytes, regexMode, textMode, dotMatchesNewline: true, _memory, cancellationToken, out compiled);
        }
        if (!success || compiled == null)
        {
            error = SedScriptError.Syntax(SedMessages.ErrorInvalidRegex);
            return false;
        }

        regex = new SedRegex(compiled, UnixRegexGroups.Count(pattern.AsSpan(), regexMode));
        _regexes.Add(cacheKey, regex);
        return true;
    }

    public void Dispose()
    {
        foreach (var regex in _regexes.Values)
        {
            regex.Compiled.Dispose();
        }
        _memory.Dispose();
    }

    private readonly record struct SedRegexCacheKey(UnixRegexSyntax Mode, string Pattern, SedRegexOptions Options);
}
