# Quick Open

English | [简体中文](README.zh-CN.md)

A Flow Launcher plugin similar to the built-in **Program** plugin, with two differences:

1. Better pinyin search (including initial-letter abbreviations and typo tolerance). For example, typing `tbgjx` or `tbgongjvx` finds 「图吧工具箱」 (tubagongjvxiang); with the alias `jiasu`, the typo `jaosu` still finds it.
2. A built-in system terminal (cmd / PowerShell) entry: its environment variables are read fresh from the registry, so it gets variables changed after Flow Launcher was started.

Trigger keyword: `e`

## Installation

- Download the plugin zip from GitHub Releases, extract it into the Flow Launcher plugins folder and restart Flow Launcher. Alternatively use `pm install <zip-url>`.

## Usage

- Open Flow Launcher settings → Plugins → Quick Open
- Drag in a shortcut, program or folder (or click "＋ Add" and enter a target path)
- (Optional) Add words to the "Aliases" of an entry — English, pinyin or any nickname you like. For example, Watt Toolkit is often used as an accelerator, so add `jiasu`.

## Performance and Evaluation

The author built a dataset of 134 entries and 5848 queries to evaluate the matching algorithm. The queries cover common input: full names, prefixes, initial-letter abbreviations, partial typos, missing / extra characters, adjacent-key mistakes, swapped characters, and combinations of these.

| Metric | Result |
|---|---:|
| Single query time (mean / P95) | 1204 μs / 1962 μs |
| Memory allocated per query (mean) | 289.0 KB |
| Engine + 134 entries resident memory | 0.4 MB (422.8 KB) |

## License

MIT — see [LICENSE](LICENSE).
