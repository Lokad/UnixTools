# Workload controls

The [raw controls](components.csv) use the synthetic [workloads](../../Catalog.cs). Each timing is the median of 15 managed runs per runtime after warm-up. Paired variants alternate order, and three-way experiments rotate it. A question mark flags an interquartile range above 15% of the median. These experiments used local instrumented builds at `1088840`, separate from the paired Linux timings. Full commands verified the Linux result after each measurement. The isolated capture loop verified length, bytes and released memory. CPU sets 12–19 for commands and 20–27 for the isolated capture loop differ in speed. Compare within each experiment. Other work on the machine could compete for bandwidth.

## Writing split files

The large input produces 306 files. The first experiment rotates three variants. The original host stages files up to 1 MiB and the store copies the entire stream at commit. The second variant lets the store own its private array at commit if it is full. The third bypasses staging and streams writes directly into that same growing store. A second experiment compares the exact-array variant with a store retaining independent, seekable chunks. All variants retain content addressing and check final output files.

| Mode | .NET 10 ms | .NET 11 ms | Allocated MiB on 10 | Allocated MiB on 11 |
| --- | ---: | ---: | ---: | ---: |
| Staged, copy at commit | 319.15 | 353.74 | 514.5 | 514.5 |
| Staged, transfer full arrays | 295.98 | 314.05 | 258.5 | 258.5 |
| Direct to growing stream | 341.77 | 379.60 | 982.3 | 982.2 |

| Mode | .NET 10 ms | .NET 11 ms | Allocated MiB on 10 | Allocated MiB on 11 |
| --- | ---: | ---: | ---: | ---: |
| Staged, transfer full arrays | 292.15 | 289.12 | 258.5 | 258.5 |
| Direct to separate chunks | 317.26 | 316.39 | 258.8 | 258.7 |

The [benchmark store](../../OutputStore.cs) takes the full array. This removes one file-sized copy without changing the command, descriptor journal or overwrite policy. Direct writes into a growing stream repeatedly reallocated storage. The chunked store requires a separate seekable reader. The simpler staged path already cut allocated bytes in half. The store still hashes each payload. In a separate .NET 11 sample of the original implementation, 61% of the 1,796 retained `split` stacks ended in the digest update call and 36% in native memory copies. Sampling and inlining limit the precision of that attribution.

## Capture around 256 MiB

The loop wrote 32 KiB at a time with a 768 MiB retention limit. Doubling used the actual host capture. The two policy controls copied the same bytes with either tripled contiguous capacity or 1 MiB chunks and a final contiguous copy. All three included obtaining the contiguous output before stopping the clock. The controls isolate copying and growth and do not simulate every descriptor operation. The held bytes in the CSV include all capture backing allocations charged to the scope.

| Mode | .NET 10 ms | .NET 11 ms | Allocated MiB on 10 | Allocated MiB on 11 |
| --- | ---: | ---: | ---: | ---: |
| 240 MiB · double | 90.42 | 101.79 | 512.0 | 512.0 |
| 240 MiB · triple | 156.55 ? | 168.44 ? | 922.6 | 922.6 |
| 240 MiB · chunks | 113.94 | 129.55 ? | 480.0 | 480.0 |
| 256 MiB · double | 96.21 | 107.72 | 512.0 | 512.0 |
| 256 MiB · triple | 116.43 | 121.60 | 922.6 | 922.6 |
| 256 MiB · chunks | 108.21 | 129.03 ? | 512.0 | 512.0 |
| 268,976,196 B · double | 173.63 ? | 181.54 | 1,024.0 | 1,024.0 |
| 268,976,196 B · triple | 145.38 ? | 205.59 | 922.6 | 922.6 |
| 268,976,196 B · chunks | 151.39 ? | 144.83 ? | 513.5 | 513.5 |
| 272 MiB · double | 152.86 | 158.08 ? | 1,024.0 | 1,024.0 |
| 272 MiB · triple | 123.99 ? | 137.70 ? | 922.6 | 922.6 |
| 272 MiB · chunks | 129.28 ? | 143.80 ? | 544.0 | 544.0 |
| 320 MiB · double | 184.19 ? | 210.73 ? | 1,024.0 | 1,024.0 |
| 320 MiB · triple | 130.14 | 139.06 | 922.6 | 922.6 |
| 320 MiB · chunks | 200.94 | 206.50 ? | 640.0 | 640.0 |

A separate large `rewrite` comparison included contiguous output materialization before stopping both clocks. Its allocation includes the rest of the command.

