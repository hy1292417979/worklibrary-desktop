[CmdletBinding()] param([Parameter(Mandatory=$true)][string]$OutFile)
$ErrorActionPreference = 'Stop'
$out=[IO.Path]::GetFullPath($OutFile)
if(Test-Path -LiteralPath $out){throw 'Output must be a new file.'}
$null=[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($out))
$native=Join-Path (Split-Path -Parent $PSScriptRoot) 'WorkLibrary.App\Native'
& clang -shared -Os -s -DUNICODE -D_UNICODE (Join-Path $native 'sdk\src\Everything.c') -o $out -luser32
if($LASTEXITCODE){throw "clang exit $LASTEXITCODE"}
Get-FileHash -LiteralPath $out -Algorithm SHA256
