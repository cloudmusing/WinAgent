using System;
using System.Drawing;
using System.Windows.Forms;

namespace WinAgent.UI
{
    /// <summary>
    /// 附件芯片内容预览窗（2026-11-04「引用到会话」配套：引用以附件芯片进输入框后，
    /// 芯片只有标题看不到内容——点击芯片（非 ×）弹本窗只读预览，发送前可确认引用了什么）。
    /// 无边框圆角卡片（BorderedRoundedPanel 同款）；Esc/失焦/✕ 关闭；正文等宽只读不换行
    /// （SQL/计划树保结构）。内容文本由调用方（ChatInputPanel.BuildPreviewText）拼好传入。
    /// </summary>
    public sealed class AttachmentPreviewPopup : Form
    {
        private readonly TextBox _body;

        /// <summary>测试缝：正文全文（不弹窗即可断言）。</summary>
        internal string TestBodyText { get { return _body.Text; } }

        public AttachmentPreviewPopup(string title, string body, bool isDark,
            Color textClr, Color cardBg, Color separatorClr)
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            KeyPreview = true;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(780, 540);
            MinimumSize = new Size(420, 240);
            BackColor = cardBg;

            // 圆角卡片（Region 裁剪 + 边框线；radius 12 同输入卡片档）
            var card = new BorderedRoundedPanel(cardBg, separatorClr, 12) { Dock = DockStyle.Fill };
            Controls.Add(card);

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = Color.Transparent };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));          // 标题行
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));      // 正文
            card.Controls.Add(root);

            // 标题行：图标提示 + 标题（省略号截断） + ✕
            var head = new Panel { Dock = DockStyle.Top, Height = 38, BackColor = Color.Transparent };
            var lbl = new Label
            {
                Text = "📎 " + (title ?? ""),
                Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold),
                ForeColor = textClr,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
                Padding = new Padding(14, 0, 40, 0),
            };
            var close = new Label
            {
                Text = "✕",
                Font = new Font("Microsoft YaHei UI", 10F),
                ForeColor = textClr,
                Dock = DockStyle.Right,
                Width = 38,
                TextAlign = ContentAlignment.MiddleCenter,
                Cursor = Cursors.Hand,
            };
            close.MouseEnter += (s, e) => close.ForeColor = isDark ? Color.White : Color.Black;
            close.MouseLeave += (s, e) => close.ForeColor = textClr;
            close.MouseUp += (s, e) => Close();
            head.Controls.Add(lbl);
            head.Controls.Add(close);
            // 标题底分隔线（自绘一行）
            head.Paint += (s, e) =>
                e.Graphics.DrawLine(new Pen(separatorClr), 12, head.Height - 1, head.Width - 12, head.Height - 1);

            _body = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                BorderStyle = BorderStyle.None,
                BackColor = cardBg,
                ForeColor = textClr,
                Font = new Font("Consolas, Courier New", 9.5F),
                ScrollBars = ScrollBars.Both,
                WordWrap = false,
                Dock = DockStyle.Fill,
                Text = body ?? "",
            };
            root.Controls.Add(head, 0, 0);
            root.Controls.Add(_body, 0, 1);

            KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) Close(); };
            Deactivate += (s, e) => BeginInvoke(new Action(() => { try { Close(); } catch { } }));
        }

        /// <summary>在所有者工作区居中显示（无消息循环的 STA 测试不调本方法——直接读 TestBodyText）。</summary>
        public void ShowCentered(IWin32Window owner)
        {
            var area = Screen.PrimaryScreen != null ? Screen.PrimaryScreen.WorkingArea : Screen.FromControl(this).WorkingArea;
            Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
            Show(owner);
        }
    }
}
