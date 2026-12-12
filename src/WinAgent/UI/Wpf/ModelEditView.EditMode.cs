using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using WinAgent.Core.Configuration;
using WinAgent.Services;

namespace WinAgent.UI.Wpf
{
    /// <summary>
    /// ModelEditView 的编辑锁部分（partial，2026-09-15 用户需求）：
    /// 编辑既有模型时字段区默认锁定（防误改）；「编辑模型」为双态按钮——
    /// 锁定时点击解锁字段区；解锁后变「取消编辑」，点击放弃未保存修改、
    /// 还原表单（重载当前条目/合并视图）并重新锁定。新增模型不受影响。
    /// 锁定状态在 UpdateRightTitle（各加载/切换入口统一调用）处重置——切换选中必重新锁定。
    /// </summary>
    public partial class ModelEditView
    {
        private StackPanel _fieldsHost;      // 字段区容器（四张卡）：锁定时整体 IsEnabled=false
        private Button _editBtn;             // 双态按钮：编辑模型 ⇄ 取消编辑
        private Button _saveBtn;             // 「保存」（锁定时禁用，防无意义提交）
        private bool _editModeUnlocked;      // 当前选中条目是否已解锁
        private bool _keepUnlockedOnce;      // 保存成功后的重选不重新锁定（保存后继续可编辑）
        private bool _formDirty;             // 表单脏标记：保存按钮蓝/灰的驱动（用户定稿 2026-09-15）
        private bool _formDirtyHooked;       // 脏标记事件只挂一次

        /// <summary>保存按钮状态（脏驱动）：可编辑(未锁定) 且 有未保存修改 才可用（蓝）；
        /// 锁定/干净状态禁用（灰）。保存成功与表单加载都会清脏回灰。</summary>
        private void UpdateSaveButtonState()
        {
            if (_saveBtn == null) return;
            var editable = _fieldsHost == null || _fieldsHost.IsEnabled;
            _saveBtn.IsEnabled = editable && _formDirty;
        }

        private void MarkFormDirty()
        {
            if (_formDirty) return;
            _formDirty = true;
            UpdateSaveButtonState();
        }

        /// <summary>挂表单脏标记事件（Loaded 后所有控件就绪时调用一次）。
        /// 程序化写入风暴由 UpdateRightTitle（各加载路径末尾）统一清脏，无需逐处抑制。</summary>
        private void HookFormDirty()
        {
            if (_formDirtyHooked) return;
            _formDirtyHooked = true;
            _providerBox?.AddHandler(TextBoxBase.TextChangedEvent,
                new TextChangedEventHandler((s, e) => { if (!_updatingProviderSuggest) MarkFormDirty(); }));
            if (_baseUrlBox != null) _baseUrlBox.TextChanged += (s, e) => MarkFormDirty();
            if (_apiKeyBox != null) _apiKeyBox.TextChanged += (s, e) => { if (!_updatingApiKeyPresentation) MarkFormDirty(); };
            if (_protocolBox != null) _protocolBox.SelectionChanged += (s, e) => { if (!_updatingProviderSuggest) MarkFormDirty(); };
            if (_enabledSwitch != null)
            {
                _enabledSwitch.Checked += (s, e) => MarkFormDirty();
                _enabledSwitch.Unchecked += (s, e) => MarkFormDirty();
            }
        }

        /// <summary>双态路由：未解锁→解锁；已解锁→取消（还原+重锁）。</summary>
        private void OnEditButtonClicked()
        {
            if (!_editModeUnlocked) OnEditModelClick();
            else OnCancelEditClick();
        }

        private void OnEditModelClick()
        {
            _editModeUnlocked = true;
            ApplyEditModeLock(false);
            _providerBox?.Focus();
        }

        /// <summary>取消编辑：放弃未保存修改，按进入路径还原（合并视图整体重载/单条目重载）。
        /// LoadModel/LoadGroupView 末尾的 UpdateRightTitle 会重置解锁态并重新锁定。</summary>
        private void OnCancelEditClick()
        {
            var row = _vm.Models != null ? _vm.Models.FirstOrDefault(r => r.Key == _selectedKey) : null;
            if (row != null && _mergeKeys != null && !string.IsNullOrEmpty(_activeGroup))
            {
                LoadGroupView(_activeGroup); // 供应商合并视图：还原含并入的模型行
                return;
            }
            if (row != null)
            {
                LoadModel(row); // 单条目：重载即还原
                return;
            }
            _editModeUnlocked = false;
            ApplyEditModeLock(true);
        }

