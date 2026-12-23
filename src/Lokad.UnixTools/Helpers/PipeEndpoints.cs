namespace Lokad.UnixTools.Helpers;

/// <summary>
/// Represents the read and write descriptor identifiers for a pipe.
/// </summary>
/// <remarks>Retained for compatibility. New host integrations use
/// <see cref="Hosting.PipeCreationResult"/> and its typed descriptors.</remarks>
/// <param name="Read">The read descriptor identifier.</param>
/// <param name="Write">The write descriptor identifier.</param>
public readonly record struct PipeEndpoints(int Read, int Write);
