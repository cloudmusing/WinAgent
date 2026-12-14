using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using WinAgent.Core.Services;

namespace WinAgent.ChatWpf.UI.SessionManager
{
    /// <summary>
    /// 会话管理窗 VM 层（P2/P3）。数据查询全部经构造注入的委托（StoreFuncs）——
    /// STA 测试可注入假源；生产由 ChatPane 注入 ConversationStore 直调。
    /// </summary>
    internal sealed class StoreFuncs
    {
        public Func<List<ConversationFileGroup>> ListFileGroups = () => ConversationStore.ListFileGroups();
        public Func<string, List<ConversationHeader>> ListConversations =
            (fn) => ConversationStore.ListConversations(fn, 500);
        public Func<long, List<StoredMessage>> LoadMessages = (id) => ConversationStore.LoadMessages(id);
        public Func<long, List<TrajectoryEventRecord>> LoadEvents = (id) => ConversationStore.LoadTrajectoryEvents(id);
        public Func<string, DateTime?, DateTime?, int, List<SessionSearchHit>> Search =
            (q, f, t, lim) => ConversationStore.SearchSessionsGlobal(q, f, t, lim);
        /// <summary>批量删除（会话层）。注入式：VM 单测用假源，生产直连 ConversationStore。</summary>
        public Func<IEnumerable<long>, int> DeleteConversations =
            ids => ConversationStore.DeleteConversations(ids);
        /// <summary>文件层删除（整组）。</summary>
        public Func<string, int> DeleteByFile =
            fn => ConversationStore.DeleteConversationsByFile(fn);
    }

    /// <summary>文件分组行（浏览态左栏）：折叠态显示 5 条 + "还有 N 条"（dsh 模式）。</summary>
    internal sealed class FileGroupVm : INotifyPropertyChanged
    {
        private bool _expanded;
        private bool _showAll;

        public ConversationFileGroup Model { get; }
        public SessionManagerVm Owner { get; }
        public List<SessionRowVm> Sessions { get; } = new List<SessionRowVm>();
        public bool Loaded { get; private set; }

        public string DisplayName
        {
            get
            {
                var fn = Model.Filename ?? "";
                if (fn.Length == 0) return SessionManagerText.T("grp.unsaved");
                return Path.GetFileName(fn);
            }
        }
        /// <summary>tooltip 全路径；同名碰撞消歧由 View 汇总处理后回填（审核 C P2-14）。</summary>
        public string FullPath => string.IsNullOrEmpty(Model.Filename) ? "(none)" : Model.Filename;
        public string Disambiguator { get; set; }
        /// <summary>用户反馈（2026-09-24）："302 会话 09-24 09:53"太长 → 纯数字 + 短时间。</summary>
        public string CountText => Model.ConversationCount.ToString();
        public string LastText => FormatGroupTime(Model.LastUpdatedAt);
        /// <summary>组头短时间：今天 HH:mm / 昨天 / 更早 MM-dd（存量为本地时间）。</summary>
        private static string FormatGroupTime(DateTime? t)
        {
            if (!t.HasValue) return "";
            var local = t.Value;
            if (local.Date == DateTime.Today) return local.ToString("HH:mm");
            if (local.Date == DateTime.Today.AddDays(-1)) return SessionManagerText.T("grp.yesterday");
            return local.ToString("MM-dd");
        }
        public bool IsExpanded { get => _expanded; set { _expanded = value; if (value) EnsureLoaded(); Pc(nameof(IsExpanded)); Pc(nameof(VisibleSessions)); } }
        public bool ShowAll { get => _showAll; set { _showAll = value; Pc(nameof(ShowAll)); Pc(nameof(VisibleSessions)); Pc(nameof(OverflowText)); } }

