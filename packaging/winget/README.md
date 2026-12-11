# winget

Windows installs fb-dump through the winget package manager: `winget install
deliciousNesquik.firebird-dump-schema` puts `fb-dump.exe` on PATH as a portable command. The
package is a manifest set in the community repository [microsoft/winget-pkgs](https://github.com/microsoft/winget-pkgs)
— the manifests in this folder are that repository's files, one release at a time.

## One-time

1. Fork `microsoft/winget-pkgs` with the GitHub account the package is published under.
2. Validate locally on a Windows machine, if one is at hand: `winget validate <path to the manifest folder>`.
   The community repository's own pipeline validates again on the pull request — a locally clean
   manifest is a courtesy, not the gate.

## Every release

1. Copy this folder's `manifests/` tree into the fork at the same path
   (`manifests/d/deliciousNesquik/firebird-dump-schema/<version>/`), with the three files renamed to
   carry the package identifier: `deliciousNesquik.firebird-dump-schema.yaml`,
   `deliciousNesquik.firebird-dump-schema.installer.yaml`,
   `deliciousNesquik.firebird-dump-schema.locale.en-US.yaml`.
2. Point `InstallerUrl` at the new release's win-x64 zip and `InstallerSha256` at its line in the
   release's `SHA256SUMS.txt`; set `PackageVersion`.
3. Open a pull request against `microsoft/winget-pkgs`. The pipeline validates the manifests and an
   automated account checks the installer URL's availability and hash.

The manifests here are for 2.1.0. A new version is a new version folder: winget-pkgs does not edit
old versions.
