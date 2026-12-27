# ApoSwitch 开发说明

[返回产品首页](README.md) · [English](DEVELOPMENT.en.md)

## 构建与交付

需要 Windows 和 .NET 10 SDK，无第三方 NuGet 依赖。普通构建使用仓库中已有的 ICO，不需要图形工具。在仓库根目录运行：

```powershell
.\build.ps1 -RunChecks
# 同时构建独立设备调试工具：
.\build.ps1 -IncludeDeviceDebug -OutputDirectory .\artifacts-debug -RunChecks
# 下载并核验可选官方运行时安装器，不执行安装：
.\build.ps1 -IncludeRuntime -OutputDirectory .\artifacts-with-runtime
```

输出目录必须为空或尚未创建，默认使用 `artifacts`。目录用途如下：

| 目录 | 内容 |
| --- | --- |
| `app` | 正式单文件 `ApoSwitch.exe` |
| `docs` | 中英文产品与开发说明、MIT 许可证、展示素材 |
| `device-debug` | 可选的正式 EXE、调试托盘和状态模拟器 |
| `runtime` | 可选的微软运行时安装器和 `verification.json` |

发布目标为 Windows x64，使用框架依赖单文件：`SelfContained=false`、`PublishSingleFile=true`，关闭 ReadyToRun、裁剪和调试符号。项目代码、核心库与图标合并到 EXE，WinForms 与框架资源由共享的 .NET 10 Windows Desktop Runtime x64 提供。SDK 可能需要还原微软构建包。

`tools/Get-Runtime.ps1` 当前固定获取官方 10.0.12 x64 桌面运行时安装器，通过微软发布元数据中的 SHA512 和 Authenticode 微软签名检查后，记录核验信息。清单和下载请求分别设置 30 秒、300 秒超时，下载到唯一临时文件，验证通过后才改为正式文件名；中断会清理临时文件，有效缓存可复用，损坏缓存会重新下载。脚本不安装运行时；安装器版本不代表必须锁定到同一个运行时补丁版本。

