# Build and distribution

[Build and test](../.github/workflows/build.yml) runs on pushes to main, pull requests and manual dispatch. Windows tests use disposable profiles. A separate macOS job builds the iPad simulator target. These jobs need no signing keys.

## Windows

To prepare a release, open [Windows release](https://github.com/pilcherd/WorshipInc/actions/workflows/windows-release.yml), select **Run workflow** on **main**, and enter a version such as `1.0.0` without a leading `v`. The workflow tests the selected commit and builds both Windows installers with that exact version.

Open **Releases** to review the draft for the selected version. It includes two unsigned EXE installers, one for x64 and one for ARM64. The release notes include their SHA-256 checksums. The workflow stops if the tag or release already exists. Publishing is a separate manual step.

Use PowerShell 7 on Windows with the .NET 10 SDK and the .NET Framework 4.8 targeting pack for the first-run importer. From the repository root run

```powershell
./Packaging/Windows/Build.ps1 -Architecture x64 -Version 1.0.0
./Packaging/Windows/Build.ps1 -Architecture arm64 -Version 1.0.0
```

The script restores WiX and its bootstrapper extension and embeds each MSI in a self-contained EXE in `artifacts/`. GitHub Actions uploads each EXE directly. The CI build uses `1.0.<run number>`. Both architectures share an upgrade code and install one copy under Program Files. The app stores each user's data separately. The optional SQL Server Compact importer runs as an x64 helper, including under emulation on Windows 11 Arm.

## iPad App Store Connect

The [store workflow](../.github/workflows/ipad-store.yml) runs only when manually dispatched from main. It uses the same [Xcode and .NET iOS toolchain](../.github/actions/setup-ios/action.yml) as the simulator build. The app identifier is `com.worshipinc.next`. If your registered identifier differs, update the project, signing check and simulator script together.

1. Register the bundle identifier and create the matching app record in App Store Connect. Export an Apple Distribution certificate with its private key as a password-protected P12 and download the matching App Store distribution profile.
2. In **Settings → Environments** on GitHub, configure **app-store** for main only. Add a required reviewer before enabling uploads. Store the credentials as environment secrets. Keep the original files and their encoded contents out of Git.

| Environment secret | Value |
| --- | --- |
| `IOS_P12_BASE64` | Base64 of the distribution P12 |
| `IOS_P12_PASSWORD` | Password for that P12 |
| `IOS_PROFILE_BASE64` | Base64 of the distribution .mobileprovision file |
| `ASC_KEY_ID` | App Store Connect team API key ID, needed for upload |
| `ASC_ISSUER_ID` | Team API issuer ID, needed for upload |
| `ASC_KEY_BASE64` | Base64 of the team's AuthKey .p8 file, needed for upload |

On a Mac, `base64 -i path/to/file | pbcopy` copies a file's encoded value to the clipboard. Clear it after saving the secret.

3. Open **Actions → iPad App Store Connect → Run workflow**. Choose main, enter a three-part version and a new positive integer build number. Leave **Upload** unchecked to test signing and IPA creation. The signed IPA stays on the temporary Mac runner.
4. For a distribution build, check **Upload**. The workflow validates the IPA and uploads it to App Store Connect. After processing, review the build in TestFlight. App Review submission and public release remain manual. Complete the app's metadata, privacy and export compliance declarations in App Store Connect.

See [GitHub’s Apple signing guide](https://docs.github.com/en/actions/use-cases-and-examples/deploying/installing-an-apple-certificate-on-macos-runners-for-xcode-development) and [Apple’s upload guide](https://developer.apple.com/help/app-store-connect/manage-builds/upload-builds/).
