<#
.SYNOPSIS
    Build irodori-cpu.exe, the CPU runtime of the "cpu-fast" variant, from its pinned source.

.DESCRIPTION
    irodori-cpu (nyosegawa/irodori-cpu v0.2.1, Apache-2.0) does not support Windows; the port is
    ours and lives in patches/irodori-cpu/ (see the README there). This script is the only way
    the exe that ships is made:

      1. check the source tarball against a pinned sha256 and the compiler against a pinned
         version string (llvm-mingw 20261215, clang 23.1.8), and the toolchain's libraries that
         are linked into the exe against pinned sha256 values
      2. unpack into <OutDir>\src and apply patches/irodori-cpu/*.patch in the order of their names
      3. configure and build with the cmake and ninja that come with Visual Studio
      4. strip a copy, and audit it: isa-audit-win.py proves that no AVX2 / AVX-512 instruction
         sits in code that a CPU without them would run, and that the exe imports only
         KERNEL32 and the Universal C Runtime
      5. run it: smoke-win.py (every kernel set, voices, paths outside the code page)
      6. compare the exe with the reviewed one, $ExpectedExeSha256
      7. only then write <OutDir>\irodori-cpu.exe, .sha256, the unstripped copy and build-info.json

    Nothing is downloaded, and nothing outside <OutDir> is written. PATH is set for the child
    processes alone. Any failed check ends with exit code 1 and leaves an earlier exe in place.

    The same inputs give the same exe to the byte, whatever folder it is built in. So after a
    change of a patch or of a tool the run stops at step 6 with every other check passed and prints
    the new sha256: review the change, write the value into $ExpectedExeSha256, and run it again.

.PARAMETER Model
    The PDD 4-step .gguf the smoke checks speak with. Without a model only the checks that need
    none can run; that has to be asked for with -SkipModelChecks, and build-info.json records it.

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File build\build-irodori-cpu.ps1
#>
[CmdletBinding()]
param(
    [string]$SourceTarball = '',
    [string]$ToolchainDir = '',
    # A folder that holds CMake\bin\cmake.exe and Ninja\ninja.exe (Visual Studio's layout).
    [string]$CMakeDir = '',
    [string]$OutDir = '',
    [string]$Python = '',
    [string]$Model = '',
    [string]$ReferenceWav = '',
    [switch]$SkipModelChecks
)

# ASCII only, CRLF, and no syntax newer than Windows PowerShell 5.1.

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Common.ps1')

# --------------------------------------------------------------------------- pins

$SourceVersion   = '0.2.1'
$SourceCommit    = '471bd7b'
$SourceSha256    = 'af93b50808159df5f622de7189cb32becffecfa1572d3ffc2e734bbbfe019371'
$ToolchainName   = 'llvm-mingw-20261215-ucrt-x86_64'
$ClangVersion    = 'clang version 23.1.8 (https://github.com/llvm/llvm-project.git 8bd1f7f0e77138b8a5a310dd1d74e74510aa32a3)'
# What of the toolchain ends up inside the exe: the version string above says nothing about these.
# From the package llvm-mingw-20261215-ucrt-x86_64.zip.
$ToolchainSha256 = [ordered]@{
    'x86_64-w64-mingw32/lib/crt2.o' = 'be3356a725caab7a8035a58c1a2fae7812661be9c836d4d31fb45d0e5a060b8d'
    'x86_64-w64-mingw32/lib/crtbegin.o' = 'bf507c3b4d50ad794b11dac71f81eb0acab8ff0b460059e00c748f325484474f'
    'x86_64-w64-mingw32/lib/crtend.o' = '917a3d48539586a6f1e53660789c1a6be30450d9964e8311ad7125c8b4627513'
    'x86_64-w64-mingw32/lib/libc++.a' = 'b680c0eb8d2586d69e3483ee902eeaccff5f090ca829bb70130323cee762186d'
    'x86_64-w64-mingw32/lib/libunwind.a' = 'deac298170a7fd32b0421244143f76f87fc2520c0574510a78c863695ca181d8'
    'x86_64-w64-mingw32/lib/libmingw32.a' = 'bb81cb1f37adecf89bd27932ba5f032c9a4cb2eb6e81c2aaee7131ed7c53edce'
    'x86_64-w64-mingw32/lib/libmingwex.a' = '4d94cfb6b6ce4796abf7be6a3a215a7544a0a13f9221025afb2bfa157d8e7c70'
    'x86_64-w64-mingw32/lib/libmsvcrt.a' = '55e5a0ed31e0664e8e9076466b98255b531d4adcb117ff84bbaae6dfcc6d2e0e'
    'x86_64-w64-mingw32/lib/libmoldname.a' = '35f15248b40f8be91f262c62055c3d502e636671367d57b0916741c48324d20d'
    'x86_64-w64-mingw32/lib/libpthread.a' = '1082862c26a069ecfe48d66c9ca5b73dba036e25d7f9ad8d13e37f09faf04e9a'
    'x86_64-w64-mingw32/lib/libkernel32.a' = '8456dab9d9262b5d50359da732fd7b82c80bf213bada3bc0c6e9d30b04a93d43'
    'lib/clang/23/lib/windows/libclang_rt.builtins-x86_64.a' = '6e704ccb52db1994fe4d8df72cfb7c6664556002156b6f16c459a9b4a92f2061'
}
# What --version prints after the upstream version. Raise it with every change of the patches.
$BuildTag        = 'ywk.1'
# The stripped exe that was reviewed and audited. Changes with the patches, $BuildTag and the tools.
$ExpectedExeSha256 = 'edbd9728ee7ace923483e342759c32406f01b7d7ff5572cd7720c636b94b8db2'

$RepoRoot = Get-YwkRepoRoot
$PatchDir = Join-Path $RepoRoot 'patches\irodori-cpu'
$TrialDir = Join-Path $env:LOCALAPPDATA 'speech-cpp-trial'
if ([string]::IsNullOrEmpty($OutDir))        { $OutDir = Join-Path $RepoRoot 'build\out\cpu-fast' }
if ([string]::IsNullOrEmpty($SourceTarball)) { $SourceTarball = Join-Path $TrialDir 'irodori-cpu\dl\src-v0.2.1.tar.gz' }
if ([string]::IsNullOrEmpty($ToolchainDir))  { $ToolchainDir = Join-Path $TrialDir ('toolchain\' + $ToolchainName) }
if ([string]::IsNullOrEmpty($Python))        { $Python = Join-Path $RepoRoot '.venv-dev\Scripts\python.exe' }

$OutDir   = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutDir)
$null     = New-YwkDirectory -Path $OutDir
$SrcDir   = Join-Path $OutDir 'src'
$BuildDir = Join-Path $OutDir 'build'
$null = Start-YwkLog -Path (Join-Path $OutDir 'build-irodori-cpu.log')
Write-YwkLog -Level 'STEP' -Message ('build-irodori-cpu: v' + $SourceVersion + '+' + $BuildTag + ' -> ' + $OutDir)

function Invoke-Step {
    <#
      .SYNOPSIS
        Run a program, write what it prints to the log, and throw when it fails.
    #>
    param(
        [string]$Name,
        [string]$FilePath,
        [string[]]$Arguments,
        [hashtable]$Environment,
        [string]$WorkingDirectory = $OutDir,
        [switch]$Quiet
    )
    $r = Invoke-YwkNative -FilePath $FilePath -Arguments $Arguments -Environment $Environment -WorkingDirectory $WorkingDirectory -StdioEncoding 'utf8'
    $text = ($r.StdOut + $r.StdErr).Trim()
    if (($r.ExitCode -ne 0) -or (-not $Quiet)) {
        foreach ($line in ($text -split "`r?`n")) { Write-YwkLog -Message ('  ' + $line) }
    }
    if ($r.ExitCode -ne 0) {
        throw ($Name + ' failed with exit code ' + $r.ExitCode)
    }
    return $text
}

function Find-CMakeDir {
    <#
      .SYNOPSIS
        The CMake folder of an installed Visual Studio, of any year and edition, previews too.
    #>
    $tail = 'Common7\IDE\CommonExtensions\Microsoft\CMake'
    $roots = New-Object System.Collections.Generic.List[string]
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path -LiteralPath $vswhere) {
        $r = Invoke-YwkNative -FilePath $vswhere -Arguments @('-all', '-prerelease', '-products', '*', '-sort', '-utf8', '-property', 'installationPath') -StdioEncoding 'utf8'
        foreach ($line in ($r.StdOut -split "`r?`n")) {
            if ($line.Trim().Length -gt 0) { $roots.Add($line.Trim()) }
        }
    }
    foreach ($d in @(Get-ChildItem -Path (Join-Path $env:ProgramFiles 'Microsoft Visual Studio\*\*') -Directory -ErrorAction SilentlyContinue)) {
        $roots.Add($d.FullName)
    }
    foreach ($root in $roots) {
        $dir = Join-Path $root $tail
        if ((Test-Path -LiteralPath (Join-Path $dir 'CMake\bin\cmake.exe')) -and (Test-Path -LiteralPath (Join-Path $dir 'Ninja\ninja.exe'))) {
            return $dir
        }
    }
    throw 'no Visual Studio with its CMake component was found; give its CMake folder with -CMakeDir'
}

try {
    # ----------------------------------------------------------------------- 1. the inputs

    foreach ($f in @($SourceTarball, $Python)) {
        if (-not (Test-Path -LiteralPath $f)) { throw ('not found: ' + $f) }
    }
    $SourceTarball = (Resolve-Path -LiteralPath $SourceTarball).Path
    $Python = (Resolve-Path -LiteralPath $Python).Path
    $sha = Get-YwkSha256 -Path $SourceTarball
    if ($sha -ne $SourceSha256) { throw ('the source is not the pinned one: sha256 ' + $sha + ', expected ' + $SourceSha256) }
    Write-YwkLog -Message ('source: ' + $SourceTarball + ' (sha256 ok)')

    $bin = Join-Path $ToolchainDir 'bin'
    $clang = Join-Path $bin 'x86_64-w64-mingw32-clang++.exe'
    if (-not (Test-Path -LiteralPath $clang)) { throw ('no toolchain at ' + $ToolchainDir + '; give it with -ToolchainDir') }
    $ToolchainDir = (Resolve-Path -LiteralPath $ToolchainDir).Path
    $bin = Join-Path $ToolchainDir 'bin'
    $clang = Join-Path $bin 'x86_64-w64-mingw32-clang++.exe'
    $said = (Invoke-YwkNative -FilePath $clang -Arguments @('--version')).StdOut
    if (($said -split "`r?`n")[0].Trim() -ne $ClangVersion) { throw ('the compiler is not the pinned one: ' + ($said -split "`r?`n")[0]) }
    Write-YwkLog -Message ('compiler: ' + $ClangVersion)
    foreach ($k in $ToolchainSha256.Keys) {
        $f = Join-Path $ToolchainDir ($k -replace '/', '\')
        if (-not (Test-Path -LiteralPath $f)) { throw ('the toolchain is not ' + $ToolchainName + ': it has no ' + $k) }
        $sha = Get-YwkSha256 -Path $f
        if ($sha -ne $ToolchainSha256[$k]) { throw ('the toolchain is not ' + $ToolchainName + ': ' + $k + ' has sha256 ' + $sha + ', expected ' + $ToolchainSha256[$k]) }
    }
    Write-YwkLog -Message ('toolchain: ' + $ToolchainName + ' (' + $ToolchainSha256.Count + ' linked files, sha256 ok)')

    if ([string]::IsNullOrEmpty($CMakeDir)) { $CMakeDir = Find-CMakeDir }
    $cmake = Join-Path $CMakeDir 'CMake\bin\cmake.exe'
    $ninja = Join-Path $CMakeDir 'Ninja\ninja.exe'
    foreach ($f in @($cmake, $ninja)) {
        if (-not (Test-Path -LiteralPath $f)) { throw ('not found: ' + $f) }
    }
    $cmakeSaid = ((Invoke-YwkNative -FilePath $cmake -Arguments @('--version')).StdOut -split "`r?`n")[0].Trim()
    $ninjaSaid = 'ninja ' + (Invoke-YwkNative -FilePath $ninja -Arguments @('--version')).StdOut.Trim()
    Write-YwkLog -Message ($cmakeSaid + ' and ' + $ninjaSaid + ' of ' + $CMakeDir)

    # The model checks are part of the gate, so leaving them out has to be said.
    if (-not $SkipModelChecks) {
        if ([string]::IsNullOrEmpty($Model)) {
            $found = @(Get-ChildItem -Path (Join-Path $TrialDir 'models\sakasegawa--Irodori-TTS-v5-Small-PDD-4step-GGUF\*\Irodori-TTS-1.3B-PDD-4step-v5-Q8_0.gguf') -ErrorAction SilentlyContinue)
            if ($found.Count -gt 0) { $Model = $found[0].FullName }
        }
        if ([string]::IsNullOrEmpty($ReferenceWav)) { $ReferenceWav = Join-Path $TrialDir 'refs\co_tsukuyomi.wav' }
        if ([string]::IsNullOrEmpty($Model) -or (-not (Test-Path -LiteralPath $Model)) -or (-not (Test-Path -LiteralPath $ReferenceWav))) {
            throw 'the smoke checks need the model and a recording: give -Model and -ReferenceWav, or leave them out with -SkipModelChecks'
        }
        $Model = (Resolve-Path -LiteralPath $Model).Path
        $ReferenceWav = (Resolve-Path -LiteralPath $ReferenceWav).Path
    }

    # A child's PATH holds the toolchain and Windows, so that nothing else on this machine's PATH
    # (another compiler, another cmake) is picked up; and none of the variables compilers read.
    $childEnv = New-YwkChildEnvironment
    foreach ($k in @($childEnv.Keys)) {
        if ($k -ieq 'PATH') { $childEnv.Remove($k) }
    }
    $childEnv['PATH'] = $bin + ';' + (Join-Path $env:SystemRoot 'System32') + ';' + $env:SystemRoot
    foreach ($k in @('CFLAGS', 'CXXFLAGS', 'CPPFLAGS', 'LDFLAGS', 'RCFLAGS', 'CPATH', 'C_INCLUDE_PATH', 'CPLUS_INCLUDE_PATH', 'LIBRARY_PATH',
                     'CMAKE_GENERATOR', 'CMAKE_TOOLCHAIN_FILE', 'CMAKE_PREFIX_PATH', 'CMAKE_BUILD_TYPE', 'CC', 'CXX', 'RC')) {
        # Invoke-YwkNative adds to the inherited block and cannot take away; an empty value unsets it for .NET.
        $childEnv[$k] = ''
    }

    # ----------------------------------------------------------------------- 2. the source

    foreach ($d in @($SrcDir, $BuildDir)) {
        if (Test-Path -LiteralPath $d) { Remove-Item -LiteralPath $d -Recurse -Force }
    }
    $null = New-YwkDirectory -Path $SrcDir
    # .agents and .claude hold links, which need a right most Windows users lack, and nothing of the build.
    $tar = Join-Path $env:SystemRoot 'System32\tar.exe'
    $null = Invoke-Step -Name 'tar' -FilePath $tar -Environment $childEnv -Quiet -Arguments @(
        '-xzf', $SourceTarball, '-C', $SrcDir, '--strip-components=1', '--exclude=*/.agents', '--exclude=*/.claude')
    if (-not (Test-Path -LiteralPath (Join-Path $SrcDir 'CMakeLists.txt'))) { throw 'the tarball did not unpack into a source tree' }

    # Inside this repository's work tree "git apply" would take the paths from the repository's
    # root and skip every file with exit code 0 (patches/README.md). The ceiling keeps git from
    # finding the repository, so the paths are those of the current folder.
    $git = Get-YwkGitPath
    $gitEnv = New-YwkChildEnvironment -Extra @{ 'GIT_CEILING_DIRECTORIES' = (ConvertTo-YwkPosixPath -Path $OutDir) }
    $patches = @(Get-ChildItem -LiteralPath $PatchDir -Filter '*.patch' -File | Sort-Object -Property Name)
    if ($patches.Count -eq 0) { throw ('no patches in ' + $PatchDir) }
    $patchInfo = New-Object System.Collections.Generic.List[object]
    foreach ($p in $patches) {
        $apply = @('-c', 'core.autocrlf=false', 'apply', '-p1', '--verbose', '--whitespace=nowarn')
        $said = Invoke-Step -Name ('git apply ' + $p.Name) -FilePath $git -Arguments ($apply + @($p.FullName)) -WorkingDirectory $SrcDir -Environment $gitEnv -Quiet
        if ($said -match 'Skipped patch') { throw ('git apply skipped part of ' + $p.Name) }
        # Only a tree that really carries the patch lets it be taken back.
        $null = Invoke-Step -Name ('the reverse check of ' + $p.Name) -FilePath $git -Arguments ($apply + @('--check', '--reverse', $p.FullName)) -WorkingDirectory $SrcDir -Environment $gitEnv -Quiet
        $digest = Get-YwkSha256 -Path $p.FullName
        $patchInfo.Add([ordered]@{ name = $p.Name; sha256 = $digest })
        Write-YwkLog -Message ('applied ' + $p.Name + ' (' + $digest.Substring(0, 12) + ')')
    }

    # ----------------------------------------------------------------------- 3. the build

    # The prefix maps keep this machine's folders, and with them a user's name, out of the exe.
    # Quoted, for a folder with a space in its name.
    $flags = '"-ffile-prefix-map=' + (ConvertTo-YwkPosixPath -Path $SrcDir) + '=irodori-cpu" "-ffile-prefix-map=' + (ConvertTo-YwkPosixPath -Path $ToolchainDir) + '=llvm-mingw"'
    $configure = @(
        '-S', $SrcDir, '-B', $BuildDir, '-G', 'Ninja',
        ('-DCMAKE_MAKE_PROGRAM=' + (ConvertTo-YwkPosixPath -Path $ninja)),
        '-DCMAKE_BUILD_TYPE=Release',
        ('-DCMAKE_CXX_COMPILER=' + (ConvertTo-YwkPosixPath -Path $clang)),
        ('-DCMAKE_RC_COMPILER=' + (ConvertTo-YwkPosixPath -Path (Join-Path $bin 'x86_64-w64-mingw32-windres.exe'))),
        ('-DCMAKE_CXX_FLAGS=' + $flags),
        ('-DIRODORI_CPU_BUILD=' + $BuildTag)
    )
    Write-YwkLog -Level 'STEP' -Message 'configure'
    $null = Invoke-Step -Name 'cmake' -FilePath $cmake -Arguments $configure -Environment $childEnv -Quiet
    Write-YwkLog -Level 'STEP' -Message 'build'
    $said = Invoke-Step -Name 'ninja' -FilePath $ninja -Arguments @('-C', $BuildDir, 'irodori-cpu', 'kernels-check') -Environment $childEnv -Quiet
    foreach ($line in ($said -split "`r?`n")) {
        if ($line -match 'warning:') { Write-YwkLog -Level 'WARN' -Message $line }
    }
    $built = Join-Path $BuildDir 'irodori-cpu.exe'
    $stripped = Join-Path $BuildDir 'irodori-cpu.stripped.exe'
    $null = Invoke-Step -Name 'llvm-strip' -FilePath (Join-Path $bin 'llvm-strip.exe') -Arguments @('--strip-all', '-o', $stripped, $built) -Environment $childEnv -Quiet

    # The folders must not be in what ships; both spellings of a path, in any case.
    $bytes = [System.Text.Encoding]::GetEncoding(28591).GetString([System.IO.File]::ReadAllBytes($stripped))
    foreach ($needle in @($OutDir, (ConvertTo-YwkPosixPath -Path $OutDir), $ToolchainDir, (ConvertTo-YwkPosixPath -Path $ToolchainDir))) {
        if ($bytes.IndexOf($needle, [System.StringComparison]::OrdinalIgnoreCase) -ge 0) { throw ('the exe holds a path of this machine: ' + $needle) }
    }

    # ----------------------------------------------------------------------- 4. the audit

    Write-YwkLog -Level 'STEP' -Message 'audit of the instructions'
    $pyEnv = New-YwkChildEnvironment -Extra @{ 'PYTHONIOENCODING' = 'utf-8' }
    $auditFile = Join-Path $BuildDir 'isa-audit.json'
    $audit = @('-I', '-B', (Join-Path $PatchDir 'isa-audit-win.py'), '--exe', $built, '--map', (Join-Path $BuildDir 'irodori-cpu.map'),
               '--build-dir', $BuildDir, '--tools', $bin)
    $null = Invoke-Step -Name 'the ISA audit' -FilePath $Python -Arguments ($audit + @('--shipped', $stripped, '--json', $auditFile)) -Environment $pyEnv
    $poisoned = @{}
    foreach ($set in @('avx512', 'isa')) {
        $poisoned[$set] = Join-Path $BuildDir ('irodori-cpu.without-' + $set + '.exe')
        $null = Invoke-Step -Name ('the copy without ' + $set) -FilePath $Python -Arguments ($audit + @('--poison', $set, '--poison-out', $poisoned[$set])) -Environment $pyEnv
    }

    # ----------------------------------------------------------------------- 5. the smoke checks

    Write-YwkLog -Level 'STEP' -Message 'smoke checks'
    $smokeFile = Join-Path $BuildDir 'smoke.json'
    $smoke = @('-I', '-B', (Join-Path $PatchDir 'smoke-win.py'), '--exe', $stripped, '--kernels-check', (Join-Path $BuildDir 'kernels-check.exe'),
               '--work', (Join-Path $BuildDir 'smoke'), '--version', ('irodori-cpu ' + $SourceVersion + '+' + $BuildTag), '--json', $smokeFile,
               '--poisoned-avx512', $poisoned['avx512'], '--poisoned-isa', $poisoned['isa'])
    if ($SkipModelChecks) {
        Write-YwkLog -Level 'WARN' -Message '-SkipModelChecks: nothing is spoken; do not ship this exe'
    } else {
        $smoke += @('--model', $Model, '--wav', $ReferenceWav)
    }
    $null = Invoke-Step -Name 'the smoke checks' -FilePath $Python -Arguments $smoke -Environment $pyEnv

    # ----------------------------------------------------------------------- 6. the reviewed exe

    $exeSha = Get-YwkSha256 -Path $stripped
    if ($exeSha -ne $ExpectedExeSha256) {
        throw ('every check passed, but this is not the reviewed exe: ' + $stripped + ' has sha256 ' + $exeSha + ', expected ' + $ExpectedExeSha256 +
               '. If a patch, $BuildTag or a tool (' + $cmakeSaid + ', ' + $ninjaSaid + ') was changed on purpose, review it and edit $ExpectedExeSha256.')
    }

    # ----------------------------------------------------------------------- 7. the outputs

    $exe = Join-Path $OutDir 'irodori-cpu.exe'
    Copy-Item -LiteralPath $stripped -Destination $exe -Force
    Copy-Item -LiteralPath $built -Destination (Join-Path $OutDir 'irodori-cpu.unstripped.exe') -Force
    if ((Get-YwkSha256 -Path $exe) -ne $exeSha) { throw ('the copy differs from what was checked: ' + $exe) }
    $null = Write-YwkTextFile -Path ($exe + '.sha256') -Text ($exeSha + ' *irodori-cpu.exe' + "`n")
    $auditSaid = Read-YwkJsonFile -Path $auditFile
    $skipped = New-Object System.Collections.Generic.List[string]
    foreach ($c in (Read-YwkJsonFile -Path $smokeFile)) {
        if ($c.result -eq 'SKIPPED') { $skipped.Add([string]$c.check) }
    }
    $info = [ordered]@{
        schema        = 1
        name          = 'irodori-cpu'
        version       = $SourceVersion + '+' + $BuildTag
        size          = (Get-YwkFileSize -Path $exe)
        sha256        = $exeSha
        source        = [ordered]@{ repository = 'https://github.com/nyosegawa/irodori-cpu'; version = $SourceVersion; commit = $SourceCommit; tarball_sha256 = $SourceSha256 }
        patches       = $patchInfo.ToArray()
        toolchain     = [ordered]@{ name = $ToolchainName; compiler = $ClangVersion; cmake = $cmakeSaid; ninja = $ninjaSaid; linked_sha256 = $ToolchainSha256 }
        flags         = [ordered]@{ build_type = 'Release'; optimisation = '-O3 -DNDEBUG'; baseline = '-march=x86-64'; link = '-static'; kernel_sets = @('avx512', 'avx512-vnni', 'avx512-skx', 'avx-vnni', 'avx2', 'plain') }
        imports       = @($auditSaid.imports)
        isa_audit     = [ordered]@{ violations = @($auditSaid.violations).Count; sets = $auditSaid.sets }
        smoke         = [ordered]@{ with_model = (-not $SkipModelChecks); skipped = $skipped.ToArray() }
        built_at      = (Get-YwkTimestamp)
    }
    $null = Write-YwkJsonFile -Path (Join-Path $OutDir 'build-info.json') -Value $info
    Write-YwkLog -Level 'STEP' -Message ('done: ' + $exe + ' (' + $info.size + ' bytes, sha256 ' + $exeSha + ')')
    exit 0
} catch {
    Write-YwkLog -Level 'FAIL' -Message $_.Exception.Message
    exit 1
}
