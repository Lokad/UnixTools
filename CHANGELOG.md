# Changelog

## Unreleased

- `find -exec ... \;` only passes the specified arguments, replacing every
  occurrence of `{}` with the matched path. Scripts that relied on an implicit
  path must now specify `{}`. The batched form requires exactly one final `{}`.
- `find -size` now rounds up to whole units and defaults to 512-byte blocks.
  For exact bytes use `-size Nc`. Check scripts using `-delete` before upgrading.
  The supported suffixes are `b`, `c`, `w`, `k`, `M` and `G`.
- `find` inspects symbolic links by default and with `-P`. Use `-H` to follow
  starting links or `-L` or `-follow` to follow links throughout the walk.
  Missing starting paths now report an error and set a failing exit status.
- A bare `sed -i` clears the suffix selected by an earlier in-place option,
  preserving existing backups.
- `gzip`, `gunzip` and `Gzip.TryParseArguments` reject assigned values on
  flags such as `--best=bad` and `--keep=`. Invalid options exit with status 1.
- `tar` rejects repeated archive names (`-f`) and `unzip` rejects repeated
  destinations (`-d`) before writing, even when both names are identical.
  This also rejects ambiguous `-d` arguments after the ZIP archive name.
- `split` stops before overwriting its input, preserving all earlier chunks.
  It detects aliases when the host supplies file identities.
- Multi-source `cp` and `mv` protect earlier file targets when later sources
  have the same basename. `mv -n` now diagnoses missing sources even if the
  destination already exists. Both commands accept repeated `--no-clobber`.
- `gzip` and `gunzip` refuse to replace an existing destination (status 2),
  remove failed outputs they created and check all members before deleting
  the input. Decompression requires a complete stream with no trailing data,
  including padding. With no operands or an explicit `-`, both tools filter
  standard input to standard output.
- `gzip -t` and `gunzip --test` validate compressed data without creating
  files, removing inputs or printing decoded bytes. `GzipArguments.Test`
  exposes this mode to callers.
- `iconv -o` opens regular inputs before truncating its destination. Missing
  or inaccessible regular inputs and known aliases leave the output intact.
  Live FIFOs open when their turn arrives.
- `iconv` emits the valid prefix before a conversion failure. `-c` drops
  invalid characters silently and exits 1 when anything was discarded.
- `zip` updates existing regular archives through a temporary sibling. It
  keeps unselected members, replaces matches in archive order and appends
  new names. It checks retained members against archive policy and verifies
  their contents before replacement. Recompression may change compressed
  bytes and extra metadata.
- `unzip` validates stored and deflated members consistently on both target
  runtimes. A bad CRC gives status 2 after delivering the decoded bytes to the
  pipe or file. Later selected members are still processed.
- `unzip` and `zipinfo` match patterns against the entire member name. Use
  `dir/*` for descendants and `[*]`, `[?]` or `[[]` for literal wildcards.
  Unmatched patterns give `unzip -t`, `-p` and extraction status 11 while
  preserving successful work. Listings return 11 for an empty selection.
- `zip` accepts `-0` through `-9` and repeated quiet, recursion and path flags.
  `unzip -n` skips existing files using exclusive creation. `unzip -tq` prints a
  success summary and `-tqq` suppresses it.
- `du` accepts repeated flags, `--all`, `--summarize`, `--apparent-size` and `-0`
  / `--null`. The last unit wins. Decimal and binary formats now round up using
  invariant `1.5k` and `1.5K` notation. `du -c` includes a subtotal after a
  missing operand. Conflicting summary options fail before traversal.
- A default `OperationError` now supplies an LF-terminated fallback.
  `FileMetadata` rejects negative lengths and `FileIdentity` rejects null scope
  and key values at construction.
- `ShellPath.TryChild`, `ShellPath.Child` and the `ResolvedPath` child helpers
  now accept one segment. Use `ShellPath.TryDescendant` for nested relative
  paths. Traversals skip dot entries, report unrepresentable names and protect
  parents from deletion after incomplete walks.
- `du` counts known file identities once, leaves unidentified files independent
  and applies the last of `-H`, `-L` and `-P` when traversing links.
- `chmod +x` validates distinct traversal spellings independently. `mkdir`
  accepts repeated `-p` and `--parents` and validates the final `-m` / `--mode`
  before creation. The host still controls permissions.
- `rm` accepts `-d` / `--dir`, `--recursive` and repeated force flags. `-f`
  ignores a missing operand or an operand blocked by a non-directory. `rmdir -p`
  removes empty parents written in the operand, stopping at the first failure.
