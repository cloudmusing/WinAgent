using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;
using WinAgent.Core.Configuration;
using WinAgent.Core.Llm;
using WinAgent.Core.Services;
using WinAgent.Services;

namespace WinAgent.UI.Wpf
{
    /// <summary>
    /// ModelEditView 的 models.dev 目录建议部分（partial，2026-09-14 方案 v2）。
    /// 拆分原因：原文件含大量历史乱码注释，新逻辑独立成文件从根上绕开（diff 硬校验：乱码行数不变）。
    ///
    /// 交互设计（对应方案 §4）：
    /// - ID 输入防抖 300ms → 目录+存在性合并建议（富项），目录项在前，同 id 双源命中标「端点✓」；
    /// - 富项 ComboBoxItem.Tag=ModelSuggestion，TextSearch.TextPath="Tag.Id" 保证选中回写 id
    ///   而非 ToString() 垃圾（SelectionChanged 再强制一次，双保险）；
    /// - 选中目录项 → 上下文框自动填（仅空值或等于上次目录填充值才覆盖；手填=dirty 保护）；
    /// - 信息分层：tool_call 警示常驻；参考信息（输出/知识截止/发布/供应数/参考价）仅聚焦或悬停时显示；
    ///   「未手填」以占位提示形式并入；ctx=0 复刻运行时链口径按未命中处理；
    /// - 目录 miss 是正常态：零否定提示，下拉只是不出目录项；
    /// - UI 只读内存快照（IsReady/SearchModels/TryGetModel 均不触发懒加载），WarmUpAsync 后台预热。
    /// </summary>
    public partial class ModelEditView
    {
        private sealed class SuggestState
        {
            public ComboBox Combo;
            public ComboBox EffortCombo;
            public TextBox NumBox;
            public ComboBox UnitCombo;
            public TextBlock InfoBar;
            public DispatcherTimer Timer;
            public int LastCatalogFillTokens; // 上次目录自动填值（dirty 保护判定）
            public string LastSelectedId;      // 刚选中过该 id：防抖后不再重弹下拉（选中≠继续输入）
            public bool Composing;            // IME 组合期不弹建议
            public string[] EffortKeysCurrent; // 当前档位下拉对应的键集（目录档位或固定档位，OnSave 按此取键）
        }

        private readonly Dictionary<ComboBox, SuggestState> _suggestStates = new Dictionary<ComboBox, SuggestState>();
        private bool _suggestInitialized;
        private bool _updatingSuggestion;

        // ── 供应商优先流程（2026-09-15：供应商名→下推 URL→取模型→按(URL,模型)挂牌信息） ──
        private bool _providerSuggestWired;
        private bool _updatingProviderSuggest;
        private bool _providerComposing;    // IME 组合期不触发供应商过滤（组合文本非最终输入）
        private bool _providerFormLoading;  // 表单加载窗口：程序化 Text 设置不触发建议（确定性判别，替代焦点嗅探）
        private DateTime _providerProgrammaticOpenUtc; // 最近一次程序化开下拉的时间（防 DropDownOpened 延迟派发重入）
        private DispatcherTimer _providerTimer;
        private string _lastCatalogUrlFill; // 上次目录下推的 BaseUrl（dirty 保护判定）
        private TextBlock _protocolHint;    // 协议-端点错配提示（手切协议且目录只有另一协议面时）

        /// <summary>AddModelIdRow 的挂点：行构建完成后接入目录建议（含档位下拉目录化）。</summary>
        private void AttachSuggest(Grid row, ComboBox cb, ComboBox eff, TextBox ctxNum, ComboBox ctxUnit)
        {
            EnsureSuggestInit();
            PruneOrphanSuggestStates();

            // 行下信息条：常驻单行（超长省略号截断，永不换行——撑爆卡片问题的根治），
            // 关键项贴行展示；完整六段信息放 Tooltip 悬停查看；「采用」为行内超链接。
            var infoBar = new TextBlock
            {
                FontSize = 11,
                Margin = new Thickness(12, 0, 0, 4),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Visibility = Visibility.Collapsed,
                Foreground = SettingsTheme.TextSecondary
            };
            var state = new SuggestState
            {
                Combo = cb,
                EffortCombo = eff,
                NumBox = ctxNum,
                UnitCombo = ctxUnit,
                InfoBar = infoBar,
                EffortKeysCurrent = EffortKeys,
                Timer = new DispatcherTimer(DispatcherPriority.Background)
                {
                    Interval = TimeSpan.FromMilliseconds(300)
                }
            };
            state.Timer.Tick += (s, e) =>
            {
                state.Timer.Stop();
                if (!IsLoaded) return; // 模态窗关闭后 Timer 不再干活（闭包防 root）
                RunSuggest(state);
            };
            _suggestStates[cb] = state;

            // 信息条插到该行正下方（_modelIdStack 为垂直容器；行删除后由 Prune 兜底清理）
            var rowIdx = _modelIdStack.Children.IndexOf(row);
            _modelIdStack.Children.Insert(rowIdx < 0 ? _modelIdStack.Children.Count : rowIdx + 1, infoBar);

            // 缩进对齐 ID 输入框左边线（用户定稿 2026-09-15）：首帧布局完成后按
            // 行内实际偏移（行距 + ID标签距 + 标签实宽 + 输入框左距）一次性校准
            EventHandler alignOnce = null;
            alignOnce = (s2, e2) =>
            {
                var lbl = row.Children.OfType<TextBlock>().FirstOrDefault();
                if (lbl == null || lbl.ActualWidth <= 0) return;
                var left = row.Margin.Left + lbl.Margin.Left + lbl.ActualWidth + cb.Margin.Left;
                infoBar.Margin = new Thickness(left, 0, 0, 4);
                cb.LayoutUpdated -= alignOnce;
            };
            cb.LayoutUpdated += alignOnce;

            // 富项回写机制：**每项**设 TextSearch.Text=id（组合框级 TextPath 会连纯字符串项一起
            // 卷入——字符串项解析不出 Tag.Id → 选中写入空文本，「选择无效」事故根因）。
            // SelectionChanged 再强制一次，双保险；纯字符串项回归 WPF 默认行为（直接写入自身）。
            cb.StaysOpenOnEdit = true; // 输入即出建议需要下拉保持可展开（原 false 与之矛盾）

            cb.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((s, e) => OnSuggestTextChanged(state)));
            cb.AddHandler(Selector.SelectionChangedEvent, new SelectionChangedEventHandler((s, e) => OnSuggestSelectionChanged(state, e)));
            // IME 组合期不弹建议不吞字：TextInputStart=组合开始，TextInput=最终提交（组合结束）
            TextCompositionManager.AddTextInputStartHandler(cb, new TextCompositionEventHandler((s, e) => state.Composing = true));
            TextCompositionManager.AddTextInputHandler(cb, new TextCompositionEventHandler((s, e) => state.Composing = false));

