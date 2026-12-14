using System;
using System.Collections.Generic;

namespace WinAgent.Sql.Plugin
{
    /// <summary>
    /// T-SQL 关键字全集（补全引擎 L0 与语法高亮共用；C1，实施方案 §1）。
    /// 来源：SQL Server 保留字 + 高频语句/子句/函数词。O(1) 判定，OrdinalIgnoreCase。
    /// </summary>
    public static class TSqlKeywords
    {
        public static readonly HashSet<string> Set = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            // 语句
            "SELECT","FROM","WHERE","GROUP","BY","HAVING","ORDER","INSERT","INTO","VALUES","UPDATE","SET",
            "DELETE","MERGE","OUTPUT","TOP","DISTINCT","ALL","AS","WITH","UNION","EXCEPT","INTERSECT",
            "CROSS","OUTER","APPLY","PIVOT","UNPIVOT","OVER","PARTITION","ROWS","RANGE","CURRENT","ROW",
            "FETCH","OFFSET","ONLY","DECLARE","EXECUTE","EXEC","IF","ELSE","WHILE","BEGIN","END","TRY",
            "CATCH","THROW","RETURN","BREAK","CONTINUE","WAITFOR","DELAY","GOTO","PRINT","RAISERROR",
            "CREATE","ALTER","DROP","TABLE","VIEW","INDEX","PROCEDURE","PROC","FUNCTION","TRIGGER",
            "SCHEMA","DATABASE","SEQUENCE","TYPE","SYNONYM","CONSTRAINT","PRIMARY","KEY","UNIQUE",
            "FOREIGN","REFERENCES","CHECK","DEFAULT","IDENTITY","COLLATE","ON","OFF","ADD","COLUMN",
            "GO",
            // 联接
            "JOIN","INNER","LEFT","RIGHT","FULL","OUTER","ON",
            // 谓词/运算
            "AND","OR","NOT","NULL","IS","IN","LIKE","BETWEEN","EXISTS","CASE","WHEN","THEN","ELSE",
            "ANY","SOME","ALL",
            // 类型
            "INT","INTEGER","BIGINT","SMALLINT","TINYINT","BIT","DECIMAL","NUMERIC","FLOAT","REAL",
            "MONEY","SMALLMONEY","CHAR","VARCHAR","NCHAR","NVARCHAR","TEXT","NTEXT","DATE","TIME",
            "DATETIME","DATETIME2","SMALLDATETIME","DATETIMEOFFSET","BINARY","VARBINARY","IMAGE",
            "UNIQUEIDENTIFIER","XML","SQL_VARIANT","ROWVERSION","TIMESTAMP","CURSOR","TABLE",
            // 常用函数
            "COUNT","SUM","AVG","MIN","MAX","CAST","CONVERT","COALESCE","NULLIF","ISNULL","GETDATE",
            "GETUTCDATE","SYSDATETIME","SYSUTCDATETIME","DATEADD","DATEDIFF","DATEPART","DATENAME",
            "YEAR","MONTH","DAY","LEN","DATALENGTH","LEFT","RIGHT","SUBSTRING","CHARINDEX","PATINDEX",
            "REPLACE","STUFF","LTRIM","RTRIM","UPPER","LOWER","TRIM","CONCAT","STRING_AGG","FORMAT",
            "ROW_NUMBER","RANK","DENSE_RANK","NTILE","LAG","LEAD","FIRST_VALUE","LAST_VALUE","NEWID",
            "ABS","ROUND","FLOOR","CEILING","POWER","SQRT","SIGN","IIF","CHOOSE","TRY_CAST","TRY_CONVERT",
            "OBJECT_ID","OBJECT_NAME","DB_ID","DB_NAME","SCHEMA_NAME","COL_LENGTH","COLUMNPROPERTY",
            "SERVERPROPERTY","SESSION_USER","SYSTEM_USER","USER_NAME","CURRENT_USER","SUSER_SNAME",
            "IDENT_CURRENT","SCOPE_IDENTITY","@@IDENTITY","@@ROWCOUNT","@@ERROR","@@VERSION",
            // 杂项
            "ASC","DESC","OPTION","RECOMPILE","NOLOCK","READUNCOMMITTED","READCOMMITTED",
            "REPEATABLEREAD","SERIALIZABLE","SNAPSHOT","ROWGUID","NOCOUNT","NOCOMPRESS","STATISTICS",
            "GRANT","REVOKE","DENY","TRUNCATE","USE","OPENROWSET","OPENQUERY","OPENDATASOURCE",
            "OPENXML","OPENJSON","FOR","PATH","AUTO","RAW","EXPLICIT","XML","JSON","TIES","PERCENT",
            "IDENTITY","COMPUTE","ROLLUP","CUBE","GROUPING","SETS","SPARSE","FILESTREAM","MAX","MIN",
            "TRUNCATE_TABLE","NATIONAL","QUOTED_IDENTIFIER","ANSI_NULLS","TRANSACTION","COMMIT",
            "ROLLBACK","SAVE","WORK","TRAN",
        };

