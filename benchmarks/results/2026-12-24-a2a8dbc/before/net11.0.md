# UnixTools on .NET 11.0.0

Measured 2026-12-24 10:37 UTC at `e32a90c467710cd7e7bc3f43598f41b6bc69f1a5`.
NixOS 26.05 (Yarara), SDK 11.0.100, Intel(R) Core(TM) i7-14700KF, CPUs 20-27.
Release, warm registry and Lokad.Bash, PCRE.NET examples, 6 GiB admission, 768 MiB stdout, Linux CLI on tmpfs, LC_ALL=C, TZ=UTC.

Rows are ordered by extra milliseconds over Linux. The ratio divides managed time by Linux time. Spread shows the interquartile range divided by the median for UnixTools and Linux. An inconclusive row exceeded 15% spread on at least one side. Raw observations retain both attempts.

Allocation includes the host. Peak measures admitted memory. Rates use expanded input bytes, files or archive members. Each timed job has 15 alternating pairs. Native timings include process startup. Flags identify ratios over 3× and allocations over the expanded input size.

## medium

| Job | Input MiB | UnixTools ms | Linux ms | Extra ms | Ratio | Alloc MiB | Peak MiB | Rate | Alloc per unit | Spread | Notes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| split | 15.995 | 28.481 | 10.438 | 18.042 | 2.728× | 32.216 | 1.58 | 561.618 MiB/s | 176.865 B/row | 11.431% / 4.142% | allocation |
| archive | 5.135 | 43.059 | 26.698 | 16.361 | 1.613× | 61.057 | 4.178 | 116120.012 files/s | 12804.605 B/file | 12.528% / 1.938% | allocation |
| rewrite | 15.995 | 50.626 | 38.079 | 12.547 | 1.329× | 67.959 | 64.991 | 315.948 MiB/s | 373.091 B/row | 7.25% / 8.029% | allocation |
| added | 3.182 | 10.934 | 9.238 | 1.696 | 1.184× | 0.393 | 0.564 | 291.043 MiB/s | 1.111 B/row | 1.344% / 4.89% |  |
| transfer-count | 15.995 | 3.063 | 5.763 | -2.7 | 0.532× | 0.758 | 0.385 | 5221.43 MiB/s | 4.162 B/row | 11.231% / 4.855% |  |
| copy-tree | 5.135 | 18.202 | 49.885 | -31.683 | 0.365× | 17.529 | 5.813 | 274692.07 files/s | 3676.17 B/file | 9.926% / 1.818% | allocation |
| usage | 0.181 | 10.763 | 10.825 | — | — | 12.007 | 4.095 | 464630.135 files/s | 2517.576 B/file | 18.237% / 10.466% | inconclusive, allocation |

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
| split | 256.006 | 431.321 | 127.733 | 303.588 | 3.377× | 514.483 | 1.751 | 593.541 MiB/s | 176.472 B/row | 2.93% / 5.908% | slow, allocation |
| rewrite | 256.006 | 855.231 | 610.678 | 244.553 | 1.4× | 1086.221 | 1023.892 | 299.342 MiB/s | 372.583 B/row | 6.099% / 7.171% | allocation |
| archive | 51.786 | 426.833 | 249.058 | 177.775 | 1.714× | 530.978 | 27.572 | 117141.86 files/s | 11135.425 B/file | 9.158% / 2.283% | allocation |
| added | 50.933 | 191.88 | 132.834 | 59.047 | 1.445× | 4.245 | 4.314 | 265.444 MiB/s | 0.75 B/row | 0.915% / 6.534% |  |
| usage | 1.812 | 143.246 | 105.096 | 38.15 | 1.363× | 117.411 | 37.816 | 349057.111 files/s | 2462.233 B/file | 10.275% / 2.607% | allocation |
| context | 256.006 | 77.075 | 73.209 | 3.866 | 1.053× | 33.494 | 26.418 | 3321.534 MiB/s | 11.489 B/row | 3.718% / 4.203% |  |
| recent | 256.006 | 0.069 | 1.013 | -0.944 | 0.068× | 0.14 | 0.126 | 3708891.048 MiB/s | 0.048 B/row | 6.764% / 7.589% |  |
| error-rows | 256.006 | 49.893 | 61.906 | -12.014 | 0.806× | 6.02 | 5.606 | 5131.125 MiB/s | 2.065 B/row | 12.352% / 12.509% |  |
| error-summary | 256.006 | 48.589 | 66.852 | -18.263 | 0.727× | 6.395 | 8.012 | 5268.81 MiB/s | 2.194 B/row | 2.311% / 1.589% |  |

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
| usage | 1900000 | 1900000 | 0 | 50001 | 0 | 0 | 1400013 | 0 | — | 20 | 50001 | 0 | 1 | 50001 | 0 |

</details>

## dense

| Job | Input MiB | UnixTools ms | Linux ms | Extra ms | Ratio | Alloc MiB | Peak MiB | Rate | Alloc per unit | Spread | Notes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| error-rows | 16.03 | 9.196 | 9.27 | -0.074 | 0.992× | 13.041 | 12.99 | 1743.167 MiB/s | 71.594 B/row | 11.544% / 4.437% |  |
| error-summary | 16.03 | 8.558 | 14.794 | -6.236 | 0.578× | 1.84 | 10.205 | 1873.058 MiB/s | 10.101 B/row | 14.086% / 3.132% |  |

<details><summary>Workload sizes and host operations</summary>

Sizes are bytes. Output counts decoded content for gzip and member content for tar. Encoded sizes show UnixTools / Linux. The untimed host pass counts calls and bytes written to pipes.

| Job | Input | Expanded | Rows | Files | Members | Matches | Stdout | File changes | Encoded | Reads | Writes | Pipe bytes | Opens | Metadata | Listings |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| error-rows | 16808480 | 16808480 | 191000 | 1 | 0 | 38200 | 3392256 | 0 | — | 258 | 258 | 0 | 1 | 1 | 0 |
| error-summary | 16808480 | 16808480 | 191000 | 1 | 0 | 38200 | 150 | 0 | — | 570 | 307 | 3928166 | 1 | 1 | 0 |

</details>

## intermediate

| Job | Input MiB | UnixTools ms | Linux ms | Extra ms | Ratio | Alloc MiB | Peak MiB | Rate | Alloc per unit | Spread | Notes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| recent | 63.981 | 0.063 | 0.982 | -0.919 | 0.064× | 0.14 | 0.126 | 1020221.129 MiB/s | 0.192 B/row | 10.325% / 5.453% |  |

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
