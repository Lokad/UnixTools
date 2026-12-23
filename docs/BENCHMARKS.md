# Benchmarking UnixTools against Linux

## Linux baseline from 23 December 2026

**Start with `sort`.** The four largest confirmed slowdowns on both medium and large fixtures involve sorting. On the 16 MiB log, sorting by numeric ID took 253 ms on .NET 10 and 262 ms on .NET 11. GNU sort took 69 and 68 ms in the respective runs. On the 256 MiB log, the gap grew to more than four seconds on each runtime.

These are medians in milliseconds for the large fixtures. Each Linux column comes from the same paired run as its neighboring managed column. The ranking pipeline counts and sorts the services, then selects the ten busiest.

| Job | .NET 10 | Linux | Extra ms | Ratio | .NET 11 | Linux | Extra ms | Ratio |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Sort events by numeric ID | 5,803.5 | 1,134.3 | +4,669.3 | 5.12× | 5,931.3 | 1,093.0 | +4,838.3 | 5.43× |
| Deduplicate request IDs | 3,850.3 | 363.0 | +3,487.3 | 10.61× | 3,852.9 | 386.1 | +3,466.8 | 9.98× |
| Sort the service column | 3,147.2 | 287.6 | +2,859.6 | 10.94× | 3,078.0 | 288.0 | +2,790.0 | 10.69× |
| Rank the top ten services | 3,523.5 | 699.1 | +2,824.5 | 5.04× | 3,416.4 | 701.9 | +2,714.5 | 4.87× |
| Print errors with two lines of context | 1,219.9 | 76.5 | +1,143.4 | 15.95× | 1,206.5 | 77.0 | +1,129.5 | 15.67× |
| Count errors with `grep -F` | 1,068.6 | 72.1 | +996.5 | 14.82× | 1,060.3 | 72.0 | +988.2 | 14.72× |
| Create a tar of 50,000 reports | 1,008.9 | 248.2 | +760.7 | 4.07× | 955.7 | 251.6 | +704.2 | 3.80× |
| Select two fields | 639.9 | 312.8 | +327.1 | 2.05× | 630.9 | 312.1 | +318.8 | 2.02× |
| Decompress and count events | 268.3 | 472.8 | -204.5 | 0.57× | 274.9 | 474.2 | -199.3 | 0.58× |
| Compress the event log | 3,554.4 | 5,029.0 | -1,474.7 | 0.71× | 3,570.0 | 5,037.0 | -1,467.0 | 0.71× |

[.NET 10 report](../benchmarks/results/2026-12-23-c2fd82a/net10.0.md) · [Raw pairs](../benchmarks/results/2026-12-23-c2fd82a/net10.0.json) · [.NET 11 report](../benchmarks/results/2026-12-23-c2fd82a/net11.0.md) · [Raw pairs](../benchmarks/results/2026-12-23-c2fd82a/net11.0.json) · [Diagnostic runs and allocation profile](../benchmarks/results/2026-12-23-c2fd82a/README.md)

