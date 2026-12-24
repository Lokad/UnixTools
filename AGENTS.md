# Lokad.UnixTools

These instructions apply to the entire repository.

- Install the .NET 10 runtime alongside the SDK from `global.json`. Run `dotnet test Lokad.UnixTools.slnx -c Release`.
- Verify checked-in dependency locks with `dotnet restore Lokad.UnixTools.slnx --locked-mode`.
- Pack the library in Release. The Windows and Linux CI jobs retain test and package artifacts.
- Keep command effects behind `IShellHost`. The host owns files, pipes, command dispatch, and resource admission.
- Use Bash and GNU utilities on Linux as the behavioral reference. Fix compatibility issues before optimizing performance.
- Optimize for content-addressed storage (CAS), the production target. Use ordinary tmpfs files as a benchmark control to distinguish storage costs from command overhead.
- Preserve raw bytes, LF-only records, link and path traversal semantics, cancellation, descriptor ownership, and partial I/O outcomes.
- Use the registry for tool selection and `UnixToolOptions` for consumer policy. Use synthetic fixtures and keep product-specific data and naming out of this repository.
- Version dependencies centrally. Keep documented examples aligned with the public package.

## C# guidelines

- Model expected failure with an explicit result or a non-throwing `Try` method. A throwing API can wrap it.
- Require method and constructor arguments. Use an explicit overload for a common shorthand.
- Prefer non-nullable contracts and precise domain types. Use nullable types for genuine absence. Validate external inputs and avoid the null-forgiving operator.
- Encode invariants at construction and I/O boundaries. Keep core APIs strongly typed.
- Use read-only interfaces for borrowed immutable collections. Copy input when the owner needs a retained snapshot.
- Keep single-caller helpers local. Document expectations for interface and virtual method implementations.
- Identify owners and pending users of buffers, descriptors, and shared state. Maintain cancellation and failure ordering, release owned resources, and keep background work from blocking latency-sensitive owners.
- Update local call sites together. Treat changes to shipped public APIs as compatibility decisions.
- Test visible output, effects, failure handling, and cleanup.
- Declare test-only friend assemblies in source when needed.
