// firstrun-check.cs —— 首启默认配置回归驱动（2026-10-06 明亮默认 + 空模型表定稿）
// 断言三件事：
//   1) 无 config.json 首启：模型表为空（不带任何预置条目/ApiKey）、ActiveModelId 为空；
//   2) 聊天显示默认值 == 设置「明亮模式」预设快照（AppearancePresets[0].Matches 全字段命中，
//      暗黑预设不命中）；config.json 落盘后回读仍一致；
//   3) 已有配置只补缺：存量模型/深色 PanelBg 不被首启逻辑覆盖；旧配置 Models=null 补成空表而非种子。
// 用法: csc(framework) 编译并运行；反射调 internal HarnessConfig.Load(string)（composer-check 同口径）。
// 注意 C# 5 语法封顶（禁 $""、?.、out var）。
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using WinAgent;
using WinAgent.Core.Configuration;
using WinAgent.UI.Wpf;

static class FirstRunCheck
{
    static int _failures;
    static readonly StringWriter _report = new StringWriter();

    static void Check(bool ok, string name, string detail)
    {
        if (!ok) _failures++;
        _report.WriteLine((ok ? "PASS " : "FAIL ") + name + (detail != null ? "  -> " + detail : null));
    }

    static object InvokeLoadString(HarnessConfig unused, string path)
    {
        MethodInfo mi = typeof(HarnessConfig).GetMethod("Load",
            BindingFlags.NonPublic | BindingFlags.Static, null, new Type[] { typeof(string) }, null);
        if (mi == null) throw new InvalidOperationException("HarnessConfig.Load(string) 未找到");
        return mi.Invoke(null, new object[] { path });
    }

