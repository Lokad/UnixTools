# Changelog

## Unreleased

### Upgrading from 0.2.0

- The library depends on `Lokad.GZip` 0.1.0 for gzip member decoding. Compression still uses .NET. The `IShellHost` contract is unchanged.
- `gunzip` checks headers before overwrite decisions. Fatal member errors stop later operands. Forced stdout preserves non-member suffixes.
- `iconv -o` can create a new destination containing the successful inputs around a missing file. For existing outputs with more than 32 named inputs, staging consumes host memory until replacement.
- `tar` escapes listing names, supports `--quoting-style`, `--numeric-owner` and `--utc`, and reports an unavailable `-T` file with status 2 before replacing an archive.
- More commands accept unique GNU long option prefixes. Check scripts that relied on rejection of abbreviations. `ls` also accepts unambiguous value prefixes and `du` accepts `-Bh` and `-Bs`.
- `rg -p` enables color, headings and line numbers in option order. `rg -j` and `sort --parallel` accept worker limits and execution remains serial. `chmod -f +x` suppresses file diagnostics and still validates without changing permissions.
- `cat`, `head`, `nl`, `tail`, `tee`, `uniq` and `wc` now provide local help. `stat` prints `?` for unknown directives. `tree --metafirst` prints metadata before the branch.

- `tar` accepts `-r` / `--append`, `-u` / `--update` and `--delete` for named, uncompressed archives. These operations can replace the archive. Failed or incomplete rewrites discard their temporary file. `--delete` leaves the original intact if any requested member is missing.

- `unzip -B` enables replacement with a backup even with `-n`. `-Bo` can replace an earlier backup. `--B` cancels backup mode.

- `tar --backup[=CONTROL]` and `--suffix=TEXT` can now replace existing regular files during extraction, including with keep or skip flags. The default control is `existing`. An occupied recovery path blocks replacement.

- `tar` accepts `--full-time`, `-m` / `--touch`, `--no-same-owner` and `--no-same-permissions`. `unzip` accepts `-D` / `-DD` and `-b`. File creation still uses host metadata defaults.

- `rm` accepts `-i`, `-I` and `--interactive[=WHEN]`. `-I` removes up to three nonrecursive operands without asking. `--interactive=never` disables prompts.

- `cp` and `mv` now accept `-i` and `--interactive`. These invocations can wait for input and replace files on confirmation. `mv -if` replaces without prompting.

- `rg --color=always` and `--color=ansi` highlight matches, replacements and prefixes. JSON stays unstyled.

- `grep --color=always` and `--colour=always` now emit ANSI highlighting on pipes. Bare color flags also force color. The last choice applies.

- `column --tree`, `--tree-id` and `--tree-parent` now order table rows and render branches or nested JSON children.

- `diff --from-file` and `--to-file` accept multiple comparisons per command. A repeated regular file is captured once.

- `diff` supports bounded per-line formats, including unmodified line endings with `%L`. Conflicting formats and unsupported directives return status 2.

- `file` checks bounded JSON, table structure, XML and HTML markup and the PNG header before assigning these descriptions and MIME types. Misleading extensions and truncated data may receive different classifications.

- `gzip -N` and `gunzip -N` now opt into original header names and timestamps. Extraction can create a different sibling. A header redirect cannot replace an occupied name. The default continues to omit and ignore stored metadata.

- `unzip` recognizes pre-archive `-x`, `--o` and `--n`. Repeating `-o` twice and undoing it once still permits replacement. Member patterns cannot change this policy.

- `zip -l` and `-ll` now perform text conversion on incoming files and stdin. They may change member bytes. The last conversion applies.

- `zip` now stores common archive suffixes without deflation by default. Override with `-n LIST` or disable with `-n :`. `-X` explicitly selects the existing omission of optional extra fields.

- `tar` accepts `-H`, `--format` (ustar, posix, pax), `--posix`, `--mtime` and `--ignore-failed-read`. The last option lets creation succeed with inaccessible inputs omitted and diagnosed.

