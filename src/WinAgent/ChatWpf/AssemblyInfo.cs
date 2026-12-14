using System.Runtime.CompilerServices;

// 测试项目访问 internal 类型（MarkdownFlowDocumentBuilder 的链接检测等纯逻辑单测）。
[assembly: InternalsVisibleTo("WinAgent.Tests")]
// 本仓测试工程正名（ToolInvocationToCommandLine 等 ChatMessageView 纯函数单测;
// Core/Llm 两个 AssemblyInfo 已是双名并存同款）。
[assembly: InternalsVisibleTo("WinAgent.Tests")]
