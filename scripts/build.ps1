param([switch]$Clean, [string]$Dotnet)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$proj = Join-Path $repo 'src\Hashiko\Hashiko.csproj'
$out  = Join-Path $repo 'dist'

$candidates = @(
    (Join-Path $repo ".tools\dotnet\dotnet.exe"),
    (Get-Command dotnet -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source)
)
if ($Dotnet) { $candidates = @($Dotnet) }

$sdk = $null
foreach ($candidate in $candidates) {
    if ($candidate -and (Test-Path -LiteralPath $candidate -PathType Leaf)) {
        if ((& $candidate --list-sdks) -match '^10\.0\.[0-9]+( |$)') {
            $sdk = $candidate
            break
        }
    }
}
if (-not $sdk) { throw '.NET 10 SDK not found. Use -Dotnet to select the SDK executable.' }
Write-Host "Using SDK: $sdk"
if ($Clean) { Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue }
& $sdk publish $proj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o $out
if ($LASTEXITCODE -ne 0) { throw "publish failed ($LASTEXITCODE)" }
# the product was renamed from Hashiko to AgentPresence; drop stale outputs
Remove-Item (Join-Path $out 'Hashiko.*') -Force -ErrorAction SilentlyContinue
Write-Host "OK -> $(Join-Path $out 'AgentPresence.exe')"