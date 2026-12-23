# 匹配与排序规则

本文说明 Quick Open 的匹配与排序规则。分数由四层构成，高层永远压过低层。

1. 归一化：Unicode NFKC（全角转半角）、转小写、去除空白。
2. 别名预分类：每个别名离线判定为「拼音」或「英文」——能按 413 音节表完整切开的算拼音，否则算英文。查询时不判语言，而是按候选别名自身的类型选路。
3. 双切分：别名和查询各生成两套切分——音节切（按音节表做最少段数 DP，同段数切法全收）和全单字符切（整串逐字符切开）。两套交叉组合，取最高分。
4. 四层评分：分数按数量级严格分层，高层永远压过低层，精确匹配在结构上不可能输给更长的包含式别名：
   - **L1 精确**（1000+）：输入与别名完全相同。
   - **L2 前缀**（500~999）：输入是别名开头且长度 ≥ 2，按 `500 + 499 × 输入长/别名长` 计分。单字符输入不走此层。
   - **L3 音节/字符**（100~499）：拼音别名先按音节块匹配（完整音节、首字母、块内字母、相邻交换四类命中，配合 softmax 聚合与相邻/完整度奖励），块级匹配失败时回退到字符级相似度并打 0.90 折扣；英文别名直接走字符级相似度（编辑距离、字符覆盖、相邻交换等），打 0.88 校准。
   - **L4 散落/模糊**（<100）：以上都不命中时退回兜底，得分构成为 `0.60×模糊相似度 + 0.25×散落块分 + 0.15×长度拟合`（模糊相似度为 Damerau-Levenshtein 滑窗相似度），阈值默认 50%；设为 100 只关闭“仅靠相似度、无散落块命中”的模糊兜底，L3 块级对齐命中与 L4 散落块命中仍会返回。
5. 排序与输出：按分数降序；同分时依次按使用次数加成、名称首字母、名称、Id。**有命中即全部返回**，不再用领先比例门槛挡空结果。
6. 衰减计数：`有效计数 = 计数 × usageDecayBase^(经过天数 / 半衰期)`，加成上限为匹配分的 `boostCapPercent%`；只在查询排序与执行后惰性计算，执行后 `新计数 = 当前有效计数 + 1` 并刷新时间。

第 3、4 层的权重与校准系数（`TierScoreConfig`）是编译常量；`quickopen.json` 的 `match.settings` 中可调参数共 15 项（`ParameterSpec` 的 `Key` / `Default` / `Min` / `Max` 定义在 `DefaultMatchEngine.cs`，`MatchParameters.cs` 是属性模型、夹取与 Clone）：对齐块 10 项（`adjacentPairBonus`、`nonAdjacentPairBonus`、`completenessWeight`、`exactSyllableScorePerChar`、`initialLetterScore`、`innerLetterScore`、`adjacentSwapScore`、`softmaxTemperature`、`positionDecayExponent`、`maxPinyinSyllableLength`——最后一项同时用于别名的分类与切分）、模糊 2 项（`fuzzyThresholdPercent`、`nonBoundaryFuzzyPenalty`）、排序 1 项（`boostCapPercent`）、衰减 2 项（`halfLifeDays`、`usageDecayBase`）；归一化（NFKC / 小写 / 去空白）本身没有可调参数。其中 10 项直接参与 L3/L4 的 `AlignmentScorer` / `BlockSegmenter` 打分。

输入边界：归一化后超过 64 字符的查询直接返回空；超过 128 字符的别名截断到前 128 字符再评分；块数乘积超过 1024 的对齐 DP 直接跳过。
