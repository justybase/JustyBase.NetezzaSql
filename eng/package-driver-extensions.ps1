<#
.SYNOPSIS
Builds on-demand driver extension packages (NativeAOT sidecars) for JustyBase hosts.

Each package is a flat zip: sidecar exe (+ native payloads such as duckdb.dll)
and extension.json manifest. Hosts install it via DatabaseExtensionService
(Settings -> RPC services / Database extensions) instead of linking the
driver into the application installer.

.EXAMPLE
  ./eng/package-driver-extensions.ps1 -Version 0.9.0 -Rid win-x64
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $false)] [string] $Version = '0.9.0',
    [Parameter(Mandatory = $false)] [string] $Rid = 'win-x64',
    [Parameter(Mandatory = $false)] [string] $OutputRoot = ''
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if ([string]::IsNullOrWhiteSpace($OutputRoot)) { $OutputRoot = Join-Path $root 'artifacts\extensions' }
$output = [IO.Path]::GetFullPath($OutputRoot)
New-Item -ItemType Directory -Path $output -Force | Out-Null

$drivers = @(
    @{ Id = 'mysql'; Project = 'JustyBase.MySql.DriverHost\JustyBase.MySql.DriverHost.csproj'; Exe = 'justybase-driver-host-mysql' },
    @{ Id = 'duckdb'; Project = 'JustyBase.DuckDb.DriverHost\JustyBase.DuckDb.DriverHost.csproj'; Exe = 'justybase-driver-host-duckdb' },
    @{ Id = 'oracle'; Project = 'JustyBase.Oracle.DriverHost\JustyBase.Oracle.DriverHost.csproj'; Exe = 'justybase-driver-host-oracle' }
)

foreach ($driver in $drivers) {
    $exeName = if ($Rid -like 'win-*') { "$($driver.Exe).exe" } else { $driver.Exe }
    $stage = Join-Path $output "stage-$($driver.Id)-$Rid"
    Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
    Write-Host "=== $($driver.Id) ($Rid) ===" -ForegroundColor Cyan
    dotnet publish (Join-Path $root $driver.Project) -c Release -r $Rid --self-contained `
        -p:Version=$Version -p:DebugType=None -p:DebugSymbols=false -o $stage --nologo
    if ($LASTEXITCODE -ne 0) { throw "Publish failed for $($driver.Id) with exit code $LASTEXITCODE" }

    # Strip debug/documentation leftovers (NativeAOT still emits a native PDB).
    Get-ChildItem $stage -Recurse -File -Include '*.pdb', '*.dbg' | Remove-Item -Force
    Get-ChildItem $stage -Recurse -File -Filter '*.xml' |
        Where-Object { (Get-Content $_.FullName -TotalCount 2 -ErrorAction SilentlyContinue) -match '<doc' } |
        Remove-Item -Force

    if (-not (Test-Path (Join-Path $stage $exeName))) { throw "Sidecar exe $exeName not found in publish output" }

    $files = Get-ChildItem $stage -Recurse -File | ForEach-Object {
        @{ name = $_.FullName.Replace($stage + '\', '').Replace('\', '/'); sha256 = (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant() }
    }
    $manifest = @{
        id = $driver.Id; version = $Version; rid = $Rid; exe = $exeName; files = @($files)
    } | ConvertTo-Json -Depth 4
    Set-Content -Path (Join-Path $stage 'extension.json') -Value $manifest -Encoding utf8

    $pascal = $driver.Id.Substring(0, 1).ToUpperInvariant() + $driver.Id.Substring(1)
    $zip = Join-Path $output "JustyBase-${pascal}Extension-$Version-$Rid.zip"
    Remove-Item $zip -Force -ErrorAction SilentlyContinue
    Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip -Force
    $hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    $sizeMb = [Math]::Round((Get-Item $zip).Length / 1MB, 1)
    Write-Host "Package: $zip ($sizeMb MB)"
    Write-Host "SHA256:  $hash"
    Write-Host "$hash  $(Split-Path $zip -Leaf)" | Set-Content -Encoding ascii (Join-Path $output "JustyBase-${pascal}Extension-$Version-$Rid.zip.sha256")
}

Write-Host ''
Write-Host 'Driver extension packages written to:' -ForegroundColor Green
Write-Host "  $output"
