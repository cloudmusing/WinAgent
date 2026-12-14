using System;
using System.Data;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using NUnit.Framework;
using SW = System.Windows;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 无名列结果渲染回归（2026-10-25 用户实录：SELECT COUNT(*) 无 AS 别名时结果区显示不
    /// 正确）——物化层把空列名改名"(无列名)"，DataGridTextColumn 绑定路径 "["+列名+"]"
    /// 含括号/中文等特殊字符时 WPF PropertyPath 解析失败 → 单元格全空。修法=绑定整行
    /// DataRowView + 转换器按列名取值（绕开 PropertyPath 语法，任意列名通吃）。
    /// </summary>
    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]
    public class SqlUnnamedColumnTests
    {
        private static SqlBatchResult UnnamedSet()
        {
            return new SqlBatchResult
            {
                Ok = true,
                Sets = { new SqlResultSet { Columns = { "", "cnt" }, Rows = { new System.Collections.Generic.List<string> { "42", "7" } } } },
            };
        }

        [Test]
        public void UnnamedColumn_CellsBind()
        {
            // 物化层同款改名：空列名 → (无列名)
            var res = UnnamedSet();
            var set = res.Sets[0];
            for (int i = 0; i < set.Columns.Count; i++)
                if (string.IsNullOrEmpty(set.Columns[i])) set.Columns[i] = "(无列名)";
            var grid = SqlResultView.BuildGrid(set);
            Assert.AreEqual(2, grid.Columns.Count, "两列（无名列+有名列）");
            // 2026-10-30 起网格 ItemsSource=ListCollectionView(DataRowView)（列过滤需要 Filter 委托，
            // DataView.RowFilter 吃不了含 ] 的列名）——表仍从首行 DataRowView 反取
            var dt = ((DataRowView)grid.Items[0]).Row.Table;
            var view = dt.DefaultView;
            // 逐列评估绑定（TextBlock 挂 DataRowView 上下文，强制布局后读值）
            for (int c = 0; c < 2; c++)
            {
                var col = (DataGridTextColumn)grid.Columns[c];
                var b = col.Binding as Binding;
                Assert.IsNotNull(b, "列必须是 Binding 绑定");
                var tb = new TextBlock();
                BindingOperations.SetBinding(tb, TextBlock.TextProperty, b);
                tb.DataContext = view[0];
                tb.Measure(new SW.Size(300, 50));
                tb.Arrange(new SW.Rect(0, 0, 300, 50));
                tb.UpdateLayout();
                Assert.AreEqual(view[0][c].ToString(), tb.Text,
                    "第 " + c + " 列（" + dt.Columns[c].ColumnName + "）绑定必须评估出单元格值——含特殊字符列名路径解析失败即空串");
            }
            Assert.AreEqual("42", view[0]["(无列名)"], "无名列数据行可按名取值");
        }
    }
}
