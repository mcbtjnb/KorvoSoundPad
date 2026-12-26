# Korvo SoundPad
可以将预设音效或本机程序的声音投放到虚拟麦克风中  

***事先说明***  
直白的讲，这玩意全都是AI写的。  
我只是一开始没想到Github上有现成的可以拿来用所以弄出来了这个东西。这个程序并不是完美的，甚至可能很垃圾，但也随便了。  
但是至少还是那么点用的，因为可以连接乐鑫官方的ESP32-S31开发板（https://docs.espressif.com/projects/esp-dev-kits/zh_CN/latest/esp32s31/esp32-s31-korvo-1/user_guide.html#esp32-s31-korvo-1-v1-1）或者你自己制作的带触摸屏的板子（改一改就可以用，大概吧）。如果你没有两个或者更多电脑屏幕的话，可以连接你开发完以后用不到的开发板来当一个控制板来播放音效，非常方便，用手指头戳一下就可以播放而不是按Alt+Tab换到这个音效软件再找你想要的音效。当然不需要开发板也可以正常使用，没什么区别。  
 以及这可以将电脑上的其他软件的（不要选择你那个正在使用的聊天软件）音频也弄到虚拟麦克风里，这样可以放点歌啥的。  
 介绍一下一些牛马：  
 *KIMI K3.1Pro*  
 *Deepseek V4.1 Flash*  
 *Claude Opus 5.5*  
 一些软件内截图：  
 <img width="1226" height="853" alt="屏幕截图 2026-12-26 173944" src="https://github.com/user-attachments/assets/e7c73e35-13bd-4022-b2c7-41384e9038f1" />
<img width="1226" height="853" alt="屏幕截图 2026-12-26 173936" src="https://github.com/user-attachments/assets/e6ddcdcf-30ca-430d-a72d-41b6be51fe89" />  

 好了我就先讲这些，毕竟我不是讲解师。我也会抽空维护这个软件，比如内存占用更少、可以在里面简单的编辑音频之类的。如果你有什么好的想法当然可以联系我。  
 就这样，拜拜。
 
 _以下内容由Kimi K3.1Pro编写，应该没什么大问题_

**当前发布版本：1.1.0**。本版包含应用图标与桌面快捷方式支持、串口协议加固、媒体与方案包资源限制、原生捕获生命周期修复，以及安装目录原生库部署；配置文件格式版本仍为 1。

5×3 音效键盘。Windows 程序负责音频文件、真实麦克风混音、本地监听和虚拟麦克风输出，也可以把电脑上指定应用的播放声音混入虚拟麦克风；ESP32-S31-Korvo-1 开发板只负责触摸、翻页和状态显示，**是可选的**：不接开发板，直接在窗口里点按键也能播放，规则和触摸一样。

目标语音软件为 Minecraft Simple Voice Chat，也可用于其他允许选择录音设备的软件。

## 音频链路

```text
电脑真实麦克风 ───────────────┐
                              ├─ Windows 混音 → CABLE Input → CABLE Output → 游戏麦克风
开发板触摸事件 → USB/UART ────┤                （播放设备）  （录音设备）
        （可选）              │
导入的音频 → Windows 播放引擎 ─┘

混音也可按开关送到电脑耳机/扬声器，用于本地监听。
```

- **CABLE Input** 是播放设备，在 Korvo SoundPad 中选择。
- **CABLE Output** 是录音设备，在 Minecraft Simple Voice Chat 中选择。
- 开发板扬声器、开发板麦克风和无线连接不参与当前版本。
- 程序退出或音频引擎停止后，虚拟麦克风不再转发真实人声。这是预期行为，游戏内会有相应提示或静音。
- **后台麦克风状态**：只要音频引擎在运行，程序就会持续采集所选真实麦克风并送入混音，无论窗口最小化、隐藏到系统托盘、切到其他页签，还是以 `--background` 后台启动（例如开启“开机启动”后写入的启动项就是 `"KorvoSoundPad.exe" --background`，不显示主窗口）。完成过首次设备配置后，只要配置里已有“游戏用虚拟麦克风”（`VirtualDeviceId`），程序每次启动都会自动启动音频引擎，因此后台/托盘运行时麦克风往往正在被采集和转发。
- 关闭窗口默认只是隐藏到托盘，**不会**停止麦克风采集；“停止所有音效”和锁定同样不会停掉真实麦克风转发。“麦克风静音”只把输出到虚拟声卡的麦克风增益置零并清空缓冲，录音设备仍被程序占用（Windows 的麦克风使用中提示不会消失），取消静音后立即恢复转发。
- 后台想知道麦克风是否被程序占用，看 Windows 任务栏/隐私设置的“正在使用麦克风”指示，或托盘右键“显示主窗口”查看音频引擎状态。要彻底释放麦克风，停止音频引擎，或在托盘图标右键菜单选“退出”（关闭主窗口当且仅当 `CloseToTray` 关闭时才会退出程序）。

## 硬件

- Windows 11 64 位电脑。
- VB-CABLE 等兼容虚拟音频驱动，单独安装：https://vb-audio.com/Cable/ 。
- 可选：ESP32-S31-Korvo-1 开发板和一根支持数据传输的 USB Type-C 线。

开发板规格（接开发板时才需要）：

- ESP32-S31-Korvo-1 V1.1。
- 模组 ESP32-S31-WROOM-3：16 MB SPI flash、16 MB 片内 PSRAM。
- ESP32-S3-LCD-EV-Board-SUB3，4.3 英寸、800×480 触摸屏。

连接开发板标有 **UART** 的 Type-C 口。**Power 口只能供电，不能传输按键数据。**

官方硬件资料：

- https://docs.espressif.com/projects/esp-dev-kits/zh_CN/latest/esp32s31/esp32-s31-korvo-1/user_guide.html
- https://docs.espressif.com/projects/esp-dev-kits/zh_CN/latest/esp32s3/esp32-s3-lcd-ev-board/user_guide.html

## Windows 程序

### 开发环境

- .NET SDK 8.0。
- 可选：Visual Studio 2022，用于图形化调试。
- 可选：Inno Setup 6，用于生成安装包。

