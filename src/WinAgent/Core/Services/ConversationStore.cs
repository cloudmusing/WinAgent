using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using WinAgent.Core.Llm;

namespace WinAgent.Core.Services
{
    public class ConversationHeader
    {
        public long Id { get; set; }
        public string Title { get; set; }
        public string ModelId { get; set; }
        public string Filename { get; set; }
        public DateTime UpdatedAt { get; set; }
        public int MessageCount { get; set; }
        // ── 会话级聚合列（会话轨迹 P1-4；回填+增量维护，轨迹列表 O(1) 读取）──
        /// <summary>完整轮数（stats 块计数；中断轮不含，口径"仅完整轮"）。</summary>
        public int Turns { get; set; }
        public double TotalMs { get; set; }
        public long TotalInputTokens { get; set; }
        public long TotalCompletionTokens { get; set; }
        public int ToolCalls { get; set; }
        /// <summary>失败 tool 消息计数（IsToolError 三格式+拒绝 JSON 口径；旧数据为字符串前缀近似）。</summary>
        public int ErrorCount { get; set; }
    }

    /// <summary>
    /// 轨迹事件行（trajectory_events 表，2026-09-24 dsh 复刻）。
    /// kind：system（系统提示词快照/更新）| context（上下文注入：live-context/技能/复读提醒）
    /// | compacted（上下文压缩）| subtool（子智能体调度：工具调用/结束）。
    /// 只供轨迹视图消费，永不回喂模型。
    /// </summary>
    public sealed class TrajectoryEventRecord
    {
        public long Id { get; set; }
        public long ConversationId { get; set; }
        public string Kind { get; set; }
        /// <summary>短标题（系统提示词/实时上下文注入/上下文已压缩/子工具名）。</summary>
        public string Title { get; set; }
        /// <summary>单行预览（表格内容列直接可用）。</summary>
        public string Preview { get; set; }
        /// <summary>完整载荷。system 首事件=提示词全文，更新事件=null（防 DB 膨胀）；subtool=结果摘要。</summary>
        public string Payload { get; set; }
        /// <summary>JSON 元数据：{hash}（system 去重）/ {ms,err}（subtool 耗时与失败）。</summary>
        public string Meta { get; set; }
        public DateTime? CreatedAt { get; set; }
    }

    /// <summary>文件层分组聚合（会话管理 P1：ListFileGroups 产物）。</summary>
    public sealed class ConversationFileGroup
    {
        public string Filename { get; set; }
        public int ConversationCount { get; set; }
        public long TotalMessages { get; set; }
        public DateTime? LastUpdatedAt { get; set; }
    }

    /// <summary>
    /// 跨文件会话搜索命中（会话管理 P1：SearchSessionsGlobal 产物）。
    /// 红线：Snippet/Title 来自 content 列（UI 视图、真实值）——仅限本地 UI 消费，
    /// 禁止接入 SessionTools/模型上下文（工具侧必须继续走 llm_content 纪律）。
    /// </summary>
    public sealed class SessionSearchHit
    {
        public long ConversationId { get; set; }
        public string Filename { get; set; }
        public string Title { get; set; }
        public DateTime? UpdatedAt { get; set; }
        /// <summary>命中处前后截取的摘要（assistant 命中从解析后 text 块提取，禁裸 JSON 噪声）。</summary>
        public string Snippet { get; set; }
        /// <summary>"title" | "user" | "assistant"。</summary>
        public string MatchSource { get; set; }
    }

    public class StoredMessage
    {
        public long Id { get; set; }
        public int Seq { get; set; }
        public string Role { get; set; }
        public string Content { get; set; }
        public string ToolCallsJson { get; set; }
        public string ToolCallId { get; set; }
        public string Name { get; set; }
        public string ReasoningContent { get; set; }
        public bool IsError { get; set; }
        public DateTime? CreatedAt { get; set; }
        /// <summary>LLM 视图内容（隐私过滤后）。null 表示未使用双持久化（旧数据回退到 Content）。</summary>
        public string LlmContent { get; set; }
        /// <summary>
        /// 别名映射 JSON（形如 {"真实值":"SYN_N"}），仅 tool 消息携带。
        /// 重载对话时由 PrivacyPipeline.LoadAliasMaps 精确重建 LABEL→真实值，零猜测。
        /// 本字段仅存本地 DB，永不进 llm_content/云端。null 表示旧数据或无别名产生。
        /// </summary>
        public string AliasMap { get; set; }
        /// <summary>
        /// 本条 tool 消息的元数据 JSON（messages.meta 列，形如 {"ms":1234,"err":true}）。
        /// ms=纯执行耗时（权限/渲染屏障不计），err=失败（与 is_error 同口径）。
        /// 纪律：未来新增任何非数值键（工具名/错误摘要等）必须同步接入 CredentialRedactor。
        /// null = 旧数据或未记录。
        /// </summary>
        public string Meta { get; set; }
        /// <summary>
        /// user 消息的附件展示元数据 JSON（messages.attachments 列，2026-11-04 折叠展开标准机制：
        /// [{title,filePath,kind}]——气泡附件行点击预览/回放重建用）。落库前过 CredentialRedactor
        /// （路径+标题=非数值键，alias_map 同款纪律）。null = 旧数据或无附件。
        /// </summary>
        public string Attachments { get; set; }

        public ChatMessage ToChatMessage()
        {
            var content = Content ?? "";
            // Detect blocks JSON format: extract text+thinking+tool_use from blocks array
            if (content.StartsWith("[") && Role == "assistant")
            {
                try
                {
                    using var doc = JsonDocument.Parse(content);
                    var sbText = new StringBuilder();
                    var sbThinking = new StringBuilder();
                    List<ToolCall> toolCalls = null;
                    foreach (var el in doc.RootElement.EnumerateArray())
                    {
                        var type = el.GetProperty("type").GetString();
                        switch (type)
                        {
                            case "thinking":
                                sbThinking.Append(el.GetProperty("thinking").GetString());
                                break;
                            case "text":
                                sbText.Append(el.GetProperty("text").GetString());
                                break;
                            case "tool_use":
                                if (toolCalls == null) toolCalls = new List<ToolCall>();
                                toolCalls.Add(new ToolCall
                                {
                                    Id = el.GetProperty("id").GetString() ?? "",
                                    Function = new FunctionCall
                                    {
                                        Name = el.GetProperty("name").GetString() ?? "",
                                        // 2026-10-03 修复：input 是"字符串化的 JSON"（双编码）——GetRawText 产出
                                        // 带引号转义外壳，回放链（HistoryMessageBuilder 字典路径→工具卡参数→
                                        // 文件编辑卡"查看改动"）拿不到 oldString/newString/content → 空 diff。
                                        // 字符串元素取内层文本；对象元素维持 GetRawText。
                                        Arguments = el.TryGetProperty("input", out var input)
                                            ? (input.ValueKind == JsonValueKind.String ? input.GetString() : input.GetRawText())
                                            : "{}"
                                    }
                                });
                                break;
                        }
                    }
                    return new ChatMessage
                    {
                        Role = Role,
                        Content = sbText.ToString(),
                        ToolCallId = ToolCallId,
                        Name = Name,
                        ReasoningContent = sbThinking.ToString(),
                        ToolCalls = toolCalls
                    };
                }
                catch { }
            }
            return new ChatMessage
            {
                Role = Role,
                Content = content,
                ToolCalls = ToolCallsJson != null ? ParseToolCalls(ToolCallsJson) : null,
                ToolCallId = ToolCallId,
                Name = Name,
                ReasoningContent = ReasoningContent
            };
        }

        /// <summary>
        /// 为 LLM resume 生成 ChatMessage：优先使用 llm_content（隐私过滤后），
        /// null 则回退到 Content（兼容旧数据）。
        /// </summary>
        public ChatMessage ToChatMessageForLlm()
        {
            // 对于 tool 消息，优先使用 LlmContent
            if (Role == "tool" && !string.IsNullOrEmpty(LlmContent))
            {
                return new ChatMessage
                {
                    Role = Role,
                    Content = LlmContent,
                    ToolCallId = ToolCallId,
                    Name = Name
                };
            }
            // user 消息：附件注入的 LLM 视图（2026-10-05 ZCode 口径：@/芯片引用正文跨轮保留——
            // content 列是紧凑 UI 形态，llm_content 列是发送时的完整输入）。回退 Content（旧数据/无引用轮）。
            // 图片（2026-10-05）：llm_content 里的 "[attached image: 路径]" 标记行在重载时从磁盘
            // 还原为 Images 部分（跨轮重发，与文件引用同口径）；标记行保留在文本里（模型可读的图注）。
            if (Role == "user" && !string.IsNullOrEmpty(LlmContent))
            {
                var msg = new ChatMessage { Role = Role, Content = LlmContent };
                var imagePaths = Llm.ImageAttachmentMarker.ExtractPaths(LlmContent);
                if (imagePaths.Count > 0)
                {
                    foreach (var p in imagePaths)
                    {
                        var part = Llm.ImagePart.FromFile(p);
                        if (part != null) (msg.Images ?? (msg.Images = new List<Llm.ImagePart>())).Add(part);
                    }
                }
                return msg;
            }
            // 对于 assistant 消息，优先用 LlmContent（含 LABEL）解析 blocks，确保 LLM 永不看到真实值
            if (Role == "assistant" && !string.IsNullOrEmpty(LlmContent) && LlmContent.StartsWith("["))
            {
                return ParseBlocksMessage(LlmContent);
            }
            // 其他情况（user/旧数据/无 LlmContent）走标准路径
            return ToChatMessage();
        }

