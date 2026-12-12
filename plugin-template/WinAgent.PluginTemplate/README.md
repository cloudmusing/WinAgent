# 模板 · 快速开始（黄金路径）

一个能装、能测、能对话的 Echo 插件骨架。零宿主源码树要求——`lib/` 自带契约与全部编译引用。

## 1. 改造你的插件（三处 Id + 文件夹名）

1. `plugin.json`：`id`（=安装文件夹名）、`assembly`（=csproj 的 AssemblyName 输出 dll 名）、名称/描述/作者。
2. `WinAgent.PluginTemplate.csproj`：`AssemblyName`、`RootNamespace`、`PackPluginDist` 里的 `PluginId`。
3. `EchoPlugin.cs`：类名随意；`Id`、`Manifest` 各字段、`Matches` 里的 provider 名。
4. 工程文件夹名改成你的插件 Id。

> 纪律：`Id` 三处（文件夹/plugin.json/运行时属性）必须一致，否则宿主以 `id-mismatch` 拒载；
> `Manifest.Version` 必须与 plugin.json 的 `version` 一致（`manifest-drift` 拒载）。

## 2. 构建

```
msbuild WinAgent.PluginTemplate.csproj /t:Restore;Build /p:Configuration=Release
```

产物：`bin\Release\net472\dist\<你的Id>\`（dll + plugin.json + data/ + fixtures/）。

## 3. 自测（夹具）

模板测试工程 `WinAgent.PluginTemplate.Tests` 一行自测：

```
msbuild WinAgent.PluginTemplate.Tests.csproj /t:Restore;Build
vstest.console bin\Debug\net472\WinAgent.PluginTemplate.Tests.dll /Platform:x64
```

`Fixtures_AllGreen` 绿即夹具全绿（`FixtureRunner.RunAll(pluginDir, plugin)` 返回空 = 全绿）。

## 4. 安装

把整个 `dist\<你的Id>\` 文件夹拷进宿主安装目录的 `plugins\<你的Id>\`，重启宿主（或打开
设置 → 插件页）。默认**未启用**——在设置 → 插件页点「启用」并确认权限声明。

## 5. 对话验证（Echo 模板）

模型/供应商配置里供应商名填你 `Matches` 认领的名字（模板默认 `template-echo`），
模型 Id 任意（模板目录提供 `echo-model`）。发消息应收到 `echo: <你的消息>` 回复。

---

详细指南（协议逆向方法论/契约逐接口/夹具编写规范/常见坑）见
[docs/plugins/author-guide.md](../../docs/plugins/author-guide.md)。
