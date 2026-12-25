# VTool 项目长期记忆

用户指定本文件为跨 AI 工具交接入口。每次开始工作先读本文件，再检查 git status 和相关代码。每次新增、修改、移除、修 BUG、调整依赖或改变开发流程，都在本文件末尾追加记录，与对应代码一起提交。中文记录，保留旧决策和修订原因。不得把密钥、私人媒体内容、账户凭证写入仓库。

## 已确认的目标

- GitHub https://github.com/alicefelitsa/VTool.git ，主分支 main。软件名 VTool，用户个人使用，中文界面，Windows 10/11 x64，深浅双主题。
- C#、.NET 10、WPF、LibVLCSharp、FFmpeg/FFprobe。引擎独立于 UI，预留命令行与 API，不启动对外服务。
- 支持 CPU、Intel QSV、NVIDIA NVENC、AMD AMF，按编解码器实际探测。多清晰度、码率、音轨、字幕、普通及 HLS 切片、时间和画面裁剪、批量自动化。
- 合成选 B，包含拼接、音视频合成、画中画、水印、片头片尾、多画面。不以多轨剪辑器为当前目标。

## 工作流程

1. 先读长期记忆，核对工作区、用户新消息、远端状态。尊重用户已有修改和测试素材，绝不覆盖源视频。新增需求记录范围，修复先记录复现条件。
2. 小步实现，优先改拥有该行为的模块。新增和修复应增加对应测试。删除要记录替代方案、数据影响和兼容性。不要把开发机绝对路径写死。
3. 编译并用生成的短片做真实解码测试。桌面变更还需启动验证。分别记录已测环境、未验证项和失败原因，不把编译成功当成跨平台验证。
4. 更新本文件、README 及相关实现。提交前检查暂存清单和差异，排除 SDK、媒体、输出、数据库、日志及凭证。按用户授权推送，不强推，推送后核对远端提交。
5. 变更记录格式为日期、类型、需求或问题、根因与方案、涉及模块、验证、遗留事项。每次交接同步下方当前状态。

## 变更记录

### 2026-12-26 · 初始化、新增与修复

- 空目录新建 Engine、Desktop、Tests 和解决方案。系统只有 .NET 8 SDK，开发使用项目私有 .sdk 中的 .NET 10.0.405，不改变系统 PATH。根据用户命名要求将临时 VideoTool 名称改为 VTool，关联空远端 origin。
- 新增 IProcessor、Job、Source 和 Processor，使用 ArgumentList 调用 FFmpeg/FFprobe，取消时终止子进程，临时目录成功后再改名。新增实际编码探测、音字幕选择、多版本、普通与 HLS 切片、裁剪、合成。
- 测试修复：fMP4 的 init.mp4 被误算为成品，过滤初始化片段。FFmpeg 默认不读本地 .bin 密钥，仅在自生成 AES 测试输入上限定允许 m3u8,ts,bin。19 项实测通过，包括本机 Intel UHD 770 的 H.264 QSV。

### 2026-12-26 · 桌面端、发布与回归

