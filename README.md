# 快捷打开（Quick Open）

Flow Launcher 插件：给程序、文件夹、网址起一个记得住的「简称」，输入 `e <片段>` 打开。

- 触发关键词：`e`
- 空查询无结果；回车通过 Shell 打开目标（等同在资源管理器中双击，不支持命令行参数）
- 名称始终参与匹配，简称作为额外别名；结果标题始终显示条目「名称」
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
  - 匹配参数在 quickopen.json 的 match.settings 中调整（共 20 项，键名见参数说明）

## 常见问题

- 输入 `e xxx` 没有结果：
  1. 确认条目填写了简称或名称（名称始终参与匹配，简称只是额外别名）
  2. 检查 Flow Launcher 中是否有其他插件（包括已禁用的内置「程序」插件）也把触发关键词设为 `e`。Flow Launcher 会把已禁用插件的关键词也注册进去，且多个插件共用同一关键词时谁生效是不确定的；请把其他插件的触发关键词改掉（内置「程序」插件默认关键词为 `*`）
- 简称里的拼写差异较大时，可在 quickopen.json 的 match.settings 中调低 fuzzyThresholdPercent（设为 100 关闭容错）

## 代码结构

```
src/Flow.Launcher.Plugin.QuickOpen/
  Main.cs                 插件入口与唯一装配点（选择引擎，创建查询与设置面板）
  Models/Entry.cs         用户数据模型（Id / Name / Target / Aliases / Icon）
  Storage/EntryStore.cs   条目与不透明 match JSON（settings + state）持久化，含旧格式迁移（界面不直接读写 JSON）
  Matching/IMatchEngine.cs 匹配引擎契约（MatchHit、ParameterSpec、IMatchEngine）
  Matching/DefaultMatchEngine.cs 四层评分主流程、参数管线与排序
  Matching/MatchTier.cs   四层分数边界、质量权重与校准系数
  Matching/AliasClassifier.cs 别名预分类（拼音 / 英文）
  Matching/CharScorer.cs  英文字符级评分
  Matching/AlignmentScorer.cs 拼音块级打分与对齐 DP
  Matching/BlockSegmenter.cs 双切分（音节切 + 单字符切）
  Matching/FuzzyMatcher.cs 模糊兜底（编辑距离）
  Matching/PinyinSyllables.cs 413 音节表
  Matching/UsageTracker.cs 使用状态读写与衰减
  Matching/MatchParameters.cs 参数定义与校验
  Querying/QueryService.cs 查询与执行（只依赖 IMatchEngine）
  Querying/ShellLauncher.cs Shell 打开目标
  Settings/              设置面板与名片弹窗
  Languages/             zh-cn.xaml / en.xaml
  Images/app.png         插件图标
tests/QuickOpen.Tests/   匹配引擎、存储迁移、查询、界面冒烟的单元测试
```

`quickopen.json` 当前结构为 `version: 2`，`entries` 只保存用户数据，`match.settings` / `match.state` 为引擎私有参数与状态的不透明 JSON。首次加载旧版文件（顶层 `parameters` 与条目上的 `usageCount` / `lastUsedUtc`）会自动迁移到新结构并保存，条目的使用计数与参数不丢失。

### 替换匹配排序算法

其余代码只依赖 `IMatchEngine` 契约，`Matching/` 目录内部可自由替换：

- `MatchParameters.cs`：20 个可调参数、默认值、范围校验与归一化
- `MatchTier.cs`：四层分数边界、质量权重与校准系数
- `AliasClassifier.cs`：按音节表把别名预分类为拼音或英文
- `CharScorer.cs` / `AlignmentScorer.cs` / `FuzzyMatcher.cs` / `BlockSegmenter.cs` / `AliasIndex.cs` / `PinyinSyllables.cs` / `UsageTracker.cs`：算法各职责，均为 `internal`（除 `AliasIndex` 为实例类外均为静态）
- `ParameterSpec`：`Key`、`Default`、`Min`、`Max`（UI 调参入口已移除，仅供 JSON 读取校验）
- `SaveSettings()` / `LoadSettings(json)`：全部参数在 `quickopen.json` 的 `match.settings` 中读写，缺失/非法回退默认
- `Rank(...)`：纯函数，返回按顺序排列的 `MatchHit(EntryId, Score, MatchedAlias, Tier, AliasType)`；不修改条目与状态，不依赖当前时间
- `RecordUse(...)`：按惰性衰减返回新状态，不修改 `Entry`
- `GetUsageDisplay(...)`：供名片显示使用次数

提供另一个 `IMatchEngine` 实现并在 `Main.cs` 装配即可换掉整套匹配、排序、参数与状态，`Storage`、`QueryService`、`Settings` 无需改动；`Storage` 只存取不透明的 settings/state JSON。

## 匹配与排序规则

1. 归一化：Unicode NFKC（全角转半角）、转小写、去除空白。
2. 别名预分类：每个别名离线判定为「拼音」或「英文」——能按 413 音节表完整切开的算拼音，否则算英文。查询时不判语言，而是按候选别名自身的类型选路。
3. 双切分：别名和查询各生成两套切分——音节切（按音节表做最少段数 DP，同段数切法全收）和全单字符切（整串逐字符切开）。两套交叉组合，取最高分。
4. 四层评分：分数按数量级严格分层，高层永远压过低层，精确匹配在结构上不可能输给更长的包含式别名：
   - **L1 精确**（1000+）：输入与别名完全相同。
   - **L2 前缀**（500~999）：输入是别名开头且长度 ≥ 2，按 `500 + 499 × 输入长/别名长` 计分。单字符输入不走此层。
   - **L3 音节/字符**（100~499）：拼音别名先按音节块匹配（完整音节、首字母、块内字母、相邻交换四类命中，配合 softmax 聚合与相邻/完整度奖励），块级匹配失败时回退到字符级相似度并打 0.90 折扣；英文别名直接走字符级相似度（编辑距离、字符覆盖、相邻交换等），打 0.88 校准。
   - **L4 散落/模糊**（<100）：以上都不命中时，退回 Damerau-Levenshtein 滑窗相似度兜底，阈值默认 50%（设为 100 可关闭）。
5. 排序与输出：按分数降序；同分时依次按使用次数加成、名称首字母、名称、Id。**有命中即全部返回**，不再用领先比例门槛挡空结果。
6. 衰减计数：`有效计数 = 计数 × usageDecayBase^(经过天数 / 半衰期)`，加成上限为匹配分的 `boostCapPercent%`；只在查询排序与执行后惰性计算，执行后 `新计数 = 当前有效计数 + 1` 并刷新时间。

第 3、4 层的权重与校准系数是编译常量；第 1、2、5、6 条的数值可在 `quickopen.json` 的 `match.settings` 中调整，键名见参数表。

## 许可证
本项目使用 MIT 许可证，详见 LICENSE。
