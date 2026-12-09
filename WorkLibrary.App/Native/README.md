# Everything 原生搜索接口

本目录包含来自 voidtools 官方 Everything SDK 的源文件、许可及 64 位接口 DLL。

官方 SDK： https://www.voidtools.com/Everything-SDK.zip

官方接口文档： https://www.voidtools.com/support/everything/sdk/

本软件不包含 Everything 搜索程序本身。使用原生搜索需要用户在本机安装并运行 Everything；不可用时自动回退本机资料库索引。

## 修改

`sdk/src/Everything.c` 的两个 IPC 发送调用改用 `SendMessageTimeout`，等待上限 500 毫秒，避免对端异常造成无限等待。DLL 从此目录的修改后源文件重新编译，不改变其许可。

`Everything64.dll` 在发布时嵌入应用；首次启动提取至本软件数据目录的 Native 子目录。应用校验内容摘要后配置加载路径，不安装 Shell 扩展或后台服务。

保留 `Everything-SDK-LICENSE.txt`；源文件的原始版权说明保持不变。
