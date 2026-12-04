# LyoCrystal 客户端与服务端技术档案

> 用途：作为后续 Android 移植、模拟服务端、资源兼容和联调的持续技术基线，避免重复从头分析。
> 
> 档案状态：**第一版已建立**。内容区分“源码可直接确认”“当前模拟器已实现”“待验证/不可当作结论”。每次重要代码变更、实机验证或协议发现后应更新本档案。
> 
> 基线仓库：`we309608566/LyoCrystal`  
> 当前工作分支：`phase1/minimal-sim-server`  
> 本轮档案依据：该分支源码树、共享协议类、Android 资源布局/启动协调器、网络层、模拟服务端 Program 与 README。  
> 固定研究基线曾记录为 commit `f37f0f6543f05bc06b8b4e4eac1cda696cc50e9`；当前分支后续提交已继续演进，分析时必须注明实际 commit。

---

## 1. 项目目标与总原则

### 1.1 目标
把 LyoCrystal 原客户端核心移植到 Android，尽量复用原客户端的状态机、协议、场景、对象、资源与渲染代码，而不是另写一个外观相似但逻辑不兼容的简化客户端。

目标运行架构：
- Android 应用入口与平台权限/生命周期适配；
- MonoGame 作为图形运行与绘制基础；
- `Client_MonoGame.Shared` 承载共享客户端核心；
- 原版网络协议与共享 Packet 序列化类；
- 独立模拟服务端用于在正式内置服务端完成前提供可控测试数据。

### 1.2 第一阶段验收
APK 能安装启动只是构建里程碑，不等于通过验收。实际验收至少包括：
1. Android 真机启动，不黑屏、不崩溃；
2. 正确定位用户本地资源目录；
3. 读取真实地图并显示正确场景；
4. 显示真实人物模型及动作动画；
5. 触摸摇杆可连续控制移动，方向/走跑动画正确；
6. 客户端与模拟服务端完成握手、登录、选角、进图、移动包往返；
7. 服务端位置校正能被客户端正确应用；
8. 连续运行稳定。

### 1.3 资源根目录
用户手机资源目录约定为：
`/storage/emulated/0/mir2`

源码中 `MobileBootstrapCoordinator` 在 `REAL_ANDROID` 条件下将 ClientRoot 指向此目录，并调用 `Settings.ConfigureClientRoot(clientRoot)`、`Settings.Load()`，再确保可写目录和核心启动资源可用。不要把 Android 的资源根目录误设成 App 私有目录。

---

## 2. 客户端源码结构地图

关键目录与职责（按当前仓库树识别）：

| 路径 | 职责 |
|---|---|
| `Client_MonoGame.Android` | Android 平台入口、Manifest、APK 工程 |
| `Client_MonoGame.Shared/CMain.cs` | MonoGame 主循环/客户端主入口 |
| `Client_MonoGame.Shared/Maui` | MAUI/Android 托管、游戏宿主页面和启动协调 |
| `Client_MonoGame.Shared/MirScenes` | 登录、选角、游戏、预登录更新等场景 |
| `Client_MonoGame.Shared/MirObjects` | 玩家、怪物、NPC、物品、特效等游戏对象 |
| `Client_MonoGame.Shared/MirControls` | 场景控件、按钮、文本、图像、动画控件 |
| `Client_MonoGame.Shared/MirGraphics` | 图形管理、资源异步下载、微端资源辅助 |
| `Client_MonoGame.Shared/MirNetwork` | 网络连接、收发队列、心跳、包追踪 |
| `Client_MonoGame.Shared/Share` | 共享协议包、枚举、数据结构、工具函数 |
| `Client_MonoGame.Shared/UI/FairyGui` | FairyGUI UI 运行时与移动 HUD 适配 |
| `Client_MonoGame.Shared/ClientResourceLayout.cs` | 客户端资源根、路径、缓存、资源包/缺失请求管理 |
| `Client_MonoGame.Shared/BootstrapPackage*.cs` | 启动包、资源包下载、更新和运行状态 |
| `Client_VorticeDX11` | Windows/DirectX 客户端路径，适合作为原 PC 行为参照，不是 Android 交付物 |

注意：`Client_MonoGame.Shared` 已包含大量移动端 UI 文件（例如 `FairyGuiHost.Mobile*.cs`、`MobileMainHudController.cs`），不能据此推断所有触摸交互已经完成；必须沿事件绑定和运行时调用链逐项确认。

