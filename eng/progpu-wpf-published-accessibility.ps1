param(
    # Exact published package version to consume, e.g. 0.1.0-preview.69.4660000000.1 (dist.local.sh --print-version
    # with DIST_LOCAL_PACKAGE_VERSION_SUFFIX=<publish run>.<attempt>).
    [Parameter(Mandatory = $true)]
    [string] $PackageVersion,
    # Published ProGPU package version when ProGPU tracks a different upstream preview than LibreWPF
    # (dist.local.sh --print-progpu-version). Defaults to $PackageVersion.
    [string] $ProGpuPackageVersion = "",
    [string] $FeedUrl = "https://nuget.pkg.github.com/lextudio/index.json",
    # Source name as written into the generated NuGet.config; credentials come from the
    # NuGetPackageSourceCredentials_<name> environment variable, never from this file.
    [string] $FeedName = "lextudio_github",
    [string] $OutputDirectory = "",
    [ValidateSet("tree", "tabs")]
    [ValidateCount(1, 2)]
    [string[]] $Scenarios = @("tree", "tabs"),
    [int] $ReadyTimeoutSeconds = 180
)

# Builds the Showcase from the PACKAGES THAT WERE ACTUALLY PUBLISHED (GitHub Packages), then audits
# the running window through UI Automation. This is the post-publish check for OpenAvalon: it exercises
# the closure consumers download, not the working tree.
#
# The Showcase project pins its SDK version, so it is copied to a temporary directory and the SDK
# attribute is rewritten to $PackageVersion; LibreWPF packages (Transport) resolve at that version and
# ProGPU.* packages and native runtimes at $ProGpuPackageVersion from the feed.
#
# Needs: NuGetPackageSourceCredentials_<FeedName> set (Username/Domain and Password/ClearTextPassword).
$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
if ($PackageVersion -notmatch '^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.]+)?$') {
    throw "PackageVersion '$PackageVersion' is not a package version."
}
if ([string]::IsNullOrWhiteSpace($ProGpuPackageVersion)) {
    $ProGpuPackageVersion = $PackageVersion
}
if ($ProGpuPackageVersion -notmatch '^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.]+)?$') {
    throw "ProGpuPackageVersion '$ProGpuPackageVersion' is not a package version."
}
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $repoRoot "artifacts/accessibility/published"
}
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$OutputDirectory = (Resolve-Path -LiteralPath $OutputDirectory).Path
$runId = [Guid]::NewGuid().ToString("N")
$nugetCache = Join-Path $OutputDirectory "nuget/$runId"
$consumerRoot = Join-Path $OutputDirectory "consumer/$runId"
New-Item -ItemType Directory -Path $consumerRoot -Force | Out-Null

Write-Host "Preparing the Showcase consumer for published packages ${PackageVersion}."
$sampleRoot = Join-Path $repoRoot "samples/ProGPU.Wpf.ShowcaseApp"
Copy-Item -LiteralPath $sampleRoot -Destination $consumerRoot -Recurse
$projectDirectory = Join-Path $consumerRoot "ProGPU.Wpf.ShowcaseApp"

# The sample's own build files belong to the repository: Directory.Build.props imports the repository
# root and redirects RestorePackagesPath, and NuGet.config points at in-repo artifacts. A consumer of
# published packages must not depend on any of that, so they are removed and replaced below.
foreach ($stale in @("Directory.Build.props", "Directory.Build.targets", "NuGet.config", "obj", "bin")) {
    $path = Join-Path $projectDirectory $stale
    if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Recurse -Force }
}
$project = Join-Path $projectDirectory "ProGPU.Wpf.ShowcaseApp.csproj"

