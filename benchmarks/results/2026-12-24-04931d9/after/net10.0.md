# UnixTools on .NET 10.0.15

Measured 2026-12-24 09:35 UTC at `04931d92c733cb48bad606e0e759bf4789422823`.
NixOS 26.05 (Yarara), SDK 11.0.100, Intel(R) Core(TM) i7-14700KF, CPUs 20-27.
Release, warm registry and Lokad.Bash, PCRE.NET examples, 6 GiB admission, 768 MiB stdout, Linux CLI on tmpfs, LC_ALL=C, TZ=UTC.
Change compares managed elapsed time with `c4e82d5f01fbfd5479e33238482ff6ba11cd1474`. Positive values indicate more time.

Rows are ordered by extra milliseconds over Linux. The ratio divides managed time by Linux time. Spread shows the interquartile range divided by the median for UnixTools and Linux. An inconclusive row exceeded 15% spread on at least one side. Raw observations retain both attempts.

Allocation includes the host. Peak measures admitted memory. Rates use expanded input bytes, files or archive members. Each timed job has 15 alternating pairs. Native timings include process startup. Flags identify ratios over 3× and allocations over the expanded input size.

## intermediate

| Job | Input MiB | UnixTools ms | Linux ms | Extra ms | Ratio | Alloc MiB | Peak MiB | Rate | Alloc per unit | Spread | Notes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| numeric-sort | 63.981 | 295.013 | 236.792 | 58.221 | 1.246× | 386.108 | 413.702 | 216.874 MiB/s | 529.926 B/row | 13.039% / 4.798% | allocation, change -8.439% |
| recent | 63.981 | 0.071 | 1.043 | — | — | 0.14 | 0.126 | 900818.269 MiB/s | 0.192 B/row | 17.511% / 12.959% | inconclusive, change uncertain |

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
| archive | 5.135 | 46.574 | 27.215 | 19.359 | 1.711× | 61.355 | 4.178 | 107356.266 files/s | 12867.094 B/file | 12.725% / 5.379% | allocation, change -17.14% |
| split | 15.995 | 28.162 | 10.971 | 17.191 | 2.567× | 32.22 | 1.58 | 567.967 MiB/s | 176.884 B/row | 12.806% / 2.125% | allocation, change -24.425% |
| rewrite | 15.995 | 53.145 | 38.744 | 14.402 | 1.372× | 67.963 | 64.991 | 300.97 MiB/s | 373.113 B/row | 4.071% / 12.238% | allocation, change -3.492% |
| join | 3.826 | 43.006 | 34.312 | 8.694 | 1.253× | 25.796 | 16.563 | 88.957 MiB/s | 141.591 B/row | 4.8% / 4.457% | allocation, change -20.2% |
| added | 3.182 | 11.487 | 9.138 | 2.348 | 1.257× | 0.393 | 0.564 | 277.044 MiB/s | 1.111 B/row | 2.568% / 3.849% | change -26.023% |
| context | 15.995 | 3.734 | 4.965 | -1.232 | 0.752× | 2.173 | 1.772 | 4284.225 MiB/s | 11.929 B/row | 11.8% / 11.367% | change -55.815% |
| regexp | 15.995 | 2.634 | 4.724 | -2.089 | 0.558× | 0.142 | 1.129 | 6071.477 MiB/s | 0.779 B/row | 14.934% / 11.074% | change uncertain |
| rg-count | 15.995 | 1.268 | 2.914 | — | — | 0.075 | 0.067 | 12618.705 MiB/s | 0.413 B/row | 20.502% / 11.955% | inconclusive, change uncertain |
| transfer-count | 15.995 | 3.313 | 5.528 | — | — | 0.654 | 0.447 | 4827.851 MiB/s | 3.591 B/row | 21.349% / 6.023% | inconclusive, change uncertain |
| copy-tree | 5.135 | 18.767 | 49.434 | — | — | 17.761 | 5.813 | 266425.108 files/s | 3724.832 B/file | 16.287% / 1.503% | inconclusive, allocation, change uncertain |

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
| split | 256.006 | 437.841 | 141.464 | 296.377 | 3.095× | 514.54 | 1.751 | 584.702 MiB/s | 176.491 B/row | 5.658% / 4.61% | slow, allocation, change -19.242% |
| rewrite | 256.006 | 908.682 | 620.166 | 288.516 | 1.465× | 1086.281 | 1023.892 | 281.734 MiB/s | 372.603 B/row | 10.672% / 11.44% | allocation, change 0.186% |
| archive | 51.786 | 444.304 | 252.229 | 192.076 | 1.762× | 534.081 | 27.572 | 112535.511 files/s | 11200.493 B/file | 8.079% / 2.161% | allocation, change -12.678% |
| added | 50.933 | 197.009 | 133.305 | 63.704 | 1.478× | 4.245 | 4.314 | 258.534 MiB/s | 0.75 B/row | 0.384% / 0.259% | change -22.328% |
| numeric-sort | 256.006 | 1151.195 | 1107.906 | 43.289 | 1.039× | 1543.495 | 1654.759 | 222.383 MiB/s | 529.431 B/row | 4.862% / 2.68% | allocation, change -8.6% |
| usage | 1.812 | 143.884 | 103.092 | 40.792 | 1.396× | 119.316 | 37.816 | 347508.138 files/s | 2502.196 B/file | 8.929% / 1.089% | allocation, change -4.066% |
| join | 61.224 | 689.965 | 688.238 | 1.727 | 1.003× | 410.887 | 256.541 | 88.734 MiB/s | 140.936 B/row | 4.934% / 4.175% | allocation, change -20.493% |
| recent | 256.006 | 0.072 | 1.007 | -0.934 | 0.072× | 0.14 | 0.126 | 3534776.729 MiB/s | 0.048 B/row | 10.476% / 13.401% | change uncertain |
| context | 256.006 | 71.782 | 74.071 | -2.289 | 0.969× | 33.526 | 26.418 | 3566.435 MiB/s | 11.5 B/row | 6.749% / 2.673% | change -47.154% |
| error-sed | 256.006 | 274.263 | 281.508 | -7.245 | 0.974× | 9.146 | 9.126 | 933.433 MiB/s | 3.137 B/row | 0.977% / 0.748% | change -3.764% |
| error-rows | 256.006 | 49.097 | 61.704 | -12.607 | 0.796× | 6.052 | 5.606 | 5214.284 MiB/s | 2.076 B/row | 2.513% / 8.36% | change -23.305% |
| rg-count | 256.006 | 37.566 | 53.456 | -15.889 | 0.703× | 0.075 | 0.067 | 6814.765 MiB/s | 0.026 B/row | 1.238% / 2.563% | change -57.755% |
| regexp | 256.006 | 52.676 | 74.201 | -21.525 | 0.71× | 1.16 | 1.129 | 4859.988 MiB/s | 0.398 B/row | 0.71% / 2.469% | change -56.132% |
| error-summary | 256.006 | 48.969 | 71.614 | -22.645 | 0.684× | 6.432 | 8.023 | 5227.903 MiB/s | 2.206 B/row | 11.375% / 1.439% | change -37.505% |
| service-counts | 20.408 | 8.228 | 53.201 | -44.973 | 0.155× | 0.107 | 0.128 | 2480.242 MiB/s | 0.037 B/row | 1.714% / 0.774% | change -88.633% |
| list-tree | 1.946 | 53.228 | 21.173 | — | — | 36.871 | 43.279 | 939372.249 files/s | 773.227 B/file | 22.093% / 19.414% | inconclusive, allocation, change uncertain |
| discover | 1.946 | 53.624 | 29.949 | — | — | 47.041 | 41.247 | 932436.969 files/s | 986.505 B/file | 18.089% / 1.869% | inconclusive, allocation, change uncertain |
| list-wide | 0.62 | 23.91 | 26.506 | — | — | 15.945 | 28.704 | 2091201.479 files/s | 334.386 B/file | 40.155% / 2.081% | inconclusive, allocation, change uncertain |