---

## 3. Android 启动与资源定位

### 3.1 已从源码确认的行为
- Android 使用 `MobileBootstrapCoordinator.ClientRoot`。
- `REAL_ANDROID` 下根目录为 `/storage/emulated/0/mir2`。
- 初始化时配置 `PackageResourceRegistry.Configure(OpenPackageStream)`。
- 随后设置客户端根目录、加载设置、创建可写资源目录、检查核心启动资源。
- 后台资源泵每秒尝试处理缺失资源请求、下载待处理资源包、应用 Bundle Inbox。
- 运行时资源路径分为 Content、Assets、Data、Map、Sound 以及 Cache/Mobile 下的运行时、包缓存、下载、地图/音频缓存等。

### 3.2 启动优先资源（源码列表）
`ClientResourceLayout` 中的启动预热优先级包含：
- Language.ini、Mir2Config.ini
- Sound/SoundList.lst、部分启动音效
- Data/Background.Lib、BuffIcon.Lib、ChrSel.Lib、MMap.Lib
- Data/Prguse.Lib、Prguse2.Lib、Prguse3.Lib、Title.Lib
- Content/hm.ttf

这是预热优先列表，不代表完整资源清单。

### 3.3 资源加载策略
当前客户端实现包含：
- 本地资源路径与运行时缓存；
- 启动资源包/Manifest；
- 缺失资源请求队列与日志；
- 资源包下载、版本状态；
- Bundle Inbox 导入处理；
- FairyGUI 发布资源加载器；
- 原有异步资源下载逻辑。

原则：优先遵循 LyoCrystal 作者原有的资源包/微端设计，先让本地资源目录兼容，不要另造不兼容的资源体系。遇到某个资源缺失，要先追踪请求、包映射、缓存与解码链路，不要立即用占位图替代。

### 3.4 必须实测的事项
- Android 版本及目标 API 下 MANAGE_EXTERNAL_STORAGE 授权流程；
- 用户拒绝权限、从系统设置返回、应用恢复时的状态；
- 目录不存在/空目录/部分资源存在时的诊断；
- 文件大小为 0、损坏、大小写差异、子目录差异；
- 本地原始 Lib/Map/Sound 与启动包资源的优先级；
- 缺失资源下载失败和重复请求去重；
- 十周年客户端资源与 LyoCrystal 预期资源体系的实际兼容程度。

---

## 4. 网络协议与包帧

### 4.1 包帧格式（源码确认）
`Packet.GetPacketBytes()` 写出：
- 2 字节 UInt16：整个数据包长度；
- 2 字节 Int16：Packet ID；
- 后续为序列化 payload。

接收端 `Packet.ReceivePacket(byte[], out extra)`：
- 数据不足 4 字节时返回 null；
- 读取长度和 ID；
- 根据 `Packet.IsServer` 决定实例化客户端包或服务端包；
- payload 长度为 `length - 4`；
- 解析后把同一 TCP 缓冲区中剩余字节返回到 `extra`。

注意：TCP 是字节流，必须处理半包与粘包。模拟服务端已有 pending buffer 累积后循环解析完整包的处理方式。客户端 Network 也有原始数据缓存与收发队列。任何重构不得假设一次 Read 对应一个完整包。

### 4.2 序列化注意事项
- 使用 C# BinaryReader/BinaryWriter。
- 字符串使用 BinaryWriter.Write(string) / BinaryReader.ReadString() 的 .NET 7-bit 长度前缀格式，不是固定长度 UTF-8 字符串。
- 字段顺序、数值宽度、枚举底层 byte/short 必须严格沿用共享 Packet 类。
- 部分包支持压缩，Packet 基类根据 Compressed 属性决定压缩/解压；不要忽略压缩包路径。
- 最稳妥做法：模拟端直接引用 Shared 中的原 Packet 类，不手写重复协议结构。

### 4.3 客户端连接层
`MirNetwork/Network.cs` 中可见：
- TcpClient，NoDelay=true；
- 异步连接；
- 发送/接收队列；
- 连接状态与超时；
- 自动重连相关计时；
- 后台 KeepAlive；
- Packet Trace 队列、批量刷日志与日志轮转；
- 原始数据缓存用于组包。

另有 `SocketClient.cs`，但当前主网络路径应优先追踪 `Network.cs` 的真实调用链，不要误把辅助 SocketClient 当成主连接实现。

---

## 5. 协议阶段与已知包 ID

