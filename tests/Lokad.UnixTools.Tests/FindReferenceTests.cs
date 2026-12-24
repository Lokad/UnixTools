using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class FindReferenceTests
{
    [Theory]
    [InlineData("-anewer", "a\n")]
    [InlineData("-neweram", "a\n")]
    [InlineData("-cnewer", "")]
    [InlineData("-newercm", "")]
    [InlineData("-newerma", "")]
    [InlineData("-newermc", "a\n")]
    [InlineData("-newerac", "a\n")]
    [InlineData("-newerca", "")]
    public async Task NewerSelectsEachSideAndBatchesTheReference(string predicate, string expected)
    {
        var files = new MockFileSystem();
        var host = new TestOperationVisitor([]) { FileHost = files };
        host.EnqueuePathInfo(Times(1, 2, 0));
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueuePathInfo(Times(2, 3, 1));
        Assert.Equal(0, await RunAsync(host, "a", "-newermm", "ref", predicate, "ref"));
        Assert.Equal(expected, files.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(files.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(["/ref", "/a", "/a"], host.PathInfoRequests.Select(request => request.Path));
    }

    [Theory]
    [InlineData("-newerat", "@0", "a\n")]
    [InlineData("-newerat", "@2", "")]
    [InlineData("-newerct", "@0", "")]
    [InlineData("-newerct", "@-1", "a\n")]
    [InlineData("-printf", "%A@ %C@ %T@", "2.0000000000 0.0000000000 1.0000000000")]
    [InlineData("-printf", "%AY %CY %TY", "1970 1970 1970")]
    public async Task DatePredicatesAndFormattingUseIndependentTimestamps(string option, string argument, string expected)
    {
        var files = new MockFileSystem();
        var host = new TestOperationVisitor([]) { FileHost = files };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueuePathInfo(Times(1, 2, 0));
        Assert.Equal(0, await RunAsync(host, "a", option, argument));
        Assert.Equal(expected, files.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(files.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(2, host.PathInfoRequests.Count);
    }

    [Theory]
    [InlineData("-amin 1", "a\n")]
    [InlineData("-cmin 1", "")]
    [InlineData("-cmin +1", "a\n")]
    [InlineData("-atime 0 -ctime 0", "a\n")]
    [InlineData("-ctime 0 -daystart -ctime 1", "a\n")]
    [InlineData("-daystart -atime 0", "a\n")]
    [InlineData("-amin -1 -amin 1 -cmin +1 -mtime +1", "a\n")]
    public async Task AgesUseSelectedTimestampsAndOneVisit(string predicates, string expected)
    {
        var clock = new DateTestClock { Now = DateTimeOffset.UnixEpoch.AddHours(12) };
        var files = new MockFileSystem();
        var host = new TestOperationVisitor([]) { FileHost = files };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueuePathInfo(Times(-172800, 43170, -60));
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", ["a", .. predicates.Split(' ')])));
        Assert.Equal(0, await tool.ExecuteAsync(host, clock, CancellationToken.None));
        Assert.Equal(expected, files.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(files.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(2, host.PathInfoRequests.Count);
    }

    [Theory]
    [InlineData("!", "-amin", "1", "-delete")]
    [InlineData("-cmin", "1", "-o", "-delete")]
    [InlineData("!", "-atime", "0", "-delete")]
    [InlineData("-ctime", "0", "-o", "-delete")]
    [InlineData("!", "-newerat", "@0", "-delete")]
    [InlineData("-newerct", "@0", "-o", "-delete")]
    [InlineData("!", "-anewer", "ref", "-delete")]
    [InlineData("-delete", "-o", "-newerma", "ref")]
    public async Task UnknownFileTimeCannotAuthorizeDeletion(params string[] expression)
    {
        var files = new MockFileSystem();
        var host = new TestOperationVisitor([]) { FileHost = files };
        if (expression.Contains("ref"))
            host.EnqueuePathInfo(Info(FileAccessRights.Read, null));
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueuePathInfo(Info(FileAccessRights.Read, null));

        Assert.Equal(1, await RunAsync(host, ["a", .. expression]));
        Assert.Contains("time unavailable", files.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.DeleteFileRequests);
    }

    [Fact]
    public async Task FormattingUnknownFileTimesDoesNotInventEpochValues()
    {
        var files = new MockFileSystem();
        var host = new TestOperationVisitor([]) { FileHost = files };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueuePathInfo(Info(FileAccessRights.Read, null));
        Assert.Equal(0, await RunAsync(host, "a", "-printf", "%a %c %A@ %C@ %T@"));
        Assert.Equal("- - - - 0.0000000000", files.GetOutput(FileDescriptor.StdOut));
    }

    private static FilePathInfo Times(int modified, int accessed, int changed) =>
        new(FilePathKind.File, new FileMetadata(0, DateTimeOffset.FromUnixTimeSeconds(modified),
            FileAccessRights.Read, DateTimeOffset.FromUnixTimeSeconds(changed), DateTimeOffset.FromUnixTimeSeconds(accessed),
            null, null, null));

    [Fact]
    public async Task NewerIsStrictAndUsesTheReferenceBeforeAnyVisits()
    {
        var host = new MockFileSystem();
        var time = DateTimeOffset.UnixEpoch;
        host.AddFile("/stamp", "", time);
        host.AddFile("/d/before", "", time.AddTicks(-1));
        host.AddFile("/d/equal", "", time);
        host.AddFile("/d/after", "", time.AddTicks(1));
        host.BeforeListDirectory = _ => host.AddFile("/stamp", "", time.AddDays(1));

        Assert.Equal(0, await RunAsync(host, "d", "-type", "f", "-newer", "stamp", "-newer", "stamp"));
        Assert.Equal("d/after\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal("/stamp", Assert.Single(host.PathInfoBatches[0].Paths).Path);
        Assert.Single(host.PathInfoBatches.SelectMany(batch => batch.Paths), path => path.Path == "/stamp");
        Assert.All(host.PathInfoBatches, batch => Assert.NotEqual(FilePathInfoRequest.MetadataWithExactSize, batch.Request));
    }

    [Fact]
    public async Task SharedReferenceStillRequiresIdentityForSameFile()
    {
        var files = new MockFileSystem();
        var host = new TestOperationVisitor([]) { FileHost = files };
        host.EnqueuePathInfo(Times(1, 2, 0));

        Assert.Equal(1, await RunAsync(host, "a", "-newer", "stamp", "-samefile", "stamp"));
        Assert.Contains("identity unavailable", files.GetOutput(FileDescriptor.StdErr));
        Assert.Single(host.PathInfoRequests);
    }

    [Fact]
    public async Task MissingReferencePrecedesShortCircuitAndEffects()
    {
        var host = new MockFileSystem();
        host.AddFile("/input", "unchanged");

        Assert.Equal(1, await RunAsync(host, "input", "-false", "-newer", "missing", "-o", "-delete"));
        Assert.Contains("missing", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("unchanged", host.ReadFile("/input"));
        Assert.Equal("/missing", Assert.Single(Assert.Single(host.PathInfoBatches).Paths).Path);
    }

    [Theory]
    [InlineData("-P", FileLinkFollowing.NoFollow)]
    [InlineData("-L", FileLinkFollowing.Follow)]
    [InlineData("-H", FileLinkFollowing.Follow)]
    public async Task SameFileComparesIdentitiesInTheHostScope(string mode, FileLinkFollowing following)
    {
        var files = new MockFileSystem();
        var host = new TestOperationVisitor([]) { FileHost = files };
        var baseline = Info(FileAccessRights.Read, new FileIdentity(host, 1));
        host.EnqueuePathInfo(baseline);
        foreach (var info in new[] { baseline, Info(FileAccessRights.Read, new FileIdentity(files, 1)) })
        {
            if (mode != "-L")
                host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
            host.EnqueuePathInfo(info);
        }

        Assert.Equal(0, await RunAsync(host, mode, "a", "b", "-samefile", "stamp"));
        Assert.Equal("a\n", files.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(files.GetOutputBytes(FileDescriptor.StdErr));
        Assert.All(host.PathInfoRequests, lookup => Assert.Equal(following, lookup.LinkFollowing));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MissingIdentityCannotAuthorizeNegatedDeletion(bool missingReference)
    {
        var files = new MockFileSystem();
        var host = new TestOperationVisitor([]) { FileHost = files };
        host.EnqueuePathInfo(Info(FileAccessRights.Read, missingReference ? null : new FileIdentity(host, 1)));
        if (!missingReference)
        {
            host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
            host.EnqueuePathInfo(Info(FileAccessRights.Read, null));
        }

        Assert.Equal(1, await RunAsync(host, "a", "!", "-samefile", "stamp", "-delete"));
        Assert.Contains("identity unavailable", files.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.DeleteFileRequests);
    }

    [Theory]
    [InlineData(FilePathKind.SymbolicLink)]
    [InlineData(FilePathKind.File)]
    public async Task AccessTestsReuseEffectiveRightsAndFollowTheTarget(FilePathKind kind)
    {
        var files = new MockFileSystem();
        var host = new TestOperationVisitor([]) { FileHost = files };
        host.EnqueuePathInfo(FilePathInfo.FromKind(kind));
        host.EnqueuePathInfo(Info(FileAccessRights.Read | FileAccessRights.Execute, null));

        Assert.Equal(0, await RunAsync(host, "a", "-readable", "-executable", "!", "-writable"));
        Assert.Equal("a\n", files.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(2, host.PathInfoRequests.Count);
        Assert.Equal(kind == FilePathKind.SymbolicLink ? FileLinkFollowing.Follow : FileLinkFollowing.NoFollow,
            host.PathInfoRequests[1].LinkFollowing);
    }

    [Fact]
    public async Task ShortCircuitedAccessTestDoesNotReadMetadata()
    {
        var host = new TestOperationVisitor([]);
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));

        Assert.Equal(0, await RunAsync(host, "a", "-false", "-readable"));
        Assert.Single(host.PathInfoRequests);
    }

    private static FilePathInfo Info(FileAccessRights rights, FileIdentity? identity) =>
        new(FilePathKind.File, new FileMetadata(0, DateTimeOffset.UnixEpoch, rights, null, null, null, null, identity));

    private static Task<int> RunAsync(IShellHost host, params string[] arguments) =>
        Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", arguments))).ExecuteAsync(host, CancellationToken.None);
}
