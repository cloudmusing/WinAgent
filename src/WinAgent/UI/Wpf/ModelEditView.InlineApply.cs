using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using WinAgent.Core.Configuration;
using WinAgent.Services;

namespace WinAgent.UI.Wpf
{
    /// <summary>
    /// ModelEditView 的内嵌即时生效部分（partial，设置页 ZCode 化 2026-10-12 方案 P4/D3）。
    /// 仅 _embedded 模式激活：无页脚保存按钮，字段/模型行的修改经防抖或即点即存——
    /// 全部走 SettingsViewModel.UpdateModelClone（clone-modify-replace，引用替换隔离在跑轮）。
    ///
    /// D3 四条硬规则的落点：
    /// 1 clone-replace —— UpdateModelClone 构造新 ModelConfig 整体替换，禁止原地改；
    /// 2 防抖绑定目标 —— ArmInline 捕获 arm 时刻的 _selectedKey，Tick 时目标已切换即丢弃；
    /// 3 写回后重解析 —— SaveAndReload 换实例后表单不重载（表单即真源），宿主栏按 Id 重取行；
    /// 4 一律走 ConfigStore —— UpdateModelClone 内部 SaveAndReload（SaveLock+备份节流）。
    ///
    /// 程序化回填风暴守卫：复用 _providerFormLoading（LoadModel 头置位、UpdateRightTitle 尾清除）
    /// ——填充期间的 TextChanged/SelectionChanged 一律不触发写回；合并视图追加行
    /// （AddModelIdRowsOf 在 LoadModel 之后调用）另用 _inlineRowsLoading 二道闸。
    /// </summary>
    public partial class ModelEditView
    {
        private System.Windows.Threading.DispatcherTimer _inlineTimer;
        private string _inlineKey;          // arm 时刻条目键（D3 规则 2）
        private string _inlineField;        // baseUrl / apiKey / protocol / rows
        internal bool _inlineRowsLoading;   // 程序化行填充闸（AddModelIdRowsOf/ClearModelIdRows 期间）

        /// <summary>ctor 内嵌分支调用（BuildRightPanel 之后，控件已就绪）。</summary>
        private void SetupInlineApply()
        {
            _inlineTimer = new System.Windows.Threading.DispatcherTimer(
                System.Windows.Threading.DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(600)
            };
            _inlineTimer.Tick += (s, e) => ApplyInlineNow();

            _baseUrlBox.TextChanged += (s, e) => ArmInline("baseUrl");
            _apiKeyBox.TextChanged += (s, e) => { if (!_updatingApiKeyPresentation) ArmInline("apiKey"); };
            _protocolBox.SelectionChanged += (s, e) => ArmInline("protocol");
            // 供应商命名/换预设（就地添加 2026-10-12）：文本与选择都 arm——ApplyInlineNow 合并写回
            _providerBox.AddHandler(TextBoxBase.TextChangedEvent,
                new TextChangedEventHandler((s, e) =>
                { if (!_suppressProviderChange && !_updatingProviderSuggest) ArmInline("provider"); }));
            _providerBox.SelectionChanged += (s, e) => { if (!_suppressProviderChange) ArmInline("provider"); };
            // 启停开关即点即存（走「禁用激活模型自动重选」口径，ToggleModelEnabled 同款语义）
            _enabledSwitch.Checked += (s, e) => ApplyEnabledInline(true);
            _enabledSwitch.Unchecked += (s, e) => ApplyEnabledInline(false);
        }

        private bool CanApplyInline()
            => _embedded && !_providerFormLoading && !_inlineRowsLoading && !string.IsNullOrEmpty(_selectedKey);

        private void ArmInline(string field)
        {
            if (!CanApplyInline()) return;
            _inlineKey = _selectedKey;
            _inlineField = field;
            _inlineTimer.Stop();
            _inlineTimer.Start();
        }

