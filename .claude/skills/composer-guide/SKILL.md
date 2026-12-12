---
name: composer-guide
description: 输入面板引用功能速查（+ 文件引用 / @ 文件补全 / 技能附着）
---

# Composer 引用功能速查

- 「+」按钮（输入卡工具栏最左）→ 引用文件（多选文件对话框）/ 技能（项目技能选择器）
- 输入框敲 `@` 触发项目文件补全（文件/技能分组）：↑↓ 选择、Enter/Tab 插入、Esc 关闭
- 输入框行首敲 `/` 触发技能与命令面板（/help /skills /clear /model /reload /memory /init）
- 截图后 `Ctrl+V` 或右键菜单「粘贴图片」→ 图片以 🖼 芯片附着（需视觉模型）
- 附着的文件/技能/图片显示为输入框上方的芯片，点 × 移除

发送时注入该轮消息的内容：

- `@引用` 与文件芯片 → 文件当前内容（单文件 48KB、总量 200KB 截断；二进制只挂路径不注内容）
- 技能芯片 / `/skills <名称>` → SKILL.md 正文

技能来源：项目内 `.claude/skills/<名称>/SKILL.md`（frontmatter 带 name/description）。
