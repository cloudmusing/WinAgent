using System.Collections.Generic;

namespace WinAgent.Core.Agent
{
    public class SkillManifest
    {
        public string Name { get; set; }
        public string Description { get; set; } = "";
        /// <summary>本地化描述（frontmatter description-zh / description-en，可选）：
        /// UI 渲染按应用语言走 LocalizedDescription 回退链（zh→DescriptionZh??Description，
        /// 其余→DescriptionEn??Description）；系统提示词与 LLM 路由恒用基础 Description（语言不改变行为）。</summary>
        public string DescriptionZh { get; set; }
        public string DescriptionEn { get; set; }
        public string Body { get; set; } = "";
        public string SourcePath { get; set; }
        public int Distance { get; set; }

        /// <summary>嵌入式 skill 可读的 reference 文档名（不含 .md 扩展名）。
        /// 仅嵌入式 skill 填充；磁盘 skill 留空，ReadSkillText 走 SourcePath/references 目录扫描。</summary>
        public List<string> ReferenceNames { get; set; } = new List<string>();
    }
}
