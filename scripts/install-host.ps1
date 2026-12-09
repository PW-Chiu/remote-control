# 在「被控端」電腦上執行：安裝到 %LOCALAPPDATA%\RemoteControl、設定密碼、開放防火牆、
# 設定登入時以系統管理員權限自動啟動（遠端才能操作系統管理員視窗），然後啟動。
$ErrorActionPreference = 'Stop'

# 需要系統管理員權限：不是的話自動重新以系統管理員執行
$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) {
    Write-Host '需要系統管理員權限，請在跳出的視窗按「是」… / Administrator rights needed, click Yes in the prompt...'
    Start-Process powershell.exe -Verb RunAs -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`""
    exit
}

$dir = Join-Path $env:LOCALAPPDATA 'RemoteControl'
$exe = Join-Path $dir 'RCHost.exe'

Get-Process RCHost -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 800
New-Item -ItemType Directory -Force $dir | Out-Null
Copy-Item (Join-Path $PSScriptRoot 'RCHost.exe') $exe -Force
# 網頁版「連 Linux（SSH）」用的函式庫與授權檔
foreach ($f in 'Renci.SshNet.dll', 'SSH.NET-LICENSE.txt', 'xterm.js-LICENSE.txt') {
    $src = Join-Path $PSScriptRoot $f
    if (Test-Path $src) { Copy-Item $src (Join-Path $dir $f) -Force }
}

if (Test-Path (Join-Path $dir 'host.ini')) {
    Write-Host '已有設定，保留原本的密碼與連接埠（要修改請用右下角圖示的「修改密碼」） / Existing settings kept (change them from the tray icon)'
} else {
    Write-Host '請在跳出的視窗設定連接埠與密碼… / Set the port and password in the window...'
    Start-Process $exe -ArgumentList '--setup' -Wait
    if (-not (Test-Path (Join-Path $dir 'host.ini'))) { throw '沒有完成設定 / Setup was not completed' }
}

Write-Host '設定登入時以系統管理員權限自動啟動… / Setting up autostart with administrator rights...'
Start-Process $exe -ArgumentList '--autostart', 'on' -Wait

Write-Host '允許黑屏時把螢幕調成全黑（連開始選單也遮住）… / Allowing a fully black screen...'
$icm = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ICM'
if (-not (Test-Path $icm)) { New-Item $icm -Force | Out-Null }
New-ItemProperty -Path $icm -Name 'GdiIcmGammaRange' -Value 256 -PropertyType DWord -Force | Out-Null

Write-Host '新增 Windows 防火牆規則… / Adding Windows Firewall rule...'
netsh advfirewall firewall delete rule name="RemoteControl Host" | Out-Null
netsh advfirewall firewall add rule name="RemoteControl Host" dir=in action=allow protocol=TCP program="$exe" enable=yes | Out-Null

Start-Process $exe
Write-Host ''
Write-Host '安裝完成，RCHost 已在背景以系統管理員權限執行。 / Done. RCHost is running in the background as administrator.' -ForegroundColor Green
$port = (Get-Content (Join-Path $dir 'host.ini') | Where-Object { $_ -match '^Port=' }) -replace 'Port=', ''
Write-Host "控制端請連線到 / Connect to: <this PC's Tailscale IP>:$port"
Write-Host '第一次安裝這版後請重新開機一次，黑屏才能完全遮住開始選單。 / Please restart once after the first install.' -ForegroundColor Yellow
Read-Host '按 Enter 關閉 / Press Enter to close'
