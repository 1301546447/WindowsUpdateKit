# Creates and removes a private LocalDB database; run after build.ps1.
$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot
$catalog = 'UpdateKitTest_' + [guid]::NewGuid().ToString('N')
function Invoke-TestSql([string]$database, [string]$query) {
    $db = [System.Data.SqlClient.SqlConnection]::new("Server=(localdb)\MSSQLLocalDB;Database=$database;Integrated Security=True;Pooling=False")
    try {
        $db.Open()
        $command = $db.CreateCommand()
        $command.CommandText = $query
        [void]$command.ExecuteNonQuery()
    } finally { $db.Dispose() }
}
Invoke-TestSql master "CREATE DATABASE [$catalog]"
try {
    $script = [IO.File]::ReadAllText((Join-Path $project 'sql/初始化更新库.sql'))
    Invoke-TestSql $catalog $script
    Invoke-TestSql $catalog $script
    & "$project/tests/HOH.SoftwareUpdate.Tests/bin/Release/net472/HOH.SoftwareUpdate.Tests.exe" --integration $catalog
    if ($LASTEXITCODE) { throw 'Database integration tests failed.' }
} finally {
    Invoke-TestSql master "DROP DATABASE [$catalog]"
}
