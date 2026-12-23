# 反重力启动台（Windows x64）

面向 **Antigravity 桌面版**的极致轻量原生整合启动器：启动客户端时按需应用地区适配补丁，并将客户端进程接入你已有的本地代理；客户端退出后自动恢复原版文件。

[下载 v2.1.1（单文件 241 KB，免安装）](https://github.com/h1j9/antigravity-startpad/releases/tag/v2.1.1)

> **v2.x 原生重写**：底层从 Electron 全面重写为 **C# + WPF（基于 Windows 10/11 系统自带 .NET Framework 4.8）**，体积极速缩小至约 **241 KB**（原 Electron 版约 78 MB），严格单进程运行、无 Chromium/WebView2 子进程，并完整兼容 v1.x 配置与原版备份目录（旧版 Electron 源码保存在 [`v1-electron`](https://github.com/h1j9/antigravity-startpad/tree/v1-electron) 分支）。

> 启动台不是代理软件，也不提供代理节点、Google 账号或订阅。你需要自行准备能够正常联网的代理软件，并知道它提供的本地代理地址和端口。

## 特别致谢（原项目与灵感来源）

本项目并非凭空而来，核心能力与视觉风格均源自以下优秀的开源项目，特此向所有原作者与社区贡献者致以诚挚感谢：

- **[FTZ-OPUS / antigravity-macos-patcher](https://github.com/FTZ-OPUS/antigravity-macos-patcher)**（GPL-3.0）及其上游 **[AvenCores / open-antigravity-patcher](https://github.com/AvenCores/open-antigravity-patcher)** / **[trustybird / AvenCores-open-antigravity-patcher](https://github.com/trustybird/AvenCores-open-antigravity-patcher)**（GPL-3.0）
  感谢其提供的 Antigravity 桌面版补丁特征研究（包括 Antigravity 2.42.0 双门控思路）、原版备份与安全恢复方案。
- **[Ikaros-521 / antigravity-launcher](https://github.com/Ikaros-521/antigravity-launcher)**（MIT）
  感谢其提供的进程级代理环境变量注入、Chromium 启动参数以及真实 HTTP CONNECT / SOCKS5 握手检测思路。
- **[RMvdesi / obsidian-prism（黑曜棱镜）](https://github.com/RMvdesi/obsidian-prism)**（GPL-3.0）
  感谢其惊艳的暗色黑曜石光学美学设计——v2.1.0 的暗色一体化标题栏、Gemini 四色流光灯带、暗色熏黑玻璃棱镜开关与底部氛围极光点阵均受其启发并以原生 WPF 重新实现。

## v2.1.1 更新亮点

- **适配 Antigravity 2.42.0 双门控拦截**：
  - 在原有 `hasValidAuth=true` 机器码补丁基础上，新增第二道客户端门控处理：在 256 KB 分块流式扫描与写入过程中，将 `language_server.exe` 内的所有 `ineligible` 等长替换为 `inexigible`（不改变文件长度与代码偏移）；
  - 参考上游 PR #33 收窄 x64 disp32 的 `[rsp+disp32]` ModRM 约束，并补齐 ARM64 `w4` 门控特征规则；
  - 新增 `partial`（部分补丁）状态识别：若旧版仅打过第一道门且原版备份校验通过，启动时自动从原版备份补全双门补丁，退出或手动恢复时一并还原。

## v2.1.0 更新亮点

- **精简紧凑单页布局（500×432）**：
  - 移除重复状态提示与冗余流程图，将开关与实时状态合二为一（注入代理 / 跳过位置限制），下方单行完整展示客户端路径；
  - 「恢复原版」仅在文件确实处于补丁或异常态时出现；运行中主按钮切换为「缩到托盘继续监测」；
  - 底部「运行记录」默认折叠为单行摘要，点击展开查看完整日志，遇错自动展开。
- **Obsidian Prism 风格暗色光学美化**：
  - 原生 Win11 暗色一体化标题栏 + 圆角边框；
  - 主启动卡片外圈 **Gemini 四色流光灯带**（预渲染冻结环形渐变 + 显卡平滑旋转，最小化/缩到托盘自动暂停动画，后台零占用）与鼠标边缘追光高光；
  - 暗色熏黑玻璃 + 细彩色棱镜描边开关、底部双色氛围极光与细微点阵背景；
  - 更换四色星多分辨率应用图标，单文件成品进一步缩减至 **237 KB**。
- **v2.0 底层原生优势延续**：
  - 严格单进程，进程监测、清理残留进程树、读取系统代理直调 Windows 原生 API，不再周期性拉起 `tasklist.exe` / `reg.exe`；
  - 256 KB 分块流式扫描与 SHA-256 校验，不再把 200+ MB 的 `language_server.exe` 整文件读入内存；
  - 支持设置页附加启动参数（灰色只读默认代理参数 + 手填追加参数，如 `--remote-debugging-port=0`）。

## 这个软件解决什么问题

### 1. 客户端登录不跳转、地区适配异常

在启动前处理 `resources/bin/language_server.exe`（已适配 Antigravity 2.42.0 双门控，并保留旧版特征）。启动台会先流式保存原版备份并校验 SHA-256，退出后再从备份恢复，避免每次手动寻找文件、打补丁和还原。

### 2. 想让 Antigravity 使用代理，但不想开启 TUN 或修改系统代理

启动台只为它启动的 Antigravity 进程注入 HTTP/SOCKS5 代理环境变量和 Chromium 代理参数，不改变其他程序的联网方式，也不写系统代理设置。`localhost`、`127.0.0.1` 和 `::1` 始终保持直连。

### 3. 补丁、代理启动与恢复流程分散

统一完成客户端定位、代理真实握手检查、原版备份、补丁、启动、进程监测和退出恢复，并在紧凑单页内提供清晰状态与可折叠运行记录。

## 使用前需要准备什么

- **Windows 10 / 11 x64**（系统自带 .NET Framework 4.8），并已安装 Antigravity 桌面版。
- 一个已经配置好、可以正常联网的代理软件（**不限定 Clash**）。
- 代理软件提供的本地 **HTTP CONNECT 或 SOCKS5** 监听地址和端口（支持混合端口）。
- 完全退出 Antigravity，包括托盘中的旧实例。

代理地址留空时，启动台会自动读取 Windows 当前用户系统代理，并检查一组常见本地端口。每个候选都必须通过真实 HTTP CONNECT / SOCKS5 握手，才会自动填入设置页；已经保存的地址始终优先，不会被自动探测覆盖。

## 日常使用

1. 打开你的代理软件，确认本地监听已启用。
2. 双击运行 `Antigravity-Startpad-2.1.1-win-x64.exe`。代理地址留空时会自动探测并填入，也可在顶部「设置」中点击“自动探测并填入”或手动修改。
3. 在「启动」页按需切换两个独立开关：
   - **注入代理**：只为本次启动的 Antigravity 进程接入本地代理。
   - **跳过位置限制**：启动前临时修改客户端，退出后自动恢复原版。
   - 两个开关都关闭时，按钮变为“按原样启动”，等同于直接打开 Antigravity。
4. 点击“启动反重力”。运行中可点按钮或关闭窗口缩到系统托盘（同时自动暂停动画并回收内存），继续监测客户端退出。
5. 正常关闭 Antigravity 后，启动台会等待主进程与 `language_server.exe` 全部退出，再自动从原版备份恢复并复核 SHA-256。

### 附加启动参数（设置页）

- **只读框**：根据「注入代理」开关和代理地址自动生成的默认代理参数，可选中复制但不可修改。
- **下方输入框**：手填的附加参数，启动时追加在默认参数之后一起传给反重力（例如 Obsidian Prism 所需的 `--remote-debugging-port=0`；多个参数用空格分隔，值含空格时用英文双引号）。
- 手填中若出现 `--proxy-server`、`--proxy-bypass-list` 或误贴的 `Antigravity.exe` 路径，会自动忽略并在运行记录里提示。

## 适用范围与安全边界

- 只处理 Windows x64 桌面版的 `resources/bin/language_server.exe`，不包含 IDE、CLI 或 VS Code 扩展补丁。
- 补丁按二进制特征精确定位。客户端未来更新若导致特征不匹配或出现多处匹配，启动台会拒绝修改文件并停止本次补丁流程。
- 若补丁后文件被第三方改变、客户端已更新或备份哈希不匹配，恢复流程会停止覆盖并保留现场与原版备份。
- 不开启 TUN，不修改系统代理，不写系统代理注册表。
- 补丁仅处理本地客户端判定，不能保证 Google 服务端账号资格、订阅、配额或地区审核结果。
- 成品未购买代码签名证书，Windows SmartScreen 首次运行可能提示未知发布者。

## 从源码编译与测试

无需安装 Visual Studio、Node.js、Rust 或 Go，Windows 10/11 自带的 MSBuild 即可直接编译：

```powershell
# 仅编译成品（输出到 dist\Antigravity-Startpad-2.1.1-win-x64.exe）
.\build.ps1

# 编译并运行全部 27 组自动化测试
.\build.ps1 -Test
```

开发调试时如希望跳过“打开后自动启动”：

```powershell
$env:AG_STARTPAD_NO_AUTO = "1"
.\dist\Antigravity-Startpad.exe
```

## 许可协议

本项目整体按 **GNU GPL v3.0 (GPL-3.0-only)** 发布，各原项目详细归属、版权声明与许可条款见 [`LICENSE`](LICENSE) 与 [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md)。
