# UnixTools on .NET 11.0.0

Measured 2026-12-24 09:34 UTC at `04931d92c733cb48bad606e0e759bf4789422823`.
NixOS 26.05 (Yarara), SDK 11.0.100, Intel(R) Core(TM) i7-14700KF, CPUs 20-27.
Release, warm registry and Lokad.Bash, PCRE.NET examples, 6 GiB admission, 768 MiB stdout, Linux CLI on tmpfs, LC_ALL=C, TZ=UTC.
Change compares managed elapsed time with `c4e82d5f01fbfd5479e33238482ff6ba11cd1474`. Positive values indicate more time.

Rows are ordered by extra milliseconds over Linux. The ratio divides managed time by Linux time. Spread shows the interquartile range divided by the median for UnixTools and Linux. An inconclusive row exceeded 15% spread on at least one side. Raw observations retain both attempts.

Allocation includes the host. Peak measures admitted memory. Rates use expanded input bytes, files or archive members. Each timed job has 15 alternating pairs. Native timings include process startup. Flags identify ratios over 3× and allocations over the expanded input size.

## intermediate

| Job | Input MiB | UnixTools ms | Linux ms | Extra ms | Ratio | Alloc MiB | Peak MiB | Rate | Alloc per unit | Spread | Notes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| numeric-sort | 63.981 | 269.86 | 239.002 | 30.859 | 1.129× | 386.106 | 413.702 | 237.088 MiB/s | 529.923 B/row | 8.468% / 6.549% | allocation, change -12.552% |
| recent | 63.981 | 0.088 | 2.146 | — | — | 0.14 | 0.126 | 723967.384 MiB/s | 0.192 B/row | 90.212% / 64.336% | inconclusive, change uncertain |

<details><summary>Workload sizes and host operations</summary>

Sizes are bytes. Output counts decoded content for gzip and member content for tar. Encoded sizes show UnixTools / Linux. The untimed host pass counts calls and bytes written to pipes.

| Job | Input | Expanded | Rows | Files | Members | Matches | Stdout | File changes | Encoded | Reads | Writes | Pipe bytes | Opens | Metadata | Listings |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| numeric-sort | 67088540 | 67088540 | 764000 | 1 | 0 | 0 | 67088540 | 0 | — | 1024 | 1025 | 0 | 1 | 1 | 0 |
| recent | 67088540 | 67088540 | 764000 | 1 | 0 | 0 | 8784 | 0 | — | 1 | 1 | 0 | 1 | 1 | 0 |

</details>

## medium

| Job | Input MiB | UnixTools ms | Linux ms | Extra ms | Ratio | Alloc MiB | Peak MiB | Rate | Alloc per unit | Spread | Notes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| archive | 5.135 | 46.306 | 27.438 | 18.868 | 1.688× | 61.057 | 4.178 | 107976.902 files/s | 12804.565 B/file | 12.425% / 2.041% | allocation, change -11.34% |
| split | 15.995 | 29.277 | 11.061 | 18.216 | 2.647× | 32.216 | 1.58 | 546.337 MiB/s | 176.865 B/row | 8.793% / 2.651% | allocation, change -26.751% |
| rewrite | 15.995 | 49.839 | 37.998 | 11.841 | 1.312× | 67.959 | 64.991 | 320.938 MiB/s | 373.091 B/row | 9.963% / 12.18% | allocation, change -7.054% |
| join | 3.826 | 40.857 | 34.856 | 6.002 | 1.172× | 25.795 | 16.563 | 93.636 MiB/s | 141.587 B/row | 2.441% / 5.968% | allocation, change -23.014% |
| added | 3.182 | 11.115 | 9.091 | 2.024 | 1.223× | 0.393 | 0.564 | 286.311 MiB/s | 1.111 B/row | 3.085% / 3.496% | change -27.828% |
| context | 15.995 | 3.954 | 5.221 | -1.267 | 0.757× | 2.171 | 1.772 | 4045.48 MiB/s | 11.918 B/row | 11.848% / 4.436% | change -49.46% |
| copy-tree | 5.135 | 18.124 | 49.809 | -31.685 | 0.364× | 17.529 | 5.813 | 275880.334 files/s | 3676.17 B/file | 13.632% / 0.666% | allocation, change -13.263% |
| rg-count | 15.995 | 1.282 | 3.295 | — | — | 0.075 | 0.067 | 12481.222 MiB/s | 0.412 B/row | 53.107% / 9.639% | inconclusive, change uncertain |
| regexp | 15.995 | 2.563 | 4.618 | — | — | 0.142 | 1.129 | 6239.759 MiB/s | 0.778 B/row | 16.37% / 20.701% | inconclusive, change uncertain |
| transfer-count | 15.995 | 3.037 | 5.169 | — | — | 0.705 | 0.385 | 5265.952 MiB/s | 3.868 B/row | 16.761% / 9.048% | inconclusive, change uncertain |

