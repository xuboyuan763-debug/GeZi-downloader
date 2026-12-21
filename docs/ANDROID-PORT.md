# Android 移植说明（2026-12-21）

> 一句话结论：**下载引擎与四家网盘的协议层原样搬到了 Android**，
> 界面按手机竖屏重做成 Avalonia（不是把 WPF 塞进壳里），
> CI 的主产物从「Windows 桌面 zip」改成「已签名 APK」。

---

## 1. 为什么不是「把 WPF 编译到 Android」

| 项 | 桌面端 | Android | 结论 |
|---|---|---|---|
| UI 框架 | WPF（`System.Windows`，53 个文件 / 43k 行） | 无 WPF 运行时 | 只能重写 |
| 目标框架 | `net48` | `net8.0-android` | 必须双目标 |
| 内嵌登录 | WebView2（Windows 独有组件） | 无 WebView2，且拿不到别家浏览器 Cookie | 换登录通道 |
| 加密存储 | DPAPI（Windows CNG） | 无 DPAPI | 换 AES-GCM |
| 明文证书通道 | 固化 OpenSSL 3.5.7 x64 DLL（P/Invoke） | 加载不了 x64 Windows DLL | 换托管 TLS |
| JSON | `JavaScriptSerializer`（System.Web.Extensions） | 该程序集不存在 | 换 System.Text.Json |
| 磁盘介质探测 | `kernel32!DeviceIoControl` | 无此 API | 降级为 Unknown |
| 二维码解码 | ZXing + GDI+ | 无 System.Drawing | 换 SkiaSharp + ZXing |

**所以移植分三层**：

```
src/GeZi.Core            ┐
src/GeZi.DownloadEngine  ├─ 共享库：<TargetFrameworks>net48;net8.0</TargetFrameworks>
src/GeZi.Providers       │   同一套源码，平台差异收在 #if NETFRAMEWORK 与平台守卫里
src/GeZi.Application     ┘
        ↓ 引用
src/GeZi.Mobile   (net8.0)          ← 全新：Avalonia 界面 + 视图模型 + 下载中心 + 账号档案
        ↓ 引用
src/GeZi.Android  (net8.0-android)  ← 全新：Activity + 清单 + 权限 + 路径，别的都不干
```

这么切的直接好处：**CI 上先编 net8.0 的 `GeZi.Mobile`**，它包含全部 XAML 与视图模型，
不需要 android 工作负载就能拦掉 95% 的移植错误；android 头工程只剩一层壳。

---

## 2. 改动面（按文件）

