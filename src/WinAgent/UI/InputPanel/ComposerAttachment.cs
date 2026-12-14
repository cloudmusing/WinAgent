using System;

namespace WinAgent.UI
{
    /// <summary>输入面板附件类型：+ 菜单/技能选择器/粘贴附着的条目（2026-10-05，ZCode 式 composer）。</summary>
    public enum ComposerAttachmentKind
    {
        /// <summary>文件引用（+ 菜单选择）。发送时读文件内容注入本轮用户消息。</summary>
        File,
        /// <summary>技能附着（技能选择器选择）。发送时注入 SKILL.md 正文。</summary>
        Skill,
        /// <summary>图片附件（Ctrl+V 粘贴，2026-10-05 多模态）。发送时作为 image 部分发给视觉模型，
        /// 正文只留 "[attached image: 路径]" 标记行；跨轮由 ToChatMessageForLlm 从磁盘还原重发。</summary>
        Image,
    }

    /// <summary>
    /// 输入面板附件：以芯片形式显示在输入框上方，发送时随消息一起提交。
    /// File：FullPath 为绝对路径、Display 为相对项目根的显示路径；
    /// Skill：SkillName 为技能名（发送时经 SkillResolver 现查正文，不在此缓存——
    /// 用户可能在发送前编辑 .claude\skills / .agents\skills，现查永远拿到最新版）。
    /// </summary>
    public sealed class ComposerAttachment
    {
        public ComposerAttachmentKind Kind { get; set; }
        /// <summary>芯片显示文字（文件=相对路径；技能=技能名）。</summary>
        public string Display { get; set; }
        /// <summary>文件绝对路径（Kind=File 时有效）。</summary>
        public string FullPath { get; set; }
        /// <summary>技能名（Kind=Skill 时有效）。</summary>
        public string SkillName { get; set; }

        /// <summary>去重键：File/Image=绝对路径（忽略大小写，Windows 语义）；Skill=技能名小写。</summary>
        public string Key
        {
            get
            {
                if (Kind == ComposerAttachmentKind.File || Kind == ComposerAttachmentKind.Image)
                    return "f:" + (FullPath ?? "").TrimEnd('\\', '/').ToLowerInvariant();
                return "s:" + (SkillName ?? "").ToLowerInvariant();
            }
        }

        public static ComposerAttachment File(string fullPath, string display)
            => new ComposerAttachment { Kind = ComposerAttachmentKind.File, FullPath = fullPath, Display = display };

        public static ComposerAttachment Skill(string name)
            => new ComposerAttachment { Kind = ComposerAttachmentKind.Skill, SkillName = name, Display = name };

        public static ComposerAttachment Image(string fullPath, string display)
            => new ComposerAttachment { Kind = ComposerAttachmentKind.Image, FullPath = fullPath, Display = display };
    }
}
