# File output costs on Linux · 24 December 2026

**Keep CAS as the production benchmark.** The large `split` workload took 2.78× GNU time on .NET 10 and 2.92× on .NET 11. Both took 0.89× when only the output payloads moved to tmpfs. With the same line scanning, path checks and 306 output files, switching storage changed elapsed time by 271–290 ms.

For large `archive`, the CAS runs took 1.68–1.71× GNU time. With tmpfs the ratios fell to 1.09–1.12×. That leaves a gap of 23–31 ms for 50,000 input files. The archive contained 54,301,792 bytes of member data. UnixTools wrote 92,587,008 bytes and GNU wrote 92,590,080 bytes. The benchmark checks member order, names, kinds and contents. It allows differences in container encoding and padding.

Large `extract-selected` was already faster than GNU on this fixture, at 0.14–0.15× with CAS and 0.12–0.13× with tmpfs. Changing the backend reduced managed time by 13–14 ms.

All 24 timed cases matched Linux. The two backends produced the same verified outcomes, encoded lengths and host operation counts for every matched input. Seven of the 12 CAS cases exceeded 1.3× GNU time. Three of those exceeded 2×, all for `split`. No conclusive tmpfs case exceeded 1.3×. The .NET 11 CAS run of `split` and both tmpfs runs of selected extraction remained inconclusive at medium size after a repeat.

## Timings and managed allocations

| Workload | Size | .NET | CAS ms | Linux ms | CAS ratio | tmpfs ms | Linux ms | tmpfs ratio | CAS minus tmpfs ms | Allocation MiB, CAS → tmpfs |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `split` | large | 10 | 400.22 | 144.22 | 2.78× | 128.78 | 143.95 | 0.89× | +271.44 | 258.5 → 2.2 |
| `split` | large | 11 | 416.32 | 142.41 | 2.92× | 126.37 | 142.60 | 0.89× | +289.94 | 258.5 → 2.1 |
| `split` | medium | 10 | 25.73 | 10.91 | 2.36× | 7.86 | 10.80 | 0.73× | +17.87 | 16.2 → 0.2 |
| `split` | medium | 11 | 26.63 | 10.72 | ? | 7.31 | 10.45 | 0.70× | ? | 16.2 → 0.2 |
| `archive` | large | 10 | 427.07 | 249.27 | 1.71× | 283.84 | 252.56 | 1.12× | +143.23 | 534.1 → 192.3 |
| `archive` | large | 11 | 420.95 | 251.11 | 1.68× | 270.82 | 247.94 | 1.09× | +150.14 | 531.0 → 189.2 |
| `archive` | medium | 10 | 43.81 | 26.54 | 1.65× | 27.87 | 26.20 | 1.06× | +15.94 | 61.4 → 20.0 |
| `archive` | medium | 11 | 46.77 | 26.41 | 1.77× | 27.37 | 26.80 | 1.02× | +19.40 | 61.1 → 19.7 |
| `extract-selected` | large | 10 | 117.97 | 801.75 | 0.15× | 103.98 | 846.49 | 0.12× | +13.99 | 55.0 → 36.4 |
| `extract-selected` | large | 11 | 112.37 | 792.06 | 0.14× | 99.07 | 789.82 | 0.13× | +13.30 | 55.7 → 37.0 |
| `extract-selected` | medium | 10 | 9.08 | 13.40 | 0.68× | 11.94 | 13.39 | ? | ? | 5.6 → 3.8 |
| `extract-selected` | medium | 11 | 8.79 | 13.37 | 0.66× | 9.57 | 13.70 | ? | ? | 5.7 → 3.8 |

## What to optimize

