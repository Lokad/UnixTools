using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class FindReferenceTests
{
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