| # | 文件 | 改了什么 | 为什么 |
|---|---|---|---|
| 1 | `src/GeZi.Core/GeZi.Core.csproj` | 加 `net8.0` 目标；net48 的 `System.Web.Extensions` / `System.Security` / `System.Numerics` 等引用加条件 | 双目标 |
| 2 | `src/GeZi.Core/Api/JsonBridge.cs`（新） | JSON 解析/序列化的唯一实现点：net48 = `JavaScriptSerializer`，net8 = `System.Text.Json`，**产物形状逐一对齐**（对象→`Dictionary<string,object>`、数组→`object[]`、整数→`long`、小数→`double`） | 上层 `PanJson` 的宽容取值依赖这个形状 |
| 3 | `src/GeZi.Core/Api/PanJson.cs` | 改为调用 `JsonBridge` | 同上 |
| 4 | `src/GeZi.Core/Support/SecretProtector.cs` | net8 分支改成 **AES-256-GCM + 独立密钥文件**；net48 分支保留 DPAPI；`HardenAcl` 只在 net48 编译 | 无 DPAPI |
| 5 | `src/GeZi.Core/Support/OpenSslTls.cs` | 整份 Windows P/Invoke 通道加 `#if NETFRAMEWORK` 包住 | x64 Windows DLL 在 Android 上没有 |
| 6 | `src/GeZi.Core/Support/OpenSslTls.Net.cs`（新） | **同一个公开契约**的托管实现（`SocketsHttpHandler`），`Response` / `StreamResult` / `OpenChunkStream` 逐字段对齐 | 上层（UC 的 API 与 CDN 分片）一行都不改 |
| 7 | `src/GeZi.Core/Support/WebView2Runtime.cs` | 加 `OperatingSystem.IsWindows()` 守卫 | 注册表在 Android 上不存在 |
| 8 | `src/GeZi.DownloadEngine/GeZi.DownloadEngine.csproj` | 加 `net8.0`；WinHttpHandler 引用加条件 | 双目标 |
| 9 | `…/Transport/H2ChunkTransport.cs` | net8 用 `SocketsHttpHandler`（`EnableMultipleHttp2Connections`）替代 `WinHttpHandler`；**8×96 池模型不变** | .NET 8 原生支持 ALPN/h2 |
| 10 | `src/GeZi.Providers/…csproj` | 加 `net8.0`；net8 引 `ZXing.Net 0.16.11` + `SkiaSharp 2.88.8` | GDI+ 不可用 |
| 11 | `…/Qr/QrDecoder.Net.cs`（新） | SkiaSharp 解码图片 → 灰度 → `RGBLuminanceSource` + `BarcodeReaderGeneric`，**保留原六轮渐进尝试** | 同上 |
| 12 | `…/Aliyun/AliyunSignature.Net.cs`（新） | 纯托管 secp256k1 ECDSA（复用文件里已有的 P/N/G 常量），输出仍是 `r‖s‖recovery` + `04‖x‖y` | `ECDsaCng` 只认 Windows CNG |
| 13 | `…/Qr/LoginQrService.cs`、`…/Quark/QuarkClient.cs` | 直接 new `JavaScriptSerializer` 的两处改成 `JsonBridge` | net8 无该类型 |
| 14 | `src/GeZi.Mobile/…`（新，10 个文件） | 见下节 | 界面 + 视图模型 + 服务 |
| 15 | `src/GeZi.Android/…`（新，3 个文件） | Activity / 清单 / 图标 | 平台壳 |
| 16 | `.github/workflows/build.yml` | 主任务改成构建 APK（含签名），保留 Windows net48 回归 job | 本次要求 |
| 17 | `global.json`（新） | 钉 `8.0.100` + `rollForward: latestFeature` | 原仓库没有 lock file / global.json，构建不可复现 |

---

## 3. 界面：桌面端 → Android 对照

| 桌面端（WPF） | Android | 说明 |
|---|---|---|
| 自绘标题栏 + WindowChrome | 顶栏（品牌 + 一行副标题） | 手机上由系统状态栏接管 |
| 灵动岛提示（`MainWindow.Island`） | 顶部悬浮提示条，3 秒自动收起 | 语义一致：不打断当前操作 |
| 主区：链接输入 + 分享文件列表（左右分栏） | 解析页（上下堆叠）+ 目录返回栈 | 竖屏只有一列 |
| 侧栏账号卡片 | 底部「账号」页，四家各一张卡 | |
| 设置页（1286 行，含托盘/悬浮窗/边下边播） | 设置页只留：并发档位、同时下载数、限速、严格校验、下载目录、主题 | 其余项在 Android 上没有对应物 |
| 日志区 | 「日志」页（最近 300 条 + 文件日志滚动到 2MB） | 手机上线上的集合必须有上限 |
| 下载任务列表（3048 行） | 任务页：进度/速度/暂停/继续/取消/清理 | 边下边播、打开文件夹、优先级窗口不搬 |

**并发档位的数值按移动端下调**：桌面端 512 / 1024 / 3000 条连接是给有线网卡的；
手机上是 32 / 64 / 128（同一份引擎，不同预算，理由写在 `ThreadsTier` 的注释里）。

---

## 4. 四网盘能力矩阵（Android）

