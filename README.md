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
  Main.cs                 插件入口，查询结果映射与计数更新调用
  Models/                 Entry 数据模型、输入解析
  Storage/EntryStore.cs   条目与参数的 JSON 持久化（界面不直接读写 JSON）
  Matching/MatchRanker.cs 匹配、排序、衰减计数与参数（可整体替换的算法文件）
  Querying/QueryService.cs 查询与执行（只通过 MatchRanker 的公开接口做匹配/计数）
  Querying/ShellLauncher.cs Shell 打开目标
  Settings/              设置面板（WPF UserControl）与名片弹窗
  Languages/             zh-cn.xaml / en.xaml
  Images/app.png         插件图标
tests/QuickOpen.Tests/   匹配排序、存储、查询的单元测试
```

### 替换匹配排序算法

`Matching/MatchRanker.cs` 集中了算法与全部参数（默认值、阈值、归一化、衰减、打分、排序）。
对外契约：

- `MatchParameters`：`HalfLifeDays`、`BoostCapPercent`、`FuzzyThresholdPercent`，以及默认值与限制
- `ScoredEntry`：条目、匹配档位/匹配分、有效计数、使用提升、最终分（匹配分 + 使用提升，仅作展示；排序先比匹配分）、命中的简称
- `MatchRanker.Rank(query, entries, parameters, utcNow)`：输入 + 条目列表 → 带分数的排序结果
- `MatchRanker.RecordUse(entry, parameters, utcNow)`：执行后按惰性衰减更新计数与上次使用时间

替换这一个文件并保持上述公开契约，其余代码无需改动。

## 匹配与排序规则

1. 归一化：Unicode NFKC（全角转半角）、转小写、去除空白
2. 打分档位（高到低）：完全匹配 → 前缀匹配 → 子串包含 → Damerau-Levenshtein 容错（相似度阈值默认为 50%，可在设置面板「容错阈值」调整；设为 100% 关闭容错）
3. 排序：先按匹配档位（高匹配档位不会被低档位借助计数反超）；同档按匹配分（匹配分不同时，使用次数加成不能反超）；匹配分严格相等时再按 `min(衰减后的有效计数, 匹配分 × 上限%)`；仍相同按名称首字母、名称、Id 稳定排序
4. 衰减计数：`有效计数 = 计数 × 0.5^(经过天数 / 半衰期)`；只在查询排序与执行后更新时惰性计算；执行后 `新计数 = 当前有效计数 + 1`，并刷新上次使用时间
