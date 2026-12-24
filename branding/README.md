# Raaya Git Deploy visual identity

The branch-and-deploy mark combines a Git commit branch (mint nodes) with one white upward arrow. It is independent of GitHub trademarks. Use the same mark for the Windows executable, window, workbench header and Android launcher/header.

| Token | Light | Dark |
| --- | --- | --- |
| Primary | #066B59 | #72E2CD |
| Primary foreground | #FFFFFF | #072C25 |
| Brand mark background | #066B59 | #066B59 |
| Brand nodes | #92EBD8 | #92EBD8 |

`raaya-git-deploy.svg` is the canonical vector. The generated PNG, Windows ICO and Android full/foreground/monochrome vector assets are checked in, so neither SDK requires an image tool at build time.

Regenerate from a repository checkout using Python 3 and Pillow:

```
python -m pip install Pillow==13.0.0
python branding/generate-assets.py
python branding/generate-assets.py --check
```

Android API 23–25 use the full vector, API 26+ use an adaptive background and foreground, and API 33+ support themed launcher icons. Windows is unpackaged (no MSIX/install manifest); the icon is embedded in the EXE and supplied explicitly to the window. An operating system may cache old pinned launcher icons; unpin/re-pin if needed after installing the updated build.
