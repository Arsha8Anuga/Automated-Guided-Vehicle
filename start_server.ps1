<#
.SYNOPSIS
    Skrip Peluncur Otomatis Stack Server AGV Kelompok 1 (Tahap 6)
    1. Menjalankan `docker compose up -d` di `server/infra/` (Mosquitto 1883 + MongoDB 27017) & menunggu port siap.
    2. Membuat/mengaktifkan Python virtual environment di `server/backend/.venv`, menginstal `requirements.txt` jika belum ada,
       dan menjalankan `uvicorn main:app --host 0.0.0.0 --port 8000` di jendela terminal terpisah.
    3. Memastikan dependensi Node.js terpasang dan menjalankan `npm run dev` di `server/frontend/` pada port `5173` di jendela terminal terpisah.
#>

$ErrorActionPreference = "Stop"
$RepoRoot   = Split-Path -Parent $MyInvocation.MyCommand.Path
$InfraDir   = Join-Path $RepoRoot "server\infra"
$BackendDir = Join-Path $RepoRoot "server\backend"
$FrontendDir = Join-Path $RepoRoot "server\frontend"

function Test-TcpPort {
    param(
        [string]$HostName = "127.0.0.1",
        [int]$Port,
        [int]$TimeoutMs = 1000
    )
    try {
        $client = New-Object System.Net.Sockets.TcpClient
        $iar = $client.BeginConnect($HostName, $Port, $null, $null)
        $wait = $iar.AsyncWaitHandle.WaitOne($TimeoutMs, $false)
        if (-not $wait) {
            $client.Close()
            return $false
        }
        $client.EndConnect($iar)
        $client.Close()
        return $true
    }
    catch {
        return $false
    }
}

function Wait-ForPort {
    param(
        [string]$ServiceName,
        [int]$Port,
        [int]$MaxWaitSeconds = 40
    )
    Write-Host -NoNewline "  -> Menunggu $ServiceName (port $Port) siap " -ForegroundColor Cyan
    $elapsed = 0
    while ($elapsed -lt $MaxWaitSeconds) {
        if (Test-TcpPort -Port $Port) {
            Write-Host " [SIAP]" -ForegroundColor Green
            return $true
        }
        Write-Host -NoNewline "."
        Start-Sleep -Seconds 1
        $elapsed++
    }
    Write-Host " [TIMEOUT]" -ForegroundColor Yellow
    return $false
}

Write-Host "==================================================================" -ForegroundColor Cyan
Write-Host "  AGV KELOMPOK 1 — PELUNCUR OTOMATIS INFRASTRUKTUR, BACKEND & UI  " -ForegroundColor Cyan
Write-Host "==================================================================" -ForegroundColor Cyan
Write-Host "Root Proyek : $RepoRoot"

# ------------------------------------------------------------------------------
# 1. Infrastruktur Docker (Mosquitto :1883 + MongoDB :27017)
# ------------------------------------------------------------------------------
Write-Host "`n[1/3] Menjalankan Infrastruktur Broker MQTT & MongoDB (server/infra/)..." -ForegroundColor Yellow
if (Get-Command docker -ErrorAction SilentlyContinue) {
    Push-Location $InfraDir
    try {
        docker compose up -d
        if ($LASTEXITCODE -ne 0) {
            Write-Warning "Perintah 'docker compose up -d' mengembalikan kode non-nol. Pastikan Docker Desktop sedang berjalan."
        }
    }
    finally {
        Pop-Location
    }
    [void](Wait-ForPort -ServiceName "Eclipse Mosquitto MQTT Broker" -Port 1883 -MaxWaitSeconds 30)
    [void](Wait-ForPort -ServiceName "MongoDB Server" -Port 27017 -MaxWaitSeconds 35)
}
else {
    Write-Warning "Perintah 'docker' tidak ditemukan di PATH. Pastikan Mosquitto (1883) dan MongoDB (27017) dijalankan secara lokal atau aktifkan Docker Desktop."
}

