using System;
using System.Linq;
using NUnit.Framework;
using WinAgent.Core.Tools;

namespace WinAgent.Tests
{
    /// <summary>
    /// 工具名对齐主流 harness 词根回归（2026-10-09 命名对齐批）。
    /// 设计：canonical 恒为旧注册名（权限/显示/落库零语义变化），请求清单按正名展示
    /// （ToolSchemaGenerator → ProviderVisibleName），调用侧经 CanonicalizeToolName
    /// （RunToolCall 执行入口，消息层不改写——Anthropic 校验 tool_use 名须在清单内）。
    /// 五家对比：Claude Code/ZCode(Grep/Glob/Read)、opencode/pi(grep/glob/read)——
    /// fs_ 前缀是唯一异类命名，conv 229 的 grep_placeholder 幻觉根因。
    /// </summary>
    [TestFixture]
    public class ToolNameAlignmentTests
    {
        // ── CanonicalizeToolName:调用名 → 注册名 ──────────────────────

        [TestCase("grep", "grep")]      // 正名恒等(注册名)
        [TestCase("read", "read")]
        [TestCase("ls", "ls")]
        [TestCase("fs_grep", "grep")]   // 旧名软退役:canonical 到注册名后照常执行
        [TestCase("fs_read_file", "read")]
        [TestCase("fs_list_dir", "ls")]
        [TestCase("cat", "read")]       // 隐式别名(不进清单,只接幻觉,无提示)
        [TestCase("find", "glob")]
        public void Canonicalize_PrimaryAndImplicitAliases(string input, string expected)
        {
            Assert.AreEqual(expected, ToolDispatcher.CanonicalizeToolName(input));
        }

        [TestCase("run_command")]
        [TestCase("os_sysinfo")]
        [TestCase("grep_placeholder")] // 未注册幻觉名原样 → 存在性关卡按 R4 引导
        [TestCase("fs_nonsense")]      // 未注册的 fs_ 前缀名不映射(仅八件套在册)
        [TestCase("")]
        [TestCase(null)]
        public void Canonicalize_UnknownOrLegacyNames_Unchanged(string input)
        {
            Assert.AreEqual(input, ToolDispatcher.CanonicalizeToolName(input));
        }

        // ── ProviderVisibleName:注册名 → 清单展示名 ───────────────────

        // ── 执行链闭合:canonical 后的名字必须真实注册(权限/执行可达)────

        [Test]
        public void CanonicalizedNames_AreRegisteredAndHaveAttributes()
        {
            foreach (var alias in new[] { "grep", "read", "write", "edit", "glob", "ls", "mkdir", "delete", "cat", "find",
                                          "fs_grep", "fs_read_file", "fs_list_dir", "fs_mkdir" })
            {
                var canon = ToolDispatcher.CanonicalizeToolName(alias);
                Assert.IsNotNull(ToolDispatcher.GetAttribute(canon), $"{alias} -> {canon} must be registered");
            }
        }

        // ── 引导清单(R4)与请求清单:正名替换五件套,隐式别名不进 ───────

        [Test]
        public void RegisteredToolNames_UsesPrimaryNames_ForFiveCoreTools()
        {
            var names = ToolDispatcher.RegisteredToolNames();
            foreach (var primary in new[] { "read", "write", "edit", "grep", "glob", "ls", "mkdir", "delete" })
                CollectionAssert.Contains(names, primary);
            foreach (var legacy in new[] { "fs_grep", "fs_read_file", "fs_write_file", "fs_edit_file", "fs_glob", "fs_list_dir", "fs_mkdir", "fs_delete" })
                CollectionAssert.DoesNotContain(names, legacy);
            // 隐式别名不进引导清单
            foreach (var implicitAlias in new[] { "cat", "find" })
                CollectionAssert.DoesNotContain(names, implicitAlias);
            // 未对齐工具不受影响
            CollectionAssert.Contains(names, "run_command");
        }

