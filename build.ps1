#requires -Version 7.5
# Compile only our reader; don't run, copy or install any game binary.
[CmdletBinding()]
param(
  [string]$GameDir='D:\steam\steamapps\common\Slay the Spire 2',
  [string]$Stage=('spire-'+[guid]::NewGuid().ToString('N'))
)
$ErrorActionPreference='Stop'
if($Stage -cnotmatch '^spire-[a-f0-9]{32}$'){throw 'Expected a unique artifact name'}
$game=Join-Path $GameDir 'data_sts2_windows_x86_64'
$info=Get-Content -Raw -LiteralPath (Join-Path $GameDir 'release_info.json') | ConvertFrom-Json
$hash=(Get-FileHash -LiteralPath (Join-Path $game 'sts2.dll') -Algorithm SHA256).Hash
$reader=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'mod\Reader.cs'))
$manifest=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'mod\manifest.json') -Raw | ConvertFrom-Json
$inputPe=[Reflection.PortableExecutable.PEReader]::new([IO.File]::OpenRead((Join-Path $game 'sts2.dll')))
try {
  $inputMd=[Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($inputPe)
  $mvid=$inputMd.GetGuid($inputMd.GetModuleDefinition().Mvid).ToString()
} finally { $inputPe.Dispose() }
if($info.version -cne 'v0.115.0' -or $hash -ne '395DC11003EA6ABED934D9CE13CEC62C151715B30399A0D7805978A4E3BDBBF0' -or
   $manifest.min_game_version -cne $info.version.Substring(1) -or !$reader.Contains('new Guid("'+$mvid+'")')){
  throw 'New build of game: verify the visible-state contract before building.'
}
$refs=[Collections.Generic.List[Microsoft.CodeAnalysis.MetadataReference]]::new()
Get-ChildItem -LiteralPath $game -Filter '*.dll' -File | Sort-Object Name | Where-Object {
  $_.Name -notlike '*.Native.dll' -and $_.Name -match '^(System(\..*)?|mscorlib|netstandard|sts2|GodotSharp|Steamworks\.NET|Microsoft\.CSharp|Microsoft\.Win32\.Primitives)\.dll$'
} | ForEach-Object { $refs.Add([Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile($_.FullName)) }
$trees=[Collections.Generic.List[Microsoft.CodeAnalysis.SyntaxTree]]::new()
$opt=[Microsoft.CodeAnalysis.CSharp.CSharpParseOptions]::Default.WithLanguageVersion([Microsoft.CodeAnalysis.CSharp.LanguageVersion]::CSharp12)
foreach($file in @('FramePipe.cs','Reader.cs','Roster.cs','BattleFacts.cs','ProposalPipe.cs','Play.cs','Player.cs','PlayerUI.cs','ConfirmUi.cs','Team.cs','Talk.cs')){
  $code=[IO.File]::ReadAllText((Join-Path $PSScriptRoot "mod\$file"))
  $trees.Add([Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText($code,$opt,$file))
}
$opts=[Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions]::new([Microsoft.CodeAnalysis.OutputKind]::DynamicallyLinkedLibrary).
  WithNullableContextOptions([Microsoft.CodeAnalysis.NullableContextOptions]::Enable).
  WithOptimizationLevel([Microsoft.CodeAnalysis.OptimizationLevel]::Release).WithDeterministic($true)
$assembly=[Microsoft.CodeAnalysis.CSharp.CSharpCompilation]::Create('ZhiweiSpire',$trees,$refs,$opts)
$buffer=[IO.MemoryStream]::new()
try{
  $result=$assembly.Emit($buffer)
  $diagnostics=@($result.Diagnostics | Where-Object {$_.Severity -in 'Error','Warning'})
  if(!$result.Success -or $diagnostics.Count){throw ($diagnostics -join [Environment]::NewLine)}
  $root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot "artifacts\$Stage"))
  $target=Join-Path $root 'ZhiweiSpire'
  if(Test-Path -LiteralPath $target){throw 'Artifact already exists'}
  [void][IO.Directory]::CreateDirectory($target)
  $dll=Join-Path $target 'ZhiweiSpire.dll'
  $stream=[IO.File]::Open($dll,[IO.FileMode]::CreateNew)
  try { $buffer.WriteTo($stream) } finally { $stream.Dispose() }
  [IO.File]::Copy((Join-Path $PSScriptRoot 'mod\manifest.json'), (Join-Path $target 'ZhiweiSpire.json'), $false)
  $pe=[Reflection.PortableExecutable.PEReader]::new([IO.MemoryStream]::new($buffer.ToArray()))
  try {
    $md=[Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
    $deps=@($md.AssemblyReferences | ForEach-Object {$md.GetString($md.GetAssemblyReference($_).Name)})
    foreach($dep in $deps){if(!(Test-Path -LiteralPath (Join-Path $game "$dep.dll"))){throw "Dependency not present: $dep"}}
  } finally { $pe.Dispose() }
  [ordered]@{game=$info.version;assemblyHash=$hash;mvid=$mvid;modVersion=$manifest.version;references=$refs.Count;output=$target;
    diagnostics=$diagnostics.Count;deps=$deps;dllSha256=(Get-FileHash -LiteralPath $dll).Hash;installed=$false} | ConvertTo-Json
} finally { $buffer.Dispose() }
