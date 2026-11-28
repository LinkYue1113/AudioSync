# AudioSync 代码签名脚本
#
# 目的：给 AudioSync.exe 加 Authenticode 签名，让属性页显示"数字签名"，
#       并降低 SmartScreen / 杀毒软件把它当成"未知来源新程序"的概率。
#
# 重要：自签名证书（默认用法）只能证明"这个 exe 没被改过"，不能证明"作者是谁"——
#       别人的机器上仍会显示"未知发布者"。要真正消除提示，需要买一张代码签名证书
#       （OV/EV Code Signing，几百到几千元/年），然后用 -Pfx 参数签名。
#
# 用法：
#   powershell -ExecutionPolicy Bypass -File tools\sign.ps1
#       自动创建/复用一个自签名证书并签名（离线可用）
#
#   powershell -ExecutionPolicy Bypass -File tools\sign.ps1 -Pfx my.pfx -Password 密码
#       用购买的代码签名证书
#
#   powershell -ExecutionPolicy Bypass -File tools\sign.ps1 -Thumbprint 1A2B3C... -Timestamp http://timestamp.digicert.com
#       用已安装到证书存储的证书，并加时间戳（需要联网；不加时间戳的签名在证书过期后失效）

param(
    [string]$Exe = "",
    [string]$Pfx = "",
    [string]$Password = "",
    [string]$Thumbprint = "",
    [string]$Timestamp = ""
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

if ([string]::IsNullOrEmpty($Exe)) { $Exe = Join-Path $root 'AudioSync.exe' }
if (-not (Test-Path $Exe)) { throw "找不到 $Exe，请先运行 build.ps1" }

$cert = $null

if (-not [string]::IsNullOrEmpty($Thumbprint)) {
    $cert = Get-ChildItem Cert:\CurrentUser\My | Where-Object { $_.Thumbprint -eq $Thumbprint } | Select-Object -First 1
    if ($null -eq $cert) { throw "证书存储里没有指纹为 $Thumbprint 的证书" }
}
elseif (-not [string]::IsNullOrEmpty($Pfx)) {
    $secure = ConvertTo-SecureString -String $Password -AsPlainText -Force
    $cert = Import-PfxCertificate -FilePath $Pfx -CertStoreLocation Cert:\CurrentUser\My -Password $secure
}
else {
    # 复用已有的自签名证书，避免每次签名都生成新证书
    $subject = 'CN=AudioSync (self-signed), O=AudioSync'
    $cert = Get-ChildItem Cert:\CurrentUser\My |
            Where-Object { $_.Subject -eq $subject -and $_.HasPrivateKey } |
            Sort-Object NotAfter -Descending |
            Select-Object -First 1

    if ($null -eq $cert) {
        Write-Host "没有可用的证书，生成一张自签名代码签名证书…" -ForegroundColor Yellow
        $cert = New-SelfSignedCertificate `
            -Type CodeSigningCert `
            -Subject $subject `
            -KeyUsage DigitalSignature `
            -KeyAlgorithm RSA -KeyLength 3072 `
            -CertStoreLocation Cert:\CurrentUser\My `
            -NotAfter (Get-Date).AddYears(5) `
            -KeyExportPolicy Exportable

        # 导出，方便在别的机器上复现同一张证书 / 让测试机信任它
        $pfxOut = Join-Path $root 'AudioSync-selfsigned.pfx'
        $cerOut = Join-Path $root 'AudioSync-selfsigned.cer'
        $pwd = ConvertTo-SecureString -String 'AudioSync' -AsPlainText -Force
        Export-PfxCertificate -Cert $cert -FilePath $pfxOut -Password $pwd | Out-Null
        Export-Certificate -Cert $cert -FilePath $cerOut | Out-Null
        Write-Host "已导出：$pfxOut（口令 AudioSync）、$cerOut" -ForegroundColor DarkGray
    }
}

Write-Host ("签名证书：" + $cert.Subject) -ForegroundColor Cyan
Write-Host ("指纹      ：" + $cert.Thumbprint) -ForegroundColor DarkGray

if ([string]::IsNullOrEmpty($Timestamp)) {
    $sig = Set-AuthenticodeSignature -FilePath $Exe -Certificate $cert
}
else {
    $sig = Set-AuthenticodeSignature -FilePath $Exe -Certificate $cert -TimestampServer $Timestamp
}

$check = Get-AuthenticodeSignature $Exe
$hash = (Get-FileHash $Exe -Algorithm SHA256).Hash

Write-Host ""
Write-Host ("签名状态： " + $check.Status)
Write-Host ("签名者：   " + $(if ($check.SignerCertificate) { $check.SignerCertificate.Subject } else { "无" }))
Write-Host ("SHA256：   " + $hash)
Write-Host ""

if ($check.Status -eq 'Valid') {
    Write-Host "签名有效。" -ForegroundColor Green
    Write-Host "提示：自签名证书的根不在系统信任列表里，别人机器上仍会显示“未知发布者”。" -ForegroundColor Yellow
    Write-Host "      要让所有人都信任，请改用购买的代码签名证书（-Pfx 参数）。" -ForegroundColor Yellow
}
else {
    Write-Host "签名没有生效，状态：" + $check.Status -ForegroundColor Red
    if ($check.StatusMessage) { Write-Host $check.StatusMessage -ForegroundColor Red }
    exit 1
}
