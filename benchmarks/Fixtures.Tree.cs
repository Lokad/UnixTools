using System.Formats.Tar;
using System.Text;

namespace Lokad.UnixTools.Benchmarks;

internal sealed partial class Fixtures
{
    private Fixture Tree(Input input)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var matches = 0;
        if (input == Input.SourceTree)
            files.Add("src/.ignore", "generated/\n"u8.ToArray());
        var manifest = new StringBuilder();
        var nested = string.Concat(Enumerable.Repeat("/nested", scale.ExtraDepth));
        for (var i = 0; i < scale.Files; i++)
        {
            var name = FormattableString.Invariant($"record {i:00000}");
            if (input == Input.SourceTree)
            {
                var folder = i % 20 == 18 ? "generated" :
                    FormattableString.Invariant($"area{i % scale.Branches}{nested}/part{i / scale.Branches % 50}");
                var ext = i % 5 == 4 ? ".txt" : ".cs";
                var marker = i % 101 == 0;
                if (marker && ext == ".cs" && folder != "generated") matches++;
                var comment = marker ? "TODO review" : "reviewed";
                files.Add($"src/{folder}/{name}{ext}",
                    Encoding.UTF8.GetBytes(FormattableString.Invariant($"// {comment}\ninternal class Item{i} {{ }}\n")));
            }
            else
            {
                var path = $"exports/{name}.txt";
                files.Add(path, Encoding.ASCII.GetBytes(name + "\n"));
                if (input == Input.Usage) manifest.Append(path).Append('\0');
            }
        }
        if (input == Input.Usage)
            files.Add("paths.nul", Encoding.UTF8.GetBytes(manifest.ToString()));
        return new Fixture(files, 0, matches, files.Values.Sum(bytes => bytes.LongLength));
    }

    private Fixture Reports(Input input)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var selection = new StringBuilder();
        var random = new Random(153);
        long total = 0;
        for (var i = 0; i < scale.Files; i++)
        {
            var name = FormattableString.Invariant($"reports/day-{i % 100:00}/report {i:00000}.bin");
            var data = new byte[i % 100 == 0 ? 32768 : 256 + i % 1024];
            random.NextBytes(data);
            total += data.Length;
            files.Add(name, data);
            if (i % 20 == 0) selection.Append(name).Append('\n');
        }
        if (input == Input.Reports) return new Fixture(files, 0, 0, total);

        using var buffer = new MemoryStream();
        using (var tar = new TarWriter(buffer, TarEntryFormat.Ustar, leaveOpen: true))
        {
            foreach (var (name, data) in files)
            {
                using var content = new MemoryStream(data, writable: false);
                tar.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, name)
                {
                    ModificationTime = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000),
                    DataStream = content
                });
            }
        }
        var archive = new Dictionary<string, byte[]> { ["input.tar"] = buffer.ToArray() };
        if (input == Input.Selection)
            archive.Add("selected.txt", Encoding.UTF8.GetBytes(selection.ToString()));
        return new Fixture(archive, 0, input == Input.Selection ? scale.Files / 20 : scale.Files, total);
    }
}