1. **Keep `split` first for CAS throughput.** Both runs accepted 268,441,962 bytes in 4,402 writes for the large case. The [example descriptor](../../../tests/Lokad.UnixTools.Tests/Fixtures/Hosting/Files/BlobFileDescriptor.cs) stages each sub-1 MiB output and sends it to the store on close. The store hashes it and retains an exact array. The earlier [CPU sample](../2026-12-24-a2a8dbc/PROBES.md) also points to hashing and copying. Keep the content addresses, measure avoidable transfers and judge any change on CAS. The control gives little reason to change the line scanner.
2. **Target growth and final copying for `archive`.** One output grows past the inline threshold. [OutputStore](../../OutputStore.cs) accumulates bytes in a `MemoryStream` and copies its payload at commit when capacity exceeds length. Test a way to retain the bytes without repeated growth or a final full copy, preserving hashing, ownership, bounded staging and seekable reads. Measure both elapsed time and allocation. The earlier [chunked store test](../2026-12-24-a2a8dbc/PROBES.md) on `split` shows why reducing copies alone is insufficient evidence of a speedup.
3. **Keep selected extraction as a control.** The large job writes 2,500 selected files from 50,000 members. Its results apply to this selection pattern. Other jobs such as `rewrite` write to captured stdout. The host can copy or rename existing files without streaming the payload. This comparison makes no new timing claim about those workloads.

## Where the allocations go

A separate instrumented `verify --storage cas` run measured the [store's publication costs](publication.csv) on both runtimes. For each write we recorded the stream capacity before and after the write. Whenever capacity changed, including the first allocation, we summed the new capacity and the length of the existing prefix that had to survive growth. At commit we counted the bytes copied by `ToArray()`. The totals matched across runtimes and include only these backing arrays. No timing uses this instrumentation.

- Large `split` reached the store in 306 writes, one per output. Each array filled exactly. The arrays held 256.0 MiB in total, with no growth copies and no copy at commit. Selected extraction showed the same one-write pattern.
- Large `archive` reached the store in 8,355 writes. Eight successive capacities totaled 251.3 MiB. Growth preserved 125.1 MiB of prefixes, already included in those arrays. Commit copied another 88.3 MiB. Together the arrays account for 339.6 MiB of the 341.8 MiB allocation difference. This is a cost of the benchmark store's buffer management. It does not establish how much time a different CAS implementation would save.

## How to read the comparison

Each row compares the same UnixTools build (`bc41090`) on the same input. Each ratio divides the managed median by the Linux median in that run. Subtracting the tmpfs time from the CAS time estimates how much switching the output backend changed managed elapsed time. It includes the costs of staging, hashing, growing and retaining arrays, garbage collection and writing to tmpfs. The difference does not isolate a single operation.

The [CAS host](../../OutputStore.cs) represents the production storage contract in memory. The [control](../../TmpfsOutputs.cs) opens a private file under `/dev/shm` for each output and writes directly to it. Creation, writes, publication and close are timed. Workspace setup, verification and deletion are outside the clock. Both hosts keep inputs in memory and use the same path lookup, metadata, journal and descriptor handling. GNU reads and writes tmpfs files in both runs. The control cannot establish a lower bound for CAS, or compare complete filesystem implementations.

The [benchmark](../../../docs/BENCHMARKS.md#isolating-file-output-costs) ran one worker at a time on CPUs 20–27 in Release. The machine was shared. Backend order alternated by runtime and size. Each worker collected 15 alternating managed/Linux pairs after warm-up. If either interquartile range exceeded 15% of its median the driver repeated the case once. Tables use the final attempt. A question mark means the repeat still exceeded that threshold.

The JSON files group the individual jobs by backend and runtime in start order, using the earliest start time. They retain every trial. The four reports come from `report --input` on those files.

| Runtime | CAS | tmpfs control |
| --- | --- | --- |
| .NET 10 | [Report](cas/net10.0.md) · [JSON](cas/net10.0.json) | [Report](tmpfs/net10.0.md) · [JSON](tmpfs/net10.0.json) |
| .NET 11 | [Report](cas/net11.0.md) · [JSON](cas/net11.0.json) | [Report](tmpfs/net11.0.md) · [JSON](tmpfs/net11.0.json) |
