# UnixTools on .NET 10.0.15

Measured 2026-12-23 14:27 UTC at `2478eaaab5a79eae34ba7262f8c2d99983322df5`.
NixOS 26.05 (Yarara), SDK 11.0.100, Intel(R) Core(TM) i7-14700KF, CPUs 20-27.
Release, warm registry and Lokad.Bash, PCRE.NET examples, 6 GiB admission, 768 MiB stdout, Linux CLI on tmpfs, LC_ALL=C, TZ=UTC.
Change compares managed elapsed time with `f39ee222ed999d3d271ec5a9e069fe3bde1d91e5`. Positive values indicate more time.

Rows are ordered by extra milliseconds over Linux. The ratio divides managed time by Linux time. Spread shows the interquartile range divided by the median for UnixTools and Linux. An inconclusive row exceeded 15% spread on at least one side. Raw observations retain both attempts.

Allocation includes the host. Peak measures admitted memory. Rates use expanded input bytes, files or archive members. Each timed job has 15 alternating pairs. Native timings include process startup. Flags identify ratios over 3× and allocations over the expanded input size.

## small

| Job | Input MiB | UnixTools ms | Linux ms | Extra ms | Ratio | Alloc MiB | Peak MiB | Rate | Alloc per unit | Spread | Notes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| late-change | 0.125 | 0.272 | 0.427 | -0.155 | 0.637× | 0.136 | 0.127 | 458.604 MiB/s | 95.383 B/row | 2.523% / 11.699% | allocation, change -2.133% |
| patch | 0.125 | 0.284 | 0.509 | -0.226 | 0.557× | 0.306 | 2.877 | 440.69 MiB/s | 214.976 B/row | 3.697% / 11.098% | allocation, change -1.323% |
| extract-selected | 0.13 | 0.343 | 0.652 | -0.308 | 0.527× | 0.317 | 0.262 | 291279.811 members/s | 3327.6 B/member | 12.871% / 7.839% | allocation, change 5.017% |
| equal | 0.125 | 0.098 | 0.419 | -0.321 | 0.233× | 0.136 | 0.126 | 1278.717 MiB/s | 95.287 B/row | 6.019% / 10.78% | allocation, change -2.628% |
| error-count | 0.062 | 0.109 | 0.556 | -0.447 | 0.196× | 0.073 | 0.066 | 572.034 MiB/s | 102.831 B/row | 3.565% / 5.197% | allocation, change -70.397% |
| members | 0.129 | 0.149 | 0.656 | -0.507 | 0.227× | 0.142 | 0.134 | 671028.351 members/s | 1492.08 B/member | 5.381% / 4.838% | allocation, change -3.105% |
| archive | 0.06 | 1.377 | 2.077 | -0.7 | 0.663× | 1.325 | 0.486 | 72624.655 files/s | 13895.53 B/file | 13.518% / 5.858% | allocation, change uncertain |
| rg-count | 0.062 | 0.14 | 0.877 | -0.736 | 0.16× | 0.141 | 0.087 | 445.046 MiB/s | 198.649 B/row | 11.028% / 9.145% | allocation, change -58.231% |
| service-counts | 0.005 | 0.178 | 1.013 | -0.834 | 0.176× | 0.076 | 0.065 | 27.904 MiB/s | 106.756 B/row | 4.983% / 7.479% | allocation, change -10.952% |
| added | 0.012 | 0.222 | 1.073 | -0.851 | 0.207× | 0.2 | 0.377 | 56.053 MiB/s | 144.751 B/row | 4.865% / 6.992% | allocation, change -9.923% |
| list-wide | 0.001 | 0.181 | 1.065 | -0.883 | 0.17× | 0.151 | 0.117 | 551343.901 files/s | 1584.4 B/file | 5.217% / 5.452% | allocation, change -25.685% |
| services | 0.062 | 0.175 | 1.07 | -0.894 | 0.164× | 0.138 | 0.443 | 356.481 MiB/s | 193.544 B/row | 3.203% / 5.947% | allocation, change -23.413% |
| paste | 0.018 | 0.224 | 1.141 | -0.917 | 0.196× | 0.218 | 0.52 | 82.021 MiB/s | 152.912 B/row | 13.57% / 5.987% | allocation, change -1.431% |
| split | 0.062 | 0.227 | 1.184 | -0.956 | 0.192× | 0.264 | 0.127 | 274.91 MiB/s | 371.217 B/row | 7.874% / 8.419% | allocation, change 9.196% |
| usage | 0.004 | 0.258 | 1.233 | -0.975 | 0.209× | 0.38 | 0.268 | 392004.657 files/s | 3942.02 B/file | 4.393% / 7.268% | allocation, change -0.689% |
| distinct | 0.01 | 0.263 | 1.243 | -0.979 | 0.212× | 0.218 | 0.323 | 37.814 MiB/s | 306.584 B/row | 5.977% / 7.969% | allocation, change -30.116% |
| move | 0.062 | 0.073 | 1.072 | -0.999 | 0.069× | 0.01 | 0.003 | 850.121 MiB/s | 13.791 B/row | 12.196% / 5.848% | change 27.196% |
| copy | 0.062 | 0.08 | 1.112 | -1.032 | 0.072× | 0.009 | 0.002 | 777.636 MiB/s | 12.697 B/row | 9.32% / 5.518% | change 5.62% |
| concatenate | 0.062 | 0.138 | 1.225 | -1.087 | 0.113× | 0.224 | 0.21 | 451.274 MiB/s | 314.359 B/row | 9.774% / 3.535% | allocation, change uncertain |
| service-sort | 0.005 | 0.145 | 1.26 | -1.115 | 0.115× | 0.14 | 0.318 | 34.351 MiB/s | 197.33 B/row | 7.001% / 6.632% | allocation, change -62.605% |
| numeric-sort | 0.062 | 0.284 | 1.574 | -1.291 | 0.18× | 0.242 | 0.313 | 220.316 MiB/s | 339.979 B/row | 3.192% / 8.907% | allocation, change -39.89% |
| compress | 0.062 | 0.9 | 2.278 | -1.378 | 0.395× | 0.395 | 0.638 | 69.45 MiB/s | 555.842 B/row | 6.708% / 4.593% | allocation, change 4.526% |
| error-summary | 0.062 | 1.029 | 2.67 | -1.642 | 0.385× | 0.734 | 0.445 | 60.74 MiB/s | 1031.531 B/row | 11.431% / 8.389% | allocation, change 9.123% |
| discover | 0.004 | 0.801 | 2.615 | -1.814 | 0.306× | 0.701 | 0.308 | 126047.143 files/s | 7281.01 B/file | 8.839% / 13.924% | allocation, change -24.656% |
| copy-tree | 0.06 | 0.627 | 2.792 | -2.166 | 0.224× | 0.691 | 0.25 | 159588.262 files/s | 7249.52 B/file | 6.008% / 5.259% | allocation, change -5.037% |
| search-tree | 0.004 | 0.529 | 2.949 | -2.42 | 0.179× | 0.71 | 0.227 | 190849.611 files/s | 7373.386 B/file | 10.977% / 7.297% | allocation, change 1.674% |
| list-tree | 0.004 | 0.724 | 4.932 | -4.208 | 0.147× | 0.647 | 0.305 | 139529.261 files/s | 6717.564 B/file | 10.692% / 12.486% | allocation, change -51.015% |
| context | 0.062 | 0.431 | 0.674 | — | — | 0.094 | 0.136 | 144.95 MiB/s | 131.603 B/row | 56.206% / 49.195% | inconclusive, allocation, change uncertain |
| rewrite | 0.062 | 0.263 | 0.525 | — | — | 0.34 | 1.314 | 237.541 MiB/s | 477.287 B/row | 28.553% / 15.753% | inconclusive, allocation, change uncertain |
| error-sed | 0.062 | 0.279 | 0.689 | — | — | 0.106 | 1.096 | 223.738 MiB/s | 149.18 B/row | 61.953% / 38.771% | inconclusive, allocation, change uncertain |
| regexp | 0.062 | 0.231 | 0.761 | — | — | 0.075 | 1.067 | 270.682 MiB/s | 104.847 B/row | 64.526% / 61.726% | inconclusive, allocation, change uncertain |
| error-rows | 0.062 | 0.249 | 1.147 | — | — | 0.076 | 0.068 | 250.67 MiB/s | 106.252 B/row | 79.96% / 76.215% | inconclusive, allocation, change uncertain |
| recent | 0.062 | 0.113 | 1.045 | — | — | 0.203 | 0.189 | 550.607 MiB/s | 284.836 B/row | 20.326% / 19.14% | inconclusive, allocation, change uncertain |
| join | 0.015 | 0.316 | 1.317 | — | — | 0.243 | 0.646 | 48.875 MiB/s | 325.333 B/row | 3.503% / 15.406% | inconclusive, allocation, change uncertain |
| project | 0.062 | 0.2 | 1.241 | — | — | 0.143 | 0.448 | 312.503 MiB/s | 200.633 B/row | 127.174% / 77.116% | inconclusive, allocation, change uncertain |
| rows | 0.062 | 0.06 | 1.102 | — | — | 0.069 | 0.063 | 1040.571 MiB/s | 97.469 B/row | 5.257% / 16.84% | inconclusive, allocation, change uncertain |
| project-count | 0.062 | 0.445 | 2.482 | — | — | 0.267 | 0.456 | 140.504 MiB/s | 375.617 B/row | 24.509% / 8.69% | inconclusive, allocation, change uncertain |
| compressed | 0.012 | 0.685 | 2.79 | — | — | 0.321 | 0.321 | 91.267 MiB/s | 450.605 B/row | 76.833% / 67.041% | inconclusive, allocation, change uncertain |
| top-services | 0.062 | 0.846 | 2.994 | — | — | 0.667 | 0.451 | 73.883 MiB/s | 936.89 B/row | 13.672% / 128.744% | inconclusive, allocation, change uncertain |
| transfer-count | 0.062 | 0.485 | 3.003 | — | — | 0.254 | 0.133 | 128.784 MiB/s | 357.543 B/row | 10.602% / 37.889% | inconclusive, allocation, change uncertain |

