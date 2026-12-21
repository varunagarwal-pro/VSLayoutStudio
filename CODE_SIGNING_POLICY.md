# Code Signing Policy

Free code signing provided by [SignPath.io](https://signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).

## Signed Artifacts

This policy applies exclusively to official Windows x64 binaries compiled from this public repository (`https://github.com/varunagarwal-pro/VSLayoutStudio`) via GitHub Actions (`.github/workflows/build-release.yml`):

- `VSLayoutStudio.exe` (inside `VSLayoutStudio-v*-windows-x64.zip`)

Third-party tools or binaries downloaded at runtime (such as Microsoft's official Visual Studio bootstrappers) are signed by their respective publishers and are **not** re-signed under this policy.

## Team Roles

- **Author, Committer, Reviewer:** Varun Agarwal (`@varunagarwal-pro`)
- **Signing Approver:** Varun Agarwal (`@varunagarwal-pro`)

All repository access and SignPath roles require Multi-Factor Authentication (MFA). Every production signing request requires explicit approval.

## Key Protection & Privacy

- Private signing keys are stored solely inside SignPath's Hardware Security Modules (HSM) and are never accessible to build agents or developer workstations.
- VSLayout Studio contains zero telemetry, zero advertising, and collects no personal data.
- To report a security issue or request revocation of a compromised build, open an issue at `https://github.com/varunagarwal-pro/VSLayoutStudio/issues`.
