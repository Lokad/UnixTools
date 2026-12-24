# Benchmarking UnixTools against Linux

## Results from 24 December 2026

The [CAS publication follow-up](../benchmarks/results/2026-12-24-b93b286/README.md) reduced large archive creation time by 11–14% and allocation by 251 MiB on .NET 10 and 11. The benchmark store now retains streaming output in blocks without copying it at commit. Large `split` improved by 3–7% and still took 2.70–2.87× GNU time. Computing the 306 content addresses alone took about 290 ms. The commands and host contract are unchanged.

### File storage comparison

The [file output comparison](../benchmarks/results/2026-12-24-bc41090/README.md) keeps CAS as the production benchmark and changes only managed output storage in the control. On .NET 10 and 11, large `split` took 2.78–2.92× GNU time with CAS and 0.89× with ordinary tmpfs files. Large `archive` took 1.68–1.71× with CAS and 1.09–1.12× with tmpfs. **Prioritize file publication for both workloads.** The measurements include the example store's allocation and copying costs as well as content hashing.

### Earlier follow-up

The [38-case follow-up](../benchmarks/results/2026-12-24-a2a8dbc/README.md) revisits five priority workloads and related controls. **Only `split` exceeded 2× Linux time.** The 38 targeted cases included 11 above 1.3×, 24 at or below 1.3× and 3 inconclusive after a repeat. Four `split`, four `archive` and three `rewrite` cases exceeded 1.3×.

