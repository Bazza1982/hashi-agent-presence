param(
 [string]$Archive,
 [string]$InstallRoot=(Join-Path $env:LOCALAPPDATA 'Programs\AgentPresence'),
 [string]$RollbackFrom
)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$InstallRoot=[IO.Path]::GetFullPath($InstallRoot).TrimEnd('\')
$data=[IO.Path]::GetFullPath((Join-Path $env:APPDATA 'AgentPresence')).TrimEnd('\')
if($InstallRoot.Equals($data,[StringComparison]::OrdinalIgnoreCase) -or $InstallRoot.StartsWith($data+'\',[StringComparison]::OrdinalIgnoreCase)){
 throw 'The application install directory must be separate from private settings and packs.'
}
foreach($process in @(Get-Process AgentPresence -ErrorAction SilentlyContinue)){
 if($process.Path -and $process.Path.StartsWith($InstallRoot+'\',[StringComparison]::OrdinalIgnoreCase)){
  throw 'Quit this installed Presence application normally before updating it.'
 }
}
function Validate-Runtime([string]$root){
 $manifestPath=Join-Path $root 'RUNTIME_MANIFEST.json'
 $manifest=Get-Content $manifestPath -Raw|ConvertFrom-Json
 if($manifest.schema_version -ne 1 -or $manifest.product -ne 'AgentPresence' -or $manifest.content -ne 'application-only'){throw 'Invalid runtime manifest.'}
 if(!(Test-Path (Join-Path $root 'AgentPresence.exe'))){throw 'Runtime executable missing.'}
 $expected=@{}
 foreach($file in $manifest.files){
  $relative=[string]$file.path
  if([IO.Path]::IsPathRooted($relative) -or ($relative -split '[/\\]') -contains '..'){throw 'Invalid runtime path.'}
  $full=[IO.Path]::GetFullPath((Join-Path $root $relative))
  if(!$full.StartsWith($root.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Runtime path leaves package.'}
  if($expected.ContainsKey($relative)){throw 'Duplicate runtime path.'}
  $expected[$relative]=$true
  if((Get-FileHash $full -Algorithm SHA256).Hash -ne $file.sha256){throw "Runtime integrity failed: $relative"}
 }
 foreach($file in @(Get-ChildItem $root -File -Recurse)){
  $relative=$file.FullName.Substring($root.Length+1).Replace('\','/')
  if($relative -ne 'RUNTIME_MANIFEST.json' -and !$expected.ContainsKey($relative)){throw 'Unmanifested runtime content.'}
 }
 return $manifest
}
$parent=Split-Path -Parent $InstallRoot
New-Item -ItemType Directory -Force -Path $parent|Out-Null
$stage=Join-Path $parent ('.presence-staging-'+[Guid]::NewGuid().ToString('N'))
if($RollbackFrom){
 if($Archive){throw 'Choose an archive or a rollback directory.'}
 $candidate=[IO.Path]::GetFullPath($RollbackFrom).TrimEnd('\')
 if($candidate.Equals($InstallRoot,[StringComparison]::OrdinalIgnoreCase)){throw 'Rollback source is the current application.'}
 $manifest=Validate-Runtime $candidate
 # Keep the rollback source intact as well as the version being replaced.
 Copy-Item -LiteralPath $candidate -Destination $stage -Recurse
}else{
 if(!$Archive){throw 'A runtime archive is required.'}
 $zip=[IO.Compression.ZipFile]::OpenRead([IO.Path]::GetFullPath($Archive))
 try{foreach($entry in $zip.Entries){
  if([IO.Path]::IsPathRooted($entry.FullName) -or ($entry.FullName -split '[/\\]') -contains '..'){throw 'Archive path leaves package.'}
 }}finally{$zip.Dispose()}
 [IO.Compression.ZipFile]::ExtractToDirectory([IO.Path]::GetFullPath($Archive),$stage)
 $manifest=Validate-Runtime $stage
}
$previous=$null
if(Test-Path $InstallRoot){
 # Only an intact managed runtime is eligible for replacement. Unknown files are preserved.
 $null=Validate-Runtime $InstallRoot
 $previous=$InstallRoot+'.previous.'+[DateTimeOffset]::UtcNow.ToString('yyyyMMddTHHmmssfffZ')
 [IO.Directory]::Move($InstallRoot,$previous)
}
try{[IO.Directory]::Move($stage,$InstallRoot)}
catch{
 if($previous -and !(Test-Path $InstallRoot)){[IO.Directory]::Move($previous,$InstallRoot)}
 throw
}
[pscustomobject]@{ok=$true;install_root=$InstallRoot;source_commit=$manifest.source_commit;previous=$previous;private_data='preserved'}|ConvertTo-Json -Compress
