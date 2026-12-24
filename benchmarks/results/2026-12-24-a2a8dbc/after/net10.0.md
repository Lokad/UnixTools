# UnixTools on .NET 10.0.15

Measured 2026-12-24 10:55 UTC at `a2a8dbc8f1fb9b9a7938ba62fa77f7ac63cd2829`.
NixOS 26.05 (Yarara), SDK 11.0.100, Intel(R) Core(TM) i7-14700KF, CPUs 20-27.
Release, warm registry and Lokad.Bash, PCRE.NET examples, 6 GiB admission, 768 MiB stdout, Linux CLI on tmpfs, LC_ALL=C, TZ=UTC.

Rows are ordered by extra milliseconds over Linux. The ratio divides managed time by Linux time. Spread shows the interquartile range divided by the median for UnixTools and Linux. An inconclusive row exceeded 15% spread on at least one side. Raw observations retain both attempts.

Allocation includes the host. Peak measures admitted memory. Rates use expanded input bytes, files or archive members. Each timed job has 15 alternating pairs. Native timings include process startup. Flags identify ratios over 3× and allocations over the expanded input size.

## medium

| Job | Input MiB | UnixTools ms | Linux ms | Extra ms | Ratio | Alloc MiB | Peak MiB | Rate | Alloc per unit | Spread | Notes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| archive | 5.135 | 47.319 | 26.987 | 20.332 | 1.753× | 61.355 | 4.178 | 105665.577 files/s | 12867.08 B/file | 7.452% / 1.295% | allocation |
| split | 15.995 | 25.629 | 10.379 | 15.25 | 2.469× | 16.224 | 1.58 | 624.106 MiB/s | 89.068 B/row | 8.127% / 6.268% | allocation |
| added | 3.182 | 8.255 | 9.405 | -1.15 | 0.878× | 0.393 | 0.564 | 385.499 MiB/s | 1.111 B/row | 1.162% / 5.051% |  |
| usage | 0.181 | 9.26 | 11.738 | -2.478 | 0.789× | 8.964 | 4.126 | 540064.795 files/s | 1879.488 B/file | 7.884% / 4.109% | allocation |
| transfer-count | 15.995 | 2.903 | 6.544 | -3.641 | 0.444× | 0.685 | 0.26 | 5509.112 MiB/s | 3.762 B/row | 10.209% / 4.842% |  |
| copy-tree | 5.135 | 19.256 | 50.109 | -30.852 | 0.384× | 17.755 | 5.813 | 259657.979 files/s | 3723.542 B/file | 10.386% / 1.491% | allocation |
| rewrite | 15.995 | 56.517 | 46.42 | — | — | 67.963 | 64.991 | 283.015 MiB/s | 373.113 B/row | 6.727% / 39.279% | inconclusive, allocation |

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
| usage | 190000 | 190000 | 0 | 5001 | 0 | 0 | 140012 | 0 | — | 2 | 5001 | 0 | 1 | 80 | 0 |

</details>

## large

| Job | Input MiB | UnixTools ms | Linux ms | Extra ms | Ratio | Alloc MiB | Peak MiB | Rate | Alloc per unit | Spread | Notes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| split | 256.006 | 432.823 | 123.746 | 309.077 | 3.498× | 258.518 | 1.751 | 591.48 MiB/s | 88.674 B/row | 6.068% / 12.378% | slow, allocation |
| rewrite | 256.006 | 931.264 | 642.727 | 288.537 | 1.449× | 1086.285 | 1023.892 | 274.902 MiB/s | 372.605 B/row | 7.004% / 14.557% | allocation |
| archive | 51.786 | 461.83 | 253.222 | 208.607 | 1.824× | 534.081 | 27.572 | 108265.063 files/s | 11200.493 B/file | 7.107% / 2.21% | allocation |
| usage | 1.812 | 126.544 | 104.918 | 21.626 | 1.206× | 86.949 | 37.847 | 395126.762 files/s | 1823.409 B/file | 7.314% / 3.236% | allocation |
| added | 50.933 | 138.184 | 132.371 | 5.813 | 1.044× | 4.245 | 4.314 | 368.592 MiB/s | 0.75 B/row | 0.62% / 1.27% |  |
| recent | 256.006 | 0.069 | 0.953 | -0.884 | 0.073× | 0.14 | 0.126 | 3700848.639 MiB/s | 0.048 B/row | 10.336% / 6.092% |  |
| context | 256.006 | 71.256 | 77.09 | -5.834 | 0.924× | 33.526 | 26.418 | 3592.787 MiB/s | 11.5 B/row | 11.985% / 2.981% |  |
| error-rows | 256.006 | 49.909 | 69.956 | -20.047 | 0.713× | 6.052 | 5.606 | 5129.46 MiB/s | 2.076 B/row | 1.218% / 6.629% |  |
| error-summary | 256.006 | 46.059 | 79.354 | -33.295 | 0.58× | 6.363 | 7.95 | 5558.211 MiB/s | 2.182 B/row | 5.567% / 1.132% |  |

