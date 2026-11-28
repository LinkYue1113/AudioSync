# 把 AudioSync 的自签名证书装进"受信任的根证书"，本机就不再提示"未知发布者"。
# 注意：这只会影响这台电脑；发给别人仍然是未知发布者。
# 需要以管理员身份运行（写 CurrentUser\Root 一般不需要管理员，但不同系统策略不同）。

param(
    [string]$Cer = ""
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrEmpty($Cer)) { $Cer = Join-Path $root 'AudioSync-selfsigned.cer' }
if (-not (Test-Path $Cer)) { throw "找不到证书文件：$Cer（请先运行 tools\sign.ps1 生成）" }

$c = Get-PfxCertificate -FilePath $Cer
if ($null -eq $c) { throw "证书文件无效：$Cer" }

Write-Host ("导入到受信任根： " + $c.Subject) -ForegroundColor Cyan
Import-Certificate -FilePath $Cer -CertStoreLocation Cert:\CurrentUser\Root | Out-Null

$sig = Get-AuthenticodeSignature (Join-Path $root 'AudioSync.exe')
Write-Host ("当前签名状态： " + $sig.Status)
Write-Host "完成。以后这台机器上运行 AudioSync.exe 不再提示未知发布者。" -ForegroundColor Green
Write-Host "撤销：在 certmgr.msc → 受信任的根证书颁发机构 → 证书 里删掉 AudioSync 那张。" -ForegroundColor DarkGray
