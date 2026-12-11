# SQL Script Runner

SQL Script Runner is an open-source desktop app for macOS, Windows and Ubuntu.
It runs a folder of T-SQL Scripts against one SQL Server database in parallel.
It stops safely on failure, and it can Resume the same Run.

The terms with a capital letter are in [GLOSSARY.md](GLOSSARY.md).

## Install and first run

Download the package for your OS from the GitHub Releases page.
The packages have no code signature from a known publisher, so each OS shows a warning on the first run.

| OS | Package |
|---|---|
| Windows (x64) | `SQLScriptRunner-win-x64.zip` |
| macOS (Apple Silicon) | `SQLScriptRunner-osx-arm64.zip` |
| Ubuntu (x64) | `SQLScriptRunner-linux-x64.tar.gz` |

### Windows

1. Extract `SQLScriptRunner-win-x64.zip`.
2. Open the `SQLScriptRunner` folder.
3. Start `SQLScriptRunner.exe`.
4. If SmartScreen shows a warning, select **More info**.
5. Select **Run anyway**.

### macOS

1. Extract `SQLScriptRunner-osx-arm64.zip`.
2. Open `SQLScriptRunner.app` one time. macOS blocks the app.
3. Open **System Settings > Privacy & Security**.
4. Select **Open Anyway**.

### Ubuntu

1. Extract the package: `tar -xzf SQLScriptRunner-linux-x64.tar.gz`
2. Go to the folder: `cd SQLScriptRunner`
3. Start the app: `./SQLScriptRunner`

## Limits

### One operator

The app is a single-operator tool.
All state is in the Workspace file.
A different Workspace sees no history.

### Move or copy a Workspace

Close the Workspace before you move or copy it. A closed Workspace is one file.

A Workspace is one file with the extension `.ssrw`.
While the Workspace is open, the files `-wal` and `-shm` are next to it.
These files must stay with the Workspace.
The app does not detect a Workspace that you moved without its `-wal` file.

### Scripts must be safe to run again

A Script always starts again from its first Batch.
This occurs at a Resume, at a deadlock retry and in a new Run.
Thus each Script must be safe to run again.

The app does not put a Script in a transaction.
Transaction handling is the work of the Script author.

### Force stop

Force stop closes the connection and does not guarantee that the Batch stops on the server.

### Microsoft Entra ID

- On macOS and Ubuntu, the app keeps the sign-in in memory only. Sign in one time for each app launch.
- Sign-in needs a desktop session. It does not work in a session with no desktop, for example `sudo` or SSH.

## For developers

The app uses .NET 10 and Avalonia.

### Devcontainer

Develop in the devcontainer (`.devcontainer/`).
It gives the .NET SDK and a SQL Server 2025 instance at `localhost,1433`.

On Apple Silicon, use Docker Desktop with the Apple Virtualization framework and Rosetta on.
Microsoft does not support SQL Server in this configuration.
CI on Ubuntu is the source of truth.

### Build and test

```
dotnet build SQLScriptRunner.sln
dotnet test --solution SQLScriptRunner.sln
```

### Test connection variable

The integration tests read the connection string from the environment variable `SQLSCRIPTRUNNER_TEST_CONNECTION`.

- If the variable is not set, the integration tests skip.
- If the variable is set and the server is not reachable, the integration tests fail.

The devcontainer and the CI integration job set the variable.

### Avalonia DevTools (`avdt`)

`avdt` is a global tool. Do not add it as a local tool.
Install it with this command:

```
dotnet tool install --global AvaloniaUI.DeveloperTools
```

## License

MIT. See [LICENSE](LICENSE).
