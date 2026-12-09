# 工作资料管理 1.3.1 源码范围

本库仅存 WPF 客户端、核心逻辑、安装器、测试、产品图标和使用说明。没有用户资料库、源文件索引/数据库、历史、剪贴板、个人设置、发布程序或签名材料。项目识别测试只在随机临时目录中生成虚构路径和内容，不使用实际项目名称。版面图标的矢量源在 WorkLibrary.App/Assets/AppIcon.xaml。
工作目录、缓存、bin/obj、配置、数据库及未审核文件默认均不纳入版本控制。

构建使用 .NET 10 SDK（Windows x64），项目引用 Microsoft.Data.Sqlite 10.0.12、SQLitePCLRaw.bundle_e_sqlite3 2.1.13；这些包与运行时不随本源码库提供。可运行：
- dotnet build WorkLibrary.App -c Release
- dotnet run --project WorkLibrary.Tests -c Release -- --skip-recycle
- dotnet build WorkLibrary.Setup -c Release（没有 PayloadZip 时不是可分发的完整安装包）。

原生 Everything IPC 模块是 voidtools 的 Everything SDK 修改版；许可原文和上游版权声明在 WorkLibrary.App/Native/Everything-SDK-LICENSE.txt，原各 C/H 文件版权头均保留；修改内容见该目录的 README.md。没有打包 Everything 程序或 SDK 二进制。在 Windows x64 的 LLVM-MinGW 环境可运行：
./tools/build-everything.ps1 -OutFile ./WorkLibrary.App/Native/Everything64.dll
此文件生成后为本地未跟踪构件；没有该 DLL 时应用可回退本机缓存搜索。最终发布还需明确提供受信的 MxToolsUpdate.exe（MSBuild UpdaterPath）和安装器载荷（PayloadZip）。这些均不入库，不因本仓库公开而提供在线更新。
第三方库的许可只适用于相应第三方材料，不改变本库自有代码、名称或标识的许可。
