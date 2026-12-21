namespace Lokad.UnixTools.Tools;

/// <summary>How grep and rg prefix output when the user supplies filename flags.</summary>
internal enum FilenameMode
{
    Default,
    Show,
    Hide
}
