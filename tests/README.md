# Replaying command behavior

The library tests replay synthetic files and captured expectations on Linux
and Windows without starting external utilities. The benchmark tests also
include Linux integrations. They require a writable tmpfs at `/dev/shm` and
GNU `tar` and `split` on PATH. The comparison runs with `LC_ALL=C` and
`TZ=UTC`. Other platforms skip these integrations and still test job selection
and storage modes.
See the [build instructions](../README.md#build) for the commands.

## Linux references

The compatibility cases added after 0.2.0 generally use `LC_ALL=C.UTF-8`
and `TZ=UTC`. For the byte-preserving grep fixtures in `GrepBinaryTests`,
use `LC_ALL=C`. In that locale a non-NUL byte outside UTF-8 does not by
itself cause a binary match diagnostic.

The reference versions used for these cases were Bash 5.3.9, GNU coreutils
9.11, findutils 4.10.0, grep 3.12, sed 4.10, diffutils 3.12, gzip 1.14, tar
1.35, glibc iconv 2.42, ripgrep 16, util-linux column 2.42.4, Info-ZIP zip
3.0 and unzip 6.0, file 5.48 and tree 2.3.2. Older fixture sets can specify
their own reference versions.

For a new case, start in a fresh temporary directory. Supply literal arguments
directly to the executable unless the test covers shell syntax. Capture stdout
and stderr as bytes, the exit code and any changes to the directory. Use a
fresh copy for every option order. Check archive entries and contents separately
from timestamps, extra fields and compressor output.

| Case | Linux input and expected result |
| --- | --- |
| `StreamCounterTests` | On `x\nx\n`, `grep -Fc -m1 --max-count=2147483648 x` prints `2\n` and exits 0. Reversing the limits prints `1\n`. |
| `GrepTestsEndToEnd` | `grep -aF x - \| rg -aF x -` passes hex `78 FF 0A 78 EF BF BD 0A` unchanged, with empty stderr and status 0. Redirect the last command with `>&2` to check the other stream. |
| `FindTests` and `LsTests` | Freeze the reference clock at 2026-01-01 00:00 UTC with libfaketime 0.9.11 and `NO_FAKE_STAT=1`. Set file modification times independently. At exactly 60 seconds of age a file matches `-mmin 2` and fails `-mmin +1`. At exactly 15,778,476 seconds it uses the older `ls` timestamp format. |
| `ZipCreationFilterTests` | With only `d/a.txt` present, `zip -rq t.zip d -x 'd/*'` reports nothing to do, exits 12 and leaves no archive. Using `-i missing` instead creates an empty archive and exits 0. |

## Test boundaries

- Use direct command tests for argument order, exact byte output, failures
  and status. Exercise the default registry separately from `SearchTestTools`,
  which configures optional regex providers, binary extensions and a file limit.
- Use `EndToEndHarness` for expansion, redirection, pipelines and child command
  dispatch. Scope results with `await using`. The result owns a host created
  from a tree. The caller retains ownership of a supplied host. For malformed
  UTF-8 inspect `result.Host.StandardOutput.Content` and
  `result.Host.StandardError.Content`.
- Use `TestOperationVisitor` for lookup flags, partial reads, failed writes,
  descriptor ownership and cleanup ordering. Use an explicit memory budget
  for admission and release checks. Trigger cancellation at the operation
  under test and use timeouts only to detect hangs.
- The package smoke test consumes the freshly packed library. The test project
  also uses `Lokad.GZip` as an independent decoder for gzip output.
