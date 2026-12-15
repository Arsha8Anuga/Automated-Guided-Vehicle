param([string]$MosquittoDir = 'C:\Program Files\mosquitto', [switch]$ServicesOnly, [switch]$BrokerOnly)
$ErrorActionPreference = 'Stop'
$agvRoot = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$agvData = Join-Path $env:LOCALAPPDATA 'AGVProject'
function Test-AgvPort([int]$Port) {
    $client = [System.Net.Sockets.TcpClient]::new()
    try { $task = $client.ConnectAsync('127.0.0.1', $Port); return $task.Wait(500) -and $client.Connected }
    catch { return $false } finally { $client.Dispose() }
}
foreach ($name in @('mqtt','mqtt/data','mqtt/log','mongo')) { New-Item -ItemType Directory -Force -Path (Join-Path $agvData $name) | Out-Null }
if (-not (Test-AgvPort 1883)) {
    $broker = Join-Path $MosquittoDir 'mosquitto.exe'
    $passwdTool = Join-Path $MosquittoDir 'mosquitto_passwd.exe'
    if (-not (Test-Path $broker)) { throw 'Pasang Eclipse Mosquitto Windows dari https://mosquitto.org/download/ lalu jalankan kembali. Atau berikan -MosquittoDir.' }
    $mqttRoot = Join-Path $agvData 'mqtt'
    $passwd = Join-Path $mqttRoot 'passwd'
    if (-not (Test-Path $passwd)) {
        & $passwdTool -b -c $passwd backend backend123
        if ($LASTEXITCODE -ne 0) { throw 'Gagal membuat password file MQTT.' }
        & $passwdTool -b $passwd hp hp123
        & $passwdTool -b $passwd esp32 esp32123
        & $passwdTool -b $passwd sim sim123
        if ($LASTEXITCODE -ne 0) { throw 'Gagal mengisi akun MQTT.' }
    }
    # Salinan ACL proyek; konfigurasi Docker dan akun yang sudah ada tidak diubah.
    Copy-Item -LiteralPath (Join-Path $agvRoot 'server/infra/mosquitto/acl.conf') -Destination (Join-Path $mqttRoot 'acl.conf') -Force
    $mqttPath = $mqttRoot.Replace('\','/')
    $config = @"
listener 1883 127.0.0.1
protocol mqtt
allow_anonymous false
password_file $mqttPath/passwd
acl_file $mqttPath/acl.conf
persistence true
persistence_location $mqttPath/data/
log_dest stdout
log_dest file $mqttPath/log/mosquitto.log
log_type error
log_type warning
log_type notice
"@
    $configPath = Join-Path $mqttRoot 'mosquitto.conf'
    [IO.File]::WriteAllText($configPath,$config,[Text.UTF8Encoding]::new($false))
    Start-Process -FilePath $broker -ArgumentList @('-c',('"'+$configPath+'"'),'-v') -WorkingDirectory $mqttRoot | Out-Null
}
if ($BrokerOnly) {
    for ($i=0;$i -lt 20;$i++) { if (Test-AgvPort 1883) { Write-Host 'Broker MQTT siap di 127.0.0.1:1883'; exit }; Start-Sleep -Milliseconds 500 }
    throw 'Broker belum siap; periksa log Mosquitto.'
}
if (-not (Test-AgvPort 27017)) {
    $mongo = Get-ChildItem -Path "$env:ProgramFiles\MongoDB\Server\*\bin\mongod.exe" -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $mongo) { throw 'Mosquitto telah disiapkan. Pasang MongoDB Community Server Windows, lalu jalankan kembali skrip ini.' }
    $dbPath = Join-Path $agvData 'mongo'
    $logPath = Join-Path $agvData 'mongo.log'
    Start-Process -FilePath $mongo.FullName -ArgumentList @('--dbpath',('"'+$dbPath+'"'),'--bind_ip','127.0.0.1','--port','27017','--logpath',('"'+$logPath+'"'),'--logappend') | Out-Null
}
for ($i=0;$i -lt 20;$i++) { if ((Test-AgvPort 1883) -and (Test-AgvPort 27017)) { break }; Start-Sleep -Milliseconds 500 }
if (-not (Test-AgvPort 1883) -or -not (Test-AgvPort 27017)) { throw "Layanan belum siap. Cek log pada $agvData." }
if ($ServicesOnly) { Write-Host 'MQTT :1883 dan MongoDB :27017 siap.'; exit }
$uv = Get-Command uv -ErrorAction SilentlyContinue
$uvPath = if ($uv) { $uv.Source } else { Join-Path $env:USERPROFILE '.local\bin\uv.exe' }
if (-not (Test-Path $uvPath)) { throw 'uv belum ditemukan. Pasang uv atau tambahkan ke PATH.' }
$venv = Join-Path $agvRoot 'server/backend/.venv'
$py = Join-Path $venv 'Scripts/python.exe'
if (-not (Test-Path $py)) { & $uvPath venv --python 3.12 $venv; if ($LASTEXITCODE -ne 0) { throw 'Gagal membuat venv.' } }
& $uvPath pip install --python $py -r (Join-Path $agvRoot 'server/backend/requirements.txt')
if ($LASTEXITCODE -ne 0) { throw 'Instalasi dependensi backend gagal.' }
$env:MQTT_MOCK = '0'; $env:USE_MONGOMOCK = '0'
if (-not (Test-AgvPort 8000)) { Start-Process -FilePath $py -WorkingDirectory $agvRoot -ArgumentList @('-m','uvicorn','server.backend.main:app','--host','127.0.0.1','--port','8000') | Out-Null }
$front = Join-Path $agvRoot 'server/frontend'
Push-Location $front
try { & npm.cmd ci --no-audit --no-fund; if ($LASTEXITCODE -ne 0) { throw 'npm ci gagal.' } } finally { Pop-Location }
if (-not (Test-AgvPort 5173)) { Start-Process -FilePath $env:ComSpec -WorkingDirectory $front -ArgumentList '/k npm.cmd run dev -- --host 127.0.0.1' | Out-Null }
Write-Host 'Buka http://localhost:5173 dan pilih sumber Simulator.'
Write-Host 'Unity: broker 127.0.0.1:1883; gunakan prefix dan akun proyek yang sudah tersedia.'
Write-Host 'Periksa http://127.0.0.1:8000/api/health: db_mode=mongo, mqtt_connected=true.'