            // 参考信息按需显示：**仅键盘焦点驱动**（2026-09-15 修复：悬停触发会造成布局振荡——
            // 悬停下拉三角→信息条显示→内容变高→滚动条出现→内容整体变窄左移→鼠标脱离控件→
            // 信息条隐藏→内容回弹→鼠标又悬上……窗体不停晃动；焦点不受布局位移影响，天然稳定。
            // InfoBar.IsMouseOver 保留：可见后鼠标移入信息条本身不闪藏。
            cb.GotFocus += (s, e) => UpdateInfoBar(state);
            cb.LostFocus += (s, e) => UpdateInfoBar(state);
            ctxNum.GotFocus += (s, e) => UpdateInfoBar(state);
            ctxNum.LostFocus += (s, e) => UpdateInfoBar(state);

            // 行内字段脏标记（保存按钮蓝/灰驱动；程序化写入由 _updatingSuggestion 抑制）
            ctxNum.TextChanged += (s, e) => { if (!_updatingSuggestion) MarkFormDirty(); };
            ctxUnit.SelectionChanged += (s, e) => { if (!_updatingSuggestion) MarkFormDirty(); };
            if (eff != null) eff.SelectionChanged += (s, e) => { if (!_updatingSuggestion) MarkFormDirty(); };

            UpdateInfoBar(state);
            UpdateEffortOptions(state);
        }

        // ── 思考档位目录化（2026-09-15 用户定稿：模型带档位信息→下拉按目录生成；无信息→回退固定档位） ──

        /// <summary>按当前模型 id 的目录 reasoning_options 重建档位下拉；
        /// 无目录命中/无 effort 型信息时回退固定 EffortKeys。重建保留当前选择（仍在新键集内时）。</summary>
        private void UpdateEffortOptions(SuggestState state)
        {
            if (state.EffortCombo == null) return;
            var keys = EffortKeys;
            var text = (state.Combo.Text ?? "").Trim();
            if (text.Length >= 2 && ModelsDevCatalog.IsReady
                && ModelsDevCatalog.TryGetModel(text, out var m))
            {
                var mapped = MapCatalogEfforts(m);
                if (mapped != null && mapped.Length > 0) keys = mapped;
            }
            if (SameKeys(state.EffortKeysCurrent, keys)) return; // 键集未变不动（防击键抖动）

            var prevKey = state.EffortKeysCurrent != null && state.EffortCombo.SelectedIndex >= 0
                && state.EffortCombo.SelectedIndex < state.EffortKeysCurrent.Length
                    ? state.EffortKeysCurrent[state.EffortCombo.SelectedIndex]
                    : null;
            _updatingSuggestion = true;
            try
            {
                state.EffortCombo.Items.Clear();
                foreach (var k in keys)
                    state.EffortCombo.Items.Add(EffortDisplay(k));
                var idx = prevKey != null ? Array.IndexOf(keys, prevKey) : -1;
                if (idx < 0) idx = Array.IndexOf(keys, "low");
                if (idx < 0) idx = 0;
                state.EffortCombo.SelectedIndex = idx;
                state.EffortKeysCurrent = keys;
            }
            finally { _updatingSuggestion = false; }
        }

        /// <summary>目录档位值映射到 WinAgent 键集（逻辑已下沉 Core：CatalogModel.WinAgentEffortKeys，
        /// 与聊天模型弹窗共用）。返回 null = 无 effort 型信息（回退固定档位）。</summary>
        private static string[] MapCatalogEfforts(CatalogModel m)
            => m?.WinAgentEffortKeys();

        private static bool SameKeys(string[] a, string[] b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (a[i] != b[i]) return false;
            return true;
        }

        /// <summary>OnSave 取档位键：按该行档位下拉实际使用的键集（目录化后与固定 EffortKeys 不同）。</summary>
        private string EffectiveEffortKeyAt(int rowIndex, int selectedIndex)
        {
            var keys = EffortKeys;
            if (rowIndex >= 0 && rowIndex < _modelIdCombos.Count
                && _suggestStates.TryGetValue(_modelIdCombos[rowIndex], out var st)
                && st.EffortKeysCurrent != null && st.EffortKeysCurrent.Length > 0)
            {
                keys = st.EffortKeysCurrent;
            }
            if (selectedIndex < 0) selectedIndex = 0;
            if (selectedIndex >= keys.Length) selectedIndex = keys.Length - 1;
            return keys[selectedIndex];
        }

        private void EnsureSuggestInit()
        {
            if (_suggestInitialized) return;
            _suggestInitialized = true;
            Loaded += (s, e) =>
            {
                EnsureProviderSuggestWiring(); // UI 全部建完后接线（provider/baseUrl 框可能晚于模型行创建）
                ModelsDevCatalog.WarmUpAsync(() =>
                    Dispatcher.BeginInvoke(new Action(OnCatalogReady)));
            };
            Unloaded += (s, e) =>
            {
                if (_providerTimer != null) _providerTimer.Stop();
                foreach (var st in _suggestStates.Values)
                    st.Timer.Stop();
            };
            EnsureProviderSuggestWiring(); // Loaded 已发生过的场景（编辑加载补行）直接接
        }