- `tar --keep-newer-files` now compares member and host modification times before extraction. It conflicts with `-k` and `--skip-old-files`.

- `tar -i` and `--ignore-zeros` continue across aligned zero records when listing or extracting concatenated archives.

- `tar` honors `--[no-]anchored` and `--[no-]wildcards-match-slash` for subsequent patterns. During creation an unused trailing match switch reports status 2 after writing the archive.

- A vanished entry in `find` now causes a diagnostic when metadata is required. `-ignore_readdir_race` skips vanished entries and treats deletion of an already vanished entry as success. `-noignore_readdir_race` restores diagnostics.

- `find` supports `-anewer`, `-cnewer`, `-newerXY` for access, change and modification times, and matching date predicates and output fields. An unavailable timestamp cannot satisfy a test or its negation.

- `ls -u`, `-c` and `--time` select access, change or modification times. An explicit selection adds timestamps to long listings and selects time order for short listings without another sort.

- `tree --gitignore` applies bounded ignore files within visited directories to text and JSON listings.

- Recursive `rg` now applies `.git/info/exclude` under visited repositories, below `.gitignore` in precedence. Use `--no-ignore-exclude` for the previous behavior. `--no-ignore-messages` silences missing explicit ignore file warnings independently of ordinary input errors.

- `ls --hyperlink=never` or `auto`, `tree -n` and `rg --no-ignore-global` explicitly select existing pipe and host defaults.

- `column -m` and `--table-maxout` pad table output to the selected width. `--color` accepts auto, never and always for unstyled cells.

- `diff -p` and `--show-c-function` add C function headings. They combine with `-F` patterns and respect explicit output styles.

- `split -N` now selects a line count. The last historical count wins. Combining it with `-l`, `-b`, `-C` or `-n` fails before output creation.

- A leading `tail +N`, `+Nl`, `+Nc` or `+Nb` selects a starting position in the single-input form. Use `--` before filenames resembling these options.

- `cmp --print-chars` is accepted as an alias of `--print-bytes`.

- `sed` file writes share a stream only for identical filename spellings. Writing to both `out` and `./out` can now overwrite bytes, as in GNU sed. Use identical spellings to concatenate writes.

- `date` and `find -newermt` now read a signed number immediately after a clock as an offset, including before relative units. Use explicit `UTC` before a signed relative count to preserve the previous interpretation. Fixed US abbreviations, GMT and military letters are accepted on ISO timestamps.

- `sort +POS1 [-POS2]` now selects a key. Prefix key-like file operands with
  `./` or place them after `--`. This affects the inputs to `sort -o`.

- A directory encountered during a normal `sed` read now stops further output
  and edits with status 4. A missing input still allows later edits.

- `uniq +N` now skips characters like `-s N`. Use `--` before filenames
  such as `+1` to keep them literal, including output paths.

- After the archive operand, `unzip` and `zipinfo` treat `--` as a member pattern.
  Use `[-]x` to match `-x`. A trailing `--` no longer selects the entire archive.
  In `unzip` a destination after `-x` terminates the exclusions.
- `file -z` and `-Z` inspect bounded gzip and zlib samples. `-Z` always
  suppresses the wrapper description, including after another `-z`.
  Gzip descriptions include available header and size details. The first
  `-f` fixes both compression and MIME settings for the command. Labels
  can still change between lists.
- `seq` accepts hexadecimal integers and `printf` accepts binary integers.
- `date` and `find -newermt` accept English month names and slash-separated dates.
- `gzip` and `gunzip` accept `-r` and `--recursive` for physical directory traversal.
- `gzip -f` and `gunzip -f` support staged replacement and forced stream decoding.
- `zip -du` and `--display-usize` now select size reporting and can
  write archives. `-du` adds or replaces entries. `-d -u` remains invalid.
- `zip -dd` is now a progress option. Previously rejected commands can
  write archives. `-dd` alone adds or replaces entries, `-ddd` deletes
  them and `-d -d` remains an error.
