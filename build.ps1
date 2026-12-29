# 用 Windows 內建的 .NET Framework 編譯器編譯，不需要安裝任何東西
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { $csc = "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe" }

$hostOut = Join-Path $root 'dist\Host'
$clientOut = Join-Path $root 'dist\Client'
New-Item -ItemType Directory -Force $hostOut, $clientOut | Out-Null

$refs = '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:System.Security.dll', '/r:System.Management.dll'
$wpf = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\WPF"
if (-not (Test-Path $wpf)) { $wpf = "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\WPF" }
$uia = "/lib:$wpf", '/r:UIAutomationClient.dll', '/r:UIAutomationTypes.dll', '/r:WindowsBase.dll'
# Windows 10/11 內建的臉部偵測（WinRT）：直接參考系統裡的 .winmd，不需要另外安裝 SDK
$fw = Split-Path $csc
$wm = "$env:WINDIR\System32\WinMetadata"
$winrt = "/r:$wm\Windows.Foundation.winmd", "/r:$wm\Windows.Media.winmd", "/r:$wm\Windows.Graphics.winmd", "/r:$wm\Windows.Storage.winmd", "/r:$fw\System.Runtime.dll"
$common = '/nologo', '/optimize+', '/target:winexe', '/platform:anycpu', '/codepage:65001', "/win32icon:$root\assets\app.ico"

# 安全桌面小幫手：單獨編成 EXE，包進 RCHost.exe，用到時才以系統身分解開啟動
$helperExe = Join-Path $root 'dist\RCHelper.exe'
& $csc /nologo /optimize+ /target:exe /platform:anycpu /codepage:65001 /r:System.dll /r:System.Core.dll "/out:$helperExe" "$root\src\Helper\RCHelper.cs"
if ($LASTEXITCODE -ne 0) { throw 'RCHelper 編譯失敗' }
# 遠端攝影機元件：單獨編成 DLL，包進 RCHost.exe，用到時才解開
$camDll = Join-Path $root 'dist\RCCam.dll'
& $csc /nologo /optimize+ /target:library /platform:anycpu /codepage:65001 /r:System.dll /r:System.Core.dll "/out:$camDll" "$root\src\Cam\RCCam.cs"
if ($LASTEXITCODE -ne 0) { throw 'RCCam 編譯失敗' }
& $csc @common @refs "/out:$hostOut\RCHost.exe" "/resource:$camDll,RCCam.dll" "$root\src\Host\CamFeed.cs" "/resource:$helperExe,RCHelper.exe" "$root\src\Host\SecureDesktop.cs" "$root\src\Host\LogonService.cs" "$root\src\Host\LockBlack.cs" /r:System.ServiceProcess.dll "$root\src\Host\HttpsSetup.cs" "/resource:$root\src\Web\web.html,web.html" "/resource:$root\assets\web-icon.png,web-icon.png" "$root\src\Host\WebServer.cs" "$root\src\Common\Lang.cs" "$root\src\Common\Protocol.cs" "$root\src\Common\Wake.cs" "$root\src\Common\ClipSync.cs" "$root\src\Common\FileTransfer.cs" "$root\src\Common\Audio.cs" "$root\src\Common\NetLog.cs" "$root\src\Common\SyncProbe.cs" "$root\src\Common\AppVersion.cs" "$root\src\Host\Updater.cs" "$root\src\Host\DisplayMode.cs" "$root\src\Common\Video.cs" "$root\src\Host\Host.cs" "$root\src\Host\Privacy.cs" "$root\src\Host\Tray.cs" "$root\src\Host\Standby.cs" "$root\src\Host\Autostart.cs" "$root\src\Host\MicSwitch.cs" "$root\src\Host\Caret.cs" "$root\src\Host\Dxgi.cs" "$root\src\Host\Loopback.cs" "$root\src\Host\SyncTest.cs" "$root\src\Host\CursorImage.cs" "$root\src\Host\Camera.cs" "$root\src\Host\Face.cs" "$root\src\Host\Telegram.cs" "$root\src\Host\SshWeb.cs" "$root\src\Client\Ssh\Vpn.cs" "$root\src\Client\Ssh\SshSites.cs" "/resource:$root\src\Web\linux.html,linux.html" "/resource:$root\src\Web\devices.js,devices.js" "/resource:$root\src\Web\sw.js,sw.js" "/resource:$root\lib\xterm\xterm.js,xterm.js" "/resource:$root\lib\xterm\xterm.css,xterm.css" "/resource:$root\lib\xterm\addon-fit.js,addon-fit.js" "/r:$root\lib\SshNet\Renci.SshNet.dll" /r:Accessibility.dll /r:System.Web.Extensions.dll @uia @winrt
if ($LASTEXITCODE -ne 0) { throw 'RCHost 編譯失敗' }
& $csc @common @refs "/out:$clientOut\RCClient.exe" "$root\src\Common\Lang.cs" "$root\src\Common\Protocol.cs" "$root\src\Common\Wake.cs" "$root\src\Common\ClipSync.cs" "$root\src\Common\FileTransfer.cs" "$root\src\Common\Audio.cs" "$root\src\Common\NetLog.cs" "$root\src\Common\SyncProbe.cs" "$root\src\Client\Client.cs" "$root\src\Client\WakeForm.cs" "$root\src\Host\Loopback.cs" "$root\src\Common\Video.cs" "$root\src\Client\D2DView.cs" "$root\src\Client\Glass.cs" "$root\src\Client\Ssh\Terminal.cs" "$root\src\Client\Ssh\Vpn.cs" "$root\src\Client\Ssh\SshSites.cs" "$root\src\Client\Ssh\SftpPanel.cs" "$root\src\Client\Ssh\SshForm.cs" "$root\src\Client\Ssh\Cheats.cs" "$root\src\Client\Ssh\CheatsEn.cs" "$root\src\Client\Ssh\VpnForm.cs" "$root\src\Client\Ssh\Theme.cs" "/r:$root\lib\SshNet\Renci.SshNet.dll" /r:Accessibility.dll
if ($LASTEXITCODE -ne 0) { throw 'RCClient 編譯失敗' }
# Linux（SSH）功能用的開源 SSH 函式庫（MIT 授權）
Copy-Item "$root\lib\SshNet\Renci.SshNet.dll", "$root\lib\SshNet\SSH.NET-LICENSE.txt" $clientOut -Force
Copy-Item "$root\lib\SshNet\Renci.SshNet.dll", "$root\lib\SshNet\SSH.NET-LICENSE.txt", "$root\lib\xterm\xterm.js-LICENSE.txt" $hostOut -Force

