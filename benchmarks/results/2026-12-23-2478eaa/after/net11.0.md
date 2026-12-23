# UnixTools on .NET 11.0.0

Measured 2026-12-23 14:04 UTC at `2478eaaab5a79eae34ba7262f8c2d99983322df5`.
NixOS 26.05 (Yarara), SDK 11.0.100, Intel(R) Core(TM) i7-14700KF, CPUs 20-27.
Release, warm registry and Lokad.Bash, PCRE.NET examples, 6 GiB admission, 768 MiB stdout, Linux CLI on tmpfs, LC_ALL=C, TZ=UTC.
Change compares managed elapsed time with `f39ee222ed999d3d271ec5a9e069fe3bde1d91e5`. Positive values indicate more time.

Rows are ordered by extra milliseconds over Linux. The ratio divides managed time by Linux time. Spread shows the interquartile range divided by the median for UnixTools and Linux. An inconclusive row exceeded 15% spread on at least one side. Raw observations retain both attempts.

Allocation includes the host. Peak measures admitted memory. Rates use expanded input bytes, files or archive members. Each timed job has 15 alternating pairs. Native timings include process startup. Flags identify ratios over 3× and allocations over the expanded input size.

## small

| Job | Input MiB | UnixTools ms | Linux ms | Extra ms | Ratio | Alloc MiB | Peak MiB | Rate | Alloc per unit | Spread | Notes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| late-change | 0.125 | 0.278 | 0.421 | -0.143 | 0.659× | 0.136 | 0.127 | 450.238 MiB/s | 95.287 B/row | 2.381% / 9.071% | allocation, change -2.211% |
| context | 0.062 | 0.299 | 0.615 | -0.316 | 0.486× | 0.093 | 0.136 | 208.705 MiB/s | 130.928 B/row | 5.172% / 4.552% | allocation, change uncertain |
| error-sed | 0.062 | 0.202 | 0.527 | -0.325 | 0.383× | 0.106 | 1.096 | 309.331 MiB/s | 149.051 B/row | 7.136% / 11.696% | allocation, change uncertain |
| equal | 0.125 | 0.085 | 0.422 | -0.337 | 0.202× | 0.135 | 0.126 | 1463.718 MiB/s | 95.19 B/row | 5.198% / 4.197% | allocation, change -10.357% |
| regexp | 0.062 | 0.268 | 0.692 | -0.423 | 0.388× | 0.074 | 1.067 | 232.805 MiB/s | 104.611 B/row | 6.836% / 7.045% | allocation, change uncertain |
| error-count | 0.062 | 0.113 | 0.597 | -0.484 | 0.19× | 0.073 | 0.066 | 552.433 MiB/s | 102.627 B/row | 12.861% / 5.664% | allocation, change uncertain |
| error-rows | 0.062 | 0.171 | 0.661 | -0.49 | 0.258× | 0.075 | 0.068 | 366.224 MiB/s | 105.973 B/row | 9.163% / 11.476% | allocation, change uncertain |
| list-wide | 0.001 | 0.225 | 1.019 | -0.794 | 0.22× | 0.151 | 0.117 | 445260.756 files/s | 1583.52 B/file | 3.473% / 10.752% | allocation, change -21.862% |
| split | 0.062 | 0.215 | 1.03 | -0.815 | 0.209× | 0.264 | 0.127 | 290.844 MiB/s | 370.981 B/row | 7.265% / 8.731% | allocation, change -5.536% |
| paste | 0.018 | 0.235 | 1.06 | -0.825 | 0.222× | 0.217 | 0.52 | 78.046 MiB/s | 152.804 B/row | 4.815% / 10.464% | allocation, change uncertain |
| rg-count | 0.062 | 0.162 | 1.013 | -0.852 | 0.16× | 0.141 | 0.087 | 386.353 MiB/s | 198.413 B/row | 10.324% / 4.149% | allocation, change uncertain |
| services | 0.062 | 0.156 | 1.05 | -0.894 | 0.149× | 0.138 | 0.443 | 400.502 MiB/s | 193.426 B/row | 3.838% / 3.587% | allocation, change uncertain |
| join | 0.015 | 0.31 | 1.221 | -0.911 | 0.254× | 0.243 | 0.646 | 49.82 MiB/s | 325.119 B/row | 3.825% / 4.914% | allocation, change uncertain |
| added | 0.012 | 0.198 | 1.111 | -0.913 | 0.178× | 0.2 | 0.377 | 62.841 MiB/s | 144.635 B/row | 5.979% / 7.296% | allocation, change -24.042% |
| recent | 0.062 | 0.122 | 1.054 | -0.932 | 0.115× | 0.203 | 0.189 | 513.339 MiB/s | 284.686 B/row | 8.956% / 8.325% | allocation, change uncertain |
| move | 0.062 | 0.066 | 1.032 | -0.966 | 0.064× | 0.01 | 0.003 | 944.419 MiB/s | 13.619 B/row | 10.346% / 5.011% | change uncertain |
| copy | 0.062 | 0.056 | 1.048 | -0.991 | 0.054× | 0.009 | 0.002 | 1111.625 MiB/s | 12.525 B/row | 12.066% / 4.655% | change uncertain |
| project | 0.062 | 0.185 | 1.196 | -1.011 | 0.154× | 0.143 | 0.448 | 338.242 MiB/s | 200.515 B/row | 7.045% / 8.171% | allocation, change uncertain |
| service-counts | 0.005 | 0.174 | 1.212 | -1.038 | 0.144× | 0.076 | 0.065 | 28.611 MiB/s | 106.241 B/row | 4.474% / 14.305% | allocation, change -11.806% |
| distinct | 0.01 | 0.242 | 1.289 | -1.047 | 0.188× | 0.218 | 0.323 | 41.158 MiB/s | 306.424 B/row | 8.004% / 6.005% | allocation, change -36.848% |
| service-sort | 0.005 | 0.113 | 1.185 | -1.072 | 0.096× | 0.14 | 0.318 | 43.921 MiB/s | 197.19 B/row | 6.019% / 6.986% | allocation, change uncertain |
| rows | 0.062 | 0.059 | 1.139 | -1.079 | 0.052× | 0.069 | 0.063 | 1051.96 MiB/s | 97.351 B/row | 10.408% / 9.996% | allocation, change -1.859% |
| usage | 0.004 | 0.233 | 1.322 | -1.089 | 0.176× | 0.376 | 0.268 | 433104.631 files/s | 3901.386 B/file | 4.655% / 4.553% | allocation, change 0.958% |
| numeric-sort | 0.062 | 0.26 | 1.373 | -1.113 | 0.189× | 0.242 | 0.313 | 240.363 MiB/s | 339.818 B/row | 5.225% / 7.476% | allocation, change uncertain |
| compress | 0.062 | 0.905 | 2.299 | -1.394 | 0.394× | 0.395 | 0.638 | 69.034 MiB/s | 555.78 B/row | 7.49% / 5.28% | allocation, change 4.976% |
| top-services | 0.062 | 0.738 | 2.601 | -1.863 | 0.284× | 0.665 | 0.451 | 84.628 MiB/s | 934.231 B/row | 11.693% / 8.757% | allocation, change -38.163% |
| error-summary | 0.062 | 0.837 | 2.72 | -1.882 | 0.308× | 0.733 | 0.445 | 74.616 MiB/s | 1030.129 B/row | 7.157% / 9.833% | allocation, change -20.213% |
| copy-tree | 0.06 | 0.571 | 2.84 | -2.268 | 0.201× | 0.69 | 0.25 | 175027.895 files/s | 7233.36 B/file | 7.472% / 9.237% | allocation, change uncertain |
| search-tree | 0.004 | 0.507 | 3.012 | -2.505 | 0.168× | 0.711 | 0.227 | 199166.852 files/s | 7379.327 B/file | 14.68% / 11.354% | allocation, change -1.256% |
| rewrite | 0.062 | 0.32 | 0.59 | — | — | 0.339 | 1.314 | 195.489 MiB/s | 477.137 B/row | 28.127% / 11.282% | inconclusive, allocation, change uncertain |
| extract-selected | 0.13 | 0.297 | 0.677 | — | — | 0.319 | 0.262 | 336686.166 members/s | 3340.24 B/member | 30.232% / 21.07% | inconclusive, allocation, change uncertain |
| members | 0.129 | 0.291 | 1.263 | — | — | 0.143 | 0.134 | 343141.46 members/s | 1498.96 B/member | 84.134% / 82.992% | inconclusive, allocation, change uncertain |
| concatenate | 0.062 | 0.226 | 1.199 | — | — | 0.223 | 0.21 | 275.836 MiB/s | 314.027 B/row | 69.882% / 106.641% | inconclusive, allocation, change uncertain |
| archive | 0.06 | 1.26 | 2.239 | — | — | 1.33 | 0.486 | 79381.88 files/s | 13951.28 B/file | 62.32% / 7.517% | inconclusive, allocation, change uncertain |
| compressed | 0.012 | 0.56 | 2.659 | — | — | 0.32 | 0.321 | 111.467 MiB/s | 450.176 B/row | 46.703% / 29.578% | inconclusive, allocation, change uncertain |
| project-count | 0.062 | 0.403 | 2.967 | — | — | 0.267 | 0.456 | 154.872 MiB/s | 375.134 B/row | 26.739% / 11.851% | inconclusive, allocation, change uncertain |
| transfer-count | 0.062 | 0.525 | 3.106 | — | — | 0.254 | 0.133 | 119.036 MiB/s | 356.721 B/row | 12.295% / 19.927% | inconclusive, allocation, change uncertain |
| discover | 0.004 | 1.137 | 3.939 | — | — | 0.709 | 0.308 | 88851.745 files/s | 7362.406 B/file | 86.36% / 55.045% | inconclusive, allocation, change uncertain |
| patch | 0.125 | 0.301 | 3.344 | — | — | 0.306 | 2.877 | 415.485 MiB/s | 214.853 B/row | 57.401% / 35.562% | inconclusive, allocation, change uncertain |
| list-tree | 0.004 | 0.619 | 5.322 | — | — | 0.652 | 0.305 | 163054.446 files/s | 6772.297 B/file | 17.143% / 10.929% | inconclusive, allocation, change uncertain |