    static string TempRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "winagent-firstrun-check");
        try { Directory.Delete(root, true); } catch { }
        Directory.CreateDirectory(root);
        return root;
    }

    static void Main()
    {
        try
        {
            string root = TempRoot();

            // ── 1) 首启（无 config.json）：空模型表 + 聊天显示明亮快照默认 ──
            string freshPath = Path.Combine(root, "fresh", "config.json");
            Directory.CreateDirectory(Path.GetDirectoryName(freshPath));
            HarnessConfig fresh = (HarnessConfig)InvokeLoadString(null, freshPath);

            Check(fresh.Agent.Models != null && fresh.Agent.Models.Count == 0,
                "fresh.models-empty", fresh.Agent.Models == null ? "Models=null" : "count=" + fresh.Agent.Models.Count);
            Check(string.IsNullOrEmpty(fresh.Agent.ActiveModelId),
                "fresh.active-model-empty", fresh.Agent.ActiveModelId ?? "(null)");
            Check(fresh.ResolveActiveModel() == null, "fresh.resolve-null", null);
            Check(File.Exists(freshPath), "fresh.config-written", null);
            Check(fresh.Agent.PermissionMode == "workspace-write", "fresh.perm-workspace-write", fresh.Agent.PermissionMode);

            AgentConfig a = fresh.Agent;
            Check(a.ThinkingCardExpandMode == "collapsed", "fresh.thinkingExpand", a.ThinkingCardExpandMode);
            Check(a.ToolCardExpandMode == "collapsed", "fresh.toolExpand", a.ToolCardExpandMode);
            Check(a.CollapseWorkProcess == true, "fresh.workFold", null);
            Check(a.ShowThinkingCards && a.ShowToolCards, "fresh.cards-on", null);
            Check(a.ShowEmoji && !a.SuppressEmoji, "fresh.emoji", null);
            Check(a.ShowMessageHeader == false, "fresh.msgHeader", null);
            Check(a.ShowRunStats == true, "fresh.runStats", null);
            Check(a.UserMessageRight == true, "fresh.userRight", null);
            Check(a.AiMessageRight == false, "fresh.aiRight", null);
            Check(a.FullWidthToolHeaders == true, "fresh.fullWidth", null);
            Check(a.CardGapPx == 4 && a.HeaderContentGapPx == 2 && a.CardTextGapPx == 8,
                "fresh.gaps", a.CardGapPx + "/" + a.HeaderContentGapPx + "/" + a.CardTextGapPx);
            Check(a.InputCardCornerRadius == 16, "fresh.inputRadius", a.InputCardCornerRadius.ToString());
            Check(a.ChatStreamRefreshIntervalMs == 30 && a.ChatStreamBatchIntervalMs == 30,
                "fresh.stream", a.ChatStreamRefreshIntervalMs + "/" + a.ChatStreamBatchIntervalMs);
            Check(Math.Abs(a.ChatLineHeight - 1.2f) < 0.001f, "fresh.lineHeight", a.ChatLineHeight.ToString());
            Check(Math.Abs(a.UiScale - 0.9f) < 0.001f, "fresh.uiScale", a.UiScale.ToString());
            Check(a.PanelBg == "#F8F9FA" && a.UserBg == "#FFFFFF" && a.AiBg == "#FFFFFF"
                && a.ToolBg == "#EBEBEB" && a.ToolErr == "#FCE8E8" && a.ThinkBg == "#EBEBEB"
                && a.InputBg == "#FFFFFF" && a.BorderClr == "#E5E5E5", "fresh.base-colors",
                a.PanelBg + "/" + a.UserBg + "/" + a.ToolBg);
            Check(a.UserBubbleFillColor == "#E8F0FE" && a.UserBubbleBorderColor == "#FFFFFF"
                && a.UserBubbleBorderWidth == 0 && a.UserBubbleCornerRadius == 2, "fresh.user-bubble", a.UserBubbleFillColor);
            Check(a.AiBubbleFillColor == "#F8F9FA" && a.AiBubbleBorderColor == "#C8C8C8"
                && a.AiBubbleBorderWidth == 0 && a.AiBubbleCornerRadius == 18, "fresh.ai-bubble", a.AiBubbleFillColor);
            Check(a.AiMainTextFillColor == "#F8F9FA" && a.AiMainTextBorderColor == "#F8F9FA"
                && a.AiMainTextBorderWidth == 0 && a.AiMainTextCornerRadius == 2, "fresh.ai-text", a.AiMainTextFillColor);
            Check(a.ToolCardFillColor == "#F8F9FA" && a.ToolCardBorderColor == "#EEEEEE"
                && a.ToolCardBorderWidth == 1 && a.ToolCardCornerRadius == 4
                && a.ToolCardFontSize == 13, "fresh.tool-card", a.ToolCardBorderColor);
            Check(a.ToolHeaderFillColor == "#F8F9FA" && a.ToolHeaderTextColor == "#1D1D1F"
                && a.ToolHeaderTextBold == false && a.ToolHeaderFontWeight == "light"
                && a.ToolContentFontWeight == "normal" && a.ToolHeaderFontSize == 13
                && a.ToolHeaderBorderColor == "#F8F9FA" && a.ToolHeaderBorderWidth == 0
                && a.ToolHeaderCornerRadius == 11 && !a.ToolHeaderCollapseLeft && !a.ToolHeaderShowEmoji
                && a.ToolCollapseButtonLineThreshold == 10, "fresh.tool-header", a.ToolHeaderFontWeight);
            Check(a.TableHeaderFillColor == "#E8F3FF" && a.TableBorderColor == "#000000"
                && Math.Abs(a.TableBorderWidth - 0.5) < 0.001, "fresh.table", a.TableHeaderFillColor);

            // ── 2) 明亮预设全字段命中 / 暗黑不命中（含落盘回读后再命中）──
            AppearancePresetDefinition light = SettingsViewModel.AppearancePresets[0];
            AppearancePresetDefinition dark = SettingsViewModel.AppearancePresets[1];
            Check(light.Matches(a), "preset.light-matches-fresh", null);
            Check(!dark.Matches(a), "preset.dark-not-matches-fresh", null);

            string freshJson = File.ReadAllText(freshPath);
            Check(freshJson.IndexOf("\"Models\": {}", StringComparison.Ordinal) >= 0,
                "fresh.json-models-empty", null);
            Check(freshJson.IndexOf("#F8F9FA", StringComparison.Ordinal) >= 0, "fresh.json-panelbg", null);

            HarnessConfig reload = (HarnessConfig)InvokeLoadString(null, freshPath);
            Check(light.Matches(reload.Agent), "preset.light-matches-reload", null);
            Check(reload.Agent.Models.Count == 0, "reload.models-still-empty", null);

            // ── 3) 已有配置只补缺：存量模型/深色配色不动；Models=null 补空表不播种 ──
            string legacyPath = Path.Combine(root, "legacy", "config.json");
            Directory.CreateDirectory(Path.GetDirectoryName(legacyPath));
            File.WriteAllText(legacyPath,
                "{\r\n" +
                "  \"Agent\": {\r\n" +
                "    \"ActiveModelId\": \"m1\",\r\n" +
                "    \"Models\": { \"m1\": { \"Name\": \"m1\", \"BaseUrl\": \"http://x/\", \"ApiKey\": \"k\", \"ModelId\": \"m1\" } },\r\n" +
                "    \"PanelBg\": \"#171717\",\r\n" +
                "    \"UserMessageRight\": false,\r\n" +
                "    \"CardGapPx\": 8\r\n" +
                "  }\r\n" +
                "}");
            HarnessConfig legacy = (HarnessConfig)InvokeLoadString(null, legacyPath);
            Check(legacy.Agent.Models.Count == 1 && legacy.Agent.ActiveModelId == "m1",
                "legacy.models-kept", legacy.Agent.Models.Count.ToString());
            Check(legacy.Agent.PanelBg == "#171717", "legacy.dark-kept", legacy.Agent.PanelBg);
            Check(legacy.Agent.UserMessageRight == false && legacy.Agent.CardGapPx == 8,
                "legacy.layout-kept", null);
            Check(legacy.Agent.PermissionMode == "workspace-write", "legacy.perm-filled", null);
            Check(legacy.ResolveActiveModel() != null, "legacy.resolve-ok", null);

            string nullModelsPath = Path.Combine(root, "nullmodels", "config.json");
            Directory.CreateDirectory(Path.GetDirectoryName(nullModelsPath));
            File.WriteAllText(nullModelsPath, "{ \"Agent\": { \"PanelBg\": \"#1E1E24\" } }");
            HarnessConfig nullModels = (HarnessConfig)InvokeLoadString(null, nullModelsPath);
            Check(nullModels.Agent.Models != null && nullModels.Agent.Models.Count == 0,
                "nullmodels-empty-not-seeded", null);
            Check(nullModels.Agent.PanelBg == "#1E1E24", "nullmodels-dark-kept", nullModels.Agent.PanelBg);
            Check(string.IsNullOrEmpty(nullModels.Agent.ActiveModelId), "nullmodels-active-empty", null);

            try { Directory.Delete(root, true); } catch { }
        }
        catch (Exception ex)
        {
            _failures++;
            _report.WriteLine("FAIL exception " + ex);
        }

        _report.WriteLine(_failures == 0 ? "RESULT=PASS" : "RESULT=FAIL (" + _failures + " failures)");
        Console.WriteLine(_report.ToString());
        Environment.Exit(_failures == 0 ? 0 : 1);
    }
}
