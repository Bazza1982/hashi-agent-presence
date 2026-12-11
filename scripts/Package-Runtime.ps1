param(
 [Parameter(Mandatory=$true)][string]$Dotnet,
 [Parameter(Mandatory=$true)][string]$OutputDirectory
)
$ErrorActionPreference='Stop'
$repository=Split-Path -Parent $PSScriptRoot
$commit=(& git -C $repository rev-parse HEAD).Trim()
& git -C $repository diff --quiet HEAD -- src scripts docs tests
if($LASTEXITCODE -ne 0){throw 'Commit the reviewed source before packaging a runtime.'}
$untracked=@(& git -C $repository ls-files --others --exclude-standard -- src scripts docs tests)
if($untracked.Count -gt 0){throw 'Untracked product or validation files must be reviewed before packaging.'}
if($LASTEXITCODE -ne 0){throw 'Source identity unavailable.'}
$OutputDirectory=[IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$stage=Join-Path $OutputDirectory ('runtime-'+[Guid]::NewGuid().ToString('N'))
& $Dotnet publish (Join-Path $repository 'src\Hashiko\Hashiko.csproj') -c Release -r win-x64 --self-contained true -o $stage
if($LASTEXITCODE -ne 0){throw 'Runtime publish failed.'}
# Publishing the application never copies character packs, settings, tokens or logs.
foreach($private in @('packs','settings.json','ap-token','logs','secrets.json')){
 if(Test-Path (Join-Path $stage $private)){throw "Unexpected content in runtime: $private"}
}
$files=@(Get-ChildItem $stage -File -Recurse | ForEach-Object {
 [ordered]@{path=$_.FullName.Substring($stage.Length+1).Replace('\','/');sha256=(Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()}
})
$manifest=[ordered]@{schema_version=1;product='AgentPresence';source_commit=$commit;content='application-only';files=$files}
[IO.File]::WriteAllText((Join-Path $stage 'RUNTIME_MANIFEST.json'),($manifest|ConvertTo-Json -Depth 8),(New-Object Text.UTF8Encoding($false)))
$archive=Join-Path $OutputDirectory ('AgentPresence-runtime-'+$commit.Substring(0,12)+'.zip')
if(Test-Path $archive){throw 'A package already exists for this commit. Preserve it and choose another output directory.'}
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $archive -CompressionLevel Optimal
[pscustomobject]@{archive=$archive;source_commit=$commit;sha256=(Get-FileHash $archive -Algorithm SHA256).Hash;files=$files.Count}|ConvertTo-Json -Compress
