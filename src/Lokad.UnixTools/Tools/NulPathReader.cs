using System;
using System.Text.Unicode;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Tools;

/// <summary>Interpretation of a dash inside a list and handling of invalid records.</summary>
internal enum NulPathPolicy
{
    Literal,
    LiteralFromNamedList,
    AllowStandardInputFromNamedList,
    RequireFilesAndStopOnError
}

/// <summary>Reads literal names for --files0-from. The caller owns the list descriptor and any retained paths.</summary>
internal sealed class NulPathReader : IDisposable
{
    private readonly DelimitedRecordReader _reader;
    private readonly MemoryCapacity _scratch;
    private readonly ShellPath _currentDirectory;
    private readonly ShellDiagnosticWriter _diagnostics;
    private readonly string _command;
    private readonly string _source;
    private readonly FileDescriptor _output;
    private readonly CancellationToken _token;
    private readonly NulPathPolicy _policy;

    public NulPathReader(IShellHost host, SequentialTextInput list, FileDescriptor output, FileDescriptor error,
        ShellPath currentDirectory, ShellDiagnosticWriter diagnostics, string command, NulPathPolicy policy, CancellationToken token)
    {
        _policy = policy;
        _currentDirectory = currentDirectory;
        _source = Utf8Text.Decode(list.DisplayName);
        _diagnostics = diagnostics;
        _command = command;
        _output = output;
        _token = token;
        _scratch = new MemoryCapacity(host.MemoryBudget, 0);
        _reader = new DelimitedRecordReader(host, list.Descriptor, 0, DelimitedRecordStorage.Reusable,
            _scratch.Grow, keepBorrow: list.Descriptor != output && list.Descriptor != error, token);
    }

    public long RecordCount { get; private set; }
    public bool HadInvalidPath { get; private set; }
    public ByteReadResult ReadFailure => _reader.ReadFailure;

    public async ValueTask<TextInputOperand?> ReadNextAsync()
    {
        const int maximumBytes = 3 * PathResolution.MaximumPathCharacters;
        while (_diagnostics.CanWriteTo(_output) && !(_policy == NulPathPolicy.RequireFilesAndStopOnError && HadInvalidPath))
        {
            _token.ThrowIfCancellationRequested();
            if (RecordCount > 0)
                _scratch.Resize(DelimitedRecordReader.RawReadBufferMemoryBytes);
            var next = await _reader.ReadNextBoundedAsync(maximumBytes).ConfigureAwait(false);
            if (next is not { } record || (!record.HasTerminator && ReadFailure.IsError))
                return null;

            ++RecordCount;
            string reason;
            if (record.ExceedsLimit)
                reason = PathResolution.PathLimitMessage;
            else if (record.Content.IsEmpty)
                reason = "invalid zero-length file name";
            else if (!Utf8.IsValid(record.Content.Span))
                reason = "invalid UTF-8 in file name";
            else if (_policy != NulPathPolicy.Literal && (_policy != NulPathPolicy.LiteralFromNamedList || _source == "-")
                && record.Content.Span.SequenceEqual("-"u8))
            {
                if (_policy == NulPathPolicy.AllowStandardInputFromNamedList && _source != "-")
                    return TextInputOperand.StandardInput;
                HadInvalidPath = true;
                await _diagnostics.WriteAsync(
                    $"{_command}: when reading file names from standard input, no file name of '-' allowed\n", _token)
                    .ConfigureAwait(false);
                continue;
            }
            else
            {
                _scratch.Grow(512 + 16L * (record.Content.Length + _currentDirectory.Path.Length));
                var raw = Utf8Text.Decode(record.Content);
                if (!PathResolution.FitsPathLimits(raw.StartsWith('/') ? "" : _currentDirectory.Path, raw))
                    reason = PathResolution.PathLimitMessage;
                else if (PathResolution.TryResolveReadArgument(raw, _currentDirectory, out var path))
                    return new TextInputOperand(path);
                else
                    reason = "invalid path in file list";
            }
            HadInvalidPath = true;
            await _diagnostics.WriteAsync($"{_command}: {_source}:{RecordCount}: {reason}\n", _token).ConfigureAwait(false);
        }
        return null;
    }

    /// <summary>Commit consumed records before a dispatched command can use the list descriptor.</summary>
    public void ReleaseBorrow() => _reader.ReleaseBorrow();

    public void Dispose()
    {
        _reader.Dispose();
        _scratch.Dispose();
    }
}