<details><summary>Workload sizes and host operations</summary>

Sizes are bytes. Output counts decoded content for gzip and member content for tar. Encoded sizes show UnixTools / Linux. The untimed host pass counts calls and bytes written to pipes.

| Job | Input | Expanded | Rows | Files | Members | Matches | Stdout | File changes | Encoded | Reads | Writes | Pipe bytes | Opens | Metadata | Listings |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| added | 13032 | 13032 | 1448 | 2 | 0 | 0 | 396 | 0 | — | 2 | 1 | 0 | 2 | 2 | 0 |
| archive | 63062 | 63062 | 0 | 100 | 0 | 0 | 0 | 63062 | 187392 / 194560 | 100 | 402 | 0 | 101 | 2 | 101 |
| compress | 65508 | 65508 | 746 | 1 | 0 | 0 | 65508 | 0 | 12972 / 13240 | 1 | 2 | 0 | 1 | 1 | 0 |
| compressed | 12743 | 65508 | 746 | 1 | 0 | 0 | 4 | 0 | — | 4 | 3 | 65508 | 1 | 1 | 0 |
| concatenate | 65508 | 65508 | 746 | 3 | 0 | 0 | 65508 | 0 | — | 3 | 3 | 0 | 3 | 3 | 0 |
| context | 65508 | 65508 | 746 | 1 | 0 | 8 | 3365 | 0 | — | 25 | 45 | 0 | 1 | 1 | 0 |
| copy | 65508 | 65508 | 746 | 1 | 0 | 0 | 0 | 65508 | — | 0 | 0 | 0 | 0 | 2 | 0 |
| copy-tree | 63062 | 63062 | 0 | 100 | 0 | 0 | 0 | 63062 | — | 0 | 0 | 0 | 0 | 2 | 101 |
| discover | 3804 | 3804 | 0 | 101 | 0 | 80 | 2550 | 0 | — | 77 | 77 | 2550 | 0 | 1 | 107 |
| distinct | 10444 | 10444 | 746 | 1 | 0 | 0 | 10444 | 0 | — | 1 | 1 | 0 | 1 | 1 | 0 |
| equal | 131016 | 131016 | 1492 | 2 | 0 | 0 | 0 | 0 | — | 2 | 0 | 0 | 2 | 2 | 0 |
| error-count | 65508 | 65508 | 746 | 1 | 0 | 8 | 2 | 0 | — | 1 | 1 | 0 | 1 | 1 | 0 |
| error-rows | 65508 | 65508 | 746 | 1 | 0 | 8 | 709 | 0 | — | 9 | 8 | 0 | 1 | 1 | 0 |
| error-sed | 65508 | 65508 | 746 | 1 | 0 | 8 | 709 | 0 | — | 1 | 1 | 0 | 1 | 1 | 0 |
| error-summary | 65508 | 65508 | 746 | 1 | 0 | 8 | 120 | 0 | — | 28 | 20 | 1061 | 1 | 1 | 0 |
| extract-selected | 135840 | 63062 | 0 | 2 | 100 | 5 | 0 | 33992 | — | 4 | 5 | 0 | 7 | 2 | 0 |
| join | 16184 | 16184 | 783 | 2 | 0 | 746 | 20888 | 0 | — | 2 | 1 | 0 | 2 | 2 | 0 |
| late-change | 131016 | 131016 | 1492 | 2 | 0 | 0 | 0 | 0 | — | 2 | 0 | 0 | 2 | 2 | 0 |
| list-tree | 3804 | 3804 | 0 | 101 | 0 | 0 | 3060 | 0 | — | 11 | 11 | 3060 | 1 | 2 | 12 |
| list-wide | 1300 | 1300 | 0 | 100 | 0 | 0 | 1700 | 0 | — | 0 | 1 | 0 | 0 | 1 | 1 |
| members | 135680 | 63062 | 0 | 1 | 100 | 0 | 3200 | 0 | — | 3 | 100 | 0 | 1 | 1 | 0 |
| move | 65508 | 65508 | 746 | 1 | 0 | 0 | 0 | 65508 | — | 0 | 0 | 0 | 0 | 2 | 0 |
| numeric-sort | 65508 | 65508 | 746 | 1 | 0 | 0 | 65508 | 0 | — | 1 | 1 | 0 | 1 | 1 | 0 |
| paste | 19248 | 19248 | 1492 | 2 | 0 | 0 | 19248 | 0 | — | 2 | 1 | 0 | 2 | 2 | 0 |
| patch | 131016 | 131016 | 1492 | 2 | 0 | 0 | 743 | 0 | — | 2 | 1 | 0 | 2 | 2 | 0 |
| project | 65508 | 65508 | 746 | 1 | 0 | 0 | 10444 | 0 | — | 1 | 1 | 0 | 1 | 1 | 0 |
| project-count | 65508 | 65508 | 746 | 1 | 0 | 0 | 4 | 0 | — | 2 | 2 | 10444 | 1 | 1 | 0 |
| recent | 65508 | 65508 | 746 | 1 | 0 | 0 | 8781 | 0 | — | 1 | 1 | 0 | 1 | 1 | 0 |
| regexp | 65508 | 65508 | 746 | 1 | 0 | 51 | 3 | 0 | — | 1 | 1 | 0 | 1 | 1 | 0 |
| rewrite | 65508 | 65508 | 746 | 1 | 0 | 43 | 65637 | 0 | — | 2 | 3 | 0 | 1 | 1 | 0 |
| rg-count | 65508 | 65508 | 746 | 1 | 0 | 8 | 2 | 0 | — | 4 | 1 | 0 | 1 | 1 | 0 |
| rows | 65508 | 65508 | 746 | 1 | 0 | 0 | 15 | 0 | — | 1 | 1 | 0 | 1 | 1 | 0 |
| search-tree | 3804 | 3804 | 0 | 101 | 0 | 1 | 49 | 0 | — | 151 | 1 | 0 | 76 | 1 | 12 |
| service-counts | 5222 | 5222 | 746 | 1 | 0 | 0 | 555 | 0 | — | 1 | 37 | 0 | 1 | 1 | 0 |
| service-sort | 5222 | 5222 | 746 | 1 | 0 | 0 | 5222 | 0 | — | 1 | 1 | 0 | 1 | 1 | 0 |
| services | 65508 | 65508 | 746 | 1 | 0 | 0 | 5222 | 0 | — | 1 | 1 | 0 | 1 | 1 | 0 |
| split | 65508 | 65508 | 746 | 1 | 0 | 0 | 0 | 65508 | — | 1 | 1 | 0 | 2 | 2 | 0 |
| top-services | 65508 | 65508 | 746 | 1 | 0 | 0 | 150 | 0 | — | 42 | 41 | 11554 | 1 | 1 | 0 |
| transfer-count | 65508 | 65508 | 746 | 1 | 0 | 0 | 4 | 0 | — | 2 | 2 | 65508 | 1 | 1 | 0 |
| usage | 3800 | 3800 | 0 | 101 | 0 | 0 | 2811 | 0 | — | 1 | 101 | 0 | 1 | 101 | 0 |

