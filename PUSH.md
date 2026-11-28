# Release Guide

APKs build automatically on GitHub Actions using the permanent `minab` keystore stored in repository Actions secrets (`MINAB_KEYSTORE_BASE64_1/2/3`, `MINAB_KEYSTORE_PASSWORD`, `MINAB_KEY_ALIAS`, `MINAB_KEY_PASSWORD`).

## Steps
1. Bump `versionCode` and `versionName` in `main/build.gradle.kts` and add an entry to `CHANGELOG.md`.
2. Verify edited XMLs parse cleanly and `main/src/main/java` has no `ui`-only imports.
3. Commit, push, and tag:
   ```powershell
   git add -A
   git commit -m "v0.9.8.x: summary"
   git push origin minab-beta-0.9.8
   git tag -a v0.9.8.x -m "Minab Beta v0.9.8.x"
   git push origin v0.9.8.x
   ```
4. Wait for both **Minab Android** and **Build** workflows to succeed (`gh run list --limit 4`).
5. Update release notes and verify APK asset:
   ```powershell
   gh release edit v0.9.8.x --title "Minab Beta v0.9.8.x" --notes-file notes.md
   gh release view v0.9.8.x
   ```
