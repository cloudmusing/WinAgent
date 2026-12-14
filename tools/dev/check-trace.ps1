$ErrorActionPreference = 'Stop'
Add-Type -Path "<repo>\src\WinAgent\bin\Debug\System.Data.SQLite.dll"
$conn = New-Object System.Data.SQLite.SQLiteConnection("Data Source=$env:APPDATA\WinAgent\conversations.db;Version=3;")
$conn.Open()
$cmd = $conn.CreateCommand()
$cmd.CommandText = "SELECT conversation_id, kind, title, substr(coalesce(preview,''),1,50) FROM trajectory_events ORDER BY id DESC LIMIT 12"
$rd = $cmd.ExecuteReader()
while ($rd.Read()) {
    Write-Output ("conv#" + $rd[0] + " | " + $rd[1] + " | " + $rd[2] + " | " + $rd[3])
}
$rd.Close()
$cmd2 = $conn.CreateCommand()
$cmd2.CommandText = "SELECT MAX(id) FROM conversations"
Write-Output ("latest conv = " + $cmd2.ExecuteScalar())
$conn.Close()
