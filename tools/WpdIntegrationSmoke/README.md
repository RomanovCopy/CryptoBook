# WPD integration checks

Build the app and the integration tool with the locked dependencies:

```powershell
dotnet restore tools/WpdIntegrationSmoke/WpdIntegrationSmoke.csproj --locked-mode
dotnet build tools/WpdIntegrationSmoke/WpdIntegrationSmoke.csproj -c Release --no-restore
dotnet run --project tools/WpdIntegrationSmoke/WpdIntegrationSmoke.csproj -c Release --no-build --no-restore -- --device "Galaxy Tab S7+" --decryption-only
```

`--device` selects a device by its displayed name when several portable devices
or card readers are present. Use `--storage` with a displayed storage name when
the device exposes several storage containers. Omit `--decryption-only` to also
run the existing raw transfer, directory, rename, and move checks.

Use `--replacement-only` for the file operation coordinator. This checks cancellation
after a real upload and after both renames, a same-size source change, replacement
by copy and by move, a move within one device and a move back to an occupied
Windows path. It checks both versions and removes
only the generated test folder and local workspace.

The decryption checks generate disposable encrypted TXT and PNG fixtures and
use the application's codecs, export service, and MTP transfer engine to verify:

- Windows `.cbook` to a decrypted file on Android.
- Android `.cbook` to a decrypted file in Windows.
- SHA-256 equality, preserved protected sources, unique names on conflicts,
  and removal of prepared decryption workspaces.

The tool creates and removes its own `CryptoBook-WPD-Test-*` device folder and
local workspace. These checks exercise application services; interactive picker
and dialog clicks require a separate UI check.

Use `--archives-only` to verify the archive integration on the connected device:

```powershell
dotnet run --project tools/WpdIntegrationSmoke/WpdIntegrationSmoke.csproj -c Release --no-build --no-restore -- --device "Galaxy S24 Ultra" --archives-only
```

This uploads a generated encrypted 7z, opens its read-only MTP snapshot and nested
ZIP, copies a file and a directory (including an empty directory) back to MTP,
imports an MTP file into a local encrypted archive, checks content and the unchanged
SHA-256 of the original MTP archive, and removes snapshots and the test device folder.