<details><summary>Workload sizes and host operations</summary>

Sizes are bytes. Output counts decoded content for gzip and member content for tar. Encoded sizes show UnixTools / Linux. The untimed host pass counts calls and bytes written to pipes.

| Job | Input | Expanded | Rows | Files | Members | Matches | Stdout | File changes | Encoded | Reads | Writes | Pipe bytes | Opens | Metadata | Listings |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| added | 53407584 | 53407584 | 5934176 | 2 | 0 | 0 | 1618416 | 0 | — | 868 | 25 | 0 | 2 | 2 | 0 |
| archive | 54301792 | 54301792 | 0 | 50000 | 0 | 0 | 0 | 54301792 | 92587008 / 92590080 | 50000 | 8417 | 0 | 50001 | 2 | 101 |
| context | 268441962 | 268441962 | 3057000 | 1 | 0 | 29680 | 13148430 | 0 | — | 4099 | 4099 | 0 | 1 | 1 | 0 |
| discover | 2040389 | 2040389 | 0 | 50001 | 0 | 40000 | 1305000 | 0 | — | 396 | 397 | 1305000 | 0 | 1 | 487 |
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
| error-rows | 16.03 | 10.015 | 9.229 | 0.786 | 1.085× | 13.041 | 12.99 | 1600.549 MiB/s | 71.592 B/row | 8.531% / 4.293% | change -64.814% |
| error-sed | 16.03 | 21.9 | 23.677 | -1.777 | 0.925× | 8.135 | 9.115 | 731.955 MiB/s | 44.659 B/row | 3.614% / 2.06% | change 1.776% |
| error-summary | 16.03 | 10.026 | 15.208 | -5.182 | 0.659× | 1.836 | 10.205 | 1598.857 MiB/s | 10.082 B/row | 3.233% / 1.694% | change -79.39% |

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
