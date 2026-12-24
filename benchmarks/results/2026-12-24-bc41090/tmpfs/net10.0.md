# UnixTools on .NET 10.0.15

Measured 2026-12-24 11:16 UTC at `bc41090d5d471362d4a18af97316d1b2304fbc07`.
NixOS 26.05 (Yarara), SDK 11.0.100, Intel(R) Core(TM) i7-14700KF, CPUs 20-27.
Release, warm registry and Lokad.Bash, PCRE.NET examples, 6 GiB admission, 768 MiB stdout, Linux CLI on tmpfs, LC_ALL=C, TZ=UTC.
Managed file outputs use ordinary tmpfs files for diagnosis. Inputs and metadata still use the host tree.

Rows are ordered by extra milliseconds over Linux. The ratio divides managed time by Linux time. Spread shows the interquartile range divided by the median for UnixTools and Linux. An inconclusive row exceeded 15% spread on at least one side. Raw observations retain both attempts.

Allocation includes the host. Peak measures admitted memory. Rates use expanded input bytes, files or archive members. Each timed job has 15 alternating pairs. Native timings include process startup. Flags identify ratios over 3× and allocations over the expanded input size.

## large

| Job | Input MiB | UnixTools ms | Linux ms | Extra ms | Ratio | Alloc MiB | Peak MiB | Rate | Alloc per unit | Spread | Notes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| archive | 51.786 | 283.836 | 252.561 | 31.275 | 1.124× | 192.321 | 26.072 | 176157.939 files/s | 4033.264 B/file | 3.251% / 2.746% | allocation |
| split | 256.006 | 128.782 | 143.949 | -15.167 | 0.895× | 2.192 | 0.251 | 1987.901 MiB/s | 0.752 B/row | 2.106% / 2.12% |  |
| extract-selected | 88.325 | 103.98 | 846.491 | -742.511 | 0.123× | 36.357 | 28.814 | 480862.629 members/s | 762.46 B/member | 8.127% / 8.748% |  |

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
| archive | 5.135 | 27.875 | 26.205 | 1.67 | 1.064× | 20.015 | 2.678 | 179374.771 files/s | 4197.523 B/file | 9.582% / 1.976% | allocation |
| split | 15.995 | 7.863 | 10.8 | -2.938 | 0.728× | 0.207 | 0.08 | 2034.36 MiB/s | 1.139 B/row | 6.011% / 6.023% |  |
| extract-selected | 8.784 | 11.938 | 13.395 | — | — | 3.773 | 3.126 | 418820.1 members/s | 791.162 B/member | 58.23% / 2.744% | inconclusive |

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