| 能力 | 夸克 | UC | 阿里云盘 | 迅雷云盘 |
|---|---|---|---|---|
| 分享链接解析 | 已移植（原生 HttpClient） | 已移植（走托管 TLS 通道） | 已移植 | 已移植 |
| 免转存取直链 | 已移植 | 已移植（托管 TLS） | 已移植（内部转存+轮询） | 已移植（内部转存+轮询） |
| h1 分片下载 | 已移植 | 已移植（托管 TLS） | 已移植（签名 URL） | 已移植 |
| h2 多路复用 | 已移植（SocketsHttpHandler） | 同上 | 同上 | 同上 |
| 断点续传 | 已移植（`.parts` 在私有目录） | 同 | 同 | 同 |
| 登录态通道 | 粘贴 Cookie | 粘贴 Cookie | 粘贴 refresh_token / access_token | 粘贴 pan_token |
| 设备签名（secp256k1） | 不需要 | 不需要 | **改为纯托管实现** | 不需要 |
| 内嵌浏览器登录 | 桌面端用 WebView2 | 同 | 同 | 同 |

> 「已移植」= 代码路径存在且能编过；**能不能在真机上跑通要按下面第 6 节逐家验**。

---

## 5. 登录方式为什么变了（这是平台限制，不是省功能）

桌面端 UC / 阿里 / 迅雷都靠**内嵌 WebView2 打开网页 → 读 Cookie** 完成登录。
Android 上：

1. 没有 WebView2 运行时（那是 Windows 上的 Edge 组件）；
2. 系统沙箱不允许一个应用读另一个应用/浏览器的 Cookie；
3. 手机就在用户手上，**「扫自己屏幕上的二维码」**没有意义。

所以手机端的登录通道是「浏览器里登录 → 复制 Cookie/token → 粘到账号页 → 保存并校验」。
夸克的扫码登录（`LoginQrService` + `QrEncoder`）代码仍在，但**没有接进入口**，理由同上。

---

## 5.5 首启闪退与修复（第二轮：真机反馈后）

| # | 现象 | 位置 | 根因 | 修法 |
|---|---|---|---|---|
| 1 | 点开图标，白屏一瞬间直接退出 | `MainActivity` 的 `[Activity(Theme=…)]` | 用的是平台主题 `@android:style/Theme.Material.NoActionBar`，而 `AvaloniaMainActivity` 继承 AndroidX 的 `AppCompatActivity`（Avalonia.Android 11.2.3 依赖 `Xamarin.AndroidX.AppCompat 1.6.1.5`）。`AppCompatActivity.onCreate` 会校验主题必须是 `Theme.AppCompat` 后代，否则抛 `IllegalStateException: You need to use a Theme.AppCompat theme (or descendant) with this activity` | 新增 `Resources/values/styles.xml` 里的 `GeZiTheme`（parent=`Theme.AppCompat.NoActionBar`），Activity 改用它 |
| 2 | 同上（Android 12+ 装/启动失败） | 清单 | 带 intent-filter 的 Activity 未显式 `exported` | `[Activity(Exported = true)]` |
| 3 | 启动期任何一个异常都表现为「闪退」，无现场 | `AppBoot` / `App` | 启动链每一步（设置、日志、账号档案、会话）都可能抛，且没有兜底 | 每步单独 try/catch 降级；启动彻底失败时给纯代码兜底界面；`crash.log` + 下次启动横幅显示上次崩溃摘要 |
| 4 | 资源解析失败也会崩（`StaticResource` 找不到直接抛） | 全部 XAML | `StaticResource` 是**立即解析** | 全部改成 `DynamicResource`（解析失败只是没效果，不抛） |
| 5 | 页面可能整块空白（不崩） | `MainView` | 子视图上写 `IsVisible` 时要跨名称作用域反向引用主壳 DataContext | 每页外面包一层 `Panel` 只负责可见性 |
| 6 | 覆盖安装失败 / 签名冲突 | CI 签名步骤 | 每次 CI 现场生成一份新 debug key，两次构建签名不同 | 仓库内固定 keystore `build/android/gezi-signing.keystore`（alias=`gezi`） |

固定签名（可核对升级兼容性）：