- `unzip -u` and `-f` select entries by destination age. Overwriting still requires `-o`.
- `unzip` supports automatic and forced name and text conversion with `-L`, `-LL`, `-a` and `-aa`.
- `diff -F RE` labels unified and traditional context hunks using the optional regex provider.
- `diff --suppress-blank-empty` omits spaces and tabs before empty lines.
- `diff` compares directories and supports `-r`, `-x` and `-X`.
- `diff` emits RCS and ed scripts and conditional merges with `-D NAME`.
- `column -E LIST` fits wide tables while preserving the full text of long cells.
- `column -S N` and `--use-spaces=N` select space padding for non-table output.
- `column -K` reads the first row as headings. Repeated `-C` defines
  successive columns, including alignment and visibility. `-T` truncates
  and `-W` wraps selected columns. Alignment now uses Unicode display cells,
  changing padding for combining characters, wide glyphs and controls.
- `tree` supports case-insensitive patterns, files-first ordering, ASCII
  branches, quoted names, type indicators, modification times and a
  per-directory `--filelimit`. `--fromfile` displays a hierarchy from path lists.
- `ls` supports comma and column layouts, explicit widths and tab stops,
  sorting by displayed width and GNU name quoting styles.
- `rg --no-ignore-parent` accepts the existing search-root boundary explicitly.
- `rg -U` accepts `--multiline-dotall` and its negation. Search providers
  receive this setting through `RgRegexOptions.MultilineDotall`. Update
  the optional PCRE.NET provider sources when upgrading.
- `rg --vimgrep` prints a location and line for each occurrence.
- `rg --max-bytes N` limits each input before decoding. Explicit `-E utf-8`
  replaces malformed sequences, while auto mode preserves the original bytes.
- `zip out.zip -` now creates or updates a member from stdin. Spell the
  literal file `./-` to keep reading it from the host. `-@` consumes the
  list first, so a selected `-` member is empty. Listed names precede
  explicit operands in the archive.
- `tar` creation honors `--exclude-tag`, `--exclude-tag-under` and
  `--exclude-tag-all` before descending into marked directories.
- `tar` accepts `-a`, `--no-auto-compress`, `--add-file`,
  `--verbatim-files-from`, `--exclude-backups` and `--exclude-vcs`.
  Creation with these switches can now replace a named archive. Automatic
  compression supports gzip and rejects recognized unsupported codecs.
- `file` supports `-i`, `--mime`, `--mime-type` and `--mime-encoding`
  from its bounded sample. It also recognizes the ustar signature.
- `find -printf` and `-fprintf` support field widths, alignment, precision
  and `%Y` target kinds. A host lookup failure with no specific cause
  yields `?` and a warning.
- `diff` and `sdiff` support `--tabsize` for comparison, expansion and layout.
  `diff` accepts `-T`, `--normal` and `--color=never/auto`. `-E` accounts
  for Unicode display widths before a tab.
- `mv --no-copy` accepts the existing rename-only behavior. `cp` and `mv`
  can now replace destinations when given abbreviated `--update` or `--backup`
  values. In particular, `--update=a` allows replacement and `--backup=no`
  disables backups. Ambiguous values such as `--backup=n` fail before changes.
- `rg --stats` appends search counters and timings. `--no-stats` turns
  off the text report. `-q --stats` keeps searching after the first match.
- `rg` accepts `--unrestricted`, local ignore-file case switches, `--messages`,
  `--no-config`, `--color=never/auto` and `--engine=default/pcre2`.
- `rg` accepts `-G` / `--glob-not` and expands brace alternatives in `-g` and
  `--iglob`. Escape literal braces with a backslash. Malformed patterns fail
  before directory traversal.
- `grep -y` now works like `-i`, including when repeated with `--no-ignore-case`.
- `column` displays bad UTF-8 bytes as `\xhh` and continues reading. An
  underlying read failure still reports an error.
