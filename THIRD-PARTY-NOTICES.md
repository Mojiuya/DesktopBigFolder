# 第三方组件与版权声明

本项目自身代码：MIT License，见 `LICENSE`。

## 1. .NET 8 / WPF

- 用途：应用运行时、WPF UI 框架；自包含单文件安装包内含 .NET 运行时。
- License：MIT License。
- 来源：
  - https://github.com/dotnet/runtime
  - https://github.com/dotnet/wpf
- 版权：Copyright (c) .NET Foundation and Contributors.

.NET 的 MIT 许可证文本与 https://github.com/dotnet/runtime/blob/main/LICENSE.TXT 一致。

## 2. Inno Setup 6.0.5

- 用途：构建 `DesktopBigFolder-Setup-1.1.0.exe` 安装包（构建期工具，不随应用源码分发）。
- License：Inno Setup License。
- 来源：https://jrsoftware.org/isinfo.php
- 版权：Copyright (C) 1997-2020 Jordan Russell；Portions Copyright (C) 2000-2020 Martijn Laan。
- 安装包中内嵌 Inno Setup 的安装器引导代码；其许可允许免费分发由 Inno Setup 生成的安装程序。

## 3. ChineseSimplified.isl（Inno Setup 简体中文语言文件）

- 用途：安装向导中文界面（构建期）。
- 来源：https://github.com/jrsoftware/issrc/blob/is-6_0_5/Files/Languages/Unofficial/ChineseSimplified.isl
- 文件头版权与维护者信息保留在 `installer/ChineseSimplified.isl` 中；该文件随 Inno Setup 项目发布。

## 4. desktop_box（同类开源项目调研）

- 项目：desktop_box — Free, portable Windows desktop organizer（.NET 8 + WPF）。
- License：MIT License，Copyright (c) 2026 kof2000git。
- 来源：https://github.com/kof2000git/desktop_box
- 使用方式：本项目在实现前按 E6 要求检索了同类项目，参考其“桌面层窗口/失效监听/图标提取”的公开架构与互操作经验；**没有整体复制其源代码**。本项目的网格规则、数据模型、卡片布局、IPC、托盘和 D4 失效处理均为按本需求独立实现。若后续维护者复用其中任何具体代码，必须在该文件头保留上述 MIT 版权声明与来源 URL。

## 5. 未使用的第三方运行库

本项目没有 NuGet 运行时依赖，没有引入 Electron、WinUI 3、大型 MVVM 框架、日志框架或 UI 组件库。

## 6. 安全复核提示

第三方组件的安全结论、安装包签名和卸载残留建议由具备资质的 Windows 平台/软件安全人员最终复核。
