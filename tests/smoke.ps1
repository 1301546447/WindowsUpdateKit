# Run with Windows PowerShell after build.ps1.
$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot
$tempParent = (Get-Item ([IO.Path]::GetTempPath())).FullName.TrimEnd('\')
$trial = Join-Path $tempParent ('updatekit-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $trial | Out-Null
try {
    $sample = New-Item -ItemType Directory (Join-Path $trial 'sample')
    Copy-Item "$project/samples/Demo/*.cs","$project/samples/Demo/*.csproj" $sample
    dotnet build "$sample/Demo.csproj" -c Release "-p:RestoreAdditionalProjectSources=$project\out" "-p:RestorePackagesPath=$trial\packages" -v:q
    if ($LASTEXITCODE) { throw '示例引用发布组件包失败' }
    $build = "$sample/bin/Release/net472"
    if (!(Test-Path "$build/SoftwareUpdate/UpdateLauncher.exe")) { throw '组件包缺启动器' }
    Expand-Archive "$project/out/WindowsUpdateKit-Windows.zip" "$trial/tools"
    [Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$trial/tools/HOH.SoftwareUpdate.Core.dll")) | Out-Null
    $rsa = [System.Security.Cryptography.RSACng]::new(2048)
    $request = [System.Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=Local Smoke',$rsa,
        [System.Security.Cryptography.HashAlgorithmName]::SHA256,[System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $cert = $request.CreateSelfSigned([DateTimeOffset]::UtcNow.AddDays(-1),[DateTimeOffset]::UtcNow.AddDays(1))
    $key = "$trial/publisher.cer"
    [IO.File]::WriteAllBytes($key,$cert.RawData)
    $feedDir = "$trial/feed"
    $feed = [HOH.SoftwareUpdate.Core.Runtime.FolderFeed]::new($feedDir)
    $payload = "$trial/message.txt"
    foreach ($version in '1','2') {
        [IO.File]::WriteAllText($payload,$version)
        if ($feed.Publish(@($payload),$cert) -ne [int]$version) { throw '发布编号错误' }
    }
    foreach ($mode in 'standalone','embedded') {
        $appDir = Join-Path $trial $mode
        Copy-Item $build $appDir -Recurse
        $app = "$appDir/Demo.exe"
        $file = "$appDir/message.txt"
        [IO.File]::WriteAllText($file,'1')
        $config = [HOH.SoftwareUpdate.Core.Config.TerminalConfig]::new()
        $config.TargetId = $feed.Read(2,$cert).Info.TargetId
        $config.FeedDirectory = $feedDir
        $config.LaunchPath = $app
        $config.WorkingDirectory = $appDir
        $config.PublicKeyPath = $key
        $config.StateDirectory = "$appDir/SoftwareUpdate/state"
        $config.InstallAutomatically = $true
        $config.AllowedFiles.Add('message.txt')
        $config.BaselineFiles.Add([HOH.SoftwareUpdate.Core.State.FileState]::new('message.txt',1,(Get-FileHash $file).Hash))
        $configPath = "$appDir/SoftwareUpdate/terminal.json"
        $config.Save($configPath)
        if ($mode -eq 'standalone') {
            $shell = New-Object -ComObject WScript.Shell
            $link = $shell.CreateShortcut("$trial/start.lnk")
            $link.TargetPath = (Get-Item -LiteralPath "$trial/tools/UpdateLauncher.exe").FullName
            $link.Arguments = '"' + $configPath + '" "two words" "" end'
            $link.Save()
            Start-Process "$trial/start.lnk" -WindowStyle Hidden
        } else {
            Start-Process $app -ArgumentList '"two words" "" end' -WindowStyle Hidden
        }
        $log = "$appDir/demo.log"
        $deadline = [DateTime]::UtcNow.AddSeconds(30)
        while (!(Test-Path $log) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 100 }
        if (!(Test-Path $log) -or (Get-Content $log -Raw).Trim() -ne '2|two words||end') { throw "$mode 启动或参数错误" }
        Write-Host "$mode 升级成功并保留启动参数"
    }
    $signature = "$feedDir/2/manifest.sig"
    [IO.File]::WriteAllBytes($signature, [byte[]]@(1,2,3))
    $rejected = $false
    try { $feed.Read(2,$cert) | Out-Null } catch { $rejected = $true }
    if (!$rejected) { throw '签名篡改未被拒绝' }
} finally {
    if ($cert) { $cert.Dispose() }
    if ($rsa) { $rsa.Dispose() }
    $item = Get-Item -LiteralPath $trial
    if ($item.Parent.FullName -eq $tempParent -and $item.Name -match '^updatekit-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $item.FullName -Recurse -Force
    }
}