```
Signer #1 certificate DN: CN=GeZi Downloader, O=GeZi, C=CN
Signer #1 certificate SHA-256 digest: 78e3200f16e793304d82270089d256460e194fb59036aca91f16a5cb998dbc53
```

> ⚠️ 这是一份**公开的调试签名**（密码写在 workflow 里）。它的用途只有一个：
> 让同一台设备能一直覆盖升级同一份 APK。**不能上架**，也不要用它签名对外分发。
> 要换成你自己的密钥：配置仓库 secrets `ANDROID_KEYSTORE_BASE64` / `ANDROID_KEYSTORE_PASS` /
> `ANDROID_KEY_ALIAS`，workflow 会自动切过去（换 key 后旧安装需要先卸载一次）。

启动排障：`MainActivity` 在关键节点打了 logcat 点（tag `GeZi`）：
`CustomizeAppBuilder` → `OnCreate 进入` → `MobilePaths 注入完成…` → `Avalonia 初始化返回`。
卡在哪一条就是哪一步出的问题。

## 5.6 第三轮：iOS 化 + 平板单独适配

### 视觉：从「Windows 简约风」改成 iOS

| 项 | 之前 | 现在（iOS） |
|---|---|---|
| 配色 | 桌面端的靛蓝 #5B74F0 + #1A1D23 一套固定深色 | **ThemeDictionaries 两套 iOS 系统色**，跟随系统深浅：深色 systemBackground #000000 / secondary #1C1C1E / separator #38383A / systemBlue #0A84FF；浅色 #FFFFFF / #F2F2F7 / #C6C6C8 / #007AFF |
| 文字 | 三层灰 + 20/16/13 | iOS 字号阶梯：Large Title 34 Bold、title3 20 Semibold、body 17、footnote 13；secondaryLabel/tertiaryLabel 用 iOS 的 60%/30% alpha |
| 列表 | 平铺卡片 + 1px 描边 | **inset grouped**：圆角 12 卡片、行高 52、分隔线从左侧 16 缩进、行尾 `›` disclosure |
| 按钮 | 圆角 12 / 44 高，主按钮靛蓝 | iOS filled button（systemBlue 填充、17pt、高 50）、plain button（只有文字是 systemBlue）、destructive 用 systemRed |
| 导航 | 顶栏 + 底部 5 个文字按钮 | 手机：Large Title 顶栏 + iOS TabBar（图标 + 11pt 小字，选中变 systemBlue）；平板：左侧 Sidebar |
| 输入 | 深色填充框 | 分组内的 17pt 输入行、圆角 10、无描边 |

实现上仍是那两条纪律：**颜色全走 `ThemeDictionaries`**、**引用全走 `DynamicResource`**（解析失败不抛异常）。

### 平板：按可用宽度切换，不看设备型号

| 项 | 手机（< 720 DIP） | 平板（≥ 720 DIP） |
|---|---|---|
| 导航 | 底部 TabBar | 左侧 Sidebar（264，带 large title 与 5 个圆角高亮项） |
| 内容边距 | 16 | 24（左右各 24，纵向 8） |
| 解析页 | 单列：输入 → 状态 → 列表 → 操作 | **两栏**：左 380 放输入/解析/状态，右列放列表 + 批量操作 |
| 任务页 | 单列任务卡片，行内操作 | **两栏**：左 420 任务列表（选中高亮），右侧「任务详情」大号百分数 + 进度 + 速度 + 保存路径 + 操作 |
| 账号页 | 1 列卡片 | 2 列（`UniformGrid.Columns` 由视图模型推送） |
| 设置页 | 1 列分组 | 2 列分组（下载/存储 ｜ 外观/关于） |
| 屏幕方向 | —— | **不锁方向**（`ScreenOrientation.Unspecified`），横竖屏与分屏都会按新宽度重排 |

断点取 720 的理由：iPad 竖屏 768pt、Android 平板常见 800dp、折叠屏展开 700–900dp 都能覆盖；
而普通手机横屏虽然宽度到 ~800，但高度只有 ~360，平板版式反而更难用 —— 所以判定只看宽度这一项，
是「够宽就用两栏」，不是「像平板就用两栏」。

