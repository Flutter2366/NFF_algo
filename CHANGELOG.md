# 更新日志

所有显著变更都会记录在此文件中。版本号遵循语义化版本,格式参考 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/)。

## [1.2.3](https://github.com/Flutter2366/NFF_algo/releases/tag/v1.2.3) · 2026-12-20

### 变更

- Windows App SDK 从 2.7.0 升级到 2.7.2(NuGet 最新稳定版)。

### 工程与文档

- 新增 GitHub Actions CI:push / PR 自动构建并运行算法测试(Windows 11 x64 环境)。
- 新增 tag 触发的自动发布流程:推送 `v*` 标签即自动生成发布包、SHA-256 与 GitHub Release。
- 新增 Dependabot 配置,每周检查 NuGet 与 GitHub Actions 依赖更新。
- 从 Git 索引移除误提交的 `tests/*/bin`、`tests/*/obj` 构建产物(`.gitignore` 规则保持不变)。
- README 依赖版本说明同步为 2.7.2。

## [1.2.2](https://github.com/Flutter2366/NFF_algo/releases/tag/v1.2.2) · 2026-12-02

### 变更

- Windows App SDK 升级至稳定版 2.7.0,继续提供 .NET 10 自包含的 Windows 11 x64 版本。

### 文档

- 更新中英文截图、快速开始和手动解封说明;README 的下载入口始终指向最新版发布页。

## [1.2.0](https://github.com/Flutter2366/NFF_algo/releases/tag/v1.2.0) · 2026-12-02

### 变更

- 「手动解封」改为独立入口,未生成信封时也能打开。
- 生成信封后,可以显示或隐藏 A/B 共用的演示 token;展开后只读、可复制;重新生成、修改明文或重置时自动隐藏。
- 手动解封弹窗明确标出单封 Base64 和封装时的 token,方便用工作台的数据验证还原与认证失败。

## [1.1.2](https://github.com/Flutter2366/NFF_algo/releases/tag/v1.1.2) · 2026-12-02

### 修复

- 「篡改演示」「错误 token」「手动解封…」三个按钮等宽、等间距,并与上方「解封并还原」对齐;可用宽度不足时,按钮文字自动换行。

## [1.1.0](https://github.com/Flutter2366/NFF_algo/releases/tag/v1.1.0) · 2026-12-02

### 首个发布

- 离线 WinUI 3 教学演示:HKDF-SHA-256 派生 → AES-256-GCM 认证加密 → 双层 Base64 封装,含双支线流程图、信封解剖图、失败演示与中英双语界面。
- 失败演示:篡改 / 错 token → 619 认证失败,零明文输出。
- 手动解封试验台、解剖图字段下钻、信封 A/B 联动流程图。
- 重放动画、会话耗时统计、日志导出。