We measured clean Release revision [`c2fd82a`](https://github.com/Lokad/UnixTools/commit/c2fd82ab642ea9149a4e6dfb6e83de1309af3a25) on NixOS x64 with SDK 11.0.100 and runtimes 10.0.15 and 11.0.0. Each process inherited the same eight CPUs (20–27) on an Intel Core i7-14700KF. The machine was shared. The results describe a warm in-memory host and fresh Linux processes on tmpfs. Startup affects short jobs, and a production host can have different copying and buffering costs.

Both runtimes matched Linux on 40 small, 39 medium and 39 large jobs. Of 240 cases, 184 yielded conclusive timings. The reports flag 31 noisy cases on .NET 10 and 21 on .NET 11 after a second attempt. Four failed verification before timing.

**Sparse diff needs a correctness fix.** For `patch` both sides returned the expected exit status 1. GNU diff emitted 14,718 bytes on medium and 225,771 on large. UnixTools emitted 33,749,399 and 541,755,315 bytes. When its matrix exceeds four million cells, [SequenceDiff](../src/Lokad.UnixTools/Helpers/SequenceDiff.cs#L149) replaces the entire changed middle. Both runs retained the mismatches and skipped timing. A full `compare --scale all` therefore returns 1 for this revision. Run `report` on the saved JSON even after that exit.

### Next experiments

- **Sort records and keys.** On .NET 11, sorting the service column alone took 3,078 ms. Counting adjacent duplicates took 126 ms. The full pipeline took 3,416 ms and wrote only 150 bytes to stdout. Pipeline stages overlap. An independent profile attributed 384 MiB of the large numeric sort to record list growth, 233 MiB to key arrays and 1,023 MiB to host capture growth. Try sorting compact indexes and storing selected keys together. Measure both the independent stages and the full pipeline. Preserve numeric comparisons, stable and unique ordering, cancellation and memory accounting.
- **Literal filtering.** On .NET 11 the large `grep -Fc` took 1,060 ms for six bytes of output. Printing 29,680 matches took 1,077 ms with `grep -F` and 581 ms with `sed`. The outputs were identical. The diagnostic pass counted 29,680 host writes for grep and 81 for sed. Measure the single-pattern scan separately from write batching.
- **Output capture.** Projecting two fields allocated 526 MiB on .NET 11. Piping that result to `wc -l` still allocated 399 MiB. The `cat | wc -l` control allocated 5.9 MiB. Profile allocations per record even when the host only retains the final count.
- **Archive size.** For 50,000 reports, UnixTools tar wrote 143,890,432 bytes and GNU tar wrote 92,590,080. Inspect header overhead first. Both archives passed the ordered content check. Gzip output for the large log was 51,307,373 bytes on .NET 11 and 51,127,312 bytes on Linux.

## Running the suite

Run the [benchmark executable](../benchmarks/) from the repository root with .NET 10 or 11 in Release. The comparison needs Linux, a writable tmpfs at `/dev/shm`, Bash, GNU coreutils, grep, sed, gzip, findutils, diffutils, tar and ripgrep. The regular allocation probes still run without arguments.

```sh
dotnet restore Lokad.UnixTools.slnx --locked-mode
dotnet run --project benchmarks -c Release -f net11.0 -- verify --scale small
dotnet run --project benchmarks -c Release -f net11.0 -- compare --case error-count --scale medium --out tmp/error-count.json
dotnet run --project benchmarks -c Release -f net11.0 -- compare --scale all --out tmp/net11.json
dotnet run --project benchmarks -c Release -f net11.0 -- report --input tmp/net11.json --out tmp/net11.md
```

Repeat with `net10.0` and separate output paths. `--case` selects one [catalog ID](../benchmarks/Catalog.cs). The default scale is `small`. `all` covers small, medium and large. `pilot` selects the original 13 jobs and 131,072-row event log. Use a quiet machine with the same CPU set for both processes. Build before timing. The driver saves each completed attempt, including failures, to the requested file.

## Inputs

| Scale | Synthetic TSV rows | Log size | Tree files |
| --- | ---: | ---: | ---: |
| small | 746 | 64 KiB | 100 |
| medium | 191,000 | 16 MiB | 5,000 |
| large | 3,057,000 | 256 MiB | 50,000 |

Use `--scale intermediate` for 764,000 rows or 20,000 files. Three further presets change one aspect of medium. `dense` marks every fifth event as an error. `wide` uses 40 top-level areas instead of ten. `deep` adds six directory levels. These are opt-in diagnostic runs.

The [fixture generator](../benchmarks/Fixtures.cs) produces three events per second in 37 services, with an error every 103 records and a warning every 17 remaining positions on the original sequence. All files use stable relative paths. Single-column stages consume the output of the corresponding GNU projection, prepared before measurements. The two-file comparisons use sorted keys, equivalent files, a trailing change or edits 10,000 rows apart. The source tree includes spaces, ignored generated files and mixed extensions. Every hundredth report has 32 KiB of content. Tar selection requests one file in 20.

A log target applies to the source fixture. Later stages can process a much smaller volume and two-file jobs can read twice that amount. JSON records actual input bytes, expanded bytes, files, members, rows and applicable matches. The 256 MiB case needs several GiB of free RAM and tmpfs space. Run one case at a time on smaller machines.

## What runs

A standalone invocation uses the command registry. A pipeline uses Lokad.Bash and the example host adapter with real bounded pipes. The example PCRE.NET providers handle regexes. Each invocation gets a fresh in-memory test host with a 6 GiB admission limit and up to 768 MiB of stdout and 1 MiB of stderr. Linux runs the corresponding installed program or a fresh Bash process with `pipefail`. The reference environment uses the C locale and UTC. Both sides start with the same generated input bytes. Writable directories are rebuilt for each invocation.

Gzip results are checked by decompressing the complete stream and comparing it with the original fixture. Tar creation compares ordered member names, kinds and contents. Encoded sizes are retained separately. The host cannot reproduce native ownership and modes, so the comparison excludes those fields, container encoding, and generated timestamps. The catalog does not request metadata preservation.

Before timing, the driver checks status, complete stdout, empty stderr and changes in file names, kinds and contents. It uses lengths and SHA-256 digests over raw bytes. It rejects truncated host output. Subsequent invocations must match the verified result. Native read-only inputs are checked before and after each series. Command-owned descriptors must be closed and all host reservations released on disposal.

`verify` and `compare` exit with status 1 when a job fails verification. Other jobs still run and `compare` retains failed observations in the output file. Use `report` on that file to inspect all outcomes. The expected status for the changed-file comparisons is 1 on each side.

## Reading the results

Each case runs in a separate worker. The managed timer covers dispatch, argument parsing, execution, command cleanup and output capture. Pipeline timing includes parsing the script. Linux timing includes launching the native executable, draining both output streams and waiting for exit. Input generation, host construction, filesystem reset, validation and host disposal are outside both timers. Process launch can dominate small inputs.

The worker warms the managed case at least five times, aiming for two seconds with a cap of 2,048 invocations. It warms Linux twice. It then collects 15 pairs, alternating which side starts. Each side fixes its batch length from the last warmup, targeting 8 ms with one to eight invocations. Every invocation is checked. A sample reports mean elapsed time and allocation per invocation and the highest peak in its batch. Tables use the medians of these samples. Tables rank by extra milliseconds. A ratio above 1 means UnixTools took longer. If either interquartile range exceeds 15% of its median, the driver repeats the job once in a fresh worker. The report uses the repeat and suppresses the gap and ratio if the repeat remains noisy. JSON retains both attempts.

Allocation measures process-wide managed bytes during the timed invocation, including the host and continuations. Peak is the governor's high-water mark. A separate diagnostic invocation counts offered read bytes, accepted write bytes, pipe transfers, opens, metadata requests and directory listings. A read may offer bytes the consumer leaves for a subsequent call.

To compare two revisions on one machine, add `--baseline tmp/old.json` to `report`. The report checks workloads, fixtures, result digests, environment, tool identities and measurement policy before comparing managed timings. A Linux ratio alone cannot establish a regression.