<details><summary>Workload sizes and host operations</summary>

Sizes are bytes. Output counts decoded content for gzip and member content for tar. Encoded sizes show UnixTools / Linux. The untimed host pass counts calls and bytes written to pipes.

| Job | Input | Expanded | Rows | Files | Members | Matches | Stdout | File changes | Encoded | Reads | Writes | Pipe bytes | Opens | Metadata | Listings |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| added | 3336876 | 3336876 | 370764 | 2 | 0 | 0 | 101124 | 0 | — | 52 | 2 | 0 | 2 | 2 | 0 |
| archive | 5384664 | 5384664 | 0 | 5000 | 0 | 0 | 0 | 5384664 | 9254912 / 9256960 | 5000 | 842 | 0 | 5001 | 2 | 101 |
| context | 16772135 | 16772135 | 191000 | 1 | 0 | 1855 | 821602 | 0 | — | 258 | 257 | 0 | 1 | 1 | 0 |
| copy-tree | 5384664 | 5384664 | 0 | 5000 | 0 | 0 | 0 | 5384664 | — | 0 | 0 | 0 | 0 | 2 | 101 |
| join | 4011518 | 4011518 | 191037 | 2 | 0 | 191000 | 5348000 | 0 | — | 63 | 82 | 0 | 2 | 2 | 0 |
| regexp | 16772135 | 16772135 | 191000 | 1 | 0 | 12981 | 6 | 0 | — | 256 | 1 | 0 | 1 | 1 | 0 |
| rewrite | 16772135 | 16772135 | 191000 | 1 | 0 | 11126 | 16805513 | 0 | — | 514 | 514 | 0 | 1 | 1 | 0 |
| rg-count | 16772135 | 16772135 | 191000 | 1 | 0 | 1855 | 5 | 0 | — | 258 | 1 | 0 | 1 | 1 | 0 |
| split | 16772135 | 16772135 | 191000 | 1 | 0 | 0 | 0 | 16772135 | — | 256 | 275 | 0 | 21 | 21 | 0 |
| transfer-count | 16772135 | 16772135 | 191000 | 1 | 0 | 0 | 7 | 0 | — | 513 | 257 | 16772135 | 1 | 1 | 0 |

</details>

## large

