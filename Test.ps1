[CmdletBinding()]
param(
    [ValidateSet('unit','links','ui','wheel','live','smoke','bounded','capture','capture30','capture60','stop','recovery','csv-cost','all')]
    [string]$Suite = 'unit',
    [switch]$NoBuild,
    [switch]$WaitForLinks,
    [switch]$IdleOnly
)
Set-StrictMode -Version Latest
$Suite=$Suite.ToLowerInvariant()
$ErrorActionPreference='Stop'
# Native exit 3 means incomplete, not a terminating PowerShell error.
$PSNativeCommandUseErrorActionPreference=$false
$runner=Join-Path $PSScriptRoot 'tests\WinOpt.Tests.exe'
$run=[Guid]::NewGuid().ToString('N')
$out=Join-Path $PSScriptRoot "tests\results\$run"
$exe=Join-Path $PSScriptRoot (([char]0x8F7B).ToString()+[char]0x8861+'.exe')
$before=[Console]::OutputEncoding
if(![Environment]::Is64BitProcess){throw 'Run with 64-bit PowerShell.'}
$principal=[Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'Run tests with an ordinary (non-elevated) token.'}
if($WaitForLinks -and $Suite -notin 'links','unit','all'){throw 'WaitForLinks requires links, unit or all.'}
if(Test-Path -LiteralPath $out){throw 'Run directory already exists.'}

function Write-RunLog([string]$Name,[string[]]$Lines) {
    # The runner creates and pins the directories. Reject redirection and overwrites.
    $dir=Get-Item -LiteralPath $out -Force
    while($null -ne $dir){
        if($dir -isnot [IO.DirectoryInfo] -or ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint)){
            throw 'Unexpected result directory.'
        }
        $dir=$dir.Parent
    }
    $stream=[IO.File]::Open((Join-Path $out $Name),[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read)
    try {
        $writer=[IO.StreamWriter]::new($stream,[Text.UTF8Encoding]::new($true))
        try {foreach($line in $Lines){$writer.WriteLine($line)}} finally {$writer.Dispose()}
    } finally {$stream.Dispose()}
}

try {
    [Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
    if(!$NoBuild){ & (Join-Path $PSScriptRoot 'Build.ps1') -Tests }
    if($Suite -eq 'all'){$list=@('unit','ui','wheel','live','smoke','bounded','stop','capture','capture30','capture60')}else{$list=@($Suite)}
    $appHash=(Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
    $testHash=(Get-FileHash -LiteralPath $runner -Algorithm SHA256).Hash
    $fingerprint=Join-Path $PSScriptRoot 'build\TestInputs.ps1'
    $inputsHash=& $fingerprint
    $version=[Reflection.AssemblyName]::GetAssemblyName($exe).Version.ToString(3)
    if([Diagnostics.FileVersionInfo]::GetVersionInfo($runner).ProductVersion -cne "$version+inputs.$inputsHash.app.$appHash"){
        throw 'Build identity mismatch. Run Test.ps1 without -NoBuild to rebuild both executables.'
    }
    $head=@("app_sha256=$appHash","tests_sha256=$testHash","inputs_sha256=$inputsHash")
    $totals=@()
    $passed=0
    $failed=0
    $skipped=0
    Write-Output "RESULT_DIR $out"
    foreach($part in $list) {
        Write-Output "Running $part"
        $arg='--'+$part
        if($WaitForLinks -and $part -in 'links','unit'){$arg+='-wait'}
        $paramsForTest=@($arg,$run)
        if($IdleOnly){$paramsForTest+='--idle-only'}
        $rows=@(& $runner @paramsForTest | ForEach-Object {
            # Commands are valid only during this wait. Never replay them after
            # cleanup or persist them with a temporary absolute path in the log.
            if($WaitForLinks -and $_ -match '^(LINK_ROOT |mklink )'){Write-Host $_}
            else {$_}
        })
        $rc=$LASTEXITCODE
        $rows | Write-Output
        # Keep the actual output even on assertion failure. Never read a previous run.
        Write-RunLog ($part+'.txt') ($head+$rows+"exit=$rc")
        $p=@($rows -cmatch '^PASS ').Count
        $f=@($rows -cmatch '^FAIL ').Count
        $s=@($rows -cmatch '^\[SKIP\] ').Count
        $expected=if($f){1}elseif($s){3}else{0}
        $result=@($rows -cmatch '^RESULT\s+')
        if($rc -ne $expected -or $p+$f+$s -eq 0 -or $result.Count -ne 1 -or
           $result[0] -cne "RESULT  $p passed / $f failed / $($p+$f) total" -or
           @($rows -cmatch '^SKIPPED ').Count -ne 1 -or $rows -cnotcontains "SKIPPED $s" -or
           $rows -cnotcontains "RESULT_DIR $run"){
            throw "Invalid or incomplete test output for $part. Exit $rc. Check $out."
        }
        $passed+=$p
        $failed+=$f
        $skipped+=$s
        $totals+="$part passed=$p failed=$f skipped=$s exit=$rc"
        if((& $fingerprint) -cne $inputsHash -or
           (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash -ne $appHash -or
           (Get-FileHash -LiteralPath $runner -Algorithm SHA256).Hash -ne $testHash){
            throw 'Build inputs or executable changed during testing.'
        }
    }
    $status=if($failed){'FAILED'}elseif($skipped){'INCOMPLETE'}else{'PASS'}
    $footer="STATUS $status passed=$passed failed=$failed skipped=$skipped"
    Write-RunLog 'summary.txt' ($head+@("suite=$Suite","manual_links=$WaitForLinks","idle_only=$IdleOnly")+$totals+$footer)
    $totals | Write-Output
    Write-Output $footer
    Write-Output "SHA256 $appHash"
    if($failed){exit 1}
    if($skipped){exit 3}
    exit 0
} finally {
    [Console]::OutputEncoding=$before
}
