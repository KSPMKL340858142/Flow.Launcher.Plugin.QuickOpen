# 快捷打开（Quick Open）

Flow Launcher 插件：给程序、文件夹、网址起一个记得住的「简称」，输入 `e <片段>` 打开。

- 触发关键词：`e`
- 空查询无结果；回车通过 Shell 打开目标（等同在资源管理器中双击，不支持命令行参数）
- 只匹配简称，结果标题始终显示条目「名称」；条目没有填写简称时，用「名称」参与匹配
- 数据保存在 Flow Launcher 插件数据目录下的 `quickopen.json`（UTF-8 无 BOM）

## 环境

- .NET 9 SDK
- Flow Launcher 2.1.4（.NET 9），插件接口包 `Flow.Launcher.Plugin` 5.3.2

## 构建

在仓库根目录执行：

```powershell
dotnet build src/Flow.Launcher.Plugin.QuickOpen/Flow.Launcher.Plugin.QuickOpen.csproj -c Release -o build/QuickOpen
```

运行测试：

```powershell
dotnet test tests/QuickOpen.Tests/QuickOpen.Tests.csproj
```

## 安装到 Flow Launcher

把 `build/QuickOpen` 整个目录复制到 Flow Launcher 的插件目录，然后重启 Flow Launcher：

```powershell
Copy-Item build\QuickOpen\* "$env:APPDATA\FlowLauncher\Plugins\QuickOpen-1.0.0\" -Recurse -Force
```

插件数据文件位置：

```
%APPDATA%\FlowLauncher\Settings\Plugins\Flow.Launcher.Plugin.QuickOpen\quickopen.json
```

## 使用

- 输入 `e 加速`、`e jaosu`、`e b` 等，回车打开目标
- 设置 → 插件 → 快捷打开：
  - 列表行右侧：编辑 / 删除（一次点击进入名片）
  - 拖入快捷方式、程序或文件夹，或点「＋ 添加」手动新建（不会把全称自动填入简称）
  - 名片：名称、目标、简称（标签增减，无简称时按名称匹配）、使用次数；未指定图标时自动使用目标图标（快捷方式 / 程序 / 文件夹等），点击左上角图标可自定义图标，右键恢复默认
  - 「匹配与排序」：衰减半衰期（默认 7 天）、排序提升上限（默认 20%）、容错阈值（默认 50%，调低可接受差异更大的拼写）

## 常见问题

- 输入 `e xxx` 没有结果：
  1. 确认条目填写了简称；如果简称留空，则用「名称」参与匹配
  2. 检查 Flow Launcher 中是否有其他插件（包括已禁用的内置「程序」插件）也把触发关键词设为 `e`。Flow Launcher 会把已禁用插件的关键词也注册进去，且多个插件共用同一关键词时谁生效是不确定的；请把其他插件的触发关键词改掉（内置「程序」插件默认关键词为 `*`）
- 简称里的拼写差异较大时，可在「匹配与排序 → 容错阈值」中调低阈值

## 代码结构

```
src/Flow.Launcher.Plugin.QuickOpen/
  Main.cs                 插件入口与唯一装配点（选择引擎，创建查询与设置面板）
  Models/Entry.cs         用户数据模型（Id / Name / Target / Aliases / Icon）
  Storage/EntryStore.cs   条目与不透明 match JSON（settings + state）持久化，含旧格式迁移（界面不直接读写 JSON）
  Matching/IMatchEngine.cs 匹配引擎契约（MatchHit、ParameterSpec、IMatchEngine）
  Matching/DefaultMatchEngine.cs 默认匹配、排序、衰减、参数与状态（可整体替换的算法文件）
  Querying/QueryService.cs 查询与执行（只依赖 IMatchEngine）
  Querying/ShellLauncher.cs Shell 打开目标
  Settings/              设置面板（参数区按引擎动态生成）与名片弹窗
  Languages/             zh-cn.xaml / en.xaml
  Images/app.png         插件图标
tests/QuickOpen.Tests/   匹配引擎、存储迁移、查询、界面冒烟的单元测试
```

`quickopen.json` 当前结构为 `version: 2`，`entries` 只保存用户数据，`match.settings` / `match.state` 为引擎私有参数与状态的不透明 JSON。首次加载旧版文件（顶层 `parameters` 与条目上的 `usageCount` / `lastUsedUtc`）会自动迁移到新结构并保存，条目的使用计数与参数不丢失。

### 替换匹配排序算法

`Matching/DefaultMatchEngine.cs` 集中了默认算法、参数集合与状态模型；其余代码只依赖 `IMatchEngine` 契约：

- `ParameterSpec`：`Key`、`LabelKey`、`Default`、`Min`、`Max`、`UnitKey`；设置面板按该列表动态生成参数项与摘要
- `SaveSettings()` / `LoadSettings(json)`：引擎私有参数的读取与归一化（缺失/非法回退默认）
- `Rank(query, entries, state, utcNow)`：纯函数，返回按顺序排列的 `MatchHit(EntryId, Score, MatchedAlias)`；不修改条目与状态，不依赖当前时间
- `RecordUse(state, entryId, utcNow)`：按惰性衰减返回新状态，不修改 `Entry`
- `GetUsageDisplay(state, entryId)`：供名片显示使用次数

替换 `DefaultMatchEngine.cs`（或提供另一个 `IMatchEngine` 实现并在 `Main.cs` 装配）即可换掉整套匹配、排序、参数与状态，`Storage`、`QueryService`、`Settings` 无需改动；`Storage` 只存取不透明的 settings/state JSON。

## 匹配与排序规则

1. 归一化：Unicode NFKC（全角转半角）、转小写、去除空白
2. 打分档位（高到低）：完全匹配 → 前缀匹配 → 子串包含 → Damerau-Levenshtein 容错（相似度阈值默认为 50%，可在设置面板「容错阈值」调整；设为 100% 关闭容错）
3. 排序：先按匹配档位（高匹配档位不会被低档位借助计数反超）；同档按匹配分（匹配分不同时，使用次数加成不能反超）；匹配分严格相等时再按 `min(衰减后的有效计数, 匹配分 × 上限%)`；仍相同按名称首字母、名称、Id 稳定排序
4. 衰减计数：`有效计数 = 计数 × 0.5^(经过天数 / 半衰期)`；只在查询排序与执行后更新时惰性计算；执行后 `新计数 = 当前有效计数 + 1`，并刷新上次使用时间