对外发布时，主 EXE、可选运行时、调试工具分别作为下载项。产品下载入口使用仓库的最新 Release 链接，不绑定版本号或本机打包目录。文档由构建脚本复制到 `docs`，保持中英文互链和图标引用可用；源码、工具与构建命令的使用以[仓库](https://github.com/hakanasora/ApoSwitch)为准。

## 配置发现与写入

自动定位读取 `HKLM\SOFTWARE\EqualizerAPO`：先检查 64 位、32 位视图中的 `ConfigPath`；都没有明确配置时，再考虑 `InstallPath\config`，最后尝试系统 Program Files 下的默认目录。明确路径缺失或不可读时显示错误，不静默改用其他配置。

设置中的非空 `ConfigFilePath` 优先于自动定位。手选文件先读取成功，再保存设置并切换监听；取消、读取失败或保存失败保留原选择。失效的手选路径持续报错，直到用户重新选择或恢复自动定位。选择路径不修改 APO 注册表、配置内容或启用状态。

自动模式在打开菜单、应用配置和定时刷新时重新定位。文件监听随主文件更换，外部保存使用 180 ms 防抖，并以 5 秒定时读取补充刷新。

每次刷新仍读取主文件并检查读取错误；字节完全一致时复用解析结果，不仅凭时间戳或文件长度判断。监听器发生错误后，在下一次刷新重建，不在文件回调线程中替换它。

候选只解析主文件直接包含的 `Include:` 和已注释的 Include，不读取嵌套内容、不扫描文件夹。相同目标路径合并为一个候选，顺序取首次出现位置。应用时启用所选目标的一条 Include，禁用其余候选行；其他文字、指令、编码及换行保留。

写入前检查目标文件存在；同目录临时文件写入并刷新后，核对主文件没有被其他程序修改，再以 `File.Replace` 替换并保留 `.aposwitch.bak` 备份。若内容不变则不写入；资源内容和实际音效不由该检查验证。

## 用户设置与托盘行为

设置保存到 `%LOCALAPPDATA%\ApoSwitch\settings.json`。`CyclePresetIds` 持久保存循环成员，`ConfigFilePath` 缺失或为空表示自动定位；旧设置继续兼容。修改循环成员保留路径设置。

载入时规整空集合、空成员和重复成员；已保存的手选路径必须是绝对路径。损坏或不可读设置会明确报错，禁止猜测配置位置并自动覆盖原文件；修复文件或解除占用后会重试读取。明确手选主文件也可重新保存设置。保存使用唯一同目录临时文件，刷新后原子替换，同一设置存储对象串行提交写入。

循环顺序取主文件候选顺序，不取用户勾选顺序。当前不在循环中时从首项开始；空循环不操作；单成员已独占启用时不会重复写入。首次循环初始化规则由 `UserSettings.Initial` 定义，其中保留历史配置名称兼容逻辑；后续新增候选默认不加入循环。启动只读取当前配置。

左键单击等待系统双击间隔后打开菜单，右键立即打开，双击执行循环；循环子菜单支持连续勾选。原生菜单和动态图标响应系统主题与缩放变化。

自启动写入当前用户的 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\ApoSwitch`，默认关闭。正式和调试托盘都将启动项指向所在目录的 `ApoSwitch.exe`，因此需保留该文件名，移动后重新设置启动项。

## 真实设备与独立调试工具

真实设备源跟随 Core Audio 默认多媒体播放设备，通过设备通知、5 秒轮询、菜单打开和应用前查询刷新。检测 APO 设备效果注册信息，覆盖 LFX/GFX、SFX/MFX、SFX/EFX；不据此保证实际音频处理链生效，独占播放或关闭音效也不等于未安装 APO。

已安装 APO 的设备上，程序支持切换共享模式默认采样率：当前格式按 `PKEY_AudioEngine_DeviceFormat` → `PKEY_AudioEngine_OEMFormat` → `IAudioClient::GetMixFormat` 顺序读取；设备能力通过后台线程调用独占模式 `IAudioClient::IsFormatSupported` 探测（`ppClosestMatch` 传 `NULL`），区分 `wBitsPerSample` 与 `wValidBitsPerSample`，按每个采样率保留最高有效位深并按端点与声道布局缓存，避免打开菜单阻塞或独占占用时误清缓存。`OnPropertyValueChanged` 仅响应当前端点的名称、格式及 APO 槽位变更。切换通过 `IPolicyConfig::SetDeviceFormat` 执行，点击当前激活格式视为无操作，并在设备于菜单打开期间变更或声道布局不兼容时拒绝误写。未安装 APO 或设备不可用时，采样率分组随之禁用。

正式入口只引用核心库，无模拟模块依赖、模拟参数或命名管道服务端入口。独立调试托盘链接共用 UI 源码并注入 `IDeviceStateSource`，共用配置读写与循环逻辑。两种托盘共用单实例锁。

使用调试工具时：

1. 退出正式托盘，运行 `ApoSwitch.DeviceSimulator.exe`。
2. 点击 **启动调试托盘 → 连接**，启动并连接同目录的 `ApoSwitch.Debug.exe`。
3. 选择已安装 APO、未安装 APO、没有播放设备或检测失败，也可在已安装状态下选择模拟当前采样率或恢复真实检测。

模拟通道为仅限当前用户的本地命名管道。模拟状态只存在内存，断开或重启恢复真实检测。调试工具需要共享桌面运行时，自启动仍指向正式程序。

协议行长度上限为 4096 字符，不计 CRLF；读取时限制缓冲，非法 JSON 明确拒绝，超长帧断开后可重新连接。调试监听失败通过设备错误详情显示；关闭时取消等待，UI 不阻塞，异步释放支持等待管道完全退出。

**只模拟设备状态；调试托盘中的配置切换仍会真实修改当前选定主文件。**

## 检查

`-RunChecks` 运行配置、循环、路径、菜单和模拟设备协议检查、正式发布隔离检查，以及运行时下载脚本的离线回归。普通检查只操作临时配置，不依赖本机是否有可用播放设备；下载回归模拟网络与签名结果，不下载安装器。

检查按领域拆分为 partial 文件，共用一个无第三方测试框架的入口。以下可选检查需要 Windows 桌面会话，在仓库根目录执行；托盘和模拟器检查会短暂创建 UI，但只操作隔离配置和内存设备状态：

```powershell
dotnet run --project tests/ApoSwitch.Checks -c Release -- --device-check
dotnet run --project tests/ApoSwitch.Checks -c Release -- --tray-check
dotnet run --project tests/ApoSwitch.Checks -c Release -- --simulator-check
```

`--device-check` 只读查询真实 Core Audio（含当前格式与后台采样率探测结果）；`--tray-check` 覆盖双击循环、采样率切换及菜单打开期间切换设备的防串写保护；`--core-checks`、`--menu-checks`、`--debug-checks` 可单独运行逻辑组。实际音频服务重启和听感仍需真实环境验收，普通查询成功不能证明这些故障恢复场景已验证。

`-LiveConfigChecks` 会短暂切换真实 APO 配置并恢复原始字节，仅在明确需要时使用。日常文档检查不应运行它。

发布隔离检查需要单文件输出及打包前程序集目录，入口为 `ApoSwitch.Checks` 的 `--verify-release <app目录> <打包前程序集目录>`。检查正式目录只含一个不超过 2 MB 的 EXE、框架依赖要求，以及正式程序集没有模拟依赖或管道服务端入口。

维护文档时同步中英文内容。修改构建文档复制清单后检查输出文件、图片和相对链接；仓库源码与工具链接应指向 GitHub，以便随包开发说明也能使用。

## 图标与参考

`assets/ApoSwitch.svg` 是矢量母版，使用路径、平滑渐变和阴影，无嵌入位图、纹理噪声或字体依赖。ICO 的 16、20、24、32、40、48、64、96、128、256 px 帧分别从母版渲染并以无损 PNG 封装，嵌入应用；另生成 512 和 1024 px 展示图。

普通构建不重新生成图标。需要更新素材时，在仓库根目录安装 Node.js 和 sharp 后运行：

```powershell
npm install --no-save sharp
node tools/render-icon.cjs
```

动态图标使用系统 Segoe UI / Segoe Fluent Icons，不分发字体。未安装 APO 使用 Blocked（E733）与 EQ 角标，其他错误使用 WarningSolid（F736）。

- [Equalizer APO 设备检测源码](https://github.com/mirror/equalizerapo/blob/master/DeviceAPOInfo.cpp)
- [Equalizer APO 配置参考](https://sourceforge.net/p/equalizerapo/wiki/Configuration%20reference/)
- [微软 .NET 10 下载](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)
- [MIT 许可证](LICENSE)
