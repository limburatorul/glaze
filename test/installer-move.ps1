<#
    Checks the installer's data move (installer\Glaze.iss, between the data-move markers) on throwaway
    folders: the code is compiled into a setup that runs it on the folders it is given and then stops
    before installing anything. Never touches %APPDATA% or %LOCALAPPDATA%.  Usage: .\test\installer-move.ps1
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$iss = Get-Content (Join-Path $root 'installer\Glaze.iss') -Raw
$code = [regex]::Match($iss, '(?s)\{ data-move-begin.*?\{ data-move-end \}').Value
if (-not $code) { throw 'data-move markers not found in Glaze.iss' }

$work = Join-Path ([IO.Path]::GetTempPath()) ("glaze-move-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory $work | Out-Null
@"
[Setup]
AppName=GlazeMoveTest
AppVersion=1
CreateAppDir=no
Uninstallable=no
PrivilegesRequired=lowest
OutputDir=$work
OutputBaseFilename=move-test
[Code]
$code
function InitializeSetup(): Boolean;
begin
  MoveData(ExpandConstant('{param:root}') + '\Roaming', ExpandConstant('{param:root}') + '\Local');
  Result := False; { nothing is ever installed }
end;
"@ | Set-Content (Join-Path $work 'move-test.iss') -Encoding utf8

$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
& $iscc /Q (Join-Path $work 'move-test.iss')
if ($LASTEXITCODE -ne 0) { throw 'the test setup did not compile' }
$setup = Join-Path $work 'move-test.exe'

function New-Case($name) {
    $case = Join-Path $work $name
    New-Item -ItemType Directory "$case\Roaming", "$case\Local" | Out-Null
    $case
}
function Seed($dir, $text) {
    New-Item -ItemType Directory "$dir\WebView2" -Force | Out-Null
    Set-Content "$dir\settings.json" $text -NoNewline
}
function Run($case) { Start-Process $setup -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', "/root=$case" -Wait }
function Check($ok, $what) { if (-not $ok) { throw "FAILED: $what" }; Write-Host "ok - $what" }

try {
    $c = New-Case 'both'
    Seed "$c\Roaming\Glaze" 'roaming'; Seed "$c\Local\Glaze" 'local'
    Run $c; Run $c
    Check ((Get-Content "$c\Roaming\ProtagonistLabs\Glaze\settings.json") -eq 'roaming' -and
           (Get-Content "$c\Roaming\ProtagonistLabs\Glaze\Browser\settings.json") -eq 'local' -and
           -not (Test-Path "$c\Roaming\Glaze") -and -not (Test-Path "$c\Local\Glaze")) 'both folders moved (Local into Browser), and a second run changes nothing'

    $c = New-Case 'localonly'
    Seed "$c\Local\Glaze" 'local'
    Run $c
    Check ((Get-Content "$c\Roaming\ProtagonistLabs\Glaze\Browser\settings.json") -eq 'local') 'only Local: it moves into Browser'

    $c = New-Case 'emptynew'
    Seed "$c\Roaming\Glaze" 'roaming'
    New-Item -ItemType Directory "$c\Roaming\ProtagonistLabs\Glaze" | Out-Null
    Run $c
    Check ((Get-Content "$c\Roaming\ProtagonistLabs\Glaze\settings.json") -eq 'roaming') 'an empty new folder is replaced'

    $c = New-Case 'taken'
    Seed "$c\Roaming\Glaze" 'old'; Seed "$c\Local\Glaze" 'local'; Seed "$c\Roaming\ProtagonistLabs\Glaze" 'new'
    Run $c
    Check ((Get-Content "$c\Roaming\Glaze\settings.json") -eq 'old' -and (Get-Content "$c\Roaming\ProtagonistLabs\Glaze\settings.json") -eq 'new' -and
           (Get-Content "$c\Roaming\ProtagonistLabs\Glaze\Browser\settings.json") -eq 'local') 'new folder already holds data: nothing mixed, the old one stays (Local still moves)'

    $c = New-Case 'locked'
    Seed "$c\Roaming\Glaze" 'roaming'; Seed "$c\Local\Glaze" 'local'
    $held = [IO.File]::Open("$c\Roaming\Glaze\settings.json", 'Open', 'Read', 'Read')
    try { Run $c } finally { $held.Close() }
    Check ((Test-Path "$c\Roaming\Glaze\settings.json") -and -not (Test-Path "$c\Roaming\ProtagonistLabs\Glaze") -and (Test-Path "$c\Local\Glaze\settings.json")) 'a held file: nothing moves, nothing is copied'
    Run $c
    Check ((Test-Path "$c\Roaming\ProtagonistLabs\Glaze\Browser\settings.json") -and -not (Test-Path "$c\Roaming\Glaze")) 'once let go, the next run moves both'
    Write-Host 'all passed'
}
finally {
    Remove-Item $work -Recurse -Force
}