- `cp` and `mv` support `-t` / `--target-directory` and `-T` /
  `--no-target-directory`. Conflicting or repeated target directories fail before
  transfer.
- `cat` accepts the GNU long formatting options and repeated flags. It numbers
  physical lines across operands in six columns, gives `-b` precedence, and marks
  only real LF boundaries. Formatted output now uses bounded byte buffers even
  for unterminated lines.
- Repeated switches work in `wc`, `cut`, `paste`, `nl`, `column`, `seq`, `tee`,
  `tree`, `stat`, `cmp`, `comm` and `diff`. Added long count selectors for `wc`
  and `uniq`, plus `cmp --quiet`.
- `cut` requires exactly one selection, checks every input delimiter and exits 1
  on invalid syntax. An empty delimiter denotes NUL. Normal EOF now terminates
  the last emitted record. `cut --help`, `cut --version` and `sort --help`
  propagate failed writes.
- `wc` counts valid UTF-8 scalars, recognizes additional word separators, prints character
  counts before bytes and sizes fields from input lengths. Added `-L` and `--total` modes.
- `wc --files0-from` reads NUL-delimited input names, including streaming lists and
  names beginning with a dash. Invalid names retain their list positions in diagnostics.
- `uniq` now accepts one input and an optional output file, rejects extra operands, pads
  `-c` counts to seven columns and supports NUL-delimited records with `-z`.
- `uniq` can skip fields or characters, limit comparison width and stream every record in
  selected groups with `-D`, `--all-repeated` and `--group`. An output alias receives the
  filtered input snapshot.
- `paste -s` opens and closes one input at a time, retaining successful rows around
  failed operands and stopping on output closure. Added `-z` in both modes and further
  delimiter escapes.
- `comm` supports `--total`, `--output-delimiter`, `-z` and explicit input order checking.
  Automatic checks begin after the first unpaired record. A repeated stdin operand uses
  one borrowed stream and reports failure after consuming its records.
- `join` checks repeated key and separator options for agreement and accepts `-j`, `-v`,
  `-e`, `--header`, `-o auto` and `-z`. Unpaired-only output skips duplicate match groups
  without retaining their cross product.
- `join` checks the selected key, skips headers in order comparisons and accepts `-i`,
  `--check-order` and `--nocheck-order`. Strict checks admit both matching groups against
  the memory budget before publishing a pair.
- Registered `echo` consumes consecutive Bash option groups and interprets byte, octal,
  hexadecimal and Unicode escapes under `-e`, including early termination by `\c`. The
  `Lokad.Bash` 0.1.0 builtin is separate.
- `expr length` counts UTF-8 characters in literals and parenthesized results, preserving
  leading zeroes, malformed bytes and the distinction between empty and nonempty strings.
- `seq` accepts `-s` / `--separator` and `-f` / `--format` on signed integer ranges.
  The format must contain one floating-point conversion, and `%%` prints a percent sign.
- `fold` supports `-b`, `-c`, `-s` and numeric widths. Column mode resets at carriage
  returns. Word wrapping retains only the undecided suffix across input reads.
- `head` and `tail` share scaled counts, NUL records, ordered header modes and long options.
  Negative `head` limits omit a suffix. `tail` borrows `-`, separates successful headers and
  keeps the start origin across repeated counts. `split` rejects invalid lowercase units.
- `stat` inspects the final link by default and follows it with `-L`. The last explicit
  format wins over terse mode. Known empty files and invalid cache hints are distinguished.
- `date` uses the last expression, file or reference of the chosen source kind and the last
  format option. Mixing source kinds or adding `+FORMAT` to a preset still fails.
- `basename` accepts multiple names with `-a` or `-s` and rejects extra operands without
  those switches. Both `basename` and `dirname` accept `--` and `-z` on raw path bytes.
- `nl` pads negative numbers after the sign and counts past 32-bit boundaries. `column`
  skips blank rows unless `-L` is set and releases reader storage between inputs.
- `file -` samples borrowed stdin. `-b` omits names, `-h` and `-L` select link handling.
  A confirmed missing path now gets a description on stdout and succeeds by default, as in
  file 5.48. Use `-E` to fail on missing paths. Other host failures still use stderr.
- Registered `printf` reports status 1 on numeric range errors and keeps producing the
  saturated value and subsequent fields. Parsing huge integers now uses bounded arithmetic.
