# Linux benchmark evidence for c2fd82a

The [benchmark guide](../../../docs/BENCHMARKS.md) explains the workload selection, results and limitations. The reports below cover 40 jobs at three sizes on each runtime. Each verified timing attempt has 15 alternating pairs. Failed verification stops that case before timing. A repeat replaces the original timing in the report, and both attempts remain in the JSON.

| Runtime | Verified | Conclusive at small / medium / large | Inconclusive | Failed | Evidence |
| --- | ---: | ---: | ---: | ---: | --- |
| .NET 10.0.15 | 118 | 27 / 25 / 35 | 31 | 2 | [Report](net10.0.md) · [Raw pairs](net10.0.json) |
| .NET 11.0.0 | 118 | 36 / 28 / 33 | 21 | 2 | [Report](net11.0.md) · [Raw pairs](net11.0.json) |

The two failures per runtime are the medium and large `patch` outputs. Input identities and Linux results matched across runtimes. JSON contains all 309 attempts with command text, input identities, output digests, host operations, executable versions, elapsed times and memory observations. Formatting puts each pair on one line. The Markdown reports use renderer `e8bc57d`. All timings predate that reporting change and use clean Release build `c2fd82ab642ea9149a4e6dfb6e83de1309af3a25`.

## Reproduction

The runs used NixOS 26.05, SDK 11.0.100 and logical CPUs 20–27. Both processes inherited the same affinity. We sampled CPU utilization over three seconds at the boundaries. The selected CPUs were 1.54% busy before .NET 11, 6.12% immediately afterwards and 1.33% on the next reading. Before and after .NET 10 they were 1.87% and 0.92% busy. This sampling cannot rule out interference during individual jobs.

