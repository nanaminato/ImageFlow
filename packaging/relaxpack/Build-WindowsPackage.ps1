#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $ToolsDirectory,
    [ValidatePattern('^[0-9]+(\.[0-9]+){1,3}$')][string] $Version = '1.0.0',
    [string] $OutputDirectory
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$tools = (Resolve-Path $ToolsDirectory).Path
$cli = Join-Path $tools 'cli/RelaxPack.Cli.exe'
$engine = Join-Path $tools 'engine/RelaxPack.Bootstrapper.exe'
if (!(Test-Path -LiteralPath $cli -PathType Leaf) -or !(Test-Path -LiteralPath $engine -PathType Leaf)) {
    throw 'Supply a published RelaxPack win-x64 tools bundle containing CLI and engine.'
}

if (!$OutputDirectory) { $OutputDirectory = Join-Path $repo "output/ImageFlow-$Version-win-x64" }
$output = [IO.Path]::GetFullPath($OutputDirectory, $PWD.Path)
if (Test-Path -LiteralPath $output) { throw "Output already exists: $output" }
[IO.Directory]::CreateDirectory((Split-Path -Parent $output)) | Out-Null

$stage = Join-Path $repo ('.cache/imageflow-package/' + [guid]::NewGuid().ToString('N'))
$payload = Join-Path $stage 'payload'
$build = Join-Path $stage 'build'
[IO.Directory]::CreateDirectory($stage) | Out-Null

Push-Location $repo
try {
    npm run build --prefix src/frontend/imageflow-web
    if ($LASTEXITCODE) { throw 'Angular build failed.' }

    dotnet publish src/backend/ImageFlow.Api -c Release -r win-x64 --self-contained false `
        "-p:ArtifactsPath=$build" "-p:Version=$Version" -p:ImageFlowDesktop=true -p:DebugType=None -o $payload
    if ($LASTEXITCODE) { throw 'Framework-dependent API publish failed.' }

    $assets = Join-Path $repo 'src/frontend/imageflow-web/dist/imageflow-web/browser'
    if (!(Test-Path -LiteralPath (Join-Path $assets 'index.html') -PathType Leaf)) {
        throw 'Angular browser output is missing.'
    }
    $webRoot = [IO.Directory]::CreateDirectory((Join-Path $payload 'wwwroot')).FullName
    Get-ChildItem -LiteralPath $assets -Force | Copy-Item -Destination $webRoot -Recurse
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'appsettings.Desktop.json'),(Join-Path $PSScriptRoot 'START-HERE.md') -Destination $payload

    $runtimeConfig = Get-Content -Raw -LiteralPath (Join-Path $payload 'ImageFlow.Api.runtimeconfig.json') | ConvertFrom-Json
    if ('Microsoft.AspNetCore.App' -notin $runtimeConfig.runtimeOptions.frameworks.name) {
        throw 'The publish does not declare ASP.NET Core as a shared framework.'
    }
    $forbidden = Get-ChildItem -LiteralPath $payload -Recurse -Force | Where-Object {
        $_.Name -in 'appsettings.Local.json','secrets','data','coreclr.dll','hostfxr.dll','hostpolicy.dll','System.Private.CoreLib.dll' -or
        $_.Name -match '^\.env(?:\.|$)|\.(?:db(?:-wal|-shm)?|sqlite3?)$'
    }
    if ($forbidden) { throw 'The publish contains runtime binaries or local application data.' }

    $project = Join-Path $stage 'project.json'
    & $cli init $project $payload ImageFlow ImageFlow $Version ImageFlow --entry ImageFlow.Api.exe
    if ($LASTEXITCODE) { throw 'RelaxPack could not initialize the package project.' }

    $manifest = Get-Content -Raw -LiteralPath $project | ConvertFrom-Json -AsHashtable
    if ('Microsoft.AspNetCore.App' -notin $manifest.runtimeRequirements.framework) {
        throw 'RelaxPack did not infer the ASP.NET Core runtime prerequisite.'
    }
    $manifest.portableZip = $true
    $manifest.icon = 'payload/wwwroot/favicon.ico'
    $manifest.scope = 'user'
    $manifest.registerInstalledApp = $true
    $manifest.installedAppIcon = 'ImageFlow.Api.exe'
    $manifest.launchAfterInstall = 'ImageFlow.Api.exe'
    $manifest.shortcuts = @(@{ name = 'ImageFlow'; location = 'startMenu'; target = 'ImageFlow.Api.exe' })
    $manifest.compression = 'solidBrotli'
    $manifest | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $project -Encoding utf8NoBOM

    & $cli validate $project
    if ($LASTEXITCODE) { throw 'RelaxPack package validation failed.' }
    $plan = & $cli plan --deployment $project
    if ($LASTEXITCODE) { throw 'RelaxPack deployment planning failed.' }
    $plan | Set-Content -LiteralPath (Join-Path $stage 'deployment-plan.json') -Encoding utf8NoBOM

    $result = & $cli compile $project $output
    if ($LASTEXITCODE) { throw 'RelaxPack compilation failed.' }
    $report = $result | ConvertFrom-Json
    foreach ($artifact in $report.artifactDetails) {
        if ((Get-FileHash -LiteralPath $artifact.path -Algorithm SHA256).Hash -ine $artifact.sha256) {
            throw 'An artifact SHA-256 did not match the compiler report.'
        }
        if ([IO.Path]::GetExtension($artifact.path) -ieq '.exe') {
            & $cli inspect --package $artifact.path --sha256 $artifact.sha256 |
                Set-Content -LiteralPath (Join-Path $output 'installer-inspection.json') -Encoding utf8NoBOM
            if ($LASTEXITCODE) { throw 'RelaxPack package inspection failed.' }
        }
    }
    $result | Set-Content -LiteralPath (Join-Path $output 'artifacts.json') -Encoding utf8NoBOM
    Copy-Item -LiteralPath (Join-Path $stage 'deployment-plan.json') -Destination $output
    $report.artifactDetails | Format-Table -AutoSize
}
finally {
    Pop-Location
}
