using System.Text;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Tools;

public sealed partial class Find
{
    /// <summary>
    /// A semicolon action substitutes the current path in each word. A batch has
    /// a literal prefix and one final {}. With no prefix the first path names the command.
    /// </summary>
    private sealed class ExecAction
    {
        private const string LimitError = "find: -exec command exceeds the 65536-argument or 16 MiB UTF-16 argument limit";
        private readonly CommandInvocation _parent;
        private readonly string? _command;
        private readonly ShellValue[] _arguments;
        private readonly bool _batched;
        private readonly bool _inDirectory;
        private ShellPath? _batchDirectory;
        private readonly long _occurrences;
        private readonly long _literalCharacters;
        private List<ShellValue> _paths = [];
        private long _pathCharacters;
        private MemoryCapacity? _memory;

        public ExecAction(CommandInvocation parent, string? command, ShellValue[] arguments, bool batched, bool inDirectory)
        {
            _parent = parent;
            _command = command;
            _arguments = arguments;
            _batched = batched;
            _inDirectory = inDirectory;
            _occurrences = command.AsSpan().Count(ExecPlaceholder.AsSpan());
            _literalCharacters = command?.Length ?? 0;
            foreach (var argument in arguments)
            {
                _occurrences += argument.Bytes.Span.Count("{}"u8);
                _literalCharacters += Encoding.UTF8.GetCharCount(argument.Bytes.Span);
            }
            _literalCharacters -= _occurrences * ExecPlaceholder.Length;
        }

