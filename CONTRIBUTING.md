# 参与贡献

本项目采用 **fork + Pull Request** 模式：任何人可以 fork 仓库、在自己的分支上修改并
发起 PR，`main` 由维护者审核后合并；协作者没有直接推送 `main` 的权限。

## 流程

1. Fork 本仓库，基于 `main` 新建分支（如 `fix/sql-pane-scroll`）。
2. 在本地完成修改，并保证构建与测试通过：仓库根目录执行 `build.cmd all`。
3. 提交 PR，说明改动目的、行为变化与验证方式；界面改动请附截图或驱动断言输出。
4. 维护者审核通过后合并。未合并的 PR 不会影响 `main`。

## 环境与构建

- 开发机：Windows + Visual Studio 2017 以上（MSBuild/vstest），目标框架 .NET Framework 4.7.2。
- [PiAiCs](https://github.com/yydymr/PiAiCs) 已内置为 `src/WinAgent/lib/PiAiCs.dll`（MIT），无需额外检出；
  需要联调其源码时把它检出到同级目录，构建会自动改用 ProjectReference。
- 构建入口只有仓库根目录的 `build.cmd`（`debug|release|test|plugins|all|run|clean`）。
  提交前至少跑一次 `build.cmd all`（宿主 Debug + 两个插件 + 全部单测）。

## 规则

- **禁止**在代码、测试、文档、提交信息中出现：真实数据库连接串、客户库名与业务数据、
  内网 IP/主机名、个人姓名与绝对路径、任何凭据/密钥。测试一律使用临时目录与合成数据。
- 新增或修改行为需附测试；修 bug 请尽量先补一个能复现问题的失败用例。
- 代码风格与注释语言保持与现有代码一致（中文注释、4 空格缩进、Win7/WPF 兼容写法）。
- 不引入新的第三方二进制依赖；确需引入请先开 Issue 讨论来源与许可证。
- 提交信息使用中文，一句话说明改动，必要时补充动机与验证结果。

## 安全问题

发现安全漏洞请勿公开提 Issue，直接联系维护者私下处理。