<details><summary>Workload sizes and host operations</summary>

Sizes are bytes. Output counts decoded content for gzip and member content for tar. Encoded sizes show UnixTools / Linux. The untimed host pass counts calls and bytes written to pipes.

| Job | Input | Expanded | Rows | Files | Members | Matches | Stdout | File changes | Encoded | Reads | Writes | Pipe bytes | Opens | Metadata | Listings |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| added | 13032 | 13032 | 1448 | 2 | 0 | 0 | 396 | 0 | — | 2 | 1 | 0 | 2 | 2 | 0 |
| archive | 63062 | 63062 | 0 | 100 | 0 | 0 | 0 | 63062 | 187392 / 194560 | 100 | 401 | 0 | 101 | 2 | 101 |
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
| top-services | 65508 | 65508 | 746 | 1 | 0 | 0 | 150 | 0 | — | 41 | 41 | 11554 | 1 | 1 | 0 |
| transfer-count | 65508 | 65508 | 746 | 1 | 0 | 0 | 4 | 0 | — | 2 | 2 | 65508 | 1 | 1 | 0 |
| usage | 3800 | 3800 | 0 | 101 | 0 | 0 | 2811 | 0 | — | 1 | 101 | 0 | 1 | 101 | 0 |

</details>

## medium

| Job | Input MiB | UnixTools ms | Linux ms | Extra ms | Ratio | Alloc MiB | Peak MiB | Rate | Alloc per unit | Spread | Notes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| split | 15.995 | 37.146 | 10.829 | 26.317 | 3.43× | 68.73 | 1.58 | 430.603 MiB/s | 377.322 B/row | 9.305% / 5.893% | slow, allocation, change uncertain |
| archive | 5.135 | 52.003 | 26.285 | 25.718 | 1.978× | 63.61 | 4.159 | 96147.56 files/s | 13340.003 B/file | 11.603% / 3.532% | allocation, change -47.723% |
| join | 3.826 | 52.777 | 34.214 | 18.563 | 1.543× | 25.797 | 16.563 | 72.488 MiB/s | 141.597 B/row | 3.084% / 4.747% | allocation, change -15.537% |
| rewrite | 15.995 | 53.335 | 38.461 | 14.874 | 1.387× | 67.959 | 64.991 | 299.902 MiB/s | 373.092 B/row | 10.129% / 11.448% | allocation, change -27.328% |
| added | 3.182 | 15.423 | 9.177 | 6.245 | 1.681× | 3.518 | 0.626 | 206.338 MiB/s | 9.95 B/row | 4.15% / 6.065% | allocation, change -41.055% |
| context | 15.995 | 7.594 | 4.333 | 3.261 | 1.753× | 3.652 | 2.128 | 2106.275 MiB/s | 20.047 B/row | 12.063% / 14.025% | change -90.008% |
| rg-count | 15.995 | 5.658 | 3.229 | 2.43 | 1.752× | 16.949 | 0.069 | 2826.798 MiB/s | 93.049 B/row | 12.377% / 14.712% | allocation, change uncertain |
| discover | 0.19 | 7.933 | 6.535 | 1.399 | 1.214× | 8.195 | 4.218 | 630372.854 files/s | 1718.344 B/file | 3.46% / 11.898% | allocation, change -28.172% |
| usage | 0.181 | 11.25 | 10.532 | 0.718 | 1.068× | 12.282 | 4.095 | 444521.479 files/s | 2575.143 B/file | 14.923% / 13.676% | allocation, change uncertain |
| paste | 4.7 | 12.958 | 13.619 | -0.662 | 0.951× | 16.151 | 16.436 | 362.722 MiB/s | 44.333 B/row | 6.453% / 12.038% | allocation, change -48.9% |
| error-summary | 15.995 | 5.619 | 6.401 | -0.782 | 0.878× | 2.727 | 0.849 | 2846.771 MiB/s | 14.971 B/row | 11.023% / 6.395% | change -91.976% |
| recent | 15.995 | 0.065 | 1.013 | -0.948 | 0.064× | 0.14 | 0.126 | 246553.439 MiB/s | 0.768 B/row | 11.667% / 5.031% | change uncertain |
| project | 15.995 | 19.104 | 20.086 | -0.982 | 0.951× | 8.142 | 8.376 | 837.25 MiB/s | 44.697 B/row | 5.743% / 1.92% | change -47.914% |
| error-sed | 15.995 | 17.301 | 18.733 | -1.432 | 0.924× | 0.644 | 1.626 | 924.533 MiB/s | 3.534 B/row | 1.843% / 3.207% | change -51.072% |
| move | 15.995 | 0.031 | 1.701 | -1.67 | 0.018× | 0.01 | 0.003 | 514107.011 MiB/s | 0.052 B/row | 7.332% / 4.071% | change -1.426% |
| services | 15.995 | 12.382 | 14.069 | -1.687 | 0.88× | 4.14 | 4.376 | 1291.828 MiB/s | 22.727 B/row | 4.349% / 1.044% | change -51.408% |
| numeric-sort | 15.995 | 67.709 | 69.582 | -1.872 | 0.973× | 96.765 | 103.47 | 236.233 MiB/s | 531.233 B/row | 9.858% / 6.083% | allocation, change -74.139% |
| transfer-count | 15.995 | 3.758 | 6.13 | -2.372 | 0.613× | 0.77 | 0.385 | 4256.596 MiB/s | 4.228 B/row | 7.579% / 4.404% | change 36.982% |
| members | 8.777 | 4.484 | 7.329 | -2.844 | 0.612× | 3.763 | 3.063 | 1115013.659 members/s | 789.245 B/member | 9.917% / 3.879% | change 6.46% |
| project-count | 15.995 | 18.294 | 21.347 | -3.053 | 0.857× | 0.631 | 0.76 | 874.348 MiB/s | 3.463 B/row | 2.883% / 3.468% | change -50.353% |
| extract-selected | 8.784 | 10.502 | 13.857 | -3.355 | 0.758× | 9.383 | 3.126 | 476090.724 members/s | 1967.726 B/member | 5.739% / 3.693% | allocation, change 1.088% |
| rows | 15.995 | 1.388 | 4.889 | -3.501 | 0.284× | 0.069 | 0.063 | 11526.482 MiB/s | 0.38 B/row | 13.88% / 9.415% | change uncertain |
| patch | 31.99 | 56.201 | 60.535 | -4.334 | 0.928× | 64.782 | 174.328 | 569.216 MiB/s | 177.824 B/row | 11.371% / 5.692% | allocation, change uncertain |
| late-change | 31.99 | 3.948 | 8.771 | -4.823 | 0.45× | 0.135 | 0.127 | 8103.599 MiB/s | 0.372 B/row | 13.882% / 9.165% | change -9.878% |
| distinct | 2.55 | 18.128 | 24.045 | -5.917 | 0.754× | 6.666 | 50.251 | 140.673 MiB/s | 36.593 B/row | 5.819% / 3.851% | allocation, change -86.658% |
| equal | 31.99 | 2.223 | 8.69 | -6.467 | 0.256× | 0.135 | 0.126 | 14390.732 MiB/s | 0.372 B/row | 10.341% / 7.512% | change -5.333% |
| search-tree | 0.19 | 13.386 | 23.752 | -10.366 | 0.564× | 19.397 | 3.303 | 373593.701 files/s | 4067.07 B/file | 6.299% / 4.813% | allocation, change -7.235% |
| service-sort | 1.275 | 8.498 | 21.5 | -13.001 | 0.395× | 5.327 | 52.001 | 150.035 MiB/s | 29.247 B/row | 7.186% / 4.447% | allocation, change -92.945% |
| compressed | 3.008 | 17.154 | 33.221 | -16.067 | 0.516× | 1.087 | 0.57 | 932.439 MiB/s | 5.968 B/row | 3.756% / 0.855% | change -2.906% |
| top-services | 15.995 | 17.612 | 43.14 | -25.528 | 0.408× | 2.57 | 48.824 | 908.207 MiB/s | 14.109 B/row | 2.592% / 1.241% | change -89.741% |
| copy-tree | 5.135 | 19.238 | 50.192 | -30.954 | 0.383× | 17.815 | 5.813 | 259902.277 files/s | 3736.014 B/file | 9.806% / 2.016% | allocation, change 2.963% |
| compress | 15.995 | 221.895 | 317.748 | -95.853 | 0.698× | 7.262 | 7.492 | 72.084 MiB/s | 39.87 B/row | 0.693% / 0.764% | change -0.161% |
| regexp | 15.995 | 7.049 | 4.44 | — | — | 0.142 | 1.129 | 2269.025 MiB/s | 0.779 B/row | 9.959% / 19.197% | inconclusive, change uncertain |
| service-counts | 1.275 | 4.34 | 4.387 | — | — | 0.078 | 0.128 | 293.773 MiB/s | 0.426 B/row | 18.069% / 5.979% | inconclusive, change uncertain |
| list-wide | 0.062 | 3.718 | 4.409 | — | — | 4.942 | 2.845 | 1344809.037 files/s | 1036.426 B/file | 77.415% / 43.553% | inconclusive, allocation, change uncertain |
| error-rows | 15.995 | 3.236 | 4.37 | — | — | 0.757 | 0.566 | 4942.369 MiB/s | 4.156 B/row | 17.746% / 17.918% | inconclusive, change uncertain |
| concatenate | 15.995 | 11.283 | 13.146 | — | — | 32.04 | 32.002 | 1417.621 MiB/s | 175.899 B/row | 17.278% / 18.207% | inconclusive, allocation, change uncertain |
| list-tree | 0.19 | 5.744 | 8.456 | — | — | 5.716 | 4.861 | 870700.687 files/s | 1198.571 B/file | 39.911% / 30.444% | inconclusive, allocation, change uncertain |
| error-count | 15.995 | 1.747 | 4.577 | — | — | 0.14 | 0.129 | 9154.474 MiB/s | 0.771 B/row | 17.192% / 19.88% | inconclusive, change uncertain |
| copy | 15.995 | 0.03 | 8.911 | — | — | 0.009 | 0.002 | 541520.25 MiB/s | 0.048 B/row | 29.687% / 5.457% | inconclusive, change uncertain |

