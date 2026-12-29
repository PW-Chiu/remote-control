@echo off
net session >nul 2>&1
if errorlevel 1 (
  powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
  exit /b
)
rem Remove the optional "connect before sign-in" service
if exist "%LOCALAPPDATA%\RemoteControl\RCHost.exe" "%LOCALAPPDATA%\RemoteControl\RCHost.exe" --remove-service
taskkill /im RCHost.exe /f >nul 2>&1
timeout /t 1 >nul
rem If RCHost was killed during black standby, restore screen colors / brightness / cursors
if exist "%LOCALAPPDATA%\RemoteControl\RCHost.exe" "%LOCALAPPDATA%\RemoteControl\RCHost.exe" --restore-display
schtasks /Delete /TN RemoteControlHost /F >nul 2>&1
reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v RemoteControlHost /f >nul 2>&1
netsh advfirewall firewall delete rule name="RemoteControl Host" >nul 2>&1
timeout /t 1 >nul
rem Remove the remote camera registration (current user, 64-bit and 32-bit views)
for %%V in (64 32) do (
  reg delete "HKCU\Software\Classes\CLSID\{B1E6F3A2-6C47-4D0E-9F21-5A8C3D7E4B90}" /f /reg:%%V >nul 2>&1
  reg delete "HKCU\Software\Classes\CLSID\{860BB310-5D01-11d0-BD3B-00A0C911CE86}\Instance\{B1E6F3A2-6C47-4D0E-9F21-5A8C3D7E4B90}" /f /reg:%%V >nul 2>&1
)
rmdir /s /q "%LOCALAPPDATA%\RemoteControl"
echo Remote Control host removed.
pause
