$ErrorActionPreference = 'Stop'
Add-Type -Path "<repo>\src\WinAgent\bin\Debug\System.Data.SQLite.dll"
$conn = New-Object System.Data.SQLite.SQLiteConnection("Data Source=$env:APPDATA\WinAgent\conversations.db;Version=3;")
$conn.Open()
$cmd = $conn.CreateCommand()
$cmd.CommandText = "SELECT id, title, model_id, filename, message_count, updated_at FROM conversations ORDER BY id DESC LIMIT 5"
$rd = $cmd.ExecuteReader()
while ($rd.Read()) {
    Write-Output ("conv#" + $rd[0] + " | " + $rd[1] + " | model=" + $rd[2] + " | file=" + $rd[3] + " | msgs=" + $rd[4] + " | " + $rd[5])
}
$rd.Close(); $conn.Close()