        public IEnumerable<SessionRowVm> VisibleSessions
        {
            get
            {
                if (!IsExpanded) return Enumerable.Empty<SessionRowVm>();
                return ShowAll || Sessions.Count <= 5 ? Sessions : Sessions.Take(5);
            }
        }
        /// <summary>折叠溢出行文案（用户 2026-09-25：原"还有 N 条，展开全部"→"显示全部"，更简洁）。</summary>
        public string OverflowText => (!IsExpanded || ShowAll || Sessions.Count <= 5) ? null : SessionManagerText.T("grp.showAll");

        /// <summary>未保存簿哨兵组（filename 空或 "(none)"）：整组删除会波及全部未保存簿会话 → 特别警示。</summary>
        public bool IsSentinel => string.IsNullOrEmpty(Model.Filename) || Model.Filename == "(none)";

        /// <summary>复选三态（组头复选框）：true=全选 / false=全不选 / null=部分（0 会话按 false）。</summary>
        public bool? CheckState
        {
            get
            {
                if (Sessions.Count == 0) return false;
                int c = Sessions.Count(s => s.IsChecked);
                if (c == 0) return false;
                return c == Sessions.Count ? (bool?)true : null;
            }
        }

        /// <summary>子会话勾选变化后刷新组头三态。</summary>
        public void RefreshCheckState() => Pc(nameof(CheckState));

        public FileGroupVm(ConversationFileGroup model, SessionManagerVm owner)
        {
            Model = model;
            Owner = owner;
        }

        /// <summary>伪组（搜索命中分组）专用：数据已预填，绕过懒加载。</summary>
        public void MarkLoaded() { Loaded = true; }

        public void EnsureLoaded()
        {
            if (Loaded) return;
            Loaded = true;
            Sessions.Clear();
            foreach (var h in Owner.Store.ListConversations(Model.Filename))
                Sessions.Add(new SessionRowVm(h, this));
            Pc(nameof(VisibleSessions));
            Pc(nameof(OverflowText));
        }

