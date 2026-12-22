using System;
using System.Collections.Generic;
using Lokad.UnixTools.Hosting.Memory;
using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Lokad.UnixTools.Tools;

/// <summary>Prepares, compiles, and owns each distinct sed expression once per execution.</summary>
internal sealed class SedRegexCache(IMemoryBudget memoryBudget, IUnixRegexEngine? engine, UnixRegexTextMode textMode,
    CancellationToken cancellationToken) : IDisposable
{
    internal UnixRegexTextMode TextMode => textMode;
    private readonly IMemoryScope _memory = memoryBudget.CreateScope();
    private readonly Dictionary<SedRegexCacheKey, IUnixCompiledRegex> _regexes = new();

    internal bool TryGet(string pattern, UnixRegexSyntax regexMode,
        [NotNullWhen(true)] out IUnixCompiledRegex? regex, out ReadOnlyMemory<byte> error)
    {
        error = default;
        var cacheKey = new SedRegexCacheKey(regexMode, pattern);
        if (_regexes.TryGetValue(cacheKey, out regex))
            return true;

        if (engine is null)
        {
            error = SedMessages.ErrorRegexEngineRequired;
            return false;
        }

        if (!engine.TryCompile(Encoding.Latin1.GetBytes(DecodeNewlines(pattern)), regexMode, textMode,
            dotMatchesNewline: true, _memory, cancellationToken, out regex))
        {
            error = SedMessages.ErrorMissingScript;
            return false;
        }

        _regexes.Add(cacheKey, regex);
        return true;

        static string DecodeNewlines(string pattern)
        {
            // sed interprets \n before compiling the selected dialect.
            var decoded = new System.Text.StringBuilder(pattern.Length);
            for (var index = 0; index < pattern.Length; index++)
            {
                if (pattern[index] == '\\' && index + 1 < pattern.Length)
                {
                    var next = pattern[++index];
                    if (next == 'n')
                        decoded.Append('\n');
                    else
                        decoded.Append('\\').Append(next);
                }
                else
                    decoded.Append(pattern[index]);
            }
            return decoded.ToString();
        }
    }

    public void Dispose()
    {
        foreach (var regex in _regexes.Values)
        {
            regex.Dispose();
        }
        _memory.Dispose();
    }

    private readonly record struct SedRegexCacheKey(UnixRegexSyntax Mode, string Pattern);
}
