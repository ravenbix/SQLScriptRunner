# .NET 10 with Avalonia, not Tauri

The tool is built with .NET 10 and Avalonia, and version 1 runs on Windows, macOS and Linux. Windows sign-in is available only on Windows. Its core needs are to stream PRINT messages while a script runs, to cancel a running script on the server for Force stop, and to support integrated sign-in. Microsoft.Data.SqlClient supports all three today. The Rust SQL Server drivers that Tauri would use do not support them reliably.

## Considered Options

- **Tauri 2**: it has a web UI and a small installer. We rejected it because `tiberius` is unmaintained, its fork `tiberius-ng` is new, and Microsoft's `mssql-rs` is a protocol layer, not a finished driver. Tauri with a .NET sidecar would give us two runtimes and IPC to build and ship.
- **WPF**: it is a mature UI framework, but it runs only on Windows.