# ------------------------------------------------------------------------------
# 2. Backend FastAPI (server/backend/ -> port 8000)
# ------------------------------------------------------------------------------
Write-Host "`n[2/3] Menyiapkan Python Virtual Environment & Backend FastAPI (port 8000)..." -ForegroundColor Yellow
$VenvDir    = Join-Path $BackendDir ".venv"
$VenvPython = Join-Path $VenvDir "Scripts\python.exe"
$ReqFile    = Join-Path $BackendDir "requirements.txt"
$StampFile  = Join-Path $VenvDir ".requirements_installed"

if (-not (Test-Path $VenvPython)) {
    Write-Host "  -> Membuat virtual environment baru di $VenvDir ..." -ForegroundColor Cyan
    python -m venv $VenvDir
}

if (-not (Test-Path $StampFile)) {
    Write-Host "  -> Menginstal paket Python dari requirements.txt ..." -ForegroundColor Cyan
    & $VenvPython -m pip install --upgrade pip
    & $VenvPython -m pip install -r $ReqFile
    Set-Content -Path $StampFile -Value (Get-Date).ToString("o")
}
else {
    Write-Host "  -> Virtual environment & dependensi Python sudah terpasang." -ForegroundColor Green
}

$BackendCmd = "Set-Location '$BackendDir'; `$Host.UI.RawUI.WindowTitle = 'AGV Backend - FastAPI (Port 8000)'; & '$VenvPython' -m uvicorn main:app --host 0.0.0.0 --port 8000"
Write-Host "  -> Meluncurkan Uvicorn FastAPI di jendela terminal terpisah..." -ForegroundColor Cyan
Start-Process powershell.exe -ArgumentList "-NoExit", "-ExecutionPolicy", "Bypass", "-Command", $BackendCmd
[void](Wait-ForPort -ServiceName "FastAPI Backend API & WebSocket" -Port 8000 -MaxWaitSeconds 25)

# ------------------------------------------------------------------------------
# 3. Frontend Vue 3 + Vite (server/frontend/ -> port 5173)
# ------------------------------------------------------------------------------
Write-Host "`n[3/3] Menyiapkan & Meluncurkan Aplikasi Web SCADA + MES (port 5173)..." -ForegroundColor Yellow
$NodeModulesDir = Join-Path $FrontendDir "node_modules"
if (-not (Test-Path $NodeModulesDir)) {
    Write-Host "  -> Menginstal dependensi npm di server/frontend/ ..." -ForegroundColor Cyan
    Push-Location $FrontendDir
    try {
        npm install
    }
    finally {
        Pop-Location
    }
}

$FrontendCmd = "Set-Location '$FrontendDir'; `$Host.UI.RawUI.WindowTitle = 'AGV Frontend - SCADA & MES (Port 5173)'; npm run dev -- --host 0.0.0.0 --port 5173"
Write-Host "  -> Meluncurkan Vite Dev Server di jendela terminal terpisah..." -ForegroundColor Cyan
Start-Process powershell.exe -ArgumentList "-NoExit", "-ExecutionPolicy", "Bypass", "-Command", $FrontendCmd
[void](Wait-ForPort -ServiceName "Vue 3 Vite Dev Server" -Port 5173 -MaxWaitSeconds 25)

Write-Host "`n==================================================================" -ForegroundColor Green
Write-Host "  SELURUH LAYANAN SERVER AGV KELOMPOK 1 AKTIF!                    " -ForegroundColor Green
Write-Host "==================================================================" -ForegroundColor Green
Write-Host "  * MQTT Broker (Mosquitto) : tcp://127.0.0.1:1883  (user: hp / hp123)"
Write-Host "  * MongoDB Database        : mongodb://127.0.0.1:27017/agv_kelompok1"
Write-Host "  * Backend FastAPI & Docs  : http://localhost:8000/docs"
Write-Host "  * Web SCADA Dashboard     : http://localhost:5173/scada"
Write-Host "  * Web MES & OEE Dashboard : http://localhost:5173/mes"
Write-Host "  * Untuk menghentikan      : .\stop_server.ps1"
Write-Host "==================================================================" -ForegroundColor Green
