using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace WinAgent.Sql.Plugin
{
    /// <summary>一个页签的恢复记录：文本+光标+上次绑定的连接身份（服务器/库/用户/认证方式——
    /// 重启后连接该目标时页签自动归位；从未连过=Server 空）。</summary>
    public sealed class SqlTabRestore
    {
        public string Text { get; set; }
        public int SelStart { get; set; }
        public string Server { get; set; }
        public string Database { get; set; }
        public string User { get; set; }
        public bool IntegratedAuth { get; set; }
    }

    /// <summary>页签恢复文档（tabs.json）：未关闭页签的全量快照 + 活动下标。</summary>
    public sealed class SqlTabsDoc
    {
        public int Version { get; set; } = 1;
        public List<SqlTabRestore> Tabs { get; set; } = new List<SqlTabRestore>();
        public int Active { get; set; }
    }

    /// <summary>
    /// 页签恢复存取（2026-10-27 用户需求：未关闭的编辑器页签重启后原样回来）：与档案/设置同目录
    /// tabs.json；System.Text.Json（页签文本任意 SQL——转义必须交给真解析器）；覆盖写=临时文件+
    /// Replace（同 SqlProfileStore 防半写）。坏档/缺失=空文档（回落单空白页签）。可注入路径（单测）。
    /// </summary>
    public sealed class SqlTabsStore
    {
        public static SqlTabsStore Default { get; } = new SqlTabsStore();

        /// <summary>单页签文本持久化上限（字符）——超长白拿文本（生成计划等）不落盘，防 tabs.json
        /// 膨胀到几十 MB 拖慢启停；该页签恢复为空白（内容在编辑器里仍可手动保存）。</summary>
        public const int MaxTabPersistChars = 2000000;

        private readonly string _path;

        public SqlTabsStore()
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinAgent");
            _path = Path.Combine(root, "sqlpane", "tabs.json");
        }

        public SqlTabsStore(string filePath) { _path = filePath; }

        public SqlTabsDoc Load()
        {
            try
            {
                if (File.Exists(_path))
                {
                    var json = File.ReadAllText(_path, Encoding.UTF8);
                    var doc = JsonSerializer.Deserialize<SqlTabsDoc>(json);
                    if (doc != null && doc.Tabs != null) return doc;
                }
            }
            catch { }
            return new SqlTabsDoc();
        }

        public void Save(SqlTabsDoc doc)
        {
            try
            {
                var dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var json = JsonSerializer.Serialize(doc ?? new SqlTabsDoc(),
                    new JsonSerializerOptions { WriteIndented = true });
                var tmp = _path + ".tmp";
                File.WriteAllText(tmp, json, Encoding.UTF8);
                if (File.Exists(_path)) File.Replace(tmp, _path, null);
                else File.Move(tmp, _path);
            }
            catch { }   // 写盘失败静默（恢复是尽力而为——丢页签不致命）
        }
    }
}