- Invalid options now return 1 in `cp`, `mv`, `rm`, `mkdir`, `rmdir`, `du`,
  `sed` and `find`. Option parsing errors in `tar` and `iconv` return 64.
- `diff -u` and `diff -c` append available UTC timestamps to unlabelled
  file headers. Use two `-L` options for timestamp-free output.
- Attached short options now keep their leading `=` in `cut`, `seq`, `column`,
  `paste`, `join`, `nl`, `stat`, `ls`, `du`, `date`, `fold`, `uniq` and `sdiff`.
  Use `cut -d= -f2` to select the second equals-separated field. For numeric
  values use `diff -U1` or `--unified=1`. `diff -U=1` now fails with status 2.
- Review `zip -j` exclusions before creating or updating archives. The last
  component of each pattern now matches the complete source path, as in
  Info-ZIP. `-x dir/x.txt` can include a previously excluded `dir/x.txt`.
  `-x dir/*` now excludes every file.
- `file -f` continues to later lists after an open failure and skips positional files.
- Separate `tree` output and pattern arguments from their options. Use
  `tree -o report d`. Letters following `-o`, `-I` or `-P` in a group are
  flags. Depths such as `-L1` still work.
- Check paths in `iconv -o`, `tar -f`, `-C`, `-T`, `-X` and `unzip -d`.
  A directly attached `=` now belongs to the path. Separate the value
  with a space to avoid changing which file is read or overwritten.
  `split -l=1` now fails without writing files. Use `-l1` or `--lines=1`.

- On an unmatched quote, `xargs -L` and `xargs -x` discard the unfinished
  batch. Completed batches still run. Use `-0` for NUL-delimited paths.
- `sed -i` publishes each completed edit by renaming a closed sibling. Editing
  a symbolic link replaces the link entry and leaves its target intact.
  Backup suffixes now expand every `*` to the input name. A lone `*` disables
  backups. Quote templates such as `-i'*.bak'` to prevent shell expansion.
- `sed` script syntax errors now return 1. Substitutions interpret byte
  escapes and case controls. Addresses and patterns now decode character
  escapes too. For example, `\t` matches a tab. Check in-place scripts
  before running them. Double a backslash for a literal backslash.
  An empty pattern now reuses the last expression evaluated and fails
  if none is available. The sample provider supports `s///i`, `/pattern/I`,
  GNU word and space escapes, `s///m` and `/pattern/M` through the optional
  `IUnixSedRegexEngine` interface. Existing providers continue to work.
- `rg` adds ordered type filters, custom types, explicit ignore files and
  modification-time sorting. `-r` supports literal text and the whole match.
  Capture references beyond `$0` are rejected. `-M` reports replacement counts
  for omitted lines. `--sortr=path` also sorts explicit search roots.
- `rg` adds CRLF, trimming, headings, custom separators, passthrough and
  stop-on-nonmatch. Negations for fixed strings, inversion, PCRE2, multiline
  and gzip search now participate in option order. `-U` and `--stop-on-nonmatch`
  override one another. Default line searches reject a literal newline in a pattern.
- `cp` and `mv` add simple and numbered backups and `--strip-trailing-slashes`.
  `cp -b` now refuses to overwrite a just-created copy on a repeated source.
  `cp -H` follows operand links and `-L` follows links recursively with cycle checks.
- `zip -d` removes matching members. `-u` and `-f` compare source timestamps
  with ZIP’s two-second DOS time fields. New entries use UTC and round odd
  seconds up. Repeated or conflicting actions fail before writing.
- `tar` reads repeated `-X` exclusion files, honors positional wildcard and
  case flags, selects occurrences, sorts directory children with `--sort=name`
  and supports relative `--one-top-level` extraction.
- `sed` adds input-name reporting (`F`), transliteration (`y`), `-u` and
  line-listing widths. `l` now wraps at 70 columns by default and escapes
  non-ASCII bytes. Use `-l0` for unlimited width.
