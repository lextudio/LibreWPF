param(
    # The built Showcase apphost to audit (a real LibreWPF window, not a native Win32 sample).
    [Parameter(Mandatory = $true)]
    [string] $AppHost,
    [string] $OutputDirectory = "",
    # tree = the whole UIA tree of the main window; tabs = select every tab and re-audit.
    [ValidateSet("tree", "tabs")]
    [string[]] $Scenarios = @("tree", "tabs"),
    [switch] $Strict,
    [int] $ReadyTimeoutSeconds = 120
)

# Out-of-process Windows UI Automation audit of the running Showcase.
#
# Runs tools/WindowsAccessibilityAudit (a UIA client, i.e. what Narrator and Accessibility
# Insights consume) against the application's real window. Each scenario starts a fresh
# process. Exit codes of the audit: 0 pass, 1 contract failures, 2 usage/process not found,
# 3 UIA not ready (retried until the timeout). Any result other than 0 fails this script;
# unlike the hosted probe against winver, a failure here is product evidence.
$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
if (!(Test-Path -LiteralPath $AppHost -PathType Leaf)) {
    throw "Showcase apphost not found: $AppHost"
}
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $repoRoot "artifacts/accessibility/windows"
}
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$OutputDirectory = (Resolve-Path -LiteralPath $OutputDirectory).Path

$auditProject = Join-Path $repoRoot "tools/WindowsAccessibilityAudit/WindowsAccessibilityAudit.csproj"
$buildTasks = Join-Path $repoRoot "src/Microsoft.DotNet.Wpf/src/PresentationBuildTasks/PresentationBuildTasks.csproj"

# The repository's Arcade targets build the local PresentationBuildTasks project, so restore it
# explicitly before building anything that depends on it.
# The audit is a stock-WPF UIA client, so its restore/build must not use a caller's private
# package cache (the native MIL gate sets NUGET_PACKAGES for the Showcase). Only the restore and
# build run without it; the variable is back before the Showcase is launched.
$previousPackages = $env:NUGET_PACKAGES
Remove-Item Env:NUGET_PACKAGES -ErrorAction SilentlyContinue
try {
    & dotnet restore $buildTasks -p:TargetFramework=net10.0 -v:minimal
    if ($LASTEXITCODE -ne 0) { throw "Restoring PresentationBuildTasks failed ($LASTEXITCODE)." }
    & dotnet build $auditProject -c Debug -v:minimal
    if ($LASTEXITCODE -ne 0) { throw "Building the UIA audit tool failed ($LASTEXITCODE)." }
}
finally {
    if (![string]::IsNullOrEmpty($previousPackages)) { $env:NUGET_PACKAGES = $previousPackages }
}

function Get-ScenarioFlags {
    param([string] $Name)
    switch ($Name) {
        "tree" { return @() }
        "tabs" { return @("--tabs") }
    }
}

# Self-test modes of the Showcase would make it exit or validate instead of just showing its UI.
$selfTestModes = @(
    "PROGPU_WPF_SHOWCASE_VALIDATE",
    "PROGPU_WPF_SHOWCASE_RUN_VALIDATE",
    "PROGPU_WPF_SHOWCASE_LIVE_VALIDATE",
    "PROGPU_WPF_SHOWCASE_PERFORMANCE_VALIDATE"
)

$failed = $false
foreach ($scenario in $Scenarios) {
    $flags = @(Get-ScenarioFlags $scenario)
    if ($Strict) { $flags += "--strict" }
    $log = Join-Path $OutputDirectory "$scenario.audit.txt"
    Write-Host "== $scenario ($($flags -join ' '))"

    $saved = @{}
    foreach ($name in $selfTestModes) {
        $saved[$name] = [Environment]::GetEnvironmentVariable($name, "Process")
        Remove-Item -LiteralPath "Env:$name" -ErrorAction SilentlyContinue
    }
    # Keep the Showcase's own output: when it dies before the audit (an unhandled .NET exception
    # exits with 0xE0434352), the runtime's exception report on stderr is the only diagnosis.
    $appStdout = Join-Path $OutputDirectory "$scenario.showcase-stdout.txt"
    $appStderr = Join-Path $OutputDirectory "$scenario.showcase-stderr.txt"
    $app = Start-Process -FilePath $AppHost -WorkingDirectory (Split-Path -Parent $AppHost) -PassThru `
        -RedirectStandardOutput $appStdout -RedirectStandardError $appStderr
    foreach ($name in $selfTestModes) {
        if ($null -ne $saved[$name]) { [Environment]::SetEnvironmentVariable($name, $saved[$name], "Process") }
    }

    try {
        $code = 3
        $deadline = (Get-Date).AddSeconds($ReadyTimeoutSeconds)
        while ($true) {
            if ($app.HasExited) {
                $app.WaitForExit()
                foreach ($output in @($appStderr, $appStdout)) {
                    if ((Test-Path -LiteralPath $output) -and (Get-Item -LiteralPath $output).Length -gt 0) {
                        Write-Host "--- $(Split-Path -Leaf $output) (last 60 lines)"
                        Get-Content -LiteralPath $output -Tail 60 | ForEach-Object { Write-Host $_ }
                    }
                }
                throw "The Showcase exited with code $($app.ExitCode) before it could be audited."
            }
            & dotnet run --no-build -c Debug --project $auditProject -- $app.Id @flags *> $log
            $code = $LASTEXITCODE
            if ($code -ne 3 -or (Get-Date) -gt $deadline) { break }
            Start-Sleep -Seconds 2
        }

        Get-Content -LiteralPath $log -Tail 6 | ForEach-Object { Write-Host $_ }
        if ($code -eq 0) {
            Write-Host "   PASS"
        } else {
            Write-Host "   FAIL (exit $code)"
            $failed = $true
        }
    }
    finally {
        if (!$app.HasExited) { Stop-Process -Id $app.Id -Force }
    }
}

if ($failed) { exit 1 }
$global:LASTEXITCODE = 0
