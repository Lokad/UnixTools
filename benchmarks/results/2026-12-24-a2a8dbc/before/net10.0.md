# UnixTools on .NET 10.0.15

Measured 2026-12-24 10:37 UTC at `e32a90c467710cd7e7bc3f43598f41b6bc69f1a5`.
NixOS 26.05 (Yarara), SDK 11.0.100, Intel(R) Core(TM) i7-14700KF, CPUs 20-27.
Release, warm registry and Lokad.Bash, PCRE.NET examples, 6 GiB admission, 768 MiB stdout, Linux CLI on tmpfs, LC_ALL=C, TZ=UTC.

Rows are ordered by extra milliseconds over Linux. The ratio divides managed time by Linux time. Spread shows the interquartile range divided by the median for UnixTools and Linux. An inconclusive row exceeded 15% spread on at least one side. Raw observations retain both attempts.

Allocation includes the host. Peak measures admitted memory. Rates use expanded input bytes, files or archive members. Each timed job has 15 alternating pairs. Native timings include process startup. Flags identify ratios over 3× and allocations over the expanded input size.

## medium

| Job | Input MiB | UnixTools ms | Linux ms | Extra ms | Ratio | Alloc MiB | Peak MiB | Rate | Alloc per unit | Spread | Notes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| archive | 5.135 | 47.575 | 26.526 | 21.05 | 1.794× | 61.354 | 4.178 | 105096.994 files/s | 12866.818 B/file | 13.925% / 2.879% | allocation |
| split | 15.995 | 28.148 | 10.44 | 17.708 | 2.696× | 32.22 | 1.58 | 568.252 MiB/s | 176.884 B/row | 12.557% / 3.995% | allocation |
| rewrite | 15.995 | 52.572 | 37.953 | 14.619 | 1.385× | 67.963 | 64.991 | 304.252 MiB/s | 373.113 B/row | 7.164% / 7.107% | allocation |
| added | 3.182 | 11.5 | 9.627 | 1.873 | 1.195× | 0.393 | 0.564 | 276.731 MiB/s | 1.111 B/row | 1.57% / 5.366% |  |
| transfer-count | 15.995 | 3.132 | 5.915 | -2.783 | 0.53× | 0.725 | 0.385 | 5106.955 MiB/s | 3.978 B/row | 12.528% / 3.524% |  |
| copy-tree | 5.135 | 19.48 | 49.31 | -29.831 | 0.395× | 17.755 | 5.813 | 256677.464 files/s | 3723.542 B/file | 13.722% / 3.243% | allocation |
| usage | 0.181 | 11.717 | 11.279 | — | — | 12.198 | 4.095 | 426804.81 files/s | 2557.589 B/file | 15.435% / 11.134% | inconclusive, allocation |

<details><summary>Workload sizes and host operations</summary>

Sizes are bytes. Output counts decoded content for gzip and member content for tar. Encoded sizes show UnixTools / Linux. The untimed host pass counts calls and bytes written to pipes.

| Job | Input | Expanded | Rows | Files | Members | Matches | Stdout | File changes | Encoded | Reads | Writes | Pipe bytes | Opens | Metadata | Listings |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| added | 3336876 | 3336876 | 370764 | 2 | 0 | 0 | 101124 | 0 | — | 52 | 2 | 0 | 2 | 2 | 0 |
| archive | 5384664 | 5384664 | 0 | 5000 | 0 | 0 | 0 | 5384664 | 9254912 / 9256960 | 5000 | 842 | 0 | 5001 | 2 | 101 |
| copy-tree | 5384664 | 5384664 | 0 | 5000 | 0 | 0 | 0 | 5384664 | — | 0 | 0 | 0 | 0 | 2 | 101 |
| rewrite | 16772135 | 16772135 | 191000 | 1 | 0 | 11126 | 16805513 | 0 | — | 514 | 514 | 0 | 1 | 1 | 0 |
| split | 16772135 | 16772135 | 191000 | 1 | 0 | 0 | 0 | 16772135 | — | 256 | 275 | 0 | 21 | 21 | 0 |
| transfer-count | 16772135 | 16772135 | 191000 | 1 | 0 | 0 | 7 | 0 | — | 513 | 257 | 16772135 | 1 | 1 | 0 |
| usage | 190000 | 190000 | 0 | 5001 | 0 | 0 | 140012 | 0 | — | 2 | 5001 | 0 | 1 | 5001 | 0 |

