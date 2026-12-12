using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 剪贴板重试取证与回归（2026-10-25 用户实录"剪切无效"）：本机剪贴板被同机进程/输入法
    /// 交互瞬间间歇占用（OpenClipboard CLIPBRD_E_CANT_OPEN；空载高频采样抓不到——只在按键
    /// 时撞上），WPF Clipboard 单次尝试失败即静默丢。SqlClip=8 次递增退避（总等待约 0.8s），
    /// 跨过几十~几百毫秒级竞争窗口。此测试同时是"重试口径能打通本机剪贴板"的实证。
    /// </summary>
    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]
    public class SqlCutIsolationTests
    {
        [Test]
        public void SqlClip_SetGetRoundtrip_Win32BypassesBrokenOle()
        {
            // Win32 直通实证：OLE 剪贴板层在本机损坏（WPF/WinForms Clipboard 全败），
            // 本测试走 Win32 路径必须能往返——即用户"剪切无效"的根治口径。
            bool ok = SqlClip.SetText("clip-probe-42");
            Assert.IsTrue(ok, "Win32 直写剪贴板必须成功（绕过损坏的 OLE 层）");
            string got = SqlClip.GetText();
            Assert.IsNotNull(got, "Win32 读剪贴板必须成功");
            StringAssert.Contains("clip-probe-42", got);
        }

        [Test]
        public void SqlClip_EmptyText_IsNoOpSuccess()
        {
            Assert.IsTrue(SqlClip.SetText(""), "空文本按成功处理（调用方自防空选区）");
        }
    }
}
