using System.Collections.Generic;
using System.IO;
using NUnit.Framework;

namespace WinAgent.Tests
{
    /// <summary>
    /// 分栏模式与各模式栏宽比例的配置持久化（2026-11-04 用户需求：选了分栏模式并调整栏宽，
    /// 关闭程序后下次打开仍按该模式与比例）。UI 侧回放/落盘链路由 --layoutpersistprobe 覆盖，
    /// 这里钉 config.json 字段的读写契约（含旧配置无这些键的兼容）。
    /// </summary>
    [TestFixture]
    public class LayoutPersistenceTests
    {
        private string NewTempPath()
            => Path.Combine(Path.GetTempPath(), "winagent-layouttest-" + System.Guid.NewGuid().ToString("N") + ".json");

        [Test]
        public void LayoutModeAndWidthRatios_RoundTripThroughConfigFile()
        {
            var path = NewTempPath();
            try
            {
                var cfg = HarnessConfig.Load(path);
                cfg.LayoutMode = "011";
                cfg.LayoutWidths = new Dictionary<string, HarnessConfig.LayoutWidthMemory>
                {
                    ["111"] = new HarnessConfig.LayoutWidthMemory { SidebarRatio = 0.2712, DocRatio = 0.5254 },
                    ["011"] = new HarnessConfig.LayoutWidthMemory { DocRatio = 0.3938 }
                };
                cfg.Save();

                var loaded = HarnessConfig.Load(path);
                Assert.AreEqual("011", loaded.LayoutMode, "分栏模式跨文件读写");
                Assert.IsNotNull(loaded.LayoutWidths, "宽度记忆表跨文件读写");
                Assert.AreEqual(0.2712, loaded.LayoutWidths["111"].SidebarRatio.Value, 1e-9, "三栏侧栏比例");
                Assert.AreEqual(0.5254, loaded.LayoutWidths["111"].DocRatio.Value, 1e-9, "三栏文档比例");
                Assert.AreEqual(0.3938, loaded.LayoutWidths["011"].DocRatio.Value, 1e-9, "中+右文档比例");
                Assert.IsNull(loaded.LayoutWidths["011"].SidebarRatio, "没调过的维度保持 null（还原时走默认）");
            }
            finally { try { File.Delete(path); } catch { } }
        }

        [Test]
        public void LegacyConfigWithoutLayoutKeys_LoadsWithNulls()
        {
            var path = NewTempPath();
            try
            {
                File.WriteAllText(path, "{}");
                var cfg = HarnessConfig.Load(path);
                Assert.IsNull(cfg.LayoutMode, "旧配置无 LayoutMode=不恢复布局（按默认三栏启动）");
                Assert.IsNull(cfg.LayoutWidths, "旧配置无 LayoutWidths=无宽度记忆");
            }
            finally { try { File.Delete(path); } catch { } }
        }
    }
}
