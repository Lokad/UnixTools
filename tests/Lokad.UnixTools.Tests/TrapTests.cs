using Lokad.UnixTools.Tests.EndToEnd;
using Lokad.UnixTools.Tree;

namespace Lokad.UnixTools.Tests;

public sealed class TrapTests
{
    // Expected output/status checked against Bash. Signal registrations never affect the host process.
    [Theory]
    [InlineData("trap 'echo cleanup:$?' EXIT; true", 0, "cleanup:0\n")]
    [InlineData("trap 'echo cleanup:$?' 0; false", 1, "cleanup:1\n")]
    [InlineData("trap 'false' EXIT; exit 7", 7, "")]
    [InlineData("trap 'false; exit' EXIT; exit 7", 7, "")]
    [InlineData("trap 'exit 9' EXIT; exit 7", 9, "")]
    [InlineData("trap 'return 3' EXIT; f() { exit 7; }; f", 3, "")]
    [InlineData("trap 'false; return' EXIT; f() { exit 7; }; f", 7, "")]
    [InlineData("f() { false; return; }; trap 'f; echo helper:$?' EXIT; exit 7", 7, "helper:7\n")]
    [InlineData("f() { local lock=local; trap 'echo $lock:$?' EXIT; exit 7; }; f", 7, "local:7\n")]
    [InlineData("f() { local lock=local; trap 'echo $lock:$?' EXIT; lock=temporary exit 7; }; f", 7, "temporary:7\n")]
    [InlineData("trap 'echo parent' EXIT; (echo child); (trap 'echo inner' EXIT; false); echo after", 0, "child\ninner\nafter\nparent\n")]
    [InlineData("trap 'echo parent' EXIT; x=$(trap 'echo child' EXIT; echo value); printf '%s\\n' \"$x\"", 0, "value\nchild\nparent\n")]
    [InlineData("trap 'echo parent' EXIT; trap 'echo stage' EXIT | cat", 0, "stage\nparent\n")]
    [InlineData("trap 'echo old' EXIT; trap '' EXIT", 0, "")]
    [InlineData("trap 'echo old' EXIT; trap 0; trap -p", 0, "")]
    [InlineData("trap 'echo old' EXIT; trap 0 1; trap -p", 0, "")]
    [InlineData("trap 'trap \"echo replacement\" EXIT; echo first' EXIT", 0, "first\n")]
    [InlineData("trap 'echo parent' EXIT; exec true", 0, "")]
    [InlineData("trap 'echo parent' EXIT; exec sh -c 'exit 126'", 126, "")]
    [InlineData("trap 'echo parent' EXIT; exec sh -c 'exit 127'", 127, "")]
    [InlineData("trap 'echo cleanup' EXIT; { exit 7; } >&2", 7, "cleanup\n")]
    [InlineData("trap 'x=$(false; exit); echo child:$?' EXIT; exit 7", 7, "child:7\n")]
    [InlineData("f() { trap 'echo child' EXIT; false; return; }; trap 'x=$(f); echo child:$x:$?' EXIT; exit 7", 7, "child::7\n")]
    [InlineData("trap 'x=$(trap \"echo child\" EXIT; exit 3); echo child:$x:$?' EXIT; exit 7", 7, "child::3\n")]
    [InlineData("f() { trap 'echo child' EXIT; false; return; }; trap 'true | f; echo pipeline:$?' EXIT; exit 7", 7, "pipeline:7\n")]
    [InlineData("trap 'true | { trap \"echo child\" EXIT; false; exit; }; echo pipeline:$?' EXIT; exit 7", 7, "child\npipeline:1\n")]
    [InlineData("trap '(trap \"echo child\" EXIT; false; exit); echo subshell:$?' EXIT; exit 7", 7, "child\nsubshell:1\n")]
    public async Task ExitHandlersRespectStatusAndShellScope(string script, int status, string stdout)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(script, TreeSource.Empty());

        Assert.Equal(status, result.ExitCode);
        Assert.Equal(stdout, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("trap 'echo lock:$lock:$?' EXIT; lock=temporary exec missing-command", "lock:temporary:127\n")]
    [InlineData("trap 'echo lock:$lock:$?' EXIT; f() { local lock=held; exec missing-command; }; f", "lock:held:127\n")]
    [InlineData("trap 'echo lock:$lock:$?' EXIT; f() { local lock=held; lock=temporary exec missing-command; }; f", "lock:temporary:127\n")]
    [InlineData("trap 'echo cleanup' EXIT; exec ./missing-script", "")]
    public async Task ExecLookupFailuresRunCleanupBeforeLosingBindings(string script, string stdout)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(script, TreeSource.Empty());

