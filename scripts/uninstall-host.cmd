@echo off
net session >nul 2>&1
if errorlevel 1 (
  powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
  exit /b
)
taskkill /im RCHost.exe /f >nul 2>&1
timeout /t 1 >nul
rem If RCHost was killed during black standby, restore screen colors / brightness / cursors
if exist "%LOCALAPPDATA%\RemoteControl\RCHost.exe" "%LOCALAPPDATA%\RemoteControl\RCHost.exe" --restore-display
schtasks /Delete /TN RemoteControlHost /F >nul 2>&1
reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v RemoteControlHost /f >nul 2>&1
netsh advfirewall firewall delete rule name="RemoteControl Host" >nul 2>&1
timeout /t 1 >nul
rmdir /s /q "%LOCALAPPDATA%\RemoteControl"
echo Remote Control host removed.
pause
