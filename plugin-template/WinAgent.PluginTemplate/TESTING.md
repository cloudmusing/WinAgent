# 模板 · 测试说明

## 一行自测（夹具）

`EchoPluginTests.Fixtures_AllGreen` 调用夹具 runner：

```csharp
var failures = WinAgent.PluginFixtures.FixtureRunner.RunAll(pluginDir, plugin);
Assert.That(failures, Is.Empty);   // 空 = 全绿
```

夹具包放插件工程 `fixtures/<包名>/`：`fixture.json`（版本/超时/输入/期望）+
`response.ndjson`（回放响应流）+ `expected-updates.json`（期望事件序列）。
匹配器词汇与比较语义见作者指南「夹具编写规范」。

## 宿主侧安装期校验（同源）

宿主激活插件后会在后台跑同一套夹具（设置 → 插件页显示「夹具校验 n/n 通过」红绿），
失败=红字警告（不禁用）。作者侧绿、宿主侧也应绿——同源 runner，无第二套语义。

## 什么进夹具、什么进代码单测（速查）

| 验证内容 | 去处 |
|---|---|
| 请求/响应线格式翻译、canonical casing、重试链 | **夹具**（可分发、断网可跑） |
| 指纹组件形状 / traceparent 格式 / slug 派生锚点 | 插件**代码单测**（环境依赖，不可分发） |
| 权益屏蔽 / 容量重试等真网行为 | **真网冒烟**（人工，一次性） |