- `sed` accepts `r`, `R`, `w`, `W` and `s///w`. Use `--sandbox` to disable
  script file commands. Write destinations are truncated before processing.
- `nl` validates every style, pattern, width and blank-line count, even
  when a later option replaces it. Invalid values return 1. With `-ba`,
  `-l0` numbers each blank line.
- Human-readable `stat` timestamps now show nine fractional digits and a
  compact numeric offset such as `+0000`. Unknown timestamps still print `-`.
- `file` aligns names by default. Use `-N` for unpadded names, `-F` to
  customize the separator, or `-00` for NUL-terminated names and descriptions.
- Plain `column` now separates entries with tabs. Use `-t` for aligned
  tables with space padding. A failed open still gets a diagnostic and
  returns 1 when no input contributes a row.
- `cut -nb` and `cut --no-partial -b` select complete UTF-8 characters
  when the selected bytes within the character form a continuous suffix. Use plain `-b` for raw byte selection.
- Review `find` expressions that can change files. `-size` now rounds up to whole
  512-byte blocks by default. Use `-size 2c` for exactly two bytes. Other units
  are `b`, `w`, `k`, `M` and `G`. By default and with `-P`, the command inspects
  symbolic links. Use `-H` to follow starting links or `-L` to follow all links.
- `find -exec ... \;` passes only the specified arguments, replacing every
  occurrence of `{}`. Add `{}` explicitly if a script relied on an implicit path.
  Batched execution with `+` requires exactly one final `{}`.
- `find` prints and matches paths using the caller's spelling. Its implicit root
  is `.`. Add `\n` to `-printf` formats when you need a line terminator.
- `rg --json` emits ripgrep-style JSON Lines events with offsets, submatches and
  statistics. Malformed UTF-8 uses Base64. Use `--json-flat` for the original
  schema, `--no-json` for text and `-H` to force a single file's name in text output.
- Recursive `rg` searches honor local ignore files. Use `--no-ignore` to skip them.
  Both search tools detect binary content in input windows. Use `-a` for raw output.
- `uniq INPUT OUTPUT` now writes the selected records to OUTPUT. Extra operands
  fail. Output aliases receive the filtered input snapshot.
- `zip` updates an existing regular archive, preserving unselected members.
  An extensionless output such as `reports` now selects `reports.zip`.
  Readers first try the literal name and then the suffixed names.
  It skips unmatched input names when other names match. Add `-MM` to
  require every input. Conflicting names fail before any archive is written.
  `unzip` and `zipinfo` match entire names. Use `dir/*` for descendants and
  `[*]`, `[?]` or `[[]` for literal wildcards.
- Put `-o` before the archive to allow `unzip` to replace files. With no
  overwrite option, `unzip` skips collisions, warns and returns 1. Use `-n`
  for silent skips. The `-q` option only controls progress reporting.
- For names alone, replace `unzip -l` with `unzip -Z1` or `zipinfo -1`.
  `-l` prints a table, and `-ll` adds compression details and CRCs.
  `unzip -t` reports tested files. Use `-tqq` for silent success.
- `unzip` and `zipinfo` treat dash-prefixed words after the archive as member
  patterns, except for `-x` and the first `unzip -d DIR`. Two `-d` options
  before the archive fail. A second `-d` after it now selects members in
  the first directory. `tar` rejects repeated archive names (`-f`).
  A bare `sed -i` clears an earlier backup suffix.
- `gzip` and `gunzip` require a regular input for named output. They refuse to
  replace occupied destinations by default (status 2), remove failed outputs
  they created and check all members before deleting a decompressed input.
  Ordinary decoding accepts zero padding and warns about trailing garbage.
  A lone nonzero trailing byte signals an incomplete signature.

### Hosting and public types

- `IShellHost` is unchanged. Existing hosts can use the new commands and options
  with their current registry and resource policies.
- `ShellPath.TryChild`, `ShellPath.Child` and the `ResolvedPath` child helpers
  require one segment. Use `ShellPath.TryDescendant` for nested relative paths.
  Traversals skip dot entries, report unrepresentable names and protect parents
  from deletion after incomplete walks.
