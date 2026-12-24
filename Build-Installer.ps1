#requires -Version 7.0
[CmdletBinding()]
param(
    [ValidatePattern('^[0-9a-fA-F]{40}$')]
    [string] $PreviewCommit
)
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $iscc = (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source
    if (!$iscc) {
        $iscc = @(
            "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
            "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
            "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
        ) | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
    }
    if (!$iscc) { throw '需要安装 Inno Setup 6 并确保可找到 ISCC.exe' }

    $version = ([xml](Get-Content -LiteralPath Version.props -Raw)).Project.PropertyGroup.LauncherVersion
    $label = if ($PreviewCommit) { "$version-preview.$($PreviewCommit.Substring(0,12))" } else { $version }
    # Each installer gets a fresh staging tree, separate from any portable installation.
    $publish = Join-Path $PSScriptRoot "artifacts\obj\publish-$([guid]::NewGuid().ToString('N'))"
    dotnet publish GenshinValhalla\GenshinValhalla.csproj -c Release -r win-x64 --self-contained true -o $publish -p:DebugType=None "-p:InformationalVersion=$label" -p:IncludeSourceRevisionInInformationalVersion=false
    if ($LASTEXITCODE) { throw '启动器或主插件构建失败' }

    & $iscc /Qp "/DPublishDir=$publish" "/DReleaseLabel=$label" installer\setup.iss
    if ($LASTEXITCODE) { throw '安装程序构建失败' }
    $installer = Get-Item -LiteralPath "artifacts\GenshinValhalla_Setup_v$label.exe"
    Write-Host "安装包 $($installer.FullName)"
    if ($env:GITHUB_OUTPUT) {
        "installer=$($installer.FullName)" >> $env:GITHUB_OUTPUT
        "tag=v$label" >> $env:GITHUB_OUTPUT
    }
}
finally {
    Pop-Location
}