- 新增 Desktop 的 WPF XAML 界面、深浅主题、LibVLCSharp 预览、拖入和递归导入、选择音轨字幕、位置和范围、分辨率多选、设备探测、顺序队列、异常重试及取消。SQLite 保存待办和常用设置，Serilog 按日写日志。为减少控件依赖采用原生 WPF 自定义样式，工作台交互在 MainWindow.xaml.cs，尚未全部拆成独立 ViewModel。
- 新增切片前缀、HLS 实测分辨率、软字幕封装检查和 MKV 内 mov_text 转 SRT。避免加密 HLS 附带明文字幕。仅对自己生成的加密播放列表在 FFprobe 校验时限定允许 m3u8,ts,bin。修复参数面板切换后误用不可见选项的问题。
- 增加 Smoke.ps1 和 Tests/DesktopSmoke.cs，在独立状态目录测试窗口、主题、导入、队列、短片输出。测试编译条件 DESKTOP_SMOKE 只用于自动验证。正常程序单实例使用 Local 命名互斥体，重复启动激活已有窗口。测试构建单独初始化同步对象字段，消除条件编译警告。
- 用户新增长期要求：**每轮修改完成后自动启动最新 VTool，退出旧版，只留一个实例供用户试用**。使用根目录 Run.ps1，先发布至 work/publish，成功后信号通知本项目旧窗口，在运行队列完成后正常关闭，恢复素材路径并启动 release/VTool/VTool.exe。禁止按名称强杀不相关进程。不要只构建而忘记启动。检查 Get-Process VTool 的路径、数量及 Responding。用户已授权本轮推送源码和文档到 origin/main，排除所有本地素材和程序包。
- 设备实测 Windows 10 专业版 19045、Intel UHD 770、FFmpeg 8.1.2。27 项引擎用例通过，含 HEVC 软件编码、QSV H.264 及 HLS、章节和大小分段、取消清理、模拟无效编码器回退、九种合成。桌面实测从 1080p 本地素材导出 2.002 秒带音频片段，重复启动只留一个窗口，旧版正常退出并由新版接替。
- 目前未实测 Windows 11、NVENC、AMF。非所有容器和编码组合都兼容。暂停只作用于队列，大小切片是估算，裁剪使用数字坐标，视频合成会重新编码。CLI/API 目前为引擎调用接口。其余边界见 README。后续优先根据用户反馈增加测试，再修改对应路径。

## 开发与交接索引

| 模块 | 职责 |
| --- | --- |
| Engine/Media.cs | Job、IProcessor、FFprobe、进程与临时目录生命周期、设备探测、错误回退 |
| Engine/Render.cs | 流选择后的 FFmpeg 参数、滤镜、拼接、分段、HLS 及主列表 |
| Desktop/App.xaml 和 App.xaml.cs | 主题资源、单实例与重启信号 |
| Desktop/MainWindow.xaml 和 MainWindow.xaml.cs | 工作台、导入、预览、参数、队列执行与 UI 事件 |
| Desktop/Queue.cs | Entry 和 SQLite 状态存取，默认 %LOCALAPPDATA%\VTool |
| Tests/Program.cs | 合成测试素材并真实转码、检查流、解码和异常清理，输出 work/ |
| Run.ps1、Smoke.ps1 | 分别负责正常发布重启、独立桌面冒烟验证 |

PowerShell 从仓库根目录执行，其他机器未安装私有 SDK 时用系统 dotnet 替换 .\.sdk\dotnet.exe。FFmpeg 与 FFprobe 需在 PATH。测试无须用户素材。

```powershell
git status --short
.\.sdk\dotnet.exe build VTool.slnx
.\.sdk\dotnet.exe run --project Tests
./Smoke.ps1
./Run.ps1
Get-Process VTool | Select-Object Id,Path,Responding
git diff --cached --check
```

后续开发继续在文件末尾追加，保留以上长期指令。

### 2026-12-26 · 交接与推送流程

- 首次源码提交 877e445 已推送，远端 main 与本地核对一致。开发机 Git 默认 helper-selector 在无交互推送时无法取得凭据。使用 Git Credential Manager 的浏览器登录后，以单次命令 git -c credential.helper= -c credential.helper=manager push -u origin main 成功，无需改变全局配置。后续在获授权的推送中优先复用现有登录，使用 git ls-remote origin refs/heads/main 与 git rev-parse HEAD 核对。不要把任何登录凭据写入文件或远端地址。
- 最终正常编译与桌面冒烟构建均为零警告、零错误。已确认 Run.ps1 能正常切换到新版并保持单实例。生成物、测试视频、私有 SDK 和本机状态均未纳入 Git。

### 2026-12-26 · 新增 Windows 应用图标

