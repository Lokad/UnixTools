# Lokad.UnixTools

Unix-style commands for .NET 10 and .NET 11 applications with host-controlled I/O. The application registers factories and supplies an `IShellHost` for filesystem, descriptor, and command effects.

## Commands

| Area | Commands |
| --- | --- |
| Files, paths, and directories | `basename`, `chmod`, `cp`, `dirname`, `du`, `file`, `find`, `ls`, `mkdir`, `mv`, `readlink`, `rm`, `rmdir`, `stat`, `tree` |
| Text and streams | `cat`, `column`, `cut`, `echo`, `fold`, `head`, `iconv`, `join`, `nl`, `paste`, `printf`, `sed`, `sort`, `split`, `tail`, `tee`, `tr`, `uniq`, `wc` |
| Search | `grep`, `rg` |
| Comparison | `cmp`, `comm`, `diff`, `sdiff` |
| Archives and compression | `gunzip`, `gzip`, `tar`, `unzip`, `zip`, `zipinfo` |
| General utilities | `date`, `expr`, `seq`, `which`, `xargs` |

Commands support subsets of their Unix counterparts. Hosts decide which commands to make available, including commands launched through `find -exec` and `xargs`. See the [upgrade notes](https://github.com/Lokad/UnixTools/blob/master/CHANGELOG.md#upgrading-from-020) for changes that affect existing scripts.

Text records use LF by default. For names containing spaces or shell metacharacters, keep NUL delimiters throughout a pipeline. For example, the following command counts bytes in matching files, including files with spaces in their names.

```sh
find ./data -type f -name '*.txt' -print0 | sort -z | wc -c --files0-from=-
```

In `grep`, `-z` changes the record delimiter and `-Z` terminates filenames with NUL. The corresponding `rg` options are `--null-data` and `--null`. Host path syntax still applies to every decoded name.

Several commands accept unambiguous GNU long option prefixes, including `cut --byt=1`, `wc --lin`, `sort --rev`, `grep --cou` and `sed --qui`. Exact names take priority. For example, `cat --num` could mean either `--number` or `--number-nonblank`. After `--`, names remain literal.

Use `--help` to see the local options for `cat`, `head`, `nl`, `tail`, `tee`, `uniq` and `wc`.

## Integration

```csharp
using System.Collections.Generic;
using Lokad.UnixTools;

var selected = UnixToolRegistry.All.Select("cat", "file", "head");

var options = new UnixToolOptions(
    rejectedArchiveExtensions: [".ref", ".index"],
    binaryFileHints: new Dictionary<string, string> { [".ref"] = "external reference" });
var configured = UnixToolRegistry.CreateAll(options).Select("file", "tar", "zip");
```

Register the selected `Factories` with the host under their bare command names. Each factory accepts a `CommandInvocation` and returns an `IShellTool` whose `ExecuteAsync` receives the host and cancellation token. See [IShellHost](https://github.com/Lokad/UnixTools/blob/master/src/Lokad.UnixTools/IShellHost.cs) for the read and filesystem contracts.

Extensions are case-insensitive and include the leading dot. During creation, `tar` and `zip` report an error when a selected non-directory member has a rejected extension. The policy applies to explicit operands, recursive traversal, and input lists. Streamed output may already contain earlier members. Use `WithArchiveRejectionText` to explain the host policy in diagnostics and help. `file` appends a matching hint to generic binary `data`. Recognized signatures and text retain their usual descriptions.

### Host capabilities

The host reports effective access and can supply special mode bits, ownership matches and file identities. These fields cannot reconstruct full POSIX mode and owner records. Commands cannot create links, query physical storage extents portably, or change terminal and process settings through this interface. Pipe creation returns `PipeCreationResult` with typed descriptors. Hosts control ownership and lifetime.

The `find` regex dialects depend on the configured provider. In particular, `-regextype posix-basic` would require an explicit dialect contract. The library uses .NET gzip compression. For `gzip -d` and `gunzip`, the Lokad.GZip adapter identifies validated member boundaries on forward-only inputs.

## Identifying files

Use `file -ib report.txt` for `text/plain; charset=us-ascii` on ASCII text. `--mime-type` and `--mime-encoding` select either component or both. The first `-f` fixes the MIME settings for all input, even when that list is empty. The 8 KiB sample recognizes ASCII, UTF-8, BOM-marked UTF-16, common image and document signatures, gzip, bzip2, XZ, ZIP and ustar. Complete UTF-8 or ASCII samples containing JSON objects or arrays are validated up to 64 nesting levels, including on stdin. Larger files cannot be confirmed as JSON from this bounded sample. CSV detection compares field counts in complete rows. The TSV extension still requires tabular content. XML and HTML use opening markup and PNG needs the initial IHDR declaration. No system magic database is loaded. A short signature or a misleading extension can produce a different label from Linux `file`.

Use `file -bz report.gz` to identify one layer of gzip or zlib content and describe its wrapper. `-Z` omits the wrapper and takes precedence over `-z` in either order. Set the compression mode before the first `-f`. It applies to all lists and positional inputs. The long forms are `--uncompress` and `--uncompress-noreport`. `-iz` includes the wrapper’s MIME information. Each individual MIME switch describes the contents only. Other compression formats keep their ordinary labels.

Both the compressed and decoded samples are bounded to 8 KiB plus a lookahead byte. A truncated member can yield a useful prefix. Malformed samples may produce a decompression error description. Use `gzip -t` to verify a complete gzip stream. Stored names are descriptive only.

`file` pads names to a common display width. `-N` disables padding. `-F` changes the separator. `-0` adds a NUL after the name and `-00` terminates both the name and description with NUL. `-b` omits the label.

Use `file -f names` to read LF-separated paths. Each `-f` uses the label options preceding it and has its own padding width. Positional files follow all lists. If a list cannot be opened, later lists still run, positional files are skipped and the status is 1. `-f -` borrows stdin.

`stat -c` and `stat --printf` accept field widths and precisions up to 1,048,576. String fields count bytes. `%N` shell-quotes the operand without a symlink target annotation. Use `%.3Y` for modification time in seconds with three decimal places. The same syntax applies to `%X` and `%Z` when the host supplies those times.

## Directory listings

Use `DirectoryListingResult.Incomplete(entries, error)` when the host can identify children but cannot enumerate the whole directory. An overload accepts aligned metadata. `HasListing` indicates whether entries are available. `IsComplete` indicates whether the caller can rely on absent names. Both incomplete listings and failures carry a diagnostic in `Error`.

`find`, `ls`, `tree`, `grep` and `rg` can visit known children while reporting the enumeration error. A known child disproves `find -empty`, but zero known children cannot establish emptiness in an incomplete listing. Recursive copying, deletion, archive creation and directory totals require complete listings. Earlier work in other directories can remain visible.

Use `ls -A` for hidden entries without `.` and `..`. `-f` selects `-aU` at that point in the option list. Later sorting and visibility flags still apply. The host supplies directory order and the command puts the two dot entries first in unsorted output. `-g` and `-o` select the compact `-l` layout, which already omits both owner and group. `-G` or `--no-group` leaves the layout unchanged. GNU normally retains one of these columns. Use `ls --zero` to pass literal names to `xargs -0` from a single directory. Multiple directories and recursive listings still have LF-delimited headers. Explicit indicators such as `-F` remain active. The compact long format uses effective access, file length and an optional timestamp. The host does not supply stored permission classes or symbolic link target text.

`ls` defaults to one entry per line. Option values accept unique prefixes, so `--sort=v` selects version order. `--sort=n` is ambiguous between `name` and `none`. `--hyperlink=auto` and `--hyperlink=never` keep names plain on a pipe. A final forced hyperlink mode is unsupported. `-m` separates names with commas, `-C` fills columns downwards and `-x` fills across. The default width is 80 display cells. Use `-w N` to change it, `-w0` to disable wrapping and `-T0` to use spaces for alignment. `--sort=width` measures the rendered name before any indicator. `--quoting-style` accepts `literal`, `escape`, `c`, `c-maybe`, `shell`, `shell-always`, `shell-escape`, `shell-escape-always`, `locale` and `clocale` under the UTF-8 profile. `--zero` returns multi-entry formats to one name per record. Put it last for literal names.

`ls -u` selects access time and `-c` selects status change time. `--time` accepts `access`, `atime`, `use`, `ctime`, `status`, `mtime` and `modification`. The last choice controls `-t` and timestamps shown by `-l`. Without long format or an explicit sort, selecting a time also sorts by it. Unknown times display as `-` and follow known times in newest-first order. The host does not supply birth times.

By default, `ls` opens command-line links to directories unless `-d`, `-l` or `-F` selects the link itself. Use `-H` to follow all operand links and `-L` to follow links within directories too. Use `-B` to skip backups and `-I PATTERN` to ignore matching entries. Repeated `--hide=PATTERN` filters apply unless `-a` or `-A` is present. `-Q` quotes names, `-b` escapes them, `-N` selects literal names and `-q` replaces control characters in literal names with question marks. `--zero` resets name formatting and changes the terminator to NUL.

Recursive listings check directory identities along the current branch and stop after 40 followed child links.

Use `tree --metafirst -s` to print sizes before the branches. `tree -U` or `--sort=none` keeps the supplied listing order even with `-r`. A later sort option selects a new order. For plain paths without branches or totals, use `tree -if --noreport`. The `-P` option filters files while `-I` can also prune directories. Both options accept repeated patterns and pipe-separated alternatives. Give `-I`, `-P` and `-o` their values as separate words. In `tree -oi report d`, `i` suppresses indentation and `report` names the output file.

`tree --gitignore` reads `.gitignore` files in the visited hierarchy even without a repository marker. Local `.git/info/exclude` files also apply. Matching negations take priority. Filtering precedes `--filelimit`, pruning and visible counts. Each file has the same 1 MiB and 4,096-line limits as `rg`. The host skips ancestor and global configuration. `--fromfile` reads path lists without probing for control files.

`tree --matchdirs -P PATTERN` includes descendants of matching directories while retaining `-I` exclusions. Use `--ignore-case` for ASCII case-insensitive patterns. The last of `--dirsfirst` and `--filesfirst` selects grouping. Use `-v` for version order, `--sort=size` for descending size, `--sort=name` for byte order or `--sort=none` for listing order. `-t` or `--sort=mtime` orders by oldest modification time first. `-r` reverses the order within each group.

`tree -n` explicitly requests plain output. `tree -Q` encloses names in double quotes. `-F` adds type indicators including `*` for files with effective execute access. `--charset=ASCII` selects plain branches. `-D` shows UTC modification times. `--timefmt=%s` shows Unix seconds, including in the JSON `time` field.

`tree --fromfile` reads LF-delimited path lists from the named operands. With no operand or with `.`, it reads stdin. Only the list file is opened. Components such as `..` remain names in the displayed tree. Each distinct entry is retained against the host memory budget. Sizes are zero and synthetic entries have Unix epoch timestamps. As in tree 2.3.2, `--filelimit` applies to live listings.

`tree --filelimit N` skips descent when a directory has more than N visible entries after filtering. The last limit wins, and zero disables it. In ordinary listings, a skipped root succeeds and a skipped child sets status 2. The host memory budget still applies.

`tree --prune` drops branches with no visible descendants. Combine it with `--matchdirs` to keep matching empty directories. `-o FILE` opens the report after discovery finishes, so a newly created report stays out of its own listing. `-J` writes JSON, with compact output under `-i`. A symlink has type `link` without a target field because the host does not supply the link text. Pruning, JSON and named reports retain entries against the host memory budget.

## Dates

`date` prints UTC and preserves up to nine fractional digits in explicit timestamps. The shared parser anchors clocks like `13:00` and `8am` to the supplied UTC day. A zone alone means midnight on that date in the given zone. It recognizes English month names and slash-separated calendar dates, including `Feb 28 2021`, `1 January 1970 UTC` and `12/31/2023`. After an ISO clock, a signed number sets the offset (up to ±14:00). For example, `03:00 -2 days` means 03:00 at UTC−02 followed by one day. Write `03:00 UTC -2 days` to subtract two days. ISO timestamps also support GMT, military letters (J uses host UTC), and fixed EST/EDT, CST/CDT, MST/MDT and PST/PDT without timezone lookup. It combines relative month and year shifts before normalizing the day. For example, `date -d '2021-01-31 +1 month' +%F` prints `2021-03-03`.

## Expressions and numeric sequences

`expr` supports signed 64-bit arithmetic, comparisons, short-circuit `|` and `&`, and the one-based character operations `substr` and `index`. It compares two decimal integers numerically and otherwise compares bytes. With an optional basic regex provider, `expr abc : 'a\(.*\)'` prints `bc`. Both `:` and `match` require a match at the start and return the first capture or, for a pattern without captures, the length.

The `printf` command accepts Bash-style binary integers as well as decimal, octal and hexadecimal integers. For example, `printf '%d\n' 0b111` prints 7.

`seq 0 0.1 0.5` prints six values. The first number and the step determine the default decimal precision. The last operand only sets the limit. Default output uses exact decimal arithmetic over the signed 64-bit range with at most 18 fractional digits. Decimal exponents from −18 to 36 are accepted within those bounds. Hexadecimal integer operands are exact too. `seq 0x1 0x2 0x8` prints 1, 3, 5 and 7. `-w` pads the whole part and `-f` selects a single floating-point conversion. With fractional terms, formatted output rounds the step product and sum to extended precision. This can change the last printed digit or whether a rounded endpoint is included.

## Ordering records

`sort --parallel=N` accepts positive worker limits. `rg -j N` and `rg --threads=N` also accept zero for the default. Both commands run serially. The host retains control of execution resources.

`sort --sort=WORD` selects `numeric`, `general-numeric`, `human-numeric`, `month` or `version`. For example, `sort --sort=version` puts `v2` before `v10`. `sort -g` orders negative NaNs before positive NaNs and ignores payloads when comparing numeric keys, following GNU coreutils 9.11 on Linux. Key-specific comparison flags override the global mode. Legacy keys use zero-based start positions and exclusive ends. `sort +1 -2` selects the second field like `sort -k2,2`. Keys accumulate in argument order, including mixed spellings. Use `sort -- +1` to read a file named `+1`.

A missing input prevents `sort` from publishing a result. When a directory fails on read, ordinary `sort -o out` creates an empty file if absent and preserves existing contents. In merge mode, `sort -m -o out` can truncate `out` when an input is a directory. The same applies to `uniq dir out`. Both match Linux's ordering, where opening a directory succeeds and the first read fails.

When `uniq` writes to the same file it reads, UnixTools filters the opened snapshot. This deliberately preserves the filtered contents where GNU `uniq` truncates the file before reading it.

`uniq --group` and `--all-repeated` accept unique value prefixes such as `--group=pre` and `--all-repeated=se`. Each value must be valid, and the final one controls separation.

`uniq -1` skips one field. Historical digits accumulate across options, so `uniq -1 -2` means `uniq -f12`. An explicit `-f` resets the historical count. `uniq +1` skips one character. The last of `+N` and `-s N` wins, even after an input name. Use `-- +1` or `./+1` to name a file. `cat -u` is accepted for compatibility and leaves host writes unchanged.

## Comparing files

`cmp --print-chars`, `--print-bytes`, `-b` and `-c` show the differing byte values and their character representations. Add `-l` to list every difference. Paired skips take the maximum on each side. A scalar skip also raises the right skip to at least the accumulated left skip. Thus `-i2:0 -i0` skips two bytes in both files, while `-i2:0 -i0:0` skips two only in the first.

Use `diff -c` or `diff -C N` for traditional context output. Repeated context options retain the largest requested radius. Use `-L` twice for explicit labels. Unified and context headers append UTC modification times from the host to unlabelled file names. Stdin and files without timestamp metadata keep just the operand name. Use `diff -u -Lold -Lnew a b` for stable headers. `--suppress-blank-empty` removes prefix whitespace on empty lines in normal, unified and traditional context output. Change markers remain visible. `diff -N` treats a single confirmed missing file as empty. Two missing paths, a failed snapshot and read errors still fail the command.

Use `diff --from-file=base a b` to compare a captured version of `base` with each operand in order. `--to-file=base` reverses each pair. The fixed path and direction must agree on every occurrence. A fixed stdin or FIFO can serve one comparison. Trouble in one pair retains status 2 while later independent comparisons proceed.

Compare directory entries with `diff d e` or descend into subdirectories with `diff -r d e`. `-S NAME` or `--starting-file=NAME` starts with that name or the next one at the top level only. Repeats must agree. `--ignore-file-name-case` folds names for sorting, selection and pairing and applies to exclusions. `--no-ignore-file-name-case` restores case-sensitive comparison. File contents have their own `-i` switch. When several names fold together, UnixTools pairs exact spellings first and matches remaining names in byte order. GNU can choose a different pairing for ties. Repeated `-x GLOB` and `-X FILE` exclude matching basenames at every level. Use `-X -` for patterns from standard input. `diff -rq` reports differing files and unpaired names. `-N` compares missing entries against empty files. `--unidirectional-new-file` does so only for an absent first file or an entry found only in the second directory. `-N` takes precedence in either order. Incomplete listings and directory link cycles return status 2.

`diff --old-line-format='-%L' --new-line-format='+%L' --unchanged-line-format='' a b` prints only changed lines. `--line-format` sets all three. Repeated settings must agree. `%L` includes an existing newline, `%l` omits it, `%%` emits a percent sign and `%dn` emits the source line number. Decimal width and zero padding such as `%03dn` are supported up to 1024 columns. Formats are limited to 4096 characters. Unsupported directives and conflicting styles fail with status 2.

`diff` and `sdiff` align repeated lines using a bidirectional edit search. `-d` or `--minimal` keeps all candidates. `-H` or `--speed-large-files` tries sparse edits earlier unless minimal mode is requested. Above four million comparison cells all modes use bounded sparse search. When that search exhausts its budget, the unmatched middle normally becomes one replacement. With ignore rules such as `-B` and `-I`, a final forward pass retains matching lines separated by ignored rows. The bounded fallback can still produce a different edit script from GNU on large inputs.

Use `diff -n` for an RCS edit script and `diff -e` for an ed script. The latter reports an unterminated input line with status 2. `diff -D NAME` merges both texts with conditional directives and keeps unchanged lines. It retains the common prefix within the comparison budget. Repeated names must agree.

`diff -U1 -F '^section' a b` adds the nearest matching line before each hunk to its header. `-F` or `--show-function-line` takes a basic regular expression. Patterns accumulate. The header uses at most 40 bytes of the original line after leading whitespace. Traditional context output also shows these headings. `-p` or `--show-c-function` adds lines beginning with a letter, `_` or `$` to the candidates. It defaults to traditional context when no style is given and works without a regex engine.

`diff -I PATTERN` uses the optional basic regular expression engine. Patterns accumulate. A change is ignored only if every inserted or deleted line matches one of them or qualifies as blank under `-B`. Use `-E` to compare tabs with spaces expanded at eight-column stops.

`sdiff` shares these filters and supports `-i`, `-b`, `-Z` and `--strip-trailing-cr`. Its `-W` ignores all whitespace and `-w` sets the width. `-l` prints just the left column on common rows and `-s` omits them. Use `diff -y -W30` for the same layout at width 30. With `diff`, the corresponding common-row options are `--left-column` and `--suppress-common-lines`. Both commands expand output tabs with `-t`. Use `diff -t --tabsize=4 a b` or `sdiff -t --tabsize=4 a b` to set tab stops for output, side-by-side alignment and `-E` comparisons. Equal repeats are accepted. Conflicting sizes fail. `diff -T` starts line contents at a tab stop. `--normal` explicitly selects the default format and conflicts with other styles. Pipe output supports `--color=auto` and `--color=never`.

## Selecting fields

`cut -b` selects raw bytes. With `-n`, selection must continue from the first selected byte of a UTF-8 character through its last byte. For the three-byte character `漢`, `-nb3` returns the complete character and `-nb1,3` omits it. `cut -c` counts characters. For fields, `-w` treats each run of horizontal blanks as one separator. Use `--whitespace-delimited=trimmed` to discard outer blanks. `cut -F1,2` defaults to blank-separated fields and space-separated output. Override the output delimiter with `-O`.

## Columns

`column` displays malformed UTF-8 bytes as `\xhh`. Like util-linux, it displays each line only up to the first NUL and resumes at the next line. Repeating an index in `-O` moves that column once and keeps every other visible column, even on inputs where util-linux drops a field.

`column` fills columns downwards, using tab stops every eight positions in an 80-column layout. Use `-c 32` to choose another width or `-x` to fill across each row. `-S 2` or `--use-spaces=2` aligns entries with spaces and leaves at least two spaces between columns. The last spacing wins, including zero. `-s` and `-o` affect tables selected with `-t`. A skipped input gets a diagnostic. When any input contributes a row, skipped opens alone do not fail the command.

Use `column -s : -r3 -i1 -p2 -H1,2` to draw a tree from `id:parent:text` rows. `--tree` implies table mode. `--tree-id` and `--tree-parent` select the relationship columns by original position or heading, even when hidden or moved. Each selector takes its last value. Unmatched parents become roots. The last matching parent other than the row itself wins and cycle-closing links are dropped. Siblings retain input order. JSON uses nested `children` arrays. Visible branches consume display cells. As in util-linux, deep trees can exceed the requested width even with truncation. Indentation is streamed, but the output of a long chain can still grow quadratically with depth.

Use `column -s : -K` to read the first row as headings. Repeating `-K` still consumes just one row across all inputs. Alternatively, `column -t -C name=Key -C name=Value,right` defines successive columns. `hidden` suppresses a column. Choose one source of headings from `-K`, `-N` and `-C`.

`column -t -m -c80` distributes spare cells across visible columns and pads through the last column. `--table-maxout` is equivalent to `-m`. Plain cells remain unstyled with `--color=auto`, `never` or `always`.

Use `column -t -s : -N Key,Value -l2` to split once and name the columns. `-H` hides columns, `-R` right-aligns them and `-O` places selected columns first. Each option accepts names or one-based positions in the original table. Its last occurrence wins. `-d` hides the heading row. `-T LIST` truncates selected columns to fit the output width, and `-W LIST` wraps them. `-E LIST` or `--table-noextreme=LIST` keeps long left-aligned cells intact and moves following columns to the next line when space runs out. The corresponding `-C` attributes are `trunc`, `wrap` and `noextremes`. Repeated lists replace earlier selections. Use `--wrap-separator=STRING` to break at a literal string. JSON keeps the full cell. Widths count display cells, including combining marks and wide characters. `-J` requires column names and emits JSON, with `null` for empty cells. `-n` sets the JSON table name.

## Apparent disk usage

`du` uses file lengths because the host does not expose allocated disk blocks. `-B SIZE` rounds up to whole blocks and `-m` selects MiB. `-t SIZE` filters rows by the original byte count. Negative thresholds select sizes at or below their magnitude. `-c` includes filtered entries in the total.

`du --inodes` counts directories and files. Entries with the same host identity count once unless `-l` is set. Without an identity, each entry counts separately. Block sizes have no effect on inode counts.

`du --files0-from=-` reads NUL-delimited paths from stdin. Each path must be valid UTF-8 for the host's string path interface. GNU du in the C locale also accepts byte names that cannot be represented this way. UnixTools reports each invalid record by number, skips it and continues without substituting a replacement character. Supplying a list excludes positional operands. Repeated `-X FILE` options add LF-separated exclusion patterns alongside `--exclude`.

`du -Bh` and `du -Bs` abbreviate `--block-size=human-readable` and `--block-size=si`. Each occurrence must be valid. The final unit selection wins.

`du --time` shows the most recent modification time in each total. `--time=atime` and `--time=ctime` select optional host timestamps. A dash means no timestamp was available. Use `--time-style=iso`, `long-iso` (default), `full-iso` or `+FORMAT`. With `-S`, the directory row omits subdirectories from both size and time. The grand total includes them.

## File operations

`stat -c %q file` prints `?` for an unknown directive. Recognized fields unavailable from the host, such as birth time and mount point, still give a diagnostic.

When `iconv -o` names an input by path or by a shared identity supplied by the host, the command retains the converted bytes against the host memory budget and opens the destination after conversion and input cleanup succeed. Conversion errors leave the original intact. A failure during the final write can still leave partial contents. An existing destination with more than 32 named inputs uses the same budgeted staging to bound open descriptors. New destinations stream the successful inputs even when a regular file is missing, returning status 1. Known FIFOs are checked before streaming to avoid waiting on a producer after an input lookup failure.

For `iconv`, `tar`, `unzip` and `split` a required short option takes the entire remaining word. For example, `iconv -o=out a` writes to `=out`. Use `iconv -o out a` or `iconv --output=out a` for `out`. Likewise `tar -cf out.tar a` writes `out.tar` and `split -l1 a x` splits at each line.

`tail +2` starts at line two, `tail +2c` at byte two. The historical count must come first and allows at most one file, optionally after `--`. Use `tail -- +2` to read a file named `+2`.

`split -2 -1` uses the last historical count and writes one line per file. Repeating `-l` or mixing `-N` with modern chunk options is an error.

`split --verbose` announces each file creation attempt on stdout. If the progress pipe closes, splitting stops before opening another file. `split -n r/N` already writes directly to each output as records arrive and accepts `-u`. Selecting a single partition with `-n r/K/N` keeps stdout for its data.

`sed -u` flushes each output action and reads ahead only when the script requires it, for example to test `$`. `sed -n F` prints the current input spelling, including `-` for stdin. `sed -n -l 40 l` wraps escaped records at 40 columns. The default width is 70. Use `-l 0` to disable wrapping or supply a width on an individual `l` command.

`sed 'y/abc/ABC/'` transliterates corresponding characters without a regex provider. The default UTF-8 mode preserves malformed bytes and allows a replacement to change the encoded length. Byte mode pairs individual bytes.

`sed` decodes character escapes in addresses and substitution patterns before compiling the regex. For example, `sed '/\t/d'` removes lines containing a tab and `sed 's/\r$//'` removes a trailing carriage return. A numeric escape such as `\x2e` becomes a regex dot. Use `[.]` to match a literal period. An empty pattern reuses the most recently evaluated expression. For example, `sed '/\t/s//_/g'` replaces each tab with an underscore.

A `sed` substitution can insert bytes with `\xHH`, `\oNNN` or `\dNNN` and use `\t` and `\n` for tab and LF. Use `\u` or `\l` to change the next character, or `\U` and `\L` for a run ending at `\E` or the end of the replacement. For example, `sed -E 's/([a-z]+)/\u\1/g'` capitalizes the first letter of each matched word.

`sed` queues `r FILE` after the current pattern and streams the file when the queue drains. `0r FILE` inserts it before the first record. `R FILE` queues one record per execution, sharing a cursor across commands for the same path. `-s` restarts that cursor for each input. A file that cannot be opened is treated as empty. A failed read after opening retains partial data and reports an error.

`sed` opens `w FILE`, `W FILE` and `s///w FILE` destinations once per filename spelling before reading data, even when no record matches. `W` writes only the first pattern-space record. The filename extends to the end of the script line. Use separate `-e` arguments for following commands. `--sandbox` disables script file commands. Write commands reject direct input and backup name collisions. Different spellings of the same lexical path use independent offsets. Pending 4 KiB blocks flush in reverse order before completion and before each in-place replacement. Use distinct files because host aliases may be invisible to the command.

A directory encountered as a regular `sed` input stops the command with status 4. Earlier edits remain in place. A missing input sets status 2 and later inputs are still processed.

For an in-place edit, `sed -i.bak` appends `.bak` to each input name. A suffix
containing `*` expands each star to the original operand. For example,
`sed -i'backups/*' 's/old/new/' a` saves the original as `backups/a` in an
existing directory. A lone `*` or a bare `-i` disables backups. The last `-i` wins.

In `find` expressions, `-a` (`-and`) and `-o` (`-or`) short-circuit. A comma evaluates both sides in order and uses the right-hand result. It has the lowest precedence. `-quit` stops evaluation immediately.

Use `-atime`, `-ctime` or `-mtime` for age in days since access, status change or modification. The minute forms are `-amin`, `-cmin` and `-mmin`. A preceding `-daystart` uses the day boundary. If the host lacks a requested timestamp, `find` reports the error and skips the entry even under negation. `-fls FILE` writes the same details as `-ls` to a report opened before traversal, including when no entry matches.

Use `find . -printf '%-20.20p %8s %y %Y\n'` to align paths and sizes and print entry and target kinds. `-fprintf` supports the same fields. Width and precision on string fields count bytes, so precision can split UTF-8. `%d` and `%m` use numeric padding. `%S` estimates block use from apparent size, with up to 99 significant digits. `%Y` prints `N` for a missing target and `?` for other lookup errors. The host cannot distinguish a link loop from an unclassified error, so it can produce `?` and a warning where GNU find prints `L`.

`find -ignore_readdir_race` suppresses missing-entry errors after enumeration. If a visited entry disappears at deletion, `-delete` succeeds. Missing starting points and access failures still produce errors. Use `-noignore_readdir_race` to restore diagnostics.

`find` inspects links by default. Use `-H` to follow starting links or `-L` to follow links throughout the traversal. `-xtype` tests the complementary policy. For example, `-type l -xtype f` selects links to regular files in a physical walk. A dangling link still matches `-xtype l`. Use `-regextype posix-extended -regex '.*[.]txt'` for whole-path ERE matching with a configured `IUnixRegexEngine`. `-iregex` needs `IUnixCaseInsensitiveRegexEngine`. GNU’s default Emacs syntax is unsupported. `-newermt` accepts the UTC expressions supported by `date -d`. `-newermm` aliases `-newer`. `-anewer` and `-cnewer` compare access and status change times with the reference file's modification time. `-newerXY` accepts `a`, `c` or `m` for each file and `t` for a date reference. `-printf` supports `%a`, `%c`, `%A@` and `%C@` alongside modification time fields. An unavailable timestamp displays as `-`. A missing reference timestamp stops setup. A predicate needing an unavailable timestamp skips the current entry with an error, even under negation. Ages accept fractions and `-daystart` measures subsequent `-mtime` and `-mmin` predicates from the next UTC midnight. `find -size` counts 512-byte blocks rounded up by default. Use `-size +1024c` for files larger than 1,024 bytes. `-fprint`, `-fprint0` and `-fprintf` open their reports in argument order before traversal, even when no path matches. Actions naming the same path share the stream. An earlier report may already be truncated if opening a later one fails. `-execdir` runs host commands in each match’s parent directory with `./name` arguments. Its `+` batches never span directories. It rejects relative or empty `PATH` entries and requires matching host identities when normalizing a parent containing `..`. Include `{}` explicitly in `-exec` arguments and add `\n` to `-printf` formats when you want a line terminator.

`readlink -f`, `-e` and `-m` normalize names lexically. Their results describe physical locations only on paths without symbolic links. The host cannot return link target text, so plain `readlink` fails. `du` reports apparent file lengths because allocation data is unavailable. The host controls permissions. `chmod +x` validates the request without changing permissions. `-f`, `--quiet` and `--silent` suppress file diagnostics while preserving failure status.

`cp`, `mv`, `mkdir` and `rm` accept unambiguous GNU long option prefixes such as `cp --rec`, `mkdir --par` and `rm --fo`. Options outside the supported subset still count toward ambiguity.

`cp -u` and `mv -u` compare modification times and skip files with equal or newer destinations. If the destination was absent, the transfer requires a new entry. An existing destination can change between comparison and replacement because the host does not provide a conditional replacement by version. Use `-n` or `--update=none-fail` for an unconditional no-overwrite check.

`rm -i` or `--interactive=always` asks for each file, directory descent and directory removal. `-I` or `--interactive=once` asks once for recursive removal or more than three operands. Replies use the same stdin and stderr rules as `cp -i`. A declined removal succeeds. `-f` cancels prompting and suppresses missing files. A later `-i` or `-I` cancels force. `--interactive=never` cancels prompting alone.

`cp -i` and `mv --interactive` prompt on stderr before overwriting. Each prompt consumes one reply from stdin through LF or EOF. Only a leading `y` or `Y` consents. Declining returns failure and leaves backups untouched. The last of `-n` and `-i` wins. A later `-f` cancels either for `mv` and leaves both choices alone for `cp`. Skips under `--update` need no reply.

`cp` and `mv` support `-b`, `--backup[=CONTROL]` and `-S SUFFIX`. The last suffix wins and enables backups. The default control (`existing`) advances an existing numbered series or uses a simple suffix (`~` by default). Use `simple` to replace a prior simple backup, `numbered` for exclusive names such as `file.~1~`, or `none` to disable backups. The command environment can supply `VERSION_CONTROL` and `SIMPLE_BACKUP_SUFFIX`. Backup options conflict with no-clobber.

Both commands accept unique prefixes for backup and update values. `cp --backup=nu a b` creates a numbered backup when replacing `b`. `mv --no-copy --update=old a b` uses host rename when `b` is missing or older, with no copy fallback. `--backup=n` and `--update=no` are ambiguous. Spell `--backup=none` carefully, as `--backup=no` also disables backups.

`cp` refuses to copy a file onto itself even with `-bf`. This differs from GNU's same-file backup shortcut. Host file identities are optional, and the command keeps its source protection in force for all backup modes.

`cp`, `mv` and `tar` share a complete directory listing across numbered backup decisions within a command. They update the highest version after each successful rename and refresh the listing on a collision. Unrelated concurrent additions may only be visible on a later listing.

Backup and replacement are separate host operations. The tool renames the old entry, requires a free destination and attempts to restore the saved entry on failure or cancellation. A competing arrival or partial write can leave both entries in place. There is no atomic multi-entry transaction. Use distinct sources and backup names, as the host may lack identity information for aliases.

`--strip-trailing-slashes` removes trailing slashes on explicit sources copied or moved into a directory. For a direct transfer, GNU `cp` keeps the directory requirement. `mv` strips when replacing an existing entry or using `-T`.

`mv -f` cancels a preceding `-n`. For `cp`, `-n` takes precedence in either order. Force uses the host's replacement operation. A failed copy never triggers a separate deletion of the destination. Recursive `cp` normally rejects symbolic links because the host cannot create them. `-H` follows links in explicit source operands, while `-L` follows links throughout the walk. The last of `-H`, `-L` and `-P` wins. Logical walks detect ancestor loops by directory identity and limit link traversal to 40 per branch. A closed verbose output stops further mutations, preserving completed operations.

## Archives and compression

`tar -t` escapes control characters and backslashes in names by default. Choose `--quoting-style=literal`, `escape`, `shell` or `c` for display. Selection uses the original name. `--numeric-owner` prints IDs and `--utc` requests UTC in detailed listings. Failure to open a `-T` list returns status 2 and preserves an existing archive.

`gzip` and `gunzip` read stdin with no operands or an explicit `-`. Use `-c` for stdout, `-k` to keep the input or `-t` to test compressed data. Normal decompression accepts zero padding. A single trailing nonzero byte is an incomplete signature and stops processing with status 1. Longer non-member garbage normally gives warning status 2 and keeps the decoded output. Forced stdout (`gunzip -fc`) copies a non-member suffix verbatim, including zero bytes. A recognized gzip signature still starts a new member. Fatal member errors stop processing later operands. Header checks precede overwrite decisions for named output.

`gzip -l` validates the stream and lists compressed and uncompressed sizes for streams without trailing data. `-v` adds progress or a detailed listing. `-q` suppresses listing headers and warnings. The last of `-q` and `-v` wins. `-n` makes the default omission of original names and times explicit. `-N` or `--name` opts into a UTF-8 basename and whole-second modification time for named inputs. The last of `-n` and `-N` applies. Times outside 1 through 4294967295 become zero with warning status 2. On decompression, `-N` uses the first member’s safe basename within the input directory. A different name supplied by the header requires a free destination even with `-f`. Paths, invalid UTF-8 and names matching the compressed input fail. `-lvN` uses the stored time when available. The host cannot restore filesystem timestamps. `-S .ext` sets the preferred suffix. When the literal input is absent, decompression tries that suffix, `.gz`, `.z`, `-z` and `.Z`. Explicit `.tgz` and `.taz` inputs produce `.tar` files. Use `gzip -kr dir` to compress regular files recursively while keeping the inputs. `gunzip -kr dir` selects recognized suffixes. Recursive walks skip incomplete directory listings and report symlinks without following them. With `-rf`, a file that would be replaced by a sibling is processed first. If two archives decode to the same path or the first file failed, the conflicting input is preserved and the command reports an error.

Named output requires a regular input. By default an occupied destination is skipped. Use `-f` to replace an existing regular file. Replacement uses a temporary sibling and rename after both streams close successfully. A final symlink and a known alias of the input are refused. With `gunzip -cf`, plain bytes pass through to stdout. Recognized compressed signatures still require valid data. The built-in decoder requires complete members and rejects trailing data, including zero padding.

`tar -acf out.tar.gz --exclude-vcs --exclude-backups --add-file=-notes src` creates a gzip archive and includes the literal file `-notes`. `--add-file` and `-C` take effect in order. `--verbatim-files-from` makes the literal list behavior explicit. `-a` selects gzip for `.gz`, `.tgz` and `.taz`. Recognized unsupported compression suffixes such as `.xz` fail before opening the destination. Other suffixes keep the requested format. `--no-auto-compress` cancels suffix detection and leaves explicit `-z` in effect.

`tar -cf out.tar --format=ustar --mtime=@0 a` sets the header format and member time. The default PAX writer uses plain ustar headers for short ASCII names with representable sizes and whole-second timestamps. `--posix`, `-H pax` and `--format=posix` explicitly request extended headers. Ustar requires a name of at most 100 UTF-8 bytes with an optional directory prefix of up to 155 bytes, sizes and whole epoch seconds from 0 through 8589934591. `--mtime` uses the bounded UTC date grammar at host timestamp precision. The last format and last time apply. `--ignore-failed-read` warns and continues on missing or denied inputs before copying. Partial reads, output failures and unclassified errors still fail.

`tar -cf out.tar --exclude-tag=skip src` keeps a marked directory and its `skip` entry. `--exclude-tag-under=skip` keeps only the directory and `--exclude-tag-all=skip` omits it too. Supply a single child name. The last matching marker rule before each input applies. The walk skips the remaining children without opening their payloads.

`tar --anchored` matches from the start of a member path. `--no-anchored` permits any component boundary. Requests default to anchored and exclusions to unanchored. `--no-wildcards-match-slash` keeps wildcards within a component. `--wildcards-match-slash` restores crossing separators. These choices apply to subsequent patterns and lists.

`tar -rf data.tar a` appends another occurrence of `a`. `tar -uf data.tar a` compares it with archived versions in order. Each archived member can satisfy one pending operand of the same spelling when the source is older or the same age. Dot prefixes such as `./a` are significant. Both can create a missing named archive. `tar -f data.tar --delete a` removes matching members. Use `--occurrence=2` to remove only the second match. These modes stage a sibling and require a regular, uncompressed archive with complete end records. They reject `-i`, `-O`, standard streams and concatenated archives. A missing delete request fails the entire rewrite. Unchanged updates and missing delete requests skip staging. Updates and deletions that change an existing archive reopen the same snapshot to replay the retained bytes. Before renaming a staged replacement, the tool checks the original archive for changes. When the host exposes a stable staging file identity during the write, the tool also checks that identity before publication or cleanup. Hosts that publish only on close may lack that identity. Validation and rename are separate host operations.

`tar -xf data.tar --backup` saves a replaced regular file as `name~` or advances its numbered backups. `--backup=simple`, `--backup=numbered`, `--backup=existing`, `--backup=none` and `--suffix=.bak` select the policy. An active backup takes precedence over skip and keep flags. Backups are limited to extraction. A replacement is staged and closed first. Publication uses separate host operations. A competing writer can prevent rollback, leaving the original at its backup path and a displaced earlier backup at an available `.undo` or `.undo.N` sibling.

`tar -tvf data.tar --full-time` includes seconds and available fractional digits in UTC. Extraction accepts archives created from `.`, including a `./` directory record. It counts dot components for `--strip-components` and removes them from the output path. Extraction leaves modification times, ownership and permissions to the host. `tar -m` (`--touch`), `--no-same-owner`, `--no-same-permissions`, `unzip -D` and `-DD` explicitly request host defaults. `unzip -b` resets earlier `-a` conversions. A later `-aa` enables conversion for every member again.

`tar -i` or `--ignore-zeros` reads concatenated archives by skipping aligned zero headers. It preserves zero-filled member data. `tar` detects gzip in named archives. On creation, `--sort=name` sorts directory children by UTF-8 bytes and keeps the original operand order. `--sort=none` restores host order. The last `--one-top-level=DIR` places selected files beneath a relative extraction directory. Omit `=DIR` to derive it from a `.tar`, `.tar.gz`, `.tgz` or `.gz` basename. Use `--occurrence=N` to select the Nth occurrence of each requested member when listing or extracting. A bare `--occurrence` selects the first, and zero selects all. Repeat `-X FILE` to accumulate LF-delimited exclusions. By default exclusions are globs and requested member names are literal. Use `--wildcards` or `--no-wildcards` and `--ignore-case` or `--no-ignore-case` before the patterns or lists they affect. Use `-z` for compressed stdin. Repeated `-C` options change the base directory for subsequent operands. The archive and list filenames remain relative to the caller’s working directory. File lists are literal, with `--null` selecting NUL as the delimiter for subsequent lists.

`zip reports a` writes `reports.zip`. A dot anywhere in the final component suppresses the suffix. When reading, `unzip` and `zipinfo` try the literal name first, then append `.zip` or `.ZIP` if it is absent. Use `-` for standard input or output.

`zip -q out.zip -` streams stdin into a single member named `-`, even when the operand repeats. Use `./-` for a file with that name. `-@` reads the filename list first and adds listed files before explicit operands. A `-` member in either group then receives empty input. Filters and collisions are checked before reading the payload. `zip -d` always treats `-` as a member pattern.

`zip` selects inputs before opening the output. It skips unmatched operands by default. Use `-MM` to require every operand to exist, or `-rD` to store a tree without directory entries. Conflicting member names, including collisions under `-j`, fail even during updates. A read or write failure can leave partial output on stdout or in a new file.

Check exclusions when using `zip -j`. Info-ZIP drops directory components of each `-i` and `-x` pattern, then matches it against the full source name. For example, `zip -jr t.zip dir -x dir/x.txt` still archives `dir/x.txt` as `x.txt`. Use `-x '*.txt'` to exclude text files throughout the tree. The same rule applies to patterns loaded with `@FILE`.

`zip -l` or `--to-crlf` expands every LF in text, including an LF after CR. `-ll` or `--from-crlf` folds CR LF to LF and drops a final CR or DOS EOF byte. The last conversion wins, so `-l -l` expands while `-ll` folds. Conversion samples the first input block of each new member for binary control bytes. Interior CR and DOS EOF bytes survive arbitrary host read boundaries. Retained archive members bypass conversion.

`zip -n .txt:.bin t.zip a.txt b.bin` stores matching names without deflation. The last `-n` or `--suffixes` replaces the case-sensitive default `.Z:.zip:.zoo:.arc:.lzh:.arj`. Use `-n :` to clear it. A final level 9 ignores suffixes and `-0` forces storage across later levels. `-X` or `--strip-extra` explicitly requests the default omission of optional extra fields, including on rewritten retained entries. Retained entries keep their storage method.

`zip -du t.zip a` reports uncompressed sizes. `-du` or `--display-usize` is a single progress flag. The last of `-du` and `-du-` controls size reporting, and `-q` suppresses it. Sizes come from the captured metadata. Unknown file sizes appear as `?` and stdin as `0`. Separate `-d -u` actions conflict.

`zip -u t.zip a b` adds missing names and replaces entries whose source is newer. `-f` only replaces existing names. With no file operands, both check the archive’s relative names beneath the working directory. Pattern operands select existing archive names. Unchanged archives return 12. Timestamps use UTC DOS fields with two-second precision. Odd seconds round up.

`zip -dd t.zip a` adds or replaces `a`. `-dd` is one progress option, also spelled `--display-dots`. UnixTools emits one dot per 10 MiB of each source, followed by a newline for files that produced dots. It omits Info-ZIP’s per-file summaries. Dots go to stdout for a named archive and stderr for a streamed archive, unless both share the archive descriptor. `-q` suppresses dots. Two separate `-d` flags conflict. `-ddd` combines the progress flag with one deletion.

`zip -d t.zip 'logs/*'` removes matching archive members without reading source files. A directory name alone removes its entry. Quote wildcards to select its children. No matches leave the archive untouched and return 12.

`zip` updates an existing regular archive through an exclusively created sibling. It checks retained members against archive policy and verifies their contents before renaming the closed replacement. Recompression can change extra metadata. Coordinate concurrent writers in the host because rename cannot check that the original version is still current.

For `unzip -d DIR`, the host resolves the directory components in order. Extraction can create the final directory and the selected member directories beneath it. The parent of `DIR` must already exist. Freshening with `-f` creates no directories.

Put operation and overwrite options before the archive name. In `unzip -o data.zip`, `-o` enables replacement. In `unzip data.zip -o` it selects the member named `-o`. Both `unzip` and `zipinfo` recognize `-x` after the archive to begin exclusions. The first `-d DIR` for `unzip` may also follow the archive. A subsequent `-d` there and the word after it are patterns. After the archive name, `--` matches the member named `--`. Use `[-]x` to match a literal `-x`. A destination following an exclusion list ends that list.

ZIP patterns match entire member names, including directory separators. Quote wildcards in shell commands, for example `unzip -p data.zip 'reports/*.txt'`. By default, `unzip` skips occupied destinations, warns and returns 1 while continuing with other members. Use `-o` to replace files or `-n` to skip them silently. Before the archive, `--o` undoes one `-o` and `--n` clears all earlier `-n` flags. A trailing dash in `-o-` leaves overwrite enabled and reverses the next overwrite switch. A pre-archive `-x` requests ordinary extraction. After the archive, `-x` introduces exclusions. This also applies when `-j` maps several members to the same name. The command never reads answers to prompts. For tar, use `--skip-old-files` to skip occupied destinations. Use `--keep-newer-files` to warn and keep regular files with equal or later modification times. Older regular files are replaced via a temporary sibling after a second metadata check. The host cannot make the check and rename atomic. Final links and special files are refused in this mode.

`unzip -L` lowercases ASCII letters for legacy archive origins such as DOS. `-LL` applies this to all names before matching. `-a` converts marked text entries to LF and removes DOS end markers. `-aa` converts every selected payload. The default preserves bytes. Both options accept separate repeats.

`unzip -B data.zip` saves the existing regular file at the first free `name~`, `name~1`, `name~2` and so on. With `-o`, it replaces `name~`. `-n` disables `-o` but leaves `-B` active. `--B` cancels all preceding `-B` flags. Backup extraction verifies each member before publishing it and uses the same recovery procedure as tar.

`unzip -u` selects missing files and files older than their archive entries. `-f` selects only older files and takes precedence over `-u`. Add `-o` to authorize replacement. `-n` conflicts with `-f`. The time comparison uses whole seconds from a local ZIP Unix timestamp field when present and otherwise uses DOS two-second resolution in UTC. A missing `-d` directory stays absent under `-f`.

Use `unzip -Z1` or `zipinfo -1` for one member name per line. `unzip -l` prints a table and `-ll` or `-v` adds methods, compressed sizes and checksums. `unzip -c` prints member names and contents, while `-p` emits only the bytes.

A failed integrity check can occur after some bytes have reached the destination. Use `unzip -t` to verify an archive before extraction. Use `-tq` for a summary or `-tqq` to suppress successful output.

## Live FIFO inputs

For a FIFO path, return `FilePathKind.Fifo` from inspection and `FileSnapshotResult.NotFile(FilePathKind.Fifo)` when capture is requested. Neither operation should start reading or wait for a writer.

Implement `IShellHost.OpenFifoAsync` to accept explicit FIFO operands. Honor the original traversal and final-link policy, support cancellation while waiting for a writer, and return a sequential descriptor with unknown length. The command owns the descriptor until close. Hosts without FIFO support can keep the default rejection. Recursive searches skip FIFOs and never prefetch them.

## Search

`rg -p` or `--pretty` enables color, headings and line numbers. Later `--color=never`, `--no-heading` and `-N` each cancel one setting.

`grep -F`, `rg -F` and `rg --files` work with the default registry. For regex searches supply an [IUnixSearchRegexEngine](https://github.com/Lokad/UnixTools/blob/master/src/Lokad.UnixTools/IUnixSearchRegexEngine.cs). The example below uses the optional PCRE.NET provider.

```csharp
using Lokad.UnixTools;
using Lokad.UnixTools.Examples;

var options = UnixToolOptions.Default
    .WithSearchRegexEngine(PcreNetSearchRegexEngine.Instance)
    .WithSearchBinaryExtensions([".png", ".zip"])
    .WithRgMaxSearchFiles(250);
var search = UnixToolRegistry.CreateAll(options).Select("grep", "rg");
```

For managed grep selection and counting, use [`Utf8RegexSearchEngine`](https://github.com/Lokad/UnixTools/blob/master/examples/utf8/Utf8RegexSearchEngine.cs) with [Lokad.Utf8Regex.Posix](#regular-expression-providers). It calls `Utf8PosixRegex.IsMatch` once per expression until one matches the record. A line containing both `ERROR` and `WARN` contributes one to `grep -Ec 'ERROR|WARN'`.

The adapter supports the profile's GNU basic and extended syntax, including `-i`. Use `new Utf8RegexSearchEngine(PcreNetSearchRegexEngine.Instance)` to delegate `rg`, Perl patterns, `-w`, `-x`, match extraction and unsupported syntax to PCRE.NET. Without a fallback, these requests return compilation errors. Malformed input bytes are replaced only in the matching subject. Grep keeps the original bytes for output.

`IGrepRegex.CountMatchingRecords` counts matching records in a borrowed window. The default calls `IsMatch` on each complete record without copying it. The PCRE.NET example overrides this for short ASCII alternatives. Providers report the consumed byte count even on failure so a shared input can resume after the failing record. Grep retains any incomplete suffix.

Both fixed strings and the PCRE.NET provider support `grep -bo`. A custom regex provider must return slices of the supplied record for this mode, since a copy cannot identify which occurrence matched. The command reports an error if it cannot recover the offset.

`grep -y` is an alias for `-i`. The last of `-i`, `-y` and `--no-ignore-case` selects the case mode. `grep -NUM` sets the same context as `-C NUM`. Explicit `-A` and `-B` override their respective sides. `-T` uses the known input size for numeric prefixes and adds a tab before content. `--line-buffered` sends each output record separately, including individual `-o` matches. `-U` preserves CR bytes. `--color=always` and `--colour=always` emit ANSI highlighting for matches and prefixes. A bare color flag also forces color. A final `never` or `auto` leaves pipe output plain. `-D skip` skips explicit FIFOs and device entries.

Like GNU grep in the C locale, grep preserves selected bytes even when they are invalid UTF-8. By default, NULs in the current read window indicate binary data. Use `-a` to treat NULs as text or `-z` to use NUL as a record delimiter. Output from earlier windows can precede a binary match diagnostic.

By default, no extensions are classified as binary and there is no file count limit. `grep -I` and recursive `rg` searches can skip configured extensions without opening the files. An explicit binary operand to `rg` produces a match summary unless text mode is requested. Archive exclusions and `file` hints are independent of search policy.

Use `rg --max-bytes N` to search the first N bytes of each input after decompression and before text decoding. A byte order mark counts towards this limit. Auto mode preserves malformed UTF-8 bytes. Explicit `-E utf-8` replaces incomplete or invalid sequences with U+FFFD. Use `--max-filesize` to skip large files altogether.

For `rg`, regular files keep NUL bytes within lines. Streamed input such as stdin, gzip data and explicitly decoded text treats them as additional record boundaries during binary detection. A complete line from an earlier read window can appear before the binary summary. Use `-a` to keep raw NUL bytes or `--null-data` to delimit records with NUL.

Use `rg --files -g '*.{cs,txt}' -G 'generated*' src` to list C# and text files under `src` except names starting with `generated`. `-G` / `--glob-not` reverses the selection of its pattern. The last matching glob wins, with `--iglob` patterns applied after the `-g` / `-G` group. Backslash quotes special characters. The 1 MiB and 4,096 pattern limits include intermediate brace expansions.

Use `rg --type-list` to see the file types from ripgrep 16.0.0. `-t NAME` includes a type and `-T NAME` excludes it. The last matching selector wins. `--type-clear NAME` removes a definition. Repeat `--type-add 'src:*.cs'` or use `--type-add src:include:cs,py` to combine definitions. Includes copy the named types at that point. Selectors use the final definitions. Type filters apply to discovered files and leave explicit operands alone.

`rg --no-ignore-global` is accepted. The host never reads global Git configuration. `rg --sort=path` sorts directory entries and keeps explicit operands in command-line order. `rg --sortr=path` also sorts the explicit operands in descending byte order. Both retain duplicates.

`rg --sort=modified` orders siblings from oldest to newest and `--sortr=modified` reverses that order. Both use the times supplied in directory listings. Entries without times follow the dated entries. Equal and unknown times retain discovery order.

`rg --vimgrep` prints one full line per occurrence with filename, line number and one-based byte column. `-I`, `-N` and `--no-column` disable these fields individually. `-o` prints just the matches. Counts and JSON events keep their normal grouping.

`rg --passthru` prints nonmatching lines as context. A later `-A`, `-B` or `-C` returns to bounded context. `--stop-on-nonmatch` stops a line search after its first run of matches. As in ripgrep, an optimized inverted search (`-v`) can consume one excluded line as part of the first matching run and print a second run. Results can depend on whether the first selected line came from stdin’s initial encoding probe. The later of `-U` and `--stop-on-nonmatch` wins. Disabling multiline does not restore an earlier stop request. Use `rg -U 'a\nb'` to match across lines or `rg -F 'a\nb'` to look for a literal backslash and `n`. `rg -U --multiline-dotall 'a.b'` also matches across the newline. The last of `--multiline-dotall` and `--no-multiline-dotall` selects the default for dot, independently of `-U`. Inline modifiers still apply. Custom providers must honor `RgRegexOptions.MultilineDotall` or reject that mode. `--trim` leaves reported byte columns unchanged. `--heading` groups results under the filename when filename output is enabled. Customize text output with `--path-separator`, `--field-match-separator`, `--field-context-separator` and `--context-separator`. Separators accept `\t`, `\n`, `\r`, `\0`, `\\` and `\xNN` byte escapes. `--no-context-separator` removes the group separator record entirely.

`rg -r TEXT` or `--replace TEXT` replaces each printed occurrence. The last template wins. Quote `'$0'` or `'${0}'` for the matched bytes and `'$$'` for a literal dollar sign. JSON retains the input and adds a replacement to each submatch. Numbered and named captures beyond the whole match require a richer provider and are rejected.

`rg --crlf` recognizes CRLF while preserving original records and byte positions. Newly terminated records use CRLF. A later `--null-data` switches to NUL framing. Regex providers receive the selected convention through `RgRegexOptions.Crlf` and `RgRegexOptions.NullData`.

Use `rg --stats pattern src` to append counts and elapsed times. With `-q` this still searches all selected files for the totals. A later `--no-stats` disables the text report. JSON output always includes its own statistics.

Use `rg --json` for ripgrep-style JSON Lines events. Each matching input has `begin` and `end` events around the `match` and `context` records. A final `summary` includes totals even when nothing matched. Paths, lines and submatches use `text` for UTF-8 or Base64 in `bytes` for malformed input. Offsets count bytes after decoding. Configured binary extensions still suppress payloads unless you use `-a`.

Use `rg --json-flat` for the original UnixTools JSON format. It emits one flat object per output record with `type`, `path`, `line_number` and `line`, or a `binary_match` object with `path` and `nul_offset`. Line text includes a final LF and replaces malformed UTF-8.

`rg --no-config --color=never --engine=default pattern src` uses the configured search provider. The last of `--engine=default`, `--engine=pcre2`, `-P` and `--no-pcre2` selects its mode. Use `--color=always` or `--color=ansi` to force ANSI escapes in text output. Pipes stay plain with `--color=auto` or `never`. The last choice wins. No process configuration is read. `--messages` restores file diagnostics after `--no-messages`.

`--unrestricted` counts together with `-u`, up to three occurrences. They disable local ignore files, include hidden entries and enable binary search, in that order. `--ignore-file-case-insensitive` folds ASCII case in local rules until reversed with `--no-ignore-file-case-insensitive`. Explicit `--ignore-file` patterns remain case-sensitive.

Recursive `rg` searches apply local `.rgignore`, `.ignore`, `.gitignore` and `.git/info/exclude` files in that priority order, starting at each search root. Git rules need a `.git` marker in the visited tree unless `--no-require-git` is set. Only a local `.git` directory enables `info/exclude`. Use `--no-ignore-exclude` to disable it and `--ignore-exclude` to restore it while VCS rules are enabled. Command-line globs take precedence. Each control file is limited to 1 MiB and 4,096 lines. Read or close failures skip that subtree and report status 2. Use `--no-ignore` to skip these reads. `--no-ignore-parent` explicitly selects the existing search boundary. Even with `--ignore`, UnixTools never discovers control files above a search root or reads user-wide Git settings. `--ignore-parent` is unsupported.

Repeated `rg --ignore-file FILE` options add lower-priority rules in command order, relative to the working directory. `--no-ignore` only disables local discovery. Use `--no-ignore-files` to disable explicit files. The host resolves only named operands and control files inside visited directories. An absent explicit file produces a warning. `--no-ignore-messages` suppresses it and `--ignore-messages` restores it unless `--no-messages` is active. A failed read or close stops discovery with status 2.

The inclusive limit counts files selected for content search after filtering. It excludes pattern files, standard input and `rg --files`. Exceeding it returns status 2 and preserves earlier output. Use the execution cancellation token to impose a deadline.

## Bash integration

The optional [Bash host adapter](https://github.com/Lokad/UnixTools/blob/master/examples/BashHostAdapter.cs) lets a Bash interpreter use the same host as UnixTools. Add `Lokad.Bash` 0.1.0 to the application that runs scripts and include the adapter source there. Supply an `IShellHost` with the desired command registry, `IBashHostStreams` for pipes and terminal checks, and the interpreter's timing provider.

Lokad.Bash 0.1.0 always applies `pipefail`. A downstream reader closing early makes `grep` and `cut` return 141 silently, as with Bash's default SIGPIPE handling. A host running without `pipefail` should use the last stage's status. The adapter passes each command status through to the interpreter.

Bash handles builtins before consulting the command registry. For example, in a script run with `Lokad.Bash` 0.1.0, use `/usr/bin/echo` to select the UnixTools implementation with grouped `-n`, `-e` and `-E` options.

The adapter preserves imported Bash state for nested executions and shares the host's memory budget and Bash's argument-copy allowance. The portable hosting contracts and helpers were adapted from the MIT-licensed [Lokad.Bash 0.1.0 source](https://github.com/Lokad/Bash/tree/878fa7c88c261007b01fd5e2d13d4f4f168ee7df/src/Lokad.Bash).

## Regular expression providers

Pattern addresses and substitutions in `sed` and pattern numbering in `nl` require an application-supplied `IUnixRegexEngine`. Other operations in both commands work with `UnixToolRegistry.All`.

The package includes the [PCRE.NET providers](https://github.com/Lokad/UnixTools/tree/master/examples) as optional source under `regex/`. Only applications using these providers need PCRE.NET. To enable them, update the UnixTools reference in your application and add the other two items. Set package versions in the project or through central package management.

```xml
<ItemGroup>
  <PackageReference Include="Lokad.UnixTools" GeneratePathProperty="true" />
  <PackageReference Include="PCRE.NET" />
  <Compile Include="$(PkgLokad_UnixTools)/regex/*.cs" LinkBase="Regex" />
</ItemGroup>
```

For a managed grep provider alone, use the following references and select `UnixToolOptions.Default.WithSearchRegexEngine(new Utf8RegexSearchEngine())` with the namespaces shown in [Search](#search).

```xml
<ItemGroup>
  <PackageReference Include="Lokad.UnixTools" GeneratePathProperty="true" />
  <PackageReference Include="Lokad.Utf8Regex.Posix" />
  <Compile Include="$(PkgLokad_UnixTools)/regex/GrepRegexInput.cs" LinkBase="Regex" />
  <Compile Include="$(PkgLokad_UnixTools)/regex/utf8/*.cs" LinkBase="Regex" />
</ItemGroup>
```

The [package smoke test](https://github.com/Lokad/UnixTools/tree/master/tests/Lokad.UnixTools.PackageSmoke) uses both providers with PCRE.NET 1.4.0 and Lokad.Utf8Regex.Posix 0.6.0. It includes `regex/**/*.cs` once. The UnixTools library itself depends on neither provider.

To try a PCRE.NET substitution, supply your `IShellHost` with text on its standard input.

```csharp
using Lokad.UnixTools;
using Lokad.UnixTools.Examples;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Commands;

var options = UnixToolOptions.Default.WithRegexEngine(PcreNetUnixRegexEngine.Instance);
var registry = UnixToolRegistry.CreateAll(options).Select("sed", "nl");
var invocation = new CommandInvocation("sed", [ShellValue.FromText("s/old/new/g")],
    ShellPath.Root, [], FileDescriptor.StdIn, FileDescriptor.StdOut, FileDescriptor.StdErr);
await registry.Factories["sed"](invocation).ExecuteAsync(host, cancellationToken);
```

The provider receives pattern and subject bytes. Capture coordinates are byte offsets and lengths in the original record. UnixTools owns command parsing, replacement assembly, and the lifetime of each compiled handle. The provider owns compiled storage and match limits. For regex searches with `grep -bo`, the provider must return matched slices of the input record so the command can determine byte offsets unambiguously.

The optional `IUnixCaseInsensitiveRegexEngine` interface enables `sed` substitutions with `i` or `I` and addresses such as `/error/Ip`. The sample provider also implements the optional `IUnixSedRegexEngine` for GNU word and space escapes (`\b`, `\w`, `\s`) and multiline matching. For example, `sed 'N;s/^/x/mg'` prefixes both lines. The `m` or `M` substitution flag and the `M` address modifier make anchors match at LF boundaries and exclude LF from dot and negated bracket expressions. Unsupported modifiers fail before input processing. A provider implementing `IUnixSedRegexEngine` receives every sed expression, including those without modifiers.

In UTF-8 mode the example provider preserves malformed bytes and allows `$` to match after an invalid tail. Empty matches preserve complete Unicode scalars and can skip continuation bytes inside a malformed sequence. Use byte mode to expose each byte separately.

For `sed` and `nl`, `WithRegexEngine(engine)` selects UTF-8 scalar matching. Use `WithRegexEngine(engine, UnixRegexTextMode.Bytes)` for byte-wise matching in the style of the C locale. The sample provider preserves malformed subject bytes as nonmatching input in UTF-8 mode. Adapters for engines with a valid-UTF-8 precondition must handle malformed input before calling the engine.

## Build

Install the SDK pinned in `global.json` and the .NET 10 runtime to run both test targets.

```sh
dotnet restore Lokad.UnixTools.slnx --locked-mode
dotnet test Lokad.UnixTools.slnx -c Release --no-restore
dotnet pack src/Lokad.UnixTools/Lokad.UnixTools.csproj -c Release --no-restore
```

See the [Linux comparison guide](https://github.com/Lokad/UnixTools/blob/master/docs/BENCHMARKS.md) for the 40 command and pipeline workloads, verification, timings and host diagnostics.

Run `dotnet run --project benchmarks -c Release -f net11.0` or substitute `net10.0` to measure managed allocation for long `cut` records and short `tail` reads. The benchmark runs separately from the tests and prepares each host outside the measurement. The process reports the median of five runs after a warmup.

CI runs Bash pipelines for `head`, `grep` and `rg` on each target framework using the packed library and an isolated NuGet cache.
