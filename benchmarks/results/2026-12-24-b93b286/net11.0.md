# UnixTools on .NET 11.0.0

Measured 2026-12-24 11:33 UTC at `b93b28686f1b4e3e72381a01295b6133decb66d7`.
NixOS 26.05 (Yarara), SDK 11.0.100, Intel(R) Core(TM) i7-14700KF, CPUs 20-27.
Release, warm registry and Lokad.Bash, PCRE.NET examples, 6 GiB admission, 768 MiB stdout, Linux CLI on tmpfs, LC_ALL=C, TZ=UTC.
Managed file outputs use the content-addressed store (CAS).
Change compares managed elapsed time with `bc41090d5d471362d4a18af97316d1b2304fbc07`. Positive values indicate more time.

Rows are ordered by extra milliseconds over Linux. The ratio divides managed time by Linux time. Spread shows the interquartile range divided by the median for UnixTools and Linux. An inconclusive row exceeded 15% spread on at least one side. Raw observations retain both attempts.

Allocation includes the host. Peak measures admitted memory. Rates use expanded input bytes, files or archive members. Each timed job has 15 alternating pairs. Native timings include process startup. Flags identify ratios over 3× and allocations over the expanded input size.

## large

| Job | Input MiB | UnixTools ms | Linux ms | Extra ms | Ratio | Alloc MiB | Peak MiB | Rate | Alloc per unit | Spread | Notes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| split | 256.006 | 387.859 | 135.249 | 252.61 | 2.868× | 258.465 | 1.751 | 660.05 MiB/s | 88.656 B/row | 9.877% / 8.099% | allocation, change -6.835% |
| archive | 51.786 | 363.61 | 248.923 | 114.688 | 1.461× | 279.92 | 27.572 | 137509.894 files/s | 5870.344 B/file | 7.771% / 0.949% | allocation, change -13.622% |
| extract-selected | 88.325 | 106.884 | 789.34 | -682.456 | 0.135× | 55.66 | 28.817 | 467796.426 members/s | 1167.274 B/member | 4.757% / 0.204% | allocation, change -4.881% |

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
| split | 15.995 | 25.478 | 10.524 | 14.954 | 2.421× | 16.221 | 1.58 | 627.81 MiB/s | 89.049 B/row | 14.646% / 2.244% | allocation, change uncertain |
| archive | 5.135 | 34.637 | 26.376 | 8.261 | 1.313× | 30.67 | 4.178 | 144352.636 files/s | 6431.968 B/file | 14.155% / 2.704% | allocation, change -25.939% |
| extract-selected | 8.784 | 8.615 | 13.425 | -4.809 | 0.642× | 5.709 | 3.126 | 580362.843 members/s | 1197.211 B/member | 12.834% / 2.38% | allocation, change -1.961% |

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