</details>

## medium

| Job | Input MiB | UnixTools ms | Linux ms | Extra ms | Ratio | Alloc MiB | Peak MiB | Rate | Alloc per unit | Spread | Notes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| archive | 5.135 | 53.537 | 27.017 | 26.52 | 1.982× | 64.015 | 4.159 | 93393.354 files/s | 13424.966 B/file | 9.398% / 4.348% | allocation, change -47.465% |
| join | 3.826 | 52.703 | 33.123 | 19.58 | 1.591× | 25.796 | 16.563 | 72.589 MiB/s | 141.592 B/row | 2.783% / 3.294% | allocation, change -19.758% |
| rewrite | 15.995 | 54.878 | 39.478 | 15.4 | 1.39× | 67.965 | 64.991 | 291.468 MiB/s | 373.121 B/row | 6.391% / 13.662% | allocation, change -31.2% |
| added | 3.182 | 15.457 | 9.785 | 5.672 | 1.58× | 3.518 | 0.626 | 205.879 MiB/s | 9.95 B/row | 2.353% / 5.816% | allocation, change -44.645% |
| context | 15.995 | 8.432 | 4.55 | 3.882 | 1.853× | 3.735 | 2.128 | 1896.914 MiB/s | 20.507 B/row | 7.524% / 10.731% | change -88.81% |
| usage | 0.181 | 12.901 | 11.924 | 0.977 | 1.082× | 12.473 | 4.095 | 387659.393 files/s | 2615.17 B/file | 9.099% / 5.157% | allocation, change -1.165% |
| service-counts | 1.275 | 4.254 | 4.088 | 0.166 | 1.041× | 0.078 | 0.128 | 299.747 MiB/s | 0.427 B/row | 1.259% / 3.094% | change -30.655% |
| error-summary | 15.995 | 6.52 | 6.369 | 0.151 | 1.024× | 2.458 | 0.849 | 2453.207 MiB/s | 13.497 B/row | 12.419% / 8.987% | change -90.96% |
| error-sed | 15.995 | 17.815 | 18.578 | -0.763 | 0.959× | 0.644 | 1.626 | 897.853 MiB/s | 3.535 B/row | 1.404% / 1.836% | change -54.757% |
| numeric-sort | 15.995 | 69.049 | 69.943 | -0.894 | 0.987× | 96.768 | 103.47 | 231.651 MiB/s | 531.249 B/row | 13.321% / 2.19% | allocation, change uncertain |
| recent | 15.995 | 0.077 | 1.022 | -0.945 | 0.075× | 0.14 | 0.126 | 208779.956 MiB/s | 0.768 B/row | 8.868% / 6.951% | change -97.55% |
| error-rows | 15.995 | 3.307 | 4.559 | -1.252 | 0.725× | 0.771 | 0.566 | 4837.391 MiB/s | 4.235 B/row | 10.214% / 9.198% | change -95.109% |
| paste | 4.7 | 12.118 | 13.523 | -1.406 | 0.896× | 16.151 | 16.436 | 387.867 MiB/s | 44.335 B/row | 8.323% / 9.678% | allocation, change -56.48% |
| move | 15.995 | 0.039 | 1.658 | -1.619 | 0.024× | 0.01 | 0.003 | 409869.427 MiB/s | 0.053 B/row | 7.848% / 5.769% | change uncertain |
| project | 15.995 | 18.493 | 20.473 | -1.98 | 0.903× | 8.142 | 8.376 | 864.921 MiB/s | 44.699 B/row | 1.947% / 4.208% | change -53.31% |
| services | 15.995 | 12.411 | 14.499 | -2.088 | 0.856× | 4.14 | 4.376 | 1288.747 MiB/s | 22.728 B/row | 2.755% / 1.05% | change -55.281% |
| transfer-count | 15.995 | 3.14 | 5.785 | -2.645 | 0.543× | 0.74 | 0.385 | 5094.526 MiB/s | 4.063 B/row | 13.089% / 8.978% | change 17.541% |
| members | 8.777 | 4.572 | 7.31 | -2.739 | 0.625× | 3.726 | 3.063 | 1093732.91 members/s | 781.472 B/member | 4.554% / 4.453% | change 0.466% |
| extract-selected | 8.784 | 10.878 | 13.666 | -2.787 | 0.796× | 9.316 | 3.126 | 459626.416 members/s | 1953.618 B/member | 7.518% / 3.983% | allocation, change 12.21% |
| project-count | 15.995 | 18.123 | 21.172 | -3.049 | 0.856× | 0.631 | 0.76 | 882.584 MiB/s | 3.467 B/row | 1.347% / 1.81% | change -54.14% |
| patch | 31.99 | 59.576 | 62.842 | -3.266 | 0.948× | 64.784 | 174.328 | 536.964 MiB/s | 177.831 B/row | 11.313% / 12.453% | allocation, change uncertain |
| late-change | 31.99 | 4.433 | 7.88 | -3.447 | 0.563× | 0.136 | 0.127 | 7216.809 MiB/s | 0.372 B/row | 5.525% / 2.458% | change 5.156% |
| distinct | 2.55 | 18.622 | 23.199 | -4.577 | 0.803× | 6.666 | 50.251 | 136.941 MiB/s | 36.594 B/row | 4.537% / 4.059% | allocation, change uncertain |
| equal | 31.99 | 2.499 | 8.84 | -6.341 | 0.283× | 0.135 | 0.126 | 12801.756 MiB/s | 0.372 B/row | 14.588% / 3.192% | change uncertain |
| copy | 15.995 | 0.041 | 8.831 | -8.789 | 0.005× | 0.009 | 0.002 | 386006.742 MiB/s | 0.048 B/row | 13.801% / 4.226% | change 9.154% |
| service-sort | 1.275 | 9.458 | 21.35 | -11.892 | 0.443× | 5.328 | 52.001 | 134.809 MiB/s | 29.248 B/row | 2.657% / 2.283% | allocation, change -92.428% |
| compressed | 3.008 | 17.424 | 33.207 | -15.784 | 0.525× | 1.132 | 0.57 | 918.022 MiB/s | 6.214 B/row | 3.138% / 2.409% | change 4.01% |
| top-services | 15.995 | 17.899 | 43.674 | -25.775 | 0.41× | 2.57 | 48.824 | 893.644 MiB/s | 14.111 B/row | 2.102% / 2.599% | change -89.725% |
| copy-tree | 5.135 | 21.822 | 52.089 | -30.267 | 0.419× | 18.041 | 5.813 | 229128.669 files/s | 3783.371 B/file | 12.405% / 10.396% | allocation, change 18.832% |
| compress | 15.995 | 224.219 | 317.524 | -93.306 | 0.706× | 7.263 | 7.492 | 71.337 MiB/s | 39.876 B/row | 0.901% / 1.279% | change 0.752% |
| split | 15.995 | 34.461 | 10.217 | — | — | 68.731 | 1.58 | 464.154 MiB/s | 377.329 B/row | 21.517% / 3.093% | inconclusive, allocation, change uncertain |
| regexp | 15.995 | 7.229 | 4.651 | — | — | 0.142 | 1.129 | 2212.576 MiB/s | 0.779 B/row | 9.999% / 17.102% | inconclusive, change uncertain |
| rg-count | 15.995 | 5.882 | 3.542 | — | — | 16.949 | 0.069 | 2719.478 MiB/s | 93.05 B/row | 8.301% / 21.543% | inconclusive, allocation, change uncertain |
| discover | 0.19 | 8.291 | 6.488 | — | — | 8.081 | 4.218 | 603176.901 files/s | 1694.362 B/file | 15.588% / 9.995% | inconclusive, allocation, change uncertain |
| list-wide | 0.062 | 2.389 | 3.527 | — | — | 4.942 | 2.845 | 2093123.044 files/s | 1036.479 B/file | 15.657% / 16.131% | inconclusive, allocation, change uncertain |
| list-tree | 0.19 | 6.455 | 7.933 | — | — | 5.693 | 4.861 | 774772.263 files/s | 1193.695 B/file | 81.333% / 191.051% | inconclusive, allocation, change uncertain |
| error-count | 15.995 | 1.787 | 4.07 | — | — | 0.141 | 0.129 | 8950.675 MiB/s | 0.772 B/row | 14.73% / 23.4% | inconclusive, change uncertain |
| rows | 15.995 | 1.205 | 4.046 | — | — | 0.069 | 0.063 | 13269.307 MiB/s | 0.38 B/row | 16.188% / 19.551% | inconclusive, change uncertain |
| concatenate | 15.995 | 10.091 | 13.067 | — | — | 32.043 | 32.002 | 1585.123 MiB/s | 175.911 B/row | 18.064% / 20.692% | inconclusive, allocation, change uncertain |
| search-tree | 0.19 | 17.491 | 33.736 | — | — | 19.609 | 3.303 | 285921.742 files/s | 4111.426 B/file | 82.44% / 71.785% | inconclusive, allocation, change uncertain |

