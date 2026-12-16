#!/bin/bash
set -e
rm -f -- bin/TestRelease/BuildReleaseArm64*.apkdesc
test_status=0
CONFIGURATION=Release ./dotnet-local.sh test --test-modules bin/TestRelease/net11.0/Xamarin.Android.Build.Tests.dll --filter Name~BuildReleaseArm64 || test_status=$?

shopt -s nullglob
references=(bin/TestRelease/BuildReleaseArm64*.apkdesc)
if (( ${#references[@]} == 0 )); then
    echo "No new BuildReleaseArm64 .apkdesc files were generated." >&2
    exit "$((test_status == 0 ? 1 : test_status))"
fi

cp -- "${references[@]}" src/Xamarin.Android.Build.Tasks/Tests/Xamarin.ProjectTools/Resources/Base/
exit "$test_status"