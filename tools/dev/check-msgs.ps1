$ErrorActionPreference = 'Stop'
Add-Type -Path "<repo>\src\WinAgent\bin\Debug\System.Data.SQLite.dll"
$conn = New-Object System.Data.SQLite.SQLiteConnection("Data Source=$env:APPDATA\WinAgent\conversations.db;Version=3;")
$conn.Open()
$cmd = $conn.CreateCommand()
$cmd.CommandText = "SELECT id, role, substr(coalesce(content,''),1,60), tool_call_id FROM messages WHERE conversation_id=14 ORDER BY seq"
$rd = $cmd.ExecuteReader()
while ($rd.Read()) {
    Write-Output ("msg#" + $rd[0] + " | " + $rd[1] + " | " + $rd[2] + " | tcid=" + $rd[3])
}
$rd.Close()
$cmd2 = $conn.CreateCommand()
$cmd2.CommandText = "SELECT COUNT(*) FROM trajectory_events WHERE conversation_id=14"
Write-Output ("events=" + $cmd2.ExecuteScalar())
$conn.Close()