        private void ApplyInlineNow()
        {
            _inlineTimer.Stop();
            if (!CanApplyInline()) return;
            if (!string.Equals(_inlineKey, _selectedKey, StringComparison.Ordinal)) return;   // 目标已切换：丢弃（D3 规则 2）
            var key = _selectedKey;
            // 四字段合并写回（而非只写触发字段）：连续编辑多字段时 arm 相互覆盖、只落最后一个
            // 的竞态由此消解；未编辑字段写入当前值=无变化，幂等无代价。
            var url = (_baseUrlBox.Text ?? "").Trim();
            var apiKey = _apiKeyValue;
            var proto = ProtocolOfCombo();
            var provider = (_providerBox.Text ?? "").Trim();
            _vm.UpdateModelClone(key, m =>
            {
                m.BaseUrl = url;
                m.ApiKey = apiKey;
                m.Protocol = proto;
                m.Provider = string.IsNullOrEmpty(provider) ? null : provider;   // 清空=回到未命名（custom:unnamed）
            });
        }

        /// <summary>当前协议下拉值（Tag 存协议键，缺省 openai-compatible）。</summary>
        private string ProtocolOfCombo()
        {
            if (_protocolBox?.SelectedItem is ComboBoxItem ci && ci.Tag is string tag && !string.IsNullOrEmpty(tag))
                return tag;
            return "openai-compatible";
        }

        private void ApplyEnabledInline(bool enabled)
        {
            if (!CanApplyInline()) return;
            _vm.SetModelEnabledWithReselect(_selectedKey, enabled);
        }

        // ── 模型行即时生效 ──

        /// <summary>AddModelIdRow 尾部挂钩（仅内嵌）：行内编辑 → 防抖（ID 文本/上下文数值）或即存（下拉）。</summary>
        private void HookInlineRow(ComboBox idCombo, ComboBox effortCombo, TextBox ctxNum, ComboBox ctxUnit)
        {
            idCombo.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent,
                new TextChangedEventHandler((s, e) => ArmInline("rows")));
            ctxNum.TextChanged += (s, e) => ArmInline("rows");
            effortCombo.SelectionChanged += (s, e) => { if (!_inlineRowsLoading) SaveRowsInline(); };
            ctxUnit.SelectionChanged += (s, e) => { if (!_inlineRowsLoading) SaveRowsInline(); };
        }

        /// <summary>把当前全部模型行收进承载条目（clone-replace）：ModelIds + 按模型档位/上下文字典。
        /// 空 id 行=草稿，跳过不落库。ModelId 顺移（D6）：现值不在新 id 集内时取首个。</summary>
        private void SaveRowsInline()
        {
            if (!CanApplyInline()) return;
            var key = _selectedKey;
            var ids = new List<string>();
            var efforts = new Dictionary<string, string>();
            var windows = new Dictionary<string, int>();
            for (int i = 0; i < _modelIdCombos.Count; i++)
            {
                var id = (_modelIdCombos[i].Text ?? "").Trim();
                if (string.IsNullOrEmpty(id) || ids.Contains(id, StringComparer.OrdinalIgnoreCase)) continue;   // 草稿行/重复行
                ids.Add(id);
                if (i < _effortCombos.Count && _effortCombos[i].SelectedIndex >= 0)
                    efforts[id] = EffortKeys[Math.Max(0, _effortCombos[i].SelectedIndex)];
                if (i < _contextNumBoxes.Count && int.TryParse((_contextNumBoxes[i].Text ?? "").Trim(), out var num) && num > 0)
                {
                    var unit = i < _contextUnitCombos.Count ? (_contextUnitCombos[i].SelectedItem as string ?? "") : "";
                    windows[id] = ContextTokenFormat.Combine(num, unit);
                }
            }
            var captured = key;
            _vm.UpdateModelClone(captured, m =>
            {
                // 改 ID 迁移字典键（D6）：efforts/windows 本就按新 id 建，直接整表替换；
                // 旧键（被改名/被删的模型）随整表替换自然丢弃。
                m.ModelIds = ids;
                m.EffortLevels = efforts;
                m.ContextWindows = windows;
                if (ids.Count > 0 && (string.IsNullOrEmpty(m.ModelId) || !ids.Contains(m.ModelId, StringComparer.OrdinalIgnoreCase)))
                    m.ModelId = ids[0];
                if (ids.Count == 0)
                    m.ModelId = m.ModelId;   // 全删空态：保留原 ModelId（下一轮建议重新填行）
            });
        }
    }
}
