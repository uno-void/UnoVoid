$ErrorActionPreference = "Stop"
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$exe = Join-Path $dir "UnoVoid.exe"
$newExe = Join-Path $dir "UnoVoid_new.exe"

foreach ($procName in @("UnoVoid", "MacShell")) {
    $procs = Get-Process -Name $procName -ErrorAction SilentlyContinue
    if ($procs) {
        $procs | Stop-Process -Force -ErrorAction SilentlyContinue
        for ($i = 0; $i -lt 20; $i++) {
            if (-not (Get-Process -Name $procName -ErrorAction SilentlyContinue)) { break }
            Start-Sleep -Milliseconds 150
        }
        Start-Sleep -Milliseconds 250
    }
}

if (Test-Path $newExe) {
    if (Test-Path $exe) { Remove-Item $exe -Force }
    Rename-Item $newExe -NewName "UnoVoid.exe"
}

Start-Process -FilePath "explorer.exe" -ArgumentList $exe
Start-Sleep -Milliseconds 900
Write-Host "Installed and launched: $exe"
