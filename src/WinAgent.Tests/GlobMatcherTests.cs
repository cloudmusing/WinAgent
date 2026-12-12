using System;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace WinAgent.Tests
{
    /// <summary>
    /// GlobMatcher `**` 语义回归（批 2 R3，docs/plans/2026-10-08-search-reliability-fs-grep.md）。
    /// 事故根因：末段 ** 展开为 (?:[^/]+/)* 只能匹配带尾斜杠路径，而 Walk 产出的相对路径
    /// 无尾斜杠 → glob:'**' 恒 0 结果（memory.md 工具坑）；中段 ** 缺前置 / →
    /// 'a/**/b.cs' 误匹配兄弟 'ab.cs'、'src/**/*.cs' 误匹配 'srcfoo.cs'（审核 C-MAJOR）。
    /// 钉死语义：a/** 不含 a 自身（bash globstar 含，本实现不含，与 Walk 产出口径一致）。
    /// GlobMatcher/HasEmbeddedDoubleStar 为 private static —— 经反射调用，不为测试改可见性。
    /// </summary>
    [TestFixture]
    public class GlobMatcherTests
    {
        private static readonly Type CodeToolsType = typeof(WinAgent.CodeTools);
        private static readonly MethodInfo GlobMatcherMi = CodeToolsType.GetMethod("GlobMatcher",
            BindingFlags.NonPublic | BindingFlags.Static, null, new[] { typeof(string) }, null);
        private static readonly MethodInfo EmbeddedDsgMi = CodeToolsType.GetMethod("HasEmbeddedDoubleStar",
            BindingFlags.NonPublic | BindingFlags.Static, null, new[] { typeof(string) }, null);

        private static Regex M(string pattern) => (Regex)GlobMatcherMi.Invoke(null, new object[] { pattern });
        private static bool Embedded(string pattern) => (bool)EmbeddedDsgMi.Invoke(null, new object[] { pattern });

        [OneTimeSetUp]
        public void Setup()
        {
            Assert.NotNull(GlobMatcherMi, "GlobMatcher not found via reflection");
            Assert.NotNull(EmbeddedDsgMi, "HasEmbeddedDoubleStar not found via reflection");
        }

        // ── 末段 **（事故主根因：修复前恒 0 结果）──────────────────────

        [TestCase("**", "a")]
        [TestCase("**", "a/b")]
        [TestCase("**", "a/b/c.cs")]
        public void TrailingDoubleStar_MatchesAnyDepth(string pattern, string path)
        {
            Assert.IsTrue(M(pattern).IsMatch(path), $"{pattern} !~ {path}");
        }

        // ── 前缀段 + 末段 **：不含基目录自身、不匹配兄弟（语义钉死）────

        [TestCase("src/**", "src/a")]
        [TestCase("src/**", "src/a/b")]
        public void PrefixTrailingDoubleStar_MatchesDeepEntries(string pattern, string path)
        {
            Assert.IsTrue(M(pattern).IsMatch(path), $"{pattern} !~ {path}");
        }

        [TestCase("src/**", "src")]          // 不含基目录自身（钉死：与 Walk 产出口径一致）
        [TestCase("src/**", "srcfoo.cs")]    // 不匹配前缀兄弟
        [TestCase("src/**", "a/src")]
        [TestCase("a/**", "ab.cs")]
        [TestCase("a/**", "a")]              // 修复前字面替换会引入的假阳性（审核 C-MAJOR-b）
        public void PrefixTrailingDoubleStar_DoesNotMatchSelfOrSiblings(string pattern, string path)
        {
            Assert.IsFalse(M(pattern).IsMatch(path), $"{pattern} ~ {path} (should NOT match)");
        }

        // ── 中段 **：段间分隔（修复前 a/**/b.cs 会误匹配 ab.cs）────────

        [TestCase("**/*.cs", "x.cs")]
        [TestCase("**/*.cs", "a/x.cs")]
        [TestCase("**/*.cs", "a/b/x.cs")]
        [TestCase("a/**/b.cs", "a/b.cs")]
        [TestCase("a/**/b.cs", "a/x/b.cs")]
        [TestCase("src/**/*.cs", "src/a.cs")]
        [TestCase("src/**/*.cs", "src/x/a.cs")]
        public void MiddleDoubleStar_MatchesAcrossSegments(string pattern, string path)
        {
            Assert.IsTrue(M(pattern).IsMatch(path), $"{pattern} !~ {path}");
        }

        [TestCase("a/**/b.cs", "ab.cs")]          // 存量假阳性（审核 C-MAJOR-a）
        [TestCase("src/**/*.cs", "srcfoo.cs")]    // 存量假阳性
        [TestCase("**/*.cs", "x.txt")]
        [TestCase("**/*.cs", "a/x.txt")]
        [TestCase("a/**/b.cs", "x/a/b.cs")]
        public void MiddleDoubleStar_DoesNotMisMatch(string pattern, string path)
        {
            Assert.IsFalse(M(pattern).IsMatch(path), $"{pattern} ~ {path} (should NOT match)");
        }

        // ── 单段通配（现状语义保留）────────────────────────────────────

        [TestCase("*.cs", "x.cs")]
        [TestCase("?.cs", "a.cs")]
        [TestCase("**.cs", "x.cs")]           // 段内混合 ** ≡ *：不递归（现状保留）
        public void SingleSegmentWildcards(string pattern, string path)
        {
            Assert.IsTrue(M(pattern).IsMatch(path), $"{pattern} !~ {path}");
        }

        [TestCase("*.cs", "a/x.cs")]          // 单段 * 仅根层（现状保留）
        [TestCase("?.cs", "ab.cs")]
        [TestCase("**.cs", "a/x.cs")]
        public void SingleSegmentWildcards_DoNotCrossSegments(string pattern, string path)
        {
            Assert.IsFalse(M(pattern).IsMatch(path), $"{pattern} ~ {path} (should NOT match)");
        }

        // ── 大小写与反斜杠归一 ─────────────────────────────────────────

        [Test]
        public void Matcher_IsCaseInsensitive()
        {
            Assert.IsTrue(M("*.CS").IsMatch("x.cs"));
            Assert.IsTrue(M("SRC/**/*.cs").IsMatch("src/a.cs"));
        }

        [Test]
        public void Matcher_NormalizesBackslashPattern()
        {
            Assert.AreEqual(M("src/**").ToString(), M(@"src\**").ToString());
            Assert.IsTrue(M(@"src\**").IsMatch("src/a"));
        }

        // ── R3 hint 触发条件：段内混合 **（与结果数解耦）───────────────

        [TestCase("**.cs", true)]
        [TestCase("a/**b", true)]
        [TestCase("**/*.cs", false)]
        [TestCase("src/**", false)]
        [TestCase("**", false)]
        [TestCase("*.cs", false)]
        [TestCase(null, false)]
        [TestCase("", false)]
        public void HasEmbeddedDoubleStar_Detection(string pattern, bool expected)
        {
            Assert.AreEqual(expected, Embedded(pattern), pattern ?? "(null)");
        }
    }
}