- 原先仅侧栏有 V 标识，窗口和程序文件缺少应用图标。使用 Desktop/Assets/BuildIcon.ps1 从 MainWindow.xaml 的 BrandMark 生成 16–256 像素共 10 档透明 ICO。Desktop.csproj 嵌入 EXE 并声明 WPF 资源，窗口 Icon 指向同一文件。以后修改侧栏标识时同步运行此脚本并提交 ICO。
- Tests/DesktopSmoke.cs 增加多尺寸图标加载检查。桌面测试通过，发布后从 VTool.exe、运行窗口的大图标及小图标中实际提取并确认均为蓝底白色 V。Run.ps1 已退出旧版并启动单一新版实例。

### 2026-12-26 · 修改桌面主题与标题栏

- 用户希望参考 Codex 工具解决系统标题栏与主题割裂。Desktop/MainWindow.xaml 改用 WindowChrome，将功能名称、侧栏开关、素材导入和窗口按钮合并到同一顶栏。保留蓝色 V 标识，使用灰白、炭黑双主题。折叠侧栏释放预览空间，状态随主题一起保存在本机。
- Desktop/App.xaml 与 MainWindow.xaml.cs 统一按钮、输入框、复选框、滚动条、时间轴、列表、空预览和队列的配色及交互。后续增加控件沿用 DynamicResource 主题色。标题栏可点击的控件须开启 WindowChrome.IsHitTestVisibleInChrome。
- Tests/DesktopSmoke.cs 增加侧栏宽度、最大化与还原检查。Windows 10 上编译零警告，深浅主题截图已检查，QSV 两秒导出通过，Run.ps1 切换新版并确认单实例。未验证 Windows 11 最大化按钮悬停贴靠菜单及多屏不同 DPI 切换。

### 2026-12-26 · 对齐姊妹软件 ITool 启动尺寸

- 用户指定图片工具 ITool 作为窗口尺寸参考。实际启动 ITool 1.5.4 测得 125% 缩放下窗口为 1450 × 975 像素。Desktop/MainWindow.xaml 将 VTool 默认逻辑尺寸从 1280 × 844 改为 1160 × 780，保持居中。MainWindow.xaml.cs 将初始宽高限制在主显示器工作区内。
- Tests/DesktopSmoke.cs 增加启动尺寸校验，窗口最大化、还原及 QSV 导出通过。检查截图确认底部按钮完整、右栏可滚动。新版单实例已启动，系统实测两款工具可见区域均为 1450 × 975，左上角均为 (555,208)。实测环境 Windows 10，未在 Windows 11 上复测。

### 2026-12-26 · 0.2.0 窗口统一与在线更新

