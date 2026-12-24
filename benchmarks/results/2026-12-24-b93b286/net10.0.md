# UnixTools on .NET 10.0.15

Measured 2026-12-24 11:34 UTC at `b93b28686f1b4e3e72381a01295b6133decb66d7`.
NixOS 26.05 (Yarara), SDK 11.0.100, Intel(R) Core(TM) i7-14700KF, CPUs 20-27.
Release, warm registry and Lokad.Bash, PCRE.NET examples, 6 GiB admission, 768 MiB stdout, Linux CLI on tmpfs, LC_ALL=C, TZ=UTC.
Managed file outputs use the content-addressed store (CAS).
Change compares managed elapsed time with `bc41090d5d471362d4a18af97316d1b2304fbc07`. Positive values indicate more time.

Rows are ordered by extra milliseconds over Linux. The ratio divides managed time by Linux time. Spread shows the interquartile range divided by the median for UnixTools and Linux. An inconclusive row exceeded 15% spread on at least one side. Raw observations retain both attempts.

Allocation includes the host. Peak measures admitted memory. Rates use expanded input bytes, files or archive members. Each timed job has 15 alternating pairs. Native timings include process startup. Flags identify ratios over 3× and allocations over the expanded input size.

## large

| Job | Input MiB | UnixTools ms | Linux ms | Extra ms | Ratio | Alloc MiB | Peak MiB | Rate | Alloc per unit | Spread | Notes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| split | 256.006 | 389.458 | 144.45 | 245.009 | 2.696× | 258.516 | 1.751 | 657.339 MiB/s | 88.673 B/row | 11.738% / 0.901% | allocation, change -2.688% |
| archive | 51.786 | 379.887 | 250.332 | 129.555 | 1.518× | 283.024 | 27.572 | 131618.225 files/s | 5935.442 B/file | 8.39% / 1.094% | allocation, change -11.047% |
| extract-selected | 88.325 | 111.095 | 790.399 | -679.304 | 0.141× | 54.986 | 28.817 | 450064.854 members/s | 1153.138 B/member | 6.055% / 0.237% | allocation, change -5.826% |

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
| split | 15.995 | 25.06 | 10.521 | 14.539 | 2.382× | 16.226 | 1.58 | 638.285 MiB/s | 89.081 B/row | 7.393% / 2.47% | allocation, change -2.624% |
| archive | 5.135 | 35.749 | 26.27 | 9.479 | 1.361× | 30.968 | 4.178 | 139864.052 files/s | 6494.52 B/file | 7.103% / 5.06% | allocation, change -18.406% |
| extract-selected | 8.784 | 9.044 | 13.355 | -4.311 | 0.677× | 5.642 | 3.126 | 552858.833 members/s | 1183.147 B/member | 11.168% / 3.284% | allocation, change -0.357% |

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
