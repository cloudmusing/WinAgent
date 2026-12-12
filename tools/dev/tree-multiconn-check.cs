// tree-multiconn-check.cs —— 多连接端到端探针（2026-10-27 用户实录：连 220 后双击 250
// 无法连接）。用真档案表+DPAPI 解密直连，两个 SqlPaneState 实例先后 ConnectAsync，
// 断言两者同时 Connected 且先连的连接仍可执行查询（真正保活，非仅标志位）。
// 无存密码档案/网络不可达=如实报告（SKIP 口径），C#5。
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

class TreeMultiConnProbe
{
    static int Main()
    {
        int failures = 0;
        Action<bool, string> check = (cond, name) =>
        {
            Console.WriteLine((cond ? "PASS " : "FAIL ") + name);
            if (!cond) failures++;
        };

        var profiles = WinAgent.Sql.Plugin.SqlProfileStore.Default.Load();
        Console.WriteLine("profiles=" + profiles.Count);

        // 可自动连的档案（存了密码或 Windows 认证）。只有一个时降级口径：同一目标开两个
        // 并行会话（每会话独立 SqlConnection——多开连接的底层语义）。
        var usable = profiles.Where(p => p.IntegratedAuth || p.HasPassword).ToList();
        Console.WriteLine("auto-connectable=" + usable.Count);
        if (usable.Count == 0)
        {
            Console.WriteLine("RESULT=SKIP (无可自动连档案)");
            return 0;
        }

        var pA = usable[0];
        var pB = usable.Count > 1 ? usable[1] : usable[0];
        Console.WriteLine("A=" + pA.Server + "/" + pA.Database + " B=" + pB.Server + "/" + pB.Database
            + (usable.Count > 1 ? "" : " (降级：同目标双会话)"));

        var stA = new WinAgent.Sql.Plugin.SqlPaneState();
        var stB = new WinAgent.Sql.Plugin.SqlPaneState();
        try
        {
            var pwdA = pA.IntegratedAuth ? null : WinAgent.Sql.Plugin.SqlProfileStore.UnprotectPassword(pA.PwdCipher, pA.Salt);
            var resA = stA.ConnectAsync(new WinAgent.Sql.Plugin.SqlConnectRequest
            { Server = pA.Server, Database = pA.Database, IntegratedAuth = pA.IntegratedAuth, User = pA.User, Password = pwdA },
                CancellationToken.None).Result;
            if (!resA.Ok)
            {
                Console.WriteLine("A 连接失败: " + resA.Error);
                Console.WriteLine("RESULT=SKIP (A 本身连不上——非多开问题)");
                return 0;
            }
            Console.WriteLine("A connected");

            var pwdB = pB.IntegratedAuth ? null : WinAgent.Sql.Plugin.SqlProfileStore.UnprotectPassword(pB.PwdCipher, pB.Salt);
            var resB = stB.ConnectAsync(new WinAgent.Sql.Plugin.SqlConnectRequest
            { Server = pB.Server, Database = pB.Database, IntegratedAuth = pB.IntegratedAuth, User = pB.User, Password = pwdB },
                CancellationToken.None).Result;
            Console.WriteLine("B connect ok=" + resB.Ok + (resB.Ok ? "" : " err=" + resB.Error));

            var snapA = stA.Snapshot();
            check(snapA.Connected && !snapA.ConnectionBroken, "A 在 B 连接后仍连接（多开不顶掉）");
            // A 真活着：可继续出查询结果
            var q = stA.QueryAsync("SELECT @@SERVERNAME AS s", 10).Result;
            bool alive = q.Ok && q.Sets.Count > 0;
            Console.WriteLine("A probe-query ok=" + q.Ok + (q.Ok ? "" : " err=" + q.Error));
            check(alive, "A 连接可继续执行（真保活非标志位）");
            check(resB.Ok, "B 连接成功");

            Console.WriteLine(failures == 0 && resB.Ok ? "RESULT=PASS (双连接并存)" : "RESULT=FAIL");
            return failures == 0 && resB.Ok ? 0 : 1;
        }
        finally
        {
            try { stA.Disconnect(); } catch { }
            try { stB.Disconnect(); } catch { }
        }
    }
}
