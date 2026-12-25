param(
    [string]$StateDir = (Join-Path $PSScriptRoot 'state'),
    [int]$AccountId = 2,
    [string]$ApiBase = 'http://127.0.0.1:5000/api/admin',
    # Supply the prefix that identifies your own test LAN, for example by passing
    # -LanPattern; it is deliberately not stored in this public template.
    [string]$LanPattern = 'YOUR_LAN_PREFIX.*'
)
# Local-only daily allowance for one explicitly chosen test account.
New-Item -ItemType Directory -Path $StateDir -Force | Out-Null
# Runs every few minutes; sends exactly one in-game mail on the first run each
# local calendar day when the phone has an active LAN connection to the server.
$ErrorActionPreference = 'Stop'
$log = Join-Path $StateDir 'daily_supply.log'
$statePath = Join-Path $StateDir 'daily_supply_state.json'
$api = $ApiBase.TrimEnd('/')
$today = Get-Date -Format 'yyyy-MM-dd'
function Log([string]$m) { Add-Content -LiteralPath $log -Encoding UTF8 -Value ("[{0}] {1}" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $m) }
try {
    $last = ''
    if (Test-Path -LiteralPath $statePath) { $last = [string](Get-Content -LiteralPath $statePath -Raw -Encoding UTF8 | ConvertFrom-Json).lastGrantDate }
    if ($last -eq $today) { exit 0 }
    $online = @(Get-NetTCPConnection -State Established -ErrorAction SilentlyContinue | Where-Object { $_.LocalPort -eq 5000 -and $_.RemoteAddress -like $LanPattern })
    if ($online.Count -eq 0) { exit 0 }
    $mails = @(Invoke-RestMethod -Uri "$api/account/$AccountId/mails" -TimeoutSec 10)
    $marker = "每日补给 $today"
    $already = @($mails | Where-Object { $_.comment -like "$marker*" -and -not $_.collected })
    if ($already.Count -gt 0) {
        [pscustomobject]@{ lastGrantDate = $today; mailServerId = $already[0].serverId } | ConvertTo-Json | Set-Content -LiteralPath $statePath -Encoding UTF8
        Log "already present for $today (mail $($already[0].serverId)); state adopted"
        exit 0
    }
    $payload = @{
        AccountServerId = $AccountId
        Sender = 'UI_MAILBOX_POST_SENDER_ARONA'
        Comment = "${marker}：青辉石 3000、体力 600、神名文字碎片 100"
        Parcels = @(
            @{ Type='Currency'; Id=3; Amount=3000 },
            @{ Type='Currency'; Id=5; Amount=600 },
            @{ Type='Item'; Id=23; Amount=100 }
        )
    } | ConvertTo-Json -Depth 6 -Compress
    $r = Invoke-RestMethod -Method Post -Uri "$api/mail/send" -ContentType 'application/json; charset=utf-8' -Body ([Text.Encoding]::UTF8.GetBytes($payload)) -TimeoutSec 15
    if (-not $r.success) { throw ('send failed: ' + ($r | ConvertTo-Json -Compress)) }
    $mails = @(Invoke-RestMethod -Uri "$api/account/$AccountId/mails" -TimeoutSec 10)
    $sentMail = $mails | Where-Object { $_.comment -like "$marker*" -and -not $_.collected } | Select-Object -First 1
    [pscustomobject]@{ lastGrantDate = $today; mailServerId = $sentMail.serverId } | ConvertTo-Json | Set-Content -LiteralPath $statePath -Encoding UTF8
    Log "granted $today mail=$($sentMail.serverId) Currency:3x3000 Currency:5x600 Item:23x100"
} catch { Log ('ERROR ' + $_.Exception.Message) }