        [Test]
        public void BuildTools_RequestSchema_UsesPrimaryNames()
        {
            var tools = ToolSchemaGenerator.BuildTools();
            var names = tools.Select(t => t.Function.Name).ToList();
            foreach (var primary in new[] { "read", "write", "edit", "grep", "glob", "ls" })
                CollectionAssert.Contains(names, primary);
            foreach (var legacy in new[] { "fs_grep", "fs_read_file", "fs_write_file", "fs_edit_file", "fs_glob", "fs_list_dir", "fs_mkdir", "fs_delete" })
                CollectionAssert.DoesNotContain(names, legacy);
            // 其余工具原样
            CollectionAssert.Contains(names, "run_command");
        }

        // ── 第二批:参数名对齐(pattern/path)+ 旧参数名解析兼容 ──────────

        [Test]
        public void BuildTools_GrepSchema_UsesPatternAndPathParams()
        {
            var grep = ToolSchemaGenerator.BuildTools().First(t => t.Function.Name == "grep");
            var json = System.Text.Json.JsonSerializer.Serialize(grep.Function.Parameters);
            StringAssert.Contains("\"pattern\"", json);
            StringAssert.Contains("\"path\"", json);
            StringAssert.DoesNotContain("\"query\"", json);
            StringAssert.DoesNotContain("\"rootPath\"", json);
        }

        [Test]
        public void ParseArgs_DashIKeyAlias_MapsToIgnoreCase()
        {
            // 权威参数名 "-i"(ZCode 契约原文,含连字符)→ 签名参数 ignoreCase:
            // 防"发了 -i 被静默忽略、大小写敏感悄悄生效"的隐性语义反转
            var args = ToolDispatcher.ParseArgs("grep", "{\"pattern\":\"x\",\"-i\":true}");
            Assert.AreEqual("x", args[0]);
            Assert.AreEqual(true, args[5]);   // ignoreCase 是第 6 个参数
            var noFlag = ToolDispatcher.ParseArgs("grep", "{\"pattern\":\"x\"}");
            Assert.AreEqual(false, noFlag[5]); // 未传 -i 保持默认(敏感)
        }

        [Test]
        public void ParseArgs_NewParamNames_DirectHit()
        {
            var args = ToolDispatcher.ParseArgs("grep", "{\"pattern\":\"needle\",\"path\":\".\"}");
            Assert.AreEqual("needle", args[0]);
            Assert.AreEqual(".", args[1]);
        }

        [Test]
        public void ParseArgs_LegacyParamNames_Rejected()
        {
            // 旧参数名已退役(2026-10-09):query/rootPath 不再被接受,Missing required 引导重发
            Assert.IsTrue(ThrowsMissingRequired("grep", "{\"query\":\"needle\"}"), "grep+query(必填 pattern 缺失须报错)");
            // fs_glob 的 path 为可选参数:rootPath 被忽略后不报错,降级默认工作目录
            var globArgs = ToolDispatcher.ParseArgs("glob", "{\"pattern\":\"**/*.cs\",\"rootPath\":\".\"}");
            Assert.IsNull(globArgs[1], "rootPath 退役后应被忽略(path 取默认)");
        }

        // ── string 参数的原生 JSON Array 透传（conv 255 todo_write 回归）────────

        [Test]
        public void ParseArgs_NativeArrayForStringParam_PassesRawText()
        {
            // conv 255 实测:todo_write 的 todos 按工具描述传原生 JSON 数组,
            // GetString() 对 Array 抛 "requires an element of type 'String'",
            // 模型被迫双重编码字符串绕行——修复后透传原文,两种形式同收
            var args = ToolDispatcher.ParseArgs("todo_write",
                "{\"todos\":[{\"content\":\"读取并解析脚本\",\"status\":\"completed\",\"priority\":\"high\"}]}");
            var todos = (string)args[0];
            StringAssert.StartsWith("[", todos, "原生数组应以原文 [ 开头透传给 string 参数");
            StringAssert.Contains("\"content\"", todos);
        }

