# Benchmarking UnixTools against Linux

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
