using System;
using System.Threading.Tasks;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

/// <summary>Reads records while allowing sed commands to cross input-file boundaries lazily.</summary>
internal sealed class SedInputReader(
    DelimitedRecordReader reader,
    Func<DelimitedRecordReader, ValueTask<DelimitedRecordReader?>>? advanceInput,
    Func<bool> hasMoreInputs) : IDisposable
{
    private DelimitedRecordReader _reader = reader;
    private bool _completed;
    private bool _readerDisposed;

    internal ByteReadResult ReadFailure => _reader.ReadFailure;

    internal bool ReadFailureReported { get; private set; }

    internal bool CanAdvance => advanceInput != null && !_completed && hasMoreInputs();

    internal async ValueTask<DelimitedRecord?> ReadNextAsync(bool crossFileBoundary)
    {
        if (_completed)
            return null;
        while (true)
        {
            var record = await _reader.ReadNextAsync().ConfigureAwait(false);
            if (record != null || !crossFileBoundary || !CanAdvance || advanceInput is not { } advance)
                return record;

            // The callback reports failures and closes the previous owned descriptor.
            DisposeReader();
            var next = await advance(_reader).ConfigureAwait(false);
            ReadFailureReported = true;
            if (next == null)
            {
                _completed = true;
                return null;
            }
            _reader = next;
            _readerDisposed = false;
            ReadFailureReported = false;
        }
    }

    internal void ReleaseBorrow() => _reader.ReleaseBorrow();

    public void Dispose() => DisposeReader();

    private void DisposeReader()
    {
        if (_readerDisposed)
            return;
        _readerDisposed = true;
        _reader.Dispose();
    }
}