        [Test]
        public void TodoWrite_NativeArrayForm_WorksEndToEnd()
        {
            // 端到端:绑定层透传原文 → TodoTools 自行 Parse 解析条目 → ok
            var args = ToolDispatcher.ParseArgs("todo_write",
                "{\"todos\":[{\"content\":\"a\",\"status\":\"in_progress\"},{\"content\":\"b\",\"status\":\"pending\"}]}");
            var result = TodoTools.WriteTodos((string)args[0]);
            using var doc = System.Text.Json.JsonDocument.Parse(result);
            Assert.IsTrue(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.AreEqual(2, doc.RootElement.GetProperty("total").GetInt32());
            Assert.AreEqual(1, doc.RootElement.GetProperty("inProgress").GetInt32());
        }

        // ── 第三批（2026-10-28）：参数名拼写漂移容错（camelCase↔snake_case）────────

        [Test]
        public void ParseArgs_CamelCaseKeyNames_BindViaNormalizedFallback()
        {
            // 长会话实录：模型偶发把 snake_case 签名名打成 camelCase（filePath/oldString/replaceAll），
            // 此前误报 Missing required 且文案指向"JSON 未序列化"，重试方向被带偏——规范化回退兜住
            var readArgs = ToolDispatcher.ParseArgs("read", "{\"filePath\":\"a.cs\"}");
            Assert.AreEqual("a.cs", readArgs[0]);
            var editArgs = ToolDispatcher.ParseArgs("edit",
                "{\"file_path\":\"a.cs\",\"oldString\":\"x\",\"newString\":\"y\",\"replaceAll\":true}");
            Assert.AreEqual("a.cs", editArgs[0]);
            Assert.AreEqual("x", editArgs[1]);
            Assert.AreEqual("y", editArgs[2]);
            Assert.AreEqual(true, editArgs[3]);
            // 大小写漂移同收（FilePath/Offset）
            var args = ToolDispatcher.ParseArgs("read", "{\"FilePath\":\"b.cs\",\"Offset\":2}");
            Assert.AreEqual("b.cs", args[0]);
            Assert.AreEqual(2, args[1]);
        }

        [Test]
        public void ParseArgs_ExactKeyName_WinsOverNormalizedCollision()
        {
            // 精确名与漂移名同时存在：精确命中优先，行为确定
            var args = ToolDispatcher.ParseArgs("read", "{\"file_path\":\"exact.cs\",\"filePath\":\"drift.cs\"}");
            Assert.AreEqual("exact.cs", args[0]);
        }

        [Test]
        public void ParseArgs_MissingParamError_ListsReceivedKeys()
        {
            // 区分"JSON 真空了"与"键名拼漂了"：错误里附实际收到的键
            try
            {
                ToolDispatcher.ParseArgs("grep", "{\"patternx\":\"needle\"}");
                Assert.Fail("pattern 缺失应抛 Missing required parameter");
            }
            catch (Exception ex)
            {
                StringAssert.Contains("Missing required parameter", ex.Message);
                StringAssert.Contains("patternx", ex.Message, "实际收到的键应出现在错误信息里");
            }
        }

        private static bool ThrowsMissingRequired(string tool, string json)
        {
            try { ToolDispatcher.ParseArgs(tool, json); return false; }
            catch (Exception ex) { return ex.Message.Contains("Missing required parameter"); }
        }

        [Test]
        public void LegacyToolNames_SoftRetired_Detected()
        {
            foreach (var legacy in new[] { "fs_grep", "fs_read_file", "fs_write_file", "fs_edit_file", "fs_glob", "fs_list_dir", "fs_mkdir", "fs_delete" })
                Assert.IsTrue(ToolDispatcher.IsLegacyToolName(legacy), legacy);
            // 非旧名(正名/别名/未知名)不触发 deprecated 提示
            Assert.IsFalse(ToolDispatcher.IsLegacyToolName("grep"));
            Assert.IsFalse(ToolDispatcher.IsLegacyToolName("cat"));   // 静默别名
            Assert.IsFalse(ToolDispatcher.IsLegacyToolName("fs_nonsense"));
            Assert.IsFalse(ToolDispatcher.IsLegacyToolName("run_command"));
        }
    }
}