Large `comm -13` improved from 1.48× to 1.04× on .NET 10 and from 1.44× to 1.05× on .NET 11. Large `du` improved from 1.46× to 1.21× on .NET 10 and from 1.36× to 1.05× on .NET 11. Both keep their default checks. All 240 standard and 30 diagnostic comparisons matched Linux. The [early-close checks](../benchmarks/results/2026-12-24-a2a8dbc/PROBES.md#early-closure) cover both Bash pipeline status policies.

### Earlier run

The [targeted comparison](../benchmarks/results/2026-12-24-04931d9/README.md) covers 66 cases from `c4e82d5` to `04931d9`. **4 of 66 cases took more than twice as long as Linux**, down from 12 in the fresh baseline. Across this set, 16 cases in 5 workloads exceeded 1.3×, 35 were at or below 1.3× and 15 remained inconclusive. Only `split` still exceeded 2×.

All 240 standard cases and 30 additional diagnostic comparisons matched Linux in a separate verification. The [component measurements](../benchmarks/results/2026-12-24-04931d9/PROBES.md) distinguish the sample host's storage costs from command execution. That run predates the fix for early closure under Bash `pipefail`. Its early-close timings are excluded.

## Results from 23 December 2026

**All 240 standard comparisons matched Linux.** The 40 commands and pipelines ran at three scales on .NET 10 and 11. The sparse `diff -u` workload now returns status 1 and matches GNU output byte for byte, including the 14,718-byte medium patch and the 225,771-byte large patch.

The [paired measurements](../benchmarks/results/2026-12-23-2478eaa/README.md) compare `f39ee22`, which includes the diff correction, with `2478eaa`. Confirmed slowdowns above 2× Linux fell from **66 to 5**. Of the original 66 in this comparison, 55 came in at or below 2×, four remained above and seven were inconclusive. The fifth confirmed slowdown was medium `split` on .NET 11, whose baseline was noisy. Across all 240 cases, 56 optimized timings remained inconclusive after a repeat.

### Large workloads

Times are medians in milliseconds. Each Linux comparison uses the native samples paired with the optimized build.

| Workload | .NET 10 before → after | vs Linux | .NET 11 before → after | vs Linux |
| --- | ---: | ---: | ---: | ---: |
| Numeric sort | 5,937 → 1,334 | 1.14× | 5,825 → 1,337 | 1.22× |
| Deduplicate request IDs | 3,950 → 170 | 0.42× | 3,908 → 169 | 0.43× |
| Rank the top ten services | 3,602 → 264 | 0.37× | 3,680 → 265 | 0.38× |
| Sort the service column | 3,038 → 154 | 0.54× | 3,250 → 153 | 0.52× |
| Print matching lines with context | 1,213 → 143 | 1.79× | 1,207 → 126 | 1.64× |
| Create a tar of 50,000 reports | 1,047 → 511 | 2.04× | 959 → 502 | 2.02× |
| Split the log every 10,000 rows | 544 → 536 | 3.82× | 551 → 538 | 3.98× |

The largest remaining gaps are file publication for `split` and archive creation. Two additional .NET 11 diagnostics exceeded 2× when every fifth event was an error. Printing those rows took 2.93× Linux and ranking the filtered services took 3.30×. Large directory listings still had too much variation for reliable ratios.

[.NET 10 report](../benchmarks/results/2026-12-23-2478eaa/after/net10.0.md) · [.NET 11 report](../benchmarks/results/2026-12-23-2478eaa/after/net11.0.md) · [Raw observations, diagnostics and remaining gaps](../benchmarks/results/2026-12-23-2478eaa/README.md) · [Original results with the diff mismatch](../benchmarks/results/2026-12-23-c2fd82a/README.md)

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

### Isolating file output costs

Use the default `--storage cas` for performance decisions. Content-addressed storage is the production target. For `split`, `archive` and `extract-selected`, repeat the same case with `--storage tmpfs` to see how much of the gap remains with ordinary output files.

```sh
for storage in cas tmpfs; do
  dotnet run --project benchmarks -c Release -f net11.0 -- compare --case split --scale large --storage "$storage" --out "tmp/split-$storage.json"
done
```

With `--storage tmpfs`, both `verify` and `compare` select those three jobs by default. Copies and renames reuse existing content in the host tree. Other jobs write only to streams or produce no output files. Reports identify the backend and reject cross-storage regression baselines. Older protocol 3 reports used CAS.

[The control](../benchmarks/TmpfsOutputs.cs) writes each new payload directly to a private file under `/dev/shm`. File creation, writes and close are timed. Workspace setup, verification and deletion are outside the timer. Managed inputs, logical paths, metadata, descriptor tracking and result checks stay the same. Linux always runs on tmpfs. The change in managed time includes staging, hashing, allocation and filesystem I/O. It cannot measure hashing alone or predict a guaranteed saving for CAS.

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

A standalone invocation uses the command registry. A pipeline uses Lokad.Bash and the example host adapter with real bounded pipes. The example PCRE.NET providers handle regexes. Each invocation gets a fresh in-memory test host with a 6 GiB admission limit and up to 768 MiB of stdout and 1 MiB of stderr. Linux runs the corresponding installed program or a fresh Bash process with `pipefail`. Pipeline timing includes GNU `env --default-signal=PIPE` so Bash starts with the usual SIGPIPE disposition even when .NET ignores it. Earlier reports without `env` in the reference tools used a direct Bash launch. The reference environment uses the C locale and UTC. Both sides start with the same generated input bytes. Writable directories are rebuilt for each invocation.

By default the benchmark host commits file outputs through [OutputStore](../benchmarks/OutputStore.cs). Lokad.ContentAddr hashes every write. The store copies the first write into an exact-sized private array. Streaming files append into fixed-size blocks of 4–256 KiB. Commit publishes these arrays without copying their contents. Each reader gets an independent, seekable view limited to the exact file length. Tool and host buffers remain borrowed only for the duration of a write. The allocation measurement includes the store. Its persistent file data is outside the host's working memory allowance.

Gzip results are checked by decompressing the complete stream and comparing it with the original fixture. Tar creation compares ordered member names, kinds and contents. Encoded sizes are retained separately. The host cannot reproduce native ownership and modes, so the comparison excludes those fields, container encoding, and generated timestamps. The catalog does not request metadata preservation.

Before timing, the driver checks status, complete stdout, empty stderr and changes in file names, kinds and contents. It uses lengths and SHA-256 digests over raw bytes. It rejects truncated host output. Subsequent invocations must match the verified result. Native read-only inputs are checked before and after each series. Command-owned descriptors must be closed and all host reservations released on disposal.

`verify` and `compare` exit with status 1 when a job fails verification. Other jobs still run and `compare` retains failed observations in the output file. Use `report` on that file to inspect all outcomes. The expected status for the changed-file comparisons is 1 on each side.

## Reading the results

Each case runs in a separate worker. The managed timer covers dispatch, argument parsing, execution, command cleanup and output capture. Pipeline timing includes parsing the script. Linux timing includes launching the native executable, draining both output streams and waiting for exit. Input generation, host construction, filesystem reset, validation and host disposal are outside both timers. Process launch can dominate small inputs.

The worker warms the managed case at least five times, aiming for two seconds with a cap of 2,048 invocations. It warms Linux twice. It then collects 15 pairs, alternating which side starts. Each side fixes its batch length from the last warmup, targeting 8 ms with one to eight invocations. Every invocation is checked. A sample reports mean elapsed time and allocation per invocation and the highest peak in its batch. Tables use the medians of these samples. Tables rank by extra milliseconds. A ratio above 1 means UnixTools took longer. If either interquartile range exceeds 15% of its median, the driver repeats the job once in a fresh worker. The report uses the repeat and suppresses the gap and ratio if the repeat remains noisy. JSON retains both attempts.

Allocation measures process-wide managed bytes during the timed invocation, including the host and continuations. Peak is the governor's high-water mark. A separate diagnostic invocation counts offered read bytes, accepted write bytes, pipe transfers, opens, metadata requests and directory listings. A read may offer bytes the consumer leaves for a subsequent call.

To compare two revisions on one machine, add `--baseline tmp/old.json` to `report`. The report checks workloads, fixtures, result digests, environment, tool identities and measurement policy before comparing managed timings. A Linux ratio alone cannot establish a regression.
