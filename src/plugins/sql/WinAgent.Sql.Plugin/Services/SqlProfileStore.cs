using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WinAgent.Sql.Plugin
{
    /// <summary>
    /// SQL 工作台连接档案（面板连接栏与 profiles.json 的共形）。
    /// 密码字段可选且默认不落盘（方案 v2 §3，评审安全 P0-1：DPAPI 只防其它 OS 用户/离机
    /// 拷贝，防不住同用户进程——含本宿主 run_command 的 PowerShell 只读段解密链）。
    /// </summary>
    public sealed class SqlProfile
    {
        public string Name { get; set; }
        public string Server { get; set; }
        public string Database { get; set; }
        public bool IntegratedAuth { get; set; }
        public string User { get; set; }
        /// <summary>DPAPI 密文（Base64）；null/空 = 未存密码（每次连接手输）。</summary>
        public string PwdCipher { get; set; }
        /// <summary>DPAPI entropy（Base64）。非秘密——安全性锚在用户 masterkey，同文件存放不削弱。</summary>
        public string Salt { get; set; }

        public bool HasPassword { get { return !string.IsNullOrEmpty(PwdCipher); } }
    }

    /// <summary>
    /// 档案存取：%AppData%\WinAgent\sqlpane\profiles.json（fs_* 围栏禁读禁写区）。
    /// 覆盖写 = 临时文件 + Replace（防半写坏档）。可注入目录便于测试。
    /// JSON 兼容 snake/默认命名不敏感——单一消费方，PascalCase 直存。
    /// </summary>
    public sealed class SqlProfileStore
    {
        public static SqlProfileStore Default { get; } = new SqlProfileStore(DefaultFile());

        private readonly string _file;
        private readonly object _lock = new object();

        public SqlProfileStore(string file) { _file = file; }

        private static string DefaultFile()
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinAgent");
            return Path.Combine(root, "sqlpane", "profiles.json");
        }

        public List<SqlProfile> Load()
        {
            lock (_lock)
            {
                try
                {
                    if (!File.Exists(_file)) return new List<SqlProfile>();
                    var json = File.ReadAllText(_file, Encoding.UTF8);
                    var list = JsonSerializer.Deserialize<List<SqlProfile>>(json);
                    return list ?? new List<SqlProfile>();
                }
                catch (Exception)
                {
                    return new List<SqlProfile>();   // 坏档=空表（不抛：连接栏仍可手填）
                }
            }
        }

        public void Save(IEnumerable<SqlProfile> profiles)
        {
            lock (_lock)
            {
                var dir = Path.GetDirectoryName(_file);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var json = JsonSerializer.Serialize(profiles ?? new List<SqlProfile>(),
                    new JsonSerializerOptions { WriteIndented = true });
                var tmp = _file + ".tmp";
                File.WriteAllText(tmp, json, Encoding.UTF8);
                if (File.Exists(_file)) File.Replace(tmp, _file, null);
                else File.Move(tmp, _file);
            }
        }

        // ── DPAPI（System.Security；net472 Win7 SP1 可用）──

        /// <summary>生成 Base64 盐（16 字节）。</summary>
        public static string NewSalt()
        {
            var b = new byte[16];
            using (var rng = new RNGCryptoServiceProvider()) rng.GetBytes(b);
            return Convert.ToBase64String(b);
        }

        /// <summary>加密密码。失败（无用户 profile 的服务账号会 CryptographicException）返回 null。</summary>
        public static string ProtectPassword(string password, string saltBase64)
        {
            if (string.IsNullOrEmpty(password)) return null;
            try
            {
                var entropy = string.IsNullOrEmpty(saltBase64) ? new byte[0] : Convert.FromBase64String(saltBase64);
                var cipher = ProtectedData.Protect(Encoding.UTF8.GetBytes(password), entropy, DataProtectionScope.CurrentUser);
                return Convert.ToBase64String(cipher);
            }
            catch { return null; }
        }

        /// <summary>解密密码。失败返回 null（调用方回落手输）。</summary>
        public static string UnprotectPassword(string cipherBase64, string saltBase64)
        {
            if (string.IsNullOrEmpty(cipherBase64)) return null;
            try
            {
                var entropy = string.IsNullOrEmpty(saltBase64) ? new byte[0] : Convert.FromBase64String(saltBase64);
                var plain = ProtectedData.Unprotect(Convert.FromBase64String(cipherBase64), entropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(plain);
            }
            catch { return null; }
        }
    }
}
