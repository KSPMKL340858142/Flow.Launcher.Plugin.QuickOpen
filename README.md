# 快捷打开（Quick Open）

Flow Launcher 插件：给程序、文件夹、网址起一个记得住的「简称」，输入 `e <片段>` 打开。

触发关键词：`e`

## 功能

- 简称 / 名称 / 拼音首字母 / 常见错拼容错（名称始终参与匹配，简称作为额外别名；结果标题始终显示条目「名称」）
- 拖入快捷方式、程序、文件夹，或手动新建条目
- 图标：自动取目标图标 / 网站 favicon / 手动自定义
- 使用次数加成（随时间衰减）

## 安装

- 插件商店：审核通过后可在 Flow Launcher 插件商店搜索安装
- 手动安装：从 GitHub Releases 下载 `QuickOpen-<版本>.zip`，解压到 Flow Launcher 插件目录后重启 Flow Launcher；也可用 `pm install <zip-url>` 安装
- 本地构建安装（需要 .NET 9 SDK）：

```powershell
dotnet build src/Flow.Launcher.Plugin.QuickOpen/Flow.Launcher.Plugin.QuickOpen.csproj -c Release -o build/QuickOpen
Copy-Item build\QuickOpen\* "$env:APPDATA\FlowLauncher\Plugins\QuickOpen-1.0.0\" -Recurse -Force
```

## 使用

- 输入 `e 加速`、`e jaosu`、`e b` 等，回车打开目标
- 设置 → 插件 → 快捷打开：
  - 列表行右侧：编辑 / 删除（一次点击进入名片）
  - 拖入快捷方式、程序或文件夹，或点「＋ 添加」手动新建（不会把全称自动填入简称）
  - 名片：名称、目标、简称（标签增减，无简称时按名称匹配）、使用次数；未指定图标时自动使用目标图标（快捷方式 / 程序 / 文件夹等），网站目标会自动获取站点 favicon，点击左上角图标可自定义图标，右键恢复默认
  - 匹配参数在 quickopen.json 的 match.settings 中调整（共 15 项）
  - 设置 → 插件 → 快捷打开 → 勾选「在搜索结果中显示系统终端」后，搜索结果里会额外出现插件内置的 `cmd` / `shell`（使用最新环境变量）；默认关闭

## 行为说明

- **启动方式**：`Process.Start(UseShellExecute = true)`，等同在资源管理器双击（支持文件关联、快捷方式、URL、文件夹）；插件内置的 `cmd` / `shell` 除外，它们使用非 Shell 方式启动并读取最新环境变量
- **不支持命令行参数**：目标只传给 `FileName`，不解析参数
- **环境变量继承**：从 QuickOpen 打开的程序继承的是 Flow Launcher 进程的环境变量快照；改了系统环境变量后需**重启 Flow Launcher**（按 F5 只重载插件，无效）。在插件设置里开启「系统终端」后，搜索结果中的内置 `cmd` / `shell` 由插件自己从注册表读取最新环境变量，不受此限制；用户自己添加的 cmd 条目按普通程序处理。
- **数据文件**：`%APPDATA%\FlowLauncher\Settings\Plugins\Flow.Launcher.Plugin.QuickOpen\quickopen.json`（UTF-8 无 BOM）

## 性能与评测

在 134 条目 / 5848 查询的基准数据集上实测（Release 构建，单线程；预热 1000 次查询后统计 5848 条查询；分配量为 `GC.GetAllocatedBytesForCurrentThread` 差值；内存为 `GC.GetTotalMemory(true)` 相对空引擎的增量）：

| 指标 | 结果 |
|---|---|
| 单次查询耗时（均值 / P95） | 1204 μs / 1962 μs |
| 单次查询分配量（均值） | 289.0 KB |
| 引擎 + 134 条目常驻内存 | 0.4 MB（422.8 KB） |
| 55 条目规模单次查询（均值） | 525 μs |

在 177 条目的盲测数据集上（组 A 对齐组 4303 条、组 B 难题组 2201 条查询；官方口径排除 negative 与长度≤2 的 prefix），top1 正确率 **95%+**（组 A 99.24%、组 B 98.72%）。

## 常见问题

- 输入 `e xxx` 没有结果：
  1. 确认条目填写了简称或名称（名称始终参与匹配，简称只是额外别名）
  2. 检查 Flow Launcher 中是否有其他插件（包括已禁用的内置「程序」插件）也把触发关键词设为 `e`。Flow Launcher 会把已禁用插件的关键词也注册进去，且多个插件共用同一关键词时谁生效是不确定的；请把其他插件的触发关键词改掉（内置「程序」插件默认关键词为 `*`）
- 简称里的拼写差异较大时，可在 quickopen.json 的 match.settings 中调低 fuzzyThresholdPercent（设为 100 只关闭 L4 中仅靠相似度、无散落块命中的模糊兜底；L3 块级对齐命中与 L4 散落块命中仍会返回）

## 开发者

### 环境与命令

- .NET 9 SDK
- Flow Launcher 2.1.4（.NET 9），插件接口包 `Flow.Launcher.Plugin` 5.3.2

构建：

```powershell
dotnet build src/Flow.Launcher.Plugin.QuickOpen/Flow.Launcher.Plugin.QuickOpen.csproj -c Release -o build/QuickOpen
```