- A default `OperationError` supplies an LF-terminated fallback. `FileMetadata`
  rejects negative lengths and `FileIdentity` rejects null scope and key values.
- `ByteGlobPattern` owns its validated tables. Array getters return copies.
  `TokenSpan`, `RangeSpan` and `SegmentSpan` expose read-only views.
- For regex `grep -bo`, return slices of the borrowed input record. The example
  provider does so. The sample PCRE.NET provider for `sed` tries the longest
  alternative at the first matching position. Equal-length ties keep PCRE order.

### File operations and traversal

- Multi-source `cp` and `mv` protect earlier targets from later collisions.
  `mv -n` diagnoses a missing source even when the destination exists. Both
  commands support `-t`, `-T`, `-v`, `-u`, `--update` and `-f`. With `-u`, a new
  destination uses exclusive creation. The timestamp check for an existing
  target and its replacement are separate operations.
- `mv -f` cancels a preceding `-n`. For `cp`, `-n` takes precedence in either
  order. Force uses host replacement without a separate unlink on failure.
  Recursive copies reject links that the host cannot preserve.
- `rm -d` removes empty directories. `-f` ignores missing operands and paths
  blocked by a non-directory. `rmdir -p` removes empty parents until a failure.
  `--ignore-fail-on-non-empty` requires a confirmed nonempty directory.
- `mkdir -v` and `rm -v` report completed operations. `rmdir -v` announces attempts.
  Closed verbose output stops further mutations. `mkdir` validates the final mode
  before creation and `chmod +x` validates each distinct traversal.
- `find` reports missing roots, detects ancestor loops, reuses directory listings
  for `-empty` and compiles output formats once. It supports `-depth`, `-true`,
  `-false`, `-wholename`, `-iwholename`, comma-separated types, access predicates,
  `-newer`, `-samefile` and `-files0-from`. Missing identities fail `-samefile`.
  Filename patterns support UTF-8 characters, escapes and POSIX classes.
- `find` also supports `-xtype`, fractional ages, `-daystart`, `-newermt`,
  `-newermm`, the comma operator and whole-path POSIX extended regex tests
  with a configured provider. `-fprint`, `-fprint0` and `-fprintf` truncate
  reports before traversal. `-execdir` groups child commands by directory.
- `find` and `ls` read the clock once per invocation. `find -mmin 1` selects
  the first minute of age. `ls` uses GNU recent timestamp boundaries.
- `ls` batches and sorts operands, reports missing paths with status 2 and
  honors the final sort and visibility choices. Added `-H`, `-L`, `-I`, `-p`,
  `-F`, `-v`, `-X`, `-U`, `-N`, `--zero`, `--group-directories-first` and long
  aliases. `-a` includes the dot entries. Color modes are validated.
- `du` deduplicates known identities and applies the final link and unit options.
  Added `--all`, `--summarize`, `--apparent-size`, `--exclude`, `-0`, `-S` and
  `-l`. `-c` includes a subtotal after a missing operand. Human-readable sizes
  in `du` and `ls` use invariant rounding.
- `tree` prints branches and totals. Missing paths appear on stdout with status 2.
  Added `-i`, `--noreport`, `-s`, `-N`, repeated `-P` and path filters.
- `stat` inspects the final link by default and follows it with `-L`. The last
  explicit format wins over terse mode. Empty files and cache hints are checked.
  `file` supports stdin, `-b`, `-h` and `-L`. Confirmed missing paths get a
  description on stdout and succeed unless `-E` is used.
- `basename` and `dirname` handle `--` and `-z` on raw bytes. `basename` accepts
  multiple names with `-a` or `-s`. See README for the limits of lexical `readlink`.

### Search

- Added an optional Lokad.Utf8Regex.Posix source adapter for grep selection
  and counting. `IGrepRegex.CountMatchingRecords` replaces `IGrepRecordCounter`
  and supplies a default implementation that tracks input progress on failure.