<details><summary>Workload sizes and host operations</summary>

Sizes are bytes. Output counts decoded content for gzip and member content for tar. Encoded sizes show UnixTools / Linux. The untimed host pass counts calls and bytes written to pipes.

| Job | Input | Expanded | Rows | Files | Members | Matches | Stdout | File changes | Encoded | Reads | Writes | Pipe bytes | Opens | Metadata | Listings |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| added | 3336876 | 3336876 | 370764 | 2 | 0 | 0 | 101124 | 0 | — | 52 | 2 | 0 | 2 | 2 | 0 |
| archive | 5384664 | 5384664 | 0 | 5000 | 0 | 0 | 0 | 5384664 | 9254912 / 9256960 | 5000 | 15043 | 0 | 5001 | 2 | 101 |
| compress | 16772135 | 16772135 | 191000 | 1 | 0 | 0 | 16772135 | 0 | 3206128 / 3195001 | 128 | 129 | 0 | 1 | 1 | 0 |
| compressed | 3154075 | 16772135 | 191000 | 1 | 0 | 0 | 7 | 0 | — | 773 | 387 | 16772135 | 1 | 1 | 0 |
| concatenate | 16772135 | 16772135 | 191000 | 3 | 0 | 0 | 16772135 | 0 | — | 258 | 258 | 0 | 3 | 3 | 0 |
| context | 16772135 | 16772135 | 191000 | 1 | 0 | 1855 | 821602 | 0 | — | 5566 | 11127 | 0 | 1 | 1 | 0 |
| copy | 16772135 | 16772135 | 191000 | 1 | 0 | 0 | 0 | 16772135 | — | 0 | 0 | 0 | 0 | 2 | 0 |
| copy-tree | 5384664 | 5384664 | 0 | 5000 | 0 | 0 | 0 | 5384664 | — | 0 | 0 | 0 | 0 | 2 | 101 |
| discover | 199051 | 199051 | 0 | 5001 | 0 | 4000 | 130500 | 0 | — | 378 | 378 | 130500 | 0 | 1 | 487 |
| distinct | 2674000 | 2674000 | 191000 | 1 | 0 | 0 | 420098 | 0 | — | 41 | 7 | 0 | 1 | 1 | 0 |
| equal | 33544270 | 33544270 | 382000 | 2 | 0 | 0 | 0 | 0 | — | 512 | 0 | 0 | 2 | 2 | 0 |
| error-count | 16772135 | 16772135 | 191000 | 1 | 0 | 1855 | 5 | 0 | — | 256 | 1 | 0 | 1 | 1 | 0 |
| error-rows | 16772135 | 16772135 | 191000 | 1 | 0 | 1855 | 164726 | 0 | — | 1856 | 1855 | 0 | 1 | 1 | 0 |
| error-sed | 16772135 | 16772135 | 191000 | 1 | 0 | 1855 | 164726 | 0 | — | 257 | 6 | 0 | 1 | 1 | 0 |
| error-summary | 16772135 | 16772135 | 191000 | 1 | 0 | 1855 | 150 | 0 | — | 3755 | 1896 | 191806 | 1 | 1 | 0 |
| extract-selected | 9211200 | 5384664 | 0 | 2 | 5000 | 250 | 0 | 1790240 | — | 141 | 273 | 0 | 252 | 2 | 0 |
| join | 4011518 | 4011518 | 191037 | 2 | 0 | 191000 | 5348000 | 0 | — | 63 | 82 | 0 | 2 | 2 | 0 |
| late-change | 33544270 | 33544270 | 382000 | 2 | 0 | 0 | 0 | 0 | — | 512 | 0 | 0 | 2 | 2 | 0 |
| list-tree | 199051 | 199051 | 0 | 5001 | 0 | 0 | 156800 | 0 | — | 31 | 31 | 156800 | 1 | 2 | 21 |
| list-wide | 65000 | 65000 | 0 | 5000 | 0 | 0 | 85000 | 0 | — | 0 | 2 | 0 | 0 | 1 | 1 |
| members | 9203200 | 5384664 | 0 | 1 | 5000 | 0 | 160000 | 0 | — | 135 | 5000 | 0 | 1 | 1 | 0 |
| move | 16772135 | 16772135 | 191000 | 1 | 0 | 0 | 0 | 16772135 | — | 0 | 0 | 0 | 0 | 2 | 0 |
| numeric-sort | 16772135 | 16772135 | 191000 | 1 | 0 | 0 | 16772135 | 0 | — | 256 | 257 | 0 | 1 | 1 | 0 |
| paste | 4928280 | 4928280 | 382000 | 2 | 0 | 0 | 4928280 | 0 | — | 76 | 76 | 0 | 2 | 2 | 0 |
| patch | 33544270 | 33544270 | 382000 | 2 | 0 | 0 | 14718 | 0 | — | 512 | 1 | 0 | 2 | 2 | 0 |
| project | 16772135 | 16772135 | 191000 | 1 | 0 | 0 | 2674000 | 0 | — | 256 | 41 | 0 | 1 | 1 | 0 |
| project-count | 16772135 | 16772135 | 191000 | 1 | 0 | 0 | 7 | 0 | — | 298 | 42 | 2674000 | 1 | 1 | 0 |
| recent | 16772135 | 16772135 | 191000 | 1 | 0 | 0 | 8780 | 0 | — | 1 | 1 | 0 | 1 | 1 | 0 |
| regexp | 16772135 | 16772135 | 191000 | 1 | 0 | 12981 | 6 | 0 | — | 256 | 1 | 0 | 1 | 1 | 0 |
| rewrite | 16772135 | 16772135 | 191000 | 1 | 0 | 11126 | 16805513 | 0 | — | 514 | 514 | 0 | 1 | 1 | 0 |
| rg-count | 16772135 | 16772135 | 191000 | 1 | 0 | 1855 | 5 | 0 | — | 748 | 1 | 0 | 1 | 1 | 0 |
| rows | 16772135 | 16772135 | 191000 | 1 | 0 | 0 | 18 | 0 | — | 256 | 1 | 0 | 1 | 1 | 0 |
| search-tree | 199051 | 199051 | 0 | 5001 | 0 | 38 | 1890 | 0 | — | 7501 | 38 | 0 | 3751 | 1 | 21 |
| service-counts | 1337000 | 1337000 | 191000 | 1 | 0 | 0 | 555 | 0 | — | 21 | 37 | 0 | 1 | 1 | 0 |
| service-sort | 1337000 | 1337000 | 191000 | 1 | 0 | 0 | 1337000 | 0 | — | 21 | 21 | 0 | 1 | 1 | 0 |
| services | 16772135 | 16772135 | 191000 | 1 | 0 | 0 | 1337000 | 0 | — | 256 | 21 | 0 | 1 | 1 | 0 |
| split | 16772135 | 16772135 | 191000 | 1 | 0 | 0 | 0 | 16772135 | — | 256 | 275 | 0 | 21 | 21 | 0 |
| top-services | 16772135 | 16772135 | 191000 | 1 | 0 | 0 | 150 | 0 | — | 357 | 81 | 2675110 | 1 | 1 | 0 |
| transfer-count | 16772135 | 16772135 | 191000 | 1 | 0 | 0 | 7 | 0 | — | 513 | 257 | 16772135 | 1 | 1 | 0 |
| usage | 190000 | 190000 | 0 | 5001 | 0 | 0 | 140012 | 0 | — | 2 | 5001 | 0 | 1 | 5001 | 0 |