<details><summary>Workload sizes and host operations</summary>

Sizes are bytes. Output counts decoded content for gzip and member content for tar. Encoded sizes show UnixTools / Linux. The untimed host pass counts calls and bytes written to pipes.

| Job | Input | Expanded | Rows | Files | Members | Matches | Stdout | File changes | Encoded | Reads | Writes | Pipe bytes | Opens | Metadata | Listings |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| added | 3336876 | 3336876 | 370764 | 2 | 0 | 0 | 101124 | 0 | — | 52 | 2 | 0 | 2 | 2 | 0 |
| archive | 5384664 | 5384664 | 0 | 5000 | 0 | 0 | 0 | 5384664 | 9254912 / 9256960 | 5000 | 15042 | 0 | 5001 | 2 | 101 |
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
| split | 256.006 | 538.296 | 135.34 | 402.956 | 3.977× | 1100.658 | 1.751 | 475.586 MiB/s | 377.535 B/row | 3.622% / 5.075% | slow, allocation, change -2.276% |
| rewrite | 256.006 | 932.263 | 640.17 | 292.093 | 1.456× | 1086.225 | 1023.892 | 274.607 MiB/s | 372.584 B/row | 6.148% / 8.048% | allocation, change -18.959% |
| archive | 51.786 | 501.758 | 248.543 | 253.215 | 2.019× | 556.774 | 27.553 | 99649.612 files/s | 11676.39 B/file | 8.473% / 1.041% | allocation, change -47.68% |
| numeric-sort | 256.006 | 1336.888 | 1095.093 | 241.795 | 1.221× | 1543.466 | 1654.759 | 191.494 MiB/s | 529.422 B/row | 6.516% / 4.689% | allocation, change -77.049% |
| join | 61.224 | 842.674 | 640.195 | 202.48 | 1.316× | 410.881 | 256.543 | 72.654 MiB/s | 140.934 B/row | 2.448% / 7.1% | allocation, change -17.334% |
| added | 50.933 | 242.97 | 132.962 | 110.008 | 1.827× | 55.115 | 4.376 | 209.628 MiB/s | 9.739 B/row | 1.778% / 0.504% | allocation, change -42.847% |
| context | 256.006 | 126.44 | 77.236 | 49.204 | 1.637× | 57.22 | 32.128 | 2024.722 MiB/s | 19.627 B/row | 3.579% / 3.367% | change -89.523% |
| usage | 1.812 | 153.721 | 106.56 | 47.161 | 1.443× | 119.894 | 37.816 | 325270.896 files/s | 2514.315 B/file | 9.859% / 3.42% | allocation, change -1.671% |
| regexp | 256.006 | 120.119 | 75.158 | 44.961 | 1.598× | 1.16 | 1.129 | 2131.272 MiB/s | 0.398 B/row | 0.609% / 1.247% | change -79.637% |
| rg-count | 256.006 | 93.088 | 54.714 | 38.374 | 1.701× | 270.145 | 0.076 | 2750.164 MiB/s | 92.662 B/row | 1.502% / 3.547% | allocation, change -87.241% |
| service-counts | 20.408 | 72.476 | 53.105 | 19.372 | 1.365× | 0.106 | 0.128 | 281.578 MiB/s | 0.037 B/row | 1.978% / 0.503% | change -43.105% |
| transfer-count | 256.006 | 44.868 | 40.54 | 4.329 | 1.107× | 5.877 | 0.385 | 5705.726 MiB/s | 2.016 B/row | 5.415% / 2.585% | change -3.682% |
| paste | 75.224 | 215.251 | 211.599 | 3.652 | 1.017× | 256.358 | 256.396 | 349.472 MiB/s | 43.966 B/row | 7.451% / 7.726% | allocation, change -55.56% |
| error-summary | 256.006 | 77.18 | 78.614 | -1.435 | 0.982× | 36.118 | 8.085 | 3317.015 MiB/s | 12.389 B/row | 2.297% / 1.427% | change -93.211% |
| services | 256.006 | 208.509 | 212.173 | -3.665 | 0.983× | 65.187 | 64.374 | 1227.796 MiB/s | 22.36 B/row | 1.248% / 1.445% | change -51.738% |
| project-count | 256.006 | 285.317 | 289.681 | -4.364 | 0.985× | 2.477 | 0.76 | 897.27 MiB/s | 0.85 B/row | 3.864% / 0.62% | change -53.538% |
| error-rows | 256.006 | 64.023 | 70.167 | -6.143 | 0.912× | 11.017 | 8.066 | 3998.635 MiB/s | 3.779 B/row | 1.307% / 3.359% | change -94.032% |
| error-sed | 256.006 | 277.427 | 287.583 | -10.155 | 0.965× | 9.145 | 9.126 | 922.787 MiB/s | 3.137 B/row | 2.542% / 0.43% | change -52.052% |
| project | 256.006 | 310.968 | 322.038 | -11.07 | 0.966× | 129.218 | 128.372 | 823.255 MiB/s | 44.323 B/row | 5.496% / 11.685% | change -51.136% |
| members | 88.249 | 56.681 | 67.886 | -11.205 | 0.835× | 35.735 | 28.501 | 882137.596 members/s | 749.411 B/member | 3.492% / 1.471% | change -5.873% |
| rows | 256.006 | 34.598 | 55.902 | -21.304 | 0.619× | 0.069 | 0.063 | 7399.451 MiB/s | 0.024 B/row | 7.956% / 2.271% | change -3.748% |
| search-tree | 1.946 | 140.299 | 166.826 | -26.527 | 0.841× | 179.42 | 26.659 | 356388.855 files/s | 3762.626 B/file | 10.753% / 0.85% | allocation, change 1.021% |
| error-count | 256.006 | 44.118 | 71.943 | -27.825 | 0.613× | 1.159 | 0.129 | 5802.721 MiB/s | 0.398 B/row | 1.334% / 2.032% | change -95.885% |
| late-change | 512.012 | 72.167 | 127.174 | -55.008 | 0.567× | 0.135 | 0.127 | 7094.847 MiB/s | 0.023 B/row | 3.476% / 0.968% | change 0.106% |
| equal | 512.012 | 48.916 | 127.673 | -78.757 | 0.383× | 0.135 | 0.126 | 10467.134 MiB/s | 0.023 B/row | 2.16% / 0.634% | change -1.124% |
| service-sort | 20.408 | 152.579 | 290.653 | -138.074 | 0.525× | 84.517 | 830.874 | 133.752 MiB/s | 28.99 B/row | 2.801% / 3.411% | allocation, change -95.305% |
| compressed | 48.134 | 272.156 | 477.035 | -204.879 | 0.571× | 9.373 | 0.57 | 940.659 MiB/s | 3.215 B/row | 1.154% / 0.794% | change 0.262% |
| distinct | 40.815 | 168.64 | 393.334 | -224.694 | 0.429× | 45.06 | 788.376 | 242.027 MiB/s | 15.456 B/row | 1.634% / 12.433% | allocation, change -95.685% |
| top-services | 256.006 | 264.994 | 703.424 | -438.43 | 0.377× | 23.695 | 767.699 | 966.083 MiB/s | 8.127 B/row | 0.957% / 1.679% | change -92.798% |
| patch | 512.012 | 922.882 | 1579.86 | -656.979 | 0.584× | 1036.011 | 2757.689 | 554.797 MiB/s | 177.68 B/row | 8.941% / 2.257% | allocation, change -12.546% |
| extract-selected | 88.325 | 117.631 | 793.055 | -675.424 | 0.148× | 92.667 | 28.817 | 425059.466 members/s | 1943.36 B/member | 2.779% / 0.454% | allocation, change -1.057% |
| compress | 256.006 | 3569.7 | 5055.804 | -1486.105 | 0.706× | 110.864 | 110.903 | 71.716 MiB/s | 38.027 B/row | 0.796% / 1.102% | change 0.239% |
| discover | 1.946 | 73.974 | 29.58 | — | — | 69.35 | 41.247 | 675930.332 files/s | 1454.352 B/file | 24.205% / 2.358% | inconclusive, allocation, change uncertain |
| list-tree | 1.946 | 56.202 | 18.243 | — | — | 40.502 | 43.263 | 889665.848 files/s | 849.377 B/file | 20.513% / 4.171% | inconclusive, allocation, change uncertain |
| concatenate | 256.006 | 192.697 | 180.862 | — | — | 1024.422 | 1024.002 | 1328.545 MiB/s | 351.385 B/row | 35.469% / 5.26% | inconclusive, allocation, change uncertain |
| list-wide | 0.62 | 35.473 | 27.139 | — | — | 41.666 | 27.941 | 1409530.683 files/s | 873.805 B/file | 23.007% / 2.567% | inconclusive, allocation, change uncertain |
| recent | 256.006 | 0.072 | 1.111 | — | — | 0.14 | 0.126 | 3565546.025 MiB/s | 0.048 B/row | 73.189% / 105.167% | inconclusive, change uncertain |
| move | 256.006 | 0.04 | 1.859 | — | — | 0.01 | 0.003 | 6475022.564 MiB/s | 0.003 B/row | 120.534% / 3.432% | inconclusive, change uncertain |
| copy | 256.006 | 0.039 | 118.107 | — | — | 0.009 | 0.002 | 6516225.38 MiB/s | 0.003 B/row | 117.467% / 2.12% | inconclusive, change uncertain |
| copy-tree | 51.786 | 230.718 | 488.718 | — | — | 174.968 | 56.625 | 216715.247 files/s | 3669.355 B/file | 15.889% / 1.135% | inconclusive, allocation, change uncertain |

