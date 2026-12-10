# 一键复制文件地址 (CopyPathForAI)

> **Windows & macOS 双平台右键一键复制完整路径小工具** —— 专为日常把文件/文件夹路径直接粘贴发给 AI（Claude / ChatGPT / Cursor / Codex / Antigravity 等）而设计，省去手打路径、按 `Shift + 右键` 或手动删双引号的麻烦。

[![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11%20%7C%20macOS%20Universal-2563eb)](#)
[![Arch](https://img.shields.io/badge/macOS-Apple%20Silicon%20%2B%20Intel-16a34a)](#)
[![License](https://img.shields.io/badge/License-MIT-slate)](#)

---

## ✨ 为什么不用系统自带的「复制为路径」？

| 痛点对比 | 系统默认方式 | 一键复制文件地址 (`CopyPathForAI`) |
| :--- | :--- | :--- |
| **操作步骤** | Windows 10 需按住 `Shift + 右键`；macOS 需按住 `Option` 键才出现菜单 | **直接右键即见**，一键点击完成复制 |
| **多余引号与尾换行** | Windows 默认带双引号 `"D:\a\b.pdf"`，粘贴后还需删改 | 默认输出**干净纯路径、无末尾换行**，粘贴后按空格即可直接向 AI 提问（不误触回车发送） |
| **多文件框选复制** | Windows 超过 15 个文件菜单消失、并发顺序错乱 | **突破 15 个文件限制**，自动按 `图片1, 图片2, ..., 图片10` **自然顺序**换行排列 |
| **空白处与磁盘根目录** | 文件夹空白处右键不支持；`D:\` 根目录易出现转义错误 | 全面覆盖**单文件、多选文件、文件夹、桌面/文件夹空白处、磁盘根目录** |
| **黑框闪烁 & 体积** | 批处理/PowerShell 脚本右键会闪黑框且启动慢 | 原生编译轻量程序（Windows 版仅 **54 KB**，零黑框闪烁；macOS 原生 **Universal 通用二进制**） |

---

## 📥 下载与安装（开箱即用）

可直接前往 [**Releases 页面**](../../releases) 下载对应系统的预编译压缩包：

### 🪟 Windows 版 (`CopyPathForAI-Windows-x64-v1.0.0.zip`)

1. 解压到任意固定目录（如 `D:\Tools\CopyPathForAI`）。
2. 双击 **`CopyPathForAI.exe`** 打开可视化设置面板，点击 **「保存并安装/更新右键菜单」**（或直接双击 `一键安装右键菜单.cmd`）。
3. **免管理员权限**：仅写入当前用户注册表（`HKCU\Software\Classes`），立即生效，随时点击 **「卸载右键菜单」** 即可 100% 干净移除。

### 🍎 macOS 通用版 (`CopyPathForAI-macOS-Universal-v1.0.0.zip`)

原生支持 **Apple Silicon (M1 / M2 / M3 / M4)** 与 **Intel** 双架构 Mac：

- **方式一（免终端最简安装）**：解压后直接双击 **`复制完整路径.workflow`**，在 macOS 系统弹窗中点击 **「安装」**，即可在访达（Finder）中右键任意单个或多个文件/文件夹 → **「快速操作 → 复制完整路径」** 一键复制。
- **方式二（完整版含格式切换面板）**：在解压目录运行 `zsh ./一键安装右键菜单.command`，会自动将 **`一键复制文件地址.app`** 安装到 `~/Applications` 并配置好 Finder 右键快速操作；打开 `一键复制文件地址.app` 即可可视化切换路径格式。

> 💡 **macOS 小贴士**：你也可以在 `系统设置 → 键盘 → 键盘快捷键 → 服务 → 文件和文件夹` 中为「复制完整路径」绑定顺手的全局快捷键。

---

## 🎨 支持 5 种 AI 友好路径格式（双击主程序随时切换）

| 格式模式 | Windows 示例 | macOS 示例 | 适用场景 |
| :--- | :--- | :--- | :--- |
| **纯路径（默认推荐）** | `D:\论文\main.tex` | `/Users/alex/论文/main.tex` | 直接粘贴进任意 AI 对话框，空格后继续输入指令 |
| **正斜杠 / `~` 简写** | `D:/论文/main.tex` | `~/论文/main.tex` | Python / 跨平台代码 / 终端命令引用 |
| **Markdown 行内代码** | `` `D:\论文\main.tex` `` | `` `/Users/alex/论文/main.tex` `` | 网页版 AI 聊天框、Markdown 笔记引用 |
| **带 `@` 引用前缀** | `@D:\论文\main.tex` | `@/Users/alex/论文/main.tex` | 支持 `@file` 上下文引用的 AI IDE |
| **带双引号路径** | `"D:\论文\main.tex"` | `"/Users/alex/论文/main.tex"` | 含空格的传统 CLI 参数 |

---

## 🛠️ 从源码自行编译

- **Windows**（无需安装额外 SDK，直接使用 Windows 系统内置 `.NET Framework csc.exe`）：
  ```powershell
  powershell -ExecutionPolicy Bypass -File .\windows\build.ps1
  ```
- **macOS / 跨平台交叉编译**（需要 Go 1.21+ 与 Python 3）：
  ```bash
  python3 macos/build_macos.py
  ```

---

## 📄 开源协议

本项目基于 [MIT License](./LICENSE) 开源。
