$ErrorActionPreference='Stop'
$inputs=@('Reader','FramePipe','Roster','BattleFacts','ProposalPipe','Play','Player','PlayerUI','Talk','Team')|ForEach-Object { Join-Path $PSScriptRoot "../mod/$_.cs" }
Add-Type -Path ($inputs+@((Join-Path $PSScriptRoot 'SceneDouble.cs'),(Join-Path $PSScriptRoot 'PlayDouble.cs'),(Join-Path $PSScriptRoot 'PlayerDouble.cs'),(Join-Path $PSScriptRoot 'TransportDouble.cs')))
[ZhiweiSpire.TeamCases]::Check()
[ZhiweiSpire.Scenes]::Check()
[ZhiweiSpire.PlayDouble]::Check()
[ZhiweiSpire.PlayerCases]::Check()
$base=Join-Path (Split-Path -Parent $env:DIRECT_TEST_SRC) ('artifacts\spire-install-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory((Join-Path $base 'mods\ZhiweiSpire'))
$exe=Join-Path $base 'Synthetic.exe'
$mode=Join-Path $base 'mods\ZhiweiSpire\ZhiweiSpire.mode'
if([ZhiweiSpire.PlayDouble]::Mode($exe,@()) -ne 'ReadOnly'){throw 'No marker is read-only'}
[IO.File]::WriteAllText($mode,'direct')
if([ZhiweiSpire.PlayDouble]::Mode($exe,@()) -ne 'Direct'){throw 'Missing opt-in'}
if([ZhiweiSpire.PlayerCases]::Enabled($exe)){throw 'Old settings expanded'}
$player=Join-Path $base 'mods\ZhiweiSpire\ZhiweiSpire.player'
[IO.File]::WriteAllText($player,"player-v1")
if(![ZhiweiSpire.PlayerCases]::Enabled($exe)){throw 'Player marker ignored'}
[IO.File]::WriteAllText($player,"player-v2")
if([ZhiweiSpire.PlayerCases]::Enabled($exe)){throw 'Unknown player marker accepted'}
if([ZhiweiSpire.PlayDouble]::Mode($exe,@('--zhiwei-spire-readonly')) -ne 'ReadOnly'){throw 'Read-only priority'}
if([ZhiweiSpire.PlayDouble]::Mode($exe,@('--zhiwei-spire-confirm')) -ne 'Confirm'){throw 'Confirmation override'}
[IO.File]::WriteAllText($mode,"direct confirm")
if([ZhiweiSpire.PlayDouble]::Mode($exe,@()) -ne 'ReadOnly'){throw 'Invalid opt-in'}