</details>

## large

| Job | Input MiB | UnixTools ms | Linux ms | Extra ms | Ratio | Alloc MiB | Peak MiB | Rate | Alloc per unit | Spread | Notes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| split | 256.006 | 432.038 | 124.115 | 307.924 | 3.481× | 514.541 | 1.751 | 592.554 MiB/s | 176.492 B/row | 6.859% / 4.589% | slow, allocation |
| rewrite | 256.006 | 913.627 | 621.754 | 291.873 | 1.469× | 1086.283 | 1023.892 | 280.209 MiB/s | 372.604 B/row | 8.709% / 9.267% | allocation |
| archive | 51.786 | 441.692 | 247.863 | 193.829 | 1.782× | 534.083 | 27.572 | 113200.977 files/s | 11200.526 B/file | 4.267% / 1.104% | allocation |
| added | 50.933 | 196.299 | 132.846 | 63.453 | 1.478× | 4.245 | 4.314 | 259.468 MiB/s | 0.75 B/row | 0.979% / 0.652% |  |
| usage | 1.812 | 150.815 | 103.03 | 47.785 | 1.464× | 119.316 | 37.816 | 331538.42 files/s | 2502.196 B/file | 8.665% / 2.083% | allocation |
| recent | 256.006 | 0.066 | 0.984 | -0.918 | 0.067× | 0.14 | 0.126 | 3893630.488 MiB/s | 0.048 B/row | 9.116% / 7.543% |  |
| context | 256.006 | 73.888 | 75.423 | -1.535 | 0.98× | 33.526 | 26.418 | 3464.783 MiB/s | 11.5 B/row | 7.247% / 9.77% |  |
| error-rows | 256.006 | 49.52 | 64.257 | -14.737 | 0.771× | 6.052 | 5.606 | 5169.764 MiB/s | 2.076 B/row | 1.703% / 5.944% |  |
| error-summary | 256.006 | 47.942 | 78.288 | -30.346 | 0.612× | 6.472 | 8.023 | 5339.926 MiB/s | 2.22 B/row | 3.725% / 1.568% |  |

<details><summary>Workload sizes and host operations</summary>

Sizes are bytes. Output counts decoded content for gzip and member content for tar. Encoded sizes show UnixTools / Linux. The untimed host pass counts calls and bytes written to pipes.

| Job | Input | Expanded | Rows | Files | Members | Matches | Stdout | File changes | Encoded | Reads | Writes | Pipe bytes | Opens | Metadata | Listings |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| added | 53407584 | 53407584 | 5934176 | 2 | 0 | 0 | 1618416 | 0 | — | 868 | 25 | 0 | 2 | 2 | 0 |
| archive | 54301792 | 54301792 | 0 | 50000 | 0 | 0 | 0 | 54301792 | 92587008 / 92590080 | 50000 | 8417 | 0 | 50001 | 2 | 101 |
| context | 268441962 | 268441962 | 3057000 | 1 | 0 | 29680 | 13148430 | 0 | — | 4099 | 4099 | 0 | 1 | 1 | 0 |
| error-rows | 268441962 | 268441962 | 3057000 | 1 | 0 | 29680 | 2635657 | 0 | — | 4099 | 4099 | 0 | 1 | 1 | 0 |
| error-summary | 268441962 | 268441962 | 3057000 | 1 | 0 | 29680 | 150 | 0 | — | 8250 | 4146 | 3052287 | 1 | 1 | 0 |
| recent | 268441962 | 268441962 | 3057000 | 1 | 0 | 0 | 8780 | 0 | — | 1 | 1 | 0 | 1 | 1 | 0 |
| rewrite | 268441962 | 268441962 | 3057000 | 1 | 0 | 178078 | 268976196 | 0 | — | 8218 | 8218 | 0 | 1 | 1 | 0 |
| split | 268441962 | 268441962 | 3057000 | 1 | 0 | 0 | 0 | 268441962 | — | 4097 | 4402 | 0 | 307 | 307 | 0 |
| usage | 1900000 | 1900000 | 0 | 50001 | 0 | 0 | 1400013 | 0 | — | 20 | 50001 | 0 | 1 | 50001 | 0 |

