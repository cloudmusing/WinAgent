// composer-check.cs —— ZCode 式 composer 三件驱动断言（2026-10-05，C#5）：
// 斜杠命令/技能注入（MessagePreprocessor）、项目技能发现口径（SkillResolver.DiscoverProjectSkills）、
// @ 文件索引（ProjectFileIndex 跳目录/命中/排序）、附件去重键。夹具走临时目录，不碰真实仓库。
using System;
using System.Linq;
using WinAgent.Core.Agent;
using WinAgent.Core.Services;
using WinAgent.Services;
// System.Drawing.Color 仅以全限定名使用（FileTypeColor 断言），无需 using。

class ComposerCheck
{
    [STAThread]
    static int Main()
    {
        int failures = 0;
        Action<bool, string, object> check = (cond, name, detail) =>
        {
            if (cond) Console.WriteLine("PASS " + name + (detail != null ? "  " + detail : ""));
            else { Console.WriteLine("FAIL " + name + (detail != null ? "  " + detail : "")); failures++; }
        };

        var fx = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "winagent-composer-fx");
        try { System.IO.Directory.Delete(fx, true); } catch { }
        System.IO.Directory.CreateDirectory(System.IO.Path.Combine(fx, ".claude", "skills", "demo-skill"));
        System.IO.File.WriteAllText(System.IO.Path.Combine(fx, ".claude", "skills", "demo-skill", "SKILL.md"),
            "---\nname: demo-skill\ndescription: A demo skill for tests\n---\n\nDo the demo thing.");
        System.IO.File.WriteAllText(System.IO.Path.Combine(fx, "alpha.txt"), "hello alpha");
        System.IO.Directory.CreateDirectory(System.IO.Path.Combine(fx, "sub"));
        System.IO.File.WriteAllText(System.IO.Path.Combine(fx, "sub", "beta.md"), "hello beta");
        System.IO.Directory.CreateDirectory(System.IO.Path.Combine(fx, ".git"));
        System.IO.File.WriteAllText(System.IO.Path.Combine(fx, ".git", "no-index.txt"), "x");
        System.IO.Directory.CreateDirectory(System.IO.Path.Combine(fx, "obj"));
        System.IO.File.WriteAllText(System.IO.Path.Combine(fx, "obj", "no-index.cs"), "x");