- `xargs -a` reads an argument file and leaves stdin available to children. `-E` marks the
  end of ordinary input. Embedded NULs truncate individual arguments with a warning in
  quoted mode. Use `-0` to separate literal items.
- `xargs` groups logical lines with `-L`, accepts explicit serial dispatch (`-P1`), limits
  command bytes with `-s`, enforces requested groups with `-x` and traces launches with `-t`.
  Host argument limits still apply independently.
- `tee` accepts `-p` and each GNU `--output-error` mode. Explicit `warn` and `exit` treat
  downstream closure as a broken pipe. The host default continues writing to other outputs.
- `cmp` supports independent byte skips, bounded comparisons, implicit stdin and `-b` byte
  display. Repeated skips take the maximum on each side and repeated limits take the minimum.
- `diff` recognizes binary inputs, accepts `-a`, `-s`, `-i`, `-B` and `--unified=N`, and
  keeps the largest requested context across repeated options.
- `sdiff` matches tab-aligned column widths and empty gutters, accepts `-s`, `-w`, `-t` and
  `-a`, and shares binary input handling with `diff`.
- `sort` now rejects incompatible modes per effective key. Version ordering handles `~`,
  file extensions, hidden names and equivalent digit runs such as `1` and `01`.
- `sort -s` preserves equal keys. Key endpoints accept byte positions and independent `b`
  modifiers. Sort scans fields in one pass, caches decimal keys under the memory budget and
  checks cancellation during comparisons.
- `sort` accepts explicit stdin, `-c`, `-C`, `--check` and `-o`. Disorder returns 1 and
  I/O errors return 2. Named output waits for successful reads, closes and output buffer
  admission. Standard output retains available records after partial reads.
- `sort --files0-from` reads NUL-delimited input names, rejecting empty and malformed
  entries before opening any output.
- `sort -m` merges presorted streams, applying the same key, stability and uniqueness rules.
  Named output is staged under the host budget so it can safely replace an input.
- Honor cancellation before a zero-match limit in grep and rg, and check
  cancellation while validating rg patterns and determining smart case.
- Preserve interleaved grep -e and -f values and split inline patterns at LF,
  including trailing empty patterns. Short grep options keep a leading equals
  sign in their attached value. Both grep and rg accept -f - for borrowed
  standard input.
- Grep now supports -L, -G, --silent, --label, --no-ignore-case, and explicit
  stdin operands. It names stdin `(standard input)`. A later quiet match
  overrides earlier file errors. Read failures accompanying the match still
  report status 2.
- Grep applies ordered --include, --exclude and --exclude-from rules, supports -d
  directory modes, and searches the current directory when recursive mode has no
  operands. Validate each context and match count before search.
- Grep supports -z record boundaries, -b byte offsets and custom context
  separators. Regex -bo requires the provider to return slices of the input
  record. The example provider does so.
- Grep detects NULs within input windows, accepts all --binary-files modes and
  suppresses malformed UTF-8 output outside text mode. Use -a for raw output.
- Share fixed-string automaton construction between grep and rg, with separate
  match priorities. Check cancellation while compiling fixed grep patterns and
  scanning long records.
- Grep fixed-string searches recognize UTF-8 letters for -w and use uppercase
  equivalents for -i. Byte offsets and matched text refer to the original input.
- Resolve repeated rg switches and output modes in order, validate individual
  size and count options, and reject multiple uses of stdin before reading. Added
  --count-matches, --no-hidden and --no-text. A listing option after --json now
  emits ordinary filenames.
- Omit the rg filename prefix for a single explicit file, including counts and
  binary summaries. Use -H to force a prefix. Directory searches and multiple
  operands still include filenames by default.
- Support rg --files-without-match and --include-zero, and honor
  --no-include-zero. Report missing paths and empty listings in --files. Apply
  --max-filesize to discovered files and omit ./ from implicit paths.
- Honor rg -x and --line-regexp across fixed, regex and multiline searches.
  Resolve -x and -w in argument order and check each --max-columns value.
- Print rg -b offsets and --column positions in bytes, including -o matches,
  context and multiline output.
- Make ByteGlobPattern own its validated tables. Existing array getters now
  return copies. TokenSpan, RangeSpan and SegmentSpan expose read-only views.
- Use compiled byte globs for rg, with --iglob and --glob-case-insensitive. Match
  ? against one byte and apply the --iglob group last.
- Support rg -d / --max-depth and --sort=path or --sortr=path. Limit directory
  visits before listing children, and order siblings by UTF-8 bytes within each
  operand.
- Diagnose incomplete gzip members in rg -z when a search reads through the end.
  Preserve previously emitted matches.
