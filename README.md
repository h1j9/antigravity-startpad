# 反重力启动台（Windows x64）

面向 **Antigravity 桌面版**的轻量原生整合启动器：启动客户端时按需应用地区适配补丁，并将客户端进程接入你已有的本地代理；客户端退出后自动恢复原版文件。

[下载 v2.0.0（单文件 308 KB，免安装）](https://github.com/h1j9/antigravity-startpad/releases/tag/v2.0.0)

> **v2.0.0 架构重写**：底层从 Electron 全面重写为 **C# + WPF（基于 Windows 10/11 系统自带 .NET Framework 4.8）**，体积极速缩小至约 308 KB（原版约 78 MB），严格单进程运行、无 Chromium/WebView2 子进程，界面精简为紧凑单页窗口，并完整保留 v1.x 的全部功能与数据目录兼容性（旧版 Electron 源码保存在 [`v1-electron`](https://github.com/h1j9/antigravity-startpad/tree/v1-electron) 分支）。

> 启动台不是代理软件，也不提供代理节点、Google 账号或订阅。你需要自行准备能够正常联网的代理软件，并知道它提供的本地代理地址和端口。

## v2.0.0 有哪些变化

- **极致轻量单文件**：从约 78 MB 缩减到约 308 KB，图标内嵌、无外部 DLL，Win10/Win11 双击即用，免装运行库。
- **严格单进程、无后台命令行闪动**：进程监测、残留进程树清理、系统代理读取全部直调 Windows 原生 API，不再每 2 秒拉起 `tasklist.exe` 或 `reg.exe`。
- **256 KB 流式补丁与哈希校验**：扫描和修改 200+ MB 的 `language_server.exe` 时不再整文件读入内存，大幅降低峰值内存波动。
- **紧凑单页界面**：去掉左侧边栏，采用顶部「启动 / 设置 / 说明」胶囊切换，常用操作一屏直达。
- **新增附加启动参数**：设置页灰色只读区展示默认代理参数，下方输入框可追加自定义启动参数（如 Obsidian Prism 所需的 `--remote-debugging-port=0`）。
- **无缝继承 v1.x 配置与备份**：继续使用 `%APPDATA%\antigravity-startpad`，从 v1.0.x 升级无需重新配置。

## 这个软件解决什么问题

### 1. 客户端登录不跳转、地区适配异常

在启动前处理 `resources/bin/language_server.exe`（已适配 Antigravity 2.40.0 并保留旧版特征）。启动台会先保存原版备份并校验 SHA-256，退出后再从备份恢复，避免每次手动寻找文件、打补丁和还原。

### 2. 想让 Antigravity 使用代理，但不想开启 TUN 或修改系统代理

启动台只为它启动的 Antigravity 进程注入 HTTP/SOCKS5 代理环境变量和 Chromium 代理参数，不改变其他程序的联网方式，也不写系统代理设置。`localhost`、`127.0.0.1` 和 `::1` 始终保持直连。

### 3. 补丁、代理启动与恢复流程分散

统一完成客户端定位、代理真实握手检查、原版备份、补丁、启动、进程监测和退出恢复，并在单页内提供清晰的状态与运行记录。

## 使用前需要准备什么

- **Windows 10 / 11 x64**（系统自带 .NET Framework 4.8），并已安装 Antigravity 桌面版。
- 一个已经配置好、可以正常联网的代理软件（**不限定 Clash**）。
- 代理软件提供的本地 **HTTP CONNECT 或 SOCKS5** 监听地址和端口（支持混合端口）。
- 完全退出 Antigravity，包括托盘中的旧实例。

代理地址留空时，启动台会自动读取 Windows 当前用户系统代理，并检查一组常见本地端口。每个候选都必须通过真实 HTTP CONNECT / SOCKS5 握手，才会自动填入设置页；已经保存的地址始终优先，不会被自动探测覆盖。

## 日常使用

1. 打开你的代理软件，确认本地监听已启用。
2. 双击运行 `Antigravity-Startpad-2.0.0-win-x64.exe`。代理地址留空时会自动探测并填入，也可以在顶部「设置」里点击“自动探测并填入”或手动修改。
3. 在「启动」页按需开关两个独立选项：
   - **注入代理**：只为本次启动的 Antigravity 进程接入本地代理。
   - **跳过位置限制**：启动前临时修改客户端，退出后自动恢复原版。
   - 两个开关都关闭时，按钮会变为“按原样启动”，等同于直接打开 Antigravity。
4. 点击“启动反重力”。运行中关闭启动台窗口会自动缩到系统托盘并回收内存，继续监测客户端退出。
5. 正常关闭 Antigravity 后，启动台会等待主进程与 `language_server.exe` 全部退出，再自动从原版备份恢复并复核 SHA-256。

### 附加启动参数（设置页）

- **灰色只读框**：根据「注入代理」开关和代理地址自动生成的默认代理参数，可选中复制但不可修改。
- **下方输入框**：手填的附加参数，启动时追加在默认参数之后一起传给反重力（多个参数用空格分隔，值含空格时用英文双引号）。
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
# 仅编译成品（输出到 dist\Antigravity-Startpad-2.0.0-win-x64.exe）
.\build.ps1

# 编译并运行全部 23 组自动化测试
.\build.ps1 -Test
```

开发调试时如希望跳过“打开后自动启动”：

```powershell
$env:AG_STARTPAD_NO_AUTO = "1"
.\dist\Antigravity-Startpad.exe
```

## 来源与许可

- https://github.com/FTZ-OPUS/antigravity-macos-patcher （GPL-3.0）
- https://github.com/Ikaros-521/antigravity-launcher （MIT）

整合版本整体按 **GPL-3.0** 发布，详见 `LICENSE` 与 `THIRD_PARTY_NOTICES.md`。
