<div align="center">

<a href="https://ccx123.com/edgegrip/">
  <img src="https://ccx123.com/edgegrip/assets/mark.svg" width="76" height="76" alt="EdgeGrip logo" />
</a>

# EdgeGrip

**轻靠窗边，一拉就缩放。**
*免费开源的 Windows 10/11 原生 C# / .NET 10 窗口缩放增强工具：窗外 12dp 精致跟随握柄 + 窗口内任意位置 `Alt`/鼠标侧键缩放与移动，绝不误碰滚动条和关闭 `×`。*

<p>
  <a href="https://github.com/asphyxiaccx/EdgeGrip/releases/latest"><img src="https://img.shields.io/github/v/release/asphyxiaccx/EdgeGrip?style=flat-square&color=0078D4&label=下载最新版" alt="Latest Release" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-10b981?style=flat-square" alt="MIT License" /></a>
  <img src="https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-0ea5e9?style=flat-square" alt="Windows 10/11 x64" />
  <img src="https://img.shields.io/badge/闲置内存-~18%20MB-6366f1?style=flat-square" alt="闲置内存 ~18 MB" />
</p>

<p>
  <a href="./README.md">English</a> · <strong>简体中文</strong> ·
  <a href="https://ccx123.com/edgegrip/"><strong>网页交互沙盒直接试玩 ↗</strong></a> ·
  <a href="https://github.com/asphyxiaccx/EdgeGrip/releases/latest"><strong>GitHub Releases 免费下载 ↗</strong></a>
</p>

<br />

<a href="https://ccx123.com/edgegrip/">
  <img src="https://ccx123.com/edgegrip/assets/demo-15s.gif" alt="EdgeGrip 15秒实机演示" width="780" />
</a>

</div>

---

## 它解决什么痛点？

Windows 11 上的现代无边框软件（Chrome、VS Code、Discord、各种 Electron 工具）默认缩放边缘只有 **4–6 像素**，且紧挨着右侧滚动条和右上角关闭 `×`，稍微手抖就容易误拖滚动条或点错关闭。

**EdgeGrip** 用极轻量原生方案解决（闲置仅 **~18 MB** 内存，**零 DLL 注入、零注册表修改、100% 离线绿色运行**）：

- **12dp 窗外跟随小胶囊**：鼠标靠近窗口边缘外侧 `2dp` 处即浮出精致的 `44dp × 6dp` 握柄（**自动跟随你的 Windows 系统主题色**），右侧与右上角严格限制向内仅 `2dp`，**绝不抢滚动条和关闭 `×`**。
- **~0.02 ms 首帧直通穿透**：鼠标停在握柄上直接滚轮或右键，覆层同步隐藏，首帧输入原生落到目标软件上。
- **窗口内任意位置缩放/移动**：按住 **`Alt` + 右键拖动** 即可直接缩放对应边缘，**`Alt` + 左键拖动** 直接移动整个窗口（支持在设置里切换为 `Win`、`Ctrl+Alt` 或单手 **鼠标侧键 X1/X2**），**零网格遮挡**。
- **近边磁吸减速（0%–70%）**：慢速靠边时轻柔减速防冲过头，快速甩鼠标自动 100% 绕过不粘手。
- **混合多屏 DPI & 智能静默**：完整支持 Per-Monitor V2 混合缩放，全屏游戏及 RDP/Parsec 远程桌面自动暂停，支持应用黑白名单与一键管理员模式重启。

## 快速上手

1. 前往 [**GitHub Releases**](https://github.com/asphyxiaccx/EdgeGrip/releases/latest) 下载 **`EdgeGrip-Pro-v1.0.1-win-x64-portable.zip`**（全功能完全免费，内含 .NET 10 运行时，解压即用）。
2. 解压后运行 **`EdgeGrip.exe`**，双击右下角托盘图标打开中英双语设置面板。
3. 随时按 **`Ctrl+Alt+Shift+E`** 暂停或恢复；卸载时退出程序并直接删除解压目录即可。

> **关于 Windows SmartScreen 提示**：所有安装包均由 GitHub Actions 云端透明编译并附带 `CHECKSUMS-SHA256.txt`，因个人开源暂未购买商业签名证书，首次运行点击「更多信息 → 仍要运行」即可，也可拉取源码 10 秒自行 `dotnet build`。

## 源码编译与测试

```powershell
dotnet test EdgeGrip.sln -c Release
powershell -ExecutionPolicy Bypass -File scripts\package-release.ps1
```

## 开源协议

基于 [MIT License](LICENSE) 完全免费开源。如果它让你的 Windows 11 顺手了不少，欢迎点一颗 ⭐ Star！
