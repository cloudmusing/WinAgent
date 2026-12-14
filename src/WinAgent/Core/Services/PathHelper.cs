using System.IO;

namespace WinAgent.Core.Services
{
    public static class PathHelper
    {
        public static string NormalizeWorkbookPath(string workbookPath)
        {
            if (string.IsNullOrEmpty(workbookPath) || workbookPath == "(none)")
                return null;
            try
            {
                // 2026-10-05 目录直达修复：WinAgent 全部调用方传的是项目目录（旧版时代
                // 传工作簿文件路径）。旧语义 GetDirectoryName(目录)=父目录，会把发现根抬到
                // 项目之外——项目自身 .claude/skills 从未被扫到（SkillResolver/系统提示词
                // Skills 段一直漏项目内技能）。目录输入原样返回（规范化去尾分隔符）；
                // 文件路径仍取其所在目录（兼容遗留语义）。
                if (Directory.Exists(workbookPath))
                    return Path.GetFullPath(workbookPath).TrimEnd('\\', '/');
                var dir = Path.GetDirectoryName(workbookPath);
                return Directory.Exists(dir) ? dir : null;
            }
            catch { return null; }
        }

        public static string GetParentPath(string path)
        {
            try { return Directory.GetParent(path)?.FullName; }
            catch { return null; }
        }
    }
}