        Assert.Equal(127, result.ExitCode);
        Assert.Equal(stdout, result.StdOut);
        Assert.NotEmpty(result.StdErr);
    }

    [Fact]
    public async Task RegistrationAndResetAllowMigrationScriptsToChain()
    {
        const string migration = "mkdir /lock; trap 'rmdir /lock' EXIT HUP INT TERM; rmdir /lock; trap - EXIT HUP INT TERM";
        var tree = EndToEndHarness.BuildTree([("/migration.sh", migration)]);

        await using var result = await EndToEndHarness.RunScriptAsync("sh /migration.sh && echo next; test ! -d /lock", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("next\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task ScriptFailureCleansUpBeforeReturningToCaller()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/migration.sh", "mkdir /lock; trap 'rmdir /lock; echo cleaned:$?' EXIT HUP INT TERM; exit 7")]);

        await using var result = await EndToEndHarness.RunScriptAsync("sh /migration.sh; echo caller:$?; test ! -d /lock", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("cleaned:0\ncaller:7\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task SourceRegistrationRemainsUntilTheCallingShellExits()
    {
        var tree = EndToEndHarness.BuildTree([("/setup.sh", "trap 'echo cleanup' EXIT; echo sourced")]);

        await using var result = await EndToEndHarness.RunScriptAsync("source /setup.sh; echo caller", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("sourced\ncaller\ncleanup\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task ListingsRoundTripAndChildRegistrationsStayLocal()
    {
        const string script = "trap 'echo parent' EXIT; (trap -p); saved=$(trap -p EXIT); "
            + "(trap 'echo hup' HUP; trap -p); trap - EXIT; eval \"$saved\"; trap -p TERM";

        await using var result = await EndToEndHarness.RunScriptAsync(script, TreeSource.Empty());

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("trap -- 'echo parent' EXIT\ntrap -- 'echo hup' SIGHUP\nparent\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task ConditionsSupportAliasesAndPreserveRequestedListingOrder()
    {
        const string script = "trap 'echo cleanup' 0 sigterm SIGINT hup; trap -p TERM EXIT HUP; trap - EXIT HUP INT TERM";

        await using var result = await EndToEndHarness.RunScriptAsync(script, TreeSource.Empty());

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("trap -- 'echo cleanup' SIGTERM\ntrap -- 'echo cleanup' EXIT\ntrap -- 'echo cleanup' SIGHUP\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task ListingPreservesQuotedActionBytes()
    {
        const string script = """trap "printf '%s\n' \"can't\"" EXIT; saved=$(trap -p); trap - EXIT; eval "$saved";""";

        await using var result = await EndToEndHarness.RunScriptAsync(script, TreeSource.Empty());

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("can't\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("exec > /log; trap 'echo cleanup' EXIT; { exit 7; } >&2", "cleanup\n", "")]
    [InlineData("trap 'echo cleanup' EXIT; f() { exit 7; }; f > /log", "cleanup\n", "")]
    [InlineData("trap 'echo cleanup' EXIT; f() { exit 7 >&2; }; f > /log", "", "cleanup\n")]
    [InlineData("trap 'echo cleanup' EXIT; f() { { exit 7; } > /log; }; f", "cleanup\n", "")]
    public async Task CleanupUsesActiveShellRedirections(string script, string log, string stderr)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(script, TreeSource.Empty());

        Assert.Equal(7, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Equal(stderr, result.StdErr);
        var content = await result.Host.FileTree.GetFileContentAsync("/log", CancellationToken.None);
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(log), content.InlineContent.ToArray());
    }

    [Theory]
    [InlineData("trap 'echo child' invalid")]
    [InlineData("trap - invalid")]
    public async Task FailedMutationsDiscardInheritedListings(string mutation)
    {
        var script = "trap 'echo parent' EXIT; (" + mutation + "; eval \"$(trap -p)\")";

        await using var result = await EndToEndHarness.RunScriptAsync(script, TreeSource.Empty());

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("parent\n", result.StdOut);
        Assert.Contains("trap: invalid: invalid signal specification", result.StdErr);
    }

    [Fact]
    public async Task InvalidConditionsReportFailureWithoutDiscardingValidRegistrations()
    {
        await using var result = await EndToEndHarness.RunScriptAsync("trap 'echo cleanup' EXIT invalid HUP; echo status:$?", TreeSource.Empty());

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("status:1\ncleanup\n", result.StdOut);
        Assert.Contains("trap: invalid: invalid signal specification", result.StdErr);
    }

    [Fact]
    public async Task TrapParticipatesInBuiltinLookupAndHelp()
    {
        await using var result = await EndToEndHarness.RunScriptAsync("command -v trap; help trap; builtin trap 'echo cleanup' EXIT", TreeSource.Empty());

        Assert.Equal(0, result.ExitCode);
        Assert.StartsWith("trap\ntrap:", result.StdOut);
        Assert.Contains("local", result.StdOut);
        Assert.EndsWith("cleanup\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("trap -")]
    [InlineData("trap ''")]
    public async Task MissingConditionsAreUsageErrors(string script)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(script, TreeSource.Empty());

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("trap:", result.StdErr);
    }

    [Fact]
    public async Task TrapHelpUsesStandardOutput()
    {
        await using var result = await EndToEndHarness.RunScriptAsync("trap --help", TreeSource.Empty());

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("EXIT", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task HandlerExpansionFailurePreservesOriginalExitStatus()
    {
        await using var result = await EndToEndHarness.RunScriptAsync("trap 'echo ${missing:?bad}' EXIT; exit 7", TreeSource.Empty());

        Assert.Equal(7, result.ExitCode);
        Assert.Contains("missing: bad", result.StdErr);
    }
}