- Add rg --null-data with decoded NUL records, including counts, context,
  multiline searches and borrowed stdin. Keep --null filename termination
  independent.
- Detect NUL bytes in decoded rg input windows. Skip binary content discovered in
  directories, summarize explicit or --binary matches, and retain raw records
  with -a.
- Give the original rg JSON schema an explicit --json-flat option and allow
  --no-json to restore text output.
- Change rg --json to emit begin, match, context, end and summary events. Report
  byte offsets, submatches and statistics, with Base64 for malformed UTF-8. Use
  --json-flat for the original schema.
- Read bounded .rgignore, .ignore and .gitignore files under rg search roots.
  Honor --no-ignore, -u and explicit glob precedence.
- Follow encountered symbolic links with `grep -R` and `rg -L`. Stop at ancestor loops while
  allowing independent paths to the same directory.
- Delay sed regex range endpoints until after the opening record, except for `0,/re/`.
  Support periodic addresses, relative endpoints and printing the current record number with `=`.
- Count sed substitution occurrences per pattern space and support a numeric flag with `g`.
  Skip an empty match immediately after a nonempty one.
- Make the sample PCRE.NET provider choose a longest alternative at the first matching
  position and return its numbered captures. Equal-length ties keep PCRE order.
- Support `sed -s`, `-z`, their long forms and `-` for borrowed input or a script.
  In-place edits still treat `-` as a filename.
- Support sed hold space with `h`, `H`, `g`, `G` and `x`, and clear pattern space with `z`.
  Hold space shares the host memory budget and resets between separate inputs.
- Report sed status 2 when an input cannot be opened, including when a later input
  issues a quit command. Return 4 for in-place editing without input operands.
- Match and print find paths using the caller's spelling. The implicit starting point
  displays as `.` and wildcard predicates include dotfiles.
- `find -printf` now writes only the requested bytes. Add `\n` to formats used as lines.
  Parse directives once, preserve octal bytes and use GNU fractional seconds for timestamps.
- Add `find -depth`, `-true`, `-false`, `-wholename`, `-iwholename` and comma-separated
  types. Apply negation to groups and reject assignments on flags before performing actions.
- Add find access predicates, `-newer` and `-samefile`. A missing identity for `-samefile`
  is an error, including when the test is negated.
- Stream NUL-delimited starting points with `find -files0-from`. In a list, `-` names
  a literal file. A failed read cannot turn an incomplete name into a starting point.
- Match `find` filename predicates by UTF-8 character, including backslash escapes,
  case-insensitive ranges and POSIX character classes.
- `tree` now prints branches, operand spellings and totals. Missing paths are reported on
  stdout with status 2. Add `-i`, `--noreport`, `-s`, `-N`, repeated `-P` file filters and
  path patterns in `-I` and `-P`. Handle attached depth values and reject invalid levels.
- `ls` honors the last sort and visibility options, repeats flags, validates color modes,
  prints `.` and `..` with `-a`, and accepts `-I`, `-p`, `-F`, `-v`, `-X`, `-U`, `-N`,
  `--zero`, `--group-directories-first` and long aliases. `ls -lh` and `du -h` now share
  rounding. Missing metadata no longer supplies execute permission.
- Batch and sort explicit `ls` operands. Print file operands before directory listings,
  reserve memory for sorting and return status 2 for missing paths. Preserve repeated
  operand spellings and report failures in input order.
- `ls -H` follows operand links and `-L` also follows entries when needed for display or
  traversal. Check identities along the current branch, retaining repeated sibling visits.
  The default opens directory links at operands except with `-d`, `-l` or `-F`.
- `du --exclude` filters before lookup and size batching. `-S` shows each directory's own
  files while retaining the complete grand total. `-l` counts repeated aliases without
  disabling cycle checks under `-L`.
- Report `mkdir -v` creations and `rm -v` removals. `rmdir -v` announces attempts and
  `--ignore-fail-on-non-empty` suppresses only a confirmed nonempty directory. Terminal
  verbose output stops further mutations.
- `cp -r` rejects links it cannot preserve, including links found in a directory listing.
  Recursive reads and copies keep the host's final-link check through the transfer.
- `cp -v` and `mv -v` report completed transfers, including new recursive directories
  and `cp --parents` prefixes. Skips and failures produce no success messages.
- Support `cp` and `mv` update modes and force precedence. New destinations use exclusive
  creation under `-u`. Existing targets use a non-atomic timestamp comparison. Force uses
  host replacement and never separately unlinks the destination after a failed transfer.
