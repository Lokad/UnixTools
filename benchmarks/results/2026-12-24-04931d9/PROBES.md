# Where the time goes

These local experiments use the same synthetic [workloads](../../Catalog.cs) as the comparison. They help distinguish the command, provider and sample host. The numbers are medians of 15 measurements on each runtime. A question mark flags an interquartile range above 15% of the median. Timings from separate experiments cannot be added or subtracted to predict the full command time.

## Output storage and capture

The [component measurements](components.csv) include isolated storage, destination, capture and matcher probes on CPUs 16–19. The regular comparison uses CPUs 20–27. Each storage sample starts a new in-memory content store and commits the same 306 pre-sliced outputs, totalling 268,441,962 bytes. Staged variants append at the original 64 KiB input boundaries. Each sample checks total committed size and reservation release. The main comparison verifies the actual filenames and bytes.

| Storage variant | .NET 10 ms | .NET 11 ms | Allocated MiB |
| --- | ---: | ---: | ---: |
| Direct commits from known slices | 396.96 | 415.06 | 512.2 |
| Staged in growing arrays | 512.39 | 500.46 | 1,098.4 |
| Staged in reusable arrays | 444.44 | 429.20 | 512.2 |

The [sample host](../../../tests/Lokad.UnixTools.Tests/Fixtures/Hosting/Files/BlobFileDescriptor.cs) now returns temporary arrays after the asynchronous consumer finishes. The store still computes content addresses and copies bytes. Its direct commit cost alone is substantial. Other hosts can have different publication costs. `split` still issues 4,402 command writes for the large fixture.

For `tar`, [named uncompressed output](../../../src/Lokad.UnixTools/Tools/Tar.Creation.cs) uses a 10 KiB buffer. Writes fell from 149,508 to 8,417 for 92,587,008 archive bytes. A separate destination control measured 428.29 ms for stored output and 325.03 ms for stdout on .NET 10. On .NET 11 the medians were 425.62 and 318.04 ms respectively. Both variants checked the ordered members against Linux. Stdout stays immediate so a closed reader can stop the traversal. Destination choice changes capture, buffering and publication together.

The `sed` matching probe scanned all 3,057,000 input rows, calling the compiled provider once per line and checking the capture length and final match count of 178,078. On .NET 10, input scanning and matching fell from 116.02 to 80.13 ms. On .NET 11 the change was 120.19 to 77.89 ms. The provider still compiles the expression before taking the literal path. Running the substitution with `-n` and no print command took 432.87 and 401.42 ms respectively, including dispatch and input processing.

A separate [capture](../../../tests/Lokad.UnixTools.Tests/Fixtures/Hosting/Files/AccumulatorBuffer.cs) received 32 KiB writes. Growing to exactly 256 MiB allocated 512 MiB cumulatively. Growing to 268,976,196 bytes, the actual large rewrite output, allocated 1,024 MiB. The elapsed samples were noisy on both runtimes. This establishes an allocation threshold without assigning a specific share of the elapsed gap to it.

## Instrumented baseline

A separate instrumented build of `c4e82d5` on CPUs 12–15 timed the operations below inside the managed command. These runs verified each result. They include instrumentation overhead, particularly for per-record operations. The `stages` rows in [components.csv](components.csv) report allocation for the whole command only.

| Operation | .NET 10 ms | .NET 11 ms |
| --- | ---: | ---: |
| Tar entry creation | 5.62 ? | 6.40 ? |
| Tar writer calls including input and output | 187.32 | 204.47 |
| Join default record formatting and writes | 362.53 | 344.05 |
| Grep before-context retention | 2.34 | 2.54 |
| Grep context line formatting, separators and writes | 45.80 | 44.27 |
| Intermediate numeric sort input, key extraction and collection | 92.03 | 107.83 |
| Integer range pass | 1.40 | 1.55 |
| Bucket counts | 1.54 | 1.70 |
| Bucket offsets | 0.04 | 0.04 |
| Scatter | 9.05 ? | 10.70 ? |
| Copy back to list | 3.23 | 2.31 |
| Tie checks and sorting | 12.39 | 13.60 |
| Sorted output including capture | 33.36 | 37.60 ? |
| Wide ls host listing request | 2.95 ? | 1.53 ? |
| Entry conversion | 8.43 ? | 6.99 ? |
| Listing order check and sort if needed | 2.75 ? | 3.10 ? |
| Single-column formatting and writes before final flush | 2.29 ? | 2.66 ? |

