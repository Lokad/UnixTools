using System.Diagnostics.CodeAnalysis;
using System.Text;
using Lokad.UnixTools.Examples;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class GrepRecordCountingTests
{
    [Theory]
    [InlineData("one|two", "", '\n', 0)]
    [InlineData("one|two", "one two\nother\n\ntwo two\n", '\n', 2)]
    [InlineData("one|two", "one\ntwo\0miss\0two\0", '\0', 2)]
    [InlineData("^$", "\n\nother\n", '\n', 2)]
    [InlineData("^one$|^two$", "one\ntwo\nother\n", '\n', 2)]
    [InlineData("é", "café\0été\0plain\0", '\0', 2)]
    public void CompiledProvidersCountIndependentSubjects(string pattern, string text, char delimiter, int expected)
    {
        var window = Encoding.UTF8.GetBytes(text);
        var budget = new MemoryGovernor(8 << 20);
        var options = new GrepRegexOptions(GrepRegexSyntax.Extended, false, false, false, false);
        IUnixSearchRegexEngine[] providers = [new Utf8RegexSearchEngine(), PcreNetSearchRegexEngine.Instance];
        foreach (var provider in providers)
        {
            Assert.True(provider.TryCompileGrep([Encoding.UTF8.GetBytes(pattern)], options, budget,
                CancellationToken.None, out var expression, out var error), error);
            using (expression)
            {
                Assert.Equal(expected, expression.CountMatchingRecords(window, (byte)delimiter,
                    CancellationToken.None, out var consumed));
                Assert.Equal(window.Length, consumed);
            }
            Assert.Equal(0, budget.ReservedBytes);
        }
    }

    [Fact]
    public void CancellationBeforeCountingDoesNotConsumeARecord()
    {
        using IGrepRegex expression = new FailOnBadRecord();
        using var source = new CancellationTokenSource();
        source.Cancel();
        var consumed = -1;
        var error = Assert.Throws<OperationCanceledException>(() =>
            expression.CountMatchingRecords("bad\n"u8.ToArray(), (byte)'\n', source.Token, out consumed));
        Assert.Equal(source.Token, error.CancellationToken);
        Assert.Equal(0, consumed);
    }

    [Fact]
    public void UnterminatedSuffixMustRemainWithTheCaller()
    {
        using IGrepRegex expression = new FailOnBadRecord();
        var consumed = -1;
        Assert.Throws<ArgumentException>(() =>
            expression.CountMatchingRecords("first\npartial"u8.ToArray(), (byte)'\n', CancellationToken.None, out consumed));
        Assert.Equal(0, consumed);
    }

    [Fact]
    public async Task FailureInTheMiddleOfAWindowLeavesTheNextRecordOnSharedInput()
    {
        var host = new MockFileSystem();
        host.SetStandardInput("first\nsecond\nbad\nremaining\n");
        var options = UnixToolOptions.Default.WithSearchRegexEngine(new FailingEngine());
        var count = Assert.IsType<Grep>(Grep.TryParse(BuildInvocation("grep", "-Ec", "x"), options));
        Assert.Equal(2, await count.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("grep: regular expression matching failed: bad record\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal("first\nsecond\nbad\n"u8.Length, host.ReadBytesConsumed);

        var read = Assert.IsType<Grep>(Grep.TryParse(BuildInvocation("grep", "-F", ""), UnixToolOptions.Default));
        Assert.Equal(0, await read.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("remaining\n", host.GetOutput(FileDescriptor.StdOut));
    }

    private sealed class FailingEngine : IUnixSearchRegexEngine
    {
        public bool TryCompileGrep(IReadOnlyList<ReadOnlyMemory<byte>> patterns, GrepRegexOptions options,
            IMemoryBudget memoryBudget, CancellationToken cancellationToken,
            [NotNullWhen(true)] out IGrepRegex? compiled, out string error)
        {
            compiled = new FailOnBadRecord();
            error = string.Empty;
            return true;
        }

        public bool TryCompileRg(IReadOnlyList<ReadOnlyMemory<byte>> patterns, RgRegexOptions options,
            IMemoryBudget memoryBudget, CancellationToken cancellationToken,
            [NotNullWhen(true)] out IRgRegex? compiled, out string error) => throw new NotSupportedException();
    }

    private sealed class FailOnBadRecord : IGrepRegex
    {
        public bool IsMatch(ReadOnlyMemory<byte> record, CancellationToken cancellationToken) =>
            record.Span.SequenceEqual("bad"u8) ? throw new UnixSearchRegexException("bad record") : true;

        public IGrepMatches FindMatches(ReadOnlyMemory<byte> record, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void Dispose() { }
    }
}
