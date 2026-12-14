using NUnit.Framework;
using WinAgent.ChatWpf.UI;

namespace WinAgent.Tests
{
    /// <summary>
    /// SQL 工具卡正文渲染回归（2026-10-28 用户实录）：sql_query 执行失败时卡片显示
    /// "$ {"sql":"WITH base AS (\n SELECT …"}" —— 参数 JSON 压缩单行、换行成字面 \n 转义，
    /// 多行 T-SQL 完全不可读。用户裁定：卡片不显 JSON，显示原样格式化 SQL 代码 + 错误提示。
    /// 根因：sql_query/sql_execute 不在 ToolInvocationToCommandLine 的 CLI 翻译 switch 里，
    /// 落到"$ {压缩 JSON}"回落。本用例锁定：
    /// 1) sql_query/sql_execute 正文 = SQL 原文（保留换行/缩进，无 $ 前缀、无 JSON 括号/
    ///    双引号/字面 \n 转义），其余参数（timeoutSeconds/echo）不掺入；
    /// 2) ComposeToolBodyText 把 // ERROR: 结果行拼在 SQL 之后（同一正文框，可连续选中复制）；
    /// 3) sql_execute use_editor=true（无 sql 参数）给等效命令示意，仍不回落 JSON；
    ///    两参皆缺（缺参报错）正文只显结果；
    /// 4) 防回归：run_command 等 CLI 翻译照旧。
    /// </summary>
    [TestFixture]
    public class SqlToolCardRenderTests
    {
        // 用户实录语句迷你版：多行 + 前导空格缩进 + 单引号字面量 + 函数括号，足以锁定格式保持。
        private const string SampleSql =
            "WITH base AS (\n SELECT EmpNo, EmpName,\n CASE WHEN COALESCE(GO1, GO2) IS NOT NULL THEN 1 ELSE 0 END AS ifWork\n"
            + " FROM dbo.VKQ_EmployeeKQDayReport\n WHERE YYMMDD BETWEEN '2026-09-01' AND '2026-09-30'\n)\n"
            + "SELECT r.EmpNo, r.ifWork\nFROM base r";

        /// <summary>手工把 SQL 转成 JSON 参数文本（模型流式产出的就是这种形态：换行为字面 \n 转义）。</summary>
        private static string SqlArgsJson(string sql, string extra = null)
        {
            var escaped = sql.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r");
            return "{\"sql\":\"" + escaped + "\"" + (extra == null ? "" : "," + extra) + "}";
        }

        [Test]
        public void SqlQuery_ShowsFormattedSqlNotJson()
        {
            var args = SqlArgsJson(SampleSql, "\"timeoutSeconds\":120,\"echo\":false");
            var line = ChatMessageView.ToolInvocationToCommandLine("sql_query", args);

            Assert.That(line, Is.EqualTo(SampleSql), "正文应等于 SQL 原文（保留换行与缩进，尾空白收齐）");
            StringAssert.DoesNotStartWith("$", line, "SQL 是代码不是终端命令，不加 $ 提示符");
            StringAssert.DoesNotContain("\\n", line, "不得出现字面 \\n 转义（JSON 回落的病征）");
            StringAssert.DoesNotContain("{", line, "不得出现 JSON 括号");
            StringAssert.DoesNotContain("\"", line, "不得出现 JSON 字符串引号");
            StringAssert.DoesNotContain("timeoutSeconds", line, "次要参数不掺入正文");
            StringAssert.DoesNotContain("echo", line, "次要参数不掺入正文");
        }

        [Test]
        public void SqlExecute_SameFormattedBody()
        {
            var args = SqlArgsJson(SampleSql, "\"captureActualPlan\":true");
            var line = ChatMessageView.ToolInvocationToCommandLine("sql_execute", args);
            Assert.That(line, Is.EqualTo(SampleSql));
        }

        [Test]
        public void ComposeBody_ErrorResultAppendedAfterSql()
        {
            // 用户实录错误：// ERROR: SQL 错误 207 (行 3): 列名 'rightGO1' 无效。 | …
            var err = "// ERROR: SQL 错误 207 (行 3): 列名 'rightGO1' 无效。 | SQL 错误 207 (行 3): 列名 'rightOut' 无效。";
            var body = ChatMessageView.ComposeToolBodyText("sql_query", SqlArgsJson(SampleSql), err);

            Assert.That(body, Is.EqualTo(SampleSql + "\n" + err), "正文 = 格式化 SQL + 换行 + 错误提示");
        }

        [Test]
        public void SqlExecute_UseEditorWithoutSql_ShowsEquivalentCommand()
        {
            var line = ChatMessageView.ToolInvocationToCommandLine("sql_execute", "{\"use_editor\":true,\"echo\":true}");
            Assert.That(line, Is.EqualTo("$ sql_execute --use-editor"), "use_editor 无 sql 参数：给等效命令示意");
            StringAssert.DoesNotContain("{", line, "不回落参数 JSON");
        }

        [Test]
        public void SqlExecute_MissingBoth_ReturnsNullSoBodyShowsResultOnly()
        {
            // 缺参时工具结果本身是 "ERROR: missing required parameter 'sql'…" —— 正文只显结果。
            var args = "{\"echo\":true}";
            Assert.That(ChatMessageView.ToolInvocationToCommandLine("sql_execute", args), Is.Null);
            var body = ChatMessageView.ComposeToolBodyText("sql_execute", args, "ERROR: missing required parameter 'sql'.");
            Assert.That(body, Is.EqualTo("ERROR: missing required parameter 'sql'."));
        }

        [Test]
        public void RunCommand_StillTerminalStyle()
        {
            var line = ChatMessageView.ToolInvocationToCommandLine("run_command", "{\"command\":\"git status\"}");
            Assert.That(line, Is.EqualTo("$ git status"), "CLI 翻译防回归：命令类照旧 $ 前缀");
        }
    }
}
