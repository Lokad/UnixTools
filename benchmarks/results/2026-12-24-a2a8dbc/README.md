# UnixTools and Linux · 24 December 2026

**Only `split` exceeded 2× Linux time.** The 38 targeted cases included 11 above 1.3×, 24 at or below 1.3× and 3 inconclusive after a repeat. Four `split`, four `archive` and three `rewrite` cases exceeded 1.3×.

Large `comm -13` improved from 1.48× to 1.04× on .NET 10 and from 1.44× to 1.05× on .NET 11. Large `du` improved from 1.46× to 1.21× on .NET 10 and from 1.36× to 1.05× on .NET 11. Both keep their default checks.

## Five priority workloads

- **split** retained all 306 outputs and reduced managed allocation from 514.5 to 258.5 MiB. The [benchmark store](../../OutputStore.cs) can publish an exactly filled array without another copy. This saving is specific to the benchmark host. Elapsed time for the large case changed little and hashing remains a substantial cost.
- **rewrite** still crosses a doubling boundary at 256 MiB. A segmented capture substantially reduced allocations when the final copy was timed, with no consistent elapsed-time benefit.
- **archive** spent about 1 ms assigning length-aware streams in the instrumented run. Writing entries, including payload reads and output storage, took about 150 ms. The command keeps immediate stdout and ordered archive checks.
- **added** now updates borrowed input positions once per window and skips hidden-column formatting. The merge still checks the final descending transition and preserves shared stdin. Large managed times were 196.3 → 138.2 ms on .NET 10 and 191.9 → 138.2 ms on .NET 11.
- **usage** reduced host metadata calls from 50,001 to 784 for the same 50,001 paths, including the list. Only buffered names from a sized, owned list are grouped. The command prunes exclusions before lookup and visits results in order. Large managed times were 150.8 → 126.5 ms on .NET 10 and 143.2 → 111.3 ms on .NET 11.

[Component controls](PROBES.md) cover the direct-write alternatives, capture sizes, archive phases, merge order tracking and metadata batching.

| Selection | ≤1.3× | >1.3× through 2× | >2× | Inconclusive |
| --- | ---: | ---: | ---: | ---: |
| Five priority workloads | 7 | 7 | 4 | 2 |
| Other checks | 17 | 0 | 0 | 1 |
| All cases | 24 | 7 | 4 | 3 |

Arrows compare `e32a90c` with `a2a8dbc`. A question mark flags an inconclusive trial, including any noisy baseline. The table shows both measurements for transparency. Each ratio divides the unrounded managed median by its own paired Linux median. The 18 controls cover grep output, context and pipelines, recent rows, transfer counting and tree copies. Both runtime reports below include all cases.

| Job | Size | .NET | UnixTools ms | Linux ms after | Extra ms after | Ratio | Allocated MiB |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `split` | large | 10 | 432.04 → 432.82 | 123.75 | +309.08 | 3.48× → 3.50× | 514.5 → 258.5 |
| `split` | large | 11 | 431.32 → 415.69 | 129.79 | +285.90 | 3.38× → 3.20× | 514.5 → 258.5 |
| `split` | medium | 11 | 28.48 → 26.69 | 10.20 | +16.49 | 2.73× → 2.62× | 32.2 → 16.2 |
| `split` | medium | 10 | 28.15 → 25.63 | 10.38 | +15.25 | 2.70× → 2.47× | 32.2 → 16.2 |
| `rewrite` | large | 10 | 913.63 → 931.26 | 642.73 | +288.54 | 1.47× → 1.45× | 1,086.3 → 1,086.3 |
| `rewrite` | large | 11 | 855.23 → 869.27 | 610.94 | +258.33 | 1.40× → 1.42× | 1,086.2 → 1,086.2 |
| `archive` | large | 10 | 441.69 → 461.83 | 253.22 | +208.61 | 1.78× → 1.82× | 534.1 → 534.1 |
| `archive` | large | 11 | 426.83 → 444.04 | 255.05 | +188.99 | 1.71× → 1.74× | 531.0 → 531.0 |
| `usage` | large | 10 | 150.82 → 126.54 | 104.92 | +21.63 | 1.46× → 1.21× | 119.3 → 86.9 |
| `archive` | medium | 10 | 47.58 → 47.32 | 26.99 | +20.33 | 1.79× → 1.75× | 61.4 → 61.4 |
| `archive` | medium | 11 | 43.06 → 45.60 | 26.83 | +18.77 | 1.61× → 1.70× | 61.1 → 61.1 |
| `rewrite` | medium | 11 | 50.63 → 50.97 | 38.27 | +12.70 | 1.33× → 1.33× | 68.0 → 68.0 |
| `rewrite` | medium | 10 | 52.57 → 56.52 | 46.42 | +10.10 | 1.39× → 1.22× ? | 68.0 → 68.0 |
| `added` | large | 11 | 191.88 → 138.18 | 131.77 | +6.41 | 1.44× → 1.05× | 4.2 → 4.2 |
| `added` | large | 10 | 196.30 → 138.18 | 132.37 | +5.81 | 1.48× → 1.04× | 4.2 → 4.2 |
| `usage` | large | 11 | 143.25 → 111.32 | 105.87 | +5.45 | 1.36× → 1.05× | 117.4 → 86.2 |
| `added` | medium | 10 | 11.50 → 8.26 | 9.40 | -1.15 | 1.19× → 0.88× | 0.4 → 0.4 |
| `added` | medium | 11 | 10.93 → 8.37 | 9.53 | -1.16 | 1.18× → 0.88× | 0.4 → 0.4 |
| `usage` | medium | 11 | 10.76 → 9.38 | 11.35 | -1.97 | 0.99× ? → 0.83× ? | 12.0 → 8.9 |
| `usage` | medium | 10 | 11.72 → 9.26 | 11.74 | -2.48 | 1.04× ? → 0.79× | 12.2 → 9.0 |

## Compatibility and method

All 38 timed cases matched Linux on each build. Separate verification of the final code passed 240 standard and 30 diagnostic comparisons. The [early-close probes](PROBES.md#early-closure) cover status and stderr outside the timings. The direct commands in the table use the same Linux launch on both builds. For pipeline controls the final build invokes GNU `env` to restore SIGPIPE before launching Bash. This changes startup cost and the recorded tool set. The benchmark reports below keep the runs separate.

Each case ran alone on CPUs 20–27 in a clean worktree. Concurrent builds, tests and some controls used other CPU sets on the same machine and could still contend for bandwidth. Measurements used Release builds, Linux tmpfs, `LC_ALL=C` and UTC. The [sampler](../../../docs/BENCHMARKS.md) runs 15 alternating pairs after warm-up, repeats once if either interquartile range exceeds 15% of its median and reports the last attempt. The clock includes managed output capture and publication. Verification of status, streams, effects and cleanup follows the clock.

Each JSON file combines the individual jobs in start order, using the earliest start time. It preserves every trial and the common machine configuration. Each report was generated with `report --input` from the linked JSON.

| Runtime | Baseline | Final |
| --- | --- | --- |
| .NET 10 | [Report](before/net10.0.md) · [JSON](before/net10.0.json) | [Report](after/net10.0.md) · [JSON](after/net10.0.json) |
| .NET 11 | [Report](before/net11.0.md) · [JSON](before/net11.0.json) | [Report](after/net11.0.md) · [JSON](after/net11.0.json) |
