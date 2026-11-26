using System;
using System.IO;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Files;

/// <summary>Validates physical stream movement inside a descriptor's serialized operation.</summary>
internal static class StreamSeeking
{
    public static long ResolvePosition(long position, long length, long offset, SeekOrigin origin)
    {
        long target;
        try
        {
            target = checked(origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => position + offset,
                SeekOrigin.End => length + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin))
            });
        }
        catch (OverflowException) { throw new IOException("invalid seek position"); }
        return target >= 0 ? target : throw new IOException("invalid seek position");
    }

    public static OperationError? SeekTo(Stream stream, long offset)
    {
        try
        {
            if (stream.Position == offset)
                return null;
            var position = stream.Seek(offset, SeekOrigin.Begin);
            // A mapped reader can report a long offset after truncating its stored cursor.
            return position == offset && stream.Position == offset
                ? null : new OperationError("inconsistent seek position\n");
        }
        catch (IOException exception)
        {
            return OperationError.FromException(exception);
        }
        catch (Exception exception) when (exception is OverflowException or ArgumentOutOfRangeException)
        {
            return new OperationError("invalid seek position\n");
        }
    }
}
