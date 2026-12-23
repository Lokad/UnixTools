# Benchmarking UnixTools against Linux

Run the [benchmark executable](../benchmarks/) from the repository root with .NET 10 or 11 in Release. The comparison needs Linux, a writable tmpfs at `/dev/shm`, Bash, GNU coreutils, grep, sed, gzip and ripgrep. The regular allocation probes still run without arguments.

```sh
dotnet restore Lokad.UnixTools.slnx --locked-mode
dotnet run --project benchmarks -c Release -f net11.0 -- verify --scale small
dotnet run --project benchmarks -c Release -f net11.0 -- compare --case error-count --scale medium --out tmp/error-count.json
dotnet run --project benchmarks -c Release -f net11.0 -- compare --scale all --out tmp/net11.json
dotnet run --project benchmarks -c Release -f net11.0 -- report --input tmp/net11.json --out tmp/net11.md
```

Repeat with `net10.0` and separate output paths. `--case` selects one [catalog ID](../benchmarks/Catalog.cs). The default scale is `small`. `all` covers small, medium and large. `pilot` selects the original 131,072-row event log. Use a quiet machine with the same CPU set for both processes. Build before timing. The driver saves each completed attempt, including failures, to the requested file.

## What runs

A standalone invocation uses the command registry. A pipeline uses Lokad.Bash and the example host adapter with real bounded pipes. The example PCRE.NET providers handle regexes. Each invocation gets a fresh in-memory test host with a 6 GiB admission limit and up to 768 MiB of stdout and 1 MiB of stderr. Linux runs the corresponding installed program or a fresh Bash process with `pipefail`. The reference environment uses the C locale and UTC. Both sides start with the same generated input bytes. Writable directories are rebuilt for each invocation.

Before timing, the driver checks status, complete stdout, empty stderr and changes in file names, kinds and contents. It uses lengths and SHA-256 digests over raw bytes. It rejects truncated host output. Subsequent invocations must match the verified result. Native read-only inputs are checked before and after each series. Command-owned descriptors must be closed and all host reservations released on disposal.

## Reading the results

Each case runs in a separate worker. The managed timer covers dispatch, argument parsing, execution, command cleanup and output capture. Pipeline timing includes parsing the script. Linux timing includes launching the native executable, draining both output streams and waiting for exit. Input generation, host construction, filesystem reset, validation and host disposal are outside both timers. Process launch can dominate small inputs.

The worker warms the managed case at least five times, aiming for two seconds with a cap of 2,048 invocations. It warms Linux twice. It then collects 15 pairs, alternating which side starts. Each side fixes its batch length from the last warmup, targeting 8 ms with one to eight invocations. Every invocation is checked. A sample reports mean elapsed time and allocation per invocation and the highest peak in its batch. Tables use the medians of these samples. Tables rank by extra milliseconds. A ratio above 1 means UnixTools took longer. If either interquartile range exceeds 15% of its median, the driver repeats the job once in a fresh worker. The report uses the repeat and suppresses the gap and ratio if the repeat remains noisy. JSON retains both attempts.

Allocation measures process-wide managed bytes during the timed invocation, including the host and continuations. Peak is the governor's high-water mark. A separate diagnostic invocation counts offered read bytes, accepted write bytes, pipe transfers, opens, metadata requests and directory listings. A read may offer bytes the consumer leaves for a subsequent call.

To compare two revisions on one machine, add `--baseline tmp/old.json` to `report`. The report checks workloads, fixtures, result digests, environment, tool identities and measurement policy before comparing managed timings. A Linux ratio alone cannot establish a regression.
