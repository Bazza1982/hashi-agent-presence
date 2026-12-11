# Apply the installed HAP identity to an existing build. Does not start/stop HAP.
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [ValidateSet('zh', 'en', 'ja')][string]$Language,
    [string]$ApplicationDirectory = (Join-Path (Split-Path -Parent $PSScriptRoot) 'dist')
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$ApplicationDirectory = [IO.Path]::GetFullPath($ApplicationDirectory)
$exe = Join-Path $ApplicationDirectory 'AgentPresence.exe'
$icon = Join-Path $ApplicationDirectory 'AgentPresence.ico'
$manifestPath = Join-Path $ApplicationDirectory 'hap-installation.json'
$launcher = Join-Path $PSScriptRoot 'Open-or-Restart-AgentPresence.ps1'
$previous = $null
if (Test-Path -LiteralPath $manifestPath) {
    $previous = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
}
if (-not $Language) {
    if ($previous -and $previous.language -in @('zh', 'en', 'ja')) {
        $Language = $previous.language
    } else {
        $Language = [Globalization.CultureInfo]::InstalledUICulture.TwoLetterISOLanguageName
        if ($Language -notin @('zh', 'ja')) { $Language = 'en' }
    }
}
$strings = Get-Content -LiteralPath (Join-Path $repo 'src\Hashiko\i18n\strings.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$name = $strings.$Language.'app.title'
$description = $strings.$Language.'app.tagline'
$desktopLink = Join-Path ([Environment]::GetFolderPath('Desktop')) ($name + '.lnk')
$programsLink = Join-Path ([Environment]::GetFolderPath('Programs')) ($name + '.lnk')
foreach ($required in @($exe, $icon, $launcher)) {
    if (-not (Test-Path -LiteralPath $required -PathType Leaf)) { throw "Missing installation file: $required" }
}
if (-not $PSCmdlet.ShouldProcess($ApplicationDirectory, "Install shell identity '$name' ($Language)")) { return }

Add-Type -Path (Join-Path $repo 'src\Hashiko\Branding\ShellRegistration.cs')
$powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
$arguments = '-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File "' + $launcher + '" -Executable "' + $exe + '"'
$relaunch = '"' + $exe + '"'
$workingDirectory = Split-Path -Parent $ApplicationDirectory
$newLinks = @($desktopLink, $programsLink)
foreach ($link in $newLinks) {
    $pending = $link + '.pending.lnk'
    try {
        # Windows resolves notification identity from the Start Menu link to
        # the actual executable. Keep the desktop restart launcher separately.
        $linkTarget = $powershell
        $linkArguments = $arguments
        if ($link -eq $programsLink) { $linkTarget = $exe; $linkArguments = '' }
        [Hashiko.Branding.ShellRegistration]::WriteShortcut($pending, $linkTarget, $linkArguments,
            $workingDirectory, $name, $icon, $relaunch)
        Move-Item -LiteralPath $pending -Destination $link -Force
    } finally {
        if (Test-Path -LiteralPath $pending) { Remove-Item -LiteralPath $pending -Force }
    }
}
[Hashiko.Branding.ShellRegistration]::Register($name, $icon)
$identity = [ordered]@{
    schema = 'hap-installation/1'
    language = $Language
    display_name = $name
    app_user_model_id = [Hashiko.Branding.ShellRegistration]::AppId
    executable = $exe
    icon = $icon
    shortcuts = $newLinks
}
$identity | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath ($manifestPath + '.pending') -Encoding UTF8
Move-Item -LiteralPath ($manifestPath + '.pending') -Destination $manifestPath -Force

# Remove only this product's old links, after both replacements and identity
# have been saved. Other shortcuts and application settings are untouched.
$oldNames = @('桌伴 AgentPresence.lnk', '桌伴 Hashiko.lnk', 'AgentPresence.lnk')
$oldLinks = @()
if ($previous) { $oldLinks += @($previous.shortcuts) }
foreach ($folder in @([Environment]::GetFolderPath('Desktop'), [Environment]::GetFolderPath('Programs'))) {
    foreach ($oldName in $oldNames) { $oldLinks += Join-Path $folder $oldName }
}
foreach ($oldLink in ($oldLinks | Select-Object -Unique)) {
    if (-not $oldLink -or $oldLink -in $newLinks -or -not (Test-Path -LiteralPath $oldLink)) { continue }
    $oldTarget = [Hashiko.Branding.ShellRegistration]::ReadShortcut($oldLink)
    if ($oldTarget[0] -eq $exe -or
        ($oldTarget[0] -eq $powershell -and $oldTarget[1].Contains($launcher))) {
        Remove-Item -LiteralPath $oldLink -Force
    }
}
[Hashiko.Branding.ShellRegistration]::RefreshShell()
$identity | ConvertTo-Json -Depth 4
