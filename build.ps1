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
    foreach ($name in 'Launcher','Maintenance') {
        $directory = "src/HOH.SoftwareUpdate.$name/bin/Release/net472"
        Copy-Item "$directory/*.exe","$directory/*.exe.config","$directory/HOH.SoftwareUpdate.Core.dll" $toolsDir
    }
    Copy-Item 'README.md','LICENSE','sql/初始化更新库.sql' $toolsDir
    Compress-Archive -Path "$toolsDir/*" -DestinationPath out/WindowsUpdateKit-Windows.zip -Force
} finally { Pop-Location }