        /// <summary>locked=true：字段区禁用、禁用「保存」、按钮呈「编辑模型」（主色实底）；
        /// locked=false：字段区可编辑、按钮变「取消编辑」（中性描边，点击还原重锁）。</summary>
        private void ApplyEditModeLock(bool locked)
        {
            // 内嵌模式（P4 D3）：无事务式保存即无编辑锁——字段区恒可编辑（2026-09-15 锁定
            // 语义属于弹窗事务流，随页脚一起退役于内嵌态）。
            if (_embedded)
            {
                if (_fieldsHost != null) _fieldsHost.IsEnabled = true;
                if (_editBtn != null) _editBtn.Visibility = Visibility.Collapsed;
                UpdateSaveButtonState();
                return;
            }
            if (_fieldsHost != null) _fieldsHost.IsEnabled = !locked;
            if (_editBtn != null)
            {
                var isEdit = !string.IsNullOrEmpty(_selectedKey);
                _editBtn.Visibility = isEdit ? Visibility.Visible : Visibility.Collapsed;
                _editBtn.IsEnabled = true; // 双态皆可点击：编辑→解锁；取消→还原重锁
                if (locked)
                {
                    _editBtn.Content = Lang.T("modelEdit.editModel");
                    _editBtn.Background = AccentBrush;
                    _editBtn.Foreground = System.Windows.Media.Brushes.White;
                    _editBtn.BorderThickness = new Thickness(0);
                    _editBtn.FontWeight = FontWeights.SemiBold;
                }
                else
                {
                    _editBtn.Content = Lang.T("modelEdit.cancelEdit");
                    _editBtn.Background = InputBg;
                    _editBtn.Foreground = TextPrimary;
                    _editBtn.BorderBrush = InputBorder;
                    _editBtn.BorderThickness = new Thickness(1);
                    _editBtn.FontWeight = FontWeights.Normal;
                }
            }
            // 锁定态可见提示（2026-09-16 用户实测：编辑视图字段区禁用时点供应商框打字毫无反应，
            // 无任何线索）：禁用控件默认不弹 Tooltip，需 ShowOnDisabled；解锁后恢复常规提示
            if (_providerBox != null)
            {
                ToolTipService.SetShowOnDisabled(_providerBox, true);
                _providerBox.ToolTip = locked
                    ? Lang.T("modelEdit.provider.lockedHint")
                    : Lang.T("modelEdit.provider.hint");
            }
            UpdateSaveButtonState();
        }

        // ── 供应商中心化落库（2026-09-15 方案B）：同供应商已有条目时并入，不新建重复条目 ──

        /// <summary>按供应商组键找既有条目；custom 组（自由杂项）不并入。</summary>
        private string FindKeyByProviderGroup(ModelConfig model)
        {
            var gk = ModelGrouping.GroupKey(model);
            if (string.IsNullOrEmpty(gk) || gk == "custom") return null;
            var row = _vm.Models.FirstOrDefault(r => r.Model != null
                && string.Equals(ModelGrouping.GroupKey(r.Model), gk, StringComparison.OrdinalIgnoreCase));
            return row?.Key;
        }

        /// <summary>把新模型的模型行/按模型参数并入既有供应商条目（既有优先，新模型补缺）。</summary>
        private void MergeIntoExistingProvider(string key, ModelConfig model, string apiKeyIfChanged)
        {
            var row = _vm.Models.FirstOrDefault(r => r.Key == key);
            if (row == null) return;
            var target = row.Model;

            if (target.ModelIds == null)
                target.ModelIds = new System.Collections.Generic.List<string> { target.ModelId ?? "" };
            foreach (var mid in model.ModelIds ?? new System.Collections.Generic.List<string>())
                if (!string.IsNullOrWhiteSpace(mid) && !target.ModelIds.Contains(mid))
                    target.ModelIds.Add(mid);

            if (target.EffortLevels == null) target.EffortLevels = new System.Collections.Generic.Dictionary<string, string>();
            foreach (var kv in model.EffortLevels ?? new System.Collections.Generic.Dictionary<string, string>())
                if (!target.EffortLevels.ContainsKey(kv.Key))
                    target.EffortLevels[kv.Key] = kv.Value;

            if (target.ContextWindows == null) target.ContextWindows = new System.Collections.Generic.Dictionary<string, int>();
            foreach (var kv in model.ContextWindows ?? new System.Collections.Generic.Dictionary<string, int>())
                if (!target.ContextWindows.ContainsKey(kv.Key))
                    target.ContextWindows[kv.Key] = kv.Value;

            if (!string.IsNullOrEmpty(apiKeyIfChanged))
                target.ApiKey = apiKeyIfChanged;

            _vm.UpdateModel(key, target);
        }
    }
}
