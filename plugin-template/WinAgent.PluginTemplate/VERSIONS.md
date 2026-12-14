# 模板自带编译引用与锁定版本

模板 `lib/` 携带以下 DLL，**仅作编译期引用**（`Private=false`），分发包（dist/）绝不携带——
运行时由宿主的单源解析器一律落到宿主自己的副本（类型同一性纪律，作者指南「常见坑」第 1 条）。
例外：`WinAgent.PluginFixtures.dll`（夹具 runner）只被测试工程引用，不参与插件分发。

| DLL | 版本 | 用途 |
|---|---|---|
| WinAgent.Plugins.Abstractions | 1.0（契约 ContractMajor=1） | 插件契约 |
| Microsoft.Extensions.AI.Abstractions | 10.7.0 | IChatClient（契约依赖） |
| System.Text.Json | 10.0.9 | 共享单源清单成员 |
| Microsoft.Bcl.AsyncInterfaces | 10.0.9 | IAsyncEnumerable |
| System.Threading.Channels | 10.0.9 | 流式桥 |
| System.Memory / System.Buffers / System.Numerics.Vectors / System.Threading.Tasks.Extensions / System.Runtime.CompilerServices.Unsafe / System.IO.Pipelines / System.Text.Encodings.Web | 随上列闭包 | netfx 编译 netstandard2.0 依赖的运行时闭包（net462 风味，自含） |
| WinAgent.PluginFixtures | 1.0 | 夹具 runner（仅测试工程用） |

**契约版本窗口**（升级须知）：
- 插件 `plugin.json` 的 `contract_major` 必须等于宿主当前主版本（1）；不符即拒载。
- Microsoft.Extensions.AI.Abstractions **主版本**必须与宿主一致（10.x）；minor 漂移可被
  宿主 bindingRedirect 吸收。宿主随版本发布更新的模板 zip——旧模板编译的插件在宿主
  MEAI 主版本升级后会被明确拒载（日志可见 `meai-major-mismatch`），届时重取新模板重编译。