        public event PropertyChangedEventHandler PropertyChanged;
        private void Pc(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    /// <summary>会话行（浏览态）：标题 + 相对时间，单行省略（用户定稿）。</summary>
    internal sealed class SessionRowVm
    {
        public ConversationHeader Model { get; }
        public FileGroupVm Group { get; }
        public long Id => Model.Id;
        public string Title => string.IsNullOrEmpty(Model.Title) ? SessionManagerText.T("sess.untitled") : Model.Title;
        public string TimeText => FormatRelative(Model.UpdatedAt);
        public bool IsChecked { get; set; }

        public SessionRowVm(ConversationHeader model, FileGroupVm group)
        {
            Model = model;
            Group = group;
        }

        internal static string FormatRelative(DateTime utc)
        {
            var local = utc.ToLocalTime();
            var span = DateTime.Now - local;
            if (span.TotalMinutes < 1) return SessionManagerText.T("time.justNow");
            if (span.TotalMinutes < 60) return SessionManagerText.F("time.minAgo", (int)span.TotalMinutes);
            if (span.TotalHours < 24) return SessionManagerText.F("time.hourAgo", (int)span.TotalHours);
            if (span.TotalDays < 7) return SessionManagerText.F("time.dayAgo", (int)span.TotalDays);
            return local.ToString("MMM d");
        }
    }

    /// <summary>搜索结果行：两行制（首行标题+文件+时间；次行摘要——审核 C P0-3）。</summary>
    internal sealed class SearchHitVm
    {
        public SessionSearchHit Model { get; }
        public long Id => Model.ConversationId;
        public string Title => string.IsNullOrEmpty(Model.Title) ? SessionManagerText.T("sess.untitled") : Model.Title;
        public string FileName { get; }
        public string TimeText => SessionRowVm.FormatRelative(Model.UpdatedAt ?? DateTime.UtcNow);
        public string Snippet => Model.Snippet;
        public bool IsChecked { get; set; }

        public SearchHitVm(SessionSearchHit model)
        {
            Model = model;
            var fn = model.Filename ?? "";
            FileName = fn.Length == 0 ? SessionManagerText.T("grp.unsaved") : Path.GetFileName(fn);
        }
    }

    /// <summary>轨迹表行（中栏，P3a）：Core TraceStep 的展示映射——kind 胶囊/轮徽标/单行内容/尾注。</summary>
    public sealed class TraceStepRowVm
    {
        public TraceStep Model { get; }
        public TraceStepKind Kind => Model.Kind;
        public string KindLabel
        {
            get
            {
                switch (Model.Kind)
                {
                    case TraceStepKind.System: return SessionManagerText.T("kind.system");
                    case TraceStepKind.User: return SessionManagerText.T("kind.user");
                    case TraceStepKind.Context: return SessionManagerText.T("kind.context");
                    case TraceStepKind.Compacted: return SessionManagerText.T("kind.compacted");
                    case TraceStepKind.Tool: return SessionManagerText.T("kind.tool");
                    case TraceStepKind.Subtool: return SessionManagerText.T("kind.subtool");
                    default: return SessionManagerText.T("kind.assistant");
                }
            }
        }
        /// <summary>轮次完整文案（"第 N 轮"）——用于胶囊 hover 提示与详情元信息。</summary>
        public string TurnBadge => Model.TurnIndex > 0 && Model.TurnStart ? SessionManagerText.F("trace.turn", Model.TurnIndex) : null;

        /// <summary>轮次数字（窄列 24px 里只放数字，非轮首行 → null）。</summary>
        public string TurnNumber => Model.TurnIndex > 0 && Model.TurnStart ? Model.TurnIndex.ToString() : null;
        public string MetaText => Model.MetaText;
        public bool IsError => Model.IsError;
        public bool IsToolRow => Model.Kind == TraceStepKind.Tool || Model.Kind == TraceStepKind.Subtool;
        /// <summary>dsh 口径：message 无正文仅有思考 → 思考预览兜底。单行纪律（用户定稿 2026-09-24）：
        /// 空白折叠为单空格——正文里的显式换行不许把行撑成多行。</summary>
        public string DisplayText
        {
            get
            {
                var raw = Model.Kind == TraceStepKind.Message && string.IsNullOrEmpty(Model.Text)
                    ? Model.ThinkingText
                    : Model.Text;
                var one = OneLine(raw);
                return string.IsNullOrEmpty(one) ? SessionManagerText.T("trace.noContent") : one;
            }
        }

        /// <summary>单行化：折叠全部空白（换行/多空格 → 单空格）。null 安全。</summary>
        public static string OneLine(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            return System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
        }

        public TraceStepRowVm(TraceStep model) { Model = model; }
    }

    /// <summary>步骤详情分区（右栏，P3b）。</summary>
    internal sealed class StepSectionVm
    {
        public string Label { get; set; }
        public string Content { get; set; }
        public bool Mono { get; set; }
        public bool Error { get; set; }
    }

    internal sealed class SessionManagerVm : INotifyPropertyChanged
    {
        public StoreFuncs Store { get; }

        public ObservableCollection<FileGroupVm> Groups { get; } = new ObservableCollection<FileGroupVm>();
        public ObservableCollection<SearchHitVm> SearchHits { get; } = new ObservableCollection<SearchHitVm>();

        /// <summary>搜索命中的伪分组（与浏览树同构；用户定稿 2026-09-24：搜索结果用浏览态同款 UI，只是数据被过滤）。</summary>
        private readonly List<FileGroupVm> _filteredGroups = new List<FileGroupVm>();

        /// <summary>当前渲染分组：浏览态=全量；搜索态=命中伪分组（组可展开、行为与浏览树一致）。</summary>
        public IEnumerable<FileGroupVm> ActiveGroups => SearchMode ? _filteredGroups : Groups;

        private bool _searchMode;
        public bool SearchMode
        {
            get => _searchMode;
            private set { _searchMode = value; Pc(nameof(SearchMode)); Pc(nameof(BrowseMode)); }
        }
        public bool BrowseMode => !SearchMode;
        public bool HasSearchResults => SearchHits.Count > 0;

        /// <summary>当前选中会话（右/中栏数据源锚点）。null=未选。</summary>
        public SessionRowVm SelectedSession
        {
            get => _selectedSession;
            set { _selectedSession = value; Pc(nameof(SelectedSession)); Pc(nameof(HasSelection)); }
        }
        private SessionRowVm _selectedSession;
        public bool HasSelection => SelectedSession != null;

        public ConversationTrace Trace { get; private set; }
        public ObservableCollection<TraceStepRowVm> StepRows { get; } = new ObservableCollection<TraceStepRowVm>();
        public TraceStepRowVm SelectedStep { get; set; }

        public string SearchStatus { get; private set; }

        /// <summary>当前搜索词（结果行命中加粗用，Gmail 式高亮；浏览态=null）。</summary>
        public static string HighlightTerm { get; private set; }

        public event Action<SessionRowVm> SelectionChangedByNavigation = delegate { };

        public SessionManagerVm(StoreFuncs store = null)
        {
            Store = store ?? new StoreFuncs();
        }

        public event PropertyChangedEventHandler PropertyChanged;
        private void Pc(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

        public void ReloadGroups()
        {
            Groups.Clear();
            foreach (var g in Store.ListFileGroups())
                Groups.Add(new FileGroupVm(g, this));
            MarkFilenameCollisions();
        }

        /// <summary>同名碰撞消歧（审核 C P2-14）：同文件名多组时目录短后缀回填。</summary>
        private void MarkFilenameCollisions()
        {
            var dupes = Groups.GroupBy(g => g.DisplayName).Where(g => g.Count() > 1);
            foreach (var dup in dupes)
            {
                foreach (var g in dup)
                {
                    var dir = Path.GetDirectoryName(g.FullPath);
                    g.Disambiguator = string.IsNullOrEmpty(dir) ? g.FullPath : " (" + dir + ")";
                }
            }
        }

        public void SelectSession(SessionRowVm row)
        {
            if (row == null) return;
            SelectedSession = row;
            LoadTrace(row.Id);
        }

        /// <summary>轨迹加载（中/右栏数据）。测试直调；生产走 <see cref="LoadTraceFrom"/>（View 后台预取）。</summary>
        public void LoadTrace(long conversationId) =>
            LoadTraceFrom(conversationId, Store.LoadMessages(conversationId), Store.LoadEvents(conversationId));

        public void LoadTraceFrom(long conversationId, List<StoredMessage> messages, List<TrajectoryEventRecord> events)
        {
            Trace = ConversationTraceBuilder.Build(conversationId, messages, WinAgent.Core.Services.TraceView.Ui, events);
            StepRows.Clear();
            foreach (var s in Trace.Steps)
                StepRows.Add(new TraceStepRowVm(s));
            SelectedStep = StepRows.Count > 0 ? StepRows[0] : null;
            Pc(nameof(Trace));
            Pc(nameof(StepRows));
            Pc(nameof(SelectedStep));
        }

        /// <summary>搜索态进入/退出。null/空查询 → 回浏览态（树不重建，审核 C P0-2）。同步执行搜索（测试直调用）。</summary>
        public void ApplySearch(string query, DateTime? fromUtc, DateTime? toUtc)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                HighlightTerm = null;
                SearchMode = false;
                SearchHits.Clear();
                _filteredGroups.Clear();
                SearchStatus = null;
                Pc(nameof(HasSearchResults));
                return;
            }
            ApplySearchResults(query, Store.Search(query.Trim(), fromUtc, toUtc, 100));
        }

        /// <summary>搜索态进入（结果由调用方后台预取——View 侧防抖+后台纪律）。</summary>
        public void ApplySearchResults(string query, List<SessionSearchHit> hits)
        {
            HighlightTerm = query;
            SearchHits.Clear();
            foreach (var h in hits) SearchHits.Add(new SearchHitVm(h));
            BuildFilteredGroups(hits);
            SearchMode = true;
            SearchStatus = hits.Count >= 100 ? SessionManagerText.T("search.overflow") : SessionManagerText.F("search.results", hits.Count);
            Pc(nameof(HasSearchResults));
            Pc(nameof(SearchStatus));
        }

        /// <summary>命中 → 伪 FileGroupVm 分组（默认展开、会话预填 Loaded——不走懒加载）。
        /// 行模型用 ConversationHeader（SessionRowVm 同浏览态），聚合列缺省 0（详情加载时另查）。</summary>
        private void BuildFilteredGroups(List<SessionSearchHit> hits)
        {
            _filteredGroups.Clear();
            foreach (var g in hits.GroupBy(h => h.Filename ?? "")
                                     .OrderByDescending(g => g.Max(x => x.UpdatedAt ?? DateTime.MinValue)))
            {
                var list = g.ToList();
                var groupVm = new FileGroupVm(new ConversationFileGroup
                {
                    Filename = g.Key,
                    ConversationCount = list.Count,
                    TotalMessages = 0,
                    LastUpdatedAt = list.Max(x => x.UpdatedAt)
                }, this);
                foreach (var h in list)
                {
                    groupVm.Sessions.Add(new SessionRowVm(new ConversationHeader
                    {
                        Id = h.ConversationId,
                        Title = h.Title,
                        Filename = h.Filename,
                        UpdatedAt = h.UpdatedAt ?? DateTime.MinValue
                    }, groupVm));
                }
                // 伪组：数据已填，绕过懒加载；默认展开让结果立即可见
                groupVm.MarkLoaded();
                groupVm.IsExpanded = true;
                _filteredGroups.Add(groupVm);
            }
        }

        /// <summary>导航定位（右键"轨迹"/搜索跳转）：展开所属组、选中、滚入视口。返回是否命中。</summary>
        public bool NavigateToConversation(long conversationId)
        {
            ReloadGroups();
            foreach (var g in Groups)
            {
                g.EnsureLoaded();
                var row = g.Sessions.FirstOrDefault(s => s.Id == conversationId);
                if (row != null)
                {
                    g.IsExpanded = true;
                    g.ShowAll = true;
                    SelectSession(row);
                    SearchMode = false;
                    SelectionChangedByNavigation(row);
                    return true;
                }
            }
            return false;
        }

        // ── 多选 / 批量删除（2026-09-25）──
        // 纯逻辑层：勾选状态机 + 删除集计算 + 删除后焦点锚点。复选框/批量条/确认框在 View；
        // 删除执行只经 Store.DeleteConversations / DeleteByFile（本类不直连 ConversationStore）。

        private bool _selectMode;
        /// <summary>复选批量模式（默认关；关时 UI 不生成复选框，单条删除走右键菜单）。</summary>
        public bool SelectMode
        {
            get => _selectMode;
            set { if (_selectMode == value) return; _selectMode = value; Pc(nameof(SelectMode)); }
        }

        /// <summary>当前渲染态全部会话行（浏览态=各组会话；搜索态=命中伪组会话——行型同为 SessionRowVm）。</summary>
        public IEnumerable<SessionRowVm> ActiveSessions => ActiveGroups.SelectMany(g => g.Sessions);

        public int ActiveSessionCount => ActiveSessions.Count();

        /// <summary>当前渲染态的分组数（浏览态=全部文件；搜索态=命中伪组）。</summary>
        public int ActiveFileCount => ActiveGroups.Count();

        /// <summary>
        /// 是否「已全选」：每个组的**全部**会话都已勾选。未加载（折叠且从未展开）的组一律不算全选——
        /// 它的会话还没进内存，"全选"必须先把它们加载出来（用户 2026-09-26 要求全选=所有文件）。
        /// </summary>
        public bool AllChecked
        {
            get
            {
                bool any = false;
                foreach (var g in ActiveGroups)
                {
                    if (g.Sessions.Count == 0) return false;
                    if (!g.Sessions.All(s => s.IsChecked)) return false;
                    any = true;
                }
                return any;
            }
        }

        public int CheckedCount => ActiveSessions.Count(s => s.IsChecked);

        public void SetChecked(SessionRowVm row, bool on)
        {
            if (row == null) return;
            row.IsChecked = on;
            row.Group.RefreshCheckState();
            Pc(nameof(CheckedCount));
            Pc(nameof(AllChecked));
        }

        public void ToggleChecked(SessionRowVm row)
        {
            if (row == null) return;
            SetChecked(row, !row.IsChecked);
        }

        /// <summary>
        /// 文件组勾选 → 级联其**全部**会话（整组语义）。关键：折叠/从未展开的组 Sessions 为空，
        /// 必须先懒加载，否则"勾一个文件"只勾到视图里几行（用户 2026-09-26 反馈的根因）。
        /// 取消勾选无需加载：未加载的组本来就没有勾选项，且 CheckState 已是 false。
        /// </summary>
        public void SetGroupChecked(FileGroupVm group, bool on)
        {
            if (group == null) return;
            if (on) group.EnsureLoaded();
            foreach (var s in group.Sessions) s.IsChecked = on;
            group.RefreshCheckState();
            Pc(nameof(CheckedCount));
            Pc(nameof(AllChecked));
        }

        /// <summary>全选 = **所有文件**的全部会话（含未展开的组，先逐个懒加载）；取消 = 清掉已加载的勾选。</summary>
        public void SetAllChecked(bool on)
        {
            foreach (var g in ActiveGroups)
            {
                if (on) g.EnsureLoaded();
                foreach (var s in g.Sessions) s.IsChecked = on;
                g.RefreshCheckState();
            }
            Pc(nameof(CheckedCount));
            Pc(nameof(AllChecked));
        }

        public void ClearChecked() => SetAllChecked(false);

        /// <summary>待删除会话 id（去重）。</summary>
        public List<long> GetCheckedIds() =>
            ActiveSessions.Where(s => s.IsChecked).Select(s => s.Id).Distinct().ToList();

        /// <summary>被整组勾选的文件组（确认框"整文件组"高门槛/哨兵警示用）。</summary>
        public List<FileGroupVm> GetFullyCheckedGroups() =>
            ActiveGroups.Where(g => g.Sessions.Count > 0 && g.Sessions.All(s => s.IsChecked)).ToList();

        /// <summary>
        /// 删除后焦点锚点：按当前显示顺序取"首个被删行之前的最近存活行"；无则取"末个被删行之后的
        /// 最近存活行"；都无 → null（同级上一条优先，其次下一组——前次调研 §2.4）。
        /// </summary>
        public SessionRowVm FindFocusAnchorAfterRemove(ICollection<long> removedIds)
        {
            if (removedIds == null || removedIds.Count == 0) return null;
            var flat = ActiveSessions.ToList();
            int firstRemoved = flat.FindIndex(s => removedIds.Contains(s.Id));
            if (firstRemoved < 0) return null;
            for (int i = firstRemoved - 1; i >= 0; i--)
                if (!removedIds.Contains(flat[i].Id)) return flat[i];
            int lastRemoved = flat.FindLastIndex(s => removedIds.Contains(s.Id));
            for (int i = lastRemoved + 1; i < flat.Count; i++)
                if (!removedIds.Contains(flat[i].Id)) return flat[i];
            return null;
        }

        /// <summary>按 id 在当前渲染态定位并选中（删除后恢复焦点）。返回是否命中。</summary>
        public bool TrySelectById(long conversationId)
        {
            var row = ActiveSessions.FirstOrDefault(s => s.Id == conversationId);
            if (row == null) return false;
            SelectSession(row);
            return true;
        }
    }
}
