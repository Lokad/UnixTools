using Lokad.ContentAddr.Memory;

namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class ArchiveExtractionTestsEndToEnd
{
    [Theory]
    [InlineData("tar -cf /archive /src", "tar -xf /archive", "/tmp/copy")]
    [InlineData("tar -czf /archive /src", "tar -xzf /archive", "/tmp/copy")]
    [InlineData("tar -cf /archive /src", "cat /archive | tar -xf -", "/tmp/copy")]
    [InlineData("zip -r /archive /src", "unzip /archive", "/tmp/copy")]
    [InlineData("zip -r /archive /src", "cat /archive.zip | unzip -", "/tmp/copy")]
    [InlineData("zip -r /archive /src", "unzip /archive -d out", "/tmp/copy/out")]
    [InlineData("zip -r /archive /src", "unzip /archive -d /out", "/out")]
    public async Task ExtractionAfterCd_PreservesOriginals(
        string create, string extract, string destination)
    {
        var tree = EndToEndHarness.BuildTree(["/src/empty"], [("/src/a.txt", "original\n")]);
        var script = string.Join('\n',
            "mkdir -p /tmp/copy &&",
            $"{create} &&",
            "printf 'changed\\n' > /src/a.txt &&",
            "cd /tmp/copy &&",
            extract);
        await using var result = await EndToEndHarness.RunScriptAsync(script, tree, new MemoryStore());

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal("changed\n", await EndToEndHarness.ReadFileAsync(result.Host, "/src/a.txt"));
        Assert.Equal("original\n", await EndToEndHarness.ReadFileAsync(result.Host, destination + "/src/a.txt"));
        Assert.True(await EndToEndHarness.DirectoryExistsAsync(result.Host, destination + "/src/empty"));
    }
}