测试：

```powershell
dotnet test tests/QuickOpen.Tests/QuickOpen.Tests.csproj
```

### 代码结构

```
src/Flow.Launcher.Plugin.QuickOpen/
  Main.cs                 插件入口与唯一装配点（选择引擎，创建查询与设置面板）
  Models/Entry.cs         用户数据模型（Id / Name / Target / Aliases / Icon）
  Models/EntryInput.cs    拖入路径生成条目（名称 / 目标）
  Storage/EntryStore.cs   条目、顶层 systemTerminals 开关与不透明 match JSON（settings + state）持久化，含旧格式迁移（界面不直接读写 JSON）
  Matching/IMatchEngine.cs 匹配引擎契约（MatchHit、ParameterSpec、IMatchEngine）
  Matching/DefaultMatchEngine.cs 四层评分主流程、参数管线与排序
  Matching/TierScorer.cs  四层评分细节（L1~L4 打分、块匹配与特征计算）
  Matching/MatchTier.cs   四层分数边界、质量权重与校准系数
  Matching/AliasClassifier.cs 别名预分类（拼音 / 英文）
  Matching/CharScorer.cs  英文字符级评分
  Matching/AlignmentScorer.cs 拼音块级打分与对齐 DP
  Matching/BlockSegmenter.cs 双切分（音节切 + 单字符切）
  Matching/FuzzyMatcher.cs 模糊兜底（编辑距离）
  Matching/PinyinSyllables.cs 413 音节表
  Matching/UsageTracker.cs 使用状态读写与衰减
  Matching/AliasIndex.cs  别名归一切分缓存
  Matching/MatchParameters.cs 可调参数属性模型、夹取与 Clone（ParameterSpec 定义在 DefaultMatchEngine.cs）
  Querying/QueryService.cs 查询与执行（只依赖 IMatchEngine）
  Querying/ShellLauncher.cs Shell 打开目标
  Querying/SystemTerminalLauncher.cs 内置 cmd/shell 定义与最新环境变量启动
  Settings/              设置面板与名片弹窗
  Languages/             zh-cn.xaml / en.xaml
  Images/app.png         插件图标
tests/QuickOpen.Tests/   匹配引擎、存储迁移、查询、界面冒烟的单元测试
```

`quickopen.json` 当前结构为 `version: 2`，`entries` 只保存用户数据，`match.settings` / `match.state` 为引擎私有参数与状态的不透明 JSON。顶层 `systemTerminals` 为内置系统终端开关（默认 `false`；缺失或非布尔按 `false` 处理，旧版 v1 文件迁移时保留该字段）。内置 `cmd` / `shell` 条目只存在内存中，不写入 `entries`；它们的使用次数记在 `match.state.entries` 中按当前用户条目动态分配的内置 Id 下（与用户条目 Id 不冲突）。首次加载旧版文件（顶层 `parameters` 与条目上的 `usageCount` / `lastUsedUtc`）会自动迁移到新结构并保存，条目的使用计数与参数不丢失。

### 匹配算法

算法按「归一化 → 别名预分类（拼音/英文）→ 双切分 → 四层评分（L1 精确 / L2 前缀 / L3 音节或字符 / L4 散落模糊）」工作，有命中即全部返回。完整规则详见 [docs/algorithm.md](docs/algorithm.md)。

### 替换匹配排序算法

其余代码只依赖 `IMatchEngine` 契约，`Matching/` 目录内部可自由替换：

- `MatchParameters.cs`：15 个可调参数的属性模型、默认值、范围夹取与 `Clone`（`ParameterSpec` 的 `Key` / `Default` / `Min` / `Max` 声明在 `DefaultMatchEngine.cs`）
- `MatchTier.cs`：四层分数边界、质量权重与校准系数
- `AliasClassifier.cs`：按音节表把别名预分类为拼音或英文
- `TierScorer.cs` / `CharScorer.cs` / `AlignmentScorer.cs` / `FuzzyMatcher.cs` / `BlockSegmenter.cs` / `AliasIndex.cs` / `PinyinSyllables.cs` / `UsageTracker.cs`：算法各职责，均为 `internal`（除 `AliasIndex` 为实例类外均为静态）
- `ParameterSpec`：`Key`、`Default`、`Min`、`Max`（UI 调参入口已移除，仅供 JSON 读取校验）
- `SaveSettings()` / `LoadSettings(json)`：全部参数在 `quickopen.json` 的 `match.settings` 中读写，缺失/非法回退默认
- `Rank(...)`：纯函数，返回按顺序排列的 `MatchHit(EntryId, Score, MatchedAlias, Tier, AliasType)`；不修改条目与状态；排序中的使用次数按传入 `utcNow` 惰性衰减，相同输入与相同 `utcNow` 结果确定
- `RecordUse(...)`：按惰性衰减返回新状态，不修改 `Entry`
- `GetUsageDisplay(...)`：供名片显示使用次数

提供另一个 `IMatchEngine` 实现并在 `Main.cs` 装配即可换掉整套匹配、排序、参数与状态，`Storage`、`QueryService`、`Settings` 无需改动；`Storage` 只存取不透明的 settings/state JSON。

## 许可证

本项目使用 MIT 许可证，详见 LICENSE。
