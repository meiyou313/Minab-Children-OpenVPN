# Security Policy

## Supported Version
Only the latest **`0.9.8.x`** release is actively maintained.

## Protections
- Usernames and passwords are never written to `.ovpn`, `.zip`, or backup exports.
- Optional saved credentials use Android Keystore encryption.
- Official APKs (`v0.4+`) share one consistent signing key for verified upgrades.

## Reporting a Vulnerability
Open an issue in this repository and never include private keys, certificates, or passwords.
