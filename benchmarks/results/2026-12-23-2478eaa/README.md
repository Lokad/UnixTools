# Linux comparisons before and after the UnixTools optimizations

Both revisions matched Linux on **240 standard cases and 15 additional .NET 11 diagnostics**. Of the 155 standard cases with usable timings on both revisions, 122 had a lower managed median after optimization. Seven of the baseline’s 66 confirmed slowdowns above 2× remained noisy in the optimized run, 55 came in at or below 2× and four still exceeded 2×.

The [original run](../2026-12-23-c2fd82a/README.md) had four failed sparse diff comparisons. We fixed those before collecting the new baseline. GNU and UnixTools now emit 743, 14,718 and 225,771 bytes for the three `patch` fixtures, with status 1 and empty stderr. The implementation uses bounded Myers traceback above the matrix cutoff. Larger edit distances can still trigger the whole-middle fallback.

| Revision | .NET 10 | .NET 11 | Extra .NET 11 runs |
| --- | --- | --- | --- |
| [Baseline f39ee22](https://github.com/Lokad/UnixTools/commit/f39ee222ed999d3d271ec5a9e069fe3bde1d91e5) | [Report](before/net10.0.md) · [Raw pairs](before/net10.0.json) | [Report](before/net11.0.md) · [Raw pairs](before/net11.0.json) | [Raw pairs](before/diagnostics/) |
| [Optimized 2478eaa](https://github.com/Lokad/UnixTools/commit/2478eaaab5a79eae34ba7262f8c2d99983322df5) | [Comparison](after/net10.0.md) · [Raw pairs](after/net10.0.json) | [Comparison](after/net11.0.md) · [Raw pairs](after/net11.0.json) | [Raw pairs](after/diagnostics/) |

## Standard cases

Each case is one workload, size and runtime. A run with more than 15% interquartile spread relative to the median on either side gets one repeat. We retain both attempts and use the last. A noisy repeat yields no ratio. Change requires conclusive timings on both revisions. Counts above 2× use unrounded medians. The generated reports also flag particularly slow cases above 3×.

| Runtime and scale | Verified | Noisy before | Noisy after | >2× before | >2× after | Comparable | Lower median |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| .NET 10 small | 40 | 4 | 13 | 0 | 0 | 25 | 18 |
| .NET 10 medium | 40 | 11 | 10 | 13 | 0 | 25 | 17 |
| .NET 10 large | 40 | 2 | 6 | 24 | 2 | 34 | 26 |
| .NET 11 small | 40 | 23 | 11 | 0 | 0 | 13 | 11 |
| .NET 11 medium | 40 | 11 | 8 | 8 | 1 | 26 | 22 |
| .NET 11 large | 40 | 4 | 8 | 21 | 2 | 32 | 28 |

### Large workloads

Managed times are in milliseconds, baseline → optimized. Negative changes indicate lower managed time. The Linux ratio uses the optimized run’s own paired Linux median. A dagger marks a noisy median. A dash means the comparison is uncertain. These are all workloads that exceeded 2× on at least one baseline or optimized run.

| Workload | .NET 10 ms | Change | vs Linux | .NET 11 ms | Change | vs Linux |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `numeric-sort` | 5,936.88 → 1,333.58 | -77.5% | 1.14× | 5,824.88 → 1,336.89 | -77.0% | 1.22× |
| `distinct` | 3,949.75 → 169.95 | -95.7% | 0.42× | 3,908.19 → 168.64 | -95.7% | 0.43× |
| `top-services` | 3,602.07 → 263.91 | -92.7% | 0.37× | 3,679.61 → 264.99 | -92.8% | 0.38× |
| `service-sort` | 3,038.21 → 153.80 | -94.9% | 0.54× | 3,249.81 → 152.58 | -95.3% | 0.52× |
| `context` | 1,213.47 → 143.15 | -88.2% | 1.79× | 1,206.78 → 126.44 | -89.5% | 1.64× |
| `error-summary` | 1,128.30 → 78.02 | -93.1% | 1.07× | 1,136.80 → 77.18 | -93.2% | 0.98× |
| `error-rows` | 1,085.90 → 64.09 | -94.1% | 0.92× | 1,072.73 → 64.02 | -94.0% | 0.91× |
| `error-count` | 1,078.67 → 45.29 | -95.8% | 0.84× | 1,072.08 → 44.12 | -95.9% | 0.61× |
| `archive` | 1,047.16 → 510.76 | -51.2% | 2.04× | 959.03 → 501.76 | -47.7% | 2.02× |
| `rg-count` | 768.41 → 88.83 | -88.4% | 1.68× | 729.58 → 93.09 | -87.2% | 1.70× |
| `rewrite` | 1,276.51 → 892.43 | -30.1% | 1.45× | 1,150.35 → 932.26 | -19.0% | 1.46× |
| `regexp` | 609.14 → 120.23 | -80.3% | 1.62× | 589.89 → 120.12 | -79.6% | 1.60× |
| `split` | 544.23 → 535.72 | -1.6% | 3.82× | 550.84 → 538.30 | -2.3% | 3.98× |
| `error-sed` | 638.72 → 284.87 | -55.4% | 0.99× | 578.60 → 277.43 | -52.1% | 0.96× |
| `project-count` | 623.74 → 279.54 | -55.2% | 0.96× | 614.09 → 285.32 | -53.5% | 0.98× |
| `project` | 626.04 → 298.48 | -52.3% | 0.99× | 636.40 → 310.97 | -51.1% | 0.97× |
| `added` | 435.96 → 251.11 | -42.4% | 1.88× | 425.12 → 242.97 | -42.8% | 1.83× |
| `paste` | 473.99 → 239.74 | -49.4% | 1.17× | 484.36 → 215.25 | -55.6% | 1.02× |
| `services` | 445.34 → 204.78 | -54.0% | 0.98× | 432.03 → 208.51 | -51.7% | 0.98× |
| `discover` | 116.24 → 88.80† | — | — | 119.78 → 73.97† | — | — |
| `list-tree` | 105.76 → 58.21† | — | — | 103.90† → 56.20† | — | — |
| `service-counts` | 132.25 → 72.26 | -45.4% | 1.36× | 127.38 → 72.48 | -43.1% | 1.36× |
| `recent` | 59.54 → 0.073 | -99.9% | 0.07× | 58.23 → 0.072† | — | — |
| `list-wide` | 52.68 → 36.55† | — | — | 53.47 → 35.47† | — | — |

Sorting and filtering produced the largest gains. On .NET 11 the service ranking pipeline still transferred 42,799,110 bytes through pipes, while managed allocations fell from 990.5 MiB to 23.7 MiB. The two-field projection piped to `wc -l` transferred the same 42,798,000 bytes as before and allocated 2.5 MiB, down from 399.0 MiB. Numeric sort still allocated 1,543 MiB including the host’s growing stdout capture. The [original allocation profile](../2026-12-23-c2fd82a/profile.csv) separates capture from command allocations on the earlier revision.

The large `tail -n 100` fixture now takes one positional read of 65,536 bytes, down from 4,097 reads offering 268,441,962 bytes. Both returned 8,780 bytes. The noisy .NET 11 measurement prevents a timing claim on that runtime. All three large directory jobs also remained noisy on both runtimes.

**Slower measurements.** The medium `cat | wc -l` control rose from 2.67 to 3.14 ms on .NET 10 and from 2.74 to 3.76 ms on .NET 11. Medium `copy-tree` rose from 18.36 to 21.82 ms on .NET 10. These are the comparable cases over 1 ms with increases above 15%. The large inputs did not show increases of that magnitude. The reports include smaller increases and raw spreads.

## Remaining confirmed slowdowns

These five standard cases and two dense-log diagnostics exceeded 2×. Extra time, allocation and peak admitted memory refer to the optimized build. Host allocations are included. Admission is the budgeted high-water mark, which can differ substantially from cumulative allocations.

| Workload | Runtime | Scale | Managed ms | Linux ms | Extra ms | vs Linux | Allocated MiB | Peak MiB |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `split` | .NET 11 | large | 550.84 → 538.30 | 135.34 | +402.96 | 3.98× | 1,100.7 | 1.8 |
| `split` | .NET 10 | large | 544.23 → 535.72 | 140.25 | +395.47 | 3.82× | 1,100.7 | 1.8 |
| `archive` | .NET 10 | large | 1,047.16 → 510.76 | 250.44 | +260.33 | 2.04× | 561.0 | 27.6 |
| `archive` | .NET 11 | large | 959.03 → 501.76 | 248.54 | +253.21 | 2.02× | 556.8 | 27.6 |
| `error-summary` | .NET 11 | dense | 124.59 → 48.55 | 14.70 | +33.85 | 3.30× | 18.8 | 10.3 |
| `split` | .NET 11 | medium | 35.22† → 37.15 | 10.83 | +26.32 | 3.43× | 68.7 | 1.6 |
| `error-rows` | .NET 11 | dense | 78.30 → 27.20 | 9.28 | +17.91 | 2.93× | 11.9 | 8.1 |

- **File publication.** The large log produces 306 files. The [store probe](#isolating-split-output-costs) measured 365–378 ms just to commit the precomputed slices. Linux took 135–140 ms for the complete split. The test host still combines each small file into one store write.
- **Archive creation.** Ordinary members without extended metadata now use short headers by default. The encoded archive fell from 143,890,432 to 92,587,008 bytes. GNU tar produced 92,590,080 bytes. Both versions matched the ordered names, member kinds and contents. Explicit pax output remains available. The next measurement should separate per-member setup from output writes.
- **Dense matches.** The dense grep emitted 38,200 rows in 38,200 writes. The equivalent sed filter used 104 writes. The ranking pipeline still sent 3,928,166 bytes through its pipes. Any batching change needs to preserve input positions on early termination and publication before diagnostics.

## Additional .NET 11 diagnostics

These variants change event volume, error frequency, directory width or depth. The intermediate log has 764,000 rows. The dense log has 191,000 rows and an error every fifth row. The [fixture guide](../../../docs/BENCHMARKS.md#inputs) describes each variant.

| .NET 11 job | Managed ms | Change | Linux ms | vs Linux | Allocated MiB | Peak MiB |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| deep `search-tree` | 15.08 → 14.60 | -3.2% | 24.00 | 0.61× | 20.8 | 3.4 |
| dense `error-count` | 55.80 → 3.88 | -93.1% | 6.36 | 0.61× | 0.1 | 0.1 |
| dense `error-rows` | 78.30 → 27.20 | -65.3% | 9.28 | 2.93× | 11.9 | 8.1 |
| dense `error-sed` | 41.41 → 21.55 | -48.0% | 23.16 | 0.93× | 8.1 | 9.1 |
| dense `error-summary` | 124.59 → 48.55 | -61.0% | 14.70 | 3.30× | 18.8 | 10.3 |
| dense `regexp` | 33.50 → 6.71 | -80.0% | 6.73 | 1.00× | 0.1 | 1.1 |
| intermediate `distinct` | 724.01 → 49.87 | -93.1% | 72.24 | 0.69× | 14.4 | 197.8 |
| intermediate `numeric-sort` | 1,169.65 → 307.02 | -73.8% | 225.19 | 1.36× | 386.1 | 413.7 |
| intermediate `project` | 155.91 → 75.88 | -51.3% | 78.15 | 0.97× | 32.4 | 32.4 |
| intermediate `project-count` | 139.72 → 71.64 | -48.7% | 75.08 | 0.95× | 1.0 | 0.8 |
| intermediate `recent` | 15.33 → 0.081† | — | 1.31 | — | 0.1 | 0.1 |
| intermediate `service-sort` | 682.83 → 33.82 | -95.0% | 67.48 | 0.50× | 21.2 | 207.7 |
| intermediate `top-services` | 799.27 → 66.79 | -91.6% | 162.30 | 0.41× | 6.8 | 192.5 |
| intermediate `transfer-count` | 11.86 → 12.07 | +1.8% | 14.10 | 0.86× | 1.7 | 0.4 |
| wide `search-tree` | 17.93 → 17.30 | -3.5% | 39.22 | 0.44× | 23.8 | 3.9 |

## Isolating split output costs

The [independent probe](split-store.csv) used the same generated event bytes and precomputed boundaries every 10,000 LF records. Direct mode passes each slice to a fresh `StoreWriter` in the test host’s `MemoryStore`. Staged mode first appends the pieces between 64 KiB input boundaries into a governed `ByteMemoryBuilder` with its default initial capacity, as in the host’s inline write path. Both modes await one write and one commit per file, dispose the writer and check total committed bytes and released reservations. The store is fresh for each invocation.

| Runtime | Input | Files | Direct ms | Staged ms | Direct allocated MiB | Staged allocated MiB |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| .NET 10 | Medium | 20 | 28.51† | 40.23 | 32.0 | 68.5 |
| .NET 11 | Medium | 20 | 29.26† | 41.03 | 32.0 | 68.5 |
| .NET 10 | Large | 306 | 364.53 | 493.83 | 512.2 | 1,098.4 |
| .NET 11 | Large | 306 | 377.55 | 488.43 | 512.2 | 1,098.4 |

This isolated measurement excludes record scanning, command dispatch, directory updates and file creation. It used five warmup pairs and 15 alternating measured pairs in a dedicated process per runtime and scale. The dagger marks spread over 15%. The probe did not repeat noisy cases. Treat the two modes as independent estimates. Subtracting these measurements from command timings would mix runs with different GC and scheduling costs.

## Reproduction

We measured clean Release builds sequentially on CPUs 20–27 of an Intel Core i7-14700KF running NixOS with SDK 11.0.100 and runtimes 10.0.15 and 11.0.0. Development builds and exploratory checks used other CPU sets during parts of the baseline, so some shared resources were in use. The [guide](../../../docs/BENCHMARKS.md) describes host policy, timing boundaries and reference tools. Each raw file records its environment, fixture identities, warmups, outcome digests, host counters and individual observations.

Run the following on each revision from its repository root with a distinct output directory. Set `tf` to `net11.0` and then `net10.0`. Set `out` to the chosen directory.

```sh
dotnet restore Lokad.UnixTools.slnx --locked-mode
dotnet build benchmarks -c Release --no-restore
driver="benchmarks/bin/Release/$tf/Lokad.UnixTools.Benchmarks.dll"
taskset -c 20-27 dotnet "$driver" compare --scale all --out "$out/$tf.json"
```

For each diagnostic, replace `--scale all` with the corresponding `--scale` and `--case` from the diagnostic table and use a separate JSON path. To regenerate a comparison from this repository, run the following after building the benchmark executable.

```sh
dir=benchmarks/results/2026-12-23-2478eaa
dotnet "$driver" report --input "$dir/after/$tf.json" --baseline "$dir/before/$tf.json" --out "tmp/$tf.md"
cmp "tmp/$tf.md" "$dir/after/$tf.md"
```
