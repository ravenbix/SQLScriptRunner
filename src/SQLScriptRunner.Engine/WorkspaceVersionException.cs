using System;

namespace SQLScriptRunner.Engine;

/// <summary>The Workspace has a newer schema version than this app can open.</summary>
public sealed class WorkspaceVersionException(string path)
    : Exception($"The Workspace '{path}' is from a newer version of SQL Script Runner.");
