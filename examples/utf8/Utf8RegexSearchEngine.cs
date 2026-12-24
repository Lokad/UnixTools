using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Text.Unicode;
using System.Threading;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.Utf8Regex;
using Lokad.Utf8Regex.Posix;

namespace Lokad.UnixTools.Examples;

/// <summary>GNU basic and extended grep selection with Lokad.Utf8Regex.Posix.</summary>
/// <remarks>Use the second constructor to delegate other search modes and unsupported syntax.
/// A compiled expression stays with one provider for its entire lifetime.</remarks>
public sealed class Utf8RegexSearchEngine : IUnixSearchRegexEngine
{
    private readonly IUnixSearchRegexEngine? _fallback;

    public Utf8RegexSearchEngine() { }

    public Utf8RegexSearchEngine(IUnixSearchRegexEngine fallback) =>
        _fallback = fallback ?? throw new ArgumentNullException(nameof(fallback));

    public bool TryCompileGrep(IReadOnlyList<ReadOnlyMemory<byte>> patterns, GrepRegexOptions options,
        IMemoryBudget memoryBudget, CancellationToken cancellationToken,
        [NotNullWhen(true)] out IGrepRegex? compiled, out string error)
    {
        cancellationToken.ThrowIfCancellationRequested();
        compiled = null;
        if (options.Syntax is GrepRegexSyntax.Basic or GrepRegexSyntax.Extended &&
            !options.WordMatch && !options.WholeLine && !options.ExtractMatches)
        {
            var dialect = options.Syntax == GrepRegexSyntax.Basic
                ? PosixCompileOptions.GnuBasic : PosixCompileOptions.GnuExtended;
            if (options.IgnoreCase)
                dialect |= PosixCompileOptions.IgnoreCase;
            try
            {
                compiled = PatternSet.Compile(patterns, dialect, memoryBudget, cancellationToken);
                error = string.Empty;
                return true;
            }
            catch (PosixUnsupportedSyntaxException) when (_fallback is not null)
            {
                // Retry the entire set only when the grammar explicitly declines the syntax.
            }
            catch (ArgumentException ex)
            {
                error = "invalid regular expression: " + ex.Message.ReplaceLineEndings(" ");
                return false;
            }
            catch (Utf8MemoryAdmissionException)
            {
                throw new MemoryBudgetExceededException();
            }
            catch (Utf8ResourceLimitExceededException ex)
            {
                error = ex.Message;
                return false;
            }
        }

        if (_fallback is not null)
            return _fallback.TryCompileGrep(patterns, options, memoryBudget, cancellationToken, out compiled, out error);
        error = "this grep mode requires another regular expression provider";
        return false;
    }

    public bool TryCompileRg(IReadOnlyList<ReadOnlyMemory<byte>> patterns, RgRegexOptions options,
        IMemoryBudget memoryBudget, CancellationToken cancellationToken,
        [NotNullWhen(true)] out IRgRegex? compiled, out string error)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_fallback is not null)
            return _fallback.TryCompileRg(patterns, options, memoryBudget, cancellationToken, out compiled, out error);
        compiled = null;
        error = "rg requires another regular expression provider";
        return false;
    }

    private sealed class PatternSet(IMemoryBudget budget) : IGrepRegex
    {
        // Grep prepays the decoded pattern sources. The profile accounts for its own
        // program and working storage for the lifetime of this command.
        private readonly List<Utf8PosixRegex> _expressions = [];
        private readonly IMemoryReservation _storage = budget.Reserve(0);
        private GrepRegexInput? _input;

        internal static PatternSet Compile(IReadOnlyList<ReadOnlyMemory<byte>> patterns,
            PosixCompileOptions dialect, IMemoryBudget budget, CancellationToken token)
        {
            var result = new PatternSet(budget);
            try
            {
                result._expressions.Capacity = patterns.Count;
                var policy = new Utf8RegexPolicy { ProgramMemoryAllowance = new Allowance(result._storage) };
                foreach (var pattern in patterns)
                {
                    token.ThrowIfCancellationRequested();
                    result._expressions.Add(Utf8PosixRegex.Compile(Utf8Text.Decode(pattern), dialect, policy, token));
                }
                return result;
            }
            catch
            {
                result.Dispose();
                throw;
            }
        }

        // TODO Use Utf8PosixRegex bulk counting with failure offsets when available (Utf8Regex/TODO-record-counting.md).
        public bool IsMatch(ReadOnlyMemory<byte> record, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Utf8.IsValid(record.Span))
                record = (_input ??= new GrepRegexInput(budget)).NormalizeMalformedUtf8(record);
            try
            {
                foreach (var expression in _expressions)
                    if (expression.IsMatch(record.Span, cancellationToken))
                        return true;
                return false;
            }
            catch (Utf8MemoryAdmissionException)
            {
                throw new MemoryBudgetExceededException();
            }
            catch (Utf8ResourceLimitExceededException ex)
            {
                throw new UnixSearchRegexException(ex.Message, ex);
            }
        }

        public IGrepMatches FindMatches(ReadOnlyMemory<byte> record, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Match extraction must be requested during compilation.");

        public void Dispose()
        {
            foreach (var expression in _expressions)
                expression.Dispose();
            _expressions.Clear();
            _input?.Dispose();
            _storage.Dispose();
        }
    }

    // The engine can reserve and refund overlapping amounts. Keep the read-modify-write
    // atomic across callbacks. The adapter translates admission failures at the API boundary.
    private sealed class Allowance(IMemoryReservation storage) : IUtf8MemoryAllowance
    {
        public bool TryReserve(ulong bytes)
        {
            lock (storage)
                return bytes <= (ulong)(long.MaxValue - storage.Bytes) && storage.TryResize(storage.Bytes + (long)bytes);
        }

        public void Release(ulong bytes)
        {
            lock (storage)
                storage.Resize(storage.Bytes - (long)bytes);
        }
    }
}