</details>

## large

| Job | Input MiB | UnixTools ms | Linux ms | Extra ms | Ratio | Alloc MiB | Peak MiB | Rate | Alloc per unit | Spread | Notes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| split | 256.006 | 535.718 | 140.248 | 395.47 | 3.82× | 1100.719 | 1.751 | 477.875 MiB/s | 377.556 B/row | 11.958% / 1.804% | slow, allocation, change -1.565% |
| rewrite | 256.006 | 892.427 | 617.433 | 274.994 | 1.445× | 1086.287 | 1023.892 | 286.865 MiB/s | 372.605 B/row | 8.875% / 8.008% | allocation, change -30.088% |
| archive | 51.786 | 510.761 | 250.435 | 260.326 | 2.039× | 560.953 | 27.553 | 97893.163 files/s | 11764.04 B/file | 11.155% / 1.41% | allocation, change -51.224% |
| join | 61.224 | 881.86 | 639.733 | 242.127 | 1.378× | 410.889 | 256.543 | 69.425 MiB/s | 140.937 B/row | 3.58% / 4.795% | allocation, change -16.692% |
| numeric-sort | 256.006 | 1333.582 | 1171.748 | 161.834 | 1.138× | 1543.498 | 1654.759 | 191.969 MiB/s | 529.432 B/row | 8.008% / 4.967% | allocation, change -77.537% |
| added | 50.933 | 251.109 | 133.403 | 117.706 | 1.882× | 55.116 | 4.376 | 202.834 MiB/s | 9.739 B/row | 1.076% / 0.806% | allocation, change -42.401% |
| context | 256.006 | 143.153 | 80.183 | 62.97 | 1.785× | 58.579 | 32.128 | 1788.337 MiB/s | 20.093 B/row | 8.621% / 3.847% | change -88.203% |
| usage | 1.812 | 155.365 | 104.878 | 50.487 | 1.481× | 121.803 | 37.816 | 321828.619 files/s | 2554.347 B/file | 9.459% / 3.485% | allocation, change 2.817% |
| regexp | 256.006 | 120.231 | 74.037 | 46.194 | 1.624× | 1.16 | 1.129 | 2129.288 MiB/s | 0.398 B/row | 0.733% / 1.802% | change -80.262% |
| rg-count | 256.006 | 88.829 | 53.021 | 35.808 | 1.675× | 270.146 | 0.076 | 2882.025 MiB/s | 92.662 B/row | 1.954% / 3.661% | allocation, change -88.44% |
| paste | 75.224 | 239.738 | 205.066 | 34.672 | 1.169× | 256.367 | 256.396 | 313.777 MiB/s | 43.968 B/row | 9.144% / 9.637% | allocation, change -49.421% |
| service-counts | 20.408 | 72.256 | 53.19 | 19.066 | 1.358× | 0.107 | 0.128 | 282.435 MiB/s | 0.037 B/row | 1.303% / 0.493% | change -45.365% |
| error-summary | 256.006 | 78.018 | 73.009 | 5.009 | 1.069× | 31.591 | 8.085 | 3281.39 MiB/s | 10.836 B/row | 3.519% / 0.704% | change -93.085% |
| transfer-count | 256.006 | 44.825 | 42.439 | 2.386 | 1.056× | 5.735 | 0.385 | 5711.275 MiB/s | 1.967 B/row | 6.364% / 4.949% | change -0.853% |
| recent | 256.006 | 0.073 | 1.063 | -0.99 | 0.069× | 0.14 | 0.126 | 3499145.117 MiB/s | 0.048 B/row | 11.345% / 6.782% | change -99.877% |
| error-sed | 256.006 | 284.872 | 286.799 | -1.928 | 0.993× | 9.146 | 9.126 | 898.672 MiB/s | 3.137 B/row | 0.991% / 1.092% | change -55.4% |
| project | 256.006 | 298.482 | 300.474 | -1.992 | 0.993× | 129.223 | 128.372 | 857.693 MiB/s | 44.324 B/row | 4.724% / 4.15% | change -52.322% |
| services | 256.006 | 204.783 | 209.172 | -4.389 | 0.979× | 65.19 | 64.374 | 1250.134 MiB/s | 22.361 B/row | 2.399% / 2.144% | change -54.017% |
| error-rows | 256.006 | 64.095 | 69.602 | -5.508 | 0.921× | 11.244 | 8.066 | 3994.199 MiB/s | 3.857 B/row | 2.359% / 3.027% | change -94.098% |
| members | 88.249 | 60.026 | 68.398 | -8.372 | 0.878× | 35.364 | 28.501 | 832977.929 members/s | 741.629 B/member | 10.462% / 2.171% | change 0.969% |
| error-count | 256.006 | 45.288 | 54.133 | -8.845 | 0.837× | 1.159 | 0.129 | 5652.861 MiB/s | 0.398 B/row | 1.704% / 2.87% | change -95.802% |
| rows | 256.006 | 37.005 | 46.002 | -8.997 | 0.804× | 0.069 | 0.063 | 6918.133 MiB/s | 0.024 B/row | 9.05% / 9.429% | change 8.656% |
| project-count | 256.006 | 279.544 | 289.719 | -10.175 | 0.965× | 2.482 | 0.76 | 915.798 MiB/s | 0.851 B/row | 2.61% / 0.81% | change -55.183% |
| search-tree | 1.946 | 156.334 | 167.431 | -11.097 | 0.934× | 181.697 | 26.659 | 319835.275 files/s | 3810.379 B/file | 9.108% / 1.025% | allocation, change -2.753% |
| late-change | 512.012 | 71.674 | 126.57 | -54.896 | 0.566× | 0.136 | 0.127 | 7143.678 MiB/s | 0.023 B/row | 2.695% / 1.648% | change 0.336% |
| equal | 512.012 | 49.817 | 118.483 | -68.666 | 0.42× | 0.135 | 0.126 | 10277.948 MiB/s | 0.023 B/row | 2.308% / 1.186% | change 0.025% |
| service-sort | 20.408 | 153.795 | 286.737 | -132.942 | 0.536× | 84.52 | 830.874 | 132.694 MiB/s | 28.991 B/row | 3.759% / 3.118% | allocation, change -94.938% |
| compressed | 48.134 | 269.812 | 476.939 | -207.127 | 0.566× | 9.025 | 0.57 | 948.831 MiB/s | 3.096 B/row | 0.568% / 0.514% | change 1.721% |
| distinct | 40.815 | 169.951 | 403.484 | -233.533 | 0.421× | 45.06 | 788.376 | 240.16 MiB/s | 15.456 B/row | 0.998% / 11.991% | allocation, change -95.697% |
| copy-tree | 51.786 | 222.601 | 486.893 | -264.292 | 0.457× | 177.26 | 56.625 | 224617.14 files/s | 3717.414 B/file | 12.203% / 1.041% | allocation, change -6.27% |
| top-services | 256.006 | 263.909 | 712.692 | -448.784 | 0.37× | 23.699 | 767.699 | 970.055 MiB/s | 8.129 B/row | 1.781% / 5.709% | change -92.673% |
| patch | 512.012 | 952.433 | 1537.595 | -585.161 | 0.619× | 1036.005 | 2757.689 | 537.584 MiB/s | 177.679 B/row | 5.621% / 1.275% | allocation, change -1.339% |
| extract-selected | 88.325 | 123.862 | 796.37 | -672.509 | 0.156× | 91.994 | 28.817 | 403676.361 members/s | 1929.259 B/member | 4.451% / 1.839% | allocation, change 1.39% |
| compress | 256.006 | 3558.66 | 5033.478 | -1474.818 | 0.707× | 110.879 | 110.903 | 71.939 MiB/s | 38.033 B/row | 0.349% / 0.545% | change 0.022% |
| discover | 1.946 | 88.799 | 32.877 | — | — | 69.332 | 41.247 | 563081.934 files/s | 1453.977 B/file | 20.944% / 3.182% | inconclusive, allocation, change uncertain |
| list-tree | 1.946 | 58.213 | 20.482 | — | — | 40.481 | 43.263 | 858934.805 files/s | 848.926 B/file | 24.206% / 11.667% | inconclusive, allocation, change uncertain |
| list-wide | 0.62 | 36.55 | 26.989 | — | — | 41.668 | 27.941 | 1367981.571 files/s | 873.84 B/file | 24.833% / 2.828% | inconclusive, allocation, change uncertain |
| move | 256.006 | 0.041 | 1.941 | — | — | 0.01 | 0.003 | 6245958.026 MiB/s | 0.003 B/row | 110.43% / 2.987% | inconclusive, change uncertain |
| concatenate | 256.006 | 181.069 | 187.641 | — | — | 1024.453 | 1024.002 | 1413.86 MiB/s | 351.396 B/row | 39.581% / 4.055% | inconclusive, allocation, change uncertain |
| copy | 256.006 | 0.039 | 115.202 | — | — | 0.009 | 0.002 | 6532853.706 MiB/s | 0.003 B/row | 124.099% / 2.927% | inconclusive, change uncertain |