# Pin the published SDK version instead of the source-tree one.
$projectText = Get-Content -LiteralPath $project -Raw
$sdkPattern = 'Sdk="LibreWPF\.Sdk/[^"]+"'
if (-not [regex]::IsMatch($projectText, $sdkPattern)) {
    throw "The Showcase project no longer declares Sdk=`"LibreWPF.Sdk/<version>`"; cannot pin $PackageVersion."
}
$rewritten = [regex]::Replace($projectText, $sdkPattern, "Sdk=`"LibreWPF.Sdk/$PackageVersion`"", 1)
Set-Content -LiteralPath $project -Value $rewritten -NoNewline
Set-Content -LiteralPath (Join-Path (Split-Path -Parent $project) 'Directory.Build.targets') -Value '<Project />'

# Only the published feed plus the upstream feeds the closure itself restores from.
# Values are XML-escaped: a cache path or a signed feed URL may contain & or <.
$xmlCache = [System.Security.SecurityElement]::Escape($nugetCache.Replace('\', '/'))
$xmlFeedName = [System.Security.SecurityElement]::Escape($FeedName)
$xmlFeedUrl = [System.Security.SecurityElement]::Escape($FeedUrl)
$nugetConfig = @"
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <config>
    <add key="globalPackagesFolder" value="$xmlCache" />
  </config>
  <packageSources>
    <clear />
    <add key="$xmlFeedName" value="$xmlFeedUrl" />
    <add key="dotnet-eng" value="https://pkgs.dev.azure.com/dnceng/public/_packaging/dotnet-eng/nuget/v3/index.json" />
    <add key="dotnet-libraries-transport" value="https://pkgs.dev.azure.com/dnceng/public/_packaging/dotnet-libraries-transport/nuget/v3/index.json" />
    <add key="dotnet-tools" value="https://pkgs.dev.azure.com/dnceng/public/_packaging/dotnet-tools/nuget/v3/index.json" />
    <add key="dotnet-public" value="https://pkgs.dev.azure.com/dnceng/public/_packaging/dotnet-public/nuget/v3/index.json" />
    <add key="dotnet10" value="https://pkgs.dev.azure.com/dnceng/public/_packaging/dotnet10/nuget/v3/index.json" />
    <add key="dotnet10-transport" value="https://pkgs.dev.azure.com/dnceng/public/_packaging/dotnet10-transport/nuget/v3/index.json" />
    <add key="dotnet11" value="https://pkgs.dev.azure.com/dnceng/public/_packaging/dotnet11/nuget/v3/index.json" />
    <add key="dotnet11-transport" value="https://pkgs.dev.azure.com/dnceng/public/_packaging/dotnet11-transport/nuget/v3/index.json" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
</configuration>
"@
# Keep the sample's compiler settings (its sources rely on ImplicitUsings being disabled) without the
# repository import or the mutable-package-cache target.
$consumerProps = @"
<Project>
  <PropertyGroup>
    <ProGpuWpfSdkSampleTargetFramework>net10.0-windows</ProGpuWpfSdkSampleTargetFramework>
    <ImplicitUsings>disable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <EnableNETAnalyzers>false</EnableNETAnalyzers>
    <EnforceCodeStyleInBuild>false</EnforceCodeStyleInBuild>
    <NoWarn>`$(NoWarn);IDE0073</NoWarn>
  </PropertyGroup>
</Project>
"@
Set-Content -LiteralPath (Join-Path $projectDirectory "Directory.Build.props") -Value $consumerProps

$configPath = Join-Path $projectDirectory "NuGet.config"
Set-Content -LiteralPath $configPath -Value $nugetConfig

# LibreWPF.Sdk is validated against the .NET 10 SDK (see the publish workflow's consumer smoke);
# without this pin the temporary directory would resolve the newest installed SDK instead.
$consumerGlobalJson = @"
{
  "sdk": {
    "version": "10.0.100",
    "rollForward": "latestFeature"
  }
}
"@
Set-Content -LiteralPath (Join-Path $projectDirectory "global.json") -Value $consumerGlobalJson

$credential = [Environment]::GetEnvironmentVariable("NuGetPackageSourceCredentials_$FeedName")
if ([string]::IsNullOrWhiteSpace($credential)) {
    throw "NuGetPackageSourceCredentials_$FeedName is not set; the published feed cannot be read."
}

# ReferenceMode=Package keeps every ProGPU/WPF assembly coming from the feed instead of this checkout.
# restore carries --configfile; build then runs --no-restore (dotnet build has no --configfile).
$previousNuGetPackages = [Environment]::GetEnvironmentVariable("NUGET_PACKAGES", "Process")
Push-Location -LiteralPath $projectDirectory
try {
    [Environment]::SetEnvironmentVariable("NUGET_PACKAGES", $nugetCache, "Process")
    & dotnet restore $project --configfile $configPath -v:minimal `
        -p:ProGpuWpfReferenceMode=Package -p:ProGpuPackageVersion=$ProGpuPackageVersion -p:RestorePackagesPath=$nugetCache
    if ($LASTEXITCODE -ne 0) {
        throw "Restoring published packages ${PackageVersion} failed ($LASTEXITCODE)."
    }
    & dotnet build $project -c Debug --no-restore -v:minimal `
        -p:ProGpuWpfReferenceMode=Package -p:ProGpuPackageVersion=$ProGpuPackageVersion -p:RestorePackagesPath=$nugetCache
    if ($LASTEXITCODE -ne 0) {
        throw "Building the Showcase from published packages ${PackageVersion} failed ($LASTEXITCODE)."
    }
}
finally {
    [Environment]::SetEnvironmentVariable("NUGET_PACKAGES", $previousNuGetPackages, "Process")
    Pop-Location
}

$appDirectory = Join-Path $projectDirectory "bin/Debug/net10.0-windows"
$appHost = Join-Path $appDirectory "ProGPU.Wpf.ShowcaseApp.exe"
if (!(Test-Path -LiteralPath $appHost -PathType Leaf)) {
    throw "The published-package Showcase build is missing its apphost: $appHost"
}

# Prove the consumed implementation really came from the published feed, not this checkout or an
# upstream feed: every restored LibreWPF.* / ProGPU.* package (SDK, Transport, ProGPU, native runtimes)
# must carry the GitHub Packages source in its .nupkg.metadata, and the SDK must be at the pinned version.
$restoredSdk = Join-Path $nugetCache "librewpf.sdk/$PackageVersion"
if (!(Test-Path -LiteralPath $restoredSdk -PathType Container)) {
    throw "LibreWPF.Sdk $PackageVersion was not restored from the published feed."
}
$ownedPackages = @(Get-ChildItem -LiteralPath $nugetCache -Directory |
    Where-Object { $_.Name -match '^(librewpf|progpu)\.' } |
    ForEach-Object { Get-ChildItem -LiteralPath $_.FullName -Directory })
foreach ($packageVersionDirectory in $ownedPackages) {
    $metadata = Join-Path $packageVersionDirectory.FullName ".nupkg.metadata"
    $label = "$($packageVersionDirectory.Parent.Name)/$($packageVersionDirectory.Name)"
    if (!(Test-Path -LiteralPath $metadata -PathType Leaf)) {
        throw "$label has no .nupkg.metadata; its provenance cannot be proven."
    }
    if (!(Select-String -LiteralPath $metadata -Pattern 'nuget.pkg.github.com' -SimpleMatch -Quiet)) {
        throw "$label was restored from a source other than GitHub Packages."
    }
}

# The audited application and the UIA tool must not see the feed PAT: scrub it for the audit only.
$savedCredentials = @{}
foreach ($entry in @(Get-ChildItem Env: | Where-Object { $_.Name -like 'NuGetPackageSourceCredentials_*' })) {
    $savedCredentials[$entry.Name] = $entry.Value
    [Environment]::SetEnvironmentVariable($entry.Name, $null, "Process")
}
try {
    Write-Host "Running the UI Automation accessibility audit for published packages ${PackageVersion}."
    & (Join-Path $PSScriptRoot "progpu-wpf-windows-accessibility.ps1") `
        -AppHost $appHost -OutputDirectory $OutputDirectory -Scenarios $Scenarios -ReadyTimeoutSeconds $ReadyTimeoutSeconds
    if ($LASTEXITCODE -ne 0) {
        throw "The Windows UI Automation accessibility audit failed for published packages ${PackageVersion} ($LASTEXITCODE)."
    }
}
finally {
    foreach ($name in $savedCredentials.Keys) {
        [Environment]::SetEnvironmentVariable($name, $savedCredentials[$name], "Process")
    }
}

Write-Host "Windows accessibility audit of published packages ${PackageVersion} passed; logs: $OutputDirectory."