| Mode | .NET 10 ms | .NET 11 ms | Allocated MiB on 10 | Allocated MiB on 11 |
| --- | ---: | ---: | ---: | ---: |
| Original capture | 770.33 ? | 575.86 | 1,086.3 | 1,086.2 |
| Chunks and final copy | 734.01 ? | 592.77 | 577.0 | 577.0 |

Tripling moved the growth boundary. Chunking reduced allocation just above 256 MiB, but added a final copy and had mixed timing around the boundary. The sample host keeps its existing capture policy, including snapshot retention, admission and truncation.

## Archive member costs

Named, uncompressed `archive` uses `tar --sort=name -cf bundle.tar reports`. Timers around individual operations add overhead. File copy includes the member open, descriptor stream setup, length wrapper, encoding and close. Encoding includes directory entries as well as payload reads, padding and output writes. Phases overlap. Medians cannot be added or subtracted to recover exact exclusive costs.

| Phase | .NET 10 ms | .NET 11 ms |
| --- | ---: | ---: |
| Create entry metadata | 5.07 ? | 6.94 ? |
| Open member descriptor | 19.34 ? | 22.85 ? |
| Wrap the stream and assign it to the entry | 1.03 | 0.99 |
| Write archive entries | 149.09 | 153.44 |
| Close member descriptor | 13.24 ? | 9.39 |
| Complete file copy callbacks | 202.06 | 201.56 |
| Whole command | 283.69 | 283.94 |

Entry writes dominated wrapper setup. Entry writes include work inside the output store. Their elapsed time places an upper bound on formatting alone. This provides little support for a separate stream pool. Keep immediate stdout, ordered traversal and ordered verification of member names, types and bytes.

## Merge and metadata

The controls use the pre-optimization commands with the large fixtures. The `comm` data is sorted and every seventeenth key is absent from the left input. Skipping order checks on this input preserves the output but changes the behavior on unsorted data. The `du` control groups 64 exact-size lookups at a time with file identity checks enabled. The final implementation also respects input windows and stops batches before invalid records.

| Mode | .NET 10 ms | .NET 11 ms | Allocated MiB on 10 | Allocated MiB on 11 |
| --- | ---: | ---: | ---: | ---: |
| comm -13 | 123.36 | 110.82 | 4.2 | 4.2 |
| comm -13 --nocheck-order | 86.77 | 80.13 | 4.2 | 4.2 |
| du, individual | 122.62 | 105.19 ? | 119.3 | 117.4 |
| du, grouped | 99.65 ? | 80.95 | 86.9 | 86.2 |

The merge loop accounted for 75% of leaf samples and byte comparisons another 15% among 996 retained `comm` stacks. The implementation now commits independent input prefixes once per borrowed window and skips formatting suppressed columns. Automatic checks still cover the final incoming transition. Shared stdin must advance immediately. Both sampling percentages here and for `split` use the second half of EventPipe samples containing the respective command frame. Inlining and sampling bias limit how precisely these stacks can attribute elapsed time.

## Early closure

[All 60 runs](early-close.csv) used the dense fixture at `a2a8dbc`. Bash started with the default SIGPIPE disposition. Both runtimes produced the exact first row with empty stderr. We collected statuses and host counters only. No timing ratio applies.

| Pipeline | Bash stages | Bash with pipefail | Bash without pipefail | UnixTools with Lokad.Bash |
| --- | --- | ---: | ---: | ---: |
| `grep -F ERROR events.tsv \| head -n1` | 141 0 | 141 | 0 | 141 |
| `grep -F ERROR events.tsv \| cut -f3 \| head -n1` | 141 141 0 | 141 | 0 | 141 |

The Linux regression tests check both Bash modes. Separate managed tests check individual command statuses and the interpreter's aggregate. Lokad.Bash 0.1.0 always selects the rightmost nonzero status. Disabling `pipefail` requires support in the interpreter.

The example pipe holds up to 64 KiB of queued bytes. It releases queue capacity as the consumer commits bytes, including when a single record needs more lookahead. On the direct pipeline the producer wrote the first 87-byte line immediately. The host accepted 52,926 bytes in these runs, down from [251,134 previously](../2026-12-24-04931d9/PROBES.md#early-pipe-closure). The three-stage pipeline accepted 1,730,495–1,783,420 bytes in total across both pipes. This includes the data `cut` consumed while filling its output buffer. The counts measure successful writes over the run and depend on scheduling. The regression test checks backpressure on an unconsumed queue independently.
