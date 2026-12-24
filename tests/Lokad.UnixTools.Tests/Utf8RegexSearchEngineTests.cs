using Lokad.UnixTools.Examples;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class Utf8RegexSearchEngineTests
{
    private static readonly Utf8RegexSearchEngine Managed = new();
    private static readonly Utf8RegexSearchEngine Combined = new(PcreNetSearchRegexEngine.Instance);
    private static readonly GrepRegexOptions Extended = new(GrepRegexSyntax.Extended, false, false, false, false);

    [Theory]
    [InlineData("-Ec", "ERROR|WARN", "ERROR WARN\ninfo\nWARN", "2\n")]
    [InlineData("-Evc", "ERROR|WARN", "ERROR WARN\ninfo\nWARN", "1\n")]
    [InlineData("-Ezc", "^a.b$", "a\nb\0a\0b\0", "1\n")]
    [InlineData("-E", "^[[:digit:]]{2}$", "7\n19\n11a\n", "19\n")]
    [InlineData("-G", @"^\(ab\)\1$", "ab\nabab\nabba", "abab\n")]
    [InlineData("-Ei", "^café$", "CAFÉ\ncafé", "CAFÉ\ncafé\n")]
    [InlineData("-Ec", "^$", "\na\n\n", "2\n")]
    public async Task SelectionUsesWholeRecords(string flags, string expression, string input, string expected)
    {
        var budget = new MemoryGovernor(8 << 20);
        var host = new MockFileSystem { MemoryBudget = budget, MaximumReadWindowBytes = 3 };
        host.AddFile("/input", input);
        var tool = Parse(Managed, flags, expression, "input");
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public async Task MalformedInputIsNormalizedOnlyForMatching()
    {
        var host = new MockFileSystem();
        byte[] bytes = [0xff, .. "ERROR\n"u8, .. "WARN"u8, 0x80, (byte)'\n'];
        host.SetStandardInputBytes(bytes);
        var tool = Parse(Managed, "-aE", "-e", "^.ERROR", "-e", "WARN.$");
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(bytes, host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-Eo", "a+", "aa\n")]
    [InlineData("-w", "aa", "aa b\n")]
    [InlineData("-P", "(?=aa)", "aa b\n")]
    [InlineData("-x", "aa b", "aa b\n")]
    public async Task OtherModesRequireAnExplicitFallback(string flags, string expression, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("aa b\n");
        Assert.Equal(2, await Parse(Managed, flags, expression).ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("requires another", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.ReadCallCount);

        var combined = new MockFileSystem();
        combined.SetStandardInput("aa b\n");
        Assert.Equal(0, await Parse(Combined, flags, expression).ExecuteAsync(combined, CancellationToken.None));
        Assert.Equal(expected, combined.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(combined.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task UnsupportedEscapeDelegatesTheEntirePatternSet()
    {
        var host = new MockFileSystem();
        host.SetStandardInput("a\n42\n!\n");
        Assert.Equal(0, await Parse(Combined, "-E", "-e", "^a$", "-e", @"^\w+$").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("a\n42\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Fact]
    public void FallbackReleasesItsOwnWorkspaceOnDisposalAndCompilationFailure()
    {
        var budget = new MemoryGovernor(8 << 20);
        var perl = Extended with { Syntax = GrepRegexSyntax.Perl, ExtractMatches = true };
        Assert.True(Combined.TryCompileGrep(["first"u8.ToArray()], perl, budget,
            CancellationToken.None, out var expression, out var error), error);
        using (expression)
            Assert.True(budget.ReservedBytes > 0);
        Assert.Equal(0, budget.ReservedBytes);

        Assert.False(Combined.TryCompileGrep(["first"u8.ToArray(), "("u8.ToArray()], perl, budget,
            CancellationToken.None, out _, out _));
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public void InvalidSecondPatternReleasesTheFirstProgram()
    {
        var budget = new MemoryGovernor(8 << 20);
        Assert.False(Combined.TryCompileGrep(["first"u8.ToArray(), "("u8.ToArray()], Extended, budget,
            CancellationToken.None, out var expression, out var error));
        Assert.Null(expression);
        Assert.StartsWith("invalid regular expression", error);
        Assert.DoesNotContain('\n', error);
        Assert.True(budget.PeakBytes > 0);
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public void AdmissionRefusalNeverFallsBackToAnotherEngine()
    {
        var budget = new MemoryGovernor(1);
        Assert.Throws<MemoryBudgetExceededException>(() => Combined.TryCompileGrep(["a"u8.ToArray()],
            Extended, budget, CancellationToken.None, out _, out _));
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public void MatchingHasItsOwnCancellationTokenAndReleasesFunding()
    {
        var budget = new MemoryGovernor(8 << 20);
        using var source = new CancellationTokenSource();
        Assert.True(Managed.TryCompileGrep(["one|two"u8.ToArray()], Extended, budget, source.Token,
            out var expression, out var error), error);
        using (expression)
        {
            Assert.True(budget.ReservedBytes > 0);
            source.Cancel();
            Assert.Throws<OperationCanceledException>(() => expression.IsMatch("one"u8.ToArray(), source.Token));
            Assert.True(expression.IsMatch("one two"u8.ToArray(), CancellationToken.None));
            Assert.Equal(1, expression.CountMatchingRecords("one two\n"u8.ToArray(), (byte)'\n',
                CancellationToken.None, out var consumed));
            Assert.Equal(8, consumed);
        }
        Assert.Equal(0, budget.ReservedBytes);
    }

    private static Grep Parse(IUnixSearchRegexEngine provider, params string[] args) =>
        Assert.IsType<Grep>(Grep.TryParse(BuildInvocation("grep", args),
            UnixToolOptions.Default.WithSearchRegexEngine(provider)));
}