在 `windows` 目录构建：

```powershell
dotnet restore KorvoSoundPad.sln
dotnet build KorvoSoundPad.sln -c Release
```

生成自包含安装包（生成安装包需要 .NET SDK 8.0 和 Inno Setup 6，仅开发主程序时 Inno Setup 可选）：

```powershell
cd installer
.\build-installer.ps1
```

安装包位于 `installer/output/KorvoSoundPad-Setup-1.1.0.exe`。安装器提供安装目录选择页，并可通过“创建桌面快捷方式”附加任务创建带程序图标的桌面入口。发布版本自带 .NET 运行时，目标电脑不需要另装 .NET。

**原生库部署方式**：发布采用 win-x64 自包含单文件托管 EXE，同时设置 `IncludeNativeLibrariesForSelfExtract=false`，把原生 WPF 运行库直接作为独立 DLL 放到安装目录，与 `KorvoSoundPad.exe` 并排加载，而不是启动时自解压到 `%TEMP%\.net\...` 缓存目录。这样避免可预测临时提取目录被其他进程预占或篡改的风险，但 `KorvoSoundPad.exe` 必须和这些 DLL 一起保留在安装目录里，不能只拷走单个 EXE。当前随包部署的原生 DLL 为：

- `wpfgfx_cor3.dll`
- `PresentationNative_cor3.dll`
- `PenImc_cor3.dll`
- `D3DCompiler_47_cor3.dll`
- `vcruntime140_cor3.dll`

`KorvoSoundPad.iss` 的 `[Files]` 显式包含 `output\publish\*.dll`（其余文件另列一条通配规则，避免重复打包），卸载时随程序目录一并清理。安装配置 `PrivilegesRequired=lowest`，默认装到 `{localappdata}\Programs\KorvoSoundPad`（当前用户目录）。完成页“启动 Korvo SoundPad”的 `[Run]` 条目带有 `postinstall runasoriginaluser`：即使安装过程被手动提权，安装后自动启动的程序也回到原始用户上下文运行，不会带着管理员令牌跑日常麦克风/串口逻辑（静默安装由 `skipifsilent` 跳过）。

构建脚本在调用 Inno Setup 前会先清空 `installer/output/publish`，避免旧单文件自解压残留混入安装包；编译后检查 `KorvoSoundPad.exe` 与并排 DLL 是否齐全，并在输出目录生成 `KorvoSoundPad-Setup-1.1.0.exe.sha256`（ASCII 编码，格式为 `<64位小写hex>  <文件名>`，与 `sha256sum -c` 兼容）。构建脚本还会用 `Get-AuthenticodeSignature` 检查签名状态并如实输出结果。

**代码签名现状与哈希验证**：安装包当前**未做代码签名**，构建脚本对此输出明确警告，Windows SmartScreen 可能提示确认；不要把它当作已签名软件分发。`.sha256` 只能证明文件与哈希值一致，不能单独证明发布者身份——如果安装包和 `.sha256` 从同一个不可信渠道下载，两者可能同时被替换。请通过独立可信渠道核对哈希，或在未来提供代码签名证书后以有效 Authenticode 签名（`Get-AuthenticodeSignature` 状态为 `Valid`）为准。安装后的本地校验方法：

```powershell
cd installer\output   # 或把 .exe 与 .sha256 放在一起后的所在目录
Get-FileHash .\KorvoSoundPad-Setup-1.1.0.exe -Algorithm SHA256
Get-Content .\KorvoSoundPad-Setup-1.1.0.exe.sha256
# 命令行工具等价校验：certutil -hashfile .\KorvoSoundPad-Setup-1.1.0.exe SHA256
# 签名状态检查：Get-AuthenticodeSignature .\KorvoSoundPad-Setup-1.1.0.exe
```

`Get-FileHash` 显示的哈希应与 `.sha256` 文件中的十六进制串一致（大小写不敏感）。源码包外的 `run-installer.cmd` 直接运行同目录下的安装包（命令为 `"%~dp0KorvoSoundPad-Setup-1.1.0.exe" %*`），等待安装结束并透传其退出码（`exit /b %ERRORLEVEL%`）；它已不再像旧版那样把 `TEMP`/`TMP` 改道到项目内固定的共享 `work\.tmp\setup-temp` 目录，而是让安装器使用当前用户默认的私有临时目录。注意它查找的是与 cmd 同目录的根目录 `KorvoSoundPad-Setup-1.1.0.exe`：每次重新构建后若要把新版作为分发入口，需要把 `installer/output` 下新生成的 `.exe`（以及对应的 `.sha256`）同步替换到根目录，否则双击 `run-installer.cmd` 运行的仍是旧的安装包。

### 首次设置

程序第一次启动会停在“帮助”页。帮助页里的向导固定为 **5 步**：前三步的状态由程序自动检测（完成显示完成、未完成显示待处理），第 4 步状态固定为“程序看不到游戏里的设置”，第 5 步固定为“等你试完”，第 4、5 步需要你自己确认，程序不会自动把它们判为已完成：

1. **装好虚拟声卡**：安装虚拟音频驱动（帮助页按钮可打开 VB-CABLE 下载页），并按驱动说明重启或重新插拔音频设备。
2. **让程序把声音送到虚拟声卡**：打开“设备”页，“游戏用虚拟麦克风”选择 **CABLE Input**，“真实麦克风”选择实际麦克风或保留系统默认，“本地监听输出”选择耳机或扬声器，再点击“应用设备并重启音频”。如果出现杂音或采样率异常，在 Windows 声音设置中将 CABLE Input 和 CABLE Output 都设为双声道、48000 Hz。
3. **启动音频引擎**：在帮助页点“启动音频引擎”，或在“音效控制台”启动音频引擎；引擎运行时状态才会显示完成。
4. **在游戏里选录音设备**：在 Minecraft Simple Voice Chat 的语音设置中，将录音/捕获设备设为 **CABLE Output**（不是 CABLE Input）。如果模组使用 Windows 默认输入，则在 Windows 声音设置中把 CABLE Output 设为默认录音设备。
5. **试一下**：进入世界或回到音效控制台，分别测试真实人声、A 测试音和二者同时播放，自己试听并确认游戏里队友能收到。

