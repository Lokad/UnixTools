using System.Reflection;
using Lokad.UnixTools;
using Lokad.UnixTools.Examples;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Memory;
using B = Lokad.Bash;

foreach (var command in new[]
{
    "head -n 1",
    "head --li=1",
    "grep --fix alpha",
    "rg --threads=1 '^a' -",
    "grep -E '^a'",
    "rg '^a' -",
    // The packaged provider must let dot see the LF without consuming the second line.
    "rg -UP --multiline-dotall -o 'alpha(?=.beta)' -"
})
{
    var host = DispatchProxy.Create<IShellHost, PipelineHost>();
    using var pipeline = (PipelineHost)host;
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    var adapter = new BashHostAdapter(host, pipeline, pipeline);
    var result = await B.BashScript.RunAsync(adapter, "set -o pipefail; printf '%s\\n' alpha beta | " + command,
        B.Evaluation.EvaluationOptions.Default, parentInvocation: null, timeout.Token);

    if (result.ExitCode != 0 || !pipeline.Output.AsSpan().SequenceEqual("alpha\n"u8) || pipeline.Error.Length != 0)
        throw new InvalidOperationException($"Unexpected pipeline output from {command} (status {result.ExitCode}): "
            + System.Text.Encoding.UTF8.GetString(pipeline.Error));
}

Console.WriteLine("Packed UnixTools Bash pipeline passed.");

// Provides the effects of a single two-command pipeline. Unexpected calls fail the smoke test.
public class PipelineHost : DispatchProxy, IBashHostStreams, B.IShellTiming, IDisposable
{
    private static readonly FileDescriptor PipeRead = new(3);
    private static readonly FileDescriptor PipeWrite = new(4);
    private readonly UnixToolRegistry _tools = UnixToolRegistry.CreateAll(
        UnixToolOptions.Default.WithSearchRegexEngine(new Utf8RegexSearchEngine(PcreNetSearchRegexEngine.Instance)))
        .Select("head", "grep", "rg");
    private readonly MemoryGovernor _memoryBudget = new(4 * 1024 * 1024);
    private readonly TaskCompletionSource<byte[]> _pipeReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly MemoryStream _pipe = new();
    private readonly MemoryStream _output = new();
    private readonly MemoryStream _error = new();
    private readonly DescriptorReadBufferOwner _readOwner;
    private int _pipeOffset;

    public PipelineHost() => _readOwner = new DescriptorReadBufferOwner(count => _pipeOffset += count, _memoryBudget);

    public byte[] Output => _output.ToArray();
    public byte[] Error => _error.ToArray();

    protected override object Invoke(MethodInfo? method, object?[]? args) => (method?.Name, args) switch
    {
        ("get_MemoryBudget", _) => _memoryBudget,
        (nameof(IShellHost.ReadAsync), [FileDescriptor descriptor, DescriptorReadRequest request, CancellationToken token])
            when descriptor == PipeRead => ReadPipeAsync(request, token),
        (nameof(IShellHost.WriteAsync), [FileDescriptor descriptor, ReadOnlyMemory<byte> bytes, CancellationToken token])
            => Write(descriptor, bytes, token),
        (nameof(IShellHost.CloseDescriptorAsync), [FileDescriptor descriptor]) => CloseDescriptorAsync(descriptor),
        (nameof(IShellHost.RunCommandAsync), [CommandInvocation command, _, CancellationToken token]) => RunCommandAsync(command, token),
        (nameof(IShellHost.ResolveCommandsAsync), [IReadOnlyList<string> names, _, _, _]) => ResolveCommandsAsync(names),
        _ => throw new NotSupportedException(method?.Name)
    };

    public Task<PipeCreationResult> CreatePipeAsync(CancellationToken lifetimeToken, CancellationToken cancellationToken) =>
        Task.FromResult(PipeCreationResult.Created(new PipeDescriptors(PipeRead, PipeWrite)));

    public Task<IReadOnlyList<bool>> GetTerminalStatusesAsync(IReadOnlyList<FileDescriptor> descriptors, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<bool>>(new bool[descriptors.Count]);

    public IDisposable BeginEvaluation() => new MemoryStream();
    public B.ShellTimingSnapshot Read() => default;

    private async ValueTask<DescriptorReadBuffer> ReadPipeAsync(DescriptorReadRequest request, CancellationToken cancellationToken)
    {
        var input = await _pipeReady.Task.WaitAsync(cancellationToken);
        var remaining = input.Length - _pipeOffset;
        if (remaining == 0)
            return DescriptorReadBuffer.EndOfFile;
        var count = Math.Min(remaining, request.MaximumBytes);
        return _readOwner.Borrow(input.AsMemory(_pipeOffset, count), ByteReadResult.Success(count, count == remaining), canRetain: true);
    }

    private ValueTask<DescriptorWriteResult> Write(FileDescriptor descriptor, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var stream = descriptor.Id switch
        {
            1 => _output,
            2 => _error,
            4 => _pipe,
            _ => throw new InvalidOperationException($"Unexpected write descriptor {descriptor.Id}.")
        };
        stream.Write(bytes.Span);
        return ValueTask.FromResult(DescriptorWriteResult.Open);
    }

    private Task<OperationError?> CloseDescriptorAsync(FileDescriptor descriptor)
    {
        if (descriptor == PipeWrite)
            _pipeReady.TrySetResult(_pipe.ToArray());
        return Task.FromResult<OperationError?>(null);
    }

    private async Task<CommandExecutionResult> RunCommandAsync(CommandInvocation command, CancellationToken cancellationToken)
    {
        try
        {
            var tool = _tools.Factories[command.CommandName](command);
            return new CommandExecutionResult.Completed(await tool.ExecuteAsync((IShellHost)this, cancellationToken));
        }
        finally
        {
            foreach (var descriptor in command.DescriptorsToClose)
                await CloseDescriptorAsync(descriptor);
        }
    }

    private Task<IReadOnlyList<CommandLookupResult>> ResolveCommandsAsync(IReadOnlyList<string> names) =>
        Task.FromResult<IReadOnlyList<CommandLookupResult>>(names.Select(name => _tools.Factories.ContainsKey(name)
            ? (CommandLookupResult)new CommandLookupResult.Found(name)
            : new CommandLookupResult.Missing()).ToArray());

    public void Dispose()
    {
        _pipe.Dispose();
        _output.Dispose();
        _error.Dispose();
    }
}
