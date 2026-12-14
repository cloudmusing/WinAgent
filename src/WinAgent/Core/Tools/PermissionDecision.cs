namespace WinAgent.Core.Tools
{
    /// <summary>
    /// 权限决策三态。求值优先级 Deny > Ask > Allow。
    /// </summary>
    public enum PermissionDecision
    {
        /// <summary>允许执行,不弹窗。</summary>
        Allow,
        /// <summary>需弹窗询问用户。</summary>
        Ask,
        /// <summary>拒绝,返回 error 回喂模型。</summary>
        Deny
    }

    /// <summary>
    /// 弹窗用户选择结果。
    /// </summary>
    public enum PermissionPromptResult
    {
        /// <summary>本次允许,不持久化。</summary>
        Allow,
        /// <summary>允许并写入 Permissions.Allow 持久化。</summary>
        AllowAndRemember,
        /// <summary>拒绝,原因回喂模型。</summary>
        Deny,
        /// <summary>拒绝并附用户留言（ZCode「告诉模型接下来应该怎么做…」），留言回喂模型。</summary>
        DenyWithFeedback
    }

    /// <summary>
    /// 权限弹窗裁决（2026-10-12 ZCode 弹窗改版）：选择结果之外携带可选用户留言
    /// （仅 DenyWithFeedback 有值）。回调签名从裸枚举升级为本类——弹窗的
    /// 「告诉模型接下来应该怎么做…」选项需要把自由文本带回 AgentLoop 回喂模型。
    /// </summary>
    public sealed class PermissionPromptVerdict
    {
        public PermissionPromptResult Result { get; set; }
        /// <summary>用户给模型的指示（DenyWithFeedback 时非空；其余结果为 null）。</summary>
        public string Feedback { get; set; }
        public static PermissionPromptVerdict Of(PermissionPromptResult result)
            => new PermissionPromptVerdict { Result = result };
    }
}
