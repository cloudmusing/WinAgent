using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 目录物化预算回归（2026-10-25 用户实录：目标服务器 SQL Server 2019，DemoErp 库的
    /// t_bomm_goodsmst 不在 FROM 位候选）——根因：目录快照查询走默认 MaxRows=1000 的
    /// 物化护栏，(schema,name) 排序第 1000 行之后的表整段被截（ERP 库表数上千常态）。
    /// 修法：①Materialize 可传入 maxRows（IDataReader 化，假读器直测）；②目录/列查询统一
    /// CatalogMaxRows=20000 大预算；③引擎先按前缀过滤再封顶 200——目录全量后打前缀必达。
    /// </summary>
    [TestFixture]
    public class SqlCatalogBudgetTests
    {
        // ── ① Materialize 行上限语义（假 IDataReader，无需真库） ──

        private sealed class FakeReader : IDataReader
        {
            private readonly int _rows;
            private int _pos = -1;
            public FakeReader(int rows) { _rows = rows; }

            public int FieldCount { get { return 2; } }
            public bool Read() { _pos++; return _pos < _rows; }
            public string GetName(int i) { return i == 0 ? "schema" : "name"; }
            public object GetValue(int i) { return i == 0 ? "dbo" : "T" + _pos; }
            public bool IsDBNull(int i) { return false; }

            public int Depth { get { return 0; } }
            public bool IsClosed { get { return false; } }
            public int RecordsAffected { get { return 0; } }
            public bool NextResult() { return false; }
            public DataTable GetSchemaTable() { throw new NotSupportedException(); }
            public void Close() { }
            public void Dispose() { }

            public object this[int i] { get { throw new NotSupportedException(); } }
            public object this[string name] { get { throw new NotSupportedException(); } }
            public bool GetBoolean(int i) { throw new NotSupportedException(); }
            public byte GetByte(int i) { throw new NotSupportedException(); }
            public long GetBytes(int i, long fieldOffset, byte[] buffer, int bufferOffset, int length) { throw new NotSupportedException(); }
            public char GetChar(int i) { throw new NotSupportedException(); }
            public long GetChars(int i, long fieldOffset, char[] buffer, int bufferOffset, int length) { throw new NotSupportedException(); }
            public IDataReader GetData(int i) { throw new NotSupportedException(); }
            public string GetDataTypeName(int i) { throw new NotSupportedException(); }
            public DateTime GetDateTime(int i) { throw new NotSupportedException(); }
            public decimal GetDecimal(int i) { throw new NotSupportedException(); }
            public double GetDouble(int i) { throw new NotSupportedException(); }
            public Type GetFieldType(int i) { throw new NotSupportedException(); }
            public float GetFloat(int i) { throw new NotSupportedException(); }
            public Guid GetGuid(int i) { throw new NotSupportedException(); }
            public short GetInt16(int i) { throw new NotSupportedException(); }
            public int GetInt32(int i) { throw new NotSupportedException(); }
            public long GetInt64(int i) { throw new NotSupportedException(); }
            public int GetOrdinal(string name) { throw new NotSupportedException(); }
            public string GetString(int i) { throw new NotSupportedException(); }
            public int GetValues(object[] values) { throw new NotSupportedException(); }
        }

        [Test]
        public void Materialize_CapsAtMaxRows_AndFlagsTruncated()
        {
            var set = SqlPaneState.Materialize(new FakeReader(1500), 1, 1000);
            Assert.AreEqual(1000, set.Rows.Count, "默认预算 1000 行即封顶（旧行为语义不变）");
            Assert.IsTrue(set.Truncated, "越限必须置 Truncated");
        }

        [Test]
        public void Materialize_LargeBudget_Holds1500()
        {
            var set = SqlPaneState.Materialize(new FakeReader(1500), 1, 20000);
            Assert.AreEqual(1500, set.Rows.Count, "目录大预算下 1500 行全量物化");
            Assert.IsFalse(set.Truncated);
        }

        [Test]
        public void Materialize_UnlimitedRows_KeepsEverything()
        {
            var set = SqlPaneState.Materialize(new FakeReader(1500), 1, SqlPaneState.UnlimitedRows);
            Assert.AreEqual(1500, set.Rows.Count, "面板手动执行不设行上限（用户裁定 2026-10-30）");
            Assert.AreEqual(1500, set.TotalRows);
            Assert.IsFalse(set.Truncated, "不截断");
        }

        // ── ②③ 端到端语义：目录 1500 张表，打前缀必达第 1000 位之后的表 ──

        [Test]
        public void Build_LateAlphabetTable_FindableByPrefix_InBigCatalog()
        {
            // 复刻用户实录形态：1500 张表灌入（旧默认预算下名字序第 1000 行之后整段截失）；
            // Build 先按前缀过滤再封顶 200——全量目录下打 t_bomm 必须命中目标表。
            var catalog = new List<CatalogObject>();
            for (int i = 0; i < 1500; i++)
                catalog.Add(new CatalogObject { Kind = "table", Schema = "dbo", Name = "t_" + i.ToString("D4") + "_x" });
            catalog.Add(new CatalogObject { Kind = "table", Schema = "dbo", Name = "t_bomm_goodsmst" });
            var ctx = SqlCompletionEngine.Classify("SELECT * FROM t_bomm", "SELECT * FROM t_bomm".Length);
            Assert.IsNotNull(ctx, "FROM 位前缀应进入表补全");
            var items = SqlCompletionEngine.Build(ctx, null, catalog, "DemoErp", null, null);
            Assert.IsTrue(items.Any(i => (i.InsertText ?? i.Title).IndexOf("t_bomm_goodsmst", StringComparison.OrdinalIgnoreCase) >= 0),
                "1500 表目录里打 t_bomm 前缀必须命中 t_bomm_goodsmst（旧 1000 行预算整段截失）");
        }

        [Test]
        public void CatalogMaxRows_IsLargeBudget()
        {
            Assert.GreaterOrEqual(SqlCatalogCache.CatalogMaxRows, 20000,
                "目录预算必须 ≥20000（护栏回归锁：防哪天被改回默认 1000）");
        }
    }
}
