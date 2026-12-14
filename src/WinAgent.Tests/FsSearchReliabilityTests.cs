using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using NUnit.Framework;
using WinAgent.Core.Agent;

namespace WinAgent.Tests
{
    /// <summary>
    /// fs_grep/fs_glob 遍历层可靠性回归（批 3，docs/plans/2026-10-08-search-reliability-fs-grep.md R1/R2）。
    /// R1 事故：SkipDirs 无条件剪 "packages" 把 pnpm monorepo 源码根整棵剪掉
    /// （conv 229 对 Zcode-CE 根扫恒 filesScanned=641、packages 下 4871）。
    /// R2 事故：取消/枚举异常静默返回部分结果，同 root 两次调用 filesScanned 1 vs 616
    /// ——假阴性以正常 JSON 面目出现（seq 1248）。
    /// 夹具树在 Path.GetTempPath() 下建，finally 清理；CodeTools.Grep/Glob public static 直调。
    /// </summary>
    [TestFixture]
    public class FsSearchReliabilityTests
    {
        private string _root;

        [SetUp]
        public void CreateFixtureTree()
        {
            _root = Path.Combine(Path.GetTempPath(), "winagenttests-fs-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(_root);
        }

        [TearDown]
        public void Cleanup()
        {
            try { Directory.Delete(_root, true); } catch { }
        }

        private void W(string rel, string content)
        {
            var p = Path.Combine(_root, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(p));
            File.WriteAllText(p, content);
        }

        private static JsonElement J(string toolOutput) => JsonDocument.Parse(toolOutput).RootElement;

        // ── R1：monorepo packages 是源码，必须可搜 ──────────────────────

        [Test]
        public void Grep_MonorepoPackagesSource_IsReachableFromRoot()
        {
            W("packages/services/src/a.ts", "needle_alpha");
            W("apps/cli/packages/x/b.ts", "needle_beta");
            W("top.txt", "plain");

            var j = J(CodeTools.Grep("needle", _root)); // 默认 files_with_matches(ZCode/Claude 同款)
            Assert.AreEqual("files_with_matches", j.GetProperty("mode").GetString());
            Assert.AreEqual(2, j.GetProperty("numFiles").GetInt32(), "monorepo packages 源文件应可从根命中: " + j);
            var files = string.Join(",", j.GetProperty("filenames").EnumerateArray().Select(f => f.GetString()));
            StringAssert.IsMatch("(packages/services/src/a\\.ts|apps/cli/packages/x/b\\.ts)", files);
            Assert.IsFalse(j.GetProperty("incomplete").GetBoolean());
        }

        [Test]
        public void Glob_MonorepoPackagesDirs_AreListed()
        {
            W("packages/shared/src/z.ts", "x");
            var j = J(CodeTools.Glob("**/shared/src", _root));
            Assert.GreaterOrEqual(j.GetProperty("count").GetInt32(), 1, "monorepo packages 子目录应可见");
        }

        [Test]
        public void Glob_ZeroMaxResults_MeansUnlimited_NotTruncated()
        {
            // 会话实证(2026-10-09):maxResults=0 曾被钳成 1 → 2 条即停且 truncated 失真
            for (int i = 0; i < 5; i++) W(string.Format("f{0}.cs", i), "x");
            var j = J(CodeTools.Glob("*.cs", _root, maxResults: 0));
            Assert.AreEqual(5, j.GetProperty("count").GetInt32(), "0=不限,5 个全返回: " + j);
            Assert.IsFalse(j.GetProperty("truncated").GetBoolean());
        }

        [Test]
        public void Glob_SmallCap_ReportsTruncatedTruthfully()
        {
            for (int i = 0; i < 5; i++) W(string.Format("f{0}.cs", i), "x");
            var j = J(CodeTools.Glob("*.cs", _root, maxResults: 2));
            Assert.AreEqual(2, j.GetProperty("count").GetInt32());
            Assert.IsTrue(j.GetProperty("truncated").GetBoolean(), "命中 5 返回 2 必须如实 truncated");
        }

        // ── R1：NuGet 缓存布局仍被跳 ───────────────────────────────────

        [TestCase("repositories.config", false)]   // a) 布局
        [TestCase("Pkg.A/lib/net45/a.dll", true)]  // b) lib/ 布局
        [TestCase("Pkg.B/tools/x.exe", true)]      // b) nuspec 布局(tools-only 包,nuspec 在包根)
        public void Grep_NuGetPackageCacheLayouts_AreSkipped(string entry, bool needNuspec)
        {
            W("packages/" + entry, "needle_should_not_be_found");
            if (needNuspec)
                W("packages/" + entry.Split('/')[0] + "/pkg.nuspec", "<package/>"); // NuGet 布局:nuspec 在包根
            W("outside.txt", "needle_ok");

            var j = J(CodeTools.Grep("needle", _root));
            Assert.AreEqual(1, j.GetProperty("numFiles").GetInt32(), "NuGet 缓存布局 packages/ 应被跳过: " + j);
            Assert.AreEqual("outside.txt", j.GetProperty("filenames")[0].GetString());
        }

        // ── R2：取消不再静默 ────────────────────────────────────────────

        [Test]
        public void Grep_CancelledToken_ReportsIncomplete()
        {
            W("a.txt", "needle");
            W("b/deep.txt", "needle");

            // PushExecution 正是 Walk 读取的同一 AsyncLocal CancellationToken 源
            using (ToolExecutionContext.PushExecution(new CancellationToken(true), null))
            {
                var j = J(CodeTools.Grep("needle", _root));
                Assert.IsTrue(j.GetProperty("incomplete").GetBoolean(), "取消后必须显式 incomplete: " + j);
                Assert.AreEqual("cancelled", j.GetProperty("incompleteReason").GetString());
                StringAssert.Contains("不完整", j.GetProperty("note").GetString());
            }
        }

        [Test]
        public void Glob_CancelledToken_ReportsIncomplete()
        {
            W("a.txt", "x");
            using (ToolExecutionContext.PushExecution(new CancellationToken(true), null))
            {
                var j = J(CodeTools.Glob("**", _root));
                Assert.IsTrue(j.GetProperty("incomplete").GetBoolean(), "取消后必须显式 incomplete: " + j);
            }
        }

        [Test]
        public void Grep_NormalTree_NoIncompleteZeroCounters()
        {
            W("a.txt", "needle");
            var j = J(CodeTools.Grep("needle", _root));
            Assert.IsFalse(j.GetProperty("incomplete").GetBoolean());
            Assert.AreEqual(0, j.GetProperty("enumErrorDirs").GetInt32());
            Assert.AreEqual(0, j.GetProperty("oversizedSkipped").GetInt32());
            Assert.AreEqual(0, j.GetProperty("readErrors").GetInt32());
        }

        // ── R2：maxResults 钳制（C-M3：0/负数曾致 0 扫描无标志假象）────

        [Test]
        public void Grep_ZeroHeadLimit_MeansUnlimited()
        {
            W("a.txt", "needle");
            W("b.txt", "needle");
            var j = J(CodeTools.Grep("needle", _root, head_limit: 0)); // ZCode 语义:0=不限
            Assert.AreEqual(2, j.GetProperty("numFiles").GetInt32());
            Assert.GreaterOrEqual(j.GetProperty("filesScanned").GetInt32(), 2);
        }

        // ── R2：三类静默跳过计数外显 ────────────────────────────────────

        [Test]
        public void Grep_OversizedFile_CountedInOutput()
        {
            W("big.bin", new string('x', 3 * 1024 * 1024)); // >2MB 跳过
            W("small.txt", "needle");
            var j = J(CodeTools.Grep("needle", _root));
            Assert.AreEqual(1, j.GetProperty("oversizedSkipped").GetInt32());
            Assert.AreEqual(1, j.GetProperty("numFiles").GetInt32());
        }

        [Test]
        public void Grep_BinaryFile_CountedInOutput()
        {
            W("bin.dat", "a\0b"); // 含 \0 二进制跳过
            W("small.txt", "needle");
            var j = J(CodeTools.Grep("needle", _root));
            Assert.AreEqual(1, j.GetProperty("binarySkipped").GetInt32());
        }

        // ── R6：字面量误用 hint 触发矩阵 ───────────────────────────────

        // ── 恒 regex 语义(ZCode/ripgrep 对齐,2026-10-09)─────────────────

        [Test]
        public void Grep_PatternIsAlwaysRegex()
        {
            W("a.txt", "alpha beta");
            W("b.txt", "alpha only");
            var j = J(CodeTools.Grep("alpha|beta", _root));
            Assert.AreEqual(2, j.GetProperty("numFiles").GetInt32(), "alternation 应按正则语义命中两文件");
        }

        [Test]
        public void Grep_DefaultCaseSensitive_IgnoreCaseOptIn()
        {
            W("a.txt", "Needle here");
            Assert.AreEqual(0, J(CodeTools.Grep("needle", _root)).GetProperty("numFiles").GetInt32(),
                "rg 默认大小写敏感");
            Assert.AreEqual(1, J(CodeTools.Grep("needle", _root, ignoreCase: true)).GetProperty("numFiles").GetInt32(),
                "-i 开启后命中");
        }

        [Test]
        public void Grep_InvalidRegex_ReportsWithEscapeHint()
        {
            var j = J(CodeTools.Grep("(unclosed", _root));
            StringAssert.Contains("invalid regex", j.GetProperty("error").GetString());
            StringAssert.Contains("escape", j.GetProperty("hint").GetString());
        }

        // ── count 模式(统计任务的正确形态,ZCode output_mode=count 同款)──

        [Test]
        public void Grep_CountMode_PerFileCountsAndTotal()
        {
            W("a.txt", "needle one\nneedle two\nother");
            W("b/deep.txt", "needle three");
            var j = J(CodeTools.Grep("^needle", _root, output_mode: "count"));
            Assert.AreEqual("count", j.GetProperty("mode").GetString());
            Assert.AreEqual(3, j.GetProperty("totalMatches").GetInt32());
            var a = j.GetProperty("files").EnumerateArray().First(f => f.GetProperty("file").GetString() == "a.txt");
            Assert.AreEqual(2, a.GetProperty("count").GetInt32());
        }

        [Test]
        public void Grep_CountMode_LineCountingUseCase()
        {
            // 模型轨迹场景:pattern "$" + count 模式 = 每文件行数统计
            W("a.txt", "l1\nl2\nl3");
            W("b.txt", "m1");
            var j = J(CodeTools.Grep("$", _root, output_mode: "count"));
            Assert.AreEqual(4, j.GetProperty("totalMatches").GetInt32());
        }

        [Test]
        public void Grep_ContentMode_MatchesWithLineNumbers()
        {
            W("a.txt", "one\nneedle here\nthree");
            var j = J(CodeTools.Grep("needle", _root, output_mode: "content"));
            Assert.AreEqual(1, j.GetProperty("numFiles").GetInt32());
            var m = j.GetProperty("matches")[0];
            Assert.AreEqual(2, m.GetProperty("line").GetInt32());
            StringAssert.Contains("needle", m.GetProperty("text").GetString());
        }

        private static string GetOptional(JsonElement j, string name)
        {
            return j.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        }

        // ── 真仓手工验收：对任意 monorepo 跑 fs_grep，filesScanned 应从「符号所在子包
        //    被剪枝」的恒定值升到数千量级。Explicit：设置 WINAGENT_REAL_REPO 与
        //    WINAGENT_REAL_REPO_SYMBOL 后手动点名运行（--filter 直选）。──
        [Test, Explicit("真仓实测:需设置 WINAGENT_REAL_REPO / WINAGENT_REAL_REPO_SYMBOL")]
        public void Grep_RealMonorepo_PackagesNowScanned()
        {
            var root = Environment.GetEnvironmentVariable("WINAGENT_REAL_REPO");
            var symbol = Environment.GetEnvironmentVariable("WINAGENT_REAL_REPO_SYMBOL");
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root) || string.IsNullOrEmpty(symbol))
                Assert.Ignore("WINAGENT_REAL_REPO / WINAGENT_REAL_REPO_SYMBOL not set");

            // maxResults 放大避免提前终止压低 filesScanned（提前终止维持 truncated 语义）。
            var j = J(CodeTools.Grep(symbol, root, head_limit: 0));
            TestContext.WriteLine("filesScanned=" + j.GetProperty("filesScanned").GetInt32()
                + " numFiles=" + j.GetProperty("numFiles").GetInt32()
                + " incomplete=" + j.GetProperty("incomplete").GetBoolean());
            Assert.Greater(j.GetProperty("filesScanned").GetInt32(), 2000,
                "monorepo packages 源码应计入扫描: " + j.GetProperty("filesScanned").GetInt32());
            Assert.Greater(j.GetProperty("numFiles").GetInt32(), 0,
                "符号应被命中（子包源码不再被剪）");
            Assert.IsFalse(j.GetProperty("incomplete").GetBoolean());
        }
    }
}
