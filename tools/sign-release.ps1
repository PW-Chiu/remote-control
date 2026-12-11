# 發佈新版前執行：替 RemoteControl-Setup.exe 產生簽章檔 RemoteControl-Setup.exe.sig，
# 發佈時兩個檔案一起上傳。被控端的自動更新只會安裝簽章正確的安裝程式。
#   .\tools\sign-release.ps1                    （用 dist\RemoteControl-Setup.exe 與 AppVersion.cs 的版本）
#   .\tools\sign-release.ps1 -Setup 路徑 -Version 1.5.0
# 私鑰不在 repo 裡，預設在 %USERPROFILE%\.remote-control-release\release-key.xml（請自行備份）。
param(
    [string]$Setup = (Join-Path $PSScriptRoot '..\dist\RemoteControl-Setup.exe'),
    [string]$Version,
    [string]$Key = (Join-Path $env:USERPROFILE '.remote-control-release\release-key.xml')
)
$ErrorActionPreference = 'Stop'
if (-not $Version) {
    $src = Get-Content (Join-Path $PSScriptRoot '..\src\Common\AppVersion.cs') -Raw
    $Version = [regex]::Match($src, 'Value\s*=\s*"([0-9.]+)"').Groups[1].Value
}
$v = [Version]$Version
$v = New-Object Version $v.Major, $v.Minor, ([Math]::Max(0, $v.Build))
if (-not (Test-Path $Key)) { throw "找不到私鑰：$Key" }

$data = [IO.File]::ReadAllBytes((Resolve-Path $Setup))
$sha = [Security.Cryptography.SHA256]::Create()
$msg = [Text.Encoding]::UTF8.GetBytes('RemoteControl-Setup ' + $v.ToString(3)) + $sha.ComputeHash($data)

$cp = New-Object Security.Cryptography.CspParameters 24
$rsa = New-Object Security.Cryptography.RSACryptoServiceProvider $cp
$rsa.PersistKeyInCsp = $false
$rsa.FromXmlString([IO.File]::ReadAllText($Key))
$sig = $rsa.SignData($msg, 'SHA256')
if (-not $rsa.VerifyData($msg, 'SHA256', $sig)) { throw '簽章自我驗證失敗' }

$out = (Resolve-Path $Setup).Path + '.sig'
[IO.File]::WriteAllText($out, [Convert]::ToBase64String($sig))
Write-Host "已簽章 v$($v.ToString(3))：$out" -ForegroundColor Green
