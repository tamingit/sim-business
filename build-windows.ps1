# Builds the Windows app: one self-contained SimBusiness.exe in .\publish\windows
# Needs: .NET 8 SDK and Node.js 20+ (both only on the build machine, not on PCs that run the app).
#   powershell -ExecutionPolicy Bypass -File .\build-windows.ps1

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$out = Join-Path $root 'publish\windows'

Write-Host '1/2 Building the web UI...'
Push-Location (Join-Path $root 'web')
try {
    npm ci --no-audit --no-fund
    if ($LASTEXITCODE -ne 0) { throw 'npm ci failed.' }
    npm run build
    if ($LASTEXITCODE -ne 0) { throw 'npm run build failed.' }
}
finally { Pop-Location }

Write-Host '2/2 Building SimBusiness.exe...'
dotnet publish (Join-Path $root 'src\Tx.Desktop\Tx.Desktop.csproj') -c Release -o $out
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }

$exe = Join-Path $out 'SimBusiness.exe'
$size = [math]::Round((Get-Item $exe).Length / 1MB, 1)
Write-Host ""
Write-Host "Done: $exe ($size MB)"
