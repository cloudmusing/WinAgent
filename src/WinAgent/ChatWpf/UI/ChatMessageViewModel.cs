using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using WinAgent.Core.Models;

namespace WinAgent.ChatWpf.UI
{
    public sealed class ChatMessageViewModel : INotifyPropertyChanged
    {
        private bool _isStreaming;
        private int _refreshVersion;
        private ChatAppearanceSettings _appearance = new ChatAppearanceSettings();

        public ChatMessageViewModel(MessageItem message)
        {
            Message = message ?? throw new ArgumentNullException(nameof(message));
        }

        public MessageItem Message { get; }

        /// <summary>高度记忆（2026-10-08 滚动线性修复）：全量渲染稳定后的实测高度/宽度。
        /// 轻量壳按此预留等高盒子——重访滚动布局零变化、升级换脸不推动周边内容。
        /// 仅 UI 线程读写；宽度变化后由下一次全量渲染覆盖。
        /// （2026-10-08 终版：升级机制退役，此字段转入休眠备用。）</summary>
        internal double? KnownFullHeight;
        internal double KnownFullWidth;

        /// <summary>视觉树缓存（2026-10-08 终版架构：滚动零变化）：滚出视口时把完整
        /// 渲染树摘下缓存（ChatMessageView.OnDataContextChanged 旧值路径）；滚回实现时
        /// 直接挂回（同一棵树 → 永无样式变化）；空闲期由宿主 PrefetchOne 离屏预建。
        /// 约束：非空 ⇔ 该项不在屏上（在屏时树挂在容器 view 上，此处为 null）——
        /// LRU 淘汰只需清此字段。</summary>
        internal System.Windows.UIElement CachedChild;

        public bool IsStreaming
        {
            get => _isStreaming;
            set
            {
                if (_isStreaming == value) return;
                _isStreaming = value;
                OnPropertyChanged();
            }
        }

        public int RefreshVersion
        {
            get => _refreshVersion;
            private set
            {
                if (_refreshVersion == value) return;
                _refreshVersion = value;
                OnPropertyChanged();
            }
        }

        public ChatAppearanceSettings Appearance
        {
            get => _appearance;
            set
            {
                _appearance = value ?? new ChatAppearanceSettings();
                OnPropertyChanged();
            }
        }

        public Action<string> OpenLink { get; set; }

        public void Touch()
        {
            // 单事件(2026-10-01)：此前 RefreshVersion++ 与 Message 各发一次 PropertyChanged，而
            // View 侧当时不分属性一律 Rebuild → 一次 Touch 整树重建两遍。RefreshVersion 全库无
            // 消费者，改为静默计数；"Message" 是 View 重建白名单里的规范触发名。
            _refreshVersion++;
            OnPropertyChanged(nameof(Message));
        }

        public event PropertyChangedEventHandler PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
