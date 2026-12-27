[CmdletBinding()]
param([switch]$Tests, [switch]$RebuildIcon)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
# Direct Roslyn invocation against Windows' own .NET Framework. No package restore.
$root=$PSScriptRoot
$fw=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$hostPath=(Get-Command dotnet.exe -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
$sdkRoot=Join-Path (Split-Path -Parent $hostPath) 'sdk'
$compiler = Get-ChildItem -LiteralPath $sdkRoot -Directory |
    Where-Object {$_.Name -match '^\d+\.\d+\.\d+$' -and (Test-Path -LiteralPath (Join-Path $_.FullName 'Roslyn\bincore\csc.dll'))} |
    Sort-Object {[version]$_.Name} -Descending | Select-Object -First 1
if (!$compiler) {throw 'Cannot find the existing .NET SDK compiler. No download attempted.'}
$csc=Join-Path $compiler.FullName 'Roslyn\bincore\csc.dll'
$workspace=Join-Path $root 'build\scratch'
$prior=@{}
$local=@{ TEMP=$workspace; TMP=$workspace; DOTNET_CLI_HOME=$workspace; DOTNET_NOLOGO='1'; DOTNET_CLI_TELEMETRY_OPTOUT='1'; DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1'; DOTNET_MULTILEVEL_LOOKUP='0' }
[void][IO.Directory]::CreateDirectory($workspace)
Push-Location -LiteralPath $root
try {
    foreach($key in $local.Keys){
        $prior[$key]=[Environment]::GetEnvironmentVariable($key,'Process')
        [Environment]::SetEnvironmentVariable($key,$local[$key],'Process')
    }
    if($RebuildIcon -or !(Test-Path -LiteralPath 'build\WinOpt.ico')) { & (Join-Path $root 'build\MakeIcon.ps1') }
    if($Tests){
        $fingerprint=Join-Path $root 'build\TestInputs.ps1'
        $inputsHash=& $fingerprint
    }
    $references=@('mscorlib','System','System.Core','System.Management','System.Xml','System.Xml.Linq','System.Xaml',
        'WPF\WindowsBase','WPF\PresentationCore','WPF\PresentationFramework','WPF\UIAutomationTypes','WPF\UIAutomationProvider')
    $argsCommon = @('/noconfig','/nostdlib+','/nologo','/utf8output','/codepage:65001','/langversion:7.3',
        '/platform:x64','/optimize+','/deterministic+','/warn:4','/warnaserror+','/highentropyva+','/win32manifest:src\WinOpt.manifest',
        '/win32icon:build\WinOpt.ico')
    foreach($ref in $references){
        $dll=Join-Path $fw ($ref+'.dll')
        if(!(Test-Path -LiteralPath $dll)){throw "Missing framework assembly $ref"}
        $argsCommon += '/reference:'+$dll
    }
    $sources=@(Get-ChildItem -LiteralPath 'src' -File -Recurse -Filter '*.cs' | Sort-Object FullName | ForEach-Object {$_.FullName})
    if(Test-Path -LiteralPath 'src\App\Theme.xaml'){$argsCommon+='/resource:src\App\Theme.xaml,WinOpt.Theme.xaml'}
    $example=[string]::Concat([char]0x793A,[char]0x4F8B,[char]0x5E27,[char]0x65F6,[char]0x95F4)+'.csv'
    $argsCommon+=('/resource:examples\'+$example+',WinOpt.Example.csv')
    $appName=([char]0x8F7B).ToString()+[char]0x8861+'.exe'
    & $hostPath $csc @argsCommon '/target:winexe' '/main:WinOpt.Program' ('/out:'+$appName) @sources
    if($LASTEXITCODE){throw "Application build failed with code $LASTEXITCODE"}
    Write-Output "Built $appName with Roslyn from SDK $($compiler.Name)"
    if($Tests) {
        $testSrc=@(Get-ChildItem -LiteralPath 'tests' -File -Filter '*.cs' | Sort-Object FullName | ForEach-Object {$_.FullName})
        $appHash=(Get-FileHash -LiteralPath $appName -Algorithm SHA256).Hash
        $version=[Reflection.AssemblyName]::GetAssemblyName((Join-Path $root $appName)).Version.ToString(3)
        $identity="$version+inputs.$inputsHash.app.$appHash"
        $meta='[assembly:System.Reflection.AssemblyInformationalVersion("'+$identity+'")]'
        # Only the test executable embeds the identity. A data-only read of its
        # version resource is enough to reject a stale -NoBuild invocation.
        $path=Join-Path $workspace ('test-'+$inputsHash.Substring(0,20)+'-'+$appHash.Substring(0,20)+'.cs')
        if(!(Test-Path -LiteralPath $path)){
            $stream=[IO.File]::Open($path,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write)
            try{
                $bytes=[Text.Encoding]::ASCII.GetBytes($meta)
                $stream.Write($bytes,0,$bytes.Length)
            } finally {$stream.Dispose()}
        }
        if(((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            [IO.File]::ReadAllText($path) -cne $meta){throw 'Unexpected test metadata.'}
        & $hostPath $csc @argsCommon '/target:exe' '/main:WinOpt.TestRunner' '/define:TESTING' '/out:tests\WinOpt.Tests.exe' ('/reference:'+(Join-Path $fw 'WPF\UIAutomationClient.dll')) @sources @testSrc $path
        if($LASTEXITCODE){throw "Test build failed with code $LASTEXITCODE"}
        if((& $fingerprint) -cne $inputsHash -or (Get-FileHash -LiteralPath $appName).Hash -cne $appHash -or
            [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $root 'tests\WinOpt.Tests.exe')).ProductVersion -cne $identity){
            throw 'Build inputs changed during compilation or the test identity is missing.'
        }
        Write-Output 'Built tests\WinOpt.Tests.exe'
    }
} finally {
    foreach($key in $prior.Keys){[Environment]::SetEnvironmentVariable($key,$prior[$key],'Process')}
    Pop-Location
}
