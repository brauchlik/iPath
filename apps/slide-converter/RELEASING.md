# Releasing the Slide Converter (by hand, GitHub Releases)

The converter is released on its own, apart from the server and the apps. A release is made **by hand**: build the packages on your machine, check them, then create a release on GitHub and upload the files. There is no CI and no workflow for it.

## Tag and version
- Tag: `slide-converter-vX.Y.Z` (one tag per part, see `docs/repo-layout.md`).
- The version is the one in `apps/slide-converter/Directory.Build.props` (`<Version>`). The tag must say exactly that version: this is a **human check** (nothing stops a wrong tag), so compare them before you tag.
- Versions below 1.0.0 are published as **pre-release**.
- The tag is made on the commit that has the version you want to release (the tip of `main` if nothing else changed).

## Checklist
Work in a clean checkout of that commit (`git status` empty).

1. **Version.** Read `<Version>` in `apps/slide-converter/Directory.Build.props`. This is `X.Y.Z` below.
2. **Nothing private in the tree.** `IPATH_PRIVATE_PATTERNS=<your patterns file> tools/check-private-strings.sh` is clean. (Without the variable it checks the generic patterns only.)
3. **Tests.** In `apps/slide-converter`: `dotnet test --project tests/SlideConverter.Tests` (needs the .NET SDK of `global.json`, for example `export PATH=$HOME/.dotnet:$PATH`).
4. **Build, one command at a time.** In `apps/slide-converter`:
   - `tools/pack.sh win` makes `Releases/win/` with `iPathSlideConverter-win-Setup.exe` and `iPathSlideConverter-win-Portable.zip`.
   - `tools/pack.sh linux` makes `Releases/linux/` with `iPathSlideConverter.AppImage`.
   - The script needs only the .NET SDK and network access (it installs the packaging tool `vpk` as a dotnet tool on first use). The other files in `Releases/` (`*.nupkg`, `RELEASES*`, `*.json`) are not uploaded.
5. **Check each package** has the notices inside: `third-party.txt`, `LICENSE.txt` and the `licenses` folder (`Apache-2.0.txt`, `MIT-dotnet-velopack.txt`):
   - Portable zip: `unzip -l Releases/win/iPathSlideConverter-win-Portable.zip | grep -iE 'third-party|LICENSE|licenses/'` (entries under `current/`).
   - Windows installer package: `unzip -l Releases/win/iPathSlideConverter-*-full.nupkg | grep -iE 'third-party|LICENSE|licenses/'` (entries under `lib/app/`).
   - AppImage: copy it to an empty folder, `chmod +x`, run `./iPathSlideConverter.AppImage --appimage-extract`, then look in `squashfs-root/usr/bin/` for the same files.
6. **Checksums.** Put the three files in one empty folder and run `sha256sum iPathSlideConverter-win-Setup.exe iPathSlideConverter-win-Portable.zip iPathSlideConverter.AppImage > SHA256SUMS`.
7. **Look at the packages for private strings** (the build machine's name, your user name, home paths): extract the zip and the AppImage as above and search the folders, for example `grep -rlaiE '<host name>|<user name>|/home/' <folder>`; the result must be empty. Version numbers in `*.deps.json` are not addresses.
8. **Tag** the commit: `git tag slide-converter-vX.Y.Z` and `git push origin slide-converter-vX.Y.Z`. Check once more that the tag equals `<Version>`.
9. **Release notes.** Copy `release-notes.template.md`, replace `{{VERSION}}` (X.Y.Z), `{{TAG}}`, `{{COMMIT}}` (the short commit, `git rev-parse --short HEAD`) and `{{REPO_URL}}` (the repository address on GitHub), and write the "What is new" section. For example: `sed -e 's|{{VERSION}}|X.Y.Z|g' -e 's|{{TAG}}|slide-converter-vX.Y.Z|g' -e 's|{{COMMIT}}|abc1234|g' -e 's|{{REPO_URL}}|https://github.com/<owner>/<repo>|g' apps/slide-converter/release-notes.template.md > notes.md`.
10. **Create the release on GitHub** (Releases, "Draft a new release"): choose the tag, title `iPath Slide Converter X.Y.Z`, paste the notes, tick **"Set as a pre-release"** for 0.x, and upload exactly these files: `iPathSlideConverter-win-Setup.exe`, `iPathSlideConverter-win-Portable.zip`, `iPathSlideConverter-X.Y.Z-full.nupkg` and `releases.win.json` (both are needed by the update of installed programs, see "Update check and update" below; the checksums list the Setup and the Portable file only), `iPathSlideConverter.AppImage` if you built one, `SHA256SUMS`. Save as draft first and read the page (the notes' links and tables), then publish.
11. **After publishing:** download the Setup.exe from the release page and compare its checksum with `SHA256SUMS`; start it once on a Windows PC (SmartScreen: More info, Run anyway) and check the version shown by the program.
12. **Download address in the user manual.** The permanent address people are given is the user manual's Slide Converter page (its `#download` section; the address never changes, and the app and other pages link to it, never to a versioned GitHub address; GitHub's `/releases/latest` does not work here: it skips pre-releases and means the newest release of any part of the repository). Its two download buttons point to the current release. **The order matters: publish the GitHub release first (step 10, check it in step 11), change the page second**, so the buttons never point to files that do not exist yet. Then: in the manual's source, edit line 3 of the page `slide-converter.md`, `const version = '0.7.0'`, to the new `X.Y.Z`; rebuild the manual site with its build script (`DOCS_DOMAIN=<the docs host> ./build.sh` in the manual's folder) and push the `gh-pages` branch (the manual's own publishing notes describe the steps); open the page and check that both buttons and the release page link open the new release. Until the manual is merged into `main` its source lives on the branch `docs/manual1`; make the change there. The maintainers' notes name the real docs host.

Nothing is signed: the notes tell the SmartScreen steps. Whether and how to sign (a code-signing certificate or a signing service) is a separate decision; it adds a step between 4 and 5.

## Update check and update (built, UPDATE1)
At start the program asks GitHub for the tags that start with `slide-converter-v` and takes the highest one that is exactly three numbers. If it is newer than the running version, the program offers **Update and restart**: Velopack downloads `releases.win.json` and `iPathSlideConverter-X.Y.Z-full.nupkg` from `.../releases/download/slide-converter-vX.Y.Z/` of the public repository (a copy that cannot replace itself is sent to the release page of that version instead). So:
- Every release **must carry these two files as assets** (step 10), with exactly these names; `tools/pack.sh win` writes them to `Releases/win/`. The other files `vpk` writes (`RELEASES`, `assets.win.json`) are not needed.
- **The tag is the signal.** As soon as `slide-converter-vX.Y.Z` is pushed, installed programs may offer the version; they find the files only once the release is published with its assets (until then they say the files are not there yet and offer the download page). So push the tag, then make and publish the release promptly. A tag that is not exactly three numbers (a test tag such as `-rc1`) is never offered.
- Releases before the first one with this code cannot update themselves; their users download the new version from the manual page once.
- Nothing is signed, so the installed files are as unsigned after an update as after the first install.
