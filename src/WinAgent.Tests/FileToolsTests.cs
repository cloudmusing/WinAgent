using System;
using System.IO;
using System.Text.Json;
using NUnit.Framework;
using WinAgent.Core.Agent;

namespace WinAgent.Tests
{
    /// <summary>
    /// 文件工具行为回归（2026-10-28 批，会话实录工具层审计结论）：
    /// R1 read lineNumbers——SQL/编译错误行号定位场景（实录里模型被迫 python -c 打行号），行号前缀右对齐+Tab，默认关；
    /// R2 write 新文件 BOM——默认无 BOM（实录两起：.cmd 首行 @echo off 被吃、拼接文件 \ufeff 混入 GBK 控制台崩），
    ///    utf-8-bom 显式索要才有；已有 BOM 文件覆写保序不动。
    /// 夹具树在 Path.GetTempPath() 下建；SessionWorkingRoot 注入 AsyncLocal 让写围栏放行。
    /// </summary>
    [TestFixture]
    public class FileToolsTests
    {
        private string _root;

        [SetUp]
        public void CreateFixtureTree()
        {
            _root = Path.Combine(Path.GetTempPath(), "winagenttests-filetools-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(_root);
            ToolExecutionContext.SessionWorkingRoot = _root;
        }

        [TearDown]
        public void Cleanup()
        {
            ToolExecutionContext.SessionWorkingRoot = null;
            try { Directory.Delete(_root, true); } catch { }
        }

        private static JsonElement J(string toolOutput) => JsonDocument.Parse(toolOutput).RootElement;

        private static bool HasUtf8Bom(string path)
        {
            var b = File.ReadAllBytes(path);
            return b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF;
        }

        // ── R1：read lineNumbers ─────────────────────────────────────

        [Test]
        public void Read_LineNumbers_PrefixesEachLine()
        {
            var p = Path.Combine(_root, "a.txt");
            File.WriteAllText(p, "alpha\nbeta\ngamma");
            var j = J(CodeTools.ReadFile(p, 1, 1500, lineNumbers: true));
            var content = j.GetProperty("content").GetString();
            // totalLines=3 → 位宽=max(2,1)=2，行号右对齐补空格（cat -n 风格）
            Assert.AreEqual(" 1\talpha\n 2\tbeta\n 3\tgamma", content);
            Assert.AreEqual(3, j.GetProperty("totalLines").GetInt32());
            Assert.AreEqual(1, j.GetProperty("startLine").GetInt32());
        }

        [Test]
        public void Read_LineNumbers_OffByDefault_AndPagedNumbering()
        {
            var p = Path.Combine(_root, "b.txt");
            File.WriteAllText(p, "one\ntwo\nthree\nfour\nfive");
            var plain = J(CodeTools.ReadFile(p, 1, 1500)).GetProperty("content").GetString();
            Assert.AreEqual("one\ntwo\nthree\nfour\nfive", plain, "默认不带行号（防行号被抄进 edit old_string）");
            // 分页读取（offset=3）行号应从 3 起——错误行号定位的常见形态
            var j = J(CodeTools.ReadFile(p, 3, 2, lineNumbers: true));
            var content = j.GetProperty("content").GetString();
            Assert.AreEqual(" 3\tthree\n 4\tfour", content, "分页行号=绝对行号，位宽随 totalLines");
        }

        // ── R2：write BOM ────────────────────────────────────────────

        [Test]
        public void Write_NewFile_DefaultUtf8_NoBom()
        {
            var p = Path.Combine(_root, "new_default.txt");
            var j = J(CodeTools.WriteFile(p, "hello"));
            Assert.AreEqual(p, j.GetProperty("path").GetString());
            Assert.IsFalse(HasUtf8Bom(p), "新文件默认 UTF-8 无 BOM（2026-10-28 修复）");
            Assert.AreEqual("hello", File.ReadAllText(p));
        }

        [Test]
        public void Write_NewFile_Utf8Bom_OptIn()
        {
            var p = Path.Combine(_root, "new_bom.txt");
            CodeTools.WriteFile(p, "hello", encoding: "utf-8-bom");
            Assert.IsTrue(HasUtf8Bom(p), "显式 utf-8-bom 才落 BOM");
        }

        [Test]
        public void Write_ExistingBomFile_Overwrite_PreservesBom()
        {
            var p = Path.Combine(_root, "keep_bom.txt");
            File.WriteAllText(p, "old", new System.Text.UTF8Encoding(true));
            CodeTools.WriteFile(p, "new content");
            Assert.IsTrue(HasUtf8Bom(p), "已有 BOM 文件覆写保持原编码（保序逻辑不动）");
            Assert.AreEqual("new content", File.ReadAllText(p));
        }
    }
}
