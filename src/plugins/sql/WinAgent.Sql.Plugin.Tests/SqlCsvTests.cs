using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>S4（v4 §4.1）回归：CSV 转义矩阵（RFC 4180）/NULL 空串/截断注释/注入警示句 +
    /// 结果页右上浮动 CSV 按钮（STA）。</summary>
    [TestFixture]
    public class SqlCsvTests
    {
        [Test]
        public void EscapeMatrix()
        {
            Assert.AreEqual("abc", SqlCsv.Escape("abc"), "无特殊字符不包裹");
            Assert.AreEqual("\"a,b\"", SqlCsv.Escape("a,b"), "逗号→引号包裹");
            Assert.AreEqual("\"say \"\"hi\"\"\"", SqlCsv.Escape("say \"hi\""), "引号翻倍");
            Assert.AreEqual("\"line1\nline2\"", SqlCsv.Escape("line1\nline2"), "换行包裹");
            Assert.AreEqual("\"line1\r\nline2\"", SqlCsv.Escape("line1\r\nline2"), "CRLF 包裹");
            Assert.AreEqual("", SqlCsv.Escape(""));
        }

        [Test]
        public void Export_NullCellsEmpty_TruncationComment()
        {
            var set = new SqlResultSet
            {
                Columns = new List<string> { "a", "b" },
                Rows = new List<List<string>> { new List<string> { "1", "NULL" }, new List<string> { "x,y", null } },
                Truncated = true,
                TotalRows = 500,
            };
            var csv = SqlCsv.Export(set);
            var lines = csv.Split('\n').Where(l => l.Length > 0).ToList();
            Assert.AreEqual("a,b", lines[0]);
            Assert.AreEqual("1,", lines[1], "NULL→空");
            Assert.AreEqual("\"x,y\",", lines[2], "逗号转义+null→空");
            StringAssert.StartsWith("# truncated: 2 of 500 rows", lines[3], "截断注释（物化帽如实）");
        }

        [Test]
        public void InjectionWarning_Disclosed()
        {
            StringAssert.Contains("未做公式消毒", SqlCsv.InjectionWarning);
            StringAssert.Contains("Excel", SqlCsv.InjectionWarning);
        }
    }

    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]
    public class SqlCsvUiTests
    {
        [Test]
        public void ResultPage_HasFloatingCsvButton()
        {
            SqlTheme.Apply(false, null, null, null);
            var v = new SqlResultView();
            var set = new SqlResultSet { Columns = new List<string> { "a" }, Rows = new List<List<string>> { new List<string> { "1" } } };
            v.Show(new SqlBatchResult { Ok = true, Sets = new List<SqlResultSet> { set } }, "SELECT 1");
            var btn = FindByTooltip(v, "导出当前结果集为 CSV");
            Assert.IsNotNull(btn, "结果页右上浮动 CSV 按钮在场");
        }

        private static System.Windows.DependencyObject FindByTooltip(System.Windows.DependencyObject o, string tip)
        {
            var fe = o as System.Windows.FrameworkElement;
            if (fe != null)
            {
                var t = fe.ToolTip as string;
                if (t != null && t.Contains(tip)) return fe;
            }
            int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(o);
            for (int i = 0; i < n; i++)
            {
                var r = FindByTooltip(System.Windows.Media.VisualTreeHelper.GetChild(o, i), tip);
                if (r != null) return r;
            }
            return null;
        }
    }
}
