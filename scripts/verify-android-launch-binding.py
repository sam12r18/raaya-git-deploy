"""Check the launch Activity JNI binding in a packaged arm64 APK.

Requires Android SDK dexdump and readelf (Linux CI / local release QA).
Checks structural packaging only; this does not replace a device launch.
"""
import argparse
from pathlib import Path
import re
import subprocess
import tempfile
import zipfile

ACTIVITY = "crc64ce6ad37ee36ac715/DirectProjectsActivity"
JNI_PREFIX = "Java_" + ACTIVITY.replace("/", "_") + "_n_1onCreate"

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("apk", type=Path)
    parser.add_argument("--dexdump", required=True)
    parser.add_argument("--readelf", default="readelf")
    args = parser.parse_args()
    with zipfile.ZipFile(args.apk) as archive, tempfile.TemporaryDirectory() as work:
        root = Path(work)
        dex_class = None
        for path in archive.namelist():
            if not re.fullmatch(r"classes(?:[0-9]+)?\.dex", path):
                continue
            dex = root / path
            dex.write_bytes(archive.read(path))
            dump = subprocess.check_output([args.dexdump, "-d", str(dex)], text=True, errors="replace")
            marker = "Class descriptor  : 'L" + ACTIVITY + ";'"
            if marker in dump:
                dex_class = dump.split(marker, 1)[1].split("\nClass #", 1)[0]
                break
        if not dex_class or "name          : 'n_onCreate'" not in dex_class:
            raise SystemExit("FAIL: launcher native onCreate declaration not found")
        # A dynamically registered class has a static initializer calling Runtime.register()
        # and a metadata entry for the exact method signature.
        dynamic = ("Lmono/android/Runtime;.register:" in dex_class
                   and "n_onCreate:(Landroid/os/Bundle;)V:" in dex_class)
        native = root / "libxamarin-app.so"
        native.write_bytes(archive.read("lib/arm64-v8a/libxamarin-app.so"))
        symbols = subprocess.check_output([args.readelf, "--dyn-syms", "--wide", str(native)], text=True)
        exported = any(line.strip().endswith(JNI_PREFIX) or line.strip().endswith(JNI_PREFIX + "__Landroid_os_Bundle_2")
                       for line in symbols.splitlines())
        if not (dynamic or exported):
            raise SystemExit("FAIL: launch onCreate has neither dynamic registration nor exported JNI symbol")
        print(f"PASS: launcher onCreate binding: dynamic={dynamic}, native_export={exported}")

if __name__ == "__main__":
    main()
