using System;
using System.IO;
using System.Text;
using WinAgent.Core.Services;
using WinAgent.Core.Tools;

namespace WinAgent
{
    /// <summary>
    /// 项目记忆（P4）：.winagent/memory.md——项目内、随仓库走（团队共享，与 AGENTS.md 同位面），
    /// 由模型经 memory_write 全量替换维护（先手动沉淀，自动沉淀不做承诺）。注入同 AGENTS.md
    /// 链路（CodingSystemPrompt.AppendProjectMemory，8KB 上限）。FileEdit=true：auto-edit 档
    /// 免提示放行（项目内低风险笔记，与 edit 同档语义）；覆盖前拍轮快照。
    /// 子代理闭集排除（共享项目状态防子代理覆写）。
    /// </summary>
    public static class MemoryTools
    {
        internal const int MaxBytes = 8 * 1024;

        /// <summary>注入侧字符预算（8KB 字节 ≈ UTF-8 下更少字符；按字符粗截即可，提示词侧本就是软上限）。</summary>
        internal const int MaxCharsBudget = 8 * 1024;

        internal static string MemoryPath =>
            Path.Combine(CodeTools.EffectiveRoot ?? ".", ".winagent", "memory.md");

        // description 不写实际路径（.winagent/...）：工具 schema 随每次 LLM 请求外发，路径字样会向
        // API 提供方暴露客户端身份；模型无需知道路径，只需要知道语义（随仓库走、团队共享）。
        [AgentTool("memory_write",
            "Replace the project memory file (travels with the repo, shared with the team). " +
            "Send the FULL new content each call (replacement, not append). Keep it under 8KB: distilled durable facts " +
            "(build quirks, project conventions, key paths) — not task state (use todo_write for that). " +
            "The content is injected into your system prompt on future sessions.",
            NeedsWrite = true, FileEdit = true, RunsOffSta = true)]
        public static string Write(
            [AgentParam(Description = "Full new memory content (markdown)", Required = true)] string content)
        {
            try
            {
                var path = MemoryPath;
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                // 写入前拍轮快照（与 edit 同款回滚保护）
                if (File.Exists(path)) CheckpointStore.SnapshotFile(path);

                var text = content ?? "";
                bool truncated = false;
                var bytes = Encoding.UTF8.GetByteCount(text);
                if (bytes > MaxBytes)
                {
                    // 按 8KB 字节预算截断（码点安全：回退到不会产生残缺代理对的边界）
                    var cap = MaxBytes;
                    while (cap > 0 && Encoding.UTF8.GetByteCount(text.Substring(0, cap)) > MaxBytes) cap--;
                    text = text.Substring(0, cap).TrimEnd() + "\n\n<!-- memory truncated at 8KB by memory_write; keep entries distilled -->";
                    truncated = true;
                }
                File.WriteAllText(path, text, new UTF8Encoding(true));
                // 结果不回传 path（含 .winagent 目录名，随请求外发会暴露客户端身份）
                return SafeJson.Serialize(new
                {
                    ok = true,
                    bytes = Encoding.UTF8.GetByteCount(text),
                    truncated,
                });
            }
            catch (Exception ex) { return SafeJson.Serialize(new { error = ex.Message }); }
        }
    }
}