### 5.1 阶段机
已从客户端和模拟端行为确认的最小阶段：
1. Connected：TCP 建连，服务端发 Connected；
2. Login：客户端版本握手成功后进入登录；
3. Select：登录成功，客户端收到角色列表；
4. Game：客户端选择角色并开始游戏。

客户端还存在更完整的 `GameStage` 与各类阶段校验；模拟端当前仅实现第一阶段所需的子集。

### 5.2 常用服务端包 ID（当前研究记录）
| ID | 包名 | 方向 |
|---:|---|---|
| 0 | Connected | Server → Client |
| 1 | ClientVersion | Server → Client |
| 7 | Login | Server → Client |
| 9 | LoginSuccess | Server → Client |
| 14 | StartGame | Server → Client |
| 17 | MapInformation | Server → Client |
| 21 | UserInformation | Server → Client |
| 23 | UserLocation | Server → Client |
| 24 | ObjectPlayer | Server → Client |
| 27 | ObjectTurn | Server → Client |
| 28 | ObjectWalk | Server → Client |
| 29 | ObjectRun | Server → Client |
| 32 | NewItemInfo | Server → Client |

以上 ID 是本项目此前研究记录中的常用 ID；任何新增协议实现前，仍应以当前分支 `Share/Enums.cs` 与 `Packet.cs` 的枚举/映射为最终依据，不要仅凭本表编写代码。

### 5.3 常用客户端包 ID（当前研究记录）
| ID | 包名 | 方向 |
|---:|---|---|
| 1 | ClientVersion | Client → Server |
| 7 | Login | Client → Server |
| 14 | StartGame | Client → Server |
| 10 | Turn | Client → Server |
| 11 | Walk | Client → Server |
| 12 | Run | Client → Server |

移动请求的 payload 当前确认是 Direction byte；完整字段仍以 ClientPackets.cs 为准。

### 5.4 握手与登录
当前模拟服务端按以下方式工作：
- 接入 TCP 后发送 `ServerPackets.Connected`；
- 收到 `ClientPackets.ClientVersion` 后发送 `ServerPackets.ClientVersion(Result=1)`；
- 收到登录包后（测试模式不校验账号密码）发送 `LoginSuccess`，带一个预置 `SelectInfo`；
- 阶段转为 Select；
- 收到选角/StartGame 请求且角色索引匹配后转为 Game。

版本 Hash 当前由模拟端接受而不校验。这仅适用于测试，不能视为正式服务端的安全或版本策略。

### 5.5 进图初始化
当前模拟端 README 描述 StartGame 后发送：
- StartGame(Result=4)
- MapInformation
- UserInformation
- TimeOfDay

客户端真实 `StartGameSuccess()` 此外会发出若干请求/初始化动作，研究记录包括 GetItemInfo、GetMapInfo、GetUserInfo、Spawned、SendBaseStats、GetObjectsPassive 等。必须继续核对完整 StartGameSuccess 调用链和客户端等待条件；模拟端当前包集合不能宣称已覆盖完整正式游戏初始化。

---

## 6. 角色、地图与移动

### 6.1 角色数据
登录成功角色列表至少涉及：
- Index、Name、Level、Class、Gender、LastAccess；
- 完整角色/进游戏数据还涉及地图、坐标、出生点、方向、HP/MP、背包、装备、技能、基础属性等。

实际字段布局由 `SelectInfo`、`UserInformation` 等共享类型定义决定。模拟端当前只返回一个预置角色，满足单角色进图测试，不代表角色创建、删除、存档系统已经实现。

### 6.2 地图信息
MapInformation 已知字段（需继续逐字段核对当前 packet 类）：
- MapIndex Int32
- FileName string
- Title string
- MiniMap UInt16
- BigMap UInt16
- Lights byte
- flags byte
- MapDarkLight byte
- Music UInt16
- WeatherParticles UInt16

客户端根据 MapInformation 的 FileName/Index 解析本地地图路径；当前模拟器默认值须与 Android 本地资源一致。客户端会为地图文件名补充 .map，因此协议 FileName 应按源码约定传不带扩展名的值（示例为 `0`）。