        /// <summary>函数词子集（COUNT/SUM/DATEADD/@@ROWCOUNT…）——子句位置关键字门用：
        /// 表达式位（SELECT 列表/谓词/CASE 分支）保留函数，连接子句位（FROM 表源后）不给。</summary>
        public static readonly HashSet<string> Functions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "COUNT","SUM","AVG","MIN","MAX","CAST","CONVERT","COALESCE","NULLIF","ISNULL","GETDATE",
            "GETUTCDATE","SYSDATETIME","SYSUTCDATETIME","DATEADD","DATEDIFF","DATEPART","DATENAME",
            "YEAR","MONTH","DAY","LEN","DATALENGTH","LEFT","RIGHT","SUBSTRING","CHARINDEX","PATINDEX",
            "REPLACE","STUFF","LTRIM","RTRIM","UPPER","LOWER","TRIM","CONCAT","STRING_AGG","FORMAT",
            "ROW_NUMBER","RANK","DENSE_RANK","NTILE","LAG","LEAD","FIRST_VALUE","LAST_VALUE","NEWID",
            "ABS","ROUND","FLOOR","CEILING","POWER","SQRT","SIGN","IIF","CHOOSE","TRY_CAST","TRY_CONVERT",
            "OBJECT_ID","OBJECT_NAME","DB_ID","DB_NAME","SCHEMA_NAME","COL_LENGTH","COLUMNPROPERTY",
            "SERVERPROPERTY","SESSION_USER","SYSTEM_USER","USER_NAME","CURRENT_USER","SUSER_SNAME",
            "IDENT_CURRENT","SCOPE_IDENTITY","@@IDENTITY","@@ROWCOUNT","@@ERROR","@@VERSION",
        };

        // ── SSMS 复刻着色分层（2026-11-04；依据 MS Learn《Color Coding in Query Editors》
        // 默认配色：逻辑词走 SQL Operator 深灰、系统类型不着色、sys/INFORMATION_SCHEMA
        // 架构与系统对象绿。补全引擎不受影响——Set/Functions 原样共用）──

        /// <summary>逻辑运算词（SSMS 归 SQL Operator 显示项——深灰，不走关键字蓝）。</summary>
        public static readonly HashSet<string> LogicalOps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "AND", "OR", "NOT", "BETWEEN", "EXISTS", "ANY", "SOME", "ALL",
        };

        /// <summary>纯类型词（SSMS 系统类型默认不着色→正文色）。TABLE/CURSOR/XML 身兼语句
        /// 关键字（CREATE TABLE / DECLARE CURSOR / FOR XML PATH），留在关键字蓝不进此表。</summary>
        public static readonly HashSet<string> Types = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "INT","INTEGER","BIGINT","SMALLINT","TINYINT","BIT","DECIMAL","NUMERIC","FLOAT","REAL",
            "MONEY","SMALLMONEY","CHAR","VARCHAR","NCHAR","NVARCHAR","TEXT","NTEXT","DATE","TIME",
            "DATETIME","DATETIME2","SMALLDATETIME","DATETIMEOFFSET","BINARY","VARBINARY","IMAGE",
            "UNIQUEIDENTIFIER","SQL_VARIANT","ROWVERSION","TIMESTAMP",
        };

        /// <summary>系统架构名（SSMS 绿：架构词本身及其点号后的对象名同色）。</summary>
        public static readonly HashSet<string> SysSchemas = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "sys", "INFORMATION_SCHEMA",
        };

        /// <summary>系统存储过程前缀（SSMS 栗色）：sp_/xp_ 裸标识符。</summary>
        public static bool IsSysProcWord(string word)
        {
            return word != null && word.Length > 3
                && (word.StartsWith("sp_", StringComparison.OrdinalIgnoreCase)
                    || word.StartsWith("xp_", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>系统架构词判定（sys / INFORMATION_SCHEMA，忽略大小写）。</summary>
        public static bool IsSysSchema(string word)
        {
            return !string.IsNullOrEmpty(word) && SysSchemas.Contains(word);
        }

        /// <summary>多词关键字（整词候选；2026-10-27 用户需求：INNER JOIN / LEFT JOIN 这类
        /// 连写关键字应整词直接提示——打 inn 出「INNER JOIN」一次提交，不再先 INNER 再手打 JOIN）。
        /// 匹配/门规则在引擎 AppendKeywords：按首词过子句位置门（首词合法位=短语合法位）；
        /// JOIN 家族（首词 INNER/LEFT/RIGHT/FULL/CROSS/OUTER）额外限定连接位——LEFT/RIGHT 身兼
        /// 字符串函数（经 Functions 集混进谓词区门），不能光看门里有首词就放。
        /// 表提示整词（WITH(NOLOCK) 等，2026-10-27 用户需求三：表名/表名 as 别名后打 w 直接出
        /// 整词）首词同为 WITH——经 HintPhraseHeads 限表源刚结束位，语句起点 CTE 的 WITH
        ///（Statement 门含 WITH）不受污染仍出裸词。INDEX 带参数名不做整词。</summary>
        public static readonly string[] Phrases =
        {
            "INNER JOIN", "LEFT JOIN", "LEFT OUTER JOIN", "RIGHT JOIN", "RIGHT OUTER JOIN",
            "FULL JOIN", "FULL OUTER JOIN", "CROSS JOIN", "CROSS APPLY", "OUTER APPLY",
            "GROUP BY", "ORDER BY", "UNION ALL",
            "IS NULL", "IS NOT NULL", "NOT IN", "NOT LIKE", "NOT EXISTS",
            "WITH(NOLOCK)", "WITH(READUNCOMMITTED)", "WITH(READCOMMITTED)",
            "WITH(REPEATABLEREAD)", "WITH(SERIALIZABLE)", "WITH(SNAPSHOT)", "WITH(HOLDLOCK)",
            "WITH(UPDLOCK)", "WITH(TABLOCK)", "WITH(TABLOCKX)", "WITH(XLOCK)", "WITH(ROWLOCK)",
            "WITH(READPAST)", "WITH(NOWAIT)", "WITH(NOEXPAND)", "WITH(FORCESEEK)", "WITH(FORCESCAN)",
        };

        /// <summary>JOIN 家族短语的首词集合（放行需额外限连接位——见 Phrases 备注）。</summary>
        public static readonly HashSet<string> JoinPhraseHeads = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "INNER", "LEFT", "RIGHT", "FULL", "CROSS", "OUTER",
        };

        /// <summary>表提示整词短语的首词集合（放行限表源刚结束位且未带提示——第二处 WITH(
        /// 不合法；语句起点 CTE 的 WITH 不是表提示位）。</summary>
        public static readonly HashSet<string> HintPhraseHeads = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "WITH",
        };

        /// <summary>恒被同首词短语吸收的单词候选（单独无意义——INNER/OUTER/FULL/CROSS/GROUP/
        /// ORDER 从不单用；WITH 裸词必须带 ( 才有用）：短语命中当前前缀时不再单出，弹窗首项即
        /// 整词。吸收带门校验——短语在该位不放行时单词照出（语句起点 CTE 的 WITH）。</summary>
        public static readonly HashSet<string> PhraseShadowAlways = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "INNER", "OUTER", "FULL", "CROSS", "GROUP", "ORDER", "WITH",
        };

        /// <summary>仅在 FROM/JOIN 表源位被短语吸收的单词：LEFT/RIGHT 在那里是连接词头，
        /// 谓词/列表位它们是字符串函数 LEFT(x,2)/RIGHT(x,2) 必须单出。</summary>
        public static readonly HashSet<string> PhraseShadowFromSource = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "LEFT", "RIGHT",
        };

        /// <summary>表提示词子集（FROM/JOIN 表源的 WITH(...) 内——NOLOCK/TABLOCK 等；
        /// 2026-10-24 用户需求：WITH( 后应触发表提示补全）。INDEX/FORCESEEK/FORCESCAN 带
        /// 参数，仍按词出（插入后自己补括号）。</summary>
        public static readonly HashSet<string> TableHints = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "NOLOCK", "READUNCOMMITTED", "READCOMMITTED", "REPEATABLEREAD", "SERIALIZABLE",
            "SNAPSHOT", "HOLDLOCK", "UPDLOCK", "TABLOCK", "TABLOCKX", "XLOCK", "ROWLOCK",
            "READPAST", "NOWAIT", "FORCESEEK", "FORCESCAN", "NOEXPAND", "INDEX",
        };

        public static bool IsKeyword(string word)
        {
            return !string.IsNullOrEmpty(word) && Set.Contains(word);
        }
    }
}
