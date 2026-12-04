# Security policy

## Supported versions

| Version | Supported |
|---|---|
| 1.0.x | Yes |

## Reporting a vulnerability

**Please do not open a public issue for a security problem.**

The reporting method is **GitHub private vulnerability reporting**: on the repository's **Security** tab, choose **Report a vulnerability**. This opens a private advisory that only you and the maintainers can see.

> **Status: not enabled yet.** The repository has not been created or published, so there is currently **no active security-reporting channel**. GitHub private vulnerability reporting is a repository setting that the owner must turn on **manually** after the repository exists (Settings → Code security → Private vulnerability reporting); it is not switched on automatically. Until it is enabled, the **Report a vulnerability** button will not appear, and no vulnerability details should be posted in public issues. No e-mail address or other security contact has been set up, and none should be assumed. <!-- OWNER ACTION after the repository is created: enable private vulnerability reporting, confirm the button appears, then delete this status note. -->

Responsible disclosure: please give the maintainers reasonable time to investigate and release a fix before you disclose the problem publicly, and do not access, change or delete data that is not yours while testing.

Include the version, what you did, what you expected and what happened. Do not include your serial numbers, monitor identifiers, user name or any other personal data; if a log is needed, redact it first.

You can expect an acknowledgement within a reasonable time. This is a volunteer project and no response-time guarantee is made.

## Scope

In scope: the application, its installer and its build scripts: for example loading a DLL from an unsafe location, a crafted profile file that causes code execution or an unsafe write, or a defect that could send a monitor or display command that the user did not request.

Out of scope: vulnerabilities in Windows, the graphics driver, the monitor firmware or the .NET runtime itself (report those to their vendors); behavior that needs an attacker who can already run code as the same Windows user.

## Design facts that matter for security

The application has no network code, starts no other programs and uploads nothing. Crash reports stay on the machine. The details and the current review are in [docs/SECURITY.md](docs/SECURITY.md).

## Release integrity

v1.0.0 is **not code-signed**. Verify the SHA-256 of any download against `SHA256SUMS.txt` published with the release before running it. Windows SmartScreen may warn about an unknown publisher.
