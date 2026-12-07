<#
.SYNOPSIS
    One-command SANDBOX launcher for the full DriveOps stack (test-mode Stripe only).

.DESCRIPTION
    End-to-end, idempotent startup for local testing on any dev machine:

      1. Prereq check (docker, dotnet, flutter, adb; stripe CLI optional)
      2. Sandbox guard (only pk_test_/sk_test_/rk_test_ TEST keys are accepted)
      3. Stripe keys read from DriveOpsAPI/.env (optional fallback + webhook)
      4. docker compose up -d (MySQL, Keycloak, RabbitMQ, Adminer)
      5. stripe listen spawned in its own window when available; a printed whsec_...
         is captured from its log (optional - charges confirm synchronously)
      6. DriveOpsAPI (:5032) + DriveOpsRealtime (:5033) started in separate windows
      7. adb reverse tunnels (8081/5032/5033) for a physical Android device
      8. flutter run for the mobile app (API_HOST=localhost; pk key compiled in)
         and optionally the management desktop app

    Everything Stripe is TEST mode. Use the sandbox cards:
      4242 4242 4242 4242  success
      4000 0027 6000 3184  3DS
      4000 0000 0000 9995  decline -> exercises the in-app retry flow

    Stripe keys are read from DriveOpsAPI/.env (STRIPE_SECRET_KEY, optional
    STRIPE_FALLBACK_SECRET_KEY / STRIPE_WEBHOOK_SECRET). No key argument is
    needed on a normal run. `stripe listen` is attempted when the CLI is
    available but webhooks are optional (charges are confirmed synchronously).

    Run:  pwsh scripts/start-sandbox.ps1

.PARAMETER StripeSecretKey
    Optional override (sk_test_... or rk_test_...). Overrides .env for this run.

.PARAMETER PhoneSerial
    adb serial of the Android device. Required only when multiple devices are
    connected (USB and/or wireless adb).

.PARAMETER SkipMobile / SkipDesktop
    Don't launch the mobile / desktop Flutter app.

.EXAMPLE
    pwsh scripts/start-sandbox.ps1
.EXAMPLE
    pwsh scripts/start-sandbox.ps1 -StripeSecretKey rk_test_abc123
.EXAMPLE
    pwsh scripts/start-sandbox.ps1 -PhoneSerial 5tmvxsp7kzpborqs -SkipDesktop
#>
param(
    [string]$StripeSecretKey,
    [string]$PhoneSerial,
    [switch]$SkipMobile,
    [switch]$SkipDesktop
)

$ErrorActionPreference = 'Stop'
$root        = Split-Path $PSScriptRoot -Parent
$apiProject  = Join-Path $root 'DriveOpsAPI\DriveOps'
$rtProject   = Join-Path $root 'DriveOpsRealtime\DriveOpsRealtime'
$composeFile = Join-Path $root 'DriveOpsAPI\docker-compose.yml'
$mobileDir   = Join-Path $root 'driveops_mobile'
$mgmtDir     = Join-Path $root 'driveops_management'
$keysFile    = Join-Path $mobileDir 'stripe_keys.json'
$adbReverse  = Join-Path $mobileDir 'tool\adb_reverse.ps1'
$sandboxDir  = Join-Path $root '.sandbox'
$stripeLog   = Join-Path $sandboxDir 'stripe-listen.log'

function Write-Step([string]$msg) { Write-Host "`n==> $msg" -ForegroundColor Cyan }
function Wait-Port([int]$Port, [string]$Name, [int]$TimeoutSec = 90) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.Elapsed.TotalSeconds -lt $TimeoutSec) {
        try {
            $c = New-Object System.Net.Sockets.TcpClient
            $c.Connect('localhost', $Port); $c.Close()
            Write-Host "  $Name up on :$Port" -ForegroundColor DarkGray
            return
        } catch { Start-Sleep -Milliseconds 500 }
    }
    throw "Timed out waiting for $Name on port $Port"
}
function Wait-HttpOk([string]$Url, [int]$TimeoutSec = 180) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.Elapsed.TotalSeconds -lt $TimeoutSec) {
        try {
            $r = Invoke-WebRequest -Uri $Url -UseBasicParsing -TimeoutSec 5
            if ($r.StatusCode -eq 200) { return }
        } catch { Start-Sleep -Seconds 2 }
    }
    throw "Timed out waiting for $Url"
}
function Wait-ContainerHealthy([string]$Name, [int]$TimeoutSec = 180) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.Elapsed.TotalSeconds -lt $TimeoutSec) {
        $state = docker inspect -f '{{.State.Status}}|{{if .State.Health}}{{.State.Health.Status}}{{end}}' $Name 2>$null
        if ($LASTEXITCODE -ne 0) {
            throw "Container '$Name' was not found. Is the compose stack up?"
        }
        $status, $health = $state -split '\|', 2
        if ($status -eq 'exited' -or $status -eq 'dead') {
            $tail = (docker logs $Name --tail 40 2>&1 | Out-String).Trim()
            throw "Container '$Name' exited during startup. Last logs:`n$tail"
        }
        if ($status -eq 'running' -and ($health -eq '' -or $health -eq 'healthy')) { return }
        Start-Sleep -Milliseconds 500
    }
    $tail = (docker logs $Name --tail 40 2>&1 | Out-String).Trim()
    throw "Container '$Name' did not become healthy within ${TimeoutSec}s. Last logs:`n$tail"
}

