# UnixTools on .NET 11.0.0

Measured 2026-12-24 11:15 UTC at `bc41090d5d471362d4a18af97316d1b2304fbc07`.
NixOS 26.05 (Yarara), SDK 11.0.100, Intel(R) Core(TM) i7-14700KF, CPUs 20-27.
Release, warm registry and Lokad.Bash, PCRE.NET examples, 6 GiB admission, 768 MiB stdout, Linux CLI on tmpfs, LC_ALL=C, TZ=UTC.
Managed file outputs use the content-addressed store (CAS).

Rows are ordered by extra milliseconds over Linux. The ratio divides managed time by Linux time. Spread shows the interquartile range divided by the median for UnixTools and Linux. An inconclusive row exceeded 15% spread on at least one side. Raw observations retain both attempts.

Allocation includes the host. Peak measures admitted memory. Rates use expanded input bytes, files or archive members. Each timed job has 15 alternating pairs. Native timings include process startup. Flags identify ratios over 3× and allocations over the expanded input size.

## large

| Job | Input MiB | UnixTools ms | Linux ms | Extra ms | Ratio | Alloc MiB | Peak MiB | Rate | Alloc per unit | Spread | Notes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| split | 256.006 | 416.315 | 142.415 | 273.901 | 2.923× | 258.468 | 1.751 | 614.933 MiB/s | 88.657 B/row | 8.734% / 2.582% | allocation |
| archive | 51.786 | 420.954 | 251.106 | 169.848 | 1.676× | 530.98 | 27.572 | 118777.824 files/s | 11135.461 B/file | 4.739% / 1.051% | allocation |
| extract-selected | 88.325 | 112.369 | 792.063 | -679.694 | 0.142× | 55.679 | 28.817 | 444963.371 members/s | 1167.675 B/member | 4.284% / 0.494% | allocation |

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
| archive | 5.135 | 46.769 | 26.406 | 20.363 | 1.771× | 61.057 | 4.178 | 106908.879 files/s | 12804.563 B/file | 11.956% / 2.19% | allocation |
| extract-selected | 8.784 | 8.788 | 13.37 | -4.582 | 0.657× | 5.711 | 3.126 | 568983.568 members/s | 1197.611 B/member | 12.703% / 2.18% | allocation |
| split | 15.995 | 26.634 | 10.723 | — | — | 16.22 | 1.58 | 600.549 MiB/s | 89.049 B/row | 25.069% / 18.97% | inconclusive, allocation |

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
