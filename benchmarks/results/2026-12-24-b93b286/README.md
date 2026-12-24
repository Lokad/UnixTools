# CAS publication on Linux · 24 December 2026

**Large archive creation allocated 251 MiB less on both runtimes.** Managed elapsed time fell 11.0% on .NET 10 and 13.6% on .NET 11. The workload still took 1.46–1.52× as long as GNU tar.

Large `split` retained all 306 outputs and allocated essentially the same amount. Managed time fell 2.7% on .NET 10 and 6.8% on .NET 11. Its four medium and large cases still took more than twice as long as GNU. The [tmpfs control](../2026-12-24-bc41090/README.md) had put large `split` at 0.89× GNU time on both runtimes.

All 12 timed cases matched Linux. Medium `archive` improved 18.4–25.9%. Selected extraction remained faster than GNU at both sizes. All four `split` cases exceeded 2× and all four `archive` cases remained between 1.3× and 2×.

## CAS and Linux timings

| Job | Size | .NET | Managed ms | Change | Linux ms after | Ratio to Linux | Allocated MiB |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `split` | large | 10 | 400.22 → 389.46 | -2.7% | 144.45 | 2.78× → 2.70× | 258.52 → 258.52 |
| `split` | large | 11 | 416.32 → 387.86 | -6.8% | 135.25 | 2.92× → 2.87× | 258.47 → 258.46 |
| `split` | medium | 10 | 25.73 → 25.06 | -2.6% | 10.52 | 2.36× → 2.38× | 16.22 → 16.23 |
| `split` | medium | 11 | 26.63 → 25.48 | ? | 10.52 | ? → 2.42× | 16.22 → 16.22 |
| `archive` | large | 10 | 427.07 → 379.89 | -11.0% | 250.33 | 1.71× → 1.52× | 534.08 → 283.02 |
| `archive` | large | 11 | 420.95 → 363.61 | -13.6% | 248.92 | 1.68× → 1.46× | 530.98 → 279.92 |
| `archive` | medium | 10 | 43.81 → 35.75 | -18.4% | 26.27 | 1.65× → 1.36× | 61.36 → 30.97 |
| `archive` | medium | 11 | 46.77 → 34.64 | -25.9% | 26.38 | 1.77× → 1.31× | 61.06 → 30.67 |
| `extract-selected` | large | 10 | 117.97 → 111.10 | -5.8% | 790.40 | 0.15× → 0.14× | 55.01 → 54.99 |
| `extract-selected` | large | 11 | 112.37 → 106.88 | -4.9% | 789.34 | 0.14× → 0.14× | 55.68 → 55.66 |
| `extract-selected` | medium | 10 | 9.08 → 9.04 | -0.4% | 13.36 | 0.68× → 0.68× | 5.64 → 5.64 |
| `extract-selected` | medium | 11 | 8.79 → 8.62 | -2.0% | 13.42 | 0.66× → 0.64× | 5.71 → 5.71 |

## Cost of computing the split addresses

We ran GNU `split -l 10000 events.tsv batch-` once per attempt and loaded its 306 files into separate arrays outside the timer. Each pass created a fresh store and published all 268,441,962 bytes with one writer, write and commit per file. The timed loop included writer disposal. The address-only control used Lokad.ContentAddr's `NullStore`, which computes the addresses and discards the payload. The other pass used the benchmark CAS. The command measurements above always stored the bytes.

Both passes checked every hash and size against the regular `MemoryStore` after timing. The retaining pass also reopened every file and checked the bytes. [Raw observations](publication.csv) cover 15 alternating pairs after three warm-ups on CPUs 20–27. We repeated the experiment on both runtimes after the retaining store exceeded 15% spread.

| Runtime | Address only ms | Spread | Retaining CAS ms | Spread |
| --- | ---: | ---: | ---: | ---: |
| .NET 10 | 290.05 | 0.12% | 390.59 | 19.86% |
| .NET 11 | 290.21 | 0.19% | 389.09 | 19.38% |