Copy-Item "$root\scripts\*" $hostOut -Force

# 一鍵安裝程式：把上面編好的程式與函式庫包進單一 exe
$setupOut = Join-Path $root 'dist\RemoteControl-Setup.exe'
& $csc @common '/r:System.dll' '/r:System.Drawing.dll' '/r:System.Windows.Forms.dll' "/out:$setupOut" "$root\src\Setup\Setup.cs" "$root\src\Common\Lang.cs" "$root\src\Common\AppVersion.cs" "/resource:$hostOut\RCHost.exe,RCHost.exe" "/resource:$clientOut\RCClient.exe,RCClient.exe" "/resource:$root\lib\SshNet\Renci.SshNet.dll,Renci.SshNet.dll" "/resource:$root\lib\SshNet\SSH.NET-LICENSE.txt,SSH.NET-LICENSE.txt" "/resource:$root\lib\xterm\xterm.js-LICENSE.txt,xterm.js-LICENSE.txt" "/resource:$root\assets\app.ico,app.ico" "/resource:$root\LICENSE,LICENSE.txt"
if ($LASTEXITCODE -ne 0) { throw 'RemoteControl-Setup 編譯失敗' }
Write-Host "完成：" -ForegroundColor Green
Write-Host "  被控端（固定 IP 那台）: $hostOut"
Write-Host "  控制端（你這台）:       $clientOut\RCClient.exe"
Write-Host "  一鍵安裝程式:           $setupOut"
