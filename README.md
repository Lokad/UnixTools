# Lokad.UnixTools

Unix-style commands for .NET 10 and .NET 11 applications with host-controlled I/O. The application registers factories and supplies an `IShellHost` for filesystem, descriptor, and command effects.

## Commands

| Area | Commands |
| --- | --- |
| Files, paths, and directories | `basename`, `chmod`, `cp`, `dirname`, `du`, `file`, `find`, `ls`, `mkdir`, `mv`, `readlink`, `rm`, `rmdir`, `stat`, `tree` |
| Text and streams | `cat`, `column`, `cut`, `echo`, `fold`, `head`, `iconv`, `join`, `nl`, `paste`, `printf`, `sed`, `sort`, `split`, `tail`, `tee`, `tr`, `uniq`, `wc` |
| Comparison | `cmp`, `comm`, `diff`, `sdiff` |
| Archives and compression | `gunzip`, `gzip`, `tar`, `unzip`, `zip`, `zipinfo` |
| General utilities | `date`, `expr`, `seq`, `which`, `xargs` |

Commands support subsets of their Unix counterparts. Text record processing uses LF. Hosts decide which commands to make available, including commands launched through `find -exec` and `xargs`.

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

Register the selected `Factories` with the host under their bare command names. Each factory accepts a `CommandInvocation` and returns an `IShellTool` whose `ExecuteAsync` receives the host and cancellation token. See [IShellHost](src/Lokad.UnixTools/IShellHost.cs) for the read and filesystem contracts.

Extensions are case-insensitive and include the leading dot. During creation, `tar` and `zip` report an error when a selected non-directory member has a rejected extension. The policy applies to explicit operands, recursive traversal, and input lists. Streamed output may already contain earlier members. Use `WithArchiveRejectionText` to explain the host policy in diagnostics and help. `file` appends a matching hint to generic binary `data`. Recognized signatures and text retain their usual descriptions.

## Bash integration

The optional [Bash host adapter](examples/BashHostAdapter.cs) lets a Bash interpreter use the same host as UnixTools. Add `Lokad.Bash` 0.1.0 to the application that runs scripts and include the adapter source there. Supply an `IShellHost` with the desired command registry, `IBashHostStreams` for pipes and terminal checks, and the interpreter's timing provider.

The adapter preserves imported Bash state for nested executions and shares the host's memory budget and Bash's argument-copy allowance. The portable hosting contracts and helpers were adapted from the MIT-licensed [Lokad.Bash 0.1.0 source](https://github.com/Lokad/Bash/tree/878fa7c88c261007b01fd5e2d13d4f4f168ee7df/src/Lokad.Bash).

## Regular expression providers

Pattern addresses and substitutions in `sed` and pattern numbering in `nl` require an application-supplied `IUnixRegexEngine`. Other operations in both commands work with `UnixToolRegistry.All`.

To try a substitution, add `PCRE.NET` to your application and include [PcreNetUnixRegexEngine.cs](examples/PcreNetUnixRegexEngine.cs) and [PosixRegexDialect.cs](examples/PosixRegexDialect.cs). Supply your `IShellHost` with text on its standard input.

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

The provider receives pattern and subject bytes. Capture coordinates are byte offsets and lengths in the original record. UnixTools owns command parsing, replacement assembly, and the lifetime of each compiled handle. The provider owns compiled storage and match limits.

`WithRegexEngine(engine)` selects UTF-8 scalar matching. Use `WithRegexEngine(engine, UnixRegexTextMode.Bytes)` for byte-wise matching in the style of the C locale. The sample provider preserves malformed subject bytes as nonmatching input in UTF-8 mode. Adapters for engines with a valid-UTF-8 precondition must handle malformed input before calling the engine.

## Build

Install the SDK pinned in `global.json` and the .NET 10 runtime to run both test targets.

```sh
dotnet restore Lokad.UnixTools.slnx --locked-mode
dotnet test Lokad.UnixTools.slnx -c Release --no-restore
dotnet pack src/Lokad.UnixTools/Lokad.UnixTools.csproj -c Release --no-restore
```

CI runs a Bash pipeline on each target framework using the packed library and an isolated NuGet cache.