These medians use the repeat. The retaining pass was still inconclusive, so we cannot reliably estimate the incremental cost of retaining the payload by subtraction. Address computation alone was stable at about 290 ms, including writer setup and commit. GNU took 135–144 ms for the whole command. Optimizing line scanning alone cannot close this gap with the same sequential store writer. These are isolated costs on this machine and do not predict the throughput of other storage implementations.

## Why keep staging for split

The host can receive many fragments per file. For large `split`, staging coalesces 4,402 host writes into 306 store writes. The store now allocates an exact array for the first nonempty write and overwrites it completely. The caller can reuse its input immediately. This avoids zeroing large arrays just before filling them.

A [preliminary experiment](candidates.csv) rotated six storage strategies on the same large fixture. Each runtime ran two warm-ups and six measured invocations per strategy, with Linux output verification. These are exploratory managed medians, separate from the paired Linux measurements.

| Strategy | .NET 10 ms | .NET 11 ms | Allocated MiB on .NET 11 |
| --- | ---: | ---: | ---: |
| Staged, original store | 429.4 | 430.9 | 258.5 |
| Staged, exact first array | 382.5 | 384.4 | 258.5 |
| Direct, 64 KiB blocks | 479.1 | 485.5 | 270.2 |
| Direct, 256 KiB blocks | 404.2 | 406.9 | 308.3 |
| Direct, 1 MiB blocks | 365.8 | 368.9 | 308.5 |
| Direct, separate arrays per write | 468.5 | 481.9 | 258.8 |

Writing directly to 1 MiB blocks was fastest in this experiment. Each small file occupied an entire block. That cost about 50 MiB extra for `split` and would waste considerably more space for thousands of tiny files. We kept staging and exact-sized storage for single writes.

## How archive growth changed

The [earlier measurements](../2026-12-24-bc41090/README.md#where-the-allocations-go) traced 339.6 MiB of backing arrays to `MemoryStream` growth and the commit copy for an 88.3 MiB archive. The new store keeps the first array and adds fixed-size blocks as bytes arrive. Only the last block can have unused capacity, less than 256 KiB per streaming file. Commit publishes the arrays and a compact block index. Independent read-only streams seek through the blocks without flattening them. Tests cover boundary reads, cancellation, disposal, duplicate commits, references and caller buffer reuse.

## Scope and method

This comparison covers the three benchmark workloads that stream content to new files. It changes [the benchmark store](../../OutputStore.cs). The command implementations, host contract, memory admission, descriptor journal and Linux commands are unchanged. `split` still stages small files before upload. Named tar output still uses bounded buffering and stdout remains immediate.

Each timing compares a clean Release build of `b93b286` to its [CAS baseline](../2026-12-24-bc41090/README.md) at `bc41090`. The two builds ran separately on the same shared machine with CPU affinity 20–27. Each used the [same protocol](../../../docs/BENCHMARKS.md#reading-the-results) with 15 alternating managed/Linux pairs after warm-up. Time changes compare managed medians. Each ratio uses that build's own Linux median. The question mark marks an inconclusive trial after one repeat. Small differences can reflect machine load.

We checked matching input identities, commands, exit codes, stdout, stderr, filesystem results, encoded lengths per side and host counters across builds. The tar comparison checks ordered member names, kinds and contents. The other workloads check file names, kinds, byte lengths and digests. Host cleanup, stream verification and Linux workspace reset stay outside both timers.

Each JSON file groups the jobs in start order and retains all attempts. The reports use `report --baseline` against the earlier CAS evidence.

| Runtime | Baseline | Updated |
| --- | --- | --- |
| .NET 10 | [JSON](../2026-12-24-bc41090/cas/net10.0.json) | [Report](net10.0.md) · [JSON](net10.0.json) |
| .NET 11 | [JSON](../2026-12-24-bc41090/cas/net11.0.json) | [Report](net11.0.md) · [JSON](net11.0.json) |