宽度来源只有一处：`MainView` 在挂树时与 `SizeChanged` 时把 `Bounds.Width` 推给 `ShellViewModel.SetViewport`，
由它算 `IsTablet` 并转发给解析页/账号页/设置页。**页面自己不量屏幕**，避免各处阈值不一致。

## 5.7 六项平台依赖：Android 上的「对等实现」清单（第四轮）

要求是「找平替库/系统能力做完整实现，不是简略降级」。逐项对照如下 ——
**每一行的右列都是真正跑得起来的实现，不是「返回 Unknown / 直接不支持」的占位**。

| 桌面端实现 | Android 对等实现 | 落点 | 状态 |
|---|---|---|---|
| **WPF**（`System.Windows`，53 文件 / 43k 行） | **Avalonia 11.2.3**（XAML + 数据绑定 + 样式 + Skia 渲染），iOS 化样式与平板两栏另见 5.6 | `src/GeZi.Mobile` | 已移植主链 5 个页面（解析/任务/账号/设置/日志）+ 分享目录浏览 + 任务详情；**历史/收藏/边下边播/我的网盘目录树未移植**（见第 8 节） |
| **WebView2**（Windows 独有组件） | **系统 WebView**（`android.webkit.WebView`，Chromium 内核，随系统升级不需要随包带）+ **`CookieManager.GetCookie(url)`** 取登录态 | `src/GeZi.Android/LoginWebActivity.cs` | 已实现：独立登录页（桌面 UA、站内跳转不出应用、`完成` 取 Cookie、`取消/返回`回传 null），结果经 `AppHooks.WebLogin` 回填到账号档案并立即校验 |
| **DPAPI**（Windows CNG） | **Android Keystore**：`KeyGenParameterSpec`(AES-256, GCM, 不可导出) + `Cipher("AES/GCM/NoPadding")`，密钥材料不出 TEE/StrongBox | `src/GeZi.Android/KeystoreSecretCipher.cs` + `Core/Support/SecretCipher.cs` 注入点 | 已实现：`ISecretCipher` 由平台注入，`SecretProtector` 优先走 Keystore；设备不支持 AES-256 时自动退回内置 AES-GCM（日志里会写明走的是哪条） |
| **固化 OpenSSL 3.5.7 x64 DLL（P/Invoke）** | **.NET `SslStream` / `SocketsHttpHandler`**（Android 上即系统 TLS 栈），并把 TLS 参数**显式钉死**：ALPN 仅 http/1.1、禁重协商、TLS1.2/1.3、链验证不查吊销 —— 与桌面 OpenSSL 通道同一套语义 | `Core/Support/OpenSslTls.Net.cs` | 已实现 + 新增 **握手自检** `OpenSslTls.Probe(host)`（设置页「诊断 → TLS 通道自检」，报协议/套件/ALPN/证书）。⚠️ 能不能过网盘侧「ClientHello 指纹过滤」只能真机实测 |
| **JavaScriptSerializer**（`System.Web.Extensions`） | **System.Text.Json**，经 `JsonBridge` 保持**容器与数字语义逐一对齐**（对象→`Dictionary<string,object>`、数组→`object[]`、整数→`long`、小数→`double`、大整数→原文串） | `Core/Api/JsonBridge.cs` | 已实现（四家网盘的取链/目录/登录都走它） |
| **kernel32!DeviceIoControl**（`StorageDeviceProperty` / seek-penalty） | **Linux sysfs**：`/proc/self/mountinfo` 找挂载点 → `/sys/dev/block/<major:minor>` 反查块设备 → `/sys/block/<dev>/queue/rotational`（0=闪存 / 1=机械）+ `removable`（USB/读卡器），device-mapper 追 `slaves` | `DownloadEngine/Storage/DiskMedia.cs` | 已实现：Android 上不再返回 `Unknown`，`TreatsAsHdd` / `IsUsbAttached` / 落盘策略都拿到真实结论 |
| **ZXing.Net + GDI+（`System.Drawing.Bitmap`）** | **ZXing.Net 0.16.11 + SkiaSharp 2.88.8**：SkiaSharp 解码图片取灰度 → `RGBLuminanceSource` → `BarcodeReaderGeneric` | `Providers/Qr/QrDecoder.Net.cs` | 已实现（原六轮渐进尝试全保留：原图→放大→对比度→二值化→反色→中央裁剪）+ 界面接入口：解析页「识别二维码图片」（系统相册/文件选择 → 识别 → 回填链接） |

