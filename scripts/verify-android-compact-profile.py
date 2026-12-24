"""Check the opt-in Android compact build policy and optional APK size budget."""
import argparse
import json
from pathlib import Path
import subprocess
import zipfile

PROJECT = Path(__file__).resolve().parents[1] / "src/RaayaGitDeploy.Android/RaayaGitDeploy.Android.csproj"
PROPERTIES = ("PublishTrimmed", "TrimMode", "RunAOTCompilation",
              "AndroidEnableMarshalMethods", "JsonSerializerIsReflectionEnabledByDefault")

def check_profile(dotnet, configuration, compact, expected_trim):
    output = subprocess.check_output(
        [dotnet, "msbuild", str(PROJECT), "-nologo", "-getProperty:" + ",".join(PROPERTIES),
         "-p:Configuration=" + configuration,
         "-p:RaayaCompactAndroidBuild=" + str(compact).lower()], text=True)
    props = json.loads(output)["Properties"]
    expected = dict(zip(PROPERTIES, (expected_trim, "partial", "false", "false", "true")))
    if expected_trim == "false":
        expected.pop("TrimMode")
    for key, value in expected.items():
        if props[key].lower() != value:
            raise SystemExit(f"FAIL: {configuration} compact={compact}: {key}={props[key]}, expected {value}")

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dotnet", default="dotnet")
    parser.add_argument("--apk", type=Path)
    args = parser.parse_args()
    check_profile(args.dotnet, "Release", True, "true")
    check_profile(args.dotnet, "Release", False, "false")
    check_profile(args.dotnet, "Debug", True, "false")
    print("PASS: release-only opt-in partial trim; reflection and JNI safeguards retained")
    if args.apk:
        with zipfile.ZipFile(args.apk) as archive:
            invalid = archive.testzip()
            if invalid:
                raise SystemExit(f"FAIL: corrupted entry {invalid}")
            native = [i for i in archive.infolist() if i.filename.startswith("lib/") and i.filename.endswith(".so")]
            if not native or any(not i.filename.startswith("lib/arm64-v8a/") for i in native):
                raise SystemExit("FAIL: expected arm64-only APK")
            size = args.apk.stat().st_size
            extracted = sum(i.file_size for i in native)
            if size > 12 * 1024**2 or extracted > 20 * 1024**2:
                raise SystemExit(f"FAIL: compact APK exceeds budget ({size} APK / {extracted} native bytes)")
            print(f"PASS: compact APK budget: {size} bytes, {extracted} native bytes")

if __name__ == "__main__":
    main()