The sort probe used 764,000 rows. The collection stage dominated the removed copy-back pass. Numeric parsing still falls back for fractional and high-precision inputs. The command keeps full-line tie breaking unless stable or unique mode selects input order. For grep, output took much longer than retaining the preceding two lines. The context queue still owns copies of retained rows.

## Directory traversal

[Directory samples](directories.csv) use CPUs 12–15 and rotate fresh managed, preloaded managed and Linux runs. Each sample averages four invocations, or two for `usage`. Preloading enumerates fixture directories on that invocation's fresh host before timing. This moves the initial import and accounting outside the clock and changes the cache and garbage collection state. The listing request above cannot capture all import costs because the first path lookup can already load the tree.

The command rows retain the downstream sort for `discover` and `list-tree`. Producer rows run `find` or `rg --files` alone. Sorting after the clock allowed comparison against the full pipeline, preserving duplicates and NUL or LF framing. The Linux and preloaded times in this table accompany the final build. Fresh times and allocation compare `c4e82d5` with `04931d9`.

| Scope | Workload | .NET | Fresh before ms | Fresh after ms | Linux ms | Preloaded after ms | Allocated MiB |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Command | `discover` | 10 | 49.50 | 38.08 ? | 23.92 | 30.62 | 69.3 → 47.0 |
| Command | `discover` | 11 | 44.69 | 38.59 | 24.89 | 31.29 | 69.4 → 47.0 |
| Command | `list-tree` | 10 | 45.05 ? | 27.23 | 19.09 | 22.21 ? | 40.5 → 36.9 |
| Command | `list-tree` | 11 | 31.54 | 31.96 | 20.78 | 24.66 | 40.5 → 36.9 |
| Command | `list-wide` | 10 | 28.56 ? | 11.83 ? | 17.94 | 5.68 ? | 41.7 → 15.9 |
| Command | `list-wide` | 11 | 21.71 | 12.92 | 20.18 | 6.11 ? | 41.7 → 15.9 |
| Command | `usage` | 10 | 110.75 | 97.52 | 62.69 ? | 94.39 | 121.8 → 119.3 |
| Command | `usage` | 11 | 96.15 | 101.36 | 81.72 | 100.28 | 119.9 → 117.4 |
| Producer | `discover` | 10 | 38.68 | 29.75 | 20.19 | 24.95 ? | 60.6 → 38.3 |
| Producer | `discover` | 11 | 38.10 | 30.38 | 20.43 | 25.93 | 60.6 → 38.3 |
| Producer | `list-tree` | 10 | 27.94 ? | 21.98 | 15.25 | 15.37 ? | 32.4 → 28.8 |
| Producer | `list-tree` | 11 | 27.85 ? | 22.40 | 15.02 | 16.67 ? | 32.4 → 28.8 |

Sampled stacks showed repeated source-node initialization, path creation, per-file visits and large listing-entry copies. The [tree importer](../../../tests/Lokad.UnixTools.Tests/Fixtures/Hosting/Tree/FileTree.SourceModel.cs) now applies new nodes once and sizes its child map from the listing. The commands reuse metadata-free visits for regular files in `find`, dispatch discoveries directly in `rg` and keep compact slots for plain `ls` names. The isolated producers still take about 1.4–1.5× Linux on fresh hosts. The .NET 11 `list-tree` pipeline barely changed despite the faster producer. These separate trials cannot attribute the difference to sort alone.

## Early pipe closure

The [early-close probe](early-close.csv) used the dense fixture, with `pipefail`, outside the speed comparison. Both builds returned the exact first stdout row in all 15 trials per pipeline per runtime. **Exit behavior differed from Linux on both builds.** A Linux child launched by the benchmark inherited a different SIGPIPE disposition from a shell with the default signal action. The table shows both observations. No speed ratio is valid for this probe.

| Pipeline | UnixTools | Linux launched by .NET | Bash with default SIGPIPE |
| --- | ---: | ---: | ---: |
| `grep -F ERROR events.tsv \| head -n1` | 0 | 2 | 141 |
| `grep -F ERROR events.tsv \| cut -f3 \| head -n1` | 0 | 1 | 141 |

The UnixTools host reports a closed reader as a normal stop. With default SIGPIPE, Bash reported a signalled producer. The .NET-launched Linux commands reported a broken pipe. The optimization leaves the host's status handling unchanged.

On the direct pipeline, the first write still sends one line. The final build made 21 pipe writes instead of 66, but the bytes accepted before closure grew from 5,773 to 251,134. The longer pipeline also showed scheduling variability. Lower write counts can mean more unused data in flight. Standard input, unsized streams, limited searches and `--line-buffered` output keep immediate writes.