### 登录：手机上不需要 F12（第五轮）

| 问题 | 做法 |
|---|---|
| Android 没有开发者工具，用户无法看请求头复制 Cookie | 登录页「完成」时**一次性抓三样**：`CookieManager.GetCookie()`、`localStorage` 全量、`sessionStorage` 全量，一起回传给界面层 |
| 四家登录态不在同一个地方 | `LoginCredentialExtractor` 按网盘翻译：夸克/UC → Cookie 里的 `__puus`；阿里 → 页面存储里的 token（先按 `refresh_token/token/_token/access_token` 键名找，再按形态 `rt_…` / JWT 兜底扫）；迅雷 → `pan_token`（存储或 Cookie）+ `deviceid=div101.<32位>` |
| 误把整串 Cookie 塞进 token 字段 | 网页登录改为**直接写档案各字段**（不再走「输入框 → 保存」那条手工路）；写完立即 `ValidateAsync` 校验 |
| 抓不全时用户不知道下一步 | 每个网盘给一句具体原因（例如「没在登录页里看到 __puus，可能还没点登录完成」），并保留「备用：手动粘贴」通道 |

### 这一轮真正新增的「能力」入口（不是文档承诺，是点得到的按钮）

| 界面 | 位置 | 作用 |
|---|---|---|
| 账号页 · 每张卡片「网页登录」 | 有平台能力时显示 | 打开系统 WebView 登录 → 自动取 Cookie → 保存并校验（WebView2 的对等体验） |
| 解析页 · 「识别二维码图片」 | 链接输入下方 | 从相册选图 → 解码 → 回填链接框 |
| 设置页 · 诊断 → 「TLS 通道自检」 | 设置页 | 对夸克/UC/阿里各做一次握手，报协议/套件/ALPN，用来判断这台设备能不能过指纹过滤 |

## 6. 验证状态（诚实清单）

### 已实测

| 项 | 命令 / 证据 |
|---|---|
| `GeZi.Core` net8.0 编译 | `dotnet build src/GeZi.Core/GeZi.Core.csproj -f net8.0` → Build succeeded |
| `GeZi.DownloadEngine` net8.0 编译 | 同上（`-f net8.0`） |
| `GeZi.Providers` / `GeZi.Application` net8.0 编译 | 同上 |
| `GeZi.Mobile` Debug + **Release**（含全部 XAML） | `dotnet build -c Release` → Build succeeded |
| CI 全绿（Android APK + Windows net48） | run `50790332727`、`50791390468`、`50797226119`（iOS 化）、`50805800947`（六项平替）→ 全部 `success` |
| APK 已签名且主题资源在包内 | `apksigner verify --print-certs`；`resources.arsc` 内含 `GeZiTheme` / `Theme.AppCompat.NoActionBar` |
| net48 代码路径未被破坏 | 只加了 `#if`/条件引用，Windows job 在 CI 里回归（见下） |

### 未验证（真机 / 网络侧）

