[CmdletBinding()]
param(
    [ValidateSet('unit','ui','wheel','live','smoke','bounded','all')]
    [string]$Suite = 'unit',
    [switch]$NoBuild
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$runner=Join-Path $PSScriptRoot 'tests\WinOpt.Tests.exe'
$out=Join-Path $PSScriptRoot 'tests\results'
$exe=Join-Path $PSScriptRoot (([char]0x8F7B).ToString()+[char]0x8861+'.exe')
$before=[Console]::OutputEncoding
if(![Environment]::Is64BitProcess){throw 'Run with 64-bit PowerShell.'}
$principal=[Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'Run tests with an ordinary (non-elevated) token.'}
try {
    [Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
    if(!$NoBuild){ & (Join-Path $PSScriptRoot 'Build.ps1') -Tests }
    if($Suite -eq 'all'){$list=@('unit','ui','wheel','live','smoke','bounded')}else{$list=@($Suite)}
    $appHash=(Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
    $testHash=(Get-FileHash -LiteralPath $runner -Algorithm SHA256).Hash
    $total=0
    foreach($part in $list) {
        Write-Output "Running $part"
        $rows=@(& $runner ('--'+$part))
        $rc=$LASTEXITCODE
        $rows | Write-Output
        $summary=@($rows | Where-Object {$_ -match '^RESULT\s+'})
        if($rc -ne 0 -or $summary.Count -ne 1 -or $summary[0] -notmatch '^RESULT\s+(\d+) passed / 0 failed / (\d+) total$'){
            throw "Suite $part failed or had no result. Exit code $rc."
        }
        $total+=[int]$Matches[1]
        $head=@("app_sha256=$appHash","tests_sha256=$testHash")
        $path=Join-Path $out ($part+'.txt')
        [IO.File]::WriteAllLines($path,[string[]]($head+$rows),[Text.UTF8Encoding]::new($true))
    }
    if((Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash -ne $appHash){throw 'Executable changed during testing.'}
    Write-Output "Passed assertions: $total"
    Write-Output "SHA256 $appHash"
} finally {
    [Console]::OutputEncoding=$before
}
