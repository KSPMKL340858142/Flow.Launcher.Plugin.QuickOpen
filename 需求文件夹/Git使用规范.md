# Git 使用规范

## 一、master 上不提交未经验证的代码

功能做到一半通常跑不起来，所以开发过程不在 master 上进行。验证由你判定 —— agent 只能报"改完了""静态检查无错"，不能替你宣布验证通过。

---

## 二、分支策略

### 新功能

```
从 master 切 feat/xxx  →  在分支上开发  →  验证  →  压成一笔合回 master
```

- 新功能一律从 master 切 `feat/xxx`，不在 master 上直接改
- 分支上的提交不限：WIP、调试、半成品、推倒重来都可以
- 验证通过后合回 master
- **功能分支不删** —— 中间过程留在分支上，不会丢东西



### 开发中发现 master 有 bug

先分清这个 bug 在哪：

| 情况 | 做法 | 开 fix 分支 |
|---|---|---|
| 只在功能分支上（功能自己写坏的） | 在功能分支修，不进 master | 不用 |
| master 上本来就有、单笔能改完、不阻塞功能 | 切回 master 修，单独提交成一笔，再回功能分支 rebase | 不用 |
| 要查几天 / 需要多笔提交 / 阻塞功能开发 | 从 master 切 `fix/xxx`，修完合回，功能分支再 rebase | 要 |

第二种不用开分支，但**必须当天回到 master**，不能拖到"等功能做完一起合" —— 否则这段时间 master 一直是坏的。

修复和功能改了同一批代码导致冲突时，**以 master 上的修复为准**。

---

## 三、一次提交一件事

一笔提交只做一件事，能单独回退。

- 无关的顺带修改单独一笔：修构建环境、改注释、格式化
- 同一件事拆成多笔可以，但每笔要能独立说明改了什么
- 提交前 `git diff --staged` 过一遍，混进无关文件就拆开

---

## 四、提交信息

格式：`<类型>(<范围>): <一句话>`

| 类型 | 用于 |
|---|---|
| feat | 新功能 |
| fix | 修 bug |
| perf | 性能 |
| refactor | 重构（行为不变） |
| docs | 文档 |
| build | 构建、依赖 |
| chore | 杂项 |

- 不加 `ui:` `debug:` 这类自定义类型，归到上表
- `wip:` 只用于功能分支上的临时提交，不会进 master（合并时压成一笔，提交信息重写）
- 一句话写清改了什么；原因一句话说不完就另起正文
- 不写"经过排查""终于找到"这类过程描述

---

## 五、不许提交什么

原则：**仓库里只放构建这个项目所需的最小可用部分。** 别人 clone 下来应该拿到源码、构建脚本、配置模板、文档 —— 不是你的工作环境。

判断方法：靠仓库里现有的东西能不能把这个项目构建出来？用得上 → 该在；只是你本地产生的 → 不该在。

- **构建产物**：`build/`、`dist/`、`out/`、`*.exe`
- **中间文件**：`*.o`、`*.obj`、`*.d`、`*.elf`、`*.bin`、`*.hex`、`*.map`、`*.pyc`、`__pycache__/`、`CMakeFiles/`、`.ninja_deps`、`.ninja_log`、`compile_commands.json`、`*.pdb`
- **依赖目录**：`.site-packages/`、`node_modules/`、`venv/`、`.venv/`
- **设备配置**：`sdkconfig`（用 `sdkconfig.defaults` 代替，前者含 WiFi 密码）
- **IDE / 系统 / 本机配置**：`.vscode/`、`.idea/`、`CMakeUserPresets.json`、`*.swp`、`Thumbs.db`、`.DS_Store`
- **抓包与日志**：`.sal`、`.vcd`、大 CSV、串口日志、运行日志
- **大文件**：固件包、压缩包、数据集 —— 确实要入库的先单独问

### 本地信息

这些一律不许出现：

- **内网 IP**：`192.168.*`、`10.*`
- **设备信息**：WiFi SSID、密码、网关、MAC、机器名
- **凭据**：token、私钥、`.env`、`id_rsa*`、GitHub PAT

**绝对路径**（`C:\Users\zy\...`、`/home/zy/...`）可以用，但**不进仓库** —— 写进 `CMakeUserPresets.json`，仓库里只放 `CMakePresets.json` 的通用部分。

- 构建方式写进 README，别人照着一条命令就能编
- README 里注明工具链路径填在 `CMakeUserPresets.json`

---

## 六、提交前检查

```bash
git status
git diff --staged --stat
```

文件数和行数跟这次改动相称吗？不相称就回头拆。

---

## 七、历史重写

这些操作属于历史重写：`rebase -i`、已 push 后的 `commit --amend`、`filter-branch` / `filter-repo`、孤儿快照重建、`push --force`、`reflog expire`、`gc --prune=now`。

**agent 一律不许自主执行。** 遇到需要重写的情况，立即停下，说明要改什么、影响范围，等人工决定。