### 6.3 已记录的地图样本与解析风险
当前模拟端 README 记录：用户资源仓库中曾检查到 `Map/0.map`，约 700×700 格，52 字节头部，随后每格 12 字节，分类为 Type 0。此信息是针对当时检查的具体样本，不可推广到所有版本地图。
- 客户端 Type 0 读取 door index 的 cell 偏移为 +6；
- 模拟端曾发现自己的 Type 0 walkability 读取检查 +8；
- 两者语义存在差异，碰撞/门逻辑必须对照客户端与真实样本核实。
- 模拟器当前故意不读取地图文件，也未启用服务端 MAP 碰撞解析。

不得在未拿到目标地图二进制样本并对照 reader 代码前，擅自更改 Type 0/Type 100 字段偏移。

### 6.4 移动请求与校正
客户端发出：
- Turn（方向）
- Walk（方向）
- Run（方向）

模拟服务端目前：
- 接收 Turn/Walk/Run；
- 按方向推进模拟坐标；
- 回发权威 UserLocation；
- 记录包类型、阶段与坐标；
- 尚未做真实 MAP 阻挡、门、不可走格、对象碰撞和路径验证。

移动第一阶段目标是验证触摸输入 → 客户端移动请求 → TCP → 服务端处理 → UserLocation → 客户端位置校正链。之后才补地图可走格与碰撞规则。摇杆连续控制和移动平滑度必须在 Android 真机上实测，不能只凭协议自测判定通过。

---

## 7. 模拟服务端现状

工程：`Tools/Phase1SimServer`

### 7.1 设计
- 独立 .NET 工程；
- 引用原仓库 Shared 协议类；
- 使用原 Packet 序列化/反序列化；
- TCP 监听所有网卡；
- 默认端口 7000；
- 以每连接独立处理任务运行；
- 输出连接、阶段、包 ID/类型和移动坐标日志；
- 支持 `--self-test` 做共享协议序列化/解析自测。

### 7.2 当前已实现范围（按 README/Program）
- Connected；
- ClientVersion 接受；
- 测试登录与单个预置角色；
- StartGame 与地图/用户初始化包；
- KeepAlive 回显；
- Turn/Walk/Run 方向请求；
- UserLocation 坐标反馈。

### 7.3 当前不具备
- 真实账号认证/账号数据库；
- 正式角色持久化；
- 地图碰撞、门、阻挡、动态对象校验；
- 怪物/NPC/刷新/掉落/背包等完整游戏世界模拟；
- 正式服务器安全、限流、反作弊与完整异常处理。

模拟端是客户端联调工具，不是已经完成的内置服务端。

### 7.4 连接配置
客户端配置文件位于：
`/storage/emulated/0/mir2/Cache/Mobile/Runtime/Mir2Config.ini`

示例：
```ini
[Network]
UseConfig=true
IPAddress=192.168.1.20
Port=7000
```
- 真机：填运行模拟器电脑的局域网 IP；
- Android Emulator：通常使用宿主机映射地址 10.0.2.2；
- Windows 同机：127.0.0.1；
- 主机防火墙需允许 TCP 7000。

---

## 8. 资源格式与外部参考

此前研究中记录的 jootm2 资源加载器参考：
- WIX 索引结构的初步观察为 44 字节 header + 4 字节索引数量 + 32 位 offset array；
- WIL 图像解码涉及图像头、尺寸、偏移、像素格式，曾观察到 8 位索引色/RGB565 分支；
- 支持 HTTP Range、请求去重、并发下载；
- MAP 解析、等距坐标换算、地图图层渲染应分层设计。

这些是对参考实现的研究笔记，不等于 LyoCrystal 已采用同样格式。尤其不能把其他客户端的 WIX/WIL/MAP 偏移直接套入 LyoCrystal。所有格式结论应由目标文件样本 + 目标源码 reader 双重验证。

---

## 9. 构建与交付记录

### 9.1 Android workflow
文件：`.github/workflows/phase1-android-client-build.yml`

当前工作流大致步骤：
1. Windows runner；
2. Java 21；
3. .NET 11 Preview；
4. `dotnet workload install maui-android`；
5. restore Android 项目，RID android-arm64；
6. publish net11.0-android Release APK；
7. 收集 APK 与 binlog；
8. 上传 Artifact。

发布命令包含：
`-p:AndroidPackageFormat=apk`、`-p:MobileBootstrapAssetMode=Micro`、`-p:ArchiveOnBuild=false`。

### 9.2 已记录修复
- Android 最低支持版本由 21 调整为 24，以解决 SDK 37.2.31 的 XA4216 minimum API 24 错误；
- workflow concurrency 的 `cancel-in-progress` 设为 true，避免同一 ref 的旧任务长期占用并发组；
- Android 启动路径使用 MobileBootstrapCoordinator.ClientRoot，而不是默认 AppDataDirectory；
- Manifest 加入外部存储管理权限声明；权限返回后的恢复逻辑曾修正。

