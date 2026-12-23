$originalPath = $env:Path
if ($IsWindows -and !$env:VCToolsInstallDir) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
    $vs = & $vswhere -latest -prerelease -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    if (!$vs) { throw 'Install the MSVC C++ build tools and Windows SDK.' }
    $env:Path = "$env:SystemRoot\System32;$env:SystemRoot;$env:ProgramFiles\dotnet;$PSHOME"
    Import-Module "$vs/Common7/Tools/Microsoft.VisualStudio.DevShell.dll"
    Enter-VsDevShell -VsInstallPath $vs -SkipAutomaticLocation -DevCmdArguments '-arch=x64 -host_arch=x64' | Out-Null
    $linker = (Get-Command link.exe -CommandType Application).Source
    if ($linker -notlike "*\VC\Tools\MSVC\*") { throw "Expected the MSVC linker, found $linker" }
}
