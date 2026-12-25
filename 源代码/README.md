# 工作资料管理 v1.3.2

Windows 单机工作文件与项目管理软件。保留原磁盘目录，管理信息保存在用户应用数据目录。

v1.3.2 在左侧增加“快速入口”：自动记录最近打开的文件夹、项目和分类资料，支持右键固定/移除；项目中心和分类入口可双击恢复，原文件和资料库结构不变。此前 v1.3.1 在“设置与备份 → 软件更新”接入 HTTPS 更新源、立即检查和可选的自动更新。

v1.3.0 改进日常操作：每个标签页有独立返回/前进历史，支持面包屑与地址跳转；文件和空白处右键有常用菜单，支持复制、剪切、粘贴、Enter 打开、Ctrl/Shift 多选、中键及 Ctrl 双击文件夹开新标签。F5 只刷新列表，搜索支持整库/当前文件夹。资料信息栏可折叠、调宽，标签备注自动保存。项目中心可直接添加已有项目，分类资料在主窗口显示。详见 `Docs/新版操作说明.md`。

v1.2.6 增加项目中心的“移除项目”，支持多选、逐项位置与分类数量预览，确认后仅移除项目档案及其资料入口；磁盘资料、资料收藏、标签与备注保留。资料分类改为“选择分类 → 添加已有资料”的两步界面，显示分类数量与空态指引，并用项目内资料选择窗口浏览和勾选任意层级的文件或文件夹。多个资料选择在浏览和翻页后保留，添加前可核对待添加清单。项目档案编辑入口改名为“编辑项目档案”，支持批量编辑。

v1.2.5 修复文件夹浏览、项目进入、扫描和收藏读取超出日期范围的 Windows 文件时间时出现“Not a valid Win32 FileTime”的错误。无法显示的修改时间记为未知并显示“—”，继续展示和索引条目及子目录，不修改原文件时间。跨卷移动的原始核验逻辑保持不变。

v1.2.4 增加文件夹与资料卡片应用图标，嵌入程序、安装程序及窗口；桌面快捷方式使用程序图标。图标矢量源位于 WorkLibrary.App/Assets/AppIcon.xaml，多尺寸 ICO 与 PNG 由随源码附带的 icon-tools 生成。随包提供《项目中心上手指南》，说明项目登记、业务分类与资料关联的操作。

v1.2.3 在 v1.2.2 项目识别基础上修复文件列表翻页：每页最多显示300项，预读下一项判断是否存在下一页；首页上一页、末页下一页以及加载期间会自动禁用，精确300项不会进入空白页。v1.2.2 项目识别兼容“2026年项目”等年度容器与其直接项目、单文件；从合法年月前缀提取归档年月，将紧接其后的连续 [业务标记] / 【业务标记】原样作为类型建议；无年月的独立项目也可从名称开头标记提取建议。纳入确认窗口可直接修改或清空类型，默认不选，仅纳入明确选中的条目；不自动解压或重命名，不自动改写已登记项目。项目显示名称保留业务标记，磁盘原名不变。

v1.2.1 修复创建子文件夹后后台扫描/目录树刷新触发跳回资料库根目录：差量更新目录树、保留原有节点及展开/选择状态，并将程序刷新与用户导航区分。继续刷新当前浏览位置，不回滚用户当前标签页、搜索或页面。

v1.2.0 统一为 Windows 风格浅色界面：紧凑资料库栏、标签页、地址/搜索栏、标准系统控件、蓝色选中行和滚动资料信息区；设置页保留顶部八个分页。名称过长显示省略号，未知修改时间显示“—”。不替换系统资源管理器，不改现有工作资料或管理数据。

v1.1 增加 Everything SDK 搜索与本机缓存回退、真实 Windows Shell 右键菜单、软件浏览标签页和可配置快捷键。项目可以是任意名称的文件或文件夹；目录模板及默认资料分类集中在同一个顶部标签式设置窗口中编辑。Windows 10 资源管理器标签页通过可选 QTTabBar 官方安装入口提供，不自动安装或修改系统。

v1.1.1 修复勾选收藏后未即时保存及未扫描条目收藏不可见，补齐标签/备注搜索，修复待搜索输入在导航或切换标签页时丢失/残留、关闭标签未选邻项、异步目录菜单异常和旧资料库菜单目标。编辑项目的关联位置现在只更新该项目档案，保留原文件元数据、其他项目及已有分类链接的实际路径；编辑后刷新年份筛选并支持“待确认”。

## 构建

安装 .NET SDK 10 后，在源码根目录运行：

```powershell
dotnet build WorkLibrary.App -c Release
dotnet run --project WorkLibrary.Tests -c Release
dotnet run --project WorkLibrary.Tests -c Release -- --stress
dotnet run --project WorkLibrary.App
```

发布 Windows x64 自带运行时的应用。更新组件默认从工作狂项目的 `outputs/内置更新/更新组件` 读取。独立构建时给第一条命令附加 `-p:UpdaterPath=<MxToolsUpdate.exe 的绝对路径>`，使用支持工作资料管理两条发行线的更新组件。

```powershell
dotnet publish WorkLibrary.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o ../publish-app
Compress-Archive -Path ../publish-app/* -DestinationPath ../payload.zip -Force
dotnet publish WorkLibrary.Setup -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o ../publish-setup
```

Setup 工程在编译时读取源码根目录上一级的 `payload.zip` 并嵌入。只有包含应用负载的安装包可安装；缺少负载会明确报错。

## 组成

- WorkLibrary.Core：SQLite 数据、扫描与增量更新、项目及资料关联、安全文件操作、子文件夹模板。
- WorkLibrary.App：WPF 桌面界面，原目录浏览、项目中心、分类备注、批量操作预览与记录。
- WorkLibrary.Setup：当前用户安装器，应用负载提取与校验，创建桌面快捷方式。
- WorkLibrary.Tests：独立临时资料库上的回归与压力验证。

Everything 原生 SDK 的许可、修改说明和用于构建的源文件位于 `WorkLibrary.App/Native`。发布为 win-x64；第三方 Shell 扩展需要安装匹配的 64 位处理程序。实际文件菜单由 Windows 提供，个别扩展是否显示受其注册与所选文件类型影响。

默认快捷键限定于软件窗口，Ctrl 双击打开源目录。原生 Shell 的复制、剪切与删除等菜单由 Windows 执行；请先在测试副本上验证其他软件的扩展行为。

可使用应用参数 `--smoke --data <测试数据库目录> --library <模拟资料根目录> --snapshot <PNG绝对路径> --smoke-view projects` 验证桌面启动及快速导航。参数仅用于开发测试；不要对真实资料启用烟雾测试，测试会生成项目档案。

安装程序参数 `--verify-payload <全新的空目录绝对路径>` 用于提取校验内嵌负载，不创建快捷方式、不修改常规安装位置。