# ---------- 1. Prereqs ----------
Write-Step 'Checking prerequisites'
foreach ($cmd in 'docker', 'dotnet', 'flutter') {
    if (-not (Get-Command $cmd -ErrorAction SilentlyContinue)) {
        throw "'$cmd' not found on PATH. Install it first."
    }
}
if (-not (Get-Command stripe -ErrorAction SilentlyContinue)) {
    Write-Warning 'Stripe CLI not found - webhook reconciliation will be disabled (optional).'
}
$adb = Join-Path $env:LOCALAPPDATA 'Android\Sdk\platform-tools\adb.exe'
if (-not (Test-Path $adb)) { $adb = 'adb' }
Write-Host '  docker / dotnet / flutter / adb OK' -ForegroundColor DarkGray

# ---------- 2. Sandbox guard ----------
$envFile = Join-Path $root 'DriveOpsAPI\.env'
if (-not (Test-Path $envFile)) {
    throw "DriveOpsAPI/.env is missing. Extract .env-tajne.zip (password: fit) into DriveOpsAPI/ before starting the sandbox."
}

# The mobile app compiles in its pk_test_ publishable key by default; the file
# is now optional and only used when someone wants to override it.
if (Test-Path $keysFile) {
    $pubKey = (Get-Content $keysFile -Raw | ConvertFrom-Json).STRIPE_PUBLISHABLE_KEY
    if ($pubKey -notmatch '^pk_test_') { throw "stripe_keys.json must hold a TEST publishable key (pk_test_...). Live keys are refused." }
}
if ($StripeSecretKey -and $StripeSecretKey -notmatch '^(sk|rk)_test_') {
    throw 'Only TEST secret/restricted keys (sk_test_... or rk_test_...) are accepted in the sandbox launcher.'
}

# ---------- 3. Stripe keys from .env (no user-secrets / argument required) ----------
Write-Step 'Stripe keys (.env)'
$envStripeKey = $null
$envStripeFallback = $null
foreach ($line in Get-Content $envFile) {
    if ($line -match '^\s*STRIPE_SECRET_KEY\s*=\s*(.*)$') { $envStripeKey = $Matches[1].Trim().Trim('"').Trim("'") }
    elseif ($line -match '^\s*STRIPE_FALLBACK_SECRET_KEY\s*=\s*(.*)$') { $envStripeFallback = $Matches[1].Trim().Trim('"').Trim("'") }
}

if ($StripeSecretKey) {
    $env:Stripe__SecretKey = $StripeSecretKey
    Write-Host '  using -StripeSecretKey override for this run' -ForegroundColor DarkGray
} elseif ($envStripeKey) {
    $env:Stripe__SecretKey = $envStripeKey
    Write-Host "  STRIPE_SECRET_KEY loaded ($($envStripeKey.Substring(0,8))...)" -ForegroundColor DarkGray
} else {
    Write-Warning 'No STRIPE_SECRET_KEY in DriveOpsAPI/.env. Estimate/request work, but card payments will fail until a key is set.'
}
if ($envStripeFallback) {
    $env:Stripe__FallbackSecretKey = $envStripeFallback
    Write-Host '  STRIPE_FALLBACK_SECRET_KEY loaded' -ForegroundColor DarkGray
}

# ---------- 4. No stale backends (an old API would hold an outdated whsec) ----------
foreach ($p in 5032, 5033) {
    if (Get-NetTCPConnection -LocalPort $p -State Listen -ErrorAction SilentlyContinue) {
        throw "Port $p is already in use. Stop the running backend first (its Stripe webhook secret would be stale)."
    }
}

# ---------- 5. Infra ----------
Write-Step 'Starting infrastructure (docker compose)'
docker compose -f $composeFile up -d | Out-Null
Wait-Port 3306 'MySQL'
# Wait-Port only proves *something* accepts TCP; the MySQL entrypoint can die
# (e.g. a CRLF init script on Windows) right after. Assert the container's real
# health so a crash surfaces its logs here instead of timing out on Keycloak.
Wait-ContainerHealthy 'mysql'
Wait-Port 5672 'RabbitMQ'
Wait-Port 8081 'Keycloak' -TimeoutSec 180
try {
    # The port opens before the realm import finishes; apps must not launch until login actually works.
    Wait-HttpOk 'http://localhost:8081/realms/driveops-dev' -TimeoutSec 180
    Write-Host '  driveops-dev realm imported and ready' -ForegroundColor DarkGray
} catch {
    throw "Keycloak did not finish importing the driveops-dev realm. Check 'docker logs keycloak'. $_"
}