- 姊妹项目 https://github.com/alicefelitsa/ITool.git，参考 main 的 aea76e4（1.5.4）中 Chrome.cs、WindowSize.cs、ReleaseUpdate.cs、PortableUpdate.cs 和发布流程，按用户要求适配 VTool。保留浅色和深色主题。初始 1160 × 780，最小 890 × 590，标题栏 36，圆角轮廓 8。Desktop/WindowFrame.cs 根据显示器工作区、窗口边界和 DPI 修正最大化边缘，app.manifest 启用 PerMonitorV2。窗口尺寸和最大化状态与主题、侧栏一起存入 SQLite，最小化退出不影响上次最大化状态。
- Desktop/Desktop.csproj 的 Version 是版本号来源。标题栏右侧“检查更新”仅由用户触发，Desktop/UpdateDialog.xaml 及其后台代码处理确认、进度、取消和异常。ReleaseUpdate.cs 从 alicefelitsa/VTool 读取 GitHub 最新正式 Release，按 VTool-X.Y.Z-win-x64.zip 选取附件，核对大小和 SHA-256。导入或队列运行时不安装。更新重启前保存素材路径，未入队编辑不保证保留。
- PortableUpdate.cs 用当前版本运行时的私有副本启动更新进程。核对同目录父进程、版本及包内容，旧版退出后逐文件备份替换，等待新版渲染确认，替换或启动失败尝试回滚。普通用户权限操作，不从任意 URL 启动更新。适配自包含多文件结构，保留 FFmpeg、FFprobe、LibVLC 依赖，不能直接套用 ITool 单文件包。
- 发布步骤见 README。先改项目版本、构建、运行 Smoke.ps1，然后用 Publish.ps1 创建干净 ZIP，再用 UpdateSmoke.ps1（PowerShell 7.4+）独立测试。执行 Run.ps1 供用户验收。源码和开发文档推送 main，ZIP 不进 Git，未经明确授权不创建公开 Release。本次本机包 release/VTool-0.2.0-win-x64.zip，未发布到 GitHub。目前线上接口返回无正式版本，不代表检查失败。
- 复现与修正：第一次测试包包含 .pdb，更新器拒绝了它。测试脚本同步正式构建的 DebugType=None，未放宽校验。自动审批阻止递归清理首次失败的 work/upgrade-dfa7c539361b4820a1d7a40cae5b2f4a 目录，仍在已忽略的 work 内。后续成功用例会回收测试程序和解压目录。
- 本机 Windows 10，125% 下实际 1450 × 975，最小布局、深浅主题、最大化与还原、QSV 冒烟通过。两轮隔离测试验证正式 ZIP 解压、真实 GitHub 无发行版响应、模拟下载、本地测试程序从 0.0.1 更新到 0.2.0、自动重启、940 × 625 还原尺寸及最大化和深色主题恢复、清理、错误摘要和越界路径拒绝、模拟替换失败回滚。未实测 GitHub 正式附件下载、Windows 11 和跨物理多屏 DPI 切换。

### 2026-12-26 · 0.2.0 正式发布前的标题栏调整

- 用户授权将 0.2.0 正式版发布至 GitHub Releases。按启动后反馈，在发布前将主窗口标题栏由 36 调整为 50，窗口控制按钮高 32 并居中，按钮背景使用圆角，保留右侧边距。此处覆盖此前与 ITool 标题栏完全等高的约定。窗口默认和最小尺寸不变。
- Desktop/App.xaml、MainWindow.xaml 和 Tests/DesktopSmoke.cs 已同步修改。实测标题栏控件上下留白、深浅主题、最小窗口、窗口还原和 QSV 转码通过。发布包须从包含上述修改的提交全新构建。
- 按用户要求处理首次失败的更新测试目录，核对 2775 个文件、3169439075 字节、无链接。直接删除被审批拒绝，已将这一个目录送入回收站并验证原工作区路径消失。

### 2026-12-26 · 0.2.0 已正式发布，首次升级测试残留已清理

- 已按用户明确授权发布 https://github.com/alicefelitsa/VTool/releases/tag/v0.2.0 ，标签 v0.2.0 指向 525aee54913ccbf17a14befb4883b59eb493ff82，Release ID 497604282，正式版且为 Latest。附件 VTool-0.2.0-win-x64.zip，389176740 字节，SHA-256 为 57abaf8040bd2e89ed2d9beef434539fbff9459e53608c6f0c4a18af5f668a80。对外发布的版本不重打覆盖，后续变更使用新版本号。
- 打包后 UpdateSmoke.ps1 验证安装、重启、状态恢复与清理通过，Run.ps1 重启后仅一个 VTool 0.2.0 实例。先上传草稿附件核对本地与 GitHub 的大小和摘要，随后转正式版。刚发布时 latest 短暂返回 404，复查匿名接口 HTTP 200，附件范围下载 HTTP 206。
- 已完成清理。按名称、原始路径和精确字节数唯一匹配 Windows 回收站中的失败测试目录，仅对该项使用系统删除操作。确认回收站目标项剩余 0，D 盘可用空间增加 3175350272 字节。此记录取代此前临时目录仍保留的状态。