        /// <summary>从 assistant blocks JSON 解析出 ChatMessage（text/thinking/tool_use）。</summary>
        private ChatMessage ParseBlocksMessage(string blocksJson)
        {
            // 复用 ToChatMessage 的 blocks 解析逻辑：临时把 content 当作解析源
            try
            {
                using var doc = JsonDocument.Parse(blocksJson);
                var sbText = new StringBuilder();
                var sbThinking = new StringBuilder();
                List<ToolCall> toolCalls = null;
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    var type = el.GetProperty("type").GetString();
                    switch (type)
                    {
                        case "thinking":
                            sbThinking.Append(el.GetProperty("thinking").GetString());
                            break;
                        case "text":
                            sbText.Append(el.GetProperty("text").GetString());
                            break;
                        case "tool_use":
                            if (toolCalls == null) toolCalls = new List<ToolCall>();
                            toolCalls.Add(new ToolCall
                            {
                                Id = el.GetProperty("id").GetString() ?? "",
                                Function = new FunctionCall
                                {
                                    Name = el.GetProperty("name").GetString() ?? "",
                                    Arguments = el.TryGetProperty("input", out var input) ? input.GetRawText() : "{}"
                                }
                            });
                            break;
                    }
                }
                return new ChatMessage
                {
                    Role = Role,
                    Content = sbText.ToString(),
                    ToolCallId = ToolCallId,
                    Name = Name,
                    ReasoningContent = sbThinking.ToString(),
                    ToolCalls = toolCalls
                };
            }
            catch
            {
                return ToChatMessage();
            }
        }

