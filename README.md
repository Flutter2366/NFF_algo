# NFF · 数字信封算法演示台（Digital Envelope Demo Bench）

NFF 是一个**离线** WinUI 3 教学演示：输入两段文本，查看明文与临时 token 两条支线如何汇入 AES-256-GCM，再做双层 Base64 封装，并校验解封结果逐字节一致。界面支持中英双语一键切换。

[English](#english) · [下载最新版](https://github.com/Flutter2366/NFF_algo/releases/latest) · [更新日志](CHANGELOG.md)

![NFF 中文工作台：信封解封流程和算法说明](docs/screenshot-main.png)

> 截图使用虚构演示数据，演示 token 保持隐藏。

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

## 下载与快速开始

1. 在 **Windows 11 x64** 上打开[最新版发布页](https://github.com/Flutter2366/NFF_algo/releases/latest)，在 **Assets** 下下载以 `-win-x64.zip` 结尾的自包含包。其他版本见 [GitHub Releases](https://github.com/Flutter2366/NFF_algo/releases)。
2. **完整解压**后打开 `Envelope.Demo.exe`。包内自带 .NET 10 和 Windows App SDK 运行时，无需另装 SDK 或 MSIX；不要把 EXE 单独移出文件夹。
3. 点击 **随机填充 → 加密生成信封 → 解封并还原**，查看流程、信封结构、校验结果和日志。

### 自己试一次手动解封

1. 生成信封后，从「完整信封 · Base64」框复制当前这一封。不要用「复制两封」产生的合并文本。
2. 点「显示 token」→「复制 token」。同一轮的 A/B 共用一个 token；重新加密后，请复制新一轮的 token。
3. 打开「手动解封」，将 Base64 和 token 原文分别粘到对应输入框，点「尝试解封」。再改动 token 的一个字符重试：认证应失败（619），且不会输出明文。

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

在 Windows 11 x64 上安装 **[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)**。当前源码依赖 [Windows App SDK 2.7.2](https://www.nuget.org/packages/Microsoft.WindowsAppSDK/2.7.2)，构建时由 NuGet 还原，无需手动安装。已发布的 ZIP 使用各自打包时的运行时；SDK 升级适用于从当前源码构建的新包。

在仓库根目录运行：

```powershell
dotnet build NFF.slnx -c Release
dotnet run --project tests/Envelope.Tests -c Release
```

从源码运行桌面项目：

```powershell
dotnet run --project src/Envelope.Demo -c Release
```

## 本地打包

使用新的输出目录，避免覆盖之前生成的版本：

```powershell
dotnet publish src/Envelope.Demo/Envelope.Demo.csproj -c Release -r win-x64 --self-contained true -p:DebugSymbols=false -p:DebugType=None -o dist/NFF-local-win-x64
& "$env:SystemRoot\System32\tar.exe" -cf dist/NFF-local-win-x64.zip --format=zip -C dist NFF-local-win-x64
```

在交互式 Windows 桌面验证自包含版（测试会填充演示输入并调整窗口大小，无法在无头 CI 中运行）：

```powershell
dotnet run --project tests/Envelope.DesktopTests -c Release -- dist/NFF-local-win-x64/Envelope.Demo.exe
```

## 安全边界

本项目仅用于教学演示，不接入真实订阅、生产服务或凭据。演示 token 默认隐藏，仅在用户主动复制时进入系统剪贴板；应用不保存 token，也不把它写入日志。派生密钥不显示、不保存。认证标签校验失败即拒绝（协议错误 619）且不输出明文。算法细节见应用内「为什么设计信息 A / B？」说明区。

## 许可证

[MIT](LICENSE) © 2026 Flutter2366

---

## English

NFF is an **offline** WinUI 3 teaching demo. Enter two messages, follow the plaintext and token through HKDF-SHA-256 and AES-256-GCM, inspect the double-Base64 envelope, and verify that the restored text matches exactly.

![NFF English workbench: envelope opening flow and algorithm notes](docs/screenshot-english.png)

> The screenshot uses fictional data with the demo token hidden.

**Highlights**

- Dual-branch algorithm flow (plaintext → UTF-8, token → HKDF-SHA-256) with real measured timings; a separate open view shows parse → verify tag & decrypt → decode, and never outputs plaintext when the tag fails.
- Envelope anatomy with click-through per-field inner Base64, offsets, byte counts, HEX and SHA-256 digests.
- Failure showcases: tampered ciphertext and wrong-token demos that end in protocol error 619 with zero plaintext output.
- Manual open lab: use **Show token** after sealing, then paste the read-only demo token and one envelope from the wire box. Change the token to see authentication fail.
- Envelopes A/B share one session key but always use fresh random nonces; the flow diagram follows the selected envelope.
- Three demo presets (airport-style / casual / API payload) with random fill.
- Replay animation, session timing stats, log export, resizable text boxes, adaptive three/two/one-column layout.
- Bilingual UI (中文 / English) switchable from About; persisted locally; recorded logs re-render in the active language with timestamps and durations intact.

**Run**: On Windows 11 x64, open the [latest release](https://github.com/Flutter2366/NFF_algo/releases/latest) and download the `-win-x64.zip` archive under **Assets**. Extract it fully and run `Envelope.Demo.exe` from the extracted folder. The archive includes the .NET and Windows App SDK runtimes. Try **Random fill → Seal envelopes → Open & verify**. Version history: [CHANGELOG.md](CHANGELOG.md).

**Try manual open**: Copy one envelope from the wire box (not the combined output of **Copy both**), then use **Show token → Copy token**. Paste both into **Manual open** and click **Try to open**. Change one token character and try again: authentication should fail (619) without showing plaintext.

**Build & test**: Install the .NET 10 SDK on Windows 11 x64. The current source restores Windows App SDK 2.7.2 through NuGet; release ZIPs include the runtime versions used at build time. Run `dotnet build NFF.slnx -c Release` and `dotnet run --project tests/Envelope.Tests -c Release`.

**Safety**: offline teaching demo only, with no real subscriptions, services or credentials. The demo token is hidden by default and goes to the system clipboard only when copied. The app does not save or log the token, or display or save the derived key. A tag mismatch aborts with no plaintext (protocol error 619).