- `split -t` and `--separator` accept a single ASCII byte or `\0`. Add `-x` and
  `--hex-suffixes` with lowercase hexadecimal counting and automatic width growth.
- Added `split -C` and `--line-bytes` with byte limits that prefer complete records,
  retaining only the pending record fragment across reads.
- `split -n` supports byte and whole-record partitions, stdout selection and `-e`.
  Unknown input lengths use budgeted storage. Known sizes stream directly.
- `split -n r/N` distributes records round-robin, with `r/K/N` streaming a single
  selection to stdout. Named output descriptors close even after interruption.
- `tar` reports missing member requests with status 2 after listing or extracting
  matching entries. Selection respects request order and literal path spelling.
- `tar` detects gzip in named archives, replays short reads and validates gzip
  trailers after a full read. Compressed stdin requires `-z`. Zero-byte input fails.
- Accepted traditional `tar` option words with ordered arguments, including `tf`
  and `czf`.
- `tar -tt` and `-tv` show stored permissions, owner and group, size and UTC
  modification time. Verbose creation keeps reports separate from archive bytes.
- `tar` keeps repeated operands and overlapping trees in archive order. Repetitions
  carry complete payloads because the host cannot recreate hard links. Input discovery
  failures return 2 after storing reachable members.
- `tar -T` honors argument order in create, list and extract modes, with
  `--null` and `--no-null` selecting the terminator for following literal lists.
  Repeated named lists report 2. Stdin conflicts fail before opening files.
- `unzip -n` no longer treats a publication failure as an existing destination.
- `tar -xO` streams regular files in archive order. Extraction supports
  `--strip-components`, `--keep-old-files` and `--skip-old-files`, validates
  original paths before stripping and atomically claims protected destinations.
- `tar -C` applies cumulative directory changes to subsequent operands without
  changing the caller’s working directory. File lists and archive names retain
  their original base.
- `tar --exclude` filters member paths and prunes excluded directories.
  `--no-recursion` and `--recursion` apply to following operands.
- `unzip -j` extracts by basename after validating the stored path. `-C` matches
  ZIP member patterns without case sensitivity.
- `unzip -x` now excludes whole-name patterns from extraction, testing, piping
  and listing. Empty selections return 11 and unused exclusions produce warnings
  outside listing mode.
- `zip -i` and `-x` accept repeated patterns and `@FILE` lists. Filters apply before
  flattening, policy checks and file reads. Updates preserve unselected members.
- `gzip` and `gunzip` require a regular file for named output. Stream modes still
  follow links and can read FIFOs.
- `grep` tracks record numbers, byte offsets and match counts in 64 bits. `-m` accepts
  large decimal counts and treats negative nonzero values as unlimited.
- `find` and `ls` take a single time reading per invocation. `find -mmin 1` now
  selects the first minute of age. `ls` uses GNU recent timestamp boundaries.

## 0.2.0

- **Search.** `UnixToolRegistry.All` now includes `grep` and `rg`. Fixed-string
  searches (`-F`) and `rg --files` work out of the box. For regular expressions,
  supply an `IUnixSearchRegexEngine`. The package includes optional PCRE.NET
  provider sources under `regex/`.
- **Search options.** Use `WithSearchBinaryExtensions` to classify files by
  extension and `WithRgMaxSearchFiles` to cap the number of files searched by
  `rg`. Both policies are off by default. The limit excludes standard input,
  pattern files and `rg --files`.
- **FIFO inputs.** Hosts can implement `IShellHost.OpenFifoAsync` to open an
  explicit FIFO operand as a live stream. Recursive searches skip FIFOs.
- **Incomplete directory listings.** Hosts can return known children with an
  enumeration error using `DirectoryListingResult.Incomplete`. Searches can
  report known matches alongside the error. Recursive copy and deletion stop
  at the affected directory, and `find -empty` requires a complete listing to
  establish emptiness.

### Upgrading from 0.1.0

- The minimum `Lokad.Cli` version increases from 1.1.0 to 2.0.1.
- Existing hosts can keep the default FIFO rejection and continue returning
  complete listings or failures. Hosts opting into live input should report
  `FileSnapshotResult.NotFile(FilePathKind.Fifo)` during capture.
- `WithRegexEngine` still configures `sed` and `nl`. Configure search separately
  with `WithSearchRegexEngine`.

## 0.1.0

Initial release for .NET 10 and .NET 11 with 49 Unix-style commands,
host-controlled I/O and a shared memory budget.