        /// <summary>目录就绪翻转后刷新一次可见行（解决「用户比后台快」停在拉取中）。</summary>
        private void OnCatalogReady()
        {
            if (!ModelsDevCatalog.IsReady) return;
            foreach (var st in _suggestStates.Values)
                UpdateInfoBar(st);
            UpdateProtocolHint();
            // 预热窗口期（1-3s 解析 4.6MB）输入过的供应商文字当时被静默跳过——就绪后补跑一次过滤，
            // 不要求用户再敲一个字符才能看到下拉（2026-09-16 用户实测「敲了没反应」的候选成因之一）。
            // 只在焦点还在框内时补跑（用户正处于输入态）；加载态程序化文本不补跑
            if (_providerBox != null && _providerBox.SelectedItem == null
                && _providerBox.IsKeyboardFocusWithin
                && !string.IsNullOrWhiteSpace(_providerBox.Text))
                RunProviderSuggest();
        }

        // ── 供应商优先流程 ──

        /// <summary>接线供应商建议：供应商框输入→目录建议（选中下推 URL）；BaseUrl 失焦→host 反查回填供应商名。
        /// 与既有预设机制共存：预设项 Tag=分组键(string)走原 ApplyPreset，目录项 Tag=CatalogProvider 走本类。</summary>
        private void EnsureProviderSuggestWiring()
        {
            if (_providerSuggestWired || _providerBox == null || _baseUrlBox == null) return;
            _providerSuggestWired = true;
            _providerTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(300)
            };
            _providerTimer.Tick += (s, e) =>
            {
                _providerTimer.Stop();
                if (!IsLoaded) return;
                RunProviderSuggest();
            };
            _providerBox.AddHandler(TextBoxBase.TextChangedEvent,
                new TextChangedEventHandler((s, e) =>
                {
                    if (_updatingProviderSuggest) return;
                    // 程序化文本由 _updatingProviderSuggest（同步期）与 _providerFormLoading（加载/
                    // 模板延迟应用期）双重覆盖。**不能再用 SelectedItem!=null 做守卫**（2026-09-16
                    // 复现宿主 v3 实测钉死：IsTextSearchEnabled=false 后 WPF 编辑文本不再自动清除
                    // 选中，新增表单 SetProviderValue("custom") 选中预设项后该守卫永久拦截用户输入，
                    // 表现为"新增时打字完全没有过滤下拉"）
                    if (_providerFormLoading)
                    {
                        AppLogger.Info("[ProviderSuggest] skip: form loading (programmatic text)");
                        return;
                    }
                    _providerTimer.Stop();
                    _providerTimer.Start();
                }));
            // IME 组合期防护（2026-09-16 依据日志重做）：
            // - 组合期照常过滤但不开弹层（FillProviderCatalogItems.openDropdown）；
            // - TextInput（组合上屏/裸字母提交）后补触发一轮——提交文本与组合内联文本相同时
            //   TextChanged 不再发，防抖不会自然到来；
            // - Esc 取消组合**不派发任何事件**（WPF 公开面只有 TextInputStart/Update/TextInput），
            //   组合标志会永久卡死导致后续输入全被吞（实测 kimi 零日志根因）——按键层兜底复位。
            TextCompositionManager.AddTextInputStartHandler(_providerBox,
                new TextCompositionEventHandler((s, e) => _providerComposing = true));
            TextCompositionManager.AddTextInputHandler(_providerBox,
                new TextCompositionEventHandler((s, e) =>
                {
                    _providerComposing = false;
                    // 不检查 SelectedItem（同 TextChanged 守卫教训：TextSearch 关闭后选中不清除）
                    if (!_updatingProviderSuggest && !_providerFormLoading)
                    {
                        _providerTimer.Stop();
                        _providerTimer.Start();
                    }
                }));
            _providerBox.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape && _providerComposing)
                {
                    _providerComposing = false;
                    if (!string.IsNullOrWhiteSpace(_providerBox.Text))
                    {
                        _providerTimer.Stop();
                        _providerTimer.Start();
                    }
                }
            };
            _providerBox.AddHandler(Selector.SelectionChangedEvent,
                new SelectionChangedEventHandler((s, e) => OnProviderCatalogSelectionChanged(e)));
            // 点击展开也目录化（2026-09-15 用户定稿）：空/短文本出目录热度前N，≥2字符按输入过滤。
            // 键盘路径程序化开下拉时 _updatingProviderSuggest=true，在 OnProviderDropDownOpened 里被挡住。
            _providerBox.DropDownOpened += (s, e) => OnProviderDropDownOpened();
            _baseUrlBox.LostFocus += (s, e) => OnBaseUrlLostFocus();
            HookFormDirty(); // 表单脏标记（保存按钮蓝/灰驱动）

            // 协议-端点错配提示（2026-09-15 方案C）：手切协议后，若目录只收录了该供应商的另一
            // 协议面（如 DeepSeek 目录只有 openai 面，用户切 anthropic），提示确认 URL——不自动改
            // （各家 anthropic 路径无规律，自动改易帮倒忙）。提示条插在协议行正下方。
            if (_protocolBox != null)
            {
                _protocolHint = new TextBlock
                {
                    FontSize = 11,
                    Margin = new Thickness(102, 0, 12, 4), // 与协议输入框左缘对齐(标签宽90+行距12)
                    TextWrapping = TextWrapping.Wrap,
                    Visibility = Visibility.Collapsed,
                    Foreground = SettingsTheme.DangerRed
                };
                if (_protocolBox.Parent is Panel protoRow && protoRow.Parent is Panel card)
                {
                    var idx = card.Children.IndexOf(protoRow);
                    card.Children.Insert(idx < 0 ? card.Children.Count : idx + 1, _protocolHint);
                }
                _protocolBox.SelectionChanged += (s, e) => UpdateProtocolHint();
            }
        }

        /// <summary>协议与目录收录面错配检查：选中协议 ≠ 目录推导协议（且目录有明确推导）时提示。</summary>
        private void UpdateProtocolHint()
        {
            if (_protocolHint == null || _protocolBox == null) return;
            string hint = null;
            if (ModelsDevCatalog.IsReady)
            {
                var selected = (_protocolBox.SelectedItem as ComboBoxItem)?.Tag as string;
                if (!string.IsNullOrEmpty(selected)
                    && ModelsDevCatalog.TryGetProviderByIdOrName(ResolveCurrentProviderId() ?? "", out var cp)
                    && !string.IsNullOrEmpty(cp.SuggestedProtocol)
                    && !string.Equals(selected, cp.SuggestedProtocol, StringComparison.OrdinalIgnoreCase))
                {
                    hint = Lang.T("modelEdit.catalog.protocolMismatchHint", cp.SuggestedProtocol);
                }
            }
            _protocolHint.Text = hint;
            _protocolHint.Visibility = hint != null ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RunProviderSuggest()
        {
            if (_updatingProviderSuggest || _providerBox == null) return;
            // 键盘路径 = 一边输入一边过滤（2026-09-16 用户定稿）：从第一个字符起出候选、下拉随之展开；
            // 清空到 0 字符出热度前 N。只过滤、**永不自动选中**——选中只认点击/方向键+回车
            // （IsTextSearchEnabled=false，见 BuildBasicCard）。
            // IME 组合期也开下拉（2026-09-16 终局修正：此前"组合期开弹层泄漏捕获致整窗假死"系误诊
            // ——复现宿主心跳全程 wpfCapture=null，假死真凶是 SelectedItem 守卫，已删。过滤本就跟着
            // 组合文本实时收窄，下拉与输入法候选窗并存为浏览器地址栏同款行为）。
            var hits = ProviderHitsFor(_providerBox.Text);
            AppLogger.Info($"[ProviderSuggest] text='{(_providerBox.Text ?? "").Trim()}' ready={ModelsDevCatalog.IsReady} hits={(hits == null ? -1 : hits.Count)} composing={_providerComposing}");
            if (hits == null) return; // 目录未就绪：预设兜底保持现状，不动（就绪后 OnCatalogReady 补跑）
            if (hits.Count == 0)
            {
                RestoreProviderItems(); // 目录未收录（自建中转）：零否定提示，预设兜底
                return;
            }
            FillProviderCatalogItems(hits);
        }

        /// <summary>点击展开（非输入触发）：目录就绪即展示目录列表——空文本出热度前 N，
        /// 有输入按输入过滤；每次展开都刷新，顺带消除上轮建议的陈旧列表。同样永不自动选中。</summary>
        private void OnProviderDropDownOpened()
        {
            if (_updatingProviderSuggest || _providerBox == null) return;
            _providerComposing = false; // 用户点击展开=组合已结束（点击通常会取消组合）
            // 程序化开下拉（输入过滤路径 FillProviderCatalogItems）触发的本事件若延迟派发到
            // finally 之后，这里会重入刷新造成开-关回路；时间戳拦住最近一次程序化开。
            if ((DateTime.UtcNow - _providerProgrammaticOpenUtc).TotalMilliseconds < 400) return;
            if (_providerBox.SelectedItem != null) return; // 选中态：保持当前选中对应的列表
            var hits = ProviderHitsFor(_providerBox.Text);
            if (hits == null) return; // 目录未就绪（离线首启）：预设兜底，保持现状
            if (hits.Count == 0)
            {
                RestoreProviderItems(); // 有输入但无命中：预设兜底（与键盘路径口径一致）
                return;
            }
            FillProviderCatalogItems(hits);
        }

        /// <summary>按当前文本取目录供应商候选：空文本=热度前 N（点击展开/清空重输的默认列表），
        /// 非空=模糊过滤（单字符起）。目录未就绪返回 null（调用方保持预设兜底）。</summary>
        private List<CatalogProvider> ProviderHitsFor(string text)
        {
            if (!ModelsDevCatalog.IsReady) return null;
            var t = (text ?? "").Trim();
            return t.Length == 0
                ? ModelsDevCatalog.TopProviders(20)
                : ModelsDevCatalog.SearchProviders(t, 8);
        }

        /// <summary>把可编辑 ComboBox 的光标钉到文本末尾并取消选区（2026-09-16 用户实测：
        /// 过滤下拉弹出时编辑框既有文字被全选，继续打字会整段替换）——WPF 在弹层打开/文本
        /// 程序化回写时会 SelectAll，输入体验即"打一个字清空重输"。</summary>
        private static void CaretToEnd(System.Windows.Controls.ComboBox cb)
        {
            var tb = cb.Template != null && cb.Template.FindName("PART_EditableTextBox", cb) is System.Windows.Controls.TextBox t
                ? t : null;
            if (tb == null) return;
            tb.CaretIndex = (tb.Text ?? "").Length;
            tb.Select((tb.Text ?? "").Length, 0);
        }

        /// <summary>目录供应商项填充（内容格式/TextSearch 与选中回写契约集中在这一处）。
        /// IME 组合期也开下拉（"组合期泄漏捕获"系误诊，真凶 SelectedItem 守卫已删）。</summary>
        private void FillProviderCatalogItems(List<CatalogProvider> hits)
        {
            if (_providerBox == null) return;
            _updatingProviderSuggest = true;
            try
            {
                _providerBox.SelectedItem = null; // 先解除选中：防 Items.Clear 触发 WPF 重置编辑框文本（与 RunSuggest 同款加固）
                _providerBox.Items.Clear();
                foreach (var cp in hits)
                {
                    var host = cp.ApiUrl != null ? cp.ApiUrl : Lang.T("modelEdit.catalog.providerNoUrl");
                    var item = new ComboBoxItem
                    {
                        Content = $"{cp.DisplayName} · {host} · {Lang.T("modelEdit.catalog.providerModels", cp.ModelCount)}",
                        Tag = cp
                    };
                    TextSearch.SetText(item, cp.DisplayName);
                    _providerBox.Items.Add(item);
                }
                // 开下拉条件：焦点在框内**或鼠标悬停**（2026-09-16 日志实测：输入后 300ms 防抖到期时
                // 焦点可能已不在框内——Background 优先级延迟派发/用户点击别处——此时照开只打扰不帮忙；
                // 鼠标还悬在框上说明用户仍在交互，应开）
                if (_providerBox.IsKeyboardFocusWithin || _providerBox.IsMouseOver)
                {
                    _providerProgrammaticOpenUtc = DateTime.UtcNow; // 供 OnProviderDropDownOpened 防重入判定
                    _providerBox.IsDropDownOpen = true;
                    CaretToEnd(_providerBox); // 弹层打开会全选既有文字→继续打字会整段替换，钉尾取消选区
                    AppLogger.Info($"[ProviderSuggest] dropdown opened, items={hits.Count}");
                }
                else
                {
                    AppLogger.Info($"[ProviderSuggest] dropdown not opened (focus={_providerBox.IsKeyboardFocusWithin} hover={_providerBox.IsMouseOver}), items={hits.Count}");
                }
            }
            finally { _updatingProviderSuggest = false; }
        }

        /// <summary>还原预设供应商列表（目录建议退场时）。</summary>
        private void RestoreProviderItems()
        {
            if (_providerBox == null) return;
            var hasCatalogItems = _providerBox.Items.OfType<ComboBoxItem>()
                .Any(i => i.Tag is CatalogProvider);
            if (!hasCatalogItems) return;
            _updatingProviderSuggest = true;
            try
            {
                var cur = _providerBox.Text;
                _providerBox.SelectedItem = null; // 先解除选中：防 Items.Clear 触发 WPF 重置编辑框文本
                _providerBox.IsDropDownOpen = false;
                PopulateProviderCombo();
                _providerBox.Text = cur;
            }
            finally { _updatingProviderSuggest = false; }
        }

        /// <summary>目录供应商项选中：填显示名 + **协议与 URL 一起自动下推**（2026-09-15 定稿：
        /// 目录供应商条目本身绑定协议——npm 推导（@ai-sdk/openai-compatible→openai-compatible、
        /// @ai-sdk/anthropic→anthropic），映射不明确（azure/google 等原生 SDK 型）保持用户手选。
        /// URL 仅空值/上次下推值时填（dirty 保护）+ 文档 Tooltip。</summary>
        private void OnProviderCatalogSelectionChanged(SelectionChangedEventArgs e)
        {
            if (_updatingProviderSuggest) return;
            var cp = (_providerBox.SelectedItem as ComboBoxItem)?.Tag as CatalogProvider;
            if (cp == null) return; // 预设项(Tag=string)走既有 ProviderCombo_SelectionChanged

            _updatingProviderSuggest = true;
            try
            {
                _providerBox.Text = cp.DisplayName;
                if (!string.IsNullOrEmpty(cp.DocUrl))
                    _providerBox.ToolTip = Lang.T("modelEdit.catalog.providerDocTip", cp.DocUrl);
            }
            finally { _updatingProviderSuggest = false; }
            var proto = cp.SuggestedProtocol;
            if (!string.IsNullOrEmpty(proto))
                SelectProtocol(proto);
            FillBaseUrlFromCatalog(cp);
            UpdateProtocolHint();
            RefreshAllModelIdComboItems(); // 供应商已定：模型ID默认候选改为该供应商供应的目录模型（拉取列表在场时以拉取为准）
        }

        private void FillBaseUrlFromCatalog(CatalogProvider cp)
        {
            if (cp == null || string.IsNullOrEmpty(cp.ApiUrl) || _baseUrlBox == null) return;
            var cur = (_baseUrlBox.Text ?? "").Trim();
            if (cur.Length != 0 && cur != _lastCatalogUrlFill)
                return; // 用户手填过 URL：不覆盖（信息可从建议项里看到官方值）
            _lastCatalogUrlFill = cp.ApiUrl;
            _baseUrlBox.Text = cp.ApiUrl;
        }

        /// <summary>反向识别：手填 BaseUrl 失焦时 host 匹配目录 → 供应商框为空则回填供应商名。</summary>
        private void OnBaseUrlLostFocus()
        {
            if (_providerBox == null || !ModelsDevCatalog.IsReady) return;
            if (!string.IsNullOrWhiteSpace(_providerBox.Text) || _providerBox.SelectedItem != null) return;
            if (!ModelsDevCatalog.TryGetProviderByBaseUrl(_baseUrlBox.Text, out var cp)) return;
            _updatingProviderSuggest = true;
            try { _providerBox.Text = cp.DisplayName; }
            finally { _updatingProviderSuggest = false; }
            _lastCatalogUrlFill = (_baseUrlBox.Text ?? "").Trim();
            UpdateProtocolHint();
        }

        /// <summary>当前条目对应的目录供应商 id：BaseUrl host 反查优先（URL 是事实源），回落供应商名匹配。</summary>
        private string ResolveCurrentProviderId()
        {
            var url = (_baseUrlBox != null ? _baseUrlBox.Text : null)?.Trim();
            if (!string.IsNullOrEmpty(url)
                && ModelsDevCatalog.TryGetProviderByBaseUrl(url, out var byUrl))
                return byUrl.Id;
            var name = (_providerBox != null ? _providerBox.Text : null)?.Trim();
            if (!string.IsNullOrEmpty(name)
                && ModelsDevCatalog.TryGetProviderByIdOrName(name, out var byName))
                return byName.Id;
            return null;
        }

        private void OnSuggestTextChanged(SuggestState state)
        {
            if (_updatingSuggestion) return;
            MarkFormDirty();
            UpdateInfoBar(state);
            UpdateEffortOptions(state);
            state.Timer.Stop();
            state.Timer.Start();
        }

        private void OnSuggestSelectionChanged(SuggestState state, SelectionChangedEventArgs e)
        {
            if (_updatingSuggestion) return;

            var sugg = (state.Combo.SelectedItem as ComboBoxItem)?.Tag as ModelSuggestion;
            if (sugg != null)
            {
                state.LastSelectedId = sugg.Id;
                _updatingSuggestion = true;
                try
                {
                    state.Combo.Text = sugg.Id; // 双保险：编辑框恰为 id（防展示串泄漏进 Text 落库）
                    if (sugg.FromCatalog && sugg.Catalog != null)
                        ApplyCatalogAutofill(state, sugg.Catalog, force: true); // 显式切换模型：新窗口生效
                }
                finally { _updatingSuggestion = false; }
            }
            else
            {
                // 纯字符串项（预设/端点拉取）：WPF 默认行为写入自身文本；若目录也收录了该 id，顺带填默认上下文
                var plain = state.Combo.SelectedItem as string;
                if (!string.IsNullOrEmpty(plain))
                {
                    state.LastSelectedId = plain;
                    if (ModelsDevCatalog.IsReady
                        && ModelsDevCatalog.TryGetModel(plain, out var pm) && pm.Context > 0)
                        ApplyCatalogAutofill(state, pm, force: true); // 显式切换模型：新窗口生效
                }
            }
            UpdateInfoBar(state);
            UpdateEffortOptions(state);
        }

        /// <summary>防抖到期：手填完整 id 先自动填目录默认上下文，再合并建议填充富项下拉。</summary>
        private void RunSuggest(SuggestState state)
        {
            if (_updatingSuggestion) return;
            var text = (state.Combo.Text ?? "").Trim();
            // 单字符起即过滤（2026-09-16 用户定稿：与供应商框一致的边输边滤）；清空到 0 字符还原分层默认列表
            if (!ModelsDevCatalog.IsReady || text.Length == 0)
            {
                RestorePlainItems(state);
                return;
            }

            // 刚选中（目录富项或端点列表纯 id）：不重建下拉——保留当前列表供继续选择别的模型；
            // 更关键的是避免 Items.Clear 在选中态下触发 WPF 把编辑框文本重置为空
            // （实测「获取模型列表后点选，输入框为空」的根因：选中→文本写入→防抖重建→清空）。
            if (text == state.LastSelectedId) return;

            // 手填完整模型 id（未走下拉选择）：目录精确命中即自动填默认上下文（dirty 保护不覆盖手填值）
            if (ModelsDevCatalog.TryGetModel(text, out var exact) && exact.Context > 0)
            {
                ApplyCatalogAutofill(state, exact);
                UpdateInfoBar(state);
            }

            var catalogHits = ModelsDevCatalog.SearchModels(text, 10); // 纯快照，1-5ms
            var presetIds = PresetIdsForCombo();
            var fetchedIds = _fetchedModels.Select(f => f?.Id).Where(id => !string.IsNullOrEmpty(id)).ToList();
            var providerId = ResolveCurrentProviderId(); // 本端点供应的模型排最前+端点✓（软引导）
            List<ModelSuggestion> suggestions;
            AppLogger.Info($"[ModelIdSuggest] text='{text}' catalogHits={catalogHits.Count} fetched={fetchedIds.Count} providerId={providerId ?? "null"} focus={state.Combo.IsKeyboardFocusWithin} composing={state.Composing}");
            if (fetchedIds.Count > 0)
            {
                // 【获取模型列表】后以端点返回为准（2026-09-16 用户定稿）：候选=拉取列表（按输入过滤），
                // 目录命中仅用于富化元数据（端点✓/窗口/价格），预设退场
                var fetchedSet = new HashSet<string>(fetchedIds, StringComparer.OrdinalIgnoreCase);
                var fetchedCatalog = catalogHits
                    .Where(m => fetchedSet.Contains(string.IsNullOrEmpty(m.ShortId) ? m.Id : m.ShortId) || fetchedSet.Contains(m.Id))
                    .ToList();
                suggestions = ModelSuggestions.Build(text, fetchedCatalog, new List<string>(), fetchedIds, 12, providerId: null);
            }
            else
            {
                suggestions = ModelSuggestions.Build(text, catalogHits, presetIds, fetchedIds, 12, providerId);
            }
            if (suggestions.Count == 0)
            {
                RestorePlainItems(state); // 目录 miss 是正常态：只是不出目录项
                return;
            }

            _updatingSuggestion = true;
            try
            {
                var cur = state.Combo.Text;
                state.Combo.SelectedItem = null; // 先解除选中：防 Items.Clear 触发 WPF 清空编辑框文本
                state.Combo.Items.Clear();
                foreach (var sugg in suggestions)
                    state.Combo.Items.Add(BuildSuggestItem(sugg));
                state.Combo.Text = cur;
                CaretToEnd(state.Combo); // 程序化回写文本会全选，用户继续打字将整段替换——钉尾
                if (state.Combo.IsKeyboardFocusWithin)
                {
                    state.Combo.IsDropDownOpen = true;
                    CaretToEnd(state.Combo); // 弹层打开再次全选，开后再钉一次
                    AppLogger.Info($"[ModelIdSuggest] dropdown opened, items={suggestions.Count}");
                }
                else
                {
                    AppLogger.Info($"[ModelIdSuggest] dropdown not opened (focus=False), items={suggestions.Count}");
                }
            }
            finally { _updatingSuggestion = false; }
        }

        /// <summary>还原为原版纯 id 下拉（预设目录 + 端点拉取）。</summary>
        private void RestorePlainItems(SuggestState state)
        {
            var hasRichItems = state.Combo.Items.Count > 0 && state.Combo.Items.OfType<ComboBoxItem>().Any();
            if (!hasRichItems) return;
            _updatingSuggestion = true;
            try
            {
                var cur = state.Combo.Text;
                state.Combo.IsDropDownOpen = false;
                FillModelIdComboItems(state.Combo);
                state.Combo.Text = cur;
            }
            finally { _updatingSuggestion = false; }
        }

        private ComboBoxItem BuildSuggestItem(ModelSuggestion sugg)
        {
            string text;
            if (sugg.Catalog != null)
            {
                var c = sugg.Catalog;
                var segs = new List<string> { c.Name ?? sugg.Id, DescribeTokens(c.Context, c.Output) };
                var price = DescribePrice(c);
                if (price != null) segs.Add(price);
                segs.Add(DescribeBadges(c));
                text = string.Join(" · ", segs);
            }
            else
            {
                text = sugg.Id;
            }
            if (sugg.EndpointVerified)
                text += " · " + Lang.T("modelEdit.catalog.endpointVerified");
            var item = new ComboBoxItem { Content = text, Tag = sugg };
            TextSearch.SetText(item, sugg.Id); // 每项级回写文本：选中/type-ahead 用 id，不碰纯字符串项
            return item;
        }

        /// <summary>自动填充：上下文取值优先当前供应商挂牌值（该端点声明的窗口），缺失回落聚合首遇值。
        /// 手填保护（force=false，打字被动命中的路径）：仅当框为空、或当前值==上次目录填充值时才写。
        /// force=true（2026-09-16 用户定稿：从下拉**显式切换模型**时）：新模型的窗口直接生效——
        /// 编辑表单加载的旧模型配置值/旧模型的目录值不是"用户手填"，不应用它挡住切换后的新值。</summary>
        private void ApplyCatalogAutofill(SuggestState state, CatalogModel c, bool force = false)
        {
            var ctx = ResolvePreferredContext(c);
            if (ctx <= 0) return;
            var current = ParseCurrentTokens(state);
            if (!force && current != 0 && current != state.LastCatalogFillTokens)
                return; // 用户手填过：不覆盖（信息条提供「点此采用」）
            FillContextTokens(state, ctx);
            state.LastCatalogFillTokens = ctx;
            MarkFormDirty(); // 目录自动填充改变了表单值：视为可保存
        }

        /// <summary>信息条「点此采用」：无视 dirty 强制采用目录值（同样优先挂牌）。</summary>
        private void ForceApplyCatalogValue(SuggestState state, CatalogModel c)
        {
            if (c == null) return;
            var ctx = ResolvePreferredContext(c);
            if (ctx <= 0) return;
            FillContextTokens(state, ctx);
            state.LastCatalogFillTokens = ctx;
            MarkFormDirty();
            UpdateInfoBar(state);
        }

        /// <summary>优先当前供应商挂牌的上下文，缺失回落聚合值。</summary>
        private int ResolvePreferredContext(CatalogModel m)
        {
            if (m == null) return 0;
            var pid = ResolveCurrentProviderId();
            if (pid != null)
            {
                var listing = m.GetListing(pid);
                if (listing != null && listing.Context > 0) return listing.Context;
            }
            return m.Context;
        }

        private void FillContextTokens(SuggestState state, int tokens)
        {
            ContextTokenFormat.Split(tokens, out var num, out var unit);
            _updatingSuggestion = true;
            try
            {
                state.NumBox.Text = num > 0 ? num.ToString() : "";
                if (state.UnitCombo != null)
                    state.UnitCombo.SelectedItem = unit; // Items 固定 ""/K/M
                // 记录显示粒度值（K/M 取整的往返值，如 1048576→1048K→1048000），与
                // ParseCurrentTokens 同口径——否则下次 dirty 保护/一致性比对必误判
                state.LastCatalogFillTokens = ContextTokenFormat.Combine(num, unit);
            }
            finally { _updatingSuggestion = false; }
        }

        private int ParseCurrentTokens(SuggestState state)
        {
            var num = int.TryParse(state.NumBox?.Text, out var n) ? n : 0;
            if (num <= 0) return 0;
            var unit = state.UnitCombo?.SelectedItem as string ?? "";
            return ContextTokenFormat.Combine(num, unit);
        }

        private List<string> PresetIdsForCombo()
        {
            var ids = new List<string>();
            var preset = ModelGrouping.FirstPresetOfGroup(_activeGroup);
            if (preset?.ModelCatalog != null)
                ids.AddRange(preset.ModelCatalog
                    .Where(x => !string.IsNullOrWhiteSpace(x?.Id))
                    .Select(x => x.Id));
            return ids;
        }

        // ── 信息条：警示常驻、参考按需（方案 §4.4 分层） ──

        // ── 信息条：常驻单行关键项 + Tooltip 全量（2026-09-15 定稿：不换行防撑卡，信息要全走悬停） ──

        private void UpdateInfoBar(SuggestState state)
        {
            PruneOrphanSuggestStates();
            var text = (state.Combo.Text ?? "").Trim();
            ModelsDevCatalog.TryGetModel(text, out var m); // 纯快照
            var hasCatalogCtx = m != null && m.Context > 0; // ctx=0 复刻运行时链：按未命中处理
            var warning = m != null && !m.ToolCall; // 共识口径，与徽章同源
            var filled = ParseCurrentTokens(state) > 0;

            state.InfoBar.Inlines.Clear();
            state.InfoBar.Foreground = warning ? SettingsTheme.DangerRed : SettingsTheme.TextSecondary;
            state.InfoBar.ToolTip = m != null ? BuildFullTooltip(m, warning) : null;

            if (warning)
                state.InfoBar.Inlines.Add(new Run(Lang.T("modelEdit.catalog.noToolCall")));

            var segs = new List<string>();
            string paren = null;
            CatalogModel applyCandidate = null;

            if (!ModelsDevCatalog.IsReady)
            {
                if (!filled && text.Length >= 2)
                    segs.Add(Lang.T("modelEdit.catalog.notReady"));
                else if (!filled)
                    segs.Add(Lang.T("modelEdit.catalog.fallbackEntry"));
            }
            else if (m == null || !hasCatalogCtx)
            {
                if (!filled)
                    segs.Add(Lang.T("modelEdit.catalog.fallbackEntry"));
            }
            else
            {
                var preferred = ResolvePreferredContext(m);
                // 用户定稿格式：知识截止: X,窗口:Y,输出上限:Z ( 目录兜底：… ) · 采用
                if (!string.IsNullOrEmpty(m.Knowledge))
                    segs.Add(Lang.T("modelEdit.catalog.lineKnowledge", m.Knowledge));
                segs.Add(Lang.T("modelEdit.catalog.lineContext", DescribeTokensCompact(preferred)));
                var outp = PreferredOutput(m);
                if (outp > 0)
                    segs.Add(Lang.T("modelEdit.catalog.lineOutput", DescribeTokensCompact(outp)));

                // 一致性比对用显示粒度（2026-09-16 用户实测误报：目录 1048576 显示 1048K，
                // 框内往返值 1048000≠1048576 被误判"与数据库不符"）——框值等于目录值的
                // K/M 取整往返形态即视为一致
                ContextTokenFormat.Split(preferred, out var pNum, out var pUnit);
                var preferredDisplay = ContextTokenFormat.Combine(pNum, pUnit);
                if (!filled)
                    paren = Lang.T("modelEdit.catalog.fallbackCatalog", DescribeTokensCompact(preferred));
                else
                {
                    var cur = ParseCurrentTokens(state);
                    if (cur != preferred && cur != preferredDisplay)
                    {
                        paren = Lang.T("modelEdit.catalog.mismatchParen");
                        applyCandidate = m; // 手填值≠目录值：行内「采用」链接，点击强制采用（dirty 语义保留）
                    }
                }
            }

            if (segs.Count > 0)
            {
                if (state.InfoBar.Inlines.Count > 0)
                    state.InfoBar.Inlines.Add(new Run("  "));
                var line = string.Join(",", segs);
                if (paren != null) line += "  " + paren;
                state.InfoBar.Inlines.Add(new Run(line));
            }

            if (applyCandidate != null)
            {
                var captured = applyCandidate;
                var hl = new Hyperlink(new Run(" · " + Lang.T("modelEdit.catalog.applyShort")))
                {
                    Foreground = SettingsTheme.AccentBrush
                };
                hl.Click += (s2, e2) => ForceApplyCatalogValue(state, captured);
                state.InfoBar.Inlines.Add(hl);
            }

            state.InfoBar.Visibility = state.InfoBar.Inlines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>输出上限：优先本端点挂牌值，缺失回落聚合值。</summary>
        private int PreferredOutput(CatalogModel m)
        {
            var pid = ResolveCurrentProviderId();
            if (pid != null)
            {
                var lst = m.GetListing(pid);
                if (lst != null && lst.Output > 0) return lst.Output;
            }
            return m.Output;
        }

        /// <summary>本端挂牌价（in/out 合并串）；无挂牌返回 null。</summary>
        private string PreferredListingPrice(CatalogModel m)
        {
            var pid = ResolveCurrentProviderId();
            if (pid == null) return null;
            var lst = m.GetListing(pid);
            if (lst == null || (!lst.CostIn.HasValue && !lst.CostOut.HasValue)) return null;
            return DescribeListingPrice(lst);
        }

        /// <summary>Tooltip 全量信息：多行结构化（信息要全的载体，不占行内空间）。</summary>
        private string BuildFullTooltip(CatalogModel m, bool warning)
        {
            var pid = ResolveCurrentProviderId();
            var lines = new List<string>
            {
                $"{m.Name}  ({m.Id})" + (m.ProviderCount > 1 ? " · " + Lang.T("modelEdit.catalog.refProviders", m.ProviderCount) : "")
            };
            var seg2 = new List<string> { Lang.T("modelEdit.catalog.refOutput", DescribeTokensCompact(PreferredOutput(m))) };
            if (!string.IsNullOrEmpty(m.Knowledge)) seg2.Add(Lang.T("modelEdit.catalog.refKnowledge", m.Knowledge));
            if (!string.IsNullOrEmpty(m.ReleaseDate)) seg2.Add(Lang.T("modelEdit.catalog.refRelease", m.ReleaseDate));
            lines.Add(string.Join(" · ", seg2));
            var prices = new List<string>();
            var lp = PreferredListingPrice(m);
            if (lp != null) prices.Add(Lang.T("modelEdit.catalog.listingPrice", lp));
            var global = DescribePrice(m);
            if (global != null) prices.Add(Lang.T("modelEdit.catalog.globalPrice", global));
            if (prices.Count > 0) lines.Add(string.Join(" · ", prices));
            if (pid != null && ModelsDevCatalog.TryGetProviderByIdOrName(pid, out var cp))
            {
                var host = string.IsNullOrEmpty(cp.ApiUrl) ? "" : " · " + cp.ApiUrl;
                lines.Add($"{cp.DisplayName}{host}" + (string.IsNullOrEmpty(cp.DocUrl) ? "" : "\n" + cp.DocUrl));
            }
            if (warning) lines.Add(Lang.T("modelEdit.catalog.noToolCall"));
            return string.Join("\n", lines);
        }

        private static string DescribeListingPrice(ProviderListing l)
        {
            var pin = l.CostIn.HasValue ? "$" + l.CostIn.Value.ToString("0.####") : null;
            var pout = l.CostOut.HasValue ? "$" + l.CostOut.Value.ToString("0.####") : null;
            if (pin == null) return pout + "/M";
            if (pout == null) return pin + "/M";
            return pin + "/" + pout + "/M";
        }

        // ── 展示辅助 ──

        private static string DescribeTokens(int ctx, int output)
        {
            return DescribeTokensCompact(ctx) + " / " + DescribeTokensCompact(output);
        }

        private static string DescribeTokensCompact(int tokens)
        {
            if (tokens <= 0) return "?";
            ContextTokenFormat.Split(tokens, out var num, out var unit);
            return num + unit;
        }

        private static string DescribePrice(CatalogModel m)
        {
            if (!m.CostInMin.HasValue)
            {
                // 免费判据：目录明确标 0（min 与 max 皆 0）≠ 无价
                return m.CostOutMin.HasValue && m.CostOutMin.Value == 0 && m.CostOutMax.GetValueOrDefault() == 0
                    ? Lang.T("modelEdit.catalog.refPrice", Lang.T("modelEdit.catalog.free"))
                    : null;
            }
            var price = m.CostInMin.Value == m.CostInMax.Value
                ? "$" + m.CostInMin.Value.ToString("0.####")
                : "$" + m.CostInMin.Value.ToString("0.####") + "~" + m.CostInMax.Value.ToString("0.####");
            return Lang.T("modelEdit.catalog.refPrice", price + "/M");
        }

        private static string DescribeBadges(CatalogModel m)
        {
            var tool = m.ToolCall ? Lang.T("modelEdit.catalog.badgeTool") + "✓" : Lang.T("modelEdit.catalog.badgeTool") + "✗";
            var think = m.Reasoning ? Lang.T("modelEdit.catalog.badgeThink") + "✓" : Lang.T("modelEdit.catalog.badgeThink") + "–";
            var vision = m.Attachment ? Lang.T("modelEdit.catalog.badgeVision") + "✓" : Lang.T("modelEdit.catalog.badgeVision") + "–";
            return tool + " " + think + " " + vision;
        }

        /// <summary>清理孤儿状态（行删除走原版 RemoveModelIdRow，状态表按引用惰性回收）。</summary>
        private void PruneOrphanSuggestStates()
        {
            if (_suggestStates.Count == 0) return;
            var orphans = _suggestStates.Where(kv => !_modelIdCombos.Contains(kv.Key)).ToList();
            foreach (var kv in orphans)
            {
                kv.Value.Timer.Stop();
                _modelIdStack.Children.Remove(kv.Value.InfoBar);
                _suggestStates.Remove(kv.Key);
            }
        }
    }
}
