# Windows distribution

## First WinGet submission

Use the final per-user x64 MSI for a published three-part version. Check that the versioned GitHub download and the local installer are byte-identical. Confirm the application license with the publisher. The model and third-party licenses apply to their respective components.

Run from the repository root with the actual version and confirmed license in the environment.

~~~powershell
python packaging/winget/generate.py dist/FileMind-x64.msi $env:FILEMIND_VERSION dist/manifests --license $env:FILEMIND_LICENSE
winget validate --manifest dist/manifests
~~~

The generator hashes the MSI locally and writes three manifests. It performs no upload. Validate with a clean Windows VM, check silent installation, launch, upgrade and uninstall, then submit through the [WinGet community process](https://learn.microsoft.com/windows/package-manager/package/). Check the registered MSI product code with WinGetCreate before submitting.

After the first submission is merged:

1. Create a classic personal access token with the `public_repo` scope.
2. In this repository: Settings > Secrets and variables > Actions
   - add the secret `WINGET_TOKEN` (the token),
   - add the variable `WINGET_ENABLED` with the value `true`.
3. Fork `microsoft/winget-pkgs` to the same account (the action opens its pull requests from the fork).

From then on, pushing a `v*` tag publishes the release and the `winget` job submits the new version.
Users can run winget upgrade --id Tanzim.FileMind --exact --source winget after acceptance.

## How updates work for each way of installing

| Installed with | Who updates it |
|---|---|
| MSI installer | File Mind itself: it downloads the new `FileMind-x64.msi`, checks its SHA-256 against `FileMind-x64.msi.sha256`, runs it (no admin prompt) and restarts. |
| Unzipped folder (portable) | File Mind itself: same, with `FileMind-Windows.zip`. Your settings and library are not in that folder. |
| WinGet | A normal per-user MSI remains an MSI. Portable installs under the WinGet directory use the WinGet command. |
| Microsoft Store | WindowsApps packages use Store servicing. A separately listed unpackaged MSI follows its MSI update path. |

## Microsoft Store

A WinGet manifest does not create a Store listing. For a direct MSI submission, use [Microsoft's package requirements](https://learn.microsoft.com/windows/apps/publish/publish-your-app/msi/app-package-requirements). Sign the app and all bundled PE files with trusted certificates before packaging, then sign the MSI and generate checksums from those final bytes. The current release job does not sign these files. Check signatures with Get-AuthenticodeSignature. Verify unattended offline setup in a clean VM. Submit the versioned HTTPS URL and privacy information through Partner Center only after these checks pass.
