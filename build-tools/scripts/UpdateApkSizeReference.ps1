# Run BuildReleaseArm64 tests and update the apkdesc reference files

Write-Output "Building BuildReleaseArm64 tests"
$previousConfiguration = $env:CONFIGURATION
try {
    $env:CONFIGURATION = 'Release'
    .\dotnet-local.cmd test --test-modules .\bin\TestRelease\net11.0\Xamarin.Android.Build.Tests.dll --filter Name~BuildReleaseArm64
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
} finally {
    $env:CONFIGURATION = $previousConfiguration
}
Write-Output "Updating reference files"
Copy-Item -Verbose bin\TestRelease\BuildReleaseArm64*.apkdesc -Destination src\Xamarin.Android.Build.Tasks\Tests\Xamarin.ProjectTools\Resources\Base\ -ErrorAction Stop
