using System;
using System.Text;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

internal readonly record struct SedScriptError(ReadOnlyMemory<byte> Message, int Status)
{
    internal static SedScriptError Syntax(ReadOnlyMemory<byte> message) => new(message, 1);
    internal static SedScriptError Failure(ReadOnlyMemory<byte> message) => new(message, 2);
}

internal static class SedMessages
{
    internal static readonly ReadOnlyMemory<byte> ErrorInvalidOptionPrefix = Utf8Text.Encode("sed: invalid option -- ");
    internal static readonly ReadOnlyMemory<byte> ErrorMissingScript = Utf8Text.Encode("sed: missing script\n");
    internal static readonly ReadOnlyMemory<byte> ErrorMissingValue = Utf8Text.Encode("sed: missing option value\n");
    internal static readonly ReadOnlyMemory<byte> ErrorInvalidBackreference = Utf8Text.Encode("sed: invalid replacement backreference\n");
    internal static readonly ReadOnlyMemory<byte> ErrorExtraCharactersAfterCommand = Utf8Text.Encode("sed: extra characters after command\n");
    internal static readonly ReadOnlyMemory<byte> ErrorGroupNestingLimit = Utf8Text.Encode("sed: group nesting limit exceeded\n");
    internal static readonly ReadOnlyMemory<byte> ErrorScriptSizeLimit = Utf8Text.Encode("sed: scripts exceed the 4 MiB limit\n");
    internal static readonly ReadOnlyMemory<byte> ErrorScriptComplexityLimit = Utf8Text.Encode("sed: script parsing limit exceeded (too many commands or groups)\n");
    internal static readonly ReadOnlyMemory<byte> ErrorInvalidRegex = Utf8Text.Encode("sed: invalid regular expression\n");
    internal static readonly ReadOnlyMemory<byte> ErrorRegexEngineRequired = Utf8Text.Encode("sed: a regular expression engine is required\n");
    internal static readonly ReadOnlyMemory<byte> ErrorRegexMatchLimit = Utf8Text.Encode("sed: regular expression match limit exceeded\n");
    internal static readonly ReadOnlyMemory<byte> ErrorUnterminatedGroup = Utf8Text.Encode("sed: unterminated group\n");
    internal static readonly ReadOnlyMemory<byte> HelpText = Utf8Text.Encode(
        "Usage: sed [OPTION]... SCRIPT [FILE]...\n" +
        "Supported options: --sandbox, -n, -u, --unbuffered, -l N, --line-length=N, -s, --separate, -z, --null-data, -e SCRIPT, -f FILE, -i[SUFFIX], -E, -r, --quiet, --silent, --expression, --file, --in-place, --regexp-extended, --help.\n" +
        "Each * in an in-place backup suffix expands to the input name. A single * disables backups.\n" +
        "Supported commands: p, =, d, l [WIDTH], F, y/SOURCE/DEST/, r FILE, R FILE, w FILE, W FILE, s///w FILE, q, Q, s, a, c, i, :label, b, t, T, n, N, P, D, h, H, g, G, x, z.\n" +
        "Use s///i or /pattern/I for case-insensitive matching with a supporting provider.\n" +
        "Use s///m, s///M or /pattern/M for LF anchors and single-line dots with a supporting provider.\n" +
        "Addresses and substitution patterns decode \\t, \\r, \\n, \\xHH, \\oNNN and \\dNNN before matching.\n" +
        "Substitutions accept byte escapes, & and numbered captures, and \\u, \\l, \\U, \\L, \\E case controls.\n" +
        "b branches unconditionally; t/T branch after a successful/unsuccessful substitution.\n" +
        "n replaces and N appends the next input line; P prints and D deletes the first pattern-space line.\n" +
        "Pattern space, hold space and queued text share the session memory allowance.\n");

    internal static ReadOnlyMemory<byte> FormatInvalidOption(ReadOnlyMemory<byte> optionBytes)
    {
        var buffer = new byte[ErrorInvalidOptionPrefix.Length + optionBytes.Length + 1];
        ErrorInvalidOptionPrefix.CopyTo(buffer.AsMemory());
        optionBytes.CopyTo(buffer.AsMemory(ErrorInvalidOptionPrefix.Length));
        buffer[^1] = (byte)'\n';
        return buffer;
    }

    internal static ReadOnlyMemory<byte> FormatUnsupportedCommand(char command)
    {
        return Encoding.Latin1.GetBytes($"sed: unsupported command: {command}\n");
    }
}