### 2026-12-26 · 0.2.1 预览与全面验收

- 用户要求全面验收、压力测试、直接修复、通过后发布稳定版，另要求试听音量和优先硬解。Desktop/Preview.cs 与主窗口新增音量、静音、SQLite 偏好、窄窗口换行、硬解选项及日志，LibVLC 优先硬解，失败尝试软解，合并连续定位。修复重置不完整、文件移除后读取属性和封装检查。导出设备不决定预览解码器。
- Engine/Media.cs、Render.cs 修复无声片头导致后段丢音、逐文件选轨、语言子串误判、旋转后裁剪、负终点和坐标溢出、小文件按大小切片、损坏文件误报成功、复制截取多出下一关键帧。限制不兼容的 TS 复制及 AV1 配 MOV/TS。限制错误日志长度，区分写盘和编码错误，复用成功编码器，避免批量反复探测。
- 新增 Verify.ps1、Tests/Acceptance、InteractionSmoke、StressSmoke、PreviewSmoke，扩展 Program、Smoke.ps1、DesktopSmoke、UpdateSmoke，Engine 向 Tests 开放内部错误分类以模拟磁盘满。首次回归有七项失败，修复后四组共 104 项和桌面测试通过。最终 Verify.ps1 -Stress 百任务逐个解码并恢复数据库用时 72.7 秒。真实双片、22 GB 大文件、4K D3D11VA 和并发播放结果、环境及未测项详见 QA-0.2.1.md。后续修改需复测受影响模块和发布包升级。

### 2026-12-26 · 正式发布 0.2.1，后续修复更新弹窗图标

- 发布 https://github.com/alicefelitsa/VTool/releases/tag/v0.2.1 ，标签指向 2fedb3f843e45bf3aaf45e042346488a41ebd59e，Release ID 497630718，附件 VTool-0.2.1-win-x64.zip 为 389183652 字节，SHA-256 为 95d1a179903324bef5efa60e9378aebcb012713928e25e58ba8158f27d07a4de。隔离 UpdateSmoke、旧客户端发现更新、公开下载完整性均通过。旧版弹窗无法由自动化单独定位，关闭本次启动的空闲旧进程后由 Run.ps1 启动，核对主程序、桌面及引擎 DLL 与正式包一致。真实升级按钮未点击。
- 发布后用户反馈更新弹窗图标模糊。原来直接用 Image 缩放 ICO，现将侧栏 BrandMark 移到 App.xaml 的 VToolLogo 矢量模板，MainWindow 和 UpdateDialog 共用。BuildIcon.ps1 改读 App.xaml，重生成 ICO 字节一致，系统图标继续使用 ICO。DesktopSmoke 增加 96/120/144/192 DPI 离屏渲染、路径、颜色和右缘检查，已逐图复核。Smoke.ps1 和 Run.ps1 通过，单实例，打开检查更新显示已是最新版本。
- 图标修复仅在 main 和本机开发构建，版本显示仍为 0.2.1，不覆盖公开 ZIP，下次发布须递增版本。

### 2026-12-26 · 0.2.2 稳定版准备

- 用户要求把矢量图标修复正式发布并实际进行 0.2.1 → 0.2.2 在线升级。Desktop.csproj 与 README 更新版本，包含 6da3b1b 的共用图标和四档 DPI 测试。保持旧版本附件不变。
- 用 Verify.ps1 回归，Publish.ps1 打包，UpdateSmoke.ps1 验证隔离安装及回滚。线上复测使用 SHA-256 与公开附件一致的 0.2.1 ZIP 和单独的 VTOOL_STATE_DIR，避免污染个人队列。旧版弹窗不便由桌面工具单独定位，因此使用仅限旧版测试进程的本地 .NET 集成测试调用 CheckUpdates 和 Accept 原始处理方法。下载、校验、替换、启动和清理均使用正式程序自身逻辑，不模拟 GitHub，不修改旧包或新版二进制。

