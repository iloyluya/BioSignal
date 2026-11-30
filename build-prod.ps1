# Build the frontend and publish the Windows application.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$publish = Join-Path $root 'publish'

Push-Location (Join-Path $root 'frontend')
try {
    if (-not (Test-Path -LiteralPath 'node_modules')) {
        npm.cmd ci
        if ($LASTEXITCODE -ne 0) { throw 'npm ci failed.' }
    }

    npm.cmd run build
    if ($LASTEXITCODE -ne 0) { throw 'Frontend build failed.' }
}
finally {
    Pop-Location
}

dotnet publish (Join-Path $root 'backend\BioSignal.Api\BioSignal.Api.csproj') -c Release -o $publish
if ($LASTEXITCODE -ne 0) { throw 'Backend publish failed.' }

# Refresh the static files in the publish output without touching backend source or SQLite.
$webRoot = Join-Path $publish 'wwwroot'
New-Item -Path $webRoot -ItemType Directory -Force | Out-Null
Copy-Item -Path (Join-Path $root 'frontend\dist\*') -Destination $webRoot -Recurse -Force

Write-Host 'Ready. From publish, run .\BioSignal.Api.exe --urls http://localhost:5090' -ForegroundColor Green
