$ErrorActionPreference = 'Stop'
Add-Type -Path "<repo>\src\WinAgent\bin\Debug\System.Data.SQLite.dll"
$conn = New-Object System.Data.SQLite.SQLiteConnection("Data Source=$env:APPDATA\WinAgent\conversations.db;Version=3;")
$conn.Open()
$cmd = $conn.CreateCommand()
$cmd.CommandText = "DELETE FROM trajectory_events; DELETE FROM messages; DELETE FROM conversations;"
$cmd.ExecuteNonQuery() | Out-Null
$conn.Close()
Write-Output "WIPED"
