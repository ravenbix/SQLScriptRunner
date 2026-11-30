# The operating system holds the key for remembered passwords

A remembered SQL login password is stored encrypted in the SQLite database, and the operating system holds the key. On Windows, DPAPI encrypts the password for the current user, so no key is stored. On macOS, a random key is kept in the Keychain. On Linux, the key is kept in the Secret Service (`libsecret`). If Linux has no secret service, the tool does not remember passwords and asks for them each time. We use native calls, not a package.

## Considered Options

- **Key file in the data folder** (mode 600): it needs no platform code, but a copy of the folder, such as a backup, holds both the key and the passwords.
- **Master password per session**: it is strong, but it adds a prompt every time the tool starts.