<details><summary>Workload sizes and host operations</summary>

Sizes are bytes. Output counts decoded content for gzip and member content for tar. Encoded sizes show UnixTools / Linux. The untimed host pass counts calls and bytes written to pipes.

| Job | Input | Expanded | Rows | Files | Members | Matches | Stdout | File changes | Encoded | Reads | Writes | Pipe bytes | Opens | Metadata | Listings |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| added | 53407584 | 53407584 | 5934176 | 2 | 0 | 0 | 1618416 | 0 | — | 816 | 25 | 0 | 2 | 2 | 0 |
| archive | 54301792 | 54301792 | 0 | 50000 | 0 | 0 | 0 | 54301792 | 92587008 / 92590080 | 50000 | 149508 | 0 | 50001 | 2 | 101 |
| compress | 268441962 | 268441962 | 3057000 | 1 | 0 | 0 | 268441962 | 0 | 51307373 / 51127312 | 2049 | 2049 | 0 | 1 | 1 | 0 |
| compressed | 50472026 | 268441962 | 3057000 | 1 | 0 | 0 | 8 | 0 | — | 12325 | 6163 | 268441962 | 1 | 1 | 0 |
| concatenate | 268441962 | 268441962 | 3057000 | 3 | 0 | 0 | 268441962 | 0 | — | 4098 | 4098 | 0 | 3 | 3 | 0 |
| context | 268441962 | 268441962 | 3057000 | 1 | 0 | 29680 | 13148430 | 0 | — | 89041 | 178077 | 0 | 1 | 1 | 0 |
| copy | 268441962 | 268441962 | 3057000 | 1 | 0 | 0 | 0 | 268441962 | — | 0 | 0 | 0 | 0 | 2 | 0 |
| copy-tree | 54301792 | 54301792 | 0 | 50000 | 0 | 0 | 0 | 54301792 | — | 0 | 0 | 0 | 0 | 2 | 101 |
| discover | 2040389 | 2040389 | 0 | 50001 | 0 | 40000 | 1305000 | 0 | — | 397 | 397 | 1305000 | 0 | 1 | 487 |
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