| Job | Input MiB | UnixTools ms | Linux ms | Extra ms | Ratio | Alloc MiB | Peak MiB | Rate | Alloc per unit | Spread | Notes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| split | 256.006 | 443.588 | 146.766 | 296.822 | 3.022× | 514.488 | 1.751 | 577.126 MiB/s | 176.473 B/row | 6.626% / 5.518% | slow, allocation, change -16.661% |
| rewrite | 256.006 | 881.538 | 616.311 | 265.227 | 1.43× | 1086.221 | 1023.892 | 290.409 MiB/s | 372.583 B/row | 11.638% / 11.101% | allocation, change -7.259% |
| archive | 51.786 | 437.368 | 250.292 | 187.075 | 1.747× | 530.978 | 27.572 | 114320.259 files/s | 11135.425 B/file | 10.534% / 1.354% | allocation, change -15.797% |
| numeric-sort | 256.006 | 1248.75 | 1111.169 | 137.582 | 1.124× | 1543.465 | 1654.759 | 205.01 MiB/s | 529.421 B/row | 10.226% / 3.802% | allocation, change -7.274% |
| added | 50.933 | 191.205 | 133.192 | 58.013 | 1.436× | 4.245 | 4.314 | 266.382 MiB/s | 0.75 B/row | 0.428% / 0.237% | change -22.09% |
| usage | 1.812 | 138.876 | 105.551 | 33.325 | 1.316× | 117.409 | 37.816 | 360041.13 files/s | 2462.195 B/file | 9.821% / 2.31% | allocation, change -5.99% |
| context | 256.006 | 70.315 | 77.818 | -7.503 | 0.904× | 33.494 | 26.418 | 3640.863 MiB/s | 11.489 B/row | 5.383% / 1.313% | change -44.378% |
| error-sed | 256.006 | 263.078 | 276.03 | -12.952 | 0.953× | 9.145 | 9.126 | 973.119 MiB/s | 3.137 B/row | 0.601% / 0.434% | change -4.59% |
| rg-count | 256.006 | 37.587 | 53.726 | -16.139 | 0.7× | 0.075 | 0.067 | 6810.976 MiB/s | 0.026 B/row | 1.367% / 1.286% | change -56.568% |
| regexp | 256.006 | 52.597 | 73.033 | -20.436 | 0.72× | 1.16 | 1.129 | 4867.297 MiB/s | 0.398 B/row | 2.213% / 2.147% | change -56.235% |
| error-rows | 256.006 | 49.532 | 72.658 | -23.126 | 0.682× | 6.02 | 5.606 | 5168.522 MiB/s | 2.065 B/row | 2.176% / 5.146% | change -21.6% |
| error-summary | 256.006 | 49.648 | 74.659 | -25.011 | 0.665× | 6.395 | 8.012 | 5156.384 MiB/s | 2.194 B/row | 4.745% / 0.887% | change -33.681% |
| service-counts | 20.408 | 5.972 | 53.135 | -47.164 | 0.112× | 0.106 | 0.128 | 3417.513 MiB/s | 0.036 B/row | 0.752% / 0.861% | change -91.774% |
| join | 61.224 | 684.734 | 819.067 | -134.333 | 0.836× | 410.877 | 256.541 | 89.412 MiB/s | 140.933 B/row | 3.035% / 3.327% | allocation, change -18.33% |
| list-tree | 1.946 | 57.176 | 20.644 | — | — | 36.884 | 43.294 | 874516.402 files/s | 773.488 B/file | 24.02% / 7.665% | inconclusive, allocation, change uncertain |
| discover | 1.946 | 60.667 | 30.032 | — | — | 47.059 | 41.247 | 824190.496 files/s | 986.882 B/file | 21.256% / 2.435% | inconclusive, allocation, change uncertain |
| recent | 256.006 | 0.075 | 1.113 | — | — | 0.14 | 0.126 | 3419114.586 MiB/s | 0.048 B/row | 15.81% / 28.927% | inconclusive, change uncertain |
| list-wide | 0.62 | 23.208 | 26.838 | — | — | 15.945 | 28.704 | 2154392.375 files/s | 334.382 B/file | 36.728% / 3.079% | inconclusive, allocation, change uncertain |

<details><summary>Workload sizes and host operations</summary>

Sizes are bytes. Output counts decoded content for gzip and member content for tar. Encoded sizes show UnixTools / Linux. The untimed host pass counts calls and bytes written to pipes.

| Job | Input | Expanded | Rows | Files | Members | Matches | Stdout | File changes | Encoded | Reads | Writes | Pipe bytes | Opens | Metadata | Listings |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| added | 53407584 | 53407584 | 5934176 | 2 | 0 | 0 | 1618416 | 0 | — | 868 | 25 | 0 | 2 | 2 | 0 |
| archive | 54301792 | 54301792 | 0 | 50000 | 0 | 0 | 0 | 54301792 | 92587008 / 92590080 | 50000 | 8417 | 0 | 50001 | 2 | 101 |
| context | 268441962 | 268441962 | 3057000 | 1 | 0 | 29680 | 13148430 | 0 | — | 4099 | 4099 | 0 | 1 | 1 | 0 |
| discover | 2040389 | 2040389 | 0 | 50001 | 0 | 40000 | 1305000 | 0 | — | 397 | 397 | 1305000 | 0 | 1 | 487 |
| error-rows | 268441962 | 268441962 | 3057000 | 1 | 0 | 29680 | 2635657 | 0 | — | 4099 | 4099 | 0 | 1 | 1 | 0 |
| error-sed | 268441962 | 268441962 | 3057000 | 1 | 0 | 29680 | 2635657 | 0 | — | 4112 | 81 | 0 | 1 | 1 | 0 |
| error-summary | 268441962 | 268441962 | 3057000 | 1 | 0 | 29680 | 150 | 0 | — | 8250 | 4146 | 3052287 | 1 | 1 | 0 |
| join | 64197518 | 64197518 | 3057037 | 2 | 0 | 3057000 | 85596000 | 0 | — | 981 | 1307 | 0 | 2 | 2 | 0 |
| list-tree | 2040389 | 2040389 | 0 | 50001 | 0 | 0 | 1568000 | 0 | — | 224 | 223 | 1568000 | 1 | 2 | 21 |
| list-wide | 650000 | 650000 | 0 | 50000 | 0 | 0 | 850000 | 0 | — | 0 | 13 | 0 | 0 | 1 | 1 |
| numeric-sort | 268441962 | 268441962 | 3057000 | 1 | 0 | 0 | 268441962 | 0 | — | 4097 | 4098 | 0 | 1 | 1 | 0 |
| recent | 268441962 | 268441962 | 3057000 | 1 | 0 | 0 | 8780 | 0 | — | 1 | 1 | 0 | 1 | 1 | 0 |
| regexp | 268441962 | 268441962 | 3057000 | 1 | 0 | 207758 | 7 | 0 | — | 4097 | 1 | 0 | 1 | 1 | 0 |
| rewrite | 268441962 | 268441962 | 3057000 | 1 | 0 | 178078 | 268976196 | 0 | — | 8218 | 8218 | 0 | 1 | 1 | 0 |
| rg-count | 268441962 | 268441962 | 3057000 | 1 | 0 | 29680 | 6 | 0 | — | 4099 | 1 | 0 | 1 | 1 | 0 |
| service-counts | 21399000 | 21399000 | 3057000 | 1 | 0 | 0 | 555 | 0 | — | 327 | 37 | 0 | 1 | 1 | 0 |
| split | 268441962 | 268441962 | 3057000 | 1 | 0 | 0 | 0 | 268441962 | — | 4097 | 4402 | 0 | 307 | 307 | 0 |
| usage | 1900000 | 1900000 | 0 | 50001 | 0 | 0 | 1400013 | 0 | — | 20 | 50001 | 0 | 1 | 50001 | 0 |

