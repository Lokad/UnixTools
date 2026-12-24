# UnixTools on .NET 11.0.0

Measured 2026-12-24 11:15 UTC at `bc41090d5d471362d4a18af97316d1b2304fbc07`.
NixOS 26.05 (Yarara), SDK 11.0.100, Intel(R) Core(TM) i7-14700KF, CPUs 20-27.
Release, warm registry and Lokad.Bash, PCRE.NET examples, 6 GiB admission, 768 MiB stdout, Linux CLI on tmpfs, LC_ALL=C, TZ=UTC.
Managed file outputs use ordinary tmpfs files for diagnosis. Inputs and metadata still use the host tree.

Rows are ordered by extra milliseconds over Linux. The ratio divides managed time by Linux time. Spread shows the interquartile range divided by the median for UnixTools and Linux. An inconclusive row exceeded 15% spread on at least one side. Raw observations retain both attempts.

Allocation includes the host. Peak measures admitted memory. Rates use expanded input bytes, files or archive members. Each timed job has 15 alternating pairs. Native timings include process startup. Flags identify ratios over 3× and allocations over the expanded input size.

## large

| Job | Input MiB | UnixTools ms | Linux ms | Extra ms | Ratio | Alloc MiB | Peak MiB | Rate | Alloc per unit | Spread | Notes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| archive | 51.786 | 270.819 | 247.944 | 22.874 | 1.092× | 189.218 | 26.072 | 184625.496 files/s | 3968.192 B/file | 5.583% / 1.05% | allocation |
| split | 256.006 | 126.374 | 142.603 | -16.229 | 0.886× | 2.135 | 0.251 | 2025.789 MiB/s | 0.732 B/row | 1.936% / 1.779% |  |
| extract-selected | 88.325 | 99.069 | 789.824 | -690.755 | 0.125× | 36.993 | 28.814 | 504698.745 members/s | 775.789 B/member | 2.213% / 0.415% |  |

<details><summary>Workload sizes and host operations</summary>

Sizes are bytes. Output counts decoded content for gzip and member content for tar. Encoded sizes show UnixTools / Linux. The untimed host pass counts calls and bytes written to pipes.

| Job | Input | Expanded | Rows | Files | Members | Matches | Stdout | File changes | Encoded | Reads | Writes | Pipe bytes | Opens | Metadata | Listings |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| archive | 54301792 | 54301792 | 0 | 50000 | 0 | 0 | 0 | 54301792 | 92587008 / 92590080 | 50000 | 8417 | 0 | 50001 | 2 | 101 |
| extract-selected | 92615296 | 54301792 | 0 | 2 | 50000 | 2500 | 0 | 17912960 | — | 1409 | 2767 | 0 | 2502 | 2 | 0 |
| split | 268441962 | 268441962 | 3057000 | 1 | 0 | 0 | 0 | 268441962 | — | 4097 | 4402 | 0 | 307 | 307 | 0 |

</details>

## medium

| Job | Input MiB | UnixTools ms | Linux ms | Extra ms | Ratio | Alloc MiB | Peak MiB | Rate | Alloc per unit | Spread | Notes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| archive | 5.135 | 27.367 | 26.795 | 0.572 | 1.021× | 19.717 | 2.678 | 182702.462 files/s | 4134.918 B/file | 12.871% / 1.786% | allocation |
| split | 15.995 | 7.312 | 10.452 | -3.139 | 0.7× | 0.204 | 0.08 | 2187.476 MiB/s | 1.119 B/row | 4.831% / 3.147% |  |
| extract-selected | 8.784 | 9.574 | 13.703 | — | — | 3.836 | 3.126 | 522247.754 members/s | 804.426 B/member | 29.563% / 3.357% | inconclusive |

<details><summary>Workload sizes and host operations</summary>

Sizes are bytes. Output counts decoded content for gzip and member content for tar. Encoded sizes show UnixTools / Linux. The untimed host pass counts calls and bytes written to pipes.

| Job | Input | Expanded | Rows | Files | Members | Matches | Stdout | File changes | Encoded | Reads | Writes | Pipe bytes | Opens | Metadata | Listings |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| archive | 5384664 | 5384664 | 0 | 5000 | 0 | 0 | 0 | 5384664 | 9254912 / 9256960 | 5000 | 842 | 0 | 5001 | 2 | 101 |
| extract-selected | 9211200 | 5384664 | 0 | 2 | 5000 | 250 | 0 | 1790240 | — | 141 | 273 | 0 | 252 | 2 | 0 |
| split | 16772135 | 16772135 | 191000 | 1 | 0 | 0 | 0 | 16772135 | — | 256 | 275 | 0 | 21 | 21 | 0 |

</details>

## Commands

| Job | Invocation |
| --- | --- |
| archive | `tar --sort=name -cf bundle.tar reports` |
| extract-selected | `tar -xf input.tar --no-recursion -T selected.txt` |
| split | `split -l 10000 events.tsv batch-` |
