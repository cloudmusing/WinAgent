using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace WinAgent.Core.Services
{
    public static class ClaudeMdResolver
    {
        private const int MaxCharsPerFile = 4000;
        private const int MaxTotalChars = 12000;
        private const int MaxTraversalDepth = 10;

        public static string Collect(string workbookPath)
        {
            string searchDir = PathHelper.NormalizeWorkbookPath(workbookPath);

            var files = new List<KeyValuePair<string, string>>();

            if (searchDir != null)
            {
                var ancestors = GetAncestors(searchDir);
                foreach (var dir in ancestors)
                {
                    TryAddFile(files, Path.Combine(dir, "CLAUDE.md"));
                    TryAddFile(files, Path.Combine(dir, "AGENTS.md"));
                    TryAddFile(files, Path.Combine(dir, ".claude", "CLAUDE.md"));
                    TryAddFile(files, Path.Combine(dir, ".claude", "memory.md"));
                }
            }

            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            TryAddFile(files, Path.Combine(appData, "WinAgent", "CLAUDE.md"));
            TryAddFile(files, Path.Combine(appData, "WinAgent", "AGENTS.md"));
            TryAddFile(files, Path.Combine(appData, "WinAgent", "memory.md"));

            var sb = new StringBuilder();
            foreach (var kv in files)
            {
                if (sb.Length >= MaxTotalChars) break;
                var remaining = MaxTotalChars - sb.Length;
                var content = kv.Value.Length > MaxCharsPerFile
                    ? kv.Value.Substring(0, MaxCharsPerFile) + "\n\n[truncated]"
                    : kv.Value;
                if (content.Length > remaining)
                    content = content.Substring(0, remaining) + "\n\n[truncated]";
                sb.AppendLine(content);
                sb.AppendLine();
            }
            return sb.ToString();
        }

        private static void TryAddFile(List<KeyValuePair<string, string>> files, string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                var content = File.ReadAllText(path, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(content)) return;
                var normalized = content.Replace("\r\n", "\n").Trim();
                var hash = ComputeContentHash(normalized);
                if (files.Any(kv => kv.Key == hash)) return;
                files.Add(new KeyValuePair<string, string>(hash, content));
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Cannot read {path}: {ex.Message}");
            }
        }

        internal static string ComputeContentHash(string content)
        {
            using (var sha = SHA256.Create())
            {
                var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(content));
                return BitConverter.ToString(bytes).Replace("-", "").Substring(0, 16);
            }
        }

        private static List<string> GetAncestors(string startPath)
        {
            var result = new List<string>();
            var current = startPath;
            int depth = 0;
            while (current != null && depth <= MaxTraversalDepth)
            {
                result.Add(current);
                current = PathHelper.GetParentPath(current);
                depth++;
            }
            result.Reverse();
            return result;
        }
    }
}
