using System.Collections.Generic;

namespace WinAgent.Core.Services
{
    /// <summary>
    /// 字符串列表的游程压缩（RLE）——describe_sheet 宽表优化 P2（2026-09-13）。
    ///
    /// 背景（生产实锤 conv1940）：防羽布计划 2954 列被区域探测切成 9 个 area，每个 area
    /// 全量枚举 headers/columnTypes，紧凑 JSON 达 13.4 万字符——其中大量是连续重复值
    /// （空串表头占整列块、同类型列成片）。压缩形态把连续相同值合并为 [值,重复数] 对，
    /// 如 ["",620],["型号",1]]；配套图例说明由调用方附加（DescribeSheet 的
    /// _formatNote 字段）。
    ///
    /// 触发条件（两条都满足才换形态，避免给正常小表引入异形结构）：
    ///   1. 元素数 ≥ MinElements（32）——小列表不值当；
    ///   2. 游程数×2 &lt; 元素数——每游程占 [值,次数] 两个槽，收益不过半不换。
    /// 不满足时原样返回传入实例（ReferenceEquals 可判），调用方据此决定是否附图例。
    /// </summary>
    public static class ListRle
    {
        public const int MinElements = 32;

        /// <summary>
        /// 压缩列表：满足条件返回 [值,重复数] 对的 List&lt;object[]&gt;，
        /// 否则原样返回 values（同一实例）。值与次数成对：[["",620],["型号",1]]。
        /// null 安全：传入 null 返回 null。
        /// </summary>
        public static object Encode(List<string> values)
        {
            if (values == null || values.Count < MinElements) return values;

            var runs = new List<object[]>();
            string prev = null;
            int count = 0;
            foreach (var v in values)
            {
                if (count == 0)
                {
                    prev = v;
                    count = 1;
                }
                else if (v == prev)
                {
                    count++;
                }
                else
                {
                    runs.Add(new object[] { prev, count });
                    prev = v;
                    count = 1;
                }
            }
            if (count > 0) runs.Add(new object[] { prev, count });

            // 收益判定：游程对（2 槽/游程）必须比原数组元素少一半以上才值得换形态。
            if (runs.Count * 2 >= values.Count) return values;
            return runs;
        }
    }
}
