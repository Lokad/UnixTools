using System.Text;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tests.EndToEnd;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class ReadlinkTests
{
    // Canonicalization and delimiter expectations checked against GNU readlink 9.4.
    [Theory]
    [InlineData("-f", "/work/file\n/work/missing\n/work/sub\n/work/sub\n", 1)]
    [InlineData("-e", "/work/file\n/work/sub\n/work/sub\n", 1)]
    [InlineData("-m", "/work/file\n/work/missing\n/work/sub\n/work/sub\n/work/file\n/work/sub\n/work/file/child\n/work/missing/child\n", 0)]
    public async Task ModesCheckDirectoriesRemovedByNormalization(string mode, string expected, int exitCode)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            $"cd /work/sub; readlink {mode} ../file ../missing ../sub/ ./ ../missing/../file ../file/../sub ../file/child ../missing/child",
            EndToEndHarness.BuildTree(["/work/sub"], [("/work/file", "")]));

        Assert.Equal(exitCode, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-f", "/work/missing\n/work/sub\n", 1)]
    [InlineData("-e", "/work/sub\n", 1)]
    [InlineData("-m", "/work/file\n/work/missing\n/work/sub\n", 0)]
    public async Task TrailingSlashesDistinguishFilesDirectoriesAndMissingLeaves(string mode, string expected, int exitCode)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            $"cd /work; readlink {mode} file/ missing/// sub//",
            EndToEndHarness.BuildTree(["/work/sub"], [("/work/file", "")]));

        Assert.Equal(exitCode, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-mf /absent/child", "", 1)]
    [InlineData("-fm /absent/child", "/absent/child\n", 0)]
    [InlineData("--canonicalize-existing --canonicalize /absent", "/absent\n", 0)]
    [InlineData("--canonicalize --canonicalize-existing /absent", "", 1)]
    [InlineData("-e -e -m -m /absent/child", "/absent/child\n", 0)]
    [InlineData("/absent -f", "/absent\n", 0)]
    [InlineData("-m -- -dash", "/-dash\n", 0)]
    [InlineData("--canonicalize-missing '/sp ace/é/file'", "/sp ace/é/file\n", 0)]
    public async Task AcceptsAliasesCombinedRepeatedAndInterspersedOptions(string arguments, string expected, int exitCode)
    {
        await using var result = await EndToEndHarness.RunScriptAsync($"readlink {arguments}", EndToEndHarness.BuildTree([]));

        Assert.Equal(exitCode, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-mn /first", "/first", false, 0)]
    [InlineData("-mzn /first", "/first", false, 0)]
    [InlineData("--canonicalize-missing --zero /first /second", "/first\0/second\0", false, 0)]
    [InlineData("-mnq /first /second", "/first\n/second\n", true, 0)]
    [InlineData("-mnz /first /second", "/first\0/second\0", true, 0)]
    [InlineData("--canonicalize-missing --no-newline /first /second", "/first\n/second\n", true, 0)]
    [InlineData("-n /first /second", "", true, 1)]
    public async Task WritesDelimitersAndWarnsWhenNoNewlineHasMultipleOperands(
        string arguments, string expected, bool warning, int exitCode)
    {
        await using var result = await EndToEndHarness.RunScriptAsync($"readlink {arguments}", EndToEndHarness.BuildTree([]));

        Assert.Equal(exitCode, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Equal(warning ? "readlink: ignoring --no-newline with multiple arguments\n" : "", result.StdErr);
    }

    [Theory]
    [InlineData("-evq /absent", false)]
    [InlineData("-eqv /absent", true)]
    [InlineData("-evs /absent", false)]
    [InlineData("--verbose --silent -e /absent", false)]
    [InlineData("--quiet --verbose -e /absent", true)]
    [InlineData("/file", false)]
    [InlineData("-v /file", true)]
    [InlineData("POSIXLY_CORRECT=1 readlink /file", true)]
    [InlineData("POSIXLY_CORRECT=1 readlink -q /file", true)]
    public async Task AppliesDiagnosticOptionsInOrder(string arguments, bool verbose)
    {
        var script = arguments.StartsWith("POSIXLY_CORRECT") ? arguments : $"readlink {arguments}";
        await using var result = await EndToEndHarness.RunScriptAsync(script, EndToEndHarness.BuildTree([("/file", "")]));

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Equal(verbose, result.StdErr.Length > 0);
    }

    [Fact]
    public async Task PosixStopsOptionsAtTheFirstOperand()
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "POSIXLY_CORRECT=1 readlink -f /first -e /second",
            EndToEndHarness.BuildTree([]));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("/first\n/-e\n/second\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("readlink", "readlink: missing operand\n")]
    [InlineData("readlink -q --unknown /file", "readlink: unrecognized option '--unknown'\n")]
    [InlineData("readlink --canonicalize=value /file", "readlink: option '--canonicalize' does not allow an argument\n")]
    [InlineData("readlink -help", "readlink: invalid option '-h'\n")]
    public async Task ReportsUsageErrorsEvenInQuietMode(string script, string expected)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(script, EndToEndHarness.BuildTree([]));

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Equal(expected, result.StdErr);
    }

    [Theory]
    [InlineData("2DFF", "726561646C696E6B3A20696E76616C6964206F7074696F6E20272DFF270A")]
    [InlineData("2D2DFF", "726561646C696E6B3A20756E7265636F676E697A6564206F7074696F6E20272D2DFF270A")]
    public async Task OptionErrorsPreserveNonUtf8Bytes(string optionHex, string errorHex)
    {
        var invocation = new CommandInvocation("readlink",
            [ShellValue.FromBytes(Convert.FromHexString(optionHex))], currentDirectory: ShellPath.Root, [], null, null, null);
        var tool = Assert.IsType<Error>(Readlink.TryParse(invocation));
        var host = new MockFileSystem();

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(Convert.FromHexString(errorHex), host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task OptionErrorsRejectUnfundedCopiesBeforeFormatting()
    {
        var invocation = new CommandInvocation("readlink", [ShellValue.FromText("--" + new string('x', 1024 * 1024))],
            currentDirectory: ShellPath.Root, [], null, null, null);
        Assert.True(invocation.TryChargeArgumentCopies(16 * 1024 * 1024, out _));
        var tool = Assert.IsType<Error>(Readlink.TryParse(invocation));
        var host = new MockFileSystem();

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("shell: word expansion exceeds its word or character limit\n", host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task RegisteredCommandSupportsAbsoluteInvocationAndHelp()
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "which readlink; /usr/bin/readlink --help --unknown; readlink --version",
            EndToEndHarness.BuildTree([]));

        Assert.Equal(0, result.ExitCode);
        Assert.StartsWith("/usr/bin/readlink\nUsage: readlink ", result.StdOut);
        Assert.Contains("--canonicalize-missing", result.StdOut);
        Assert.Contains("no symbolic links", result.StdOut);
        Assert.EndsWith("readlink (Lokad.UnixTools)\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task RejectedOperandsDoNotPreventOtherPathsFromBeingPrinted()
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "readlink -mv '' /../escape /valid",
            EndToEndHarness.BuildTree([]));

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("/valid\n", result.StdOut);
        Assert.Contains("/../escape", result.StdErr);
    }

    [Theory]
    [InlineData("-f", 4097, false)]
    [InlineData("-e", 4097, false)]
    [InlineData("-m", 4097, false)]
    [InlineData("-m", 65, true)]
    public async Task EnforcesPathLimitsBeforeDiscardingComponents(string mode, int length, bool components)
    {
        var raw = components ? string.Concat(Enumerable.Repeat("./", length)) + "file" : "/" + new string('a', length);
        await using var result = await EndToEndHarness.RunScriptAsync($"readlink {mode} -v '{raw}' /valid", EndToEndHarness.BuildTree([]));

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("4096-character or 64-component limit", result.StdErr);
        if (mode != "-e")
            Assert.Equal("/valid\n", result.StdOut);
    }

    [Fact]
    public async Task ExistingModeChecksTheTargetOnceForDuplicateOperands()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        // One shared parent directory and one shared target existence check.
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var invocation = new CommandInvocation("readlink",
            [ShellValue.FromText("-e"), ShellValue.FromText("/a/b"), ShellValue.FromText("/a/b")],
            currentDirectory: ShellPath.Root, [], null, null, null);
        var tool = Assert.IsType<Readlink>(Readlink.TryParse(invocation));

        var code = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(0, code);
        Assert.Equal(new[] { "/a", "/a/b" }, Assert.Single(host.PathInfoBatches).Select(path => path.Path));
        Assert.Equal("/a/b\n/a/b\n", Encoding.UTF8.GetString(Assert.Single(host.Appends).Content));
    }

    [Theory]
    [InlineData("-e", "/a/b", 0)]
    [InlineData("-f", "/a/b/", 1)]
    public async Task CanonicalizeRecognizesSpecialFilesButRejectsDirectoryTraversal(string mode, string path, int exitCode)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Other));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var invocation = new CommandInvocation("readlink",
            new[] { mode, path }.Select(ShellValue.FromText).ToArray(),
            currentDirectory: ShellPath.Root, [], null, null, null);
        var tool = Assert.IsType<Readlink>(Readlink.TryParse(invocation));

        Assert.Equal(exitCode, await tool.ExecuteAsync(host, CancellationToken.None));
        if (exitCode == 0)
            Assert.Equal("/a/b\n", Encoding.UTF8.GetString(Assert.Single(host.Appends).Content));
        else
            Assert.Empty(host.Appends);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CanonicalizeDoesNotTreatLookupFailureAsMissingLeaf(bool parentFails)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        if (parentFails)
            host.EnqueuePathInfoError(new OperationError("Permission denied\n"));
        else
            host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        if (parentFails)
            host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Missing));
        else
            host.EnqueuePathInfoError(new OperationError("Permission denied\n"));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var invocation = new CommandInvocation("readlink",
            new[] { "-fv", "/a/b/" }.Select(ShellValue.FromText).ToArray(),
            currentDirectory: ShellPath.Root, [], null, null, null);
        var tool = Assert.IsType<Readlink>(Readlink.TryParse(invocation));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        var append = Assert.Single(host.Appends);
        Assert.Equal(FileDescriptor.StdErr, append.Descriptor);
        Assert.Equal("readlink: /a/b/: Permission denied\n", Encoding.UTF8.GetString(append.Content));
    }

    [Fact]
    public async Task PropagatesOutputFailureAndCancellation()
    {
        var invocation = new CommandInvocation("readlink", [ShellValue.FromText("-m"), ShellValue.FromText("/file")],
            currentDirectory: ShellPath.Root, [], null, null, null);
        var tool = Assert.IsType<Readlink>(Readlink.TryParse(invocation));
        var host = new TestOperationVisitor([]);
        host.EnqueueAppendResult(DescriptorWriteResult.Failure(new OperationError("Write failed\n")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(host, new CancellationToken(true)));
    }
}
