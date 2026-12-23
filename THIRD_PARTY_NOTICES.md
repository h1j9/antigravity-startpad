# 第三方项目、特别致谢与许可说明

本项目站在以下优秀开源项目的肩膀上完成整合、移植与界面重制。向各位原作者与贡献者致以诚挚感谢，本项目整体按 **GNU General Public License v3.0 (GPL-3.0-only)** 开源发布，并完整保留上游归属与许可声明。

---

## 1. FTZ-OPUS / antigravity-macos-patcher

- **项目地址**：https://github.com/FTZ-OPUS/antigravity-macos-patcher
- **上游来源**：https://github.com/AvenCores/open-antigravity-patcher （及社区维护分支 trustybird/AvenCores-open-antigravity-patcher，GPL-3.0）
- **许可协议**：GNU General Public License v3.0
- **参考与使用部分**：Antigravity 桌面版 `language_server` 的 x64 / arm64 地区适配补丁特征（`hasValidAuth=true` 与 `ineligible -> inexigible` 双门控）、备份与原版恢复核心思路。
- **本项目演进**：从 Node.js 进一步以 C# (.NET Framework 4.8) 重写，并实现 256 KB 分块流式特征扫描、独立备份目录、SHA-256 双重版本校验、事务式会话记录、异常崩溃恢复与防第三方修改误覆盖。

---

## 2. Ikaros-521 / antigravity-launcher

- **项目地址**：https://github.com/Ikaros-521/antigravity-launcher
- **许可协议**：MIT License
- **参考与使用部分**：进程级代理环境变量注入、Chromium 启动代理参数、Windows 系统代理与常见本地端口候选扫描、HTTP CONNECT / SOCKS5 真实握手检测、客户端自动定位与进程退出监测思路。
- **本项目演进**：重写为原生 Windows API（直接读注册表与进程表，无子进程拉起），支持自动探测填入与手动地址优先、附加启动参数过滤合并，并与补丁自动恢复会话整合。

```text
MIT License

Copyright (c) 2026 Ikaros-521 and contributors

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

---

## 3. RMvdesi / obsidian-prism（黑曜棱镜）

- **项目名称**：Obsidian Prism（黑曜棱镜）
- **项目作者**：RMvdesi
- **项目地址**：https://github.com/RMvdesi/obsidian-prism
- **许可协议**：GNU General Public License v3.0 (GPL-3.0-only, with Section 7 attribution)
- **参考与灵感来源**：v2.1.0 暗色黑曜石玻璃视觉设计、色板（Obsidian Dark Tonal & Gemini 4-Color Spectrum `#4285F4` / `#9B72CB` / `#EA4335` / `#FBBC04` / `#34A853`）、流光棱镜灯带边框以及氛围极光微点阵美学均参考并致敬了 **Obsidian Prism** 的设计理念，并以纯原生 WPF 图形机制独立重新实现。
- **版权声明保留**：Copyright (C) 2026 RMvdesi (https://github.com/RMvdesi/obsidian-prism)。

---

## 商标说明

Google、Gemini 及 Antigravity 为其各自所有者的商标或产品名称。本项目为社区个人工具整合与学习用途，与 Google 无任何官方隶属、背书或合作关系。