        public async Task<bool> ExecuteAsync(Find find, IShellHost host, ResolvedPath entry, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = _parent.CurrentDirectory;
            var path = entry.Display;
            using var scratch = _inDirectory ? host.MemoryBudget.Reserve(entry.EstimateMemoryBytes(2)) : null;
            if (_inDirectory)
            {
                var lookup = entry.Lookup.Path.TrimEnd('/');
                var slash = lookup.LastIndexOf('/');
                var parent = slash <= 0 ? "/" : lookup[..slash];
                var raw = RawShellPath.Parse(parent);
                directory = raw.ToAbsoluteClamped(ShellPath.Root, null);
                // The host accepts a canonical cwd. Never silently change what a
                // parent traversal through a symbolic link would mean.
                if (parent.Contains("/../", StringComparison.Ordinal) || parent.EndsWith("/..", StringComparison.Ordinal))
                {
                    var error = await PathResolution.CheckDirectoryIdentityAsync(host,
                        new FilePathLookup(raw, ShellPath.Root, FileLinkFollowing.Follow), directory, cancellationToken)
                        .ConfigureAwait(false);
                    if (error != null)
                        throw new FindRuntimeErrorException($"find: -execdir: {error.Value.MessageWithoutTerminator}");
                }

                var end = path.Span.TrimEnd((byte)'/').Length;
                if (end != 0)
                {
                    var start = path.Span[..end].LastIndexOf((byte)'/') + 1;
                    var relative = new byte[2 + path.Length - start];
                    "./"u8.CopyTo(relative);
                    path.Span[start..].CopyTo(relative.AsSpan(2));
                    path = relative;
                }
            }
            var characters = _batched || _occurrences != 0 ? Encoding.UTF8.GetCharCount(path.Span) : 0;
            if (_batched)
            {
                if (!Fits(1, characters))
                    throw new FindRuntimeErrorException(LimitError);
                if ((_batchDirectory != null && !_batchDirectory.Equals(directory))
                    || !Fits(_paths.Count + 1, _pathCharacters + characters))
                    await FlushAsync(find, host, cancellationToken).ConfigureAwait(false);

                // Keep display bytes alive through dispatch. Include the growing list,
                // final vector and a possible decoded command name in the reservation.
                _memory ??= new MemoryCapacity(host.MemoryBudget,
                    256L + 16L * _arguments.Length + (_inDirectory ? 2L * directory.Path.Length : 0));
                _batchDirectory ??= directory;
                _memory.Grow(96L + path.Length + (_command is null && _paths.Count == 0 ? 2L * characters : 0));
                _paths.Add(ShellValue.FromBytes(path));
                _pathCharacters += characters;
                return true;

                bool Fits(int count, long pathCharacters) =>
                    (long)_arguments.Length + count - (_command is null ? 1 : 0) <= CommandArgumentLimits.MaximumCount
                    && _literalCharacters + pathCharacters <= CommandArgumentLimits.MaximumCharacters;
            }

            var expanded = _literalCharacters + _occurrences * characters;
            if (_arguments.Length > CommandArgumentLimits.MaximumCount || expanded > CommandArgumentLimits.MaximumCharacters)
                throw new FindRuntimeErrorException(LimitError);

            var command = _command ?? throw new InvalidOperationException("A single execution requires a command.");
            if (_occurrences == 0)
                return await RunAsync(host, directory, command, _arguments, cancellationToken).ConfigureAwait(false);

            using var memory = host.MemoryBudget.CreateScope();
            memory.Reserve(32L + 16L * _arguments.Length);
            if (command.Contains(ExecPlaceholder, StringComparison.Ordinal))
            {
                var commandLength = command.Length + (long)command.AsSpan().Count(ExecPlaceholder.AsSpan()) * (characters - ExecPlaceholder.Length);
                memory.Reserve(64L + 2L * (characters + commandLength));
                command = command.Replace(ExecPlaceholder, Utf8Text.Decode(path), StringComparison.Ordinal);
            }
            var arguments = new ShellValue[_arguments.Length];
            for (var index = 0; index < arguments.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                arguments[index] = Expand(_arguments[index]);
            }
            return await RunAsync(host, directory, command, arguments, cancellationToken).ConfigureAwait(false);

            ShellValue Expand(ShellValue argument)
            {
                var source = argument.Bytes.Span;
                if (source.SequenceEqual("{}"u8))
                    return ShellValue.FromBytes(path);
                var count = source.Count("{}"u8);
                if (count == 0)
                    return argument;

                var length = checked(source.Length + count * (path.Length - ExecPlaceholder.Length));
                memory.Reserve(32L + length);
                var bytes = new byte[length];
                var remaining = bytes.AsSpan();
                int offset;
                while ((offset = source.IndexOf("{}"u8)) >= 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    source[..offset].CopyTo(remaining);
                    path.Span.CopyTo(remaining[offset..]);
                    remaining = remaining[(offset + path.Length)..];
                    source = source[(offset + ExecPlaceholder.Length)..];
                }
                source.CopyTo(remaining);
                return ShellValue.FromBytes(bytes);
            }
        }

        public async Task FlushAsync(Find find, IShellHost host, CancellationToken cancellationToken)
        {
            if (_paths.Count == 0)
                return;

            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var start = _command is null ? 1 : 0;
                var arguments = new ShellValue[_arguments.Length + _paths.Count - start];
                _arguments.CopyTo(arguments, 0);
                _paths.CopyTo(start, arguments, _arguments.Length, _paths.Count - start);
                var directory = _batchDirectory ?? throw new InvalidOperationException("Missing batch working directory.");
                if (!await RunAsync(host, directory, _command ?? _paths[0].ToUtf8String(), arguments, cancellationToken)
                    .ConfigureAwait(false))
                    find._hadError = true;
            }
            finally
            {
                Clear();
            }
        }

        public void Clear()
        {
            _paths = [];
            _batchDirectory = null;
            _pathCharacters = 0;
            _memory?.Dispose();
            _memory = null;
        }

        private async Task<bool> RunAsync(IShellHost host, ShellPath directory, string command,
            ShellValue[] arguments, CancellationToken cancellationToken)
        {
            var invocation = _parent.CreateChildInDirectory(command, arguments, directory);
            var result = await host.RunCommandAsync(invocation, CommandLaunchFailureReporting.Host, cancellationToken).ConfigureAwait(false);
            return result.ShellExitCode == 0;
        }
    }
}
