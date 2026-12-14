using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 悬停模型（F3，2026-11-07）：词命中 → 表/列/别名/过程/变量/lint 卡片；纯函数无 UI。
    /// 卡片正文以 "标签 : 值" 行呈现（弹窗按首标签弱化）。
    /// </summary>
    [TestFixture]
    public class SqlHoverModelTests
    {
        private static readonly List<CatalogObject> Catalog = new List<CatalogObject>
        {
            new CatalogObject { Kind = "table", Schema = "dbo", Name = "Employees" },
            new CatalogObject { Kind = "table", Schema = "dbo", Name = "Orders" },
            new CatalogObject { Kind = "proc", Schema = "dbo", Name = "usp_demo" },
        };

        private static readonly List<SqlColumnMeta> EmpCols = new List<SqlColumnMeta>
        {
            new SqlColumnMeta
            {
                Name = "EmpNo", Type = "varchar(10)", Null = "NOT NULL", Pk = true,
                Remarks = "工号",
            },
            new SqlColumnMeta { Name = "EmpName", Type = "nvarchar(50)", Null = "NULL" },
            new SqlColumnMeta { Name = "RowVer", Type = "timestamp", Computed = true },
            new SqlColumnMeta { Name = "DeptCode", Type = "int", Default = "((0))", Identity = true },
        };

        private static List<SqlColumnMeta> Metas(string db, string schema, string table)
        {
            return string.Equals(table, "Employees", StringComparison.OrdinalIgnoreCase) ? EmpCols : null;
        }

        private static List<string> Cols(string db, string schema, string table)
        {
            var m = Metas(db, schema, table);
            if (m == null) return null;
            var list = new List<string>();
            foreach (var c in m) list.Add(c.Name);
            return list;
        }

        private static SqlHoverCard Build(string sql, int offset, List<CatalogObject> catalog = null,
            Func<string, string, string, List<string>> columns = null,
            Func<string, string, string, List<SqlColumnMeta>> metas = null,
            Func<string, string, string, List<SqlParameterMeta>> parameters = null,
            List<SqlForeignKeyMeta> fks = null,
            List<SqlLintFinding> lint = null)
        {
            var scope = SqlScopeAnalyzer.Analyze(sql, Math.Max(0, Math.Min(offset, sql.Length)));
            return SqlHoverModel.Build(sql, offset, scope, "MyDb", catalog ?? Catalog,
                columns ?? Cols, metas ?? Metas, parameters, fks, lint);
        }

        [Test]
        public void Column_Qualified_ShowsTypeNullPkRemarks()
        {
            var sql = "SELECT e.EmpNo FROM dbo.Employees e";
            int at = sql.IndexOf("EmpNo", StringComparison.Ordinal) + 2;
            var card = Build(sql, at);
            Assert.IsNotNull(card);
            Assert.AreEqual("column", card.Kind);
            Assert.AreEqual("EmpNo", card.Title);
            Assert.AreEqual("列 · dbo.Employees", card.Subtitle);
            CollectionAssert.Contains(card.Lines, "类型 : varchar(10)");
            CollectionAssert.Contains(card.Lines, "可空 : NOT NULL");
            CollectionAssert.Contains(card.Lines, "主键");
            CollectionAssert.Contains(card.Lines, "说明 : 工号");
            Assert.AreEqual(sql.IndexOf("EmpNo", StringComparison.Ordinal), card.Start, "命中词区间起点（弹窗锚定用）");
            Assert.AreEqual(sql.IndexOf("EmpNo", StringComparison.Ordinal) + 5, card.End);
        }

        [Test]
        public void Column_ComputedAndIdentity_FlagsShown()
        {
            var sql = "SELECT o.DeptCode, o.RowVer FROM dbo.Employees o";
            var a = Build(sql, sql.IndexOf("DeptCode", StringComparison.Ordinal) + 1);
            CollectionAssert.Contains(a.Lines, "默认 : (0)", "默认值剥外壳（((0)) → (0)）");
            CollectionAssert.Contains(a.Lines, "IDENTITY 自增列");
            var b = Build(sql, sql.IndexOf("RowVer", StringComparison.Ordinal) + 1);
            CollectionAssert.Contains(b.Lines, "计算列");
        }

        [Test]
        public void Table_BareName_ShowsColumnsPkAndForeignKeys()
        {
            var sql = "SELECT * FROM dbo.Orders";
            var fks = new List<SqlForeignKeyMeta>
            {
                new SqlForeignKeyMeta
                {
                    Name = "FK_Orders_Customers", Schema = "dbo", Table = "Orders",
                    RefSchema = "dbo", RefTable = "Customers",
                    Pairs = { new SqlForeignKeyPair { Column = "CustomerId", RefColumn = "Id" } },
                },
                new SqlForeignKeyMeta
                {
                    Name = "FK_Orders_Employees", Schema = "dbo", Table = "Orders",
                    RefSchema = "dbo", RefTable = "Employees",
                    Pairs = { new SqlForeignKeyPair { Column = "EmpNo", RefColumn = "EmpNo" } },
                },
                new SqlForeignKeyMeta   // 无关外键（另一张表）不得入卡
                {
                    Name = "FK_Employees_Dept", Schema = "dbo", Table = "Employees",
                    RefSchema = "dbo", RefTable = "Dept",
                },
            };
            var cols = new List<SqlColumnMeta> { new SqlColumnMeta { Name = "OrderId", Pk = true } };
            var card = Build(sql, sql.IndexOf("Orders", StringComparison.Ordinal) + 1,
                columns: (d, s, t) => string.Equals(t, "Orders", StringComparison.OrdinalIgnoreCase)
                    ? new List<string> { "OrderId", "CustomerId" } : null,
                metas: (d, s, t) => string.Equals(t, "Orders", StringComparison.OrdinalIgnoreCase) ? cols : null,
                fks: fks);
            Assert.IsNotNull(card);
            Assert.AreEqual("table", card.Kind);
            Assert.AreEqual("dbo.Orders", card.Title);
            Assert.AreEqual("表", card.Subtitle);
            CollectionAssert.Contains(card.Lines, "列数 : 2");
            CollectionAssert.Contains(card.Lines, "主键 : OrderId");
            CollectionAssert.Contains(card.Lines, "列（2） :");
            CollectionAssert.Contains(card.Lines, "  OrderId  PK", "列清单合并元数据标记");
            CollectionAssert.Contains(card.Lines, "  CustomerId", "仅名字缓存也列出");
            CollectionAssert.Contains(card.Lines, "外键 : 2 个");
            CollectionAssert.Contains(card.Lines, "  FK_Orders_Customers → dbo.Customers");
            CollectionAssert.Contains(card.Lines, "  FK_Orders_Employees → dbo.Employees");
            Assert.AreEqual("MyDb", card.Db, "行数估算/预取定位");
            Assert.AreEqual("dbo", card.Schema);
            Assert.AreEqual("Orders", card.Table);
            Assert.AreEqual("table", card.ObjectKind);
        }

        [Test]
        public void Table_ColumnList_ShowsTypesFlagsAndRemarks()
        {
            var sql = "SELECT * FROM dbo.Employees";
            var card = Build(sql, sql.IndexOf("Employees", StringComparison.Ordinal) + 2);
            Assert.IsNotNull(card);
            CollectionAssert.Contains(card.Lines, "列（4） :");
            CollectionAssert.Contains(card.Lines, "  EmpNo  varchar(10)  PK  — 工号");
            CollectionAssert.Contains(card.Lines, "  EmpName  nvarchar(50)");
            CollectionAssert.Contains(card.Lines, "  RowVer  timestamp  计算列");
            CollectionAssert.Contains(card.Lines, "  DeptCode  int  IDENTITY");
            int header = card.Lines.IndexOf("列（4） :");
            Assert.AreEqual("  EmpNo  varchar(10)  PK  — 工号", card.Lines[header + 1], "列序按元数据顺序");
        }

        [Test]
        public void Table_HugeColumnList_CappedWithRemainder()
        {
            var metas = new List<SqlColumnMeta>();
            for (int i = 1; i <= 90; i++) metas.Add(new SqlColumnMeta { Name = "C" + i, Type = "int" });
            var sql = "SELECT * FROM dbo.Employees";
            var card = Build(sql, sql.IndexOf("Employees", StringComparison.Ordinal) + 2,
                columns: (d, s, t) => null, metas: (d, s, t) => metas);
            CollectionAssert.Contains(card.Lines, "列（90） :");
            CollectionAssert.Contains(card.Lines, "  … 其余 10 列未列出（共 90 列）");
            Assert.AreEqual(SqlHoverModel.MaxColumnListLines,
                card.Lines.FindAll(l => l.StartsWith("  C", StringComparison.Ordinal)).Count, "列行数封顶");
        }

        [Test]
        public void Table_NoMetadata_NoColumnSection()
        {
            var sql = "SELECT * FROM dbo.Employees";
            var card = Build(sql, sql.IndexOf("Employees", StringComparison.Ordinal) + 2,
                columns: (d, s, t) => null, metas: (d, s, t) => null);
            Assert.IsNotNull(card);
            Assert.IsFalse(card.Lines.Exists(l => l.StartsWith("列（", StringComparison.Ordinal)),
                "元数据未就绪不写空列段（预取回填后整卡重绘）");
        }

        [Test]
        public void Alias_ShowsAliasToTable()
        {
            var sql = "SELECT * FROM dbo.Employees e";
            var card = Build(sql, sql.LastIndexOf('e'));
            Assert.IsNotNull(card);
            Assert.AreEqual("alias", card.Kind);
            Assert.AreEqual("e → dbo.Employees", card.Title);
            Assert.AreEqual("表别名", card.Subtitle);
            CollectionAssert.Contains(card.Lines, "列数 : 4");
            CollectionAssert.Contains(card.Lines, "  EmpNo  varchar(10)  PK  — 工号", "别名卡同样列清单");
            Assert.AreEqual("Employees", card.Table, "预取定位");
        }

        [Test]
        public void ColumnCard_CarriesSourceTableForPrefetch()
        {
            var sql = "SELECT e.EmpNo FROM dbo.Employees e";
            var card = Build(sql, sql.IndexOf("EmpNo", StringComparison.Ordinal) + 1);
            Assert.AreEqual("MyDb", card.Db);
            Assert.AreEqual("dbo", card.Schema);
            Assert.AreEqual("Employees", card.Table);
            Assert.AreEqual("table", card.ObjectKind);
        }

        [Test]
        public void DerivedColumnCard_NoPrefetchTarget()
        {
            var sql = "SELECT v.x FROM (SELECT EmpNo AS x FROM dbo.Employees) v";
            int at = sql.IndexOf("v.x", StringComparison.Ordinal) + 2;
            var card = Build(sql, at);
            Assert.IsNotNull(card);
            Assert.AreEqual("column", card.Kind);
            Assert.IsNull(card.Table, "派生表列无库表可预取");
        }

        [Test]
        public void Proc_ShowsParameterLinesAndReturnType()
        {
            var sql = "EXEC dbo.usp_demo";
            var pars = new List<SqlParameterMeta>
            {
                new SqlParameterMeta { Name = "@id", Type = "int" },
                new SqlParameterMeta { Name = "@name", Type = "nvarchar(50)", Out = "OUT" },
                new SqlParameterMeta { IsReturn = true, Type = "int" },
            };
            var card = Build(sql, sql.IndexOf("usp_demo", StringComparison.Ordinal) + 2,
                columns: (d, s, t) => null, metas: (d, s, t) => null,
                parameters: (d, s, n) => pars);
            Assert.IsNotNull(card);
            Assert.AreEqual("table", card.Kind, "过程卡沿用对象卡（副标题区分种类）");
            Assert.AreEqual("dbo.usp_demo", card.Title);
            Assert.AreEqual("存储过程", card.Subtitle);
            Assert.AreEqual("proc", card.ObjectKind, "预取参数按对象种类判定");
            CollectionAssert.Contains(card.Lines, "参数（2） :");
            CollectionAssert.Contains(card.Lines, "  @id  int");
            CollectionAssert.Contains(card.Lines, "  @name  nvarchar(50)  OUT");
            CollectionAssert.Contains(card.Lines, "返回 : int");
            Assert.IsFalse(card.Lines.Exists(l => l.StartsWith("列", StringComparison.Ordinal)),
                "过程不写列表段");
        }

        [Test]
        public void Proc_ZeroParameters_ShowsNone()
        {
            var sql = "EXEC dbo.usp_demo";
            var card = Build(sql, sql.IndexOf("usp_demo", StringComparison.Ordinal) + 2,
                columns: (d, s, t) => null, metas: (d, s, t) => null,
                parameters: (d, s, n) => new List<SqlParameterMeta>());
            CollectionAssert.Contains(card.Lines, "参数（0） :");
            CollectionAssert.Contains(card.Lines, "  （无）");
        }

        /// <summary>2026-11-08 排版重做：正文行带结构化语义（字段/分区/列徽章/外键箭头），
        /// 弹窗据此对齐排版；Lines 仍与 Rows 同序同数（测试/探针口径不变）。</summary>
        [Test]
        public void RichRows_TableFieldsSectionColumnsForeignKeys()
        {
            var sql = "SELECT * FROM dbo.Orders";
            var fks = new List<SqlForeignKeyMeta>
            {
                new SqlForeignKeyMeta
                {
                    Name = "FK_Orders_Employees", Schema = "dbo", Table = "Orders",
                    RefSchema = "dbo", RefTable = "Employees",
                    Pairs = { new SqlForeignKeyPair { Column = "EmpNo", RefColumn = "EmpNo" } },
                },
            };
            var metas = new List<SqlColumnMeta>
            {
                new SqlColumnMeta { Name = "OrderId", Type = "int", Pk = true },
                new SqlColumnMeta { Name = "EmpNo", Type = "int" },
            };
            var card = Build(sql, sql.IndexOf("Orders", StringComparison.Ordinal) + 1,
                columns: (d, s, t) => new List<string> { "OrderId", "EmpNo" },
                metas: (d, s, t) => metas, fks: fks);
            Assert.AreEqual(card.Lines.Count, card.Rows.Count, "结构化行与纯文本行同序同数");
            Assert.IsTrue(card.Rows.Exists(r => r.Kind == SqlHoverRowKind.Field && r.Label == "列数" && r.Value == "2"));
            Assert.IsTrue(card.Rows.Exists(r => r.Kind == SqlHoverRowKind.Field && r.Label == "主键" && r.Value == "OrderId"));
            Assert.IsTrue(card.Rows.Exists(r => r.Kind == SqlHoverRowKind.Section && r.Label == "列（2）"));
            var col = card.Rows.Find(r => r.Kind == SqlHoverRowKind.Column && r.Name == "OrderId");
            Assert.IsNotNull(col);
            Assert.AreEqual("int", col.Type);
            CollectionAssert.AreEqual(new[] { "PK" }, col.Badges, "列行徽章独立成组");
            var fk = card.Rows.Find(r => r.Kind == SqlHoverRowKind.ForeignKey);
            Assert.IsNotNull(fk);
            Assert.AreEqual("FK_Orders_Employees", fk.Name);
            Assert.AreEqual("→", fk.Arrow);
            Assert.AreEqual("dbo.Employees", fk.Value);
        }

        [Test]
        public void RichRows_ProcParameterOutBadgeAndReturnField()
        {
            var sql = "EXEC dbo.usp_demo";
            var pars = new List<SqlParameterMeta>
            {
                new SqlParameterMeta { Name = "@id", Type = "int" },
                new SqlParameterMeta { Name = "@name", Type = "nvarchar(50)", Out = "OUT" },
                new SqlParameterMeta { IsReturn = true, Type = "int" },
            };
            var card = Build(sql, sql.IndexOf("usp_demo", StringComparison.Ordinal) + 2,
                columns: (d, s, t) => null, metas: (d, s, t) => null,
                parameters: (d, s, n) => pars);
            var outRow = card.Rows.Find(r => r.Name == "@name");
            Assert.IsNotNull(outRow);
            Assert.AreEqual(SqlHoverRowKind.Column, outRow.Kind);
            CollectionAssert.AreEqual(new[] { "OUT" }, outRow.Badges, "OUT 走徽章而不是拼进类型");
            Assert.IsTrue(card.Rows.Exists(r => r.Kind == SqlHoverRowKind.Field && r.Label == "返回" && r.Value == "int"));
            Assert.IsTrue(card.Rows.Exists(r => r.Kind == SqlHoverRowKind.Section && r.Label == "参数（2）"));
        }

        [Test]
        public void Variable_ScansDeclareType()
        {
            var sql = "DECLARE @cnt int;\nSELECT @cnt";
            int at = sql.LastIndexOf("@cnt", StringComparison.Ordinal) + 2;
            var card = Build(sql, at);
            Assert.IsNotNull(card);
            Assert.AreEqual("var", card.Kind);
            Assert.AreEqual("@cnt", card.Title);
            Assert.AreEqual("变量", card.Subtitle);
            CollectionAssert.Contains(card.Lines, "DECLARE @cnt int");
        }

        [Test]
        public void InsideStringOrComment_NoCard()
        {
            Assert.IsNull(Build("SELECT 'EmpNo' FROM dbo.Employees", 9), "字符串内不产卡片");
            Assert.IsNull(Build("SELECT 1 -- EmpNo\nFROM dbo.Employees", 12), "行注释内不产卡片");
        }

        [Test]
        public void LintFinding_TakesPriority()
        {
            var sql = "SELECT * FROM dbo.Employees";
            var lint = new List<SqlLintFinding>
            {
                new SqlLintFinding
                {
                    RuleId = "SP001", Severity = SqlLintSeverity.Warning,
                    Message = "避免 SELECT *，建议列出所需列", Start = 7, Length = 1,
                    HasFix = true, FixTitle = "展开列清单",
                },
            };
            var card = Build(sql, 7, lint: lint);
            Assert.IsNotNull(card);
            Assert.AreEqual("lint", card.Kind);
            Assert.AreEqual("检查 · SP001", card.Title);
            Assert.AreEqual("警告", card.Subtitle);
            CollectionAssert.Contains(card.Lines, "避免 SELECT *，建议列出所需列");
            CollectionAssert.Contains(card.Lines, "Alt+Enter 快速修复");
        }

        [Test]
        public void SingleTableScope_BareColumn_Resolves()
        {
            var sql = "SELECT EmpName FROM dbo.Employees";
            var card = Build(sql, sql.IndexOf("EmpName", StringComparison.Ordinal) + 2);
            Assert.IsNotNull(card);
            Assert.AreEqual("column", card.Kind);
            Assert.AreEqual("EmpName", card.Title);
        }

        [Test]
        public void UnknownWord_NoCard()
        {
            Assert.IsNull(Build("SELECT zzz FROM dbo.Employees", 8));
        }

        [Test]
        public void NoConnection_OnlyVarCardWorks()
        {
            const string sql = "SELECT EmpNo FROM dbo.Employees";
            var scope = SqlScopeAnalyzer.Analyze(sql, 8);
            Assert.IsNull(SqlHoverModel.Build(sql, 8, scope, null, Catalog, Cols, Metas), "未连接不产表/列卡");
            const string decl = "DECLARE @n int\nSELECT @n";
            var s2 = SqlScopeAnalyzer.Analyze(decl, decl.Length - 1);
            Assert.IsNotNull(SqlHoverModel.Build(decl, decl.Length - 1, s2, null, null),
                "变量卡不依赖连接（同脚本 DECLARE 扫描）");
        }
    }
}