        private static List<ToolCall> ParseToolCalls(string json)
        {
            try
            {
                return JsonSerializer.Deserialize<List<ToolCall>>(json,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>按轮分页读取结果（UI 历史窗专用，2026-10-08 历史分页方案
    /// docs/plans/2026-10-08-history-pagination.md）。</summary>
    public sealed class TurnPage
    {
        public List<StoredMessage> Rows { get; set; } = new List<StoredMessage>();
        /// <summary>本页之上还有更早轮次（存在早于本页最老 user 行的 user 行）。
        /// false = 已取尽，UI 不再触发前插。</summary>
        public bool HasMore { get; set; }
        /// <summary>本页最老 user 行 seq（下一页 LoadMessagesByTurns 的 beforeUserSeq
        /// 游标）。空页 = null。</summary>
        public long? OldestUserSeq { get; set; }
    }

    public static class ConversationStore
    {
        private static readonly object _dbLock = new object();
        private static SQLiteConnection _conn;
        // 非 readonly：UseTestDatabase 测试钩子须在 Initialize 前重定向路径（P1-6 可测性）。
        private static string DbDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinAgent");
        private static string DbPath = Path.Combine(DbDir, "conversations.db");

        /// <summary>
        /// 测试钩子：把库重定向到独立临时目录。必须在 Initialize 之前调用（_conn 已建后无效）；
        /// 测试结束须 Shutdown 再删目录（WAL 残留 -wal/-shm 会阻止删除）。
        /// </summary>
        internal static void UseTestDatabase(string dbDir)
        {
            DbDir = dbDir;
            DbPath = Path.Combine(DbDir, "conversations.db");
        }

        /// <summary>
        /// 外部宿主（WinAgent 等独立 harness）把库指到独立数据目录（如 %AppData%\WinAgent）。
        /// 必须在 Initialize 之前调用；与 UseTestDatabase 同一重定向路径，语义面向生产。
        /// </summary>
        public static void UseDatabaseDirectory(string dbDir)
        {
            if (string.IsNullOrWhiteSpace(dbDir)) return;
            DbDir = dbDir;
            DbPath = Path.Combine(DbDir, "conversations.db");
        }

        public static void Initialize()
        {
            try
            {
                Directory.CreateDirectory(DbDir);
                _conn = new SQLiteConnection($"Data Source={DbPath};Version=3;");
                _conn.Open();

                using (var cmd = _conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        PRAGMA foreign_keys = ON;
                        PRAGMA journal_mode = WAL;
                        -- 删除即永久：删除时零化腾出的空闲页，避免已删对话原文以明文残留库文件
                        -- （配合 DeleteXxx 后的 wal_checkpoint(TRUNCATE) 清掉 -wal 里的旧页影像）。
                        PRAGMA secure_delete = ON;

                        CREATE TABLE IF NOT EXISTS conversations (
                            id            INTEGER PRIMARY KEY AUTOINCREMENT,
                            title         TEXT NOT NULL DEFAULT '',
                            model_id      TEXT NOT NULL DEFAULT '',
                            filename      TEXT NOT NULL DEFAULT '',
                            created_at    TEXT NOT NULL DEFAULT (datetime('now')),
                            updated_at    TEXT NOT NULL DEFAULT (datetime('now')),
                            message_count INTEGER NOT NULL DEFAULT 0
                        );

                        CREATE TABLE IF NOT EXISTS messages (
                            id                INTEGER PRIMARY KEY AUTOINCREMENT,
                            conversation_id   INTEGER NOT NULL,
                            seq               INTEGER NOT NULL,
                            role              TEXT NOT NULL,
                            content           TEXT NOT NULL DEFAULT '',
                            tool_calls_json   TEXT,
                            tool_call_id      TEXT,
                            name              TEXT,
                            reasoning_content TEXT,
                            is_error          INTEGER NOT NULL DEFAULT 0,
                            llm_content       TEXT,
                            FOREIGN KEY (conversation_id) REFERENCES conversations(id) ON DELETE CASCADE
                        );

                        CREATE UNIQUE INDEX IF NOT EXISTS idx_messages_conv_seq ON messages(conversation_id, seq);
                        CREATE INDEX IF NOT EXISTS idx_conversations_file_updated ON conversations(filename, updated_at DESC);

                        -- 会话轨迹事件流（2026-09-24 dsh 复刻）：模型所见全量事件的仅追加日志——
                        -- 系统提示词快照/更新、上下文注入（live-context/技能/复读提醒）、上下文压缩、
                        -- 子智能体调度过程。独立于 messages 表：绝不进入 LLM 请求重放路径
                        -- （OnLoadConversation/ToChatMessageForLlm 均不读此表），只供轨迹视图消费。
                        -- created_at 用毫秒精度（C# UTC 写入）：同秒内排在 messages 行（秒精度）之后，
                        -- 与因果序一致（user 消息先落库，随后才是其附带的注入事件）。
                        CREATE TABLE IF NOT EXISTS trajectory_events (
                            id              INTEGER PRIMARY KEY AUTOINCREMENT,
                            conversation_id INTEGER NOT NULL,
                            kind            TEXT NOT NULL,
                            title           TEXT NOT NULL DEFAULT '',
                            preview         TEXT NOT NULL DEFAULT '',
                            payload         TEXT,
                            meta            TEXT,
                            created_at      TEXT NOT NULL DEFAULT (datetime('now')),
                            FOREIGN KEY (conversation_id) REFERENCES conversations(id) ON DELETE CASCADE
                        );
                        CREATE INDEX IF NOT EXISTS idx_traj_events_conv ON trajectory_events(conversation_id, id);
                    ";
                    cmd.ExecuteNonQuery();
                }

                // Migration: add created_at to messages if missing
                try
                {
                    using (var mig = _conn.CreateCommand())
                    {
                        mig.CommandText = "ALTER TABLE messages ADD COLUMN created_at TEXT NOT NULL DEFAULT '';";
                        mig.ExecuteNonQuery();
                    }
                }
                catch { /* column already exists */ }

                // Migration: add llm_content column for dual-view persistence (ADR v2.2 Phase 2)
                // content = UI view (raw tool result), llm_content = LLM view (privacy-filtered)
                try
                {
                    using (var mig = _conn.CreateCommand())
                    {
                        mig.CommandText = "ALTER TABLE messages ADD COLUMN llm_content TEXT;";
                        mig.ExecuteNonQuery();
                    }
                }
                catch { /* column already exists */ }

                // Migration: add alias_map column for privacy label-map persistence (PrivacyPipeline).
                // tool 消息携带别名映射 JSON（{"真实值":"SYN_N"}），重载时精确重建，免反推猜测。
                try
                {
                    using (var mig = _conn.CreateCommand())
                    {
                        mig.CommandText = "ALTER TABLE messages ADD COLUMN alias_map TEXT;";
                        mig.ExecuteNonQuery();
                    }
                }
                catch { /* column already exists */ }

                // 会话轨迹 P1-3：messages.meta 列（单工具耗时/失败口径，纯数值 JSON，免 Redact）。
                try
                {
                    using (var mig = _conn.CreateCommand())
                    {
                        mig.CommandText = "ALTER TABLE messages ADD COLUMN meta TEXT;";
                        mig.ExecuteNonQuery();
                    }
                }
                catch { /* column already exists */ }

                // 折叠展开标准机制（2026-11-04）：messages.attachments 列（user 消息附件展示元数据 JSON，
                // 写入前过 CredentialRedactor——路径+标题非数值键）。
                try
                {
                    using (var mig = _conn.CreateCommand())
                    {
                        mig.CommandText = "ALTER TABLE messages ADD COLUMN attachments TEXT;";
                        mig.ExecuteNonQuery();
                    }
                }
                catch { /* column already exists */ }

                // 会话轨迹 P1-4：conversations 会话级聚合列（历史列表 O(1) 读取，回填+增量维护）。
                // 逐列独立迁移：批处理多语句在"部分列已存在"时整批失败，剩余列永远加不上。
                foreach (var aggCol in new[]
                {
                    "ALTER TABLE conversations ADD COLUMN turns INTEGER NOT NULL DEFAULT 0",
                    "ALTER TABLE conversations ADD COLUMN total_ms REAL NOT NULL DEFAULT 0",
                    "ALTER TABLE conversations ADD COLUMN total_input_tokens INTEGER NOT NULL DEFAULT 0",
                    "ALTER TABLE conversations ADD COLUMN total_completion_tokens INTEGER NOT NULL DEFAULT 0",
                    "ALTER TABLE conversations ADD COLUMN tool_calls INTEGER NOT NULL DEFAULT 0",
                    "ALTER TABLE conversations ADD COLUMN error_count INTEGER NOT NULL DEFAULT 0"
                })
                {
                    try
                    {
                        using (var mig = _conn.CreateCommand())
                        {
                            mig.CommandText = aggCol;
                            mig.ExecuteNonQuery();
                        }
                    }
                    catch { /* column already exists */ }
                }

                // P1-11 修复:一次性迁移改用 PRAGMA user_version 标记,DELETE 加 WHERE 只删旧格式行。
                // 旧代码:有 if(count>0) 守卫但 DELETE FROM messages/conversations 无 WHERE,
                // 单条假阳性(任一旧格式 assistant)就会清空全部消息+孤立所有会话,数据损失惨重。
                // 现在:user_version<1 时执行,DELETE 只删匹配旧格式的行(WHERE 与 SELECT 完全一致),
                // 不再删 conversations 全表;孤立会话由 GC 逻辑另行清理(本批不做)。执行后置 user_version=1。
                try
                {
                    long ver = 0;
                    using (var verCmd = _conn.CreateCommand())
                    {
                        verCmd.CommandText = "PRAGMA user_version";
                        ver = (long)verCmd.ExecuteScalar();
                    }
                    if (ver < 1)
                    {
                        using (var del = _conn.CreateCommand())
                        {
                            // WHERE 必须与原 COUNT SELECT 完全一致,只删旧格式 assistant 行。
                            del.CommandText = @"DELETE FROM messages
                                WHERE role = 'assistant' AND (reasoning_content IS NOT NULL OR content NOT LIKE '[%')";
                            int removed = del.ExecuteNonQuery();
                            if (removed > 0)
                                AppLogger.Info($"Cleared {removed} old-format assistant messages for new blocks format");
                        }
                        // 标记迁移完成,后续启动不再执行。
                        using (var setVer = _conn.CreateCommand())
                        {
                            setVer.CommandText = "PRAGMA user_version = 1";
                            setVer.ExecuteNonQuery();
                        }
                    }
                }
                catch { }

                // 会话轨迹 P1-4 存量回填（user_version<2）：轻量 SELECT 流式扫（仅 role/is_error/content，
                // 不走 LoadMessages 全列加载），解析 stats/tool_use/失败计数后 UPDATE 写绝对值（幂等重跑）；
                // 整个回填+置 user_version 包单事务（崩溃原子重来，不会半回填）。
                // 新库路径：上方 v1 迁移已置 user_version=1 → 此处空扫后置 2，天然衔接。
                try
                {
                    long ver2;
                    using (var verCmd = _conn.CreateCommand())
                    {
                        verCmd.CommandText = "PRAGMA user_version";
                        ver2 = (long)verCmd.ExecuteScalar();
                    }
                    if (ver2 >= 1 && ver2 < 2)
                        BackfillAggregates();
                }
                catch (Exception ex) { AppLogger.Error($"[Trajectory] 回填失败(下次启动重试): {ex.Message}"); }

                // 会话管理 P1 哨兵归一（user_version<3）：历史未保存簿会话以 "Book1" 类裸名
                // （无路径分隔符）落库，文件层会堆积临时名组——统一迁移到 "(none)" 共享哨兵桶。
                // 已保存簿 FullName 恒含 '\\'；'' 空串组保持独立（NULL/default 语义，VM 层映射 "(none)"）。
                try
                {
                    long ver3;
                    using (var verCmd = _conn.CreateCommand())
                    {
                        verCmd.CommandText = "PRAGMA user_version";
                        ver3 = (long)verCmd.ExecuteScalar();
                    }
                    if (ver3 >= 2 && ver3 < 3)
                    {
                        using (var tx = _conn.BeginTransaction())
                        {
                            int moved = 0;
                            using (var mig = _conn.CreateCommand())
                            {
                                mig.CommandText = "UPDATE conversations SET filename = '(none)' WHERE filename <> '' AND filename <> '(none)' AND instr(filename, '\\') = 0";
                                moved = mig.ExecuteNonQuery();
                            }
                            using (var setVer = _conn.CreateCommand())
                            {
                                setVer.CommandText = "PRAGMA user_version = 3";
                                setVer.ExecuteNonQuery();
                            }
                            tx.Commit();
                            if (moved > 0)
                                AppLogger.Info($"[SessionManager] 哨兵归一：{moved} 条临时名会话迁至 (none)");
                        }
                    }
                }
                catch (Exception ex) { AppLogger.Error($"[SessionManager] 哨兵归一迁移失败(下次启动重试): {ex.Message}"); }

                AppLogger.Info($"ConversationStore initialized: {DbPath}");
            }
            catch (Exception ex)
            {
                AppLogger.Error($"ConversationStore init failed: {ex.Message}");
            }
        }

        public static void Shutdown()
        {
            lock (_dbLock)
            {
                try { _conn?.Close(); } catch { }
                _conn = null;
            }
        }

        /// <summary>
        /// 存量聚合回填（P1-4）。Initialize 在 user_version∈[1,2) 时调用；测试直调验证幂等。
        /// 轻量 SELECT（仅 role/content，不走 LoadMessages 全列加载）逐会话扫描 →
        /// 解析 stats/tool_use/失败计数 → UPDATE 写绝对值（幂等重跑）；
        /// 与置 user_version=2 同事务，崩溃原子重来、不会半回填。
        /// </summary>
        internal static void BackfillAggregates()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            int convCount = 0;
            using (var tx = _conn.BeginTransaction())
            {
                var convIds = new List<long>();
                using (var idCmd = _conn.CreateCommand())
                {
                    idCmd.CommandText = "SELECT id FROM conversations";
                    using (var reader = idCmd.ExecuteReader())
                    {
                        while (reader.Read()) convIds.Add(reader.GetInt64(0));
                    }
                }

                foreach (var cid in convIds)
                {
                    int turns = 0, toolCalls = 0, errorCount = 0;
                    double totalMs = 0;
                    long totalIn = 0, totalOut = 0;
                    using (var scan = _conn.CreateCommand())
                    {
                        scan.CommandText = @"SELECT role, content FROM messages
                            WHERE conversation_id = @cid AND role IN ('assistant','tool')
                            ORDER BY seq";
                        scan.Parameters.AddWithValue("@cid", cid);
                        using (var reader = scan.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var role = reader.GetString(0);
                                var content = reader.IsDBNull(1) ? "" : reader.GetString(1);
                                if (role == "assistant")
                                {
                                    int tu = ConversationJson.SummarizeBlocks(content, out var stats);
                                    toolCalls += tu;
                                    if (stats != null)
                                    {
                                        turns++;
                                        totalMs += stats.DurationMs;
                                        // TotalInputTokens 旧数据=0，回退 PromptTokens（TurnStats 既有回退惯例）
                                        totalIn += stats.TotalInputTokens > 0
                                            ? stats.TotalInputTokens : stats.PromptTokens;
                                        totalOut += stats.CompletionTokens;
                                    }
                                }
                                else if (ConversationJson.LooksLikeToolFailure(content))
                                {
                                    errorCount++;
                                }
                            }
                        }
                    }

                    using (var upd = _conn.CreateCommand())
                    {
                        upd.CommandText = @"UPDATE conversations SET
                            turns = @turns, total_ms = @ms, total_input_tokens = @tin,
                            total_completion_tokens = @tout, tool_calls = @tc, error_count = @err
                            WHERE id = @cid";
                        upd.Parameters.AddWithValue("@turns", turns);
                        upd.Parameters.AddWithValue("@ms", totalMs);
                        upd.Parameters.AddWithValue("@tin", totalIn);
                        upd.Parameters.AddWithValue("@tout", totalOut);
                        upd.Parameters.AddWithValue("@tc", toolCalls);
                        upd.Parameters.AddWithValue("@err", errorCount);
                        upd.Parameters.AddWithValue("@cid", cid);
                        upd.ExecuteNonQuery();
                    }
                    convCount++;
                }

                using (var setVer = _conn.CreateCommand())
                {
                    setVer.CommandText = "PRAGMA user_version = 2";
                    setVer.ExecuteNonQuery();
                }
                tx.Commit();
            }
            sw.Stop();
            AppLogger.Info($"[Trajectory] 存量聚合回填完成: {convCount} 会话, {sw.ElapsedMilliseconds}ms");
        }

        /// <summary>测试钩子：直执行 SQL（伪造存量数据/改 user_version）。仅测试程序集可见。</summary>
        internal static void ExecuteNonQueryForTests(string sql)
        {
            lock (_dbLock)
            {
                using (var cmd = _conn.CreateCommand())
                {
                    cmd.CommandText = sql;
                    cmd.ExecuteNonQuery();
                }
            }
        }

        /// <summary>测试钩子：改写 PRAGMA user_version（重触发回填的幂等验证）。</summary>
        internal static void SetUserVersionForTests(int version) =>
            ExecuteNonQueryForTests($"PRAGMA user_version = {version}");

        public static long CreateConversation(string modelId, string filename)
        {
            lock (_dbLock)
            {
                using (var cmd = _conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        INSERT INTO conversations (model_id, filename)
                        VALUES (@modelId, @filename);
                        SELECT last_insert_rowid();";
                    cmd.Parameters.AddWithValue("@modelId", modelId ?? "");
                    cmd.Parameters.AddWithValue("@filename", filename ?? "");
                    return (long)cmd.ExecuteScalar();
                }
            }
        }

        public static void AppendMessage(long conversationId, ChatMessage msg, bool isError = false, string contentForUi = null, string aliasMapJson = null, string attachmentsJson = null)
        {
            if (msg == null) return;

            // Auto-detect error from content prefix
            if (!isError && msg.Role == "tool" && msg.Content != null && msg.Content.StartsWith("[ERROR]"))
                isError = true;
            // 会话轨迹 P1：AgentLoop 透传的宽口径失败（三格式+拒绝 JSON）——与上面前缀检测取并集。
            bool effectiveError = isError || (msg.Role == "tool" && msg.IsToolError == true);

            // 双持久化：content 存 UI 视图（原始），llm_content 存 LLM 视图（过滤后）
            // contentForUi 非空时用于 content 列；msg.Content 是 LLM 视图，存入 llm_content
            // WS5：四个落盘字段统一过 CredentialRedactor（连接串密码不进本地 DB；
            // tool_calls_json 为序列化后文本过滤，密码后紧跟 ; 或引号的常规形态精确命中）
            string uiContent = CredentialRedactor.Redact(contentForUi ?? msg.Content ?? "");
            string llmContent = CredentialRedactor.Redact(msg.Content ?? "");
            string tcJson = msg.ToolCalls != null && msg.ToolCalls.Count > 0
                ? CredentialRedactor.Redact(SafeJson.Serialize(msg.ToolCalls, false))
                : null;
            // 会话轨迹 P1-3：meta 列（纯数值/布尔 JSON，免 Redact）。null = 未记录（user 消息/无数据）。
            string metaJson = null;
            if (msg.Role == "tool" && (msg.ToolDurationMs.HasValue || msg.IsToolError.HasValue))
            {
                metaJson = msg.ToolDurationMs.HasValue
                    ? JsonSerializer.Serialize(new { ms = msg.ToolDurationMs.Value, err = msg.IsToolError == true }, ConversationJson.BlocksJsonOptions)
                    : JsonSerializer.Serialize(new { err = msg.IsToolError == true }, ConversationJson.BlocksJsonOptions);
            }

            lock (_dbLock)
            {
                using (var tx = _conn.BeginTransaction())
                using (var cmd = _conn.CreateCommand())
                {
                    // Get next seq
                    cmd.CommandText = "SELECT COALESCE(MAX(seq), -1) + 1 FROM messages WHERE conversation_id = @cid";
                    cmd.Parameters.AddWithValue("@cid", conversationId);
                    int seq = Convert.ToInt32(cmd.ExecuteScalar());

                    cmd.Parameters.Clear();
                    // alias_map 仅 tool 消息携带（PrivacyPipeline 产生的 LABEL 映射），仅本地，永不进云端
                    cmd.CommandText = @"
                        INSERT INTO messages (conversation_id, seq, role, content, tool_calls_json, tool_call_id, name, reasoning_content, is_error, created_at, llm_content, alias_map, meta, attachments)
                        VALUES (@cid, @seq, @role, @content, @tcJson, @tcId, @name, @reasoning, @isErr, datetime('now'), @llmContent, @aliasMap, @meta, @attachments)";
                    cmd.Parameters.AddWithValue("@cid", conversationId);
                    cmd.Parameters.AddWithValue("@seq", seq);
                    cmd.Parameters.AddWithValue("@role", msg.Role ?? "");
                    cmd.Parameters.AddWithValue("@content", uiContent);
                    cmd.Parameters.AddWithValue("@tcJson",
                        tcJson != null ? (object)tcJson : DBNull.Value);
                    cmd.Parameters.AddWithValue("@tcId", (object)msg.ToolCallId ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@name", (object)msg.Name ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@reasoning", CredentialRedactor.Redact(msg.ReasoningContent) ?? (object)DBNull.Value);
                    cmd.Parameters.AddWithValue("@isErr", effectiveError ? 1 : 0);
                    cmd.Parameters.AddWithValue("@llmContent", string.IsNullOrEmpty(llmContent) ? (object)DBNull.Value : llmContent);
                    cmd.Parameters.AddWithValue("@aliasMap", string.IsNullOrEmpty(aliasMapJson) ? (object)DBNull.Value : CredentialRedactor.Redact(aliasMapJson));
                    cmd.Parameters.AddWithValue("@meta", string.IsNullOrEmpty(metaJson) ? (object)DBNull.Value : metaJson);
                    // 附件展示元数据（折叠展开标准机制 2026-11-04）：路径+标题过 Redact（alias_map 同纪律）
                    cmd.Parameters.AddWithValue("@attachments", string.IsNullOrEmpty(attachmentsJson) ? (object)DBNull.Value : CredentialRedactor.Redact(attachmentsJson));
                    cmd.ExecuteNonQuery();

                    // Touch conversation + 会话轨迹聚合增量（SQL 相对自增，不做 C# 读改写）
                    cmd.Parameters.Clear();
                    cmd.CommandText = @"
                        UPDATE conversations
                        SET updated_at = datetime('now'), message_count = message_count + 1,
                            error_count = error_count + @errInc
                        WHERE id = @cid";
                    cmd.Parameters.AddWithValue("@errInc", effectiveError ? 1 : 0);
                    cmd.Parameters.AddWithValue("@cid", conversationId);
                    cmd.ExecuteNonQuery();

                    tx.Commit();
                }
            }
        }

        public static void AutoTitle(long conversationId, string userText)
        {
            if (string.IsNullOrEmpty(userText)) return;
            // P2-13:折叠换行(标题不应跨行) + 按文本元素截断(避免切代理对/emoji 中间产生乱码)。
            string normalized = userText.Replace("\r", "").Replace("\n", " ").Trim();
            string title;
            // 用 StringInfo 按文本元素(含代理对/组合字符)计数与截取,而非 Substring 按 char。
            var si = new StringInfo(normalized);
            title = si.LengthInTextElements > 60
                ? si.SubstringByTextElements(0, 60) + "..."
                : normalized;
            // 会话轨迹 P1-5（隐私审核发现）：标题落库补脱敏——search_sessions 把标题回传模型后，
            // 泄露面从本地 UI 扩到云端；对齐 AppendMessage 四字段 WS5 惯例。
            title = CredentialRedactor.Redact(title);

            lock (_dbLock)
            {
                using (var cmd = _conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        UPDATE conversations SET title = @title
                        WHERE id = @id AND (title = '' OR title IS NULL)";
                    cmd.Parameters.AddWithValue("@title", title);
                    cmd.Parameters.AddWithValue("@id", conversationId);
                    cmd.ExecuteNonQuery();
                }
            }
        }

        /// <summary>手动改名（侧栏右键「重命名」）：折行/脱敏与 AutoTitle 同口径，但无条件覆盖
        /// ——AutoTitle 只填空标题，手动名不能被后续自动命名冲掉。上限 120 文本元素（AutoTitle 是 60，
        /// 手输名常比首条消息截断长）。</summary>
        public static void RenameConversation(long conversationId, string title)
        {
            if (conversationId <= 0 || string.IsNullOrWhiteSpace(title)) return;
            string normalized = title.Replace("\r", "").Replace("\n", " ").Trim();
            var si = new StringInfo(normalized);
            if (si.LengthInTextElements > 120) normalized = si.SubstringByTextElements(0, 120);
            normalized = CredentialRedactor.Redact(normalized);

            lock (_dbLock)
            {
                using (var cmd = _conn.CreateCommand())
                {
                    cmd.CommandText = "UPDATE conversations SET title = @title WHERE id = @id";
                    cmd.Parameters.AddWithValue("@title", normalized);
                    cmd.Parameters.AddWithValue("@id", conversationId);
                    cmd.ExecuteNonQuery();
                }
            }
        }

        /// <summary>轮定稿（会话统计 P1）：给本轮最后一条 assistant 消息的 blocks JSON 追加 stats 块
        /// （text+metrics 双字段，旧版双向兼容约定——HistoryMessageBuilder/ConversationJson 已支持解析，
        /// ParseBlocksMessage 对 stats 块无 case 静默跳过，LLM 永不看到），并把 turns/total_ms/token 聚合
        /// 一次性入账。本 harness 的 AppendAssistant 恒不传 stats，聚合改由本方法集中承担
        /// （message_count/tool_calls 仍归 AppendAssistant，职责不重叠、无双重计数）。
        /// 守卫：目标行必须是本轮的（seq &gt; 该会话最后一条 user 消息的 seq）——本轮无 assistant 新行
        /// （空响应轮）时不入账，防 stats 误挂上一轮消息 + turns 重复入账；目标行已含 stats 块跳过；
        /// content/llm_content 非 blocks JSON 容错跳过（no-op + 日志）。updated_at 同步 bump。</summary>
        public static void CompleteTurnStats(long conversationId, string statsText, WinAgent.Core.Agent.TurnStats stats)
        {
            if (conversationId <= 0 || stats == null) return;
            var statsObj = new { type = "stats", text = statsText ?? "", metrics = stats };
            string statsJson = JsonSerializer.Serialize(statsObj, ConversationJson.BlocksJsonOptions);

            lock (_dbLock)
            {
                using (var tx = _conn.BeginTransaction())
                using (var cmd = _conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        SELECT id, content, llm_content FROM messages
                        WHERE conversation_id = @cid AND role = 'assistant'
                          AND seq > (SELECT COALESCE(MAX(seq), 0) FROM messages
                                     WHERE conversation_id = @cid AND role = 'user')
                        ORDER BY seq DESC LIMIT 1";
                    cmd.Parameters.AddWithValue("@cid", conversationId);
                    long msgId;
                    string content, llm;
                    using (var reader = cmd.ExecuteReader())
                    {
                        if (!reader.Read()) return;   // 本轮无 assistant 新行（空响应轮）：整体不入账
                        msgId = reader.GetInt64(0);
                        content = reader.IsDBNull(1) ? null : reader.GetString(1);
                        llm = reader.IsDBNull(2) ? null : reader.GetString(2);
                    }

                    bool okContent = AppendStatsToJson(content, statsJson, out string newContent);
                    bool okLlm = AppendStatsToJson(llm, statsJson, out string newLlm);
                    if (!okContent && !okLlm)
                    {
                        AppLogger.Warn($"[ConversationStore] CompleteTurnStats: 目标行非 blocks JSON 或已含 stats 块，跳过 conv={conversationId}");
                        return;
                    }

                    cmd.Parameters.Clear();
                    cmd.CommandText = okLlm
                        ? "UPDATE messages SET content = @content, llm_content = @llm WHERE id = @mid"
                        : "UPDATE messages SET content = @content WHERE id = @mid";
                    cmd.Parameters.AddWithValue("@content", okContent ? (object)newContent : (object)content ?? DBNull.Value);
                    if (okLlm) cmd.Parameters.AddWithValue("@llm", newLlm);
                    cmd.Parameters.AddWithValue("@mid", msgId);
                    cmd.ExecuteNonQuery();

                    cmd.Parameters.Clear();
                    cmd.CommandText = @"
                        UPDATE conversations SET
                            updated_at = datetime('now'),
                            turns = turns + 1,
                            total_ms = total_ms + @ms,
                            total_input_tokens = total_input_tokens + @tin,
                            total_completion_tokens = total_completion_tokens + @tout
                        WHERE id = @cid";
                    cmd.Parameters.AddWithValue("@ms", stats.DurationMs);
                    cmd.Parameters.AddWithValue("@tin", stats.TotalInputTokens > 0 ? stats.TotalInputTokens : stats.TotalPromptTokens);
                    cmd.Parameters.AddWithValue("@tout", stats.CompletionTokens);
                    cmd.Parameters.AddWithValue("@cid", conversationId);
                    cmd.ExecuteNonQuery();
                    tx.Commit();
                }
            }
        }

        /// <summary>todo_write 清单块落库（P2）：给本轮最后一条 assistant 的 blocks JSON 尾部追加
        /// {type:"todo", items:[...]}（AppendStatsToJson 同款追加语义：前缀原文保留、已含 todo
        /// 块跳过——每轮至多一块，轮末 FinalizeTurnStats 调用一次）。守卫与 CompleteTurnStats
        /// 同口径：目标行必须是本轮的（seq &gt; 最后一条 user 的 seq）。LLM 侧 ParseBlocksMessage
        /// 对 todo 无 case 自然不可见（与 stats 同口径，模型不读自己的历史清单）。</summary>
        public static void AppendTodoBlock(long conversationId, string itemsJson)
        {
            if (conversationId <= 0 || string.IsNullOrEmpty(itemsJson)) return;
            var todoObj = "{\"type\":\"todo\",\"items\":" + itemsJson + "}";
            lock (_dbLock)
            {
                try
                {
                    string content, llmContent; long rowId;
                    using (var cmd = _conn.CreateCommand())
                    {
                        cmd.CommandText = @"
                            SELECT id, content, llm_content FROM messages
                            WHERE conversation_id = @cid AND role = 'assistant'
                              AND seq > (SELECT COALESCE(MAX(seq), 0) FROM messages
                                         WHERE conversation_id = @cid AND role = 'user')
                            ORDER BY seq DESC LIMIT 1";
                        cmd.Parameters.AddWithValue("@cid", conversationId);
                        using (var rd = cmd.ExecuteReader())
                        {
                            if (!rd.Read()) return;
                            rowId = rd.GetInt64(0);
                            content = rd.IsDBNull(1) ? null : rd.GetString(1);
                            llmContent = rd.IsDBNull(2) ? null : rd.GetString(2);
                        }
                    }
                    string newContent = content, newLlm = llmContent;
                    var appended = AppendBlockToJson(content, todoObj, "todo", out newContent);
                    var appendedLlm = AppendBlockToJson(llmContent, todoObj, "todo", out newLlm);
                    if (!appended && !appendedLlm) return;
                    // 2026-10-03 修复：原语句多写了不存在的 updated_at 列（messages 表只有
                    // created_at）→ SQLite "SQL logic error" 被 catch 吞掉，todo 块从未落库
                    // （会话 127 实测：AppendTodoBlock failed: SQL logic error）。对齐
                    // CompleteTurnStats 的 UPDATE 列集（content/llm_content）。
                    using (var cmd2 = _conn.CreateCommand())
                    {
                        cmd2.CommandText = "UPDATE messages SET content = @c, llm_content = @l WHERE id = @id";
                        cmd2.Parameters.AddWithValue("@c", (object)newContent ?? DBNull.Value);
                        cmd2.Parameters.AddWithValue("@l", (object)newLlm ?? DBNull.Value);
                        cmd2.Parameters.AddWithValue("@id", rowId);
                        cmd2.ExecuteNonQuery();
                    }
                }
                catch (Exception ex) { AppLogger.Warn($"AppendTodoBlock({conversationId}) failed: {ex.Message}"); }
            }
        }

        /// <summary>blocks JSON 尾部追加块（AppendStatsToJson 泛化：按 type 判重）。</summary>
        private static bool AppendBlockToJson(string json, string blockJson, string type, out string result)
        {
            result = json;
            if (string.IsNullOrEmpty(json) || !json.TrimStart().StartsWith("[")) return false;
            try
            {
                using (var doc = JsonDocument.Parse(json))
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Array) return false;
                    foreach (var el in doc.RootElement.EnumerateArray())
                    {
                        if (el.TryGetProperty("type", out var t) && t.GetString() == type)
                            return false;   // 已含：不重复挂
                    }
                }
                int end = json.LastIndexOf(']');
                if (end < 0) return false;
                string prefix = json.Substring(0, end).TrimEnd();
                result = prefix + (prefix.EndsWith("[") ? "" : ",") + blockJson + "]";
                return true;
            }
            catch { return false; }
        }