</details>

## dense

| Job | Input MiB | UnixTools ms | Linux ms | Extra ms | Ratio | Alloc MiB | Peak MiB | Rate | Alloc per unit | Spread | Notes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| error-rows | 16.03 | 9.478 | 9.212 | 0.266 | 1.029× | 13.041 | 12.99 | 1691.266 MiB/s | 71.592 B/row | 12.204% / 6.015% |  |
| error-summary | 16.03 | 15.496 | 26.052 | — | — | 2.173 | 10.268 | 1034.442 MiB/s | 11.927 B/row | 24.753% / 39.995% | inconclusive |

<details><summary>Workload sizes and host operations</summary>

Sizes are bytes. Output counts decoded content for gzip and member content for tar. Encoded sizes show UnixTools / Linux. The untimed host pass counts calls and bytes written to pipes.

| Job | Input | Expanded | Rows | Files | Members | Matches | Stdout | File changes | Encoded | Reads | Writes | Pipe bytes | Opens | Metadata | Listings |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| error-rows | 16808480 | 16808480 | 191000 | 1 | 0 | 38200 | 3392256 | 0 | — | 258 | 258 | 0 | 1 | 1 | 0 |
| error-summary | 16808480 | 16808480 | 191000 | 1 | 0 | 38200 | 150 | 0 | — | 569 | 307 | 3928166 | 1 | 1 | 0 |

</details>

## intermediate

| Job | Input MiB | UnixTools ms | Linux ms | Extra ms | Ratio | Alloc MiB | Peak MiB | Rate | Alloc per unit | Spread | Notes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| recent | 63.981 | 0.068 | 0.972 | -0.905 | 0.069× | 0.14 | 0.126 | 947334.703 MiB/s | 0.192 B/row | 6.163% / 6.385% |  |

<details><summary>Workload sizes and host operations</summary>

Sizes are bytes. Output counts decoded content for gzip and member content for tar. Encoded sizes show UnixTools / Linux. The untimed host pass counts calls and bytes written to pipes.

| Job | Input | Expanded | Rows | Files | Members | Matches | Stdout | File changes | Encoded | Reads | Writes | Pipe bytes | Opens | Metadata | Listings |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| recent | 67088540 | 67088540 | 764000 | 1 | 0 | 0 | 8784 | 0 | — | 1 | 1 | 0 | 1 | 1 | 0 |

</details>

## Commands

| Job | Invocation |
| --- | --- |
| added | `comm -13 old.keys new.keys` |
| archive | `tar --sort=name -cf bundle.tar reports` |
| context | `grep -F -C2 ERROR events.tsv` |
| copy-tree | `cp -R reports snapshot` |
| error-rows | `grep -F ERROR events.tsv` |
| error-summary | `grep -F ERROR events.tsv \| cut -f3 \| sort \| uniq -c \| sort -nr \| head -10` |
| recent | `tail -n 100 events.tsv` |
| rewrite | `sed s/WARN/WARNING/g events.tsv` |
| split | `split -l 10000 events.tsv batch-` |
| transfer-count | `cat events.tsv \| wc -l` |
| usage | `du -bc --files0-from=paths.nul` |
