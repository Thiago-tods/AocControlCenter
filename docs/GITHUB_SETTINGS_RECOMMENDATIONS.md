# GitHub configuration recommendations

Recommendations only. **Nothing has been enabled or changed on GitHub**: no repository exists, Git is not initialized, and nothing was pushed. Apply these by hand after separate authorization.

## Repository metadata

| Field | Value |
|---|---|
| Name | `AocControlCenter` |
| Description | A premium Windows desktop application for monitor configuration, DDC/CI control, display management, profiles and automation. |
| Topics | `csharp`, `dotnet`, `wpf`, `windows`, `monitor-control`, `ddc-ci`, `display-management`, `desktop-application` |
| Visibility | Public (only after the blockers in the audit report are cleared) |
| License | MIT (GitHub detects the root `LICENSE`; it needs a real copyright holder first) |
| Website | Leave empty |
| Features | Issues on, Discussions optional, Wiki off (docs live in `docs/`), Projects off |

Note on the description: the application is verified on one monitor only and the README says so. "Premium" is the owner's wording; consider whether it fits a v1.0.0 with three hardware-verified features.

## Security settings (Settings → Code security)

| Setting | Recommendation | Why |
|---|---|---|
| Private vulnerability reporting | **The selected security-reporting method. The owner must enable it manually immediately after creating the repository; it is not enabled now** (no repository exists, and none of the settings in this document has been applied) | `SECURITY.md` points to it; no e-mail address exists. Afterwards remove the "not enabled yet" note from `SECURITY.md` and `docs/SECURITY.md` |
| Dependency graph | Enable | Required by dependency review; free for public repos |
| Dependabot alerts | Enable | Alerts for vulnerable NuGet packages |
| Dependabot security updates | Enable | Automatic pull requests for fixes |
| Dependabot version updates | Optional | `.github/dependabot.yml` is prepared (weekly NuGet, monthly Actions) |
| Secret scanning | Enable | Free for public repos |
| Push protection | **Enable** | Blocks a secret before it lands |
| Code scanning (CodeQL) | Enable "default setup" for C# | No workflow file needed; avoids another maintained workflow |

## Branch protection (ruleset on `main`)

- Require a pull request before merging; at least 1 approval once there is a second maintainer (a solo maintainer may start with 0 and rely on CI).
- Require status checks to pass: `build-test` (from `ci.yml`) and `dependency-review`.
- Require branches to be up to date; require conversation resolution.
- Block force pushes and deletion of `main`.
- Require signed commits only if the owner sets up commit signing; otherwise skip.

## Actions

- Settings → Actions → General: allow GitHub-owned actions only (the workflows use `actions/checkout`, `actions/setup-dotnet`, `actions/dependency-review-action`).
- Workflow permissions: **read-only** by default (the workflows also declare `permissions: contents: read`).
- Require approval for workflows from first-time contributors.
- Consider pinning actions to full commit SHAs and letting Dependabot update them.
- The CI workflow builds and tests on `windows-latest` with fakes only. **It has not been run**; the WPF render tests may behave differently on a hosted runner. Check the first run.
- Releases are not automated. A release workflow would need signing and a trust decision that does not exist yet; keep releases manual.

## Pull requests and reviews

- Use the templates in `.github/` (bug, hardware report, feature request; PR checklist).
- `.github/CODEOWNERS` names the owner (`@Thiago-tods`, confirmed by the owner) as sole code owner of every path. It takes effect only once the repository exists and the owner's account has write access; "Require review from Code Owners" is a setting to be enabled manually and has not been applied. Conduct reports (see `CODE_OF_CONDUCT.md`) are a separate channel from private vulnerability reporting.
- Allow squash merge only; delete head branches on merge.

## Release publication checklist (for later, with separate authorization)

1. Confirm the copyright holder in `LICENSE`, `Directory.Build.props` and the installer.
2. Rebuild so the release contains `LICENSE` and the third-party notices (see `THIRD_PARTY_NOTICES.md`), then re-verify SHA-256 values.
3. Publish the installer, ZIP, `SHA256SUMS.txt`, `release-manifest.json` and the release notes as release assets. State "not code-signed".
4. Attach `docs/sbom.cdx.json`.
