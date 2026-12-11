using System;
using System.IO;

namespace SQLScriptRunner.Engine;

/// <summary>Lock held: a different app instance has the Workspace open.</summary>
public sealed class WorkspaceLockedException(string path, Exception inner)
    : IOException($"The Workspace '{path}' is open in a different SQL Script Runner window.", inner);
