<#
.SYNOPSIS
    Skrip Penghenti Rapi Stack Server AGV Kelompok 1 (Tahap 6)
    1. Menghentikan proses terminal dev Backend FastAPI (port 8000) dan Frontend Vite (port 5173).
    2. Menjalankan `docker compose down` di `server/infra/` untuk mematikan container Mosquitto dan MongoDB dengan rapi.
#>

$ErrorActionPreference = "Continue"
$RepoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$InfraDir = Join-Path $RepoRoot "server\infra"

function Stop-ProcessOnPort {
    param(
        [int]$Port,
        [string]$Label
    )
    try {
        $conns = Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue
        if ($conns) {
            $pids = $conns | Select-Object -ExpandProperty OwningProcess -Unique
            foreach ($procId in $pids) {
                if ($procId -gt 4) {
                    Write-Host "  -> Menghentikan $Label (PID $procId pada port $Port)..." -ForegroundColor Cyan
                    Stop-Process -Id $procId -Force -ErrorAction SilentlyContinue
                }
            }
        }
        else {
            Write-Host "  -> Tidak ada proses aktif pada port $Port ($Label)." -ForegroundColor DarkGray
        }
    }
    catch {
        Write-Warning "Gagal memeriksa/menghentikan port ${Port}: $_"
    }
}

Write-Host "==================================================================" -ForegroundColor Cyan
Write-Host "  AGV KELOMPOK 1 — MENGHENTIKAN LAYANAN SERVER & DOCKER           " -ForegroundColor Cyan
Write-Host "==================================================================" -ForegroundColor Cyan

Write-Host "`n[1/2] Menghentikan proses dev server Frontend (5173) & Backend (8000)..." -ForegroundColor Yellow
Stop-ProcessOnPort -Port 5173 -Label "Frontend Vite Dev Server"
Stop-ProcessOnPort -Port 8000 -Label "Backend FastAPI Uvicorn"

Write-Host "`n[2/2] Mematikan container Docker (Mosquitto & MongoDB) di server/infra/..." -ForegroundColor Yellow
if (Get-Command docker -ErrorAction SilentlyContinue) {
    Push-Location $InfraDir
    try {
        docker compose down
    }
    finally {
        Pop-Location
    }
}
else {
    Write-Warning "Perintah 'docker' tidak ditemukan di PATH."
}

Write-Host "`n[SELESAI] Seluruh layanan server AGV Kelompok 1 telah dihentikan dengan rapi." -ForegroundColor Green
