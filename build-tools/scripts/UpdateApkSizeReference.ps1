# Run BuildReleaseArm64 tests and update the apkdesc reference files

$testOutput = 'bin\TestRelease'
$referencePattern = 'BuildReleaseArm64*.apkdesc'
if (Test-Path -LiteralPath $testOutput -PathType Container) {
    Get-ChildItem -LiteralPath $testOutput -Filter $referencePattern -File -ErrorAction Stop | Remove-Item -ErrorAction Stop
}

Write-Output "Building BuildReleaseArm64 tests"
$PSNativeCommandUseErrorActionPreference = $false
$previousConfiguration = $env:CONFIGURATION
try {
    $env:CONFIGURATION = 'Release'
    .\dotnet-local.cmd test --test-modules .\bin\TestRelease\net11.0\Xamarin.Android.Build.Tests.dll --filter Name~BuildReleaseArm64
    $testExitCode = $LASTEXITCODE
} finally {
    $env:CONFIGURATION = $previousConfiguration
}

$references = if (Test-Path -LiteralPath $testOutput -PathType Container) {
    Get-ChildItem -LiteralPath $testOutput -Filter $referencePattern -File -ErrorAction Stop
}
if (-not $references) {
    [Console]::Error.WriteLine('No new BuildReleaseArm64 .apkdesc files were generated.')
    if ($testExitCode -ne 0) { exit $testExitCode }
    exit 1
}

Write-Output "Updating reference files"
Copy-Item -Verbose -LiteralPath $references.FullName -Destination src\Xamarin.Android.Build.Tasks\Tests\Xamarin.ProjectTools\Resources\Base\ -ErrorAction Stop
exit $testExitCode