To collect new evidence from a clean checkout of the measured source, follow the [build instructions](../../../docs/BENCHMARKS.md#running-the-suite) and run these commands from the repository root. Choose a quiet CPU set on the measurement machine. Each comparison on this revision returns status 1 for the recorded `patch` differences.

```sh
dotnet build Lokad.UnixTools.slnx -c Release --no-restore
taskset -c 20-27 dotnet benchmarks/bin/Release/net11.0/Lokad.UnixTools.Benchmarks.dll compare --scale all --out tmp/net11.0.json
taskset -c 20-27 dotnet benchmarks/bin/Release/net10.0/Lokad.UnixTools.Benchmarks.dll compare --scale all --out tmp/net10.0.json
```

To regenerate the published reports with the current renderer, run the following from the repository root. The command needs no native reference programs.

```sh
results=benchmarks/results/2026-12-23-c2fd82a
for tf in net10.0 net11.0
do
    dotnet run --project benchmarks -c Release -f "$tf" -- report --input "$results/$tf.json" --out "tmp/$tf.md"
    cmp "$results/$tf.md" "tmp/$tf.md"
done
```

## Scale checks on .NET 11

The [diagnostic runs](diagnostics/) use the same build and pairing rules. For example, select `compare --scale intermediate --case numeric-sort --out tmp/intermediate.json`. These 15 additional jobs are separate from the 240 standard cases. Only the dense regular expression case remained noisy after a repeat.

The first three numeric columns show managed microseconds per row. The last two columns check whether allocation per row rises with input size.

| Job | 191,000 rows | 764,000 rows | 3,057,000 rows | B/row at 191,000 | B/row at 3,057,000 |
| --- | ---: | ---: | ---: | ---: | ---: |
| [Numeric sort](diagnostics/intermediate-numeric-sort.json) | 1.372 | 1.563 | 1.940 | 683.4 | 683.2 |
| [Sort services](diagnostics/intermediate-service-sort.json) | 0.638 | 0.874 | 1.007 | 193.0 | 192.7 |
| [Deduplicate IDs](diagnostics/intermediate-distinct.json) | 0.776 | 0.933 | 1.260 | 183.4 | 178.1 |
| [Rank services](diagnostics/intermediate-top-services.json) | 0.868 | 1.053 | 1.118 | 345.8 | 339.7 |
| [Project fields](diagnostics/intermediate-project.json) | 0.190 | 0.205 | 0.206 | 180.7 | 180.3 |
| [Project and count](diagnostics/intermediate-project-count.json) | 0.183 | 0.179 | 0.197 | 139.5 | 136.9 |
| [Transfer and count](diagnostics/intermediate-transfer-count.json) | 0.015 | 0.016 | 0.015 | 4.0 | 2.0 |

Time per sorted record increases while allocation per record remains roughly constant. A comparison sort can require more work per record as input grows. These observations alone cannot identify the cause. The full ranking pipeline wrote 42,799,110 bytes across pipes on large and only 150 bytes on stdout.

- **Tail.** At [764,000 rows](diagnostics/intermediate-recent.json) the host offered 1,024 reads for `tail -n 100`. At 3,057,000 rows it offered 268,441,962 bytes over 4,097 reads and captured 8,780 bytes of output. The 48.4× ratio on .NET 11 represents 57 ms of extra elapsed time. The large .NET 10 result was inconclusive.
- **Frequent matches.** With 38,200 errors in 191,000 rows, [counting](diagnostics/dense-error-count.json) took 55.5 ms. Printing identical rows took [77.8 ms with grep](diagnostics/dense-error-rows.json) and [41.5 ms with sed](diagnostics/dense-error-sed.json), with 38,200 and 104 writes respectively. [Ranking errors](diagnostics/dense-error-summary.json) took 123 ms. The [regex run](diagnostics/dense-regexp.json) has no reliable ratio.
- **Directory shape.** The medium search opened 3,751 files and issued 21 listing calls. [More branches](diagnostics/wide-search-tree.json) raised the listing count to 79 and [six extra levels](diagnostics/deep-search-tree.json) raised it to 81. Both variants retained the same open count.

## Allocation attribution on .NET 11

The [allocation samples](profile.csv) come from an instrumented copy of `c2fd82a`. After verifying each job against Linux, we ran three more managed invocations with a fresh host, reset the counters before each and checked the output after each. The table gives medians in MiB on the large fixture. The profile supplies no timing comparisons.

| Job | Total | Capture growth | Record list growth | Key arrays |
| --- | ---: | ---: | ---: | ---: |
| `numeric-sort` | 1,991.70 | 1,023.45 | 384.00 | 233.23 |
| `service-sort` | 561.81 | 63.94 | 384.00 | 0.00 |
| `distinct` | 519.27 | 0.94 | 384.00 | 0.00 |
| `top-services` | 990.50 | 0.00 | 384.01 | 0.00 |
| `concatenate` | 1,024.42 | 1,023.94 | 0.00 | 0.00 |
| `project` | 525.71 | 127.93 | 0.00 | 0.00 |
| `project-count` | 398.97 | 0.00 | 0.00 | 0.00 |
| `transfer-count` | 5.50 | 0.00 | 0.00 | 0.00 |

For each category we measured `GC.GetAllocatedBytesForCurrentThread()` around a synchronous operation and accumulated the differences across threads. The three sites were the replacement buffer in [AccumulatorBuffer.WriteAsync](../../../tests/Lokad.UnixTools.Tests/Fixtures/Hosting/Files/AccumulatorBuffer.cs), `lines.Add` in [Sort.CollectAsync](../../../src/Lokad.UnixTools/Tools/Sort.cs) after constructing the entry, and the three array initializers in [KeyReader.Create](../../../src/Lokad.UnixTools/Tools/Sort.Keys.cs). The total uses the regular process-wide allocation counter. These are cumulative allocations, including replaced buffers. They exclude fixture setup. Other allocations remain unattributed.

The service sort and unique sort skip the selected-key arrays and still grow a large record list. The concatenation control shows how much the example host spends capturing a 256 MiB result even without sorting. The projection pipeline reduces capture costs while retaining substantial per-record allocations.
