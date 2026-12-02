# NFF · 数字信封算法演示台（Digital Envelope Demo Bench）

NFF 是一个**离线** WinUI 3 教学演示：输入两段文本，查看明文与临时 token 两条支线如何汇入 AES-256-GCM，再做双层 Base64 封装，并校验解封结果逐字节一致。界面支持中英双语一键切换。

| 中文 | English |
| --- | --- |
| ![中文界面](docs/screenshot-main.png) | ![English UI](docs/screenshot-english.png) |

> 截图为演示数据（域名 / IP / UUID 均为 `.example.invalid` 保留段或随机虚构值），不含任何真实凭据。

## 功能一览

- **算法流程图**：加密视图展示「明文 → UTF-8」与「临时 token → HKDF-SHA-256」两条支线汇入 AES-GCM；解封视图展示「解析信封 → 验证 tag 并解密 → 还原 UTF-8」，认证标签不通过不输出明文。节点显示真实测量耗时。
- **信封解剖图**：内层 ASCII 按 16 / 40 偏移切分为 nonce、tag、密文；点击色块可查看该字段的内层 Base64、偏移区间、字节数、HEX 与 SHA-256 摘要。
- **失败演示**：一键「篡改演示」（翻转密文首字符，解析通过但认证失败）与「错误 token」（换 token 解封原信封），直观呈现协议错误 619 与零明文输出。
- **手动解封试验台**：生成信封后，点「显示 token」查看并复制 A/B 共用的只读演示 token。把「完整信封」框里的单封 Base64 和对应 token 粘贴到「手动解封」，即可尝试还原；改动 token 后再试，认证会失败。
- **信封 A / B**：同会话密钥、每封独立随机 Nonce；切换 A/B 时流程图数据与计时联动。
- **场景化演示数据**：机场还原版（仿真）/ 日常玩玩版 / 接口载荷版（JSON）三类模板 + 随机填充。
- **重放动画**：按上一次操作的真实计时重放流程节点点亮过程。
- **耗时统计**：本次会话各步骤的次数、平均与最大耗时（真实测量，不编造）。
- **运行日志**：毫秒时间戳、字节数、摘要、耗时；支持清空、复制、导出为 `.log`。
- **双语界面**：关于页一键 Switch to English / 切换到中文，设置持久化；已记录的日志与诊断按当前语言重渲染（时间戳与耗时不变）。
- **自适应布局**：宽窗三栏 → 中窗两栏 → 窄窗单栏，无横向滚动；文本框与日志可拖拽调高；窄窗流程图收纳为紧凑摘要。

## 直接运行

需要 **Windows 11 x64**。[下载最新版 ZIP](https://github.com/Flutter2366/NFF_algo/releases/latest)（约 85 MiB）后**完整解压**，进入文件夹双击 `Envelope.Demo.exe`。包内自带 .NET 10 与 Windows App SDK 运行时，不需要安装开发工具或 MSIX；EXE 需要同目录下的其他文件，请勿单独移动。

体积说明：采用自包含发布（WinUI 3 暂不支持裁剪或单文件），因此 ZIP 较大；代价是目标机器无需安装任何运行时。

点击 **随机填充 → 加密生成信封 → 解封并还原**，即可查看流程、信封结构、校验结果与日志。

## 界面语言

左下角 **关于 NFF → Switch to English / 切换到中文**。语言设置持久化到本地；切换会即时刷新界面、状态与日志历史，但**不会**改动已输入的明文、已生成的信封或实测耗时。

## 源码结构

```text
NFF.slnx
src/
  Envelope.Demo/          WinUI 3 桌面界面（双语 UI、流程图、解剖图）
  Envelope.Core/          信封编码、加密与解封（含失败演示公共 API）
docs/                     README 截图
tests/
  Envelope.Tests/         算法和输入边界测试
  Envelope.DesktopTests/  Windows UI Automation 回归测试
```

## 构建和测试

在 Windows 11 x64 上安装 **.NET 10 SDK**，在仓库根目录运行：

```powershell
dotnet build NFF.slnx -c Release
dotnet run --project tests/Envelope.Tests -c Release
```

从源码运行桌面项目：

```powershell
dotnet run --project src/Envelope.Demo -c Release
```

## 发布

使用一个尚未生成发布产物的输出目录：

```powershell
dotnet publish src/Envelope.Demo/Envelope.Demo.csproj -c Release -r win-x64 --self-contained true -p:DebugSymbols=false -p:DebugType=None -o dist/NFF-1.2.0-win-x64
& "$env:SystemRoot\System32\tar.exe" -cf dist/NFF-1.2.0-win-x64.zip --format=zip -C dist NFF-1.2.0-win-x64
```

在交互式 Windows 桌面验证发布版（测试会填充演示输入并调整窗口大小，需要登录桌面会话，无法在无头 CI 中运行）：

```powershell
dotnet run --project tests/Envelope.DesktopTests -c Release -- dist/NFF-1.2.0-win-x64/Envelope.Demo.exe
```

## 安全边界

本项目仅用于教学演示，不接入真实订阅、生产服务或凭据。演示 token 默认隐藏，仅在用户主动复制时进入系统剪贴板；应用不保存 token，也不把它写入日志。派生密钥不显示、不保存。认证标签校验失败即拒绝（协议错误 619）且不输出明文。算法细节见应用内「为什么设计信息 A / B？」说明区。

## 许可证

[MIT](LICENSE) © 2026 Flutter2366

---

## English

NFF is an **offline** WinUI 3 teaching demo. Enter two messages and watch how the plaintext and a temporary token merge into AES-256-GCM from two independent branches, get wrapped in double Base64, and verify byte-exact restoration after opening. [Download the latest release](https://github.com/Flutter2366/NFF_algo/releases/latest).

**Highlights**

- Dual-branch algorithm flow (plaintext → UTF-8, token → HKDF-SHA-256) with real measured timings; a separate open view shows parse → verify tag & decrypt → decode, and never outputs plaintext when the tag fails.
- Envelope anatomy with click-through per-field inner Base64, offsets, byte counts, HEX and SHA-256 digests.
- Failure showcases: tampered ciphertext and wrong-token demos that end in protocol error 619 with zero plaintext output.
- Manual open lab: use **Show token** after sealing, then paste the read-only demo token and one envelope from the wire box. Change the token to see authentication fail.
- Envelopes A/B share one session key but always use fresh random nonces; the flow diagram follows the selected envelope.
- Three demo presets (airport-style / casual / API payload) with random fill.
- Replay animation, session timing stats, log export, resizable text boxes, adaptive three/two/one-column layout.
- Bilingual UI (中文 / English) switchable from About; persisted locally; recorded logs re-render in the active language with timestamps and durations intact.

**Run**: Windows 11 x64, extract the release ZIP fully and run `Envelope.Demo.exe`. The ~85 MiB archive is self-contained (.NET 10 + Windows App SDK), so no runtime installation is needed.

**Build & test**: .NET 10 SDK, then `dotnet build NFF.slnx -c Release` and `dotnet run --project tests/Envelope.Tests -c Release`.

**Safety**: offline teaching demo only, with no real subscriptions, services or credentials. The demo token is hidden by default and goes to the system clipboard only when copied. The app does not save or log the token, or display or save the derived key. A tag mismatch aborts with no plaintext (protocol error 619).