### 9.3 构建状态纪律
过去 Run #11 曾实际失败于 XA4216；Run #13 被取消；Run #15 曾被报告正在执行，但日志接口出现过 404。**这些属于历史快照，不是当前实时状态。**
每次用户问结果必须重新查询 Actions；只有 Artifact 中实际存在非零 APK 文件才可报告 APK 已生成。只有真机安装和验收完成，才可报告阶段通过。

---

## 10. 已确认与待办事项清单

### 已从源码/现有实现确认
- [x] 共享 Packet 基类定义长度/ID/payload 帧格式；
- [x] Packet parser 返回剩余字节，TCP 粘包/半包需循环处理；
- [x] Android 资源根在 REAL_ANDROID 下为 /storage/emulated/0/mir2；
- [x] 客户端具有启动包、缺失资源队列、下载/缓存/诊断机制；
- [x] 主网络路径包含 TCP、收发队列、心跳和包追踪；
- [x] 现有独立模拟服务端复用 Shared Packet 类；
- [x] 模拟服务端具备握手、测试登录、角色、进图、心跳和基础移动响应；
- [x] 模拟服务端当前移动不做地图碰撞校验。

### 待继续源码追踪/验证
- [ ] 当前分支每个 Packet ID 与 enum 的逐项核对，建立完整双向协议表；
- [ ] ClientVersion Hash 的真实生成和校验逻辑；
- [ ] 登录、选角、StartGame 的完整客户端状态机和必要包顺序；
- [ ] UserInformation、MapInformation 等所有字段的精确布局；
- [ ] GameScene 地图加载、地图偏移、等距坐标和相机跟随；
- [ ] PlayerObject 的动作帧、方向、走跑速度与动画时序；
- [ ] 触摸摇杆控件事件是否真正接入 Turn/Walk/Run；
- [ ] Type 0/Type 100 地图格式用真实样本验证；
- [ ] 十周年素材对 LyoCrystal 资源布局/Lib/Map/UI 的兼容报告；
- [ ] 模拟端地图碰撞、门和可走格；
- [ ] 实机截图、移动录像/日志、网络往返测试；
- [ ] 正式内置服务端架构与模拟器之间的复用边界。

---

## 11. 后续协作规则

1. 先读本档案，再读对应源码；已确认事项不重复从零分析。
2. 新结论必须标记来源：源码文件/方法、真实资源样本、构建日志、真机测试。
3. 区分“源码已确认”“模拟器当前实现”“理论推断”“实机已验证”。
4. 协议字段和地图偏移不允许凭经验猜测。
5. 每次改动记录 commit SHA、文件、原因、测试结果和遗留问题。
6. 不把 APK 构建成功当作客户端验收成功。
7. 不为制造构建活动而重复提交无意义改动或触发重复 workflow。
8. 后续把完整服务端复刻作为独立阶段：先复用协议与数据模型，再逐步加入世界模拟、持久化、地图逻辑、怪物/NPC/物品和脚本系统。

---

## 12. 重要源码入口

- `Client_MonoGame.Shared/Share/Packet.cs`
- `Client_MonoGame.Shared/Share/ClientPackets.cs`
- `Client_MonoGame.Shared/Share/ServerPackets.cs`
- `Client_MonoGame.Shared/Share/Enums.cs`
- `Client_MonoGame.Shared/MirNetwork/Network.cs`
- `Client_MonoGame.Shared/ClientResourceLayout.cs`
- `Client_MonoGame.Shared/Maui/Services/MobileBootstrapCoordinator.cs`
- `Client_MonoGame.Shared/MirScenes/LoginScene.cs`
- `Client_MonoGame.Shared/MirScenes/SelectScene.cs`
- `Client_MonoGame.Shared/MirScenes/GameScene.cs`
- `Client_MonoGame.Shared/MirObjects/PlayerObject.cs`
- `Client_MonoGame.Shared/MirObjects/MapObject.cs`
- `Tools/Phase1SimServer/Program.cs`
- `Tools/Phase1SimServer/README.md`
- `.github/workflows/phase1-android-client-build.yml`

档案维护位置：`Docs/TECHNICAL_ARCHIVE_CLIENT_SERVER.md`
