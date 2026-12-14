// lang-check.cs —— 技能/工具本地化渲染断言（2026-10-07，C#5）：description-zh/en 回退链
// （zh 取 description-zh 否则基础；非 zh 取 description-en 否则基础）+ 安装目录技能发现
// + 系统提示词仍列技能（LLM 路由恒用基础描述，语言不改变行为）。
using System;
using System.IO;
using System.Linq;
using WinAgent.Core.Services;

class LangProbe
{
    static int Main()
    {
        int failures = 0;
        Action<bool, string> check = (cond, name) =>
        {
            if (cond) Console.WriteLine("PASS " + name);
            else { Console.WriteLine("FAIL " + name); failures++; }
        };
        // 驱动 exe 在 bin\Debug → 安装目录技能可发现（App 真实语境）
        var skills = SkillResolver.Discover(null);
        var whc = skills.FirstOrDefault(s => s.Name == "win-health-check");
        check(whc != null, "discover win-health-check");
        var zh = SkillResolver.LocalizedDescription(whc, "zh-CN") ?? "";
        var en = SkillResolver.LocalizedDescription(whc, "en") ?? "";
        var fr = SkillResolver.LocalizedDescription(whc, "fr-FR") ?? "";
        check(zh.Contains("健康巡检") && !zh.Contains("All-version"), "zh takes description (base is zh)");
        check(en.StartsWith("All-version"), "en takes description-en");
        check(fr.StartsWith("All-version"), "non-zh culture falls back to en");
        // description 为英文、description-zh 提供中文的回退方向（构造内存 manifest 验证链方向）
        var m = new WinAgent.Core.Agent.SkillManifest { Description = "EN base", DescriptionZh = "中文" };
        check(SkillResolver.LocalizedDescription(m, "zh-CN") == "中文", "zh-culture prefers description-zh");
        check(SkillResolver.LocalizedDescription(m, "en") == "EN base", "en-culture falls back to base");
        // 系统提示词仍用基础描述（路由行为不随语言变）
        var prompt = WinAgent.CodingSystemPrompt.Build(@"<repo>", null);
        check(prompt.Contains("win-health-check"), "prompt lists skills");
        Console.WriteLine(failures == 0 ? "RESULT=PASS" : "RESULT=FAIL");
        return failures == 0 ? 0 : 1;
    }
}