<details><summary>Workload sizes and host operations</summary>

Sizes are bytes. Output counts decoded content for gzip and member content for tar. Encoded sizes show UnixTools / Linux. The untimed host pass counts calls and bytes written to pipes.

| Job | Input | Expanded | Rows | Files | Members | Matches | Stdout | File changes | Encoded | Reads | Writes | Pipe bytes | Opens | Metadata | Listings |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| added | 53407584 | 53407584 | 5934176 | 2 | 0 | 0 | 1618416 | 0 | — | 816 | 25 | 0 | 2 | 2 | 0 |
| archive | 54301792 | 54301792 | 0 | 50000 | 0 | 0 | 0 | 54301792 | 92587008 / 92590080 | 50000 | 149509 | 0 | 50001 | 2 | 101 |
| compress | 268441962 | 268441962 | 3057000 | 1 | 0 | 0 | 268441962 | 0 | 51307373 / 51127312 | 2049 | 2049 | 0 | 1 | 1 | 0 |
| compressed | 50472026 | 268441962 | 3057000 | 1 | 0 | 0 | 8 | 0 | — | 12325 | 6163 | 268441962 | 1 | 1 | 0 |
| concatenate | 268441962 | 268441962 | 3057000 | 3 | 0 | 0 | 268441962 | 0 | — | 4098 | 4098 | 0 | 3 | 3 | 0 |
| context | 268441962 | 268441962 | 3057000 | 1 | 0 | 29680 | 13148430 | 0 | — | 89041 | 178077 | 0 | 1 | 1 | 0 |
| copy | 268441962 | 268441962 | 3057000 | 1 | 0 | 0 | 0 | 268441962 | — | 0 | 0 | 0 | 0 | 2 | 0 |
| copy-tree | 54301792 | 54301792 | 0 | 50000 | 0 | 0 | 0 | 54301792 | — | 0 | 0 | 0 | 0 | 2 | 101 |
| discover | 2040389 | 2040389 | 0 | 50001 | 0 | 40000 | 1305000 | 0 | — | 396 | 397 | 1305000 | 0 | 1 | 487 |
| distinct | 42798000 | 42798000 | 3057000 | 1 | 0 | 0 | 420098 | 0 | — | 654 | 7 | 0 | 1 | 1 | 0 |
| equal | 536883924 | 536883924 | 6114000 | 2 | 0 | 0 | 0 | 0 | — | 8194 | 0 | 0 | 2 | 2 | 0 |
| error-count | 268441962 | 268441962 | 3057000 | 1 | 0 | 29680 | 6 | 0 | — | 4097 | 1 | 0 | 1 | 1 | 0 |
| error-rows | 268441962 | 268441962 | 3057000 | 1 | 0 | 29680 | 2635657 | 0 | — | 29681 | 29680 | 0 | 1 | 1 | 0 |
| error-sed | 268441962 | 268441962 | 3057000 | 1 | 0 | 29680 | 2635657 | 0 | — | 4112 | 81 | 0 | 1 | 1 | 0 |
| error-summary | 268441962 | 268441962 | 3057000 | 1 | 0 | 29680 | 150 | 0 | — | 59413 | 29727 | 3052287 | 1 | 1 | 0 |
| extract-selected | 92615296 | 54301792 | 0 | 2 | 50000 | 2500 | 0 | 17912960 | — | 1409 | 2767 | 0 | 2502 | 2 | 0 |
| join | 64197518 | 64197518 | 3057037 | 2 | 0 | 3057000 | 85596000 | 0 | — | 981 | 1307 | 0 | 2 | 2 | 0 |
| late-change | 536883924 | 536883924 | 6114000 | 2 | 0 | 0 | 0 | 0 | — | 8194 | 0 | 0 | 2 | 2 | 0 |
| list-tree | 2040389 | 2040389 | 0 | 50001 | 0 | 0 | 1568000 | 0 | — | 224 | 223 | 1568000 | 1 | 2 | 21 |
| list-wide | 650000 | 650000 | 0 | 50000 | 0 | 0 | 850000 | 0 | — | 0 | 13 | 0 | 0 | 1 | 1 |
| members | 92535296 | 54301792 | 0 | 1 | 50000 | 0 | 1600000 | 0 | — | 1353 | 50000 | 0 | 1 | 1 | 0 |
| move | 268441962 | 268441962 | 3057000 | 1 | 0 | 0 | 0 | 268441962 | — | 0 | 0 | 0 | 0 | 2 | 0 |
| numeric-sort | 268441962 | 268441962 | 3057000 | 1 | 0 | 0 | 268441962 | 0 | — | 4097 | 4098 | 0 | 1 | 1 | 0 |
| paste | 78878282 | 78878282 | 6114000 | 2 | 0 | 0 | 78878282 | 0 | — | 1205 | 1204 | 0 | 2 | 2 | 0 |
| patch | 536883924 | 536883924 | 6114000 | 2 | 0 | 0 | 225771 | 0 | — | 8194 | 4 | 0 | 2 | 2 | 0 |
| project | 268441962 | 268441962 | 3057000 | 1 | 0 | 0 | 42798000 | 0 | — | 4097 | 654 | 0 | 1 | 1 | 0 |
| project-count | 268441962 | 268441962 | 3057000 | 1 | 0 | 0 | 8 | 0 | — | 4752 | 655 | 42798000 | 1 | 1 | 0 |
| recent | 268441962 | 268441962 | 3057000 | 1 | 0 | 0 | 8780 | 0 | — | 1 | 1 | 0 | 1 | 1 | 0 |
| regexp | 268441962 | 268441962 | 3057000 | 1 | 0 | 207758 | 7 | 0 | — | 4097 | 1 | 0 | 1 | 1 | 0 |
| rewrite | 268441962 | 268441962 | 3057000 | 1 | 0 | 178078 | 268976196 | 0 | — | 8218 | 8218 | 0 | 1 | 1 | 0 |
| rg-count | 268441962 | 268441962 | 3057000 | 1 | 0 | 29680 | 6 | 0 | — | 11943 | 1 | 0 | 1 | 1 | 0 |
| rows | 268441962 | 268441962 | 3057000 | 1 | 0 | 0 | 19 | 0 | — | 4097 | 1 | 0 | 1 | 1 | 0 |
| search-tree | 2040389 | 2040389 | 0 | 50001 | 0 | 373 | 18576 | 0 | — | 75001 | 373 | 0 | 37501 | 1 | 21 |
| service-counts | 21399000 | 21399000 | 3057000 | 1 | 0 | 0 | 555 | 0 | — | 327 | 37 | 0 | 1 | 1 | 0 |
| service-sort | 21399000 | 21399000 | 3057000 | 1 | 0 | 0 | 21399000 | 0 | — | 327 | 327 | 0 | 1 | 1 | 0 |
| services | 268441962 | 268441962 | 3057000 | 1 | 0 | 0 | 21399000 | 0 | — | 4097 | 327 | 0 | 1 | 1 | 0 |
| split | 268441962 | 268441962 | 3057000 | 1 | 0 | 0 | 0 | 268441962 | — | 4097 | 4402 | 0 | 307 | 307 | 0 |
| top-services | 268441962 | 268441962 | 3057000 | 1 | 0 | 0 | 150 | 0 | — | 5117 | 693 | 42799110 | 1 | 1 | 0 |
| transfer-count | 268441962 | 268441962 | 3057000 | 1 | 0 | 0 | 8 | 0 | — | 8195 | 4098 | 268441962 | 1 | 1 | 0 |
| usage | 1900000 | 1900000 | 0 | 50001 | 0 | 0 | 1400013 | 0 | — | 20 | 50001 | 0 | 1 | 50001 | 0 |

