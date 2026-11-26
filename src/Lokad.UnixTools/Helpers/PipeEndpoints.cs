namespace Lokad.UnixTools.Helpers;

/// <summary>
/// Represents the read and write descriptor identifiers for a pipe.
/// </summary>
/// <param name="Read">The read descriptor identifier.</param>
/// <param name="Write">The write descriptor identifier.</param>
public readonly record struct PipeEndpoints(int Read, int Write);