- `grep` and `rg` share fixed-pattern compilation and retain distinct match
  priorities. Both check cancellation during long scans and before a zero
  match limit. Both accept `-f -` and follow links with `grep -R` or `rg -L`.
- `grep` preserves interleaved `-e` and `-f` sources and splits inline patterns
  at LF. It applies ordered `--include`, `--exclude` and `--exclude-from` rules.
  Recursive searches without operands start in the working directory.
- `grep` supports `-L`, `-G`, `-d`, `--silent`, `--label`, `--no-ignore-case`,
  `--binary-files`, `-z`, `-b` and context separators. Fixed-string word and case
  matching handle UTF-8. A quiet match overrides earlier file errors. Read
  failures accompanying a match still give status 2.
- `grep` tracks record numbers, byte offsets and match counts in 64 bits. `-m`
  accepts large decimal counts and treats negative nonzero values as unlimited.
- A successful `rg -q` match supersedes earlier input errors. Diagnostics
  still appear unless `--no-messages` is set. Errors on the matching input
  and failed diagnostic writes retain status 2.
- `rg` resolves repeated output modes in order and rejects conflicting stdin
  uses. Added `--count-matches`, `--files-without-match`, `--include-zero`,
  `--no-hidden`, `--no-text`, `-x`, `-b`, `--column` and `--null-data`.
  Offsets and columns count bytes after decoding.
- `rg` supports `--iglob`, `--glob-case-insensitive`, `--max-depth`, `--sort=path`
  and `--sortr=path`. It applies size limits to discovered files and reports
  empty listings. `rg -z` diagnoses incomplete gzip members on a full read.

### Records, encoding and formatting

- `paste` cycles complete UTF-8 separators. `fold` accounts for backspaces and wraps after oversize glyphs even before zero-width marks.
- `seq -f` rounds fractional terms in extended precision. Common integer formats avoid per-value decimal strings.
- `column` streams indentation and accounts for deep branches when reducing a table. `ls -x` skips impossible column counts. `stat` reuses bounded parsed formats across repeated operands.

- Repeated flags and GNU aliases now work across text, file and comparison
  tools. Commands validate individual values, accumulate lists and resolve
  conflicting options according to their own rules.
- `head`, `tail`, `grep`, `uniq`, `comm`, `join`, `paste` and `sed` accept `-z`.
  `head` and `tail` share scaled counts and header modes. Negative `head`
  limits omit a suffix. `tail` keeps the start origin across repeated counts.
- `cat` numbers lines across operands in six columns, gives `-b` precedence
  and marks only real LF boundaries. `cut` requires exactly one selection,
  checks each delimiter and terminates the final emitted record on normal EOF.
  `cut` and `sort` propagate failed help writes.
- `wc` counts valid UTF-8 scalars, recognizes more word separators, prints
  characters before bytes and sizes fields from input lengths. Added `-L`,
  `--total` and `--files0-from`.
- `uniq` pads counts to seven columns, skips fields or characters, limits
  comparison width and streams groups with `-D`, `--all-repeated` and `--group`.
  `paste -s` processes successful inputs on either side of a failed operand.
- `sed` supports explicit stdin, `-s`, periodic and relative addresses, `=`,
  hold space, `z` and numbered substitutions combined with `g`. Regex range
  endpoints start after the opening record except for `0,/re/`. An empty match
  immediately following a nonempty substitution is skipped. Input open failures
  give status 2. In-place editing without input operands gives 4.
- `iconv -o` opens regular inputs before truncating output and protects known
  aliases. FIFO opens remain deferred. Conversion failures preserve the valid
  prefix. `-c` silently drops invalid characters and exits 1 on any discard.
- `split` stops before overwriting its input, including known aliases. Added
  `-t` for one ASCII byte or `\0`, `-x` for lowercase hexadecimal suffixes,
  `-C` for record-aware byte limits, `-n` for partitions and round-robin output,
  and `-e` to omit empty outputs. Unknown lengths use budgeted storage when needed.
