# Publishing ImageCrystal

## Repository

The public repository is [joaopedro241/ImageCrystal](https://github.com/joaopedro241/ImageCrystal), a GitHub fork of `d2phap/ImageGlass`. Its default branch is `main`; `develop` is the untouched upstream branch copied during fork creation. Do not replace it with v9 code or synchronize v10 into main.

The annotated tag for each version identifies the source used to package its release. Prepare a separate release for each reviewed version.

## Build the exact committed release

After dependency restore, run `./Build-Release.ps1 -SkipRestore`. Output:

- `artifacts/releases/ImageCrystal-<version>-win-x64/`
- `artifacts/releases/ImageCrystal-<version>-win-x64.zip`
- `artifacts/releases/ImageCrystal-<version>-source.zip`
- `artifacts/releases/SHA256SUMS.txt`

The script requires clean committed source, runs the checks, verifies the binary version, packages only the Git tree as source and excludes private files. Retain all licenses and notices. Check normal JPEG/PNG, ICC/alpha, zoom and replacing images. Do not claim every genuine HEIC variant or TIFF path was tested.

## Publish after review

1. Commit reviewed source to main and build it with Build-Release.ps1. Use an annotated tag on that exact commit, such as `git tag -a v9.9.0 <sourceCommit> -m "ImageCrystal 9.9.0"`.
2. Push **main and that tag only** to origin. Do not mirror/all/force-push upstream branches.
3. Verify main remains the default branch and Issues/private vulnerability reporting remain enabled.
4. Create a draft release using the matching `docs/RELEASE-NOTES-<version>.md`.
5. Attach the portable ZIP, matching source ZIP and hashes. The local shared SHA256SUMS.txt is regenerated for the current build; do not replace the checksums already uploaded for an older release. GitHub's automatic tagged source archive is an additional source download.
6. Verify links and archive contents, then publish the reviewed release.

Local preparation does not push, create a public tag or publish a release. There is no automatic publishing workflow in this version.

Every official release uses an annotated `vMAJOR.MINOR.PATCH` tag. Verify the tag's commit equals RELEASE-MANIFEST.json before uploading. Published tags and release files must remain tied to that source; use a new version for later fixes.
