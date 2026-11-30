# Launch the development environment in Windows PowerShell.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$frontend = Join-Path $root 'frontend'
$backend = Join-Path $root 'backend\BioSignal.Api'

foreach ($port in 5090, 5174) {
    if (Get-NetTCPConnection -State Listen -LocalPort $port -ErrorAction SilentlyContinue) {
        throw "Port $port is already in use. If BioSignal is running, open http://localhost:5174."
    }
}

dotnet restore (Join-Path $root 'BioSignal.sln')
if ($LASTEXITCODE -ne 0) { throw 'Backend restore failed.' }

Push-Location $frontend
try {
    if (-not (Test-Path -LiteralPath 'node_modules')) {
        npm.cmd ci
        if ($LASTEXITCODE -ne 0) { throw 'npm ci failed.' }
    }
}
finally {
    Pop-Location
}

Write-Host 'Backend: http://localhost:5090/swagger' -ForegroundColor Green
Start-Process powershell -WorkingDirectory $backend -ArgumentList '-NoExit', '-Command', 'dotnet run --no-restore --launch-profile BioSignal.Api'

Write-Host 'Frontend: http://localhost:5174' -ForegroundColor Green
Start-Process powershell -WorkingDirectory $frontend -ArgumentList '-NoExit', '-Command', 'npm.cmd run dev'

$deadline = (Get-Date).AddSeconds(60)
do {
    try {
        Invoke-WebRequest 'http://localhost:5090/api/system/info' -UseBasicParsing -TimeoutSec 2 | Out-Null
        Invoke-WebRequest 'http://localhost:5174/' -UseBasicParsing -TimeoutSec 2 | Out-Null
        Start-Process 'http://localhost:5174'
        return
    }
    catch {
        Start-Sleep -Milliseconds 500
    }
} while ((Get-Date) -lt $deadline)

throw 'BioSignal did not become ready. Check the backend and frontend windows.'