- `fold` supports `-b`, `-c`, `-s` and numeric widths. Carriage returns reset the
  display column. `nl` pads after the sign. `column` skips blank rows unless
  `-L` is set. `date` uses the last value within each source and format family.
  It preserves all nine fractional digits of explicit timestamps. Host clocks
  and file timestamps keep the precision supplied by the host.
- Registered `echo` accepts consecutive Bash option groups and interprets
  escapes under `-e`. Registered `printf` returns 1 for numeric range errors.
  `expr length` counts UTF-8 characters. `seq` accepts `-s` and `-f` for integer ranges.
- `xargs` supports `-a`, `-E`, `-L`, `-P1`, `-s`, `-x` and `-t`. Embedded NULs
  truncate individual arguments with a warning in ordinary mode. `tee`
  supports `-p` and the four GNU `--output-error` modes.

### Sorting and comparison

- `sort` rejects incompatible modes per key. Version ordering handles `~`,
  extensions, hidden names and equivalent digit runs such as `1` and `01`.
  `-s` preserves equal keys. Key endpoints accept byte positions and independent
  `b` modifiers. Field scanning, budgeted decimal keys and cancellable comparisons
  reduce repeated work.
- `sort` accepts explicit stdin, `-c`, `-C`, `-o`, `--files0-from` and `-m`.
  Disorder gives status 1 and I/O errors give 2. A directory read failure can
  create a missing output and merge mode can truncate an existing one.
  Dictionary order retains tabs with `-i`. Standard output retains available
  records after input errors.
- `comm` and `join` support explicit order checks. `comm` adds `--total` and
  `--output-delimiter`. `join` checks repeated keys and separators for agreement
  and supports `-j`, `-v`, `-e`, `-i`, `--header` and `-o auto`.
- `cmp` supports independent skips, bounded reads, implicit stdin, `--quiet`
  and `-b` or `-c`. Paired skips take the maximum on each side. A scalar
  also applies the accumulated left skip to the right. Repeated limits take the minimum.
- `join` defers automatic order checks through the first unpaired advance.
- When bounded search runs out of work, `diff` and `sdiff` retain matching
  lines separated by ignored records. Large scripts can still differ from GNU.
- `diff` and `sdiff` detect binary input and accept `-a`. `diff` adds `-s`, `-i`,
  `-B` and `--unified=N` and keeps the largest context. `sdiff` supports `-s`,
  `-w`, `-t` and tab-aligned gutters.

### Archives and compression

- `gzip` and `gunzip` accept stdin and `-t` for verification without output or
  deletion. `GzipArguments.Test` exposes that choice. Assigned values on flags
  such as `--keep=` fail before any file operation.
- `tar` accepts traditional option words, detects gzip in named archives and
  rejects zero-byte input. Compressed stdin requires `-z`. `-tt` and `-tv`
  show permissions, owner and group, size and UTC modification time.
- `tar` keeps operands and `-T` lists in order. Repeated paths store full payloads.
  Missing requests and discovery failures give status 2 after successful work.
  Lists are literal, with `--null` and `--no-null` selecting their terminator.
- `tar -C` changes the base for subsequent operands. Added `--exclude`,
  `--no-recursion`, `--recursion`, `-xO`, `--strip-components`, `--keep-old-files`
  and `--skip-old-files`. Extraction validates original names before stripping.
- `zip` accepts `-0` through `-9` and repeated `-i` and `-x` patterns, including
  `@FILE` lists. It verifies retained members and checks archive policy before
  replacing an existing archive. Recompression may change extra metadata.
- `unzip` supports `-n`, `-j`, `-C` and `-x`. `-tq` prints a success summary and
  `-tqq` suppresses it. Missing requests give status 11 on extraction, testing
  and piping. Listings return 11 for an empty selection. A failed CRC gives
  status 2 after delivering the decoded bytes on both runtimes.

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
