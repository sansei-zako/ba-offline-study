param([string]$ServerDir = (Join-Path $PSScriptRoot '..\..\server-runtime'))
# Launches the locally built server in the background; pass -ServerDir explicitly.
$ErrorActionPreference = 'Continue'
$dir = (Resolve-Path $ServerDir).Path
$exe = Join-Path $dir 'SchaleServer.exe'
if (Get-Process -Name SchaleServer -ErrorAction SilentlyContinue) { exit 0 }
Start-Process -FilePath $exe -WorkingDirectory $dir -WindowStyle Hidden `
  -RedirectStandardOutput (Join-Path $dir 'server.log') `
  -RedirectStandardError (Join-Path $dir 'server.err.log')