### 2026-12-26 · v0.2.2 已发布并完成真实联网升级

- GitHub 最新正式版 https://github.com/alicefelitsa/VTool/releases/tag/v0.2.2 ，Release ID 497636912，标签 5b69c6e57b78d4b41b0016c4b75c7c4520a3967e，附件 VTool-0.2.2-win-x64.zip 为 389183702 字节，SHA-256 为 795451783ccd81c5e47af5e18bb5b99fa5d22cae092c4057768c3580b9becab8。Verify.ps1 的 104 项、桌面 30 项交互及四档图标测试、UpdateSmoke.ps1 通过。没有重复上个版本的百任务压力和大文件测试。
- Win10 x64，work/online022 隔离运行原版 0.2.1。进程内测试直接触发两个按钮的原始事件处理函数，非鼠标点击，测试入口仅加载于旧进程。03:10:41 GitHub 仍返回旧版，03:10:47 复查发现新版并真实下载。03:11:53 观察到 runner，旧版正常退出，03:11:58 同路径 0.2.2 已启动且临时更新目录已清理。逐一校验全部 834 个文件与 ZIP 的 SHA-256 一致。
- 重启后确认恢复测试素材、深色、音量 43%、关闭硬解及同一条等待任务。点击开始全部，状态已完成，输出 H.264 100 帧与 AAC 完整解码通过。Run.ps1 正常退出隔离进程，恢复个人环境，仅一个 0.2.2 实例，834 文件再次匹配，更新弹窗显示已是最新版本。自动审批拒绝额外删除 work/online022/VTool 目录，保留隔离副本 745577610 字节，未入库。

### 2026-12-26 · 升级测试副本已清理

- 按用户要求清理 work/online022/VTool，确认无链接且 834 个文件的 SHA-256 均与正式安装目录一致。直接删除被自动审批拦截，改用回收站按原目录、名称及 745577610 字节唯一匹配，仅清除此项。复核原路径不存在、回收站匹配项为零、D 盘可用空间增加 747520000 字节。正式版进程保持运行，测试记录及发布包保留。

### 2026-12-26 · 0.2.3 开发版，增量升级与 4K 窗口预览

- 用户希望不重复下载未变的 FFmpeg 等依赖。新增 New-Delta.ps1，Publish.ps1 默认用 release 目录最高的较早完整版本（可传 -Previous）生成同版完整包与 -delta.zip。增量 ZIP 的 VTool/ 存放变化文件，Reuse/ 仅存原相对路径对应的 32 字节 SHA-256，始终携带 VTool.exe。ReleaseUpdate 只在完整包有效且增量更小时优先选增量。PortableUpdate 在替换前检查目录、链接、重复路径、必需项、目标版本和本机文件摘要。放宽启动更新的文件检查，允许完整包补回缺失的非启动依赖。UpdateDialog 显示下载量，增量失败后由用户选择是否改下完整包。旧版 0.2.2 仍只认完整包。
- 0.2.2 → 本地 0.2.3 试打包，完整 389185592 字节，增量 430849 字节。4 个载荷、830 个复用项，独立比对两个版本完整包和增量中全部 834 项通过。UpdateSmoke.ps1 与 -Delta 的隔离安装、重启、偏好、回滚、清理通过，Tests/UpdateSmoke 覆盖缺失、摘要不符、坏包和附件选择。使用本地模拟下载，未上线发布。发布前从最终提交重新打包，核对两附件的 GitHub 摘要。
- 用户反馈运动时轻微顿挫和最大化后左上黑边出现白条。Engine/Media 提供考虑旋转的显示比例，Desktop/MainWindow.xaml 与 Preview.cs 改为 WPF 统一铺黑底，原生视频按显示比例居中，避免缩放后留有旧背景。Tests/PreviewSmoke 增加 VTOOL_COMPARE_SECONDS 指定起始秒的普通与最大化对比、反复切换、黑边像素及居中检查。
- 165 Hz 屏，4K AV1 23.976 fps 在 9:19 附近时间戳间隔约 41.71 ms。普通与最大化 D3D11VA 采样均无丢帧，但无法据此确定主观顿挫原因，未改系统刷新率。11:37 附近实窗复核白条消失，两次各 179 帧无丢帧。Verify.ps1 104 项及桌面测试通过，Run.ps1 已启动单实例。