<details><summary>Workload sizes and host operations</summary>

Sizes are bytes. Output counts decoded content for gzip and member content for tar. Encoded sizes show UnixTools / Linux. The untimed host pass counts calls and bytes written to pipes.

| Job | Input | Expanded | Rows | Files | Members | Matches | Stdout | File changes | Encoded | Reads | Writes | Pipe bytes | Opens | Metadata | Listings |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| added | 53407584 | 53407584 | 5934176 | 2 | 0 | 0 | 1618416 | 0 | — | 868 | 25 | 0 | 2 | 2 | 0 |
| archive | 54301792 | 54301792 | 0 | 50000 | 0 | 0 | 0 | 54301792 | 92587008 / 92590080 | 50000 | 8417 | 0 | 50001 | 2 | 101 |
| context | 268441962 | 268441962 | 3057000 | 1 | 0 | 29680 | 13148430 | 0 | — | 4099 | 4099 | 0 | 1 | 1 | 0 |
| error-rows | 268441962 | 268441962 | 3057000 | 1 | 0 | 29680 | 2635657 | 0 | — | 4099 | 4099 | 0 | 1 | 1 | 0 |
| error-summary | 268441962 | 268441962 | 3057000 | 1 | 0 | 29680 | 150 | 0 | — | 8251 | 4146 | 3052287 | 1 | 1 | 0 |
| recent | 268441962 | 268441962 | 3057000 | 1 | 0 | 0 | 8780 | 0 | — | 1 | 1 | 0 | 1 | 1 | 0 |
| rewrite | 268441962 | 268441962 | 3057000 | 1 | 0 | 178078 | 268976196 | 0 | — | 8218 | 8218 | 0 | 1 | 1 | 0 |
| split | 268441962 | 268441962 | 3057000 | 1 | 0 | 0 | 0 | 268441962 | — | 4097 | 4402 | 0 | 307 | 307 | 0 |
| usage | 1900000 | 1900000 | 0 | 50001 | 0 | 0 | 1400013 | 0 | — | 20 | 50001 | 0 | 1 | 784 | 0 |

</details>

## dense

| Job | Input MiB | UnixTools ms | Linux ms | Extra ms | Ratio | Alloc MiB | Peak MiB | Rate | Alloc per unit | Spread | Notes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| error-rows | 16.03 | 9.908 | 9.002 | 0.906 | 1.101× | 13.043 | 12.99 | 1617.899 MiB/s | 71.604 B/row | 11.419% / 5.034% |  |
| error-summary | 16.03 | 9.051 | 16.504 | — | — | 1.619 | 10.176 | 1771.074 MiB/s | 8.886 B/row | 30.301% / 2.691% | inconclusive |

<details><summary>Workload sizes and host operations</summary>

Sizes are bytes. Output counts decoded content for gzip and member content for tar. Encoded sizes show UnixTools / Linux. The untimed host pass counts calls and bytes written to pipes.

| Job | Input | Expanded | Rows | Files | Members | Matches | Stdout | File changes | Encoded | Reads | Writes | Pipe bytes | Opens | Metadata | Listings |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| error-rows | 16808480 | 16808480 | 191000 | 1 | 0 | 38200 | 3392256 | 0 | — | 258 | 258 | 0 | 1 | 1 | 0 |
| error-summary | 16808480 | 16808480 | 191000 | 1 | 0 | 38200 | 150 | 0 | — | 572 | 307 | 3928166 | 1 | 1 | 0 |

</details>

## intermediate

| Job | Input MiB | UnixTools ms | Linux ms | Extra ms | Ratio | Alloc MiB | Peak MiB | Rate | Alloc per unit | Spread | Notes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| recent | 63.981 | 0.074 | 1.077 | -1.003 | 0.069× | 0.14 | 0.126 | 863727.54 MiB/s | 0.192 B/row | 11.93% / 4.531% |  |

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
