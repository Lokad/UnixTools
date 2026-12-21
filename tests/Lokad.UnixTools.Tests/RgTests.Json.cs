using System.Text;
using System.Text.Json;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools.Rg;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    [Theory]
    [InlineData("-F")]
    [InlineData("-U")]
    public async Task Rg_JsonEventsIncludeBytePositionsAndUnterminatedContext(string mode)
    {
        var host = new MockFileSystem();
        host.AddFile("/input", "na\néred red\nblue");
        host.AddFile("/missing-match", "miss\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg",
            "-c", "--json", "-IoC1", "-M1", mode, "red", "/input", "/missing-match")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        var records = host.GetOutput(FileDescriptor.StdOut).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var events = records.Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
        Assert.Equal(["begin", "context", "match", "context", "end", "summary"],
            events.Select(item => item.GetProperty("type").GetString()));
        var data = events.Select(item => item.GetProperty("data")).ToArray();
        Assert.All(data[..5], item => Assert.Equal("/input", item.GetProperty("path").GetProperty("text").GetString()));
        Assert.Equal("na\n", data[1].GetProperty("lines").GetProperty("text").GetString());
        Assert.Empty(data[1].GetProperty("submatches").EnumerateArray());
        var match = data[2];
        Assert.Equal("éred red\n", match.GetProperty("lines").GetProperty("text").GetString());
        Assert.Equal(2, match.GetProperty("line_number").GetInt32());
        Assert.Equal(3, match.GetProperty("absolute_offset").GetInt64());
        var hits = match.GetProperty("submatches").EnumerateArray().ToArray();
        Assert.Equal([2, 6], hits.Select(hit => hit.GetProperty("start").GetInt32()));
        Assert.Equal([5, 9], hits.Select(hit => hit.GetProperty("end").GetInt32()));
        Assert.All(hits, hit => Assert.Equal("red", hit.GetProperty("match").GetProperty("text").GetString()));
        Assert.Equal("blue", data[3].GetProperty("lines").GetProperty("text").GetString());
        Assert.Equal(JsonValueKind.Null, data[4].GetProperty("binary_offset").ValueKind);
        var file = data[4].GetProperty("stats");
        Assert.Equal(17, file.GetProperty("bytes_searched").GetInt64());
        Assert.Equal(records.Take(4).Sum(line => Encoding.UTF8.GetByteCount(line) + 1),
            file.GetProperty("bytes_printed").GetInt64());
        var total = data[5].GetProperty("stats");
        Assert.Equal(2, total.GetProperty("searches").GetInt32());
        Assert.Equal(1, total.GetProperty("searches_with_match").GetInt32());
        Assert.Equal(22, total.GetProperty("bytes_searched").GetInt64());
        Assert.Equal(1, total.GetProperty("matched_lines").GetInt64());
        Assert.Equal(2, total.GetProperty("matches").GetInt64());
        Assert.True(data[5].GetProperty("elapsed_total").GetProperty("secs").GetInt64() >= 0);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(98304)]
    [InlineData(98305)]
    [InlineData(98306)]
    public async Task Rg_JsonMalformedUtf8SurvivesBase64BufferBoundaries(int length)
    {
        var memory = new MemoryGovernor(2 * 1024 * 1024);
        var host = new MockFileSystem { MemoryBudget = memory };
        byte[] bytes = [(byte)'x', .. Enumerable.Repeat((byte)0xff, length), (byte)'\n'];
        host.SetStandardInputBytes(bytes);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--json", "-FN", "x", "-")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        var events = JsonEventsOf(host);
        Assert.Equal(4, events.Length);
        var match = events[1].GetProperty("data");
        Assert.Equal("<stdin>", match.GetProperty("path").GetProperty("text").GetString());
        Assert.Equal(JsonValueKind.Null, match.GetProperty("line_number").ValueKind);
        Assert.Equal(bytes, match.GetProperty("lines").GetProperty("bytes").GetBytesFromBase64());
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, memory.ReservedBytes);
    }

    [Theory]
    [InlineData("-FU")]
    [InlineData("-U")]
    public async Task Rg_JsonMultilineMatchesSpanCompleteRecords(string mode)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("x\nred\nblue\nred\nblue");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--json", mode, "d\nbl", "-")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        var events = JsonEventsOf(host);
        Assert.Equal(5, events.Length);
        var match = events[1].GetProperty("data");
        Assert.Equal("red\nblue\n", match.GetProperty("lines").GetProperty("text").GetString());
        var hit = Assert.Single(match.GetProperty("submatches").EnumerateArray());
        Assert.Equal("d\nbl", hit.GetProperty("match").GetProperty("text").GetString());
        Assert.Equal(2, hit.GetProperty("start").GetInt32());
        Assert.Equal(6, hit.GetProperty("end").GetInt32());
        Assert.Equal(4, events[2].GetProperty("data").GetProperty("line_number").GetInt32());
        var stats = events[^1].GetProperty("data").GetProperty("stats");
        Assert.Equal(4, stats.GetProperty("matched_lines").GetInt32());
        Assert.Equal(2, stats.GetProperty("matches").GetInt32());
    }

    [Theory]
    [InlineData("red", "-q", 0, 3)]
    [InlineData("blue", "-F", 1, 0)]
    public async Task Rg_JsonSummaryAloneWhenQuietOrNoMatch(string pattern, string mode, int status, int count)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("red red\nred\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--json", mode, pattern, "-")));

        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        var summary = Assert.Single(JsonEventsOf(host));
        Assert.Equal("summary", summary.GetProperty("type").GetString());
        Assert.Equal(count, summary.GetProperty("data").GetProperty("stats").GetProperty("matches").GetInt32());
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-F", "hit\n", 3)]
    [InlineData("-U", "hit\n", 3)]
    [InlineData("--null-data", "hit\0", -1)]
    public async Task Rg_JsonReportsBinaryOffsetsAndRecordFraming(string mode, string expected, int binaryOffset)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("hit\0hit\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--json", mode, "hit", "-")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        var events = JsonEventsOf(host);
        Assert.Equal(5, events.Length);
        Assert.Equal(expected, events[1].GetProperty("data").GetProperty("lines").GetProperty("text").GetString());
        Assert.Equal(4, events[2].GetProperty("data").GetProperty("absolute_offset").GetInt64());
        var offset = events[3].GetProperty("data").GetProperty("binary_offset");
        Assert.Equal(binaryOffset, offset.ValueKind == JsonValueKind.Null ? -1 : offset.GetInt32());
    }

    [Fact]
    public async Task Rg_JsonPreservesAnEmptyMatchAtUnterminatedEof()
    {
        var host = new MockFileSystem();
        host.SetStandardInput("abc");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--json", "$", "-")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        var match = JsonEventsOf(host)[1].GetProperty("data");
        Assert.Equal("abc", match.GetProperty("lines").GetProperty("text").GetString());
        Assert.Empty(match.GetProperty("submatches").EnumerateArray());
    }

    [Fact]
    public async Task Rg_JsonSummaryOutputFailureBeatsNoMatch()
    {
        var host = new MockFileSystem { AppendError = new OperationError("failed\n") };
        host.AddFile("/input", "miss\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--json", "hit", "/input")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(0, host.OpenFileCount);
    }

    private static JsonElement[] JsonEventsOf(MockFileSystem host) =>
        host.GetOutput(FileDescriptor.StdOut).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
}