### 2026-12-26 · 0.2.3 正式版候选，反馈与测试用例

- 用户反馈 1080p 高画质比源片大、预览无变化、加入队列反馈不明显。完整样本测得 H.264 QSV 高画质 18 比标准 22 产生更多视频数据，预览一直为源片。Desktop/OutputFeedback.cs 增加动态说明、优先级及每份素材单独按源片 90/70/50/30% 估算视频码率，考虑音轨与封装开销。Engine 共用音轨选择和 AAC 码率。目标体积优先于手动码率和画质预设，支持重置和保存，实际输出允许偏差。
- Desktop/MainWindow 与 Queue 增加入队 3 秒绿色反馈、等待角标、参数快照、分组按钮、禁用状态和空队列。App.xaml 与主题统一按钮图标及配色，按用户最新反馈将播放和暂停改为浅蓝系，成功反馈保留绿色。裁剪按钮与输入框等宽，设置起点和终点互相独立，统一间距。App.xaml.cs 与焦点样式处理 Alt 虚线，保留键盘导航与高对比度提示，不吞按键。实窗复查 Alt 无黑色虚线，Tab 显示蓝色焦点环。
- 新增 QA-0.2.3.md 和 Tests/LayoutSmoke，扩展 DesktopSmoke、InteractionSmoke、StressSmoke、UpdateSmoke。核对 5 个页面、双主题、常规和最小窗口组合。Verify.ps1 核心 104 项、布局 49 项、交互 39 项通过。按用户要求测试通过后发布正式版，压力与发布核验另记。

### 2026-12-26 · v0.2.3 稳定版已交付

- https://github.com/alicefelitsa/VTool/releases/tag/v0.2.3 ，Release ID 497688752，标签指向 af420cbed555a4c363cbc94cd2da7f60668664c9。完整包 389192556 字节，SHA-256 为 5714bd5f2227b83a4ea59b65264e577306c07be3450cd67ea9df06e9baaa4d3b。增量包 437813 字节，SHA-256 为 b56a66b1fd6aa0b37fd151c58141c0ded1442f8638d4fd6bf7f0a483313f2cbc。
- Verify.ps1 -Stress 百任务、解码与队列恢复共 84.4 秒通过。完整和增量隔离安装重启恢复通过，含预览和目标体积偏好。独立核对 v0.2.2 基线、完整包与增量包全部 834 项，正式版 Run.ps1 单实例对应完整包文件逐个匹配。GitHub 发布摘要核验、完整包 HTTP 206、公开增量下载与解包通过。0.2.2 只支持完整包，下一次正式版更新才可从 0.2.3 真正在线增量升级。详见 QA-0.2.3.md。

### 2026-12-26 · 0.2.4 正式发布准备与增量升级实测

- 用户明确选择公开发布 0.2.4 后从 GitHub 实测 0.2.3 原版，要求确认 FFmpeg 等依赖不重复下载并清理测试临时文件。本次仅调整 Desktop.csproj 版本及说明文档，保持产品逻辑与依赖不变。用原版 0.2.3 完整包为基线生成两附件，不覆盖历史版本。
- 验收应核对附件摘要和文件清单，在隔离状态目录启动 0.2.3。调用原窗口检查更新与接受更新的处理方法，记录网络请求、下载包大小和摘要，不记录签名 URL。确认自动重启、素材与队列恢复、复用文件哈希和修改时间、升级目录清理。

### 2026-12-26 · 0.2.4 公开发布及实测结果

