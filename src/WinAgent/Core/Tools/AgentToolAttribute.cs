using System;

namespace WinAgent.Core.Tools
{
    [AttributeUsage(AttributeTargets.Method)]
    public class AgentToolAttribute : Attribute
    {
        public string Name { get; }
        public string Description { get; }
        public bool Destructive { get; set; }
        public bool NeedsWrite { get; set; }

        public AgentToolAttribute(string name, string description)
        {
            Name = name;
            Description = description;
        }

        /// <summary>
        /// 是否为纯只读查询工具 (无副作用, 不修改工作簿)。
        /// 派生自 Destructive 和 NeedsWrite: 两者都为 false 时为只读。
        /// SystemDomain/StrongAsk（若标）恒非只读——外部资产写即使误标 NeedsWrite=false 也不许在
        /// read-only 档被当只读放行（防御配置错误的兜底，P2 评审加固）。
        /// </summary>
        public bool IsReadOnly => !Destructive && !NeedsWrite && !SystemDomain && !StrongAsk;

        /// <summary>
        /// 工具在 agent worker 线程直接执行，不经 UI/STA 派发（2026-09-14 子智能体一期）。
        /// 默认 false：触及 UI/STA 亲缘对象的工具必须在 STA 执行。仅用于纯编排/网络型长执行工具
        /// （如子智能体委派——内部跑多轮 LLM 流式循环，占住 STA 会冻结宿主 UI；
        /// 其内部如需 COM，由子循环经 uiMarshal 单独派发，STA 届时空闲可泵消息）。
        /// 见 AgentLoop.ExecuteToolAsync 的 off-STA 分支与 ToolDispatcher.InvokeOffSta。
        /// </summary>
        public bool RunsOffSta { get; set; }

        /// <summary>
        /// 必问工具（2026-10-02，ZCode alwaysAsk 同款）：任何权限模式（含全自动）、任何
        /// 记忆/放行规则都不可绕过，每次调用必弹审批——只有 config deny（更强）排在它前面。
        /// 钉在"一旦执行无法挽回且波及面大"的工具上（如递归删除）。
        /// </summary>
        public bool AlwaysAsk { get; set; }

        /// <summary>
        /// 系统域写工具（OS 维护 P2，2026-10-06）：修改 OS 状态（服务/计划任务/注册表/还原点）。
        /// 权限语义介于 NeedsWrite 与 AlwaysAsk 之间：任何档位（含 auto 全放行、记忆/放行规则）
        /// 都弹卡，但允许 headless 经 --allow-system 显式开口（AllowSystemWrites 进程内置位，
        /// 不入盘）。与 AlwaysAsk 的区别=存在受控开口；决策链位置在 AlwaysAsk 门之后、
        /// read-only 分支之前（read-only 档自然落 Deny）。
        /// </summary>
        public bool SystemDomain { get; set; }

        /// <summary>
        /// 强审批域工具（SQL 工作台 P1，2026-10-23 方案 v2 §4.0）：对工作区之外的活资产执行写
        /// （当前=sql_execute 以用户连接身份写数据库）。与 SystemDomain 同位机制（0.9x 门压过
        /// auto 全放行/记忆/放行规则，任何档位含 GUI auto 恒弹卡），但**无受控开口**——headless
        /// 侧回调直接 Deny（SQL 写是 GUI 面板场景，--allow-system 不覆盖）；GUI 侧豁免
        /// "始终允许"（记忆永不沉淀）。StrongAskCategory 提供卡上文案类别。
        /// </summary>
        public bool StrongAsk { get; set; }

        /// <summary>StrongAsk 的文案类别（如"数据库写操作"）；空=通用文案。</summary>
        public string StrongAskCategory { get; set; }

        /// <summary>
        /// 文件编辑类工具（2026-10-02，ZCode capability permissionName="edit"+workspace 同款）：
        /// 写/改/建工作区文件的工具。仅「自动编辑」模式据此放行——命令执行/删除不在此列，
        /// 这是 ZCode「自动编辑 ≠ 放开一切」的分档核心。
        /// </summary>
        public bool FileEdit { get; set; }

        /// <summary>
        /// 工具执行超时秒数（0=沿用 AgentConfig.ToolExecutionTimeoutSeconds 全局默认）。
        /// 全局默认 30s 会掐死内部跑多轮 LLM 的委派类工具——此类工具声明独立分钟级预算。
        /// </summary>
        public int TimeoutSeconds { get; set; }

        /// <summary>
        /// 运行时超时参数名（如 "timeoutSeconds"）：AgentLoop 外层超时在 attribute TimeoutSeconds
        /// 之外，再读该参数的实际值抬高预算（ParseArgs 已回填参数默认值，省略参数时取到的即默认）。
        /// 用于自带引擎级超时参数的工具（JS 沙箱类）——引擎预算和外层预算分属两层，外层若仍按
        /// 全局 30s 掐断，模型显式请求的长预算形同虚设（2026-09-21 实证：模型传 timeoutSeconds=110，
        /// 外层 30s 砍断，模型困惑"为何 30s 超时"浪费轮次）。钳 [5,120] 与引擎侧区间一致，只抬不降。
        /// </summary>
        public string TimeoutParamName { get; set; }
    }

    [AttributeUsage(AttributeTargets.Parameter)]
    public class AgentParamAttribute : Attribute
    {
        public string Description { get; set; } = "";
        public bool Required { get; set; }

        /// <summary>
        /// 参数保留在 C# 签名（执行路径不变）但不进 LLM schema（B2 参数卫生）。
        /// 用于模型几乎不用、且有更优替代写法的参数（如 workbookIndex vs workbookName）——
        /// 隐藏只是"不占 schema token"，ToolDispatcher 反射调用仍兼容。
        /// </summary>
        public bool Hidden { get; set; }
    }
}
