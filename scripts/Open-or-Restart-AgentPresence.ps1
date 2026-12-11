# 打开或重启 HAP；快捷方式名称由安装语言固定。
# 双击桌面快捷方式时执行：未运行 -> 打开；正在运行 -> 先关闭再启动
param([string]$Executable = (Join-Path (Split-Path -Parent $PSScriptRoot) 'dist\AgentPresence.exe'))
$ErrorActionPreference = 'SilentlyContinue'

$exe = [IO.Path]::GetFullPath($Executable)
$workdir = Split-Path -Parent (Split-Path -Parent $exe)

if (-not (Test-Path $exe)) {
    Add-Type -AssemblyName System.Windows.Forms
    $identityFile = Join-Path (Split-Path -Parent $exe) 'hap-installation.json'
    $lang = 'en'
    if (Test-Path -LiteralPath $identityFile) {
        $lang = (Get-Content -LiteralPath $identityFile -Raw -Encoding UTF8 | ConvertFrom-Json).language
    }
    $names = @{ zh = 'HASHI 桌伴'; en = 'HASHI Agent Presence'; ja = 'ハシトモ' }
    $errors = @{ zh = '找不到程序：'; en = 'Application not found:'; ja = 'アプリが見つかりません：' }
    if (-not $names.ContainsKey($lang)) { $lang = 'en' }
    [System.Windows.Forms.MessageBox]::Show(($errors[$lang] + "`n" + $exe), $names[$lang], 'OK', 'Error') | Out-Null
    exit 1
}

# 新旧两个进程名都要处理：旧版叫 Hashiko，产品更名后叫 AgentPresence
$running = Get-Process -Name 'AgentPresence' -ErrorAction SilentlyContinue
$legacy  = Get-Process -Name 'Hashiko' -ErrorAction SilentlyContinue
if ($running -or $legacy) {
    @($running) + @($legacy) | Where-Object { $_ } | ForEach-Object { $_.CloseMainWindow() } | Out-Null
    Start-Sleep -Milliseconds 1500
    $still = Get-Process -Name 'AgentPresence','Hashiko' -ErrorAction SilentlyContinue
    if ($still) {
        $still | Stop-Process -Force
        Start-Sleep -Milliseconds 800
    }
}

Start-Process -FilePath $exe -WorkingDirectory $workdir
exit 0