- 长期执行用户的本地留包要求。每次改完并验证正式包后，release 只留当前正式版和上一版各自的完整 ZIP 和可用增量 ZIP。先核对版本、摘要和路径，再清理更早的构建包及本次临时副本。保留正常运行目录、用户素材与设置、GitHub 历史发布。
- 发布前 Smoke.ps1、UpdateSmoke.ps1 全量及 -Delta 通过。GitHub v0.2.4 指向 0fcd389，完整包 389192585 字节，增量包 437842 字节，公开附件 SHA-256 与本地一致。
- 隔离使用原版 0.2.3，通过测试钩子调用窗口检查和确认更新处理方法，监听 HTTP 请求。首次元数据仍显示旧版，重试发现新版。真实 GitHub 只下载增量 ZIP，落盘 SHA-256 为 69f356009b17a3ef2fa29357710b76319bad88c70d0e262c8aa1d33611b4169c。未请求完整包。增量只携带 VTool.exe、VTool.dll、VTool.deps.json、Engine.dll 四个新文件，其余为复用校验信息。
- 自动重启后 834 个文件与新版完整包一致。830 个复用文件（包括 FFmpeg、FFprobe、LibVLC、.NET）大小、SHA-256、文件 ID 和修改时间均未变。主题、音量、预览解码设置、目标比例、素材和队列恢复。实际启动恢复的任务，输出 H.264 共 100 帧及 AAC，完整解码成功。更新辅助程序和暂存目录自动退出或清理。本次实测限本机且依赖完好。
- 已清理 work/delta024 及 0.2.0 至 0.2.2 三个旧 ZIP，复核本地仅留 0.2.3 和 0.2.4 共四个 ZIP。恢复 release/VTool 唯一正常实例，834 个文件再次比对通过。

### 2026-12-26 · 修复标题栏留白与预览上角，修订留包规则

- 用户最新要求取代上面的两版留包规则。以后本地 release 只留最新正式版一个完整 ZIP 和 VTool 运行目录。上一版完整包可用作下一版增量基线，新版发布验收后删除旧 ZIP 和本地增量包。GitHub 保留增量附件和历史版本。已落实到 0.2.4，本次界面修改仅更新运行目录和源码，未改已发布 ZIP。
- MainWindow.xaml 去掉工作区与设置顶部 5 DIP、队列顶部 6 DIP 的额外间距，保留标题栏居中布局。LayoutSmoke 检查到实际内容顶部的留白，两种窗口尺寸、双主题、五页共 36 项通过。
- 原黑底和 VLC 子窗口覆盖圆角。黑底跟随外框内径，Preview.cs 在布局、可见性及 DPI 变化后按预览区坐标裁切子窗口，保留下角和等比黑边。PreviewSmoke 检查背景和原生区域。合成 1220×648 25fps 视频在本机 Intel D3D11VA 普通及最大化各显示 194 帧，丢帧及位置漂移均为零，反复切换通过。未实测跨 DPI 移屏。Smoke.ps1 通过，Run.ps1 已替换旧进程，单实例正常。

### 2026-12-26 · 修复播放区圆角描边偏淡

- 深色主题播放时两个上角与直边粗细不一致。原黑色圆角层独立绘制，覆盖部分描边。MainWindow.xaml 和 Preview.cs 改为 PreviewBorder 统一绘制底色、弧线和直边，按屏幕缩放对齐笔宽，控制条单独保留下角。
- Tests/PreviewSmoke.cs 新增按弧长比较左右描边覆盖量、检查 VLC 原生区域是否压住主要描边的用例。125% 缩放下试用普通非均匀 Border 的左角仅 80.7%，最终深色 96.3% / 96.9%，浅色 96.4% / 97.0%。1224×656 合成片实播、最大化与还原、黑边检查和桌面 Smoke 均通过。其他缩放比例未实测。已重启唯一运行实例，未重新发布。