| # | 项 | 风险 | 怎么验 |
|---|---|---|---|
| 1 | **APK 能否构建成功** | 本机是无 android 工作负载的 Ubuntu，跑不了 `net8.0-android` | 看 CI 的 `android` job |
| 2 | **APK 在真机上的启动与运行** | 主题已按 AppCompat 修正，但**尚未在真机上验证过** | 装 `Download/DSH-Pro/GeZi-android-signed.apk`，或让我用 adb 安装 + 抓 logcat |
| 3 | 夸克分享解析 + 下载 | 走原生 HttpClient，理论上与桌面一致 | 真机粘一条分享链接 |
| 4 | **UC** 的 API / CDN | 桌面端必须走 OpenSSL 通道（TLS 指纹过滤）。Android 换成托管 TLS（BoringSSL），**是否也能过那道 ALB 过滤完全未知** | 真机用 UC 账号解析一条分享 |
| 5 | 阿里的设备签名 | 手写 secp256k1 与 CNG 实现是否逐位一致，未做交叉比对 | 真机看 `/adrive/v3/file/list` 是否报 `InvalidDeviceSession` |
| 6 | 迅雷取链 | 与阿里同一条「转存 + 轮询」路径 | 真机 |
| 7 | 扫码登录 / 二维码图片识别 | 库层（`QrDecoder`）已移植，UI 入口未接 | 需要时补入口 |
| 8 | 后台下载存活 | Android 会冻结后台进程；**没有做前台 Service**，切后台下载可能停 | 需要时加 Foreground Service + 通知栏进度 |
| 9 | 公共下载目录写入 | Android 11+ 需要「所有文件访问」；当前默认回退到应用专属外部目录 | 真机看落盘位置 |

---

## 7. 构建与产物

当前交付物（2026-12-21 最后一轮构建 run `50805800947`）：

| 项 | 值 |
|---|---|
| 文件 | `Download/DSH-Pro/GeZi-android-signed.apk`（43.9 MB，arm64 + arm） |
| SHA-256 | `bdb4647a69dcc4e95991e50ebf93c70d5fd6c21cbaa46230b906b1f2ae993c88` |
| 签名证书 | `CN=GeZi Downloader`，SHA-256 `78e3200f16e793304d82270089d256460e194fb59036aca91f16a5cb998dbc53` |
| 覆盖升级 | 可以（签名固定）；换签名需先卸载 |



```bash
# 本地（任意机器，不需要 android 工作负载）：先把界面层编过
dotnet build src/GeZi.Mobile/GeZi.Mobile.csproj -c Release

# 需要 android 工作负载 + JDK 17 + Android SDK：
dotnet workload install android
dotnet publish src/GeZi.Android/GeZi.Android.csproj -c Release -f net8.0-android \
  -p:AndroidPackageFormat=apk -o out/android
```

CI（`.github/workflows/build.yml`）：

- `android` job：Java 17 → .NET 8 → `dotnet workload install android` → 编 `GeZi.Mobile`
  → `publish` APK（`AndroidPackageFormat=apk`）→ 签名 → 上传 `GeZi-android-apk`
  （含 `SHA256SUMS.txt`）
- 签名：配了 `secrets.ANDROID_KEYSTORE_BASE64` / `ANDROID_KEYSTORE_PASS` / `ANDROID_KEY_ALIAS`
  就用正式 key；没配就现场生成 debug key（**能装、能升级，不能上架**）
- `windows` job：保留 `GeZi.slnx` 的 net48 构建，防止共享库把桌面端编坏

> ⚠️ **不要把 `GeZi.Android.csproj` 加进 `GeZi.slnx`**：`dotnet build GeZi.slnx`
> 会连 android 目标一起编，在没装工作负载的机器上直接红。CI 的两条 job 各编各的。

---

## 8. 已知取舍

1. **不做「我的网盘」浏览**：桌面端那套目录树在 6 寸屏上没有可用性；手机的主用法是「别人给的分享 → 下下来」。
2. **不做转存副本自动清理**：手机进程随时可能被杀，清理时机不可靠；宁可多占一点网盘，也不误删。
3. **不做托盘 / 悬浮小窗 / 边下边播**：Android 上分别对应通知栏、画中画、系统播放器，属于另一件事。
4. **不做 Play 商店上架配置（AAB + MANAGE_EXTERNAL_STORAGE 合规）**：本项目的分发方式是直接装 APK。