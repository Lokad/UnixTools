using System.Globalization;
using System.Text;
using System.Text.Unicode;

namespace Lokad.UnixTools.Benchmarks;

internal sealed partial class Fixtures
{
    private static Fixture Data(Dictionary<string, byte[]> files, int rows) =>
        new(files, rows, 0, files.Values.Sum(bytes => bytes.LongLength));

    // Generate the same intermediate columns as the Linux stages, before either clock starts.
    private async Task<Fixture> ProjectionAsync(Input input)
    {
        using var scratch = new Workspace(Create(Input.Events));
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        return input switch
        {
            Input.Services => Data(new() { ["services.txt"] = await Stage("cut -f3 events.tsv") }, scale.Rows),
            Input.SortedServices => Data(new() { ["services.sorted"] = await Stage("cut -f3 events.tsv | sort") }, scale.Rows),
            Input.Requests => Data(new() { ["requests.txt"] = await Stage("cut -f6 events.tsv") }, scale.Rows),
            Input.Columns => Data(new()
            {
                ["services.txt"] = await Stage("cut -f3 events.tsv"),
                ["durations.txt"] = await Stage("cut -f7 events.tsv")
            }, scale.Rows * 2),
            Input.Join => Data(new()
            {
                ["by-service.txt"] = await Stage("cut -f3,6 events.tsv | sort"),
                ["owners.txt"] = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Range(0, 37)
                    .Select(i => FormattableString.Invariant($"svc-{i:00} team-{i % 7}\n"))))
            }, scale.Rows + 37),
            _ => throw new ArgumentOutOfRangeException(nameof(input))
        };

        async Task<byte[]> Stage(string script)
        {
            var result = await Linux.RunAsync(new Command.Pipeline(script), scratch.Root, deadline.Token);
            if (result.Status != 0 || !result.Stderr.IsEmpty || result.Stdout.Span.Count((byte)'\n') != scale.Rows)
                throw new InvalidDataException($"Could not prepare {script}: {Encoding.UTF8.GetString(result.Stderr.Span)}");
            return result.Stdout.ToArray();
        }
    }

    private Fixture Parts(byte[] events)
    {
        var first = Array.IndexOf(events, (byte)'\n', events.Length / 3) + 1;
        var second = Array.IndexOf(events, (byte)'\n', events.Length * 2 / 3) + 1;
        return Data(new()
        {
            ["part-1.tsv"] = events[..first],
            ["part-2.tsv"] = events[first..second],
            ["part-3.tsv"] = events[second..]
        }, scale.Rows);
    }

    private Fixture Edited(Input input, byte[] original)
    {
        var changed = original.ToArray();
        if (input == Input.LastEdit)
            changed[^2] = (byte)'S';
        else
        {
            var next = 0;
            for (var i = 0; i < scale.Rows; i++)
            {
                if (i % 10_000 == 51) changed[next + 25] = (byte)'X';
                next = Array.IndexOf(changed, (byte)'\n', next) + 1;
            }
        }
        var name = input == Input.LastEdit ? "last-edit.tsv" : "new.tsv";
        return Data(new() { ["old.tsv"] = original, [name] = changed }, scale.Rows * 2);
    }

    private Fixture Keys()
    {
        var all = new byte[scale.Rows * 9];
        var old = new byte[all.Length];
        var used = 0;
        for (var i = 0; i < scale.Rows; i++)
        {
            var key = all.AsSpan(i * 9, 9);
            if (!Utf8.TryWrite(key, CultureInfo.InvariantCulture, $"{i:00000000}\n", out var written) || written != 9)
                throw new InvalidOperationException("Key width changed.");
            if (i % 17 == 0) continue;
            key.CopyTo(old.AsSpan(used));
            used += 9;
        }
        return Data(new() { ["old.keys"] = old[..used], ["new.keys"] = all }, scale.Rows + used / 9);
    }
}