</details>

## Commands

| Job | Invocation |
| --- | --- |
| added | `comm -13 old.keys new.keys` |
| archive | `tar --sort=name -cf bundle.tar reports` |
| compress | `gzip -c events.tsv` |
| compressed | `gzip -dc events.tsv.gz \| wc -l` |
| concatenate | `cat part-1.tsv part-2.tsv part-3.tsv` |
| context | `grep -F -C2 ERROR events.tsv` |
| copy | `cp events.tsv copy.tsv` |
| copy-tree | `cp -R reports snapshot` |
| discover | `find src -type f -name '*.cs' -print0 \| sort -z` |
| distinct | `sort -u requests.txt` |
| equal | `cmp -s old.tsv same.tsv` |
| error-count | `grep -Fc ERROR events.tsv` |
| error-rows | `grep -F ERROR events.tsv` |
| error-sed | `sed -n /ERROR/p events.tsv` |
| error-summary | `grep -F ERROR events.tsv \| cut -f3 \| sort \| uniq -c \| sort -nr \| head -10` |
| extract-selected | `tar -xf input.tar --no-recursion -T selected.txt` |
| join | `join by-service.txt owners.txt` |
| late-change | `cmp -s old.tsv last-edit.tsv` |
| list-tree | `rg --files src \| sort` |
| list-wide | `ls -1 exports` |
| members | `tar -tf input.tar` |
| move | `mv pending.tsv complete.tsv` |
| numeric-sort | `sort -k5,5n events.tsv` |
| paste | `paste services.txt durations.txt` |
| patch | `diff -u -L old -L new old.tsv new.tsv` |
| project | `cut -f3,5 events.tsv` |
| project-count | `cut -f3,5 events.tsv \| wc -l` |
| recent | `tail -n 100 events.tsv` |
| regexp | `grep -Ec 'ERROR\|WARN' events.tsv` |
| rewrite | `sed s/WARN/WARNING/g events.tsv` |
| rg-count | `rg -Fc ERROR events.tsv` |
| rows | `wc -l events.tsv` |
| search-tree | `rg -n -F --sort=path -g '*.cs' TODO src` |
| service-counts | `uniq -c services.sorted` |
| service-sort | `sort services.txt` |
| services | `cut -f3 events.tsv` |
| split | `split -l 10000 events.tsv batch-` |
| top-services | `cut -f3 events.tsv \| sort \| uniq -c \| sort -nr \| head -10` |
| transfer-count | `cat events.tsv \| wc -l` |
| usage | `du -bc --files0-from=paths.nul` |
