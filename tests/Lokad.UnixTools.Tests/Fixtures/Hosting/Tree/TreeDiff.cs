using System;
using System.Collections.Generic;

namespace Lokad.UnixTools.Tree;

/// <summary>
/// Summarizes filesystem changes between the initial tree and the current state.
/// </summary>
/// <remarks>
/// Diffs are designed for host visibility per requirements and include file content sources
/// for created or modified files. When generated from a single tree, the content sources
/// do not rely on fallback semantics.
/// </remarks>
public readonly record struct TreeDiff(IReadOnlyList<DiffTreeChange> Changes);