如果模组启用了“按键说话”（PTT），播放音效时仍需同时按住游戏内说话键；音效键盘不会替你按游戏按键。音效控制台顶部也会在音频引擎没运行时提示。

建议先使用耳机，避免本地监听声音被真实麦克风再次采集。

**要接开发板时**（可选）：烧录固件、连接 UART 口，在“设备”页勾上“连接开发板”。串口下拉框默认是“自动搜索”，**建议手动选开发板对应的固定 COM 端口**（如 `COM5`）后点“立即重连”，理由见下文[串口与固定端口建议](#串口与固定端口建议)。没勾“连接开发板”时程序不枚举也不打开串口，也不会因为找不到开发板而报错。

### 界面与外观

程序有八个页签：音频分享控制台、音效控制台、按键与方案、设备、帮助、程序设置、运行日志、关于。

- 外观有浅色和深色两套，默认跟随 Windows 的设置；也可以在“程序设置 → 外观”里固定一种，切换立即生效，不用重启。
- 红色只用来表示状态和警示（比如“停止所有音效”、运行状态灯、当前页签）。
- 界面字体不自带，完全跟随系统设置。
- 关闭窗口时默认最小化到托盘，可在“程序设置”里改。
- 发生错误时，窗口顶部会显示红色提示条，可以直接“查看日志”或“关闭”；错误同时写入运行日志。

### 音效控制台与监听

- “麦克风静音”只控制麦克风混音，不停止按钮音效。
- “在电脑端监听音效”和“在电脑端听到自己的麦克风”独立开关。
- 自己麦克风的本地监听默认关闭，防止回声和持续自我监听。
- 音效控制台“音频引擎”卡片里的“停止所有音效”停止所有按键音效，但不会停止真实麦克风转发，也不会停止应用音频分享。
- 任意一端锁定后，所有音效停止，开发板按键与 Windows 测试触发均被锁定。
- USB 断开或串口心跳超时后，所有音效停止，避免“按住循环”在拔线后持续播放；真实麦克风转发不受影响。
- 配置和导入的媒体默认保存在当前用户的 Roaming AppData（`%APPDATA%\KorvoSoundPad`），写入不需要管理员权限。**运行日志只保存在内存中**，最多保留最近 500 条，程序退出即清空，不落盘为日志文件（旧版文档写“日志都保存在用户目录”不准确）。设置环境变量 `KORVOSOUNDPAD_DATA_DIR` 可以换一个数据目录（便携使用）；命令行加 `--instance=名字` 可以另开一个互不干扰的副本，其配置和媒体保存在数据目录的 `Instances` 子目录中。默认实例仍使用原目录。

### 音频分享控制台

“音频分享控制台”位于“音效控制台”前一个页签，用来把电脑上指定应用的播放声音混入虚拟麦克风。

- 进入页面会读取当前有音频会话的应用；也可以点“刷新列表”。勾选一个或多个应用，再点“开始分享”。开始分享前要先启动音频引擎。
- 分享使用 Windows 的进程回环捕获，会包含所选应用及其子进程的渲染声音。目标应用可以先开始分享、再开始播放声音。
- 右侧控制栏里的“分享音频”是独立音量。分享音频和真实麦克风、按键音效混合后送到虚拟麦克风，不受“麦克风静音”和“停止所有音效”影响。
- 打开“在电脑端监听音效”时，分享音频也会送到本地监听；不需要监听时关掉该选项，避免本地听到重复声音。
- 分享期间应用勾选和刷新会暂时禁用，点“停止分享”后才能更改选择。目标应用退出或停止音频引擎时，对应的分享会自动停止。
- 进程回环捕获对 Windows 返回的单个音频包字节数设有上限（`MaxPacketBytes = 48000 × 4 × 2 = 384000` 字节），超出部分不会用于分配无界缓冲区。

### 安全资源上限

以下上限在代码中以常量固定，导入或收到超限内容时会拒绝、截断或丢弃，防止超大文件、压缩炸弹、畸形 JSON 或过量事件拖垮内存与 UI：

- **音频解码与缓存**（`Services/PcmAudio.cs`）：
  - 单个源音频文件大小须为 1 字节至 512 MiB（`512×1024×1024` 字节，`PcmSoundLoader.MaxInputBytes`）；解码后最长 10 分钟（600 秒，48 kHz 立体声），超限抛错拒绝。`ImportMediaAsync` 复制媒体到 `Media` 目录时也按这同一个 512 MiB 上限边复制边累计（先查源文件长度，再逐块检查剩余额度、用减法避免溢出，图片导入也受此复制上限约束并另有 32 MiB/像素校验）；超限或复制/读写失败会删除本次目标残留文件再抛异常，不会留下半拷或超限文件。
  - 同时进行的解码最多 2 个（`MaxConcurrentDecodes = 2`）。
  - 解码后的 PCM 使用内存 LRU 缓存，总缓存上限 512 MiB（`MaxCacheBytes`），按缓存字节数淘汰最久未使用的条目；解码失败的负缓存最多 128 条、有效期 30 秒，避免重复失败音频在短时间内反复触发解码。
- **图片加载与图标转换**（`Services/ImageConverter.cs`）：
  - 图片文件最大 32 MiB，先读文件头校验尺寸再按缩略图解码：源图宽、高各不超过 16384 像素，且总像素数不超过 5000 万，防止解压炸弹式的超大位图占满内存。
  - 缩略图最长边按不超过 256 像素（`ThumbnailDecodeSize`）解码，再渲染缩放到 48×48 RGB565（原始像素 4,608 字节，Base64 后约 6 KB）下发给开发板，单条 `key` JSON 远低于 16 KiB 串口行上限。
- **`.kspack` 方案包导入**（`Services/ProfilePackageService.cs`）：
  - 拒绝重复规范化路径（把 `\` 统一为 `/` 后重名即拒绝）；`profile.json` 最大 4 MiB，同时检查 ZIP 声明长度和实际读取字节数，防止声明伪造。
  - `media/` 下媒体条目总数最多 512 个。只处理按钮实际引用、位于 `media/` 前缀内且不包含 `..` 的媒体路径；扩展名白名单仅音频 `.wav/.mp3/.flac/.ogg/.aac/.m4a/.wma/.aif/.aiff` 与图片 `.png/.jpg/.jpeg/.bmp/.gif`。
  - 单个被引用媒体最大 128 MiB，被引用媒体解压总大小最大 512 MiB；声明长度和解压写入字节数双重检查（边写边查，超限立即中止，不依赖 ZIP 头部数值），并采用 `long` 累计避免整数溢出。
  - 媒体先解压到 `Media` 下独立的 `.import-<GUID>` 暂存目录并使用随机 GUID 文件名；音频逐个经 `PcmSoundLoader` 解码校验、图片经 `ImageConverter.ValidateImage` 校验通过后才移入正式媒体目录并替换为新的按键 ID/路径。任一步失败会删除已提交的文件并清理暂存目录，不留半套导入结果。
- **配置与按键归一化**（`Models/` 与 `ConfigurationStore.cs`）：
  - 每页固定 15 个槽位（`SlotCount = 15`）：`Normalize`/`EnsureSlots` 会移除空项、补齐不足槽位、截断超出 15 的按键列表；空方案列表/页列表会补一个默认项。最大复音数 `MaxPolyphony` 限制在 1–16（默认 4），主题字符串归一化为 `system`/`light`/`dark`。长按触发界面范围为 0–10000 ms，下发串口时按 `Math.Clamp(LongPressMs, 0, 10000)` 夹紧（`SoundKey` 字段本身不归一化本地配置值，手改超大值只会拉长本地延时任务，不会整数溢出）。
  - `configuration.json` 读取上限为 4 MiB（`MaxConfigurationBytes = 4×1024×1024` 字节）：共用的 `ReadConfigurationTextAsync` 同时检查可 seek 文件的长度和流式实际读取字节数（`memory.Length + read`），`LoadAsync` 与启动前读取外观的 `ReadThemePreference` 都走这一上限。超限会抛 `InvalidDataException` 而不全量读入内存：`LoadAsync` 将其按损坏配置备份为 `configuration.json.invalid-<时间戳>` 后重建默认配置，`ReadThemePreference` 回退为系统主题（`system`）。
  - 配置保存采用同目录随机 GUID 临时文件（`.configuration.<GUID>.tmp`，`FileMode.CreateNew` 独占创建）写完后原子替换 `configuration.json`，避免固定 `.tmp` 文件名预占和半文件损坏；其他损坏配置同样备份为 `configuration.json.invalid-<时间戳>` 后重建默认配置。
  - 命名实例目录名把非法文件名字符替换为 `_`、去除末尾点和空格并截断到 40 字符，再拼接原始实例名 SHA256 的前 16 个十六进制字符防碰撞，不会把 `--instance=` 原样拼进可逃逸目录的路径。
- **运行日志**：内存日志集合最多 500 条（超出移除最旧条目），不会无限增长或写满磁盘。

### 串口与固定端口建议

**建议在“设备”页手动选择固定的 COM 端口，不要长期使用“自动搜索”。** 原因与当前行为：

- “自动搜索”（串口下拉框第一项）在 `SerialPortName` 为空时会枚举系统里所有 COM 口并逐个打开、发送 `hello` 探测帧（每个候选端口握手等待最多 2 秒，失败间隔 150 ms 再试下一个）。电脑接有 3D 打印机、Arduino/STM32 单片机、USB 转 RS-485 适配器等其他串口设备时，921600 波特的 JSON 字节可能干扰这些设备运行或触发异常动作；其他伪造/占用端口的设备也可能尝试应答。
- 手动选定具体 `COMx` 后，程序只尝试打开这一个端口（`selectedPort` 非空时候选列表只有它），不会向无关串口发探测数据。更换 USB 插口或开发板重刷导致 COM 号变化时，需手动改选新端口或点“刷新串口”后重新选择。
- 不勾“连接开发板”（`BoardEnabled=false`）时，程序关闭串口、不枚举也不打开任何 COM 口。串口监视器（`idf.py monitor` 等）与程序同时运行时仍会争抢同一个 COM 口，联调时请先关闭监视器。

串口链路的协议与抗滥用限制（`Services/SerialLinkService.cs`、`firmware/main/serial_link.c`）：

- 物理层固定 921600 波特、8N1、无流控，DTR/RTS 关闭；帧格式为 UTF-8 JSON 单行（`\n` 结尾），协议版本 1。串口本身无加密与身份认证，只连可信本机 USB 线；程序在应用层校验对端身份。
- 握手认定连接必须收到 `type="ready"` 且同时满足 `protocol=1`、`slots=15`、`board="ESP32-S31-Korvo-1"`（板名严格区分大小写）的消息；其他端口回一个通用 JSON 不会被误认为开发板，未连接状态下收到的按键、`page_request`、`stop_all`、`lock_changed` 消息都会被忽略。
- 行长度上限：Windows 端 `MaxLineLength` 为 16 KiB（16×1024 字节），固件 `SERIAL_LINE_CAPACITY` 同为 16 KiB；超过长度上限的行会丢弃到下一个 `\n` 再恢复解析，避免无换行数据无限撑大内存。固件 UART 驱动缓冲为接收 32 KiB、发送 8 KiB。
- JSON 解析防护：固件先用固定预扫描拒绝含 NUL 字节、引号/转义未闭合、`{}`/`[]` 括号不匹配以及嵌套深度超过 16（`SERIAL_JSON_MAX_DEPTH`）的行，再交给 `cJSON` 解析；Windows 端捕获 `JsonException` 等解析异常并忽略非法消息。
- 事件速率与字段边界：Windows 端按固定 1 秒窗口限制最多处理 100 条串口消息（`MaxMessagesPerWindow`），超限消息直接丢弃；按键 `id` 最长 64 字符，`event` 只接受 `down`/`armed`/`up`（不区分大小写）；`page_request` 页码只接受 0–10000 且 200 ms 内去抖；`ready` 回调通知 1 秒内去抖。Windows 端在已连接后 6 秒（`HeartbeatTimeoutMilliseconds`）未收到有效心跳/控制消息会判定心跳超时并关闭重连；固件侧超过 5 秒（`CONNECTION_TIMEOUT_MS`）未收到解析成功且含非空字符串 `type` 的 JSON 行会回到等待连接状态。
- 下发字段边界：发给开发板的按钮标签按 UTF-8 截断到最多 63 字节（`TruncateUtf8` 按完整 Unicode 标量截断，不切断多字节字符），固件标签缓冲为 64 字节（含结尾 NUL）；固件 `page_count` 被夹在 1–1000（`UI_PAGE_COUNT_MAX`）之间，页码夹在有效范围内，防止异常页数导致翻页除零或越界。

### 共享目录与目录权限风险

- **不要用 `KORVOSOUNDPAD_DATA_DIR` 指向多人可写的共享目录**（例如 `C:\ProgramData` 下开放 Everyone Modify 的子目录、公共 SMB 共享盘、Everyone 可写的公共临时目录）。虽然配置写入已改为随机 GUID 临时文件加原子替换，但在其他用户可写、可删或可创建重解析点（junction/symlink）的目录里，其他本机用户或进程仍能篡改 `configuration.json`（替换音频/图片路径指向任意文件、修改串口名与设备 ID、诱导程序读取超大文件）或替换 `Media` 中的媒体文件，也可通过目录级链接把数据目录重定向到别处。请只在当前用户私有的 NTFS 目录（默认 `%APPDATA%\KorvoSoundPad` 即满足）使用；如需便携目录，先确认目录 ACL 只允许本人写入。
- `--instance=名字` 只是数据子目录隔离与独立单实例互斥，**不是权限隔离或安全沙箱**：它复用同一个 `KORVOSOUNDPAD_DATA_DIR` 根目录，目录信任边界与根目录一致。
- **安装目录同样不能放在多人可写的公共目录**。由于原生 WPF DLL（`wpfgfx_cor3.dll` 等）现在直接从 `{app}` 加载，若安装时把目录改到别人也能写的共享位置，他人替换这些 DLL 即可在程序启动时执行任意代码。请保留默认的 `{localappdata}\Programs\KorvoSoundPad`（每用户私有目录），并避免为了“共用”而手动放宽安装目录 ACL。
- **安装器临时目录**：旧版根目录 `run-installer.cmd` 把安装器 `TEMP`/`TMP` 改道到固定的 `work\.tmp\setup-temp`——固定、可预测且可能多人共享的路径容易遭临时目录预占、残留旧文件污染或链接劫持。现已删除该改道，安装器使用当前用户默认私有 `%TEMP%`。请勿在调用 `run-installer.cmd` 前自行 `set TEMP=` / `set TMP=` 指向共享可写目录（某些受限沙箱构建环境需要为 MSBuild 单独指定私有临时目录，那属于开发构建环境配置，不应套用到普通用户的安装入口）。

### 关于页

“关于”页签位于最后，背景使用 `cr11-gallery-03.jpg`，会跟随主题做高斯模糊，并在浅色模式下叠加白色遮罩、深色模式下叠加暗色遮罩，保证文字可读。

- “关于”页显示当前程序集版本；“制作”栏显示制作人 **bTian**，以及 Kimi、Claude、DeepSeek 的图标和名称。
- “来源”栏写明：项目立项于 2026-11-24，起初只是为了向语音频道中播放抽象音效；现已在 GitHub 开源，仓库为 [mcbtjnb/KorvoSoundPad](https://github.com/mcbtjnb/KorvoSoundPad)。

### 按键行为

每个按键可分别设置：

- 显示名称、颜色、文字颜色和 48×48 图标。
- 音频文件、音量、禁用状态。
- 单击一次、按住播放、单击切换、按住循环、单击循环。
- 重复触发时重新播放、忽略、停止或叠加。
- 是否允许与其他按键叠加。
- 0–10000 ms 长按触发。
- 2 秒内再次按下确认。

支持 WAV、MP3、FLAC、OGG、AAC、M4A、WMA 和 AIFF。实际解码能力还取决于 Windows 11 内置解码器；无法导入的特殊编码建议先转换为 48 kHz、16-bit WAV。音频首次使用时转换为 48 kHz 立体声 PCM 并缓存。

每页 15 个按钮，可添加页面和方案。`.kspack` 方案包包含按钮配置及所需音频、图片，可用于备份或迁移。

## 开发板固件

开发板是可选的。不用开发板时跳过这一整节，Windows 程序照常使用。

### 开发环境

需要 **ESP-IDF release/v6.1 或兼容的更新版本**。官方当前板级支持包要求 IDF ≥ 6.1.0；不要直接使用较旧的 ESP32-S3 工程代替。

按乐鑫官方说明安装 ESP-IDF 后，打开 ESP-IDF PowerShell 环境：

```powershell
cd firmware
idf.py set-target esp32s31
idf.py build
idf.py -p COM5 flash
```

把 `COM5` 换成实际端口。也可以在 ESP-IDF 环境中运行：

```powershell
.\flash.ps1 -Port COM5
```

首次构建会从乐鑫组件仓库下载 LCD、触摸和 LVGL 等依赖，需要网络。烧录后不要同时运行 `idf.py monitor`、其他串口监视器和 Windows 程序，否则串口可能被占用。

### 固件行为

- 启动后显示“等待 Windows 连接”，状态灯为橙色。
- 配置同步完成且音频正常时为绿色，播放时为蓝色。
- 心跳超过 5 秒未更新会回到等待连接状态。
- 开发板只缓存当前页的 15 个按钮配置与图标，音频不发送到开发板。
- 界面文字使用随固件编译的 16 px 位图字库：HarmonyOS Sans 为主、思源黑体补符号，覆盖 ASCII、拉丁、常用希腊/西里尔字母、标点/箭头/数学/几何符号、CJK 标点、全角形式，以及 GB2312 全部 6763 个汉字（可切换为 GBK 20902 字，需开启 `CONFIG_LV_FONT_FMT_TXT_LARGE`）。字体本身没有的符号才会显示占位框。
- 串口协议为 921600 波特、8N1（无流控、DTR/RTS 关闭）、UTF-8 JSON 行（`\n` 结尾），协议版本 1；单行上限 16 KiB，固件解析前拒绝 NUL 字节与超过 16 层嵌套/括号不匹配的行。Windows 只有在收到带 `protocol=1`、`slots=15`、`board="ESP32-S31-Korvo-1"` 的 `ready` 后才认定握手成功，详见[串口与固定端口建议](#串口与固定端口建议)。

主要事件（其中 `ready` 携带 `protocol`、`board`、`slots`、`firmware` 字段，`key` 携带 `id`、`event` 等字段）：

```text
开发板 → Windows：ready(protocol, board, slots, firmware)、pong、key(id, event: down/armed/up)、page_request(page)、stop_all、lock_changed(locked)
Windows → 开发板：hello(protocol=1)、ping、page_begin、key、page_end、key_state、state、lock
```

### 字库与分区

界面文字用的是编译进固件的 16 px 位图字库，所以 app 分区不能沿用默认的 1 MB。`firmware/partitions.csv` 把 factory 分区调整为 **4 MB**，16 MB flash 的其余空间留空：

```text
nvs      24K   @0x9000
phy_init 4K    @0xf000
factory  4M    @0x10000
```

烧录时让 `idf.py flash` 把分区表一起写入（默认行为），不要只烧 app 分区，否则设备会因分区表不匹配无法启动。

字库由 `tools/fontgen` 生成，默认 GB2312（6763 汉字）+ 常用符号，C 源码约 6.3 MB、app 约 1.8 MB。需要生僻字覆盖可切到 GBK（20902 汉字），但位图会涨到 2.7 MB，超过 LVGL 默认 20 位 `bitmap_index` 上限，必须在 `sdkconfig.defaults` 打开 `CONFIG_LV_FONT_FMT_TXT_LARGE`：

```powershell
cd tools/fontgen
npm install
node build_font.mjs --cjk gb2312 --preview ../../artifacts/font-preview.png
```

字体选型、覆盖范围、体积对照和许可说明见 `tools/fontgen/README.md`。

## 目录

```text
firmware/                 ESP-IDF 6.1 固件（可选）
  components/              官方 ESP32-S31-Korvo 板级支持包
  main/                    触摸界面、串口协议和状态管理
tools/fontgen/             LVGL 字库生成工具（字符集、预览、体积统计）
windows/KorvoSoundPad/     C#/.NET 8 WPF 程序
  Theme.xaml               控件样式（只有一套，不含颜色）
  Themes/Light.xaml        浅色调色板
  Themes/Dark.xaml         深色调色板
  Assets/Images/           界面里的山景图
installer/                 自包含发布与 Inno Setup 安装包脚本
```

## 验收清单

源码编译和实机联调是两件事：当前已验证 ESP-IDF 固件构建、Windows Release 构建及 win-x64 自包含发布；Windows 窗口、VB-CABLE、真实麦克风、开发板触摸和 Minecraft 联调仍需在对应设备上完成。下面的清单用于实机验收，不能仅凭编译成功视为通过。

1. 屏幕显示 5×3 按钮，A 测试音已配置。
2. 第一次启动停在帮助页，五步引导的前三步状态自动检测正确，第 4、5 步分别显示“程序看不到游戏里的设置”和“等你试完”。
3. 不接开发板时，点音效控制台里的按键能正常播放；程序不搜索串口、不报错。
4. 浅色和深色切换后，各页文字都清晰可读，标题栏颜色跟着变。
5. 接上开发板后，插拔 USB 程序能自动重连，并恢复当前页面。
6. 按 A 后 500 ms 内能在监听或录音中听到测试音。
7. Minecraft Simple Voice Chat 能同时收到真实人声和音效。
8. 麦克风静音、音效监听、自我监听分别生效。
9. 连续触发 20 次不丢按键、不崩溃，重复触发规则符合按钮配置。
10. 按住、循环、叠加、长按、二次确认、锁定和“停止所有音效”按配置工作。
11. 程序托盘退出后，虚拟麦克风静音，配置已保存。
12. 在“音频分享控制台”勾选一个或多个应用，启动音频引擎后开始分享，游戏里能听到分享音频；关闭目标应用后分享自动停止。
13. “关于”页显示制作人 bTian、Kimi/Claude/DeepSeek 图标和来源文字；浅色/深色下背景模糊、遮罩和文字都清晰可读。

## 常见问题

**程序里找不到 CABLE Input**  
先安装虚拟音频驱动，再点“刷新所有音频设备”。仍不存在时检查 Windows 声音设置中的播放设备。

**本地能听到，游戏听不到**  
确认程序选择 CABLE Input，而游戏选择 CABLE Output；确认音频引擎运行中、音效音量不为零、游戏语音已启用。

**游戏只有音效，没有真实人声**  
确认选择了正确的真实麦克风、未启用麦克风静音，并检查 Windows 麦克风隐私权限。Korvo SoundPad 必须保持运行。

**开发板一直等待连接**  
确认使用 UART 口和数据线，关闭串口监视器，在“设备”页勾上“连接开发板”，手动选择正确 COM 口后点“立即重连”。

**没接开发板，程序能用吗**  
能。不勾“连接开发板”时程序不搜索串口，直接在音效控制台的按键上点就能播放，规则和触摸一样。

**出现回声或双重声音**  
关闭不需要的本地监听，优先使用耳机；不要同时让游戏直接读取真实麦克风和 CABLE Output。

## 源码包说明

源码 ZIP 的根目录是 `KorvoSoundPad/`。本包只包含源码、资源、构建脚本和依赖锁定文件，不包含 `bin/`、`obj/`、固件 `build/`、下载的 `managed_components/`、`node_modules/`、`.NET SDK`、Inno Setup、VB-CABLE 安装程序或已生成的安装包。固件已有的 `soundpad_font.c` 和 Windows 图标原图均包含在内，因此不运行资源生成工具也能构建。

首次构建时按前文说明执行：

- `dotnet restore windows/KorvoSoundPad.sln`：还原 NuGet 包。
- `idf.py set-target esp32s31 && idf.py build`：由 ESP-IDF 组件管理器下载其他组件；本地板级支持包已经随包提供。
- 只有修改字库时才进入 `tools/fontgen` 执行 `npm ci` 和相应脚本。HarmonyOS Sans SC 与 Noto Sans SC 使用 Windows 系统字体路径，需自行准备。

### 根目录

| 文件 | 用途 |
| --- | --- |
| `.gitignore` | 排除构建产物、临时目录和下载依赖的版本控制规则。 |
| `README.md` | 项目使用、构建、固件烧录、排错和本文件级说明。 |
| `run-installer.cmd` | 启动同目录安装包并透传安装器退出码；不再改道 `TEMP`/`TMP`，需要与新版安装包一起分发。 |

### Windows 解决方案与主程序

`windows/KorvoSoundPad/` 是 .NET 8 WPF 主程序。

| 文件 | 用途 |
| --- | --- |
| `windows/KorvoSoundPad.sln` | Visual Studio / `dotnet` 使用的解决方案。 |
| `windows/global.json` | 指定 .NET SDK 版本及滚动升级规则。 |
| `KorvoSoundPad/KorvoSoundPad.csproj` | 项目框架、NuGet 依赖、内嵌资源和应用图标配置。 |
| `KorvoSoundPad/App.xaml` | 应用资源入口，合并调色板和控件样式，设置显式退出模式。 |
| `KorvoSoundPad/App.xaml.cs` | 单实例/命名实例启动、主题预读、托盘菜单、窗口关闭和可靠退出流程。 |
| `KorvoSoundPad/GlobalUsings.cs` | WPF 与 WinForms 类型的全局别名，避免命名冲突。 |
| `KorvoSoundPad/MainWindow.xaml` | 八个页签、设备和分享列表、按键编辑、设置及日志界面的布局与绑定。 |
| `KorvoSoundPad/MainWindow.xaml.cs` | 标题栏主题、音效按钮鼠标/触摸按下与松开、原始按键记录和窗口捕获处理。 |
| `KorvoSoundPad/Theme.xaml` | 各控件共享样式和通用动态画笔引用。 |

### 界面控件与转换器

| 文件 | 用途 |
| --- | --- |
| `Controls/AudioControlBar.xaml` | 音频引擎开关、停止音效、静音、锁定及各路音量的公共侧栏。 |
| `Controls/AudioControlBar.xaml.cs` | 初始化侧栏组件，不包含独立业务逻辑。 |
| `Converters/ValueConverters.cs` | XAML 使用的颜色画刷、可见性、布尔值和文件路径转换器。 |

### 数据模型

| 文件 | 用途 |
| --- | --- |
| `Models/AppConfiguration.cs` | 音频、窗口、串口、实例和音量配置，以及配置归一化。 |
| `Models/AudioDeviceItem.cs` | 音频设备记录和日志条目模型。 |
| `Models/AudioShareAppItem.cs` | 可分享进程的勾选、播放和分享状态。 |
| `Models/HelpStep.cs` | 首次设置向导的步骤文字与完成状态。 |
| `Models/SoundKey.cs` | 单个音效的名称、音频、图片、触发/重复规则、音量及运行时状态。 |
| `Models/SoundPage.cs` | 一页 15 个音效槽位及槽位补齐逻辑。 |
| `Models/SoundProfile.cs` | 多页面音效方案及其归一化。 |
| `Models/ThemeOption.cs` | 浅色、深色和跟随系统主题选项。 |

### Windows 服务

| 文件 | 用途 |
| --- | --- |
| `Services/AudioDeviceService.cs` | 枚举播放/录音端点、解析默认设备和发现具有音频会话的进程。 |
| `Services/AudioEngine.cs` | 音效、真实麦克风、应用分享和本地监听的混音、播放、取消及设备生命周期核心。 |
| `Services/ConfigurationStore.cs` | 默认/命名实例数据目录（名称哈希防逃逸）、随机临时文件原子写配置、损坏配置备份和媒体导入。 |
| `Services/ImageConverter.cs` | 图片大小/像素上限校验与缩略解码（≤32 MiB、≤16384 边长、≤5000 万像素、≤256 px 缩略图）、颜色解析以及开发板 RGB565 图标转换。 |
| `Services/LogService.cs` | 内存运行日志（上限 500 条，不落盘）和全局错误通知。 |
| `Services/PcmAudio.cs` | 音频解码（≤512 MiB、≤10 分钟、并发≤2）、48 kHz 立体声转换、512 MiB LRU PCM 缓存（负缓存≤128 条/30 秒）和采样/声道/电平提供器。 |
| `Services/ProcessLoopbackCapture.cs` | 使用 Windows 进程回环 COM 接口捕获指定进程树的声音（单音频包字节数上限 384000 字节）。 |
| `Services/ProfilePackageService.cs` | `.kspack` 方案包的导出、带上限/路径/类型校验的暂存导入与失败回滚、ID 重建和媒体映射。 |
| `Services/SerialLinkService.cs` | 开发板串口发现（支持固定 COM 端口）、心跳、带 16 KiB 行长与速率/字段校验的 JSON 协议、页面/图标同步和断线处理。 |
| `Services/StartupService.cs` | Windows 当前用户开机启动设置。 |
| `Services/TestToneService.cs` | 生成首次使用的内置 A 测试音 WAV。 |
| `Services/ThemeService.cs` | 跟随系统或手动指定主题，并切换调色板资源。 |
| `ViewModels/MainViewModel.cs` | 连接界面、配置、音频引擎、分享列表、开发板和各类界面命令。 |

### 主题与图片资源

| 文件 | 用途 |
| --- | --- |
| `Themes/Light.xaml` | 浅色调色板。 |
| `Themes/Dark.xaml` | 深色调色板。 |
| `Assets/Images/KorvoSoundPad.png` | 2048×2048 应用图标原图。 |
| `Assets/Images/KorvoSoundPad.ico` | 多尺寸 Windows 图标，用于 EXE、窗口、托盘和安装器。 |
| `Assets/Images/mountains.jpg` | 主窗口顶部山景横幅。 |
| `Assets/Images/cr11-gallery-03.jpg` | “关于”页背景。 |
| `Assets/Images/kimi.png` | “关于”页 Kimi 图标。 |
| `Assets/Images/claude.png` | “关于”页 Claude 图标。 |
| `Assets/Images/deepseek.png` | “关于”页 DeepSeek 图标。 |

### 安装器

| 文件 | 用途 |
| --- | --- |
| `installer/KorvoSoundPad.iss` | Inno Setup 安装配置：默认每用户目录安装、显式包含 `*.dll` 的文件清单（原生 WPF DLL 与 EXE 同目录部署）、图标、可选桌面快捷方式、卸载注册，以及 `postinstall runasoriginaluser` 原始用户上下文启动。 |
| `installer/build-installer.ps1` | 以 `PublishSingleFile=true` + `IncludeNativeLibrariesForSelfExtract=false` 发布 win-x64 自包含程序（原生库不自解压到 TEMP），先清理旧 `publish` 目录再发布；调用 Inno Setup 生成安装包，输出 `.exe.sha256`（SHA256 文件）并用 `Get-AuthenticodeSignature` 如实报告签名状态（未签名时输出警告，不伪称已签名）。 |

### 开发板固件

`firmware/` 是可选 ESP32-S31-Korvo-1 固件，目标是 ESP-IDF 6.1 或兼容更新版本。

| 文件 | 用途 |
| --- | --- |
| `firmware/CMakeLists.txt` | ESP-IDF 工程入口及最小构建配置。 |
| `firmware/dependencies.lock` | 组件管理器解析结果的锁定文件。 |
| `firmware/flash.ps1` | 按指定 COM 口烧录固件的辅助脚本。 |
| `firmware/partitions.csv` | 16 MB flash 的 NVS、PHY 和 4 MB factory 分区布局。 |
| `firmware/sdkconfig.defaults` | 芯片目标、flash、PSRAM、LVGL 和编译选项默认值。 |

生成的 `sdkconfig`、`build/` 和下载的 `managed_components/` 不包含在源码 ZIP 中，由 ESP-IDF 重新生成。

### 固件业务代码

| 文件 | 用途 |
| --- | --- |
| `main/CMakeLists.txt` | 注册固件业务源码及 BSP、cJSON、mbedTLS 等依赖。 |
| `main/idf_component.yml` | 固件组件版本、cJSON/IDF 要求和本地 BSP 路径。 |
| `main/app_main.c` | 应用入口、解析 Windows 消息、图标解码、连接状态和状态灯控制。 |
| `main/serial_link.c` | 921600 波特 UART、UTF-8 JSON 行协议和线程安全收发。 |
| `main/serial_link.h` | 串口初始化、事件、心跳和页面请求 API。 |
| `main/soundpad_ui.c` | 800×480 触摸界面、5×3 按键、长按/松开、页面同步、锁定和播放状态。 |
| `main/soundpad_ui.h` | 界面 API、15 槽位和 48×48 RGB565 图标常量。 |
| `main/soundpad_font.c` | 字库工具生成的 LVGL 16 px 位图字库，包含中文及常用符号。 |

### ESP32-S31-Korvo 板级支持包

`components/esp32_s31_korvo/` 来自对应乐鑫板级支持代码，当前固件使用其中的显示、触摸和状态灯等能力。

| 文件 | 用途 |
| --- | --- |
| `components/esp32_s31_korvo/CMakeLists.txt` | BSP 源码、头文件和驱动依赖注册。 |
| `components/esp32_s31_korvo/idf_component.yml` | BSP 版本、目标芯片、来源和组件依赖。 |
| `components/esp32_s31_korvo/esp32_s31_korvo.c` | LCD、触摸、I2C、音频、按键、LED、摄像头及 SD 卡的板级实现。 |
| `components/esp32_s31_korvo/esp32_s31_adc_calibration.c` | ADC 校准参数读取与转换实现。 |
| `components/esp32_s31_korvo/priv_include/bsp_adc_calibration.h` | ADC 校准模块的内部声明。 |
| `components/esp32_s31_korvo/include/bsp/esp32_s31_korvo.h` | 板级能力、共享 I2C、LCD、触摸、音频、按键和 LED 引脚定义。 |
| `components/esp32_s31_korvo/include/bsp/display.h` | 显示与触摸初始化、LVGL 显示及显示锁 API。 |
| `components/esp32_s31_korvo/include/bsp/led.h` | WS2812 状态灯 API。 |
| `components/esp32_s31_korvo/include/bsp/button.h` | ADC 按键类型和初始化 API。 |
| `components/esp32_s31_korvo/include/bsp/audio.h` | I2S、编解码器、麦克风和扬声器 API。 |
| `components/esp32_s31_korvo/include/bsp/camera.h` | 摄像头初始化、采集和缓冲区 API。 |
| `components/esp32_s31_korvo/include/bsp/sdcard.h` | SD 卡挂载、卸载和卡槽 API。 |

### LVGL 字库工具

| 文件 | 用途 |
| --- | --- |
| `tools/fontgen/build_font.mjs` | 生成 Unicode 字符集、调用 lv_font_conv 并输出 C 字库、统计和预览。 |
| `tools/fontgen/render_screen.mjs` | 使用真实字库位图渲染 800×480 界面预览。 |
| `tools/fontgen/package.json` | 字库工具脚本及 `lv_font_conv` 依赖声明。 |
| `tools/fontgen/package-lock.json` | Node.js 依赖的精确版本锁定。 |
| `tools/fontgen/README.md` | 字符集、生成命令、参数、体积、字体许可及常见问题。 |

`node_modules/` 不包含在源码 ZIP 中；只有需要重新生成字库或界面预览时才执行 `npm ci`。
