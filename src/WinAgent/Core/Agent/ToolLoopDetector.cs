using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using WinAgent.Core.Llm;

namespace WinAgent.Core.Agent
{
    /// <summary>重复工具调用检测动作。</summary>
    public enum LoopAction
    {
        /// <summary>正常执行本轮工具调用。</summary>
        None,
        /// <summary>疑似循环：照常执行本轮，执行完后由调用方注入 NudgeMessage 提示。</summary>
        Nudge,
        /// <summary>提示后仍复读：放弃执行本轮，终止 agent 循环。</summary>
        Stop
    }

    /// <summary>
    /// 重复工具调用检测（纯逻辑，无 IO）。
    ///
    /// 背景（2026-08-23 死循环事故）：deepseek-v4-flash 在"写入农历日期"任务上从第 4 轮起
    /// 逐字复读相同 thinking，反复发起完全相同的 excel_get_cell(C15)+excel_read_range(A1:C20)
    /// 共 38 轮，仅靠 MaxToolIterations(100) 兜底太迟，最后是用户手动终止会话才停。
    ///
    /// 以「轮」为单位记录 (调用签名, 结果签名, 是否出错)：
    /// - 调用签名 = 轮内每个「工具名(键排序归一化参数)」排序后拼接（顺序无关，tool_call_id 不参与——本就每轮不同）。
    /// - 结果签名 = 轮内结果串排序后拼接（与调用排序对称）。
    /// 判定：从尾部数连续「调用签名相同 &amp;&amp; 无错 &amp;&amp; 结果签名一致」的已完成轮数 n——
    /// n&gt;=2 且当前又收到相同调用 → Nudge（每个签名给一次自救机会，注入提示后模型仍复读则下一次直接 Stop）。
    /// 出错轮次不计入（失败后重试同一调用是合法的）；结果变化的轮次不计入（轮询单元格值等场景）。
    /// </summary>
    public class ToolLoopDetector
    {
        /// <summary>Nudge 提示文案。AgentLoop 执行完本轮后作为临时 user 消息注入会话（不落库），供模型下一轮看到。</summary>
        public const string NudgeMessage =
            "系统提示：你已连续多轮发起完全相同的工具调用，且每次结果完全相同。不要再次重复这些调用。" +
            "请基于已获得的信息直接完成任务；如果信息不足以决定，请直接向用户提出一个明确的澄清问题并结束本轮回复。";

        // 已完成 NudgeThreshold 轮「调用+结果」完全相同、当前又收到相同调用 → Nudge；Nudge 后再次出现 → Stop。
        private const int NudgeThreshold = 2;

        // 只保留最近若干轮的记录即可判定（尾部连续计数），防止长会话下无限增长。
        private const int KeepRounds = 8;

        private class RoundRecord
        {
            public string CallSig;
            public string ResultSig;
            public bool AnyError;
        }

        private readonly List<RoundRecord> _completed = new List<RoundRecord>();
        private string _pendingCallSig; // OnCallsReceived 记录，OnRoundCompleted 配对入账
        private string _nudgedSig;      // 已 Nudge 过的调用签名；同一签名只提示一次，之后直接 Stop

        /// <summary>
        /// 每轮收到 assistant 工具调用后、执行前调用。
        /// </summary>
        public LoopAction OnCallsReceived(IReadOnlyList<ToolCall> calls)
        {
            if (calls == null || calls.Count == 0) return LoopAction.None;

            var sig = ComputeCallSignature(calls);
            _pendingCallSig = sig;

            // 从尾部数连续「签名相同 && 无错 && 结果一致」的已完成轮数
            int streak = 0;
            string refResult = null;
            for (int i = _completed.Count - 1; i >= 0; i--)
            {
                var r = _completed[i];
                if (r.CallSig != sig || r.AnyError) break;
                if (refResult == null) refResult = r.ResultSig;
                else if (r.ResultSig != refResult) break;
                streak++;
            }

            if (streak < NudgeThreshold) return LoopAction.None;
            if (_nudgedSig == sig) return LoopAction.Stop;
            _nudgedSig = sig;
            return LoopAction.Nudge;
        }

        /// <summary>
        /// 本轮全部工具执行完后调用。llmResults 为回喂模型的 LLM 侧结果串（按调用顺序）。
        /// </summary>
        public void OnRoundCompleted(IReadOnlyList<string> llmResults, bool anyError)
        {
            // 结果与调用签名对称地排序后拼接：轮内调用顺序不同（结果顺序随之不同）的
            // 等价轮次不会因结果顺序被误判为不同。
            var sig = new System.Text.StringBuilder();
            if (llmResults != null)
            {
                foreach (var r in llmResults.OrderBy(x => x ?? "", StringComparer.Ordinal))
                    sig.Append(r ?? "").Append('\u0001');
            }

            _completed.Add(new RoundRecord
            {
                CallSig = _pendingCallSig ?? "",
                ResultSig = sig.ToString(),
                AnyError = anyError
            });
            if (_completed.Count > KeepRounds)
                _completed.RemoveAt(0);
        }

        /// <summary>
        /// 调用签名：轮内每个「工具名(归一化参数)」排序后拼接。tool_call_id 不参与（每轮必不同）。
        /// </summary>
        private static string ComputeCallSignature(IReadOnlyList<ToolCall> calls)
        {
            var parts = new List<string>(calls.Count);
            foreach (var tc in calls)
            {
                var name = tc?.Function?.Name ?? "";
                parts.Add(name + "(" + CanonicalizeArguments(tc?.Function?.Arguments) + ")");
            }
            parts.Sort(StringComparer.Ordinal);
            return string.Join(";", parts);
        }

        /// <summary>
        /// 参数归一化：解析成字典后按键排序序列化——键序不同/空白差异的等价参数视为相同调用。
        /// 解析失败（非 JSON 对象）回退原始串兜底。
        /// </summary>
        private static string CanonicalizeArguments(string json)
        {
            if (string.IsNullOrEmpty(json)) return "{}";
            var dict = MeaiMapper.ParseArgumentsToDict(json);
            if (dict.Count == 0) return json.Trim();
            return WriteCanonical(dict);
        }

        /// <summary>递归写规范 JSON：所有对象层按键排序，数组保序，数值/布尔/字符串按系统不变式序列化。</summary>
        private static string WriteCanonical(object? value)
        {
            switch (value)
            {
                case null:
                    return "null";
                case IDictionary<string, object?> dict:
                    return "{" + string.Join(",",
                        dict.Keys.OrderBy(k => k, StringComparer.Ordinal)
                            .Select(k => JsonSerializer.Serialize(k) + ":" + WriteCanonical(dict[k]))) + "}";
                case IEnumerable seq when !(value is string):
                    return "[" + string.Join(",", seq.Cast<object?>().Select(WriteCanonical)) + "]";
                default:
                    return JsonSerializer.Serialize(value);
            }
        }
    }
}
