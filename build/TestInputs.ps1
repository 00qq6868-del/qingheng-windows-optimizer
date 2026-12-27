# A relocatable build identity, not a signature. Include file names, content
# and the exact icon and embedded resources used by Build.ps1. Ignore outputs.
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$inputs=@('Build.ps1','Test.ps1','build\TestInputs.ps1','build\MakeIcon.ps1','build\WinOpt.ico',
    'src\WinOpt.manifest','src\App\Theme.xaml')
$example=[string]::Concat([char]0x793A,[char]0x4F8B,[char]0x5E27,[char]0x65F6,[char]0x95F4)+'.csv'
$inputs+='examples\'+$example
$inputs+=@(Get-ChildItem -LiteralPath (Join-Path $root 'src') -File -Recurse -Filter '*.cs' |
    ForEach-Object {$_.FullName.Substring($root.Length+1)})
$inputs+=@(Get-ChildItem -LiteralPath (Join-Path $root 'tests') -File -Filter '*.cs' |
    ForEach-Object {'tests\'+$_.Name})
[string[]]$names=$inputs
[Array]::Sort($names,[StringComparer]::Ordinal)
$listing=[Text.StringBuilder]::new()
foreach($name in $names){
    $file=Get-Item -LiteralPath (Join-Path $root $name) -Force
    if($file.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Linked build input.'}
    $sha=(Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
    [void]$listing.Append($name).Append([char]0).Append($sha).Append([char]10)
}
$provider=[Security.Cryptography.SHA256]::Create()
try {
    $digest=$provider.ComputeHash([Text.Encoding]::UTF8.GetBytes($listing.ToString()))
    [BitConverter]::ToString($digest).Replace('-','')
} finally {$provider.Dispose()}
