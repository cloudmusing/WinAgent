// defreplay-check：--plugpaneprobe C12 的 DynamicMethod 回放桥隔离验证（纯反射——宿主无编译期引用同款环境）
using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;

static class Check
{
    static Type _batchT, _setT;

    static object ProbeDefReplay(string sql, List<SqlParameter> pars)
    {
        var batch = Activator.CreateInstance(_batchT);
        _batchT.GetField("Ok").SetValue(batch, true);
        var sets = _batchT.GetField("Sets").GetValue(batch);
        var set = Activator.CreateInstance(_setT);
        var rows = _setT.GetField("Rows").GetValue(set);
        var row = new List<string>();
        if (sql.Contains("sys.objects"))
        {
            row.Add("1"); row.Add("dbo"); row.Add("usp_probe"); row.Add("P");
            row.Add("SQL_STORED_PROCEDURE"); row.Add("c"); row.Add("m");
        }
        else if (sql.Contains("sql_modules")) row.Add("CREATE PROCEDURE dbo.usp_probe\r\nAS\r\nRETURN 0\r\n");
        rows.GetType().GetMethod("Add").Invoke(rows, new object[] { row });
        sets.GetType().GetMethod("Add").Invoke(sets, new object[] { set });
        return batch;
    }

    static void Main()
    {
        var dllPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "WinAgent.Sql.Plugin.dll");
        var asm = Assembly.Load(File.ReadAllBytes(dllPath));   // 字节加载绕 Zone 标记 CAS 闸
        _batchT = asm.GetType("WinAgent.Sql.Plugin.SqlBatchResult");
        _setT = asm.GetType("WinAgent.Sql.Plugin.SqlResultSet");
        var svcT = asm.GetType("WinAgent.Sql.Plugin.SqlDefinitionService");
        var stateT = asm.GetType("WinAgent.Sql.Plugin.SqlPaneState");
        Console.WriteLine("types: svc=" + (svcT != null) + " batch=" + (_batchT != null) + " set=" + (_setT != null));

        var runnerT = svcT.GetNestedType("QueryRunner", BindingFlags.Public | BindingFlags.NonPublic);
        Console.WriteLine("runnerT=" + runnerT.FullName);
        var seamField = svcT.GetField("TestQuery", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        Console.WriteLine("seam field type=" + seamField.FieldType.FullName);

        // DynamicMethod 桥（探针同款）
        var parsT = typeof(List<SqlParameter>);
        var funcT = typeof(Func<,,>).MakeGenericType(typeof(string), parsT, _batchT);
        Console.WriteLine("funcT==seamFieldType: " + (funcT == seamField.FieldType));
        var dm = new DynamicMethod("defReplay", _batchT, new[] { typeof(string), parsT }, typeof(Check).Module, true);
        var il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);   // call 不自动压参——必须显式 ldarg（漏了=栈下溢 InvalidProgramException）
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, typeof(Check).GetMethod("ProbeDefReplay", BindingFlags.Static | BindingFlags.NonPublic));
        il.Emit(OpCodes.Castclass, _batchT);
        il.Emit(OpCodes.Ret);
        var seam = dm.CreateDelegate(funcT);
        Console.WriteLine("dm-created ok");

        seamField.SetValue(null, seam);

        // state 种连接态 + 调 Open
        var state = Activator.CreateInstance(stateT);
        stateT.GetMethod("TestMarkConnected", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
              .Invoke(state, new object[] { "probe", "ProbeDb", "sa" });
        var snap = stateT.GetMethod("Snapshot").Invoke(state, null);
        var openM = svcT.GetMethod("Open", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        Console.WriteLine("openM=" + openM);

        // 生产 runner=null（缝生效则 runner 永不被调——若被调 NRE 也会显式暴露）
        try
        {
            var r = openM.Invoke(null, new object[] { snap, "ProbeDb", "dbo", "usp_probe", null, null, null });
            var statusF = r.GetType().GetField("Status");
            var titleF = r.GetType().GetField("Title");
            var errF = r.GetType().GetField("Error");
            Console.WriteLine("RESULT: status=[" + statusF.GetValue(r) + "] title=[" + titleF.GetValue(r) + "] err=[" + errF.GetValue(r) + "]");
        }
        catch (TargetInvocationException tie)
        {
            Console.WriteLine("THREW: " + (tie.InnerException ?? tie).GetType().Name + ": " + (tie.InnerException ?? tie).Message);
        }
        seamField.SetValue(null, null);
    }

    static object ThrowRunner(string sql, List<SqlParameter> pars)
    {
        throw new InvalidOperationException("prod-runner-used");
    }
}
