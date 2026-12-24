# UnixTools on .NET 11.0.0

Measured 2026-12-24 10:55 UTC at `a2a8dbc8f1fb9b9a7938ba62fa77f7ac63cd2829`.
NixOS 26.05 (Yarara), SDK 11.0.100, Intel(R) Core(TM) i7-14700KF, CPUs 20-27.
Release, warm registry and Lokad.Bash, PCRE.NET examples, 6 GiB admission, 768 MiB stdout, Linux CLI on tmpfs, LC_ALL=C, TZ=UTC.

Rows are ordered by extra milliseconds over Linux. The ratio divides managed time by Linux time. Spread shows the interquartile range divided by the median for UnixTools and Linux. An inconclusive row exceeded 15% spread on at least one side. Raw observations retain both attempts.

Allocation includes the host. Peak measures admitted memory. Rates use expanded input bytes, files or archive members. Each timed job has 15 alternating pairs. Native timings include process startup. Flags identify ratios over 3× and allocations over the expanded input size.

## medium

| Job | Input MiB | UnixTools ms | Linux ms | Extra ms | Ratio | Alloc MiB | Peak MiB | Rate | Alloc per unit | Spread | Notes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| archive | 5.135 | 45.6 | 26.835 | 18.766 | 1.699× | 61.057 | 4.178 | 109648.642 files/s | 12804.55 B/file | 9.99% / 3.007% | allocation |
| split | 15.995 | 26.691 | 10.204 | 16.488 | 2.616× | 16.22 | 1.58 | 599.265 MiB/s | 89.049 B/row | 11.387% / 6.784% | allocation |
| rewrite | 15.995 | 50.972 | 38.27 | 12.703 | 1.332× | 67.959 | 64.991 | 313.8 MiB/s | 373.091 B/row | 4.841% / 12.932% | allocation |
| added | 3.182 | 8.371 | 9.529 | -1.158 | 0.878× | 0.393 | 0.564 | 380.143 MiB/s | 1.111 B/row | 2.485% / 3.696% |  |
| transfer-count | 15.995 | 3.63 | 6.952 | -3.322 | 0.522× | 0.552 | 0.26 | 4405.974 MiB/s | 3.032 B/row | 5.295% / 4.365% |  |
| copy-tree | 5.135 | 18.964 | 49.53 | -30.566 | 0.383× | 17.523 | 5.813 | 263656.066 files/s | 3674.877 B/file | 10.504% / 2.836% | allocation |
| usage | 0.181 | 9.382 | 11.348 | — | — | 8.886 | 4.126 | 533024.951 files/s | 1863.091 B/file | 46.399% / 4.758% | inconclusive, allocation |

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
| split | 256.006 | 415.692 | 129.789 | 285.903 | 3.203× | 258.465 | 1.751 | 615.855 MiB/s | 88.656 B/row | 6.218% / 6.965% | slow, allocation |
| rewrite | 256.006 | 869.268 | 610.939 | 258.329 | 1.423× | 1086.217 | 1023.892 | 294.508 MiB/s | 372.581 B/row | 6.694% / 5.175% | allocation |
| archive | 51.786 | 444.044 | 255.05 | 188.993 | 1.741× | 530.979 | 27.572 | 112601.581 files/s | 11135.436 B/file | 5.361% / 2.577% | allocation |
| added | 50.933 | 138.184 | 131.774 | 6.41 | 1.049× | 4.245 | 4.314 | 368.592 MiB/s | 0.75 B/row | 0.883% / 1.466% |  |
| usage | 1.812 | 111.319 | 105.865 | 5.454 | 1.052× | 86.168 | 37.847 | 449169.816 files/s | 1807.032 B/file | 12.26% / 0.953% | allocation |
| recent | 256.006 | 0.071 | 1.022 | -0.951 | 0.07× | 0.14 | 0.126 | 3595592.761 MiB/s | 0.048 B/row | 10.279% / 8.953% |  |
| context | 256.006 | 72.887 | 85.525 | -12.638 | 0.852× | 33.494 | 26.418 | 3512.371 MiB/s | 11.489 B/row | 10.596% / 12.04% |  |
| error-rows | 256.006 | 49.498 | 71.192 | -21.695 | 0.695× | 6.02 | 5.606 | 5172.104 MiB/s | 2.065 B/row | 3.467% / 3.975% |  |
| error-summary | 256.006 | 48.727 | 80.672 | -31.946 | 0.604× | 6.334 | 7.95 | 5253.942 MiB/s | 2.173 B/row | 2.608% / 1.916% |  |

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
| error-rows | 16.03 | 9.041 | 9.617 | -0.576 | 0.94× | 13.044 | 12.99 | 1772.994 MiB/s | 71.608 B/row | 7.815% / 5.28% |  |
| error-summary | 16.03 | 8.285 | 15.909 | -7.623 | 0.521× | 1.613 | 10.226 | 1934.73 MiB/s | 8.854 B/row | 4.827% / 1.843% |  |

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
| recent | 63.981 | 0.066 | 1.037 | -0.971 | 0.064× | 0.14 | 0.126 | 971242.771 MiB/s | 0.192 B/row | 12.173% / 11.298% |  |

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
