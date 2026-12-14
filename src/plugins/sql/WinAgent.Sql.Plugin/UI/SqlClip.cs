using System;
using System.Runtime.InteropServices;

namespace WinAgent.Sql.Plugin
{
    /// <summary>
    /// 剪贴板 Win32 直通访问（2026-10-25 用户实录"剪切无效+右键菜单反应缓慢"取证链）：
    /// 本机 OLE 剪贴板层（OleSetClipboard）整体损坏——WPF Clipboard / WinForms Clipboard
    /// 全走 OLE，独立进程 PowerShell 同样抛 CLIPBRD_E_CANT_OPEN（非瞬时竞争：8 次重试全败
    /// 实证）；而裸 Win32 OpenClipboard/SetClipboardData(CF_UNICODETEXT) 全通。故本类完全
    /// 绕过 OLE 直用 Win32（写 HGLOBAL 手工 marshal），Open 环节保留短退避重试（真锁竞争
    /// 仍可能瞬时存在）。菜单灰化零剪贴板访问（CanExecute 探测即卡=菜单缓慢根因）。
    /// </summary>
    internal static class SqlClip
    {
        private const uint CF_UNICODETEXT = 13;
        private const uint GMEM_MOVEABLE = 0x0002;

        [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(IntPtr hWndNewOwner);
        [DllImport("user32.dll")] private static extern bool EmptyClipboard();
        [DllImport("user32.dll")] private static extern bool CloseClipboard();
        [DllImport("user32.dll")] private static extern IntPtr SetClipboardData(uint format, IntPtr hMem);
        [DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint format);
        [DllImport("user32.dll")] private static extern bool IsClipboardFormatAvailable(uint format);
        [DllImport("kernel32.dll")] private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
        [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr hMem);
        [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr hMem);
        [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr hMem);

        /// <summary>写文本（CF_UNICODETEXT；8 次递增退避过 Open 竞争）。空文本按成功处理。</summary>
        public static bool SetText(string text)
        {
            if (string.IsNullOrEmpty(text)) return true;
            if (!OpenWithRetry()) return false;
            try
            {
                if (!EmptyClipboard()) return false;
                var h = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)((text.Length + 1) * 2));
                if (h == IntPtr.Zero) return false;
                var p = GlobalLock(h);
                if (p == IntPtr.Zero) { GlobalFree(h); return false; }
                try
                {
                    Marshal.Copy(text.ToCharArray(), 0, p, text.Length);
                    Marshal.WriteInt16(p, text.Length * 2, 0);   // NUL 结尾
                }
                finally { GlobalUnlock(h); }
                if (SetClipboardData(CF_UNICODETEXT, h) == IntPtr.Zero)
                {
                    GlobalFree(h);
                    return false;
                }
                return true;   // 成功后 HGLOBAL 所有权移交系统，不得 free
            }
            finally { CloseClipboard(); }
        }

        /// <summary>读文本（无 CF_UNICODETEXT/失败返回 null；重试口径同写）。</summary>
        public static string GetText()
        {
            if (!OpenWithRetry()) return null;
            try
            {
                if (!IsClipboardFormatAvailable(CF_UNICODETEXT)) return null;
                var h = GetClipboardData(CF_UNICODETEXT);
                if (h == IntPtr.Zero) return null;
                var p = GlobalLock(h);
                if (p == IntPtr.Zero) return null;
                try
                {
                    int len = 0;
                    while (len < 1 << 21 && Marshal.ReadInt16(p, len * 2) != 0) len++;   // NUL 结尾（2MB 上限防野指针）
                    if (len == 0) return "";
                    var buf = new char[len];
                    Marshal.Copy(p, buf, 0, len);
                    return new string(buf);
                }
                finally { GlobalUnlock(h); }
            }
            finally { CloseClipboard(); }
        }

        private static bool OpenWithRetry()
        {
            for (int i = 0; i < 8; i++)
            {
                if (OpenClipboard(IntPtr.Zero)) return true;
                System.Threading.Thread.Sleep(20 + i * 20);
            }
            return false;
        }
    }
}