# ---------- 6. Stripe listen (optional webhook reconciliation) ----------
Write-Step 'Starting stripe listen (optional webhook secret)'
$stripeCmd = Get-Command stripe -ErrorAction SilentlyContinue
if ($stripeCmd) {
    Get-Process stripe -ErrorAction SilentlyContinue | Stop-Process -Force
    New-Item -ItemType Directory -Force -Path $sandboxDir | Out-Null
    if (Test-Path $stripeLog) { Remove-Item $stripeLog -Force }

    Start-Process pwsh -ArgumentList @(
        '-NoExit', '-Command',
        "stripe listen --events `"payment_intent.succeeded,payment_intent.payment_failed`" --forward-to localhost:5032/api/payment/webhook 2>&1 | Tee-Object -FilePath `"$stripeLog`""
    ) | Out-Null

    $whsec = $null
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.Elapsed.TotalSeconds -lt 20 -and -not $whsec) {
        Start-Sleep -Milliseconds 500
        if (Test-Path $stripeLog) {
            $log = Get-Content $stripeLog -Raw
            if ($log -match '(whsec_[A-Za-z0-9]+)') { $whsec = $Matches[1] }
            elseif ($log -match 'stripe login|not authenticated|Invalid API key') { break }
        }
    }
    if ($whsec) {
        # Used by the API child process only; no user-secrets write needed.
        $env:Stripe__WebhookSecret = $whsec
        Write-Host "  webhook secret captured ($($whsec.Substring(0,12))...)" -ForegroundColor DarkGray
    } else {
        Write-Warning 'No webhook secret captured. Charges still work; only async webhook reconciliation is disabled.'
    }
} else {
    Write-Warning 'Stripe CLI not found. Charges still work; webhook reconciliation is disabled. Install it only if you need webhooks.'
}

# ---------- 7. Backends ----------
# Sequential on purpose: both projects transitively build DriveOps.RealTime.Contracts
# into the same obj/ folder; launching them concurrently races on that DLL (CS2012 file lock).
Write-Step 'Starting DriveOpsAPI (:5032)'
Start-Process pwsh -ArgumentList @('-NoExit', '-Command', "dotnet run --project `"$apiProject`"") | Out-Null
Wait-HttpOk 'http://localhost:5032/swagger/index.html'
Write-Host '  API responding on :5032' -ForegroundColor DarkGray

Write-Step 'Starting DriveOpsRealtime (:5033)'
Start-Process pwsh -ArgumentList @('-NoExit', '-Command', "dotnet run --project `"$rtProject`"") | Out-Null
Wait-HttpOk 'http://localhost:5033/api/chat/debug'
Write-Host '  Realtime responding on :5033' -ForegroundColor DarkGray

# ---------- 8. adb reverse tunnels ----------
Write-Step 'Configuring adb reverse tunnels'
$deviceLines = @(& $adb devices | Where-Object { $_ -match "`tdevice$" })
if ($deviceLines.Count -eq 0) {
    Write-Warning 'No adb device connected - skipping tunnels and mobile launch. Connect the phone (USB or wireless adb) and re-run tool/adb_reverse.ps1.'
} else {
    if ($deviceLines.Count -gt 1 -and -not $PhoneSerial) {
        throw "Multiple adb devices found. Re-run with -PhoneSerial <id>:`n$($deviceLines -join "`n")"
    }
    if (-not $PhoneSerial) { $PhoneSerial = ($deviceLines[0] -split "`t")[0].Trim() }
    & $adbReverse -Serial $PhoneSerial
}

# ---------- 9. Flutter apps ----------
if (-not $SkipMobile -and $deviceLines.Count -gt 0) {
    Write-Step "Launching mobile app on $PhoneSerial"
    # The pk_test_ publishable key is compiled in; only pass the optional
    # override file when it exists.
    $stripeDefine = if (Test-Path $keysFile) { '--dart-define-from-file=stripe_keys.json ' } else { '' }
    Start-Process pwsh -ArgumentList @(
        '-NoExit', '-Command',
        "Set-Location `"$mobileDir`"; flutter run $stripeDefine--dart-define=API_HOST=localhost -d $PhoneSerial"
    ) | Out-Null
}
if (-not $SkipDesktop) {
    Write-Step 'Launching management desktop app'
    Start-Process pwsh -ArgumentList @(
        '-NoExit', '-Command',
        "Set-Location `"$mgmtDir`"; flutter run -d windows"
    ) | Out-Null
}

# ---------- Summary ----------
Write-Host @"

===================  SANDBOX READY  ===================
API :5032 | Realtime :5033 | Keycloak :8081 | RabbitMQ :5672 (UI :15672) | Adminer :8089

Seed logins (password = username):
  admin/admin, dispatcher/dispatcher (management)
  marcusjohnson, sarahwilliams, davidchen, emilyrodriguez, jamesbrown (drivers)
  johndoe, janesmith, bobwilson (customers)

Stripe TEST cards:
  4242 4242 4242 4242   success
  4000 0027 6000 3184   3DS
  4000 0000 0000 9995   decline -> retry flow (webhook optional; see log path below)

Webhook log: $stripeLog
Stop: close the spawned windows, then 'docker compose -f "$composeFile" down'.
========================================================
"@ -ForegroundColor Green
