# Build and distribution

[Build and test](../.github/workflows/build.yml) runs on pushes to main, pull requests and manual dispatch. Windows tests use disposable profiles. A separate macOS job builds the iPad simulator target. These jobs need no signing keys.

## Windows

To prepare a release, open [Windows release](https://github.com/pilcherd/WorshipInc/actions/workflows/windows-release.yml), select **Run workflow** on **main**, and enter a version such as `1.0.0` without a leading `v`. The workflow tests the selected commit and builds all four Windows installers with that exact version.

Open **Releases** to review the draft for the selected version. It includes signed EXE and MSI installers for both x64 and ARM64. The release notes include their SHA-256 checksums. The workflow stops before signing if the tag or release already exists. Publishing is a separate manual step.

### Configure Windows release signing once

1. In GitHub repository **Settings → Environments**, create `windows-signing`. Restrict deployments to the selected branch `main`. Require a reviewer if available. Only trusted release workflows should use this environment.
2. Use a dedicated Microsoft Entra app registration with a service principal. In the app's **Certificates & secrets → Federated credentials**, add an **Other issuer** credential with the exact values below. This repository uses GitHub's immutable subject format. A subject without the numeric IDs will fail.

   | Field | Value |
   | --- | --- |
   | Issuer | `https://token.actions.githubusercontent.com` |
   | Subject | `repo:pilcherd@25464172/WorshipInc@1504621780:environment:windows-signing` |
   | Audience | `api://AzureADTokenExchange` |

3. In Azure, open the Artifact Signing account's **Public Trust** certificate profile. In **Access control (IAM)** grant the app's service principal **Artifact Signing Certificate Profile Signer** at that profile's scope. The workflow uses short-lived GitHub OIDC authentication through Azure CLI. It does not need a client secret, private key or PFX file.
4. Set these values in the GitHub `windows-signing` environment.

   | Type | Name | Value |
   | --- | --- | --- |
   | Secret | `AZURE_CLIENT_ID` | Application (client) ID from the Entra registration |
   | Secret | `AZURE_TENANT_ID` | Directory (tenant) ID |
   | Secret | `AZURE_SUBSCRIPTION_ID` | Subscription ID for the signing account |
   | Variable | `AZURE_SIGNING_ENDPOINT` | Regional endpoint from the account overview, for example `https://eus.codesigning.azure.net/` |
   | Variable | `AZURE_SIGNING_ACCOUNT` | Artifact Signing account name |
   | Variable | `AZURE_SIGNING_PROFILE` | Certificate profile name |

The manual workflow uses Microsoft's ArtifactSigning PowerShell module to sign the published Worship Inc binaries and language assemblies, the MSI and the detached WiX Burn engine and the reassembled installer. It checks the Authenticode signature and timestamp at every stage. A missing setting or failed check stops the release. Allow for 28 x64 and 28 ARM64 signatures with ten translations.

See [GitHub OIDC subjects](https://docs.github.com/en/actions/reference/security/oidc), [Azure federation](https://learn.microsoft.com/azure/developer/github/connect-from-azure-openid-connect), [Artifact Signing](https://learn.microsoft.com/azure/artifact-signing/how-to-signing-integrations) and [WiX bundle signing](https://docs.firegiant.com/wix/tools/signing/).

### Local unsigned builds

Use PowerShell 7 on Windows with the .NET 10 SDK and the .NET Framework 4.8 targeting pack for the first-run importer. From the repository root run

```powershell
./Packaging/Windows/Build.ps1 -Architecture x64 -Version 1.0.0
./Packaging/Windows/Build.ps1 -Architecture arm64 -Version 1.0.0
```

The script writes a self-contained MSI and a Burn EXE for each architecture to `artifacts/`. Running the ARM64 MSI directly lets Windows Installer request elevation without the Burn handoff that failed with 0x80070006. GitHub Actions uploads each installer directly. The CI build uses `1.0.<run number>`. Both architectures share an upgrade code and install one copy under Program Files. The app stores each user's data separately. The optional SQL Server Compact importer runs as an x64 helper, including under emulation on Windows 11 Arm.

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