        // 全局夹具（2026-10-06 ZCode 多源口径）：独立目录，经 internal Discover 的 globalDirOverride
        // 注入——不碰真实 %AppData%\WinAgent\skills（本机装有 reverse-skill-router，数量不可控）。
        var gfx = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "winagent-composer-gfx");
        try { System.IO.Directory.Delete(gfx, true); } catch { }
        System.IO.Directory.CreateDirectory(System.IO.Path.Combine(gfx, "demo-skill"));
        System.IO.File.WriteAllText(System.IO.Path.Combine(gfx, "demo-skill", "SKILL.md"),
            "---\nname: demo-skill\ndescription: GLOBAL SHADOW COPY\n---\n\nGLOBAL-SHADOW-VERSION");
        System.IO.Directory.CreateDirectory(System.IO.Path.Combine(gfx, "global-only-skill"));
        System.IO.File.WriteAllText(System.IO.Path.Combine(gfx, "global-only-skill", "SKILL.md"),
            "---\nname: global-only-skill\ndescription: lives in global dir\n---\n\nGLOBAL-ONLY-BODY");

        SkillResolver.InvalidateCache();
        try
        {
            // ── 1. 多源技能发现（ZCode 口径）：项目 + 全局（注入夹具），同名项目内遮蔽全局 ──
            var dAll = typeof(SkillResolver).GetMethod("Discover",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static, null,
                new System.Type[] { typeof(string), typeof(bool), typeof(string) }, null);
            check(dAll != null, "skills.inject-discover-found", null);
            System.Collections.Generic.List<SkillManifest> allSkills = null, noGlobal = null;
            if (dAll != null)
            {
                allSkills = (System.Collections.Generic.List<SkillManifest>)dAll.Invoke(null,
                    new object[] { fx, true, gfx });
                noGlobal = (System.Collections.Generic.List<SkillManifest>)dAll.Invoke(null,
                    new object[] { fx, false, null });
            }
            if (allSkills != null)
            {
                var demo = allSkills.FirstOrDefault(x => x.Name == "demo-skill");
                var gonly = allSkills.FirstOrDefault(x => x.Name == "global-only-skill");
                check(gonly != null && gonly.Body.Contains("GLOBAL-ONLY-BODY"), "skills.global-discovered",
                    "count=" + allSkills.Count);
                check(demo != null && demo.Body.Contains("Do the demo thing") && !demo.Body.Contains("GLOBAL-SHADOW-VERSION"),
                    "skills.shadowing-project-wins", null);
                check(SkillResolver.SourceLabel(gonly) == "global" && SkillResolver.SourceLabel(demo) == null,
                    "skills.source-label", null);
                check(noGlobal == null || noGlobal.All(x => x.Name != "global-only-skill"),
                    "skills.global-excluded-when-off", null);
            }

            // ── 2. /skills 列表与调用注入 ──
            var list = MessagePreprocessor.Process("/skills", fx, null);
            check(list.Handled && list.DisplayText.Contains("demo-skill"), "slash.skills-list", null);

            var invoke = MessagePreprocessor.Process("/skills demo-skill fix the thing", fx, null);
            check(!invoke.Handled && invoke.SkillContext != null
                && invoke.SkillContext.Contains("Do the demo thing")
                && invoke.SkillName == "demo-skill"
                && invoke.ModifiedInput.Contains("fix the thing"),
                "slash.skills-invoke", null);

            var missing = MessagePreprocessor.Process("/skills no-such-skill hi", fx, null);
            check(missing.Handled && missing.DisplayText.Contains("not found"), "slash.skills-missing", null);

            // ── 3. 裸技能名默认关（GUI 口径）、显式开启可用 ──
            var bare = MessagePreprocessor.Process("demo-skill fix the thing", fx, null);
            check(!bare.Handled && bare.SkillContext == null, "bare-skill-off-by-default", null);
            var bareOn = MessagePreprocessor.Process("demo-skill fix the thing", fx, null, true);
            check(bareOn.SkillContext != null && bareOn.SkillName == "demo-skill", "bare-skill-opt-in", null);

            // ── 4. 内建命令：/help /clear /model /init /reload /memory；未知命令透传 ──
            var help = MessagePreprocessor.Process("/help", fx, null);
            check(help.Handled && help.DisplayText.Contains("/skills"), "slash.help", null);
            var clear = MessagePreprocessor.Process("/clear", fx, null);
            check(clear.Handled && clear.ClearConversation, "slash.clear", null);
            var model = MessagePreprocessor.Process("/model", fx, null);
            check(model.Handled && model.DisplayText.Contains("No model configured"), "slash.model-null", null);
            var reload = MessagePreprocessor.Process("/reload", fx, null);
            check(reload.Handled && reload.DisplayText.Contains("Found ") && reload.DisplayText.Contains(" skill"), "slash.reload", reload.DisplayText);
            var passthrough = MessagePreprocessor.Process("/notacommand hello", fx, null);
            check(!passthrough.Handled && passthrough.ModifiedInput == "/notacommand hello",
                "slash.unknown-passthrough", null);

            // ── 5. @ 文件索引：命中/相对路径/跳过噪声目录/空查询浅层优先 ──
            var idx = new ProjectFileIndex(fx);
            var hit = idx.Search("beta", 10);
            check(hit.Count == 1 && hit[0].RelativePath == "sub/beta.md", "index.hit",
                hit.Count > 0 ? hit[0].RelativePath : "");
            var byName = idx.Search("alpha", 10);
            check(byName.Count == 1 && byName[0].FileName == "alpha.txt", "index.name-rank", null);
            var all = idx.Search("", 100);
            check(all.Any(e => e.RelativePath == "alpha.txt") && all.Any(e => e.RelativePath == "sub/beta.md")
                && !all.Any(e => e.RelativePath.Contains(".git")) && !all.Any(e => e.RelativePath.StartsWith("obj/")),
                "index.skip-noise-dirs", "count=" + all.Count);
            var none = idx.Search("zzz-no-such", 10);
            check(none.Count == 0, "index.no-match", null);

            // ── 6. 附件去重键：同文件忽略大小写同键；文件/技能不同键 ──
            var fa = WinAgent.UI.ComposerAttachment.File("C:\\X\\A.cs", "A.cs");
            var fa2 = WinAgent.UI.ComposerAttachment.File("c:\\x\\a.cs\\", "A.cs");
            var fa3 = WinAgent.UI.ComposerAttachment.File("C:\\X\\B.cs", "B.cs");
            var sk = WinAgent.UI.ComposerAttachment.Skill("demo-skill");
            check(fa.Key == fa2.Key && fa.Key != fa3.Key && fa.Key != sk.Key, "attachment.key-dedupe", null);

            // ── 6.5 类型配色（2026-10-05 彩色图标）：扩展名映射 + 技能明暗双色 ──
            var cs = WinAgent.UI.CompletionListPopup.FileTypeColor("Program.cs");
            check(cs.ToArgb() == System.Drawing.Color.FromArgb(0x7C, 0x3A, 0xED).ToArgb(), "color.cs-purple", null);
            var md = WinAgent.UI.CompletionListPopup.FileTypeColor("README.md");
            check(md.ToArgb() == System.Drawing.Color.FromArgb(0x25, 0x63, 0xEB).ToArgb(), "color.md-blue", null);
            var json = WinAgent.UI.CompletionListPopup.FileTypeColor("config.JSON");
            check(json.ToArgb() == System.Drawing.Color.FromArgb(0xD9, 0x77, 0x06).ToArgb(), "color.json-amber-case-insensitive", null);
            var noext = WinAgent.UI.CompletionListPopup.FileTypeColor("noext");
            check(noext.ToArgb() == System.Drawing.Color.FromArgb(0x25, 0x63, 0xEB).ToArgb(), "color.default-blue", null);
            check(WinAgent.UI.CompletionListPopup.SkillIconColor(false).ToArgb()
                  != WinAgent.UI.CompletionListPopup.SkillIconColor(true).ToArgb(), "color.skill-dark-variant", null);

            // ── 6.6 分组渲染（2026-10-05 用户定稿，ZCode 同款）：组头行高 26 / 条目 34，
            //      键盘导航跳过组头，默认选中首个可选条目，Enter 提交（不 Show 也能驱动：句柄惰性建）──
            var popup = new WinAgent.UI.CompletionListPopup();
            var grouped = new System.Collections.Generic.List<WinAgent.UI.CompletionItem>();
            grouped.Add(new WinAgent.UI.CompletionItem { Title = "alpha.txt", Icon = WinAgent.UI.CompletionIcon.File, Tag = "alpha.txt", Group = "文件" });
            grouped.Add(new WinAgent.UI.CompletionItem { Title = "beta.md", Icon = WinAgent.UI.CompletionIcon.File, Tag = "beta.md", Group = "文件" });
            grouped.Add(new WinAgent.UI.CompletionItem { Title = "demo-skill", Icon = WinAgent.UI.CompletionIcon.Skill, Tag = "skill", Group = "技能" });
            popup.SetItems(grouped, 400);
            check(popup.ContentHeight == WinAgent.UI.CompletionListPopup.HeaderHeight * 2
                                     + WinAgent.UI.CompletionListPopup.RowHeight * 3,
                "popup.group-heights", "h=" + popup.ContentHeight);
            WinAgent.UI.CompletionItem chosen = null;
            popup.ItemChosen += i => chosen = i;
            popup.MoveSelection(1);   // 默认选中 alpha.txt（跳过「文件」组头）→ 下一条 beta.md
            popup.ChooseSelected();
            check(chosen != null && chosen.Title == "beta.md", "popup.nav-skips-header", chosen != null ? chosen.Title : "null");
            chosen = null;
            popup.MoveSelection(1);   // beta → 跳过「技能」组头 → demo-skill
            popup.MoveSelection(1);   // demo-skill → 回卷，跳过两个组头 → alpha.txt
            popup.MoveSelection(1);   // alpha.txt → beta.md（一整圈回到起点，全程跳过组头）
            popup.ChooseSelected();
            check(chosen != null && chosen.Title == "beta.md", "popup.wrap", chosen != null ? chosen.Title : "null");
            popup.Dispose();
            // 无分组（+ 菜单/技能选择器）：不插组头
            var popup2 = new WinAgent.UI.CompletionListPopup();
            var ungrouped = new System.Collections.Generic.List<WinAgent.UI.CompletionItem>();
            ungrouped.Add(new WinAgent.UI.CompletionItem { Title = "引用文件…", Icon = WinAgent.UI.CompletionIcon.File, Tag = "file" });
            ungrouped.Add(new WinAgent.UI.CompletionItem { Title = "技能…", Icon = WinAgent.UI.CompletionIcon.Skill, Tag = "skill" });
            popup2.SetItems(ungrouped, 300);
            check(popup2.ContentHeight == WinAgent.UI.CompletionListPopup.RowHeight * 2, "popup.no-header-without-group", "h=" + popup2.ContentHeight);
            popup2.Dispose();

            // ── 7. 发送合成（MainWindow 私有静态 ComposeDisplayText/ComposeLlmInput，反射）──
            var mw = typeof(WinAgent.MainWindow);
            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
            var composeDisplay = mw.GetMethod("ComposeDisplayText", flags);
            var composeLlm = mw.GetMethod("ComposeLlmInput", flags);
            check(composeDisplay != null && composeLlm != null, "compose.reflect-found", null);
            if (composeDisplay != null && composeLlm != null)
            {
                var atts = new System.Collections.Generic.List<WinAgent.UI.ComposerAttachment>();
                atts.Add(WinAgent.UI.ComposerAttachment.File(System.IO.Path.Combine(fx, "alpha.txt"), "alpha.txt"));
                atts.Add(WinAgent.UI.ComposerAttachment.File(System.IO.Path.Combine(fx, "sub", "beta.md"), "sub/beta.md"));
                atts.Add(WinAgent.UI.ComposerAttachment.Skill("demo-skill"));

                string display = (string)composeDisplay.Invoke(null, new object[] { "看看这些", atts });
                check(display.Contains("看看这些") && display.Contains("📎 alpha.txt · sub/beta.md") && display.Contains("⚡ demo-skill"),
                    "compose.display-summary", display.Replace("\n", " | "));

                // @ 内联引用 + 芯片 + 二进制文件 + 不存在的技能，一次混合：
                System.IO.File.WriteAllBytes(System.IO.Path.Combine(fx, "blob.bin"), new byte[] { 0x00, 0x01, 0x02, 0x00 });
                var mixed = new System.Collections.Generic.List<WinAgent.UI.ComposerAttachment>();
                mixed.Add(WinAgent.UI.ComposerAttachment.File(System.IO.Path.Combine(fx, "alpha.txt"), "alpha.txt"));
                mixed.Add(WinAgent.UI.ComposerAttachment.File(System.IO.Path.Combine(fx, "blob.bin"), "blob.bin"));
                mixed.Add(WinAgent.UI.ComposerAttachment.Skill("no-such-skill"));
                var inv1 = new object[]
                {
                    "看看这些 @alpha.txt 还有 @sub/beta.md", "看看这些 @alpha.txt 还有 @sub/beta.md",
                    mixed, new PreprocessResult(), fx, null, null
                };
                string llm = (string)composeLlm.Invoke(null, inv1);
                string llmSummary = inv1[5] as string;   // out injectSummary
                check(llm.Contains("hello alpha"), "compose.file-content-injected", null);
                check(llm.Contains("hello beta"), "compose.at-mention-resolved", null);
                check(llm.Contains("二进制文件"), "compose.binary-noted", null);
                check(llm.Contains("[技能不存在或已被移除]"), "compose.missing-skill-noted", null);
                check(llm.Contains("<attached_files>") && llm.Contains("<file path=\"alpha.txt\">"), "compose.file-block-rel-path", null);
                check(llmSummary != null && llmSummary.Contains("文件 3") && llmSummary.Contains("技能 1")
                    && llmSummary.Contains("注入"), "compose.inject-summary", llmSummary);
                // /skills 命令注入：SkillContext + SkillName
                var pre = MessagePreprocessor.Process("/skills demo-skill do it", fx, null);
                var inv2 = new object[] { "do it", "do it", null, pre, fx, null, null };
                string llm2 = (string)composeLlm.Invoke(null, inv2);
                check(llm2.Contains("Do the demo thing") && llm2.Contains("<skill name=\"demo-skill\">"), "compose.skill-context-injected", null);
                check((inv2[5] as string) != null && (inv2[5] as string).Contains("demo-skill"), "compose.inject-summary-skill-cmd", (string)inv2[5]);
                // 无附件直通
                var inv3 = new object[] { "plain", "plain", null, new PreprocessResult(), fx, null, null };
                string llm3 = (string)composeLlm.Invoke(null, inv3);
                var passthroughImages = inv3[6] as System.Collections.Generic.List<WinAgent.Core.Llm.ImagePart>;
                check(llm3 == "plain" && inv3[5] == null && passthroughImages != null && passthroughImages.Count == 0,
                    "compose.passthrough", null);

            // ── 8. 图片链路（2026-10-05 多模态：粘贴→芯片→标记行→vision 数组）──
            // 1x1 PNG 夹具
            byte[] pngBytes = Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
            string imgPath = System.IO.Path.Combine(fx, "tiny.png");
            System.IO.File.WriteAllBytes(imgPath, pngBytes);

            var part = WinAgent.Core.Llm.ImagePart.FromFile(imgPath);
            check(part != null && part.MimeType == "image/png" && part.Base64.Length > 0, "image.load-png", null);
            check(WinAgent.Core.Llm.ImagePart.FromFile(System.IO.Path.Combine(fx, "no-such.png")) == null,
                "image.missing-null", null);
            check(WinAgent.Core.Llm.ImagePart.MimeForExtension(".webp") == "image/webp", "image.mime-webp", null);

            string marked = "hello\n" + WinAgent.Core.Llm.ImageAttachmentMarker.Line(imgPath) + "\nworld";
            var markerPaths = WinAgent.Core.Llm.ImageAttachmentMarker.ExtractPaths(marked);
            check(markerPaths.Count == 1 && markerPaths[0] == imgPath, "image.marker-roundtrip", null);
            check(WinAgent.Core.Llm.ImageAttachmentMarker.ExtractPaths("普通文本 [attached image: 无尾").Count == 0,
                "image.marker-no-false-positive", null);

            var imgAtt = new System.Collections.Generic.List<WinAgent.UI.ComposerAttachment>();
            imgAtt.Add(WinAgent.UI.ComposerAttachment.Image(imgPath, "tiny.png"));
            string dispImg = (string)composeDisplay.Invoke(null, new object[] { "看图", imgAtt });
            check(dispImg.Contains("🖼 tiny.png"), "image.display-chip", dispImg);

            var invImg = new object[] { "看图", "看图", imgAtt, new PreprocessResult(), fx, null, null };
            string llmImg = (string)composeLlm.Invoke(null, invImg);
            var outImages = invImg[6] as System.Collections.Generic.List<WinAgent.Core.Llm.ImagePart>;
            check(llmImg.Contains("[attached image: ") && !llmImg.Contains("<attached_files>")
                  && outImages != null && outImages.Count == 1 && outImages[0].MimeType == "image/png"
                  && outImages[0].Base64.Length > 0, "image.compose-channel", null);
            check((invImg[5] as string) != null && (invImg[5] as string).Contains("图片 1"), "image.summary",
                (string)invImg[5]);

            // ── 9.5 Pi 模型能力声明（图片实锤修复）：Input 必须含 "image"，否则 PiAiCs 的
            //      DowngradeUnsupportedImages 会把图片块静默替换成占位文本（模型看不到像素）──
            var factoryType = Type.GetType("WinAgent.Core.Llm.PiAi.PiAiModelFactory, WinAgent");
            check(factoryType != null, "pifactory.type-found", null);
            if (factoryType != null)
            {
                var createFn = factoryType.GetMethod("Create",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                check(createFn != null, "pifactory.method-found", null);
                if (createFn != null)
                {
                    var mc = new WinAgent.Core.Configuration.ModelConfig
                    {
                        Name = "t", ModelId = "GLM-5.3-Flash",
                        BaseUrl = "https://open.bigmodel.cn/api/coding/paas/v4",
                        Protocol = "openai-compatible", Engine = "pi"
                    };
                    var piModel = createFn.Invoke(null, new object[] { mc });
                    var inputs = piModel.GetType().GetProperty("Input").GetValue(piModel) as System.Collections.IList;
                    bool hasImage = false;
                    if (inputs != null) foreach (var v in inputs) if (string.Equals(v as string, "image")) hasImage = true;
                    check(hasImage, "pifactory.input-claims-image", null);
                }
            }

            // ── 9. Pi 引擎图片映射（用户当前 Engine=pi 的主路径：UriContent → Pi ImageContent 块）──
            var piMapperType = Type.GetType("WinAgent.Core.Llm.PiAi.PiAiMapper, WinAgent");
            check(piMapperType != null, "pimap.type-found", null);
            if (piMapperType != null)
            {
                var toPi = piMapperType.GetMethod("ToPiContext",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public);
                check(toPi != null, "pimap.method-found", null);
                if (toPi != null)
                {
                    var meaiUser = new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.User, "看图");
                    meaiUser.Contents.Add(new Microsoft.Extensions.AI.UriContent(
                        new Uri("data:image/png;base64," + part.Base64), "image/png"));
                    var meaiList = new System.Collections.Generic.List<Microsoft.Extensions.AI.ChatMessage> { meaiUser };
                    var piCtx = toPi.Invoke(null, new object[] { meaiList, null });

                    var piMsgs = piCtx.GetType().GetProperty("Messages").GetValue(piCtx) as System.Collections.IList;
                    check(piMsgs != null && piMsgs.Count == 1, "pimap.message-count",
                        piMsgs != null ? ("count=" + piMsgs.Count) : "null");
                    if (piMsgs != null && piMsgs.Count == 1)
                    {
                        var mc = piMsgs[0].GetType().GetProperty("Content").GetValue(piMsgs[0]);
                        var blocks = mc == null ? null
                            : mc.GetType().GetProperty("Blocks").GetValue(mc) as System.Collections.IList;
                        check(blocks != null && blocks.Count == 2
                              && blocks[0].GetType().Name == "TextContent"
                              && blocks[1].GetType().Name == "ImageContent", "pimap.blocks-text-image",
                            blocks != null ? ("blocks=" + blocks.Count) : "null");
                        if (blocks != null && blocks.Count == 2)
                        {
                            var dataVal = blocks[1].GetType().GetProperty("Data").GetValue(blocks[1]) as string;
                            var mimeVal = blocks[1].GetType().GetProperty("MimeType").GetValue(blocks[1]) as string;
                            check(dataVal == part.Base64 && mimeVal == "image/png", "pimap.image-payload", null);
                        }
                    }
                }
            }

            // OpenAiClient.RewriteImageContent（私有静态，反射）：含图消息 content 字符串 → vision 数组；
            // 无图请求原样返回。序列化口径与 OpenAiClient 相同（CamelCase + WhenWritingNull）。
            var serOpts = new System.Text.Json.JsonSerializerOptions
            {
                DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
                PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase
            };
            var rw = typeof(WinAgent.Core.Llm.OpenAiClient).GetMethod("RewriteImageContent",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            check(rw != null, "image.rewrite-method-found", null);
            if (rw != null)
            {
                var req = new WinAgent.Core.Llm.ChatRequest();
                var um = new WinAgent.Core.Llm.ChatMessage { Role = "user", Content = "看图" };
                um.Images = new System.Collections.Generic.List<WinAgent.Core.Llm.ImagePart> { part };
                req.Messages.Add(um);
                string plainJson = System.Text.Json.JsonSerializer.Serialize(req, serOpts);
                string rewritten = (string)rw.Invoke(null, new object[] { plainJson, req });
                check(rewritten.Contains("\"image_url\"") && rewritten.Contains("data:image/png;base64,")
                      && rewritten.Contains("\"type\":\"text\""), "image.openai-vision-array", null);

                var req2 = new WinAgent.Core.Llm.ChatRequest();
                req2.Messages.Add(new WinAgent.Core.Llm.ChatMessage { Role = "user", Content = "plain" });
                string plainJson2 = System.Text.Json.JsonSerializer.Serialize(req2, serOpts);
                string rewritten2 = (string)rw.Invoke(null, new object[] { plainJson2, req2 });
                check(rewritten2 == plainJson2, "image.no-image-untouched", null);
            }
            }
        }
        finally
        {
            SkillResolver.InvalidateCache();
            try { System.IO.Directory.Delete(fx, true); } catch { }
            try { System.IO.Directory.Delete(gfx, true); } catch { }
        }

        Console.WriteLine(failures == 0 ? "composer-check ALL PASS" : failures + " FAILURES");
        return failures;
    }
}