        /// <summary>blocks JSON 尾部追加 stats 块（前缀原文保留，避免整体重序列化改变转义/顺序）。
        /// 非 JSON / 非数组 / 已含 stats 块 → false（调用方按 no-op 处理）。</summary>
        private static bool AppendStatsToJson(string json, string statsJson, out string result)        {
            result = json;
            if (string.IsNullOrEmpty(json) || !json.TrimStart().StartsWith("[")) return false;
            try
            {
                using (var doc = JsonDocument.Parse(json))
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Array) return false;
                    foreach (var el in doc.RootElement.EnumerateArray())
                    {
                        if (el.TryGetProperty("type", out var t) && t.GetString() == "stats")
                            return false;   // 已含（重复定稿/重试路径）：不重复挂
                    }
                }
                int end = json.LastIndexOf(']');
                if (end < 0) return false;
                string prefix = json.Substring(0, end).TrimEnd();
                result = prefix + (prefix.EndsWith("[") ? "" : ",") + statsJson + "]";
                return true;
            }
            catch { return false; }
        }

        /// <param name="stats">run 的定稿 TurnStats（最终 assistant 消息携带 stats 块时传入；
        /// null = 本条非定稿（工具轮中间消息）或中断轮——turns/tokens 不增量。</param>
        /// <param name="toolUseCount">本条消息的 tool_use 块计数（含工具轮中间消息）。</param>
        public static void AppendAssistant(long conversationId, string blocksJson, string llmBlocksJson = null,
            WinAgent.Core.Agent.TurnStats stats = null, int toolUseCount = 0)
        {
            if (string.IsNullOrEmpty(blocksJson)) return;
            lock (_dbLock)
            {
                using (var tx = _conn.BeginTransaction())
                using (var cmd = _conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT COALESCE(MAX(seq), -1) + 1 FROM messages WHERE conversation_id = @cid";
                    cmd.Parameters.AddWithValue("@cid", conversationId);
                    int seq = Convert.ToInt32(cmd.ExecuteScalar());

                    cmd.Parameters.Clear();
                    // 双写：content = UI 视图（LABEL 已还原为真实值），llm_content = LLM 视图（含 LABEL）。
                    // 重载时 ToChatMessageForLlm 优先用 llm_content，确保 LLM 永不看到真实值。
                    cmd.CommandText = @"
                        INSERT INTO messages (conversation_id, seq, role, content, reasoning_content, is_error, created_at, llm_content)
                        VALUES (@cid, @seq, 'assistant', @content, NULL, 0, datetime('now'), @llmContent)";
                    cmd.Parameters.AddWithValue("@cid", conversationId);
                    cmd.Parameters.AddWithValue("@seq", seq);
                    // WS5：blocks 双视图（tool_use.input 含完整临时 VBA/连接串）落盘前脱敏
                    cmd.Parameters.AddWithValue("@content", CredentialRedactor.Redact(blocksJson));
                    cmd.Parameters.AddWithValue("@llmContent", string.IsNullOrEmpty(llmBlocksJson) ? (object)DBNull.Value : CredentialRedactor.Redact(llmBlocksJson));
                    cmd.ExecuteNonQuery();

                    // Touch conversation + 会话轨迹聚合增量（SQL 相对自增；TotalInputTokens 旧口径回退 PromptTokens）
                    cmd.Parameters.Clear();
                    cmd.CommandText = @"
                        UPDATE conversations SET
                            updated_at = datetime('now'), message_count = message_count + 1,
                            turns = turns + @turnInc,
                            total_ms = total_ms + @msInc,
                            total_input_tokens = total_input_tokens + @tinInc,
                            total_completion_tokens = total_completion_tokens + @toutInc,
                            tool_calls = tool_calls + @toolInc
                        WHERE id = @cid";
                    cmd.Parameters.AddWithValue("@turnInc", stats != null ? 1 : 0);
                    cmd.Parameters.AddWithValue("@msInc", stats?.DurationMs ?? 0);
                    cmd.Parameters.AddWithValue("@tinInc", stats != null
                        ? (stats.TotalInputTokens > 0 ? stats.TotalInputTokens : stats.PromptTokens) : 0);
                    cmd.Parameters.AddWithValue("@toutInc", stats?.CompletionTokens ?? 0);
                    cmd.Parameters.AddWithValue("@toolInc", toolUseCount);
                    cmd.Parameters.AddWithValue("@cid", conversationId);
                    cmd.ExecuteNonQuery();
                    tx.Commit();
                }
            }
        }

        public static List<ConversationHeader> ListConversations(string filename, int limit = 50, int offset = 0)
        {
            var result = new List<ConversationHeader>();
            if (offset < 0) offset = 0;
            lock (_dbLock)
            {
                using (var cmd = _conn.CreateCommand())
                {
                    // 会话管理 P1：offset 分页 + id 次级排序键（同秒 updated_at 翻页稳定性——审核 D P2-6）。
                    cmd.CommandText = @"
                        SELECT id, title, model_id, filename, updated_at, message_count,
                               turns, total_ms, total_input_tokens, total_completion_tokens, tool_calls, error_count
                        FROM conversations
                        WHERE filename = @fn
                        ORDER BY updated_at DESC, id DESC
                        LIMIT @lim OFFSET @off";
                    cmd.Parameters.AddWithValue("@fn", filename ?? "");
                    cmd.Parameters.AddWithValue("@lim", limit);
                    cmd.Parameters.AddWithValue("@off", offset);

                    using (var reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            result.Add(new ConversationHeader
                            {
                                Id = reader.GetInt64(0),
                                Title = reader.GetString(1),
                                ModelId = reader.GetString(2),
                                Filename = reader.GetString(3),
                                UpdatedAt = DateTime.TryParse(reader.GetString(4), out var dt)
                                    ? dt.ToLocalTime() : DateTime.MinValue,
                                MessageCount = reader.GetInt32(5),
                                Turns = reader.GetInt32(6),
                                TotalMs = reader.GetDouble(7),
                                TotalInputTokens = reader.GetInt64(8),
                                TotalCompletionTokens = reader.GetInt64(9),
                                ToolCalls = reader.GetInt32(10),
                                ErrorCount = reader.GetInt32(11)
                            });
                        }
                    }
                }
            }
            return result;
        }

        public static List<StoredMessage> LoadMessages(long conversationId)
        {
            var messages = new List<StoredMessage>();
            lock (_dbLock)
            {
                using (var cmd = _conn.CreateCommand())
                {
                    // meta 追加在 SELECT 尾部（索引 12）——既有 0-11 索引零改动。
                    cmd.CommandText = @"
                        SELECT id, seq, role, content, tool_calls_json, tool_call_id, name, reasoning_content, is_error, created_at, llm_content, alias_map, meta, attachments
                        FROM messages
                        WHERE conversation_id = @cid
                        ORDER BY seq";
                    cmd.Parameters.AddWithValue("@cid", conversationId);

                    using (var reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            DateTime? createdAt = null;
                            if (!reader.IsDBNull(9))
                            {
                                var ts = reader.GetString(9);
                                if (!string.IsNullOrEmpty(ts) && DateTime.TryParse(ts, out var dt))
                                    createdAt = dt.ToLocalTime();
                            }
                            messages.Add(new StoredMessage
                            {
                                Id = reader.GetInt64(0),
                                Seq = reader.GetInt32(1),
                                Role = reader.GetString(2),
                                Content = reader.IsDBNull(3) ? "" : reader.GetString(3),
                                ToolCallsJson = reader.IsDBNull(4) ? null : reader.GetString(4),
                                ToolCallId = reader.IsDBNull(5) ? null : reader.GetString(5),
                                Name = reader.IsDBNull(6) ? null : reader.GetString(6),
                                ReasoningContent = reader.IsDBNull(7) ? null : reader.GetString(7),
                                IsError = !reader.IsDBNull(8) && reader.GetInt32(8) == 1,
                                CreatedAt = createdAt,
                                LlmContent = reader.IsDBNull(10) ? null : reader.GetString(10),
                                AliasMap = reader.IsDBNull(11) ? null : reader.GetString(11),
                                Meta = reader.IsDBNull(12) ? null : reader.GetString(12),
                                Attachments = reader.IsDBNull(13) ? null : reader.GetString(13)
                            });
                        }
                    }
                }
            }

            return messages;
        }

        /// <summary>按轮分页读取（UI 历史窗专用，2026-10-08 历史分页方案）。
        /// 一"轮" = 一条 user 行起至下一条 user 行前的全部行；页 = 最近（或早于
        /// beforeUserSeq 的）turnCount 个轮次的连续行切片，**起点必为 user 行**
        /// （轮天然完整，HistoryMessageBuilder 可直接消费，评审A 验证对 seq
        /// 空洞/乱序免疫）。beforeUserSeq = 上一页的 OldestUserSeq（开区间上界，
        /// 交界轮不重不漏）。LLM 恢复/轨迹/统计仍走全量 LoadMessages，不经此路。
        /// 已知限制（方案 §9）：首条 user 行之前的历史行不可达；回退语义——
        /// turnCount=int.MaxValue 时取全部 user 行为锚 ≈ 全量。</summary>
        public static TurnPage LoadMessagesByTurns(long conversationId, int turnCount, long? beforeUserSeq = null)
        {
            var page = new TurnPage();
            if (turnCount <= 0) return page;
            lock (_dbLock)
            {
                // 步骤1：锚 user 行集（倒序取 turnCount 个），boundary = 最老锚行 seq
                long boundary;
                int anchorCount;
                using (var cmd = _conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        SELECT seq FROM messages
                        WHERE conversation_id = @cid AND role = 'user'
                          AND (@before IS NULL OR seq < @before)
                        ORDER BY seq DESC
                        LIMIT @tc";
                    cmd.Parameters.AddWithValue("@cid", conversationId);
                    cmd.Parameters.AddWithValue("@before", (object)beforeUserSeq ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@tc", turnCount);
                    boundary = long.MaxValue; anchorCount = 0;
                    using (var reader = cmd.ExecuteReader())
                        while (reader.Read())
                        {
                            long s = reader.GetInt64(0);
                            if (s < boundary) boundary = s;
                            anchorCount++;
                        }
                }
                if (anchorCount == 0) return page;   // 无（更早的）user 行：空页 + HasMore=false
                page.OldestUserSeq = boundary;

                // HasMore：锚行不足一页 = 已到头；满页再查 boundary 之下是否还有 user 行
                if (anchorCount < turnCount)
                {
                    page.HasMore = false;
                }
                else
                {
                    using (var cmd = _conn.CreateCommand())
                    {
                        cmd.CommandText = @"
                            SELECT EXISTS(SELECT 1 FROM messages
                                          WHERE conversation_id = @cid AND role = 'user' AND seq < @b)";
                        cmd.Parameters.AddWithValue("@cid", conversationId);
                        cmd.Parameters.AddWithValue("@b", boundary);
                        page.HasMore = Convert.ToInt64(cmd.ExecuteScalar()) != 0;
                    }
                }

                // 步骤2：行切片 [boundary, beforeUserSeq)，与 LoadMessages 同列同映射
                using (var cmd = _conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        SELECT id, seq, role, content, tool_calls_json, tool_call_id, name, reasoning_content, is_error, created_at, llm_content, alias_map, meta, attachments
                        FROM messages
                        WHERE conversation_id = @cid AND seq >= @b
                          AND (@before IS NULL OR seq < @before)
                        ORDER BY seq";
                    cmd.Parameters.AddWithValue("@cid", conversationId);
                    cmd.Parameters.AddWithValue("@b", boundary);
                    cmd.Parameters.AddWithValue("@before", (object)beforeUserSeq ?? DBNull.Value);
                    using (var reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            DateTime? createdAt = null;
                            if (!reader.IsDBNull(9))
                            {
                                var ts = reader.GetString(9);
                                if (!string.IsNullOrEmpty(ts) && DateTime.TryParse(ts, out var dt))
                                    createdAt = dt.ToLocalTime();
                            }
                            page.Rows.Add(new StoredMessage
                            {
                                Id = reader.GetInt64(0),
                                Seq = reader.GetInt32(1),
                                Role = reader.GetString(2),
                                Content = reader.IsDBNull(3) ? "" : reader.GetString(3),
                                ToolCallsJson = reader.IsDBNull(4) ? null : reader.GetString(4),
                                ToolCallId = reader.IsDBNull(5) ? null : reader.GetString(5),
                                Name = reader.IsDBNull(6) ? null : reader.GetString(6),
                                ReasoningContent = reader.IsDBNull(7) ? null : reader.GetString(7),
                                IsError = !reader.IsDBNull(8) && reader.GetInt32(8) == 1,
                                CreatedAt = createdAt,
                                LlmContent = reader.IsDBNull(10) ? null : reader.GetString(10),
                                AliasMap = reader.IsDBNull(11) ? null : reader.GetString(11),
                                Meta = reader.IsDBNull(12) ? null : reader.GetString(12),
                                Attachments = reader.IsDBNull(13) ? null : reader.GetString(13)
                            });
                        }
                    }
                }
            }
            return page;
        }

        public static void DeleteConversation(long conversationId)
        {
            lock (_dbLock)
            {
                using (var cmd = _conn.CreateCommand())
                {
                    cmd.CommandText = "DELETE FROM conversations WHERE id = @id";
                    cmd.Parameters.AddWithValue("@id", conversationId);
                    cmd.ExecuteNonQuery();
                }
                CheckpointWalNoThrow();
            }
        }

        /// <summary>
        /// <summary>读取会话内指定 kind 的轨迹事件（按 id 升序）。子智能体嵌套时间线回填等只读消费。</summary>
        public static List<TrajectoryEventRecord> LoadTrajectoryEvents(long conversationId, string kind)
        {
            var list = new List<TrajectoryEventRecord>();
            lock (_dbLock)
            try
            {
                using (var q = _conn.CreateCommand())
                {
                    q.CommandText = "SELECT id, kind, title, preview, payload, meta, created_at FROM trajectory_events WHERE conversation_id = @cid AND kind = @kind ORDER BY id";
                    q.Parameters.AddWithValue("@cid", conversationId);
                    q.Parameters.AddWithValue("@kind", kind ?? "");
                    using (var r = q.ExecuteReader())
                    {
                        while (r.Read())
                        {
                            list.Add(new TrajectoryEventRecord
                            {
                                Id = Convert.ToInt64(r["id"]),
                                ConversationId = conversationId,
                                Kind = r["kind"] as string,
                                Title = r["title"] as string,
                                Preview = r["preview"] as string,
                                Payload = r["payload"] as string,
                                Meta = r["meta"] as string,
                                CreatedAt = r["created_at"] as DateTime?,
                            });
                        }
                    }
                }
            }
            catch (Exception ex) { AppLogger.Warn($"[Store] LoadTrajectoryEvents({conversationId},{kind}) failed: {ex.Message}"); }
            return list;
        }

        /// 追加一条轨迹事件（trajectory_events 表，2026-09-24 dsh 复刻）。
        /// system 去重：meta.hash 与该会话最近一条 system 事件相同 → 不写（每轮刷新的系统提示词
        /// 只在内容真正变化时留痕）；hash 变化且已有前驱 → 降级为"已更新"标记行（payload 弃全文，
        /// 提示词随选区每轮变化，全文快照每轮一存会把 DB 撑爆；首事件保留全文供详情查看）。
        /// 所有文本字段过 CredentialRedactor（与 AppendMessage 的 WS5 惯例一致）。
        /// </summary>
        public static void AppendTrajectoryEvent(long conversationId, string kind, string title,
            string preview, string payload, string metaJson = null)
        {
            if (conversationId <= 0 || string.IsNullOrEmpty(kind)) return;

            lock (_dbLock)
            {
                bool isUpdateMarker = false;
                if (kind == "system")
                {
                    string lastHash = null;
                    using (var q = _conn.CreateCommand())
                    {
                        q.CommandText = "SELECT meta FROM trajectory_events WHERE conversation_id = @cid AND kind = 'system' ORDER BY id DESC LIMIT 1";
                        q.Parameters.AddWithValue("@cid", conversationId);
                        var prev = q.ExecuteScalar() as string;
                        if (!string.IsNullOrEmpty(prev)) lastHash = ExtractJsonStringField(prev, "hash");
                    }
                    string newHash = ExtractJsonStringField(metaJson, "hash");
                    if (lastHash != null && string.Equals(lastHash, newHash, StringComparison.Ordinal)) return;
                    if (lastHash != null) isUpdateMarker = true;
                }

                using (var cmd = _conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        INSERT INTO trajectory_events (conversation_id, kind, title, preview, payload, meta, created_at)
                        VALUES (@cid, @kind, @title, @preview, @payload, @meta, @ts)";
                    cmd.Parameters.AddWithValue("@cid", conversationId);
                    cmd.Parameters.AddWithValue("@kind", kind);
                    cmd.Parameters.AddWithValue("@title",
                        CredentialRedactor.Redact(isUpdateMarker ? (title ?? "") + "（已更新）" : (title ?? "")) ?? "");
                    cmd.Parameters.AddWithValue("@preview", CredentialRedactor.Redact(preview ?? "") ?? "");
                    cmd.Parameters.AddWithValue("@payload",
                        isUpdateMarker || string.IsNullOrEmpty(payload)
                            ? (object)DBNull.Value
                            : CredentialRedactor.Redact(payload));
                    cmd.Parameters.AddWithValue("@meta", string.IsNullOrEmpty(metaJson) ? (object)DBNull.Value : metaJson);
                    cmd.Parameters.AddWithValue("@ts",
                        DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture));
                    cmd.ExecuteNonQuery();
                }
            }
        }

        /// <summary>读取会话的轨迹事件（按写入顺序）。只供轨迹视图/导出消费。</summary>
        public static List<TrajectoryEventRecord> LoadTrajectoryEvents(long conversationId)
        {
            var list = new List<TrajectoryEventRecord>();
            lock (_dbLock)
            {
                using (var cmd = _conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        SELECT id, kind, title, preview, payload, meta, created_at
                        FROM trajectory_events
                        WHERE conversation_id = @cid
                        ORDER BY id";
                    cmd.Parameters.AddWithValue("@cid", conversationId);
                    using (var reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            DateTime? createdAt = null;
                            if (!reader.IsDBNull(6))
                            {
                                var ts = reader.GetString(6);
                                if (!string.IsNullOrEmpty(ts) && DateTime.TryParse(ts, out var dt))
                                    createdAt = dt.ToLocalTime();
                            }
                            list.Add(new TrajectoryEventRecord
                            {
                                Id = reader.GetInt64(0),
                                ConversationId = conversationId,
                                Kind = reader.GetString(1),
                                Title = reader.IsDBNull(2) ? "" : reader.GetString(2),
                                Preview = reader.IsDBNull(3) ? "" : reader.GetString(3),
                                Payload = reader.IsDBNull(4) ? null : reader.GetString(4),
                                Meta = reader.IsDBNull(5) ? null : reader.GetString(5),
                                CreatedAt = createdAt
                            });
                        }
                    }
                }
            }
            return list;
        }

        /// <summary>从 JSON 文本取一个字符串字段（meta 解析小工具；坏 JSON 容忍返回 null）。</summary>
        private static string ExtractJsonStringField(string json, string field)
        {
            if (string.IsNullOrEmpty(json)) return null;
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty(field, out var v) && v.ValueKind == JsonValueKind.String)
                    return v.GetString();
            }
            catch { }
            return null;
        }

        // ── 会话管理 P1 API（综合界面数据层；审核 B 修订版）──

        /// <summary>
        /// 文件层分组聚合：GROUP BY filename，按组内最近 updated_at 降序。
        /// filename='' 组保持独立返回（VM 层映射 "(none)"）；临时名行已被 v3 迁移归一。
        /// </summary>
        public static List<ConversationFileGroup> ListFileGroups()
        {
            var groups = new List<ConversationFileGroup>();
            lock (_dbLock)
            {
                using (var cmd = _conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        SELECT filename, COUNT(*), COALESCE(SUM(message_count), 0), MAX(updated_at)
                        FROM conversations
                        GROUP BY filename
                        ORDER BY MAX(updated_at) DESC";
                    using (var reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            DateTime? last = null;
                            if (!reader.IsDBNull(3))
                            {
                                var ts = reader.GetString(3);
                                if (!string.IsNullOrEmpty(ts) && DateTime.TryParse(ts, out var dt))
                                    last = dt.ToLocalTime();
                            }
                            groups.Add(new ConversationFileGroup
                            {
                                Filename = reader.IsDBNull(0) ? "" : reader.GetString(0),
                                ConversationCount = reader.GetInt32(1),
                                TotalMessages = reader.GetInt64(2),
                                LastUpdatedAt = last
                            });
                        }
                    }
                }
            }
            return groups;
        }

        /// <summary>
        /// 跨文件会话搜索（标题 + user 消息 + assistant 正文三源 LIKE + 时间范围）。
        /// 时间参数纪律（审核 B P1-1 实锤）：conversations.updated_at 恒为 19 字符
        /// "YYYY-MM-DD HH:MM:SS" UTC TEXT——fromUtc/toUtc 必须先在调用侧或此处转为同格式纯文本；
        /// 传 DateTime 参数会被 ISO8601 序列化为带 'T' 分隔（'T'&gt;' '），把当天全部行排掉。
        /// 性能：生产库实测 3 源 LIKE 触 LIMIT 100 为 41-95ms——调用侧须后台线程执行。
        /// 已知限制：blocks JSON 中 65% 含 \n 转义、11% 含 \"——跨行/含引号英文短语漏配；
        /// JSON 结构键（type/text/thinking 等）可被误配（FTS5 后评估）。
        /// </summary>
        public static List<SessionSearchHit> SearchSessionsGlobal(string query, DateTime? fromUtc, DateTime? toUtc, int limit = 100)
        {
            var hits = new List<SessionSearchHit>();
            if (limit <= 0) return hits;
            bool hasQuery = !string.IsNullOrWhiteSpace(query);
            // 纯时间过滤（2026-09-24 用户定稿：空文字+时间也要过滤）；全空=不过滤直接返回
            if (!hasQuery && fromUtc == null && toUtc == null) return hits;

            string escaped = hasQuery ? query.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") : null;
            string pattern = hasQuery ? "%" + escaped + "%" : null;
            // 时间边界：>= from AND < to；TEXT 秒精度字典序比较（审核 B：纯 TEXT 绑定）。
            string fromStr = fromUtc?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            string toStr = toUtc?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

            var partial = new List<SessionSearchHit>();
            lock (_dbLock)
            {
                using (var cmd = _conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        SELECT c.id, c.filename, c.title, c.updated_at, (c.title LIKE @q ESCAPE '\') AS title_hit
                        FROM conversations c
                        WHERE (@from IS NULL OR c.updated_at >= @from)
                          AND (@to IS NULL OR c.updated_at < @to)
                          AND (@q IS NULL OR c.title LIKE @q ESCAPE '\'
                               OR EXISTS (SELECT 1 FROM messages m
                                          WHERE m.conversation_id = c.id
                                            AND m.role IN ('user','assistant')
                                            AND m.content LIKE @q ESCAPE '\'))
                        ORDER BY c.updated_at DESC, c.id DESC
                        LIMIT @lim";
                    cmd.Parameters.AddWithValue("@q", (object)pattern ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@from", (object)fromStr ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@to", (object)toStr ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@lim", limit);
                    using (var reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            DateTime? updated = null;
                            if (!reader.IsDBNull(3))
                            {
                                var ts = reader.GetString(3);
                                if (!string.IsNullOrEmpty(ts) && DateTime.TryParse(ts, out var dt))
                                    updated = dt.ToLocalTime();
                            }
                            partial.Add(new SessionSearchHit
                            {
                                ConversationId = reader.GetInt64(0),
                                Filename = reader.IsDBNull(1) ? "" : reader.GetString(1),
                                Title = CredentialRedactor.Redact(reader.IsDBNull(2) ? "" : reader.GetString(2)),
                                UpdatedAt = updated,
                                MatchSource = !reader.IsDBNull(4) && reader.GetInt32(4) != 0 ? "title" : null
                            });
                        }
                    }
                }

                // 第二趟（同锁）：命中消息行 = snippet 源（审核 B P1-2：单趟取行，禁逐命中 LoadMessages）。
                // 纯时间过滤（无关键词）无摘要源，跳过。
                if (hasQuery && partial.Count > 0)
                {
                    var idList = partial.Select(h => h.ConversationId).ToList();
                    var names = string.Join(",", idList.Select((_, i) => "@id" + i));
                    using (var cmd2 = _conn.CreateCommand())
                    {
                        cmd2.CommandText = $@"
                            SELECT conversation_id, role, content FROM messages
                            WHERE conversation_id IN ({names})
                              AND role IN ('user','assistant')
                              AND content LIKE @q ESCAPE '\'
                            ORDER BY conversation_id, seq";
                        cmd2.Parameters.AddWithValue("@q", pattern);
                        for (int i = 0; i < idList.Count; i++)
                            cmd2.Parameters.AddWithValue("@id" + i, idList[i]);
                        var firstByConv = new Dictionary<long, (string role, string content)>();
                        using (var reader = cmd2.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                long cid = reader.GetInt64(0);
                                if (!firstByConv.ContainsKey(cid))
                                    firstByConv[cid] = (reader.GetString(1), reader.IsDBNull(2) ? "" : reader.GetString(2));
                            }
                        }
                        foreach (var h in partial)
                        {
                            if (firstByConv.TryGetValue(h.ConversationId, out var msg))
                            {
                                h.MatchSource = msg.role;
                                h.Snippet = BuildSearchSnippet(msg.role, msg.content, query);
                            }
                        }
                    }
                }
            }
            return partial;
        }

        /// <summary>命中摘要：assistant 从解析后 text 块提取（禁裸 JSON 噪声），前后各留语境、单行化、过 Redactor。</summary>
        private static string BuildSearchSnippet(string role, string content, string query)
        {
            string text = content ?? "";
            if (role == "assistant" && text.StartsWith("["))
            {
                try
                {
                    using var doc = JsonDocument.Parse(text);
                    var sb = new StringBuilder();
                    foreach (var el in doc.RootElement.EnumerateArray())
                    {
                        if (el.TryGetProperty("type", out var t) && t.GetString() == "text"
                            && el.TryGetProperty("text", out var tx))
                            sb.Append(tx.GetString()).Append('\n');
                    }
                    if (sb.Length > 0) text = sb.ToString();
                }
                catch { }
            }
            int idx = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) idx = 0;
            int start = Math.Max(0, idx - 40);
            int len = Math.Min(120, text.Length - start);
            var snip = text.Substring(start, len).Replace("\r", " ").Replace("\n", " ").Trim();
            if (start > 0) snip = "…" + snip;
            if (start + len < text.Length) snip = snip + "…";
            return CredentialRedactor.Redact(snip);
        }

        /// <summary>批量删除（单事务语义，FK 级联 messages+trajectory_events）。返回实删数。</summary>
        public static int DeleteConversations(IEnumerable<long> conversationIds)
        {
            if (conversationIds == null) return 0;
            var ids = conversationIds.Where(id => id > 0).Distinct().ToList();
            if (ids.Count == 0) return 0;
            lock (_dbLock)
            {
                int affected;
                using (var cmd = _conn.CreateCommand())
                {
                    var names = string.Join(",", ids.Select((_, i) => "@id" + i));
                    cmd.CommandText = $"DELETE FROM conversations WHERE id IN ({names})";
                    for (int i = 0; i < ids.Count; i++)
                        cmd.Parameters.AddWithValue("@id" + i, ids[i]);
                    affected = cmd.ExecuteNonQuery();
                }
                if (affected > 0) CheckpointWalNoThrow();
                return affected;
            }
        }

        /// <summary>
        /// 文件层删除：删该 filename 下全部会话（FK 级联）。
        /// 哨兵/临时名组的整组删除由 UI 层禁用（波及全部未保存簿会话——审核 D P2-7）。
        /// </summary>
        public static int DeleteConversationsByFile(string filename)
        {
            if (string.IsNullOrEmpty(filename)) return 0;
            lock (_dbLock)
            {
                int affected;
                using (var cmd = _conn.CreateCommand())
                {
                    cmd.CommandText = "DELETE FROM conversations WHERE filename = @fn";
                    cmd.Parameters.AddWithValue("@fn", filename);
                    affected = cmd.ExecuteNonQuery();
                }
                if (affected > 0) CheckpointWalNoThrow();
                return affected;
            }
        }

        /// <summary>
        /// 删除后 checkpoint：把 WAL 合并回主库并截断文件——secure_delete 只零化主库空闲页，
        /// 被删内容仍会以旧页影像留在 -wal 里；截断后"永久删除"才算名副其实。
        /// 失败不抛（他人持读锁时可能 BUSY，删除本身已生效，残留下轮 checkpoint 自清）。
        /// </summary>
        private static void CheckpointWalNoThrow()
        {
            try
            {
                using (var cmd = _conn.CreateCommand())
                {
                    cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                    cmd.ExecuteNonQuery();
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"ConversationStore WAL checkpoint 失败(删除已生效): {ex.Message}");
            }
        }

        /// <summary>
        /// 文件关联重命名（修工作簿改名/移动后的会话失联孤儿）。会话 id 不变，
        /// read_session/search_sessions 按 filename 等值匹配自动跟随；alias_map/轨迹事件与 filename 无关。
        /// 目标组已有会话时两组合并——调用方 UI 须先确认。返回受影响行数。
        /// </summary>
        public static int RenameFileAssociation(string oldFilename, string newFilename)
        {
            if (string.IsNullOrEmpty(oldFilename) || string.IsNullOrEmpty(newFilename)) return 0;
            lock (_dbLock)
            {
                using (var cmd = _conn.CreateCommand())
                {
                    cmd.CommandText = "UPDATE conversations SET filename = @new WHERE filename = @old";
                    cmd.Parameters.AddWithValue("@new", newFilename);
                    cmd.Parameters.AddWithValue("@old", oldFilename);
                    return cmd.ExecuteNonQuery();
                }
            }
        }

        /// <summary>
        /// 会话轨迹 P4：按关键词搜当前工作簿的历史会话（标题 + user 消息匹配）。
        /// ESCAPE 子句必须——SQLite 无它时 '\' 被当字面量，转义完全失效（审核定罪）。
        /// 输出标题经 CredentialRedactor 双保险（P1-5 已在落库侧脱敏）。
        /// </summary>
        public static List<ConversationHeader> SearchConversations(string filename, string query, int limit = 10)
        {
            var result = new List<ConversationHeader>();
            if (string.IsNullOrEmpty(query) || string.IsNullOrEmpty(filename)) return result;
            // 转义 LIKE 通配符；ESCAPE '\' 声明转义符
            string escaped = query.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
            string pattern = "%" + escaped + "%";

            lock (_dbLock)
            {
                using (var cmd = _conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        SELECT c.id, c.title, c.model_id, c.filename, c.updated_at, c.message_count,
                               c.turns, c.total_ms, c.total_input_tokens, c.total_completion_tokens, c.tool_calls, c.error_count
                        FROM conversations c
                        WHERE c.filename = @fn
                          AND (c.title LIKE @q ESCAPE '\'
                               OR EXISTS(SELECT 1 FROM messages m WHERE m.conversation_id = c.id
                                         AND m.role = 'user' AND m.content LIKE @q ESCAPE '\'))
                        ORDER BY c.updated_at DESC
                        LIMIT @lim";
                    cmd.Parameters.AddWithValue("@fn", filename);
                    cmd.Parameters.AddWithValue("@q", pattern);
                    cmd.Parameters.AddWithValue("@lim", limit);

                    using (var reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            result.Add(new ConversationHeader
                            {
                                Id = reader.GetInt64(0),
                                Title = CredentialRedactor.Redact(reader.GetString(1)),
                                ModelId = reader.GetString(2),
                                Filename = reader.GetString(3),
                                UpdatedAt = DateTime.TryParse(reader.GetString(4), out var dt)
                                    ? dt.ToLocalTime() : DateTime.MinValue,
                                MessageCount = reader.GetInt32(5),
                                Turns = reader.GetInt32(6),
                                TotalMs = reader.GetDouble(7),
                                TotalInputTokens = reader.GetInt64(8),
                                TotalCompletionTokens = reader.GetInt64(9),
                                ToolCalls = reader.GetInt32(10),
                                ErrorCount = reader.GetInt32(11)
                            });
                        }
                    }
                }
            }
            return result;
        }
    }
}
