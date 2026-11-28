$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    dotnet build HOH.SoftwareUpdate.slnx -c Release
    if ($LASTEXITCODE) { throw '编译失败' }
    & '.\tests\HOH.SoftwareUpdate.Tests\bin\Release\net472\HOH.SoftwareUpdate.Tests.exe'
    if ($LASTEXITCODE) { throw '核心测试失败' }
    dotnet pack pack/WindowsUpdateKit.nuspec --output out
    if ($LASTEXITCODE) { throw '组件打包失败' }
    $toolsDir = New-Item -ItemType Directory -Force out/tools
    $files = @('README.md','LICENSE','sql/初始化更新库.sql','src/HOH.SoftwareUpdate.Core/bin/Release/net472/HOH.SoftwareUpdate.Core.dll')
    foreach ($pair in @{ Launcher = 'UpdateLauncher.exe'; Maintenance = '更新维护工具.exe' }.GetEnumerator()) {
        $exe = "src/HOH.SoftwareUpdate.$($pair.Key)/bin/Release/net472/$($pair.Value)"
        $files += $exe, "$exe.config"
    }
    Copy-Item -LiteralPath $files -Destination $toolsDir
    $assets = $files | ForEach-Object { Join-Path $toolsDir (Split-Path $_ -Leaf) }
    Compress-Archive -LiteralPath $assets -DestinationPath out/WindowsUpdateKit-Windows.zip -Force
} finally { Pop-Location }