</details>

## dense

| Job | Input MiB | UnixTools ms | Linux ms | Extra ms | Ratio | Alloc MiB | Peak MiB | Rate | Alloc per unit | Spread | Notes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| error-rows | 16.03 | 9.314 | 9.206 | 0.108 | 1.012× | 13.041 | 12.99 | 1720.99 MiB/s | 71.597 B/row | 13.089% / 4.496% | change -66.637% |
| error-sed | 16.03 | 21.911 | 23.516 | -1.605 | 0.932× | 8.134 | 9.115 | 731.588 MiB/s | 44.654 B/row | 4.956% / 2.269% | change 1.238% |
| error-summary | 16.03 | 8.39 | 15.144 | -6.754 | 0.554× | 1.84 | 10.205 | 1910.631 MiB/s | 10.101 B/row | 1.224% / 1.926% | change -83.05% |

<details><summary>Workload sizes and host operations</summary>

Sizes are bytes. Output counts decoded content for gzip and member content for tar. Encoded sizes show UnixTools / Linux. The untimed host pass counts calls and bytes written to pipes.

| Job | Input | Expanded | Rows | Files | Members | Matches | Stdout | File changes | Encoded | Reads | Writes | Pipe bytes | Opens | Metadata | Listings |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| error-rows | 16808480 | 16808480 | 191000 | 1 | 0 | 38200 | 3392256 | 0 | — | 258 | 258 | 0 | 1 | 1 | 0 |
| error-sed | 16808480 | 16808480 | 191000 | 1 | 0 | 38200 | 3392256 | 0 | — | 311 | 104 | 0 | 1 | 1 | 0 |
| error-summary | 16808480 | 16808480 | 191000 | 1 | 0 | 38200 | 150 | 0 | — | 570 | 307 | 3928166 | 1 | 1 | 0 |

</details>

## Commands

| Job | Invocation |
| --- | --- |
| added | `comm -13 old.keys new.keys` |
| archive | `tar --sort=name -cf bundle.tar reports` |
| context | `grep -F -C2 ERROR events.tsv` |
| copy-tree | `cp -R reports snapshot` |
| discover | `find src -type f -name '*.cs' -print0 \| sort -z` |
| error-rows | `grep -F ERROR events.tsv` |
| error-sed | `sed -n /ERROR/p events.tsv` |
| error-summary | `grep -F ERROR events.tsv \| cut -f3 \| sort \| uniq -c \| sort -nr \| head -10` |
| join | `join by-service.txt owners.txt` |
| list-tree | `rg --files src \| sort` |
| list-wide | `ls -1 exports` |
| numeric-sort | `sort -k5,5n events.tsv` |
| recent | `tail -n 100 events.tsv` |
| regexp | `grep -Ec 'ERROR\|WARN' events.tsv` |
| rewrite | `sed s/WARN/WARNING/g events.tsv` |
| rg-count | `rg -Fc ERROR events.tsv` |
| service-counts | `uniq -c services.sorted` |
| split | `split -l 10000 events.tsv batch-` |
| transfer-count | `cat events.tsv \| wc -l` |
| usage | `du -bc --files0-from=paths.nul` |
