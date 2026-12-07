# CS2 网吧一键优化（CS2Opt.exe）

单文件绿色版，无安装、无依赖（只用系统自带 .NET Framework 4.x）。双击运行自动请求管理员权限。

> **这是源码仓库。** 里面不含任何云端密钥、登录态或签名私钥：
> `cs2opt-cloud.ini`（真实配置）、`auth.dat`、`cred.dat`、`.supabase/`、`cache/`、`dist/` 全部在 `.gitignore` 里。
>
> 想直接跑起来？先看 **[docs/部署指南.md](docs/部署指南.md)** —— 从建 Supabase 项目、执行 `db/schema.sql`、
> 填自己的 anon key，到编译 exe、灌选手数据、配每周自动同步，一条龙。

```
CS2Opt.exe          主程序（约 195 KB，build.ps1 产出）
CS2Opt-sync.exe     云端同步器（同一份源码，无 UAC 要求，抓取+上传用）
build.ps1           编译脚本（系统自带 csc.exe，不需要 VS/SDK）
pack-dist.ps1       打成可分发的客户端 zip（白名单拷贝 + 敏感件自检）
db\schema.sql       云端数据库完整 DDL（表 / RLS / 函数 / 触发器 / 存储桶）
docs\部署指南.md    从零部署：自建 Supabase、编译、邀请码、数据同步
ui\index.html       全部界面（WebView2 加载的单页应用）
src\Program.cs      主程序源码（730 覆盖 / 鼠标 / NVIDIA）
src\ProSettings.cs  职业选手设置源码（prosettings.net 抓取与写入）
src\Cloud.cs        云端客户端（配置 / 认证 / 选手 / 收藏，纯 HTTP，不碰本地文件）
src\WebUi.cs        WebView2 宿主与 JS↔C# 桥（命令分发）
src\Ops.cs          730 上传/下载、备份、应用选手设置
src\Pack.cs         配置包打包与校验（sha256 / 签名）
src\TeamScan.cs     战队页扫描，生成候选选手清单
src\app.manifest    UAC 清单（requireAdministrator）
cs2opt-cloud.ini.example   云端配置模板（复制成 cs2opt-cloud.ini 再填值）
Microsoft.Web.WebView2.*.dll + WebView2Loader.dll    WebView2 SDK 依赖
```

运行后生成：
- `log.txt` —— 每步的成功/失败
- `backup\<时间戳>\<账号ID>\<相对路径>` —— 被覆盖前的原文件备份（**故意放 exe 目录**，放 730 里会被 Steam 云同步顶上去）
- `backup\pro_<时间戳>\` —— 应用职业选手设置前的 vcfg / cs2_video.txt / autoexec.cfg 备份
- `cache\` —— 选手列表与选手页快照（断网时自动回退到缓存）

---

## 一、覆盖 730（支持整个 730 目录）

### 覆盖范围三档（界面下拉框 / 命令行 `--scope`）

| 档位 | 源包结构 | 结果 |
|---|---|---|
| **自动识别**（默认） | 含 `local\` → 源即 730 根 | 整个 `730\` 覆盖 |
| | 含 `730\local\` → 自动剥掉 `730\` 这层 | 整个 `730\` 覆盖 |
| | 纯 cfg 文件集（无 `local\`） | 只覆盖 `730\local\cfg\` |
| **整个 730（源即 730 根）** | 任意 | 源内所有文件按原相对路径落到 `730\` |
| **仅 local\cfg** | 任意 | 只覆盖 `730\local\cfg\` |

**点「预览落点」可以先看清楚每个文件会落到哪**，再决定执行：

```
源目录 ：D:\CS2配置一键优化\cfg\730
识别为 ：自动识别 → 写入位置 730\
目标   ：d:\steam\userdata\1240281137\730
账号   ：1240281137（当前）
共 20 个文件，将写入：

  local\cfg\config.cfg   →   ...\730\local\cfg\config.cfg
  remote\x.vcfg          →   ...\730\remote\x.vcfg
  ...

目标 730 当前已存在，覆盖为合并覆盖（不会删除包里没有的文件）
```

**多余的 `730` 层会自动剥掉**：如果源包里不小心多套了一层（`cfg\730\730\local\...`），相对路径就会以 `730\` 开头，程序会把源根下移一层重算，最多剥 3 层，并在日志里留痕。这样不会再出现「730 里又套一个 730」或者整包被塞进 `local\cfg\730\...` 的情况。

你现在放在 `cfg\` 里的就是**完整 730 结构**（`cfg\730\local\...` + `cfg\730\remote\...`），点「一键执行」就是整包覆盖，`730` 这个目录名不会被多套一层。

**实测（用你这份 20 文件的真实包）**
```
配置来源：D:\CS2配置一键优化\cfg\730（20 个文件）
自动识别 → 写入位置 730\
账号 1240281137：写入 20/20 个文件，备份 1 个原文件 → d:\steam\userdata\1240281137\730
落位校验：目标 20 个文件，缺失 0 个
```
`730\remotecache.vdf`、`730\remote\cfg\cs2_preferred_items.txt` 这类根目录文件也都落在正确层级。

### 账号定位（不写死盘符、不写死账号）

1. `HKCU\Software\Valve\Steam\SteamPath`（`d:/steam` 这类正斜杠会规范化）
2. 取不到就退：`SteamExe` 取目录 → `HKLM\SOFTWARE\WOW6432Node\Valve\Steam\InstallPath` → `HKLM\SOFTWARE\Valve\Steam\InstallPath`
3. `AutoLoginUser` + `<Steam>\config\loginusers.vdf` 反查 SteamID64
4. `userdata` 目录名是 **32 位账号 ID**，不是 SteamID64：`accountId = SteamID64 - 76561197960265728`（本机实测 `76561199200546865 → 1240281137`）。两个名字都试，匹配不上且 userdata 只有一个目录时自动回退
5. 目标：`<Steam>\userdata\<账号>\730\`
6. 勾「覆盖全部账号」→ 遍历 `userdata` 下所有数字目录

缺 Steam、缺 userdata、缺 730（该账号没跑过 CS2）、源包为空 —— 都弹窗明确报错，不静默。

### 备份策略

- 只备份**会被覆盖的**同名文件，保持相对路径
- 单文件 > 32 MB 或总量 > 2 GB 的跳过备份，只记日志（整个 730 里可能躺着几百 MB 的 `ugc` 工坊缓存）
- 时间戳到毫秒，连跑多次不会复用同一备份目录

### 三个必须知道的坑

1. **Steam 云会顶回去** —— `730\local` 参与云同步。覆盖前完全退出 Steam 与 CS2；覆盖完再让旧客户端写一遍就白干了。
2. **跨账号覆盖** —— `730\remote\`、`remotecache.vdf` 与账号的云存档状态绑定。往「全部账号」整包覆盖后，其他账号首次登录可能弹云同步冲突。多账号机器建议只覆盖当前账号，或先在母盘上统一。
3. **`cs2_video.txt` 含硬件相关项** —— 里面写着 `VendorID` / `DeviceID` / 分辨率 / 刷新率。包来自另一张显卡的机器时，视频设置可能不匹配甚至进不了游戏。只换 cfg（`仅 local\cfg` + 不带 `cs2_video.txt`）可以规避。

---

## 二、关闭「提高指针精确度」

写 `HKCU\Control Panel\Mouse` 并立即刷新，无需注销：

| 值 | 设为 |
|---|---|
| `MouseSpeed` | 0 |
| `MouseThreshold1` | 0 |
| `MouseThreshold2` | 0 |

刷新走 `SystemParametersInfo(SPI_SETMOUSE, 0, {0,0,0}, SPIF_UPDATEINIFILE|SPIF_SENDCHANGE)`，写完回读校验。

**还原卡提醒**：这项在 `HKCU`，还原策略下重启即回滚。长期生效只能改**无盘母盘**（母盘跑一次再下发），或在还原软件里排除该项。程序执行完会明确提示。

---

## 三、NVIDIA 着色器缓存 = 无限制

不走界面自动化、不猜注册表，直接调 **NVAPI 的 DRS 接口**写驱动全局 Profile —— 控制面板本人在用的同一套接口。

- `nvapi_QueryInterface`（导出名小写，大小写敏感）→ `DRS_CreateSession / LoadSettings / GetBaseProfile / SetSetting / SaveSettings / GetSetting` 回读校验
- 设置 ID：`0x00AC8497` = Shader Cache Size → `0xFFFFFFFF`（无限制）；`0x00198FFF` = Shader Cache Enable → `1`
- `SetSetting` 用经典 ID `0x577DD202`，失败自动换新版 `0x8A2CF5F5` 重试
- 结构体按 `NVDRS_SETTING` v1 精确布局（`version = sizeof | 1<<16`，两个 4100 字节 union），32/64 位分别加载 `nvapi.dll` / `nvapi64.dll`

**实测（RTX 3050 Laptop / 驱动 31.0.15.5186）**：写 1GB → 回读 1GB；写 Unlimited → 回读 Unlimited；进程重启后复读仍为 Unlimited（已持久化进 `nvdrsdb0.bin`）。

**兼容性**
- 该设置项是 R440 之后驱动才有的；更老驱动返回非 0 → 日志记错误码并提示驱动过旧，不做无效写入
- 新版 **NVIDIA App** 的 UI 有缓存，刚写完可能显示旧值，重启控制面板或电脑后再看；回读走的是驱动真实值，不受 UI 缓存影响
- 无 N 卡 → `NvAPI_Initialize` 返回非 0，明确提示并跳过，不影响另外两项
- 只看不写：`CS2Opt.exe --probe`

---

## 四、职业选手设置（Crosshair / Viewmodel / Video）

界面第二个页签「职业选手设置」，数据实时来自 [prosettings.net](https://prosettings.net/)。

### 数据怎么取

- **选手列表**：抓 `prosettings.net/lists/cs2/`，缓存到 `cache\players_cs2.txt`
  - 列表页正文是表格，**一行里同时有战队链接和选手链接**，所以一次请求就把「选手 ↔ 战队」全量映射拿到了，不用逐个抓选手页
  - 缓存格式 `slug<TAB>team`；断网时直接用缓存
  - **这张表只收录 100 位主力选手**。rain（100 Thieves）、device（100 Thieves）、s1mple（BC.Game）这类不在表里 —— prosettings 自己的站内搜索能搜到，说明页面存在，只是没进这张表
- **列表没收录的选手**：搜索框输入任意选手名（如 `rain`），列表底部会出现「＋ 抓取 rain（不在列表，点此直接获取）」，点一下即抓选手页、显示真实战队，并**写回缓存**，下次就在列表里了
- **自动补全**：列表加载后会后台抓一遍「有名字但没战队」的选手（如 s1mple、coldzera），补上战队并写回缓存，这样按战队搜也能搜到；抓完发现页面根本没有 CS2 数据的条目（如 aspas，VALORANT 选手）会从列表里剔除
- **选手 slug 校正**：prosettings 的菜单里存在错误拼写，`dev1ce` 实际只有 `device`。程序内置别名表，抓列表、读缓存、手动输入都会自动纠正到 `device`，缓存里的 `dev1ce` 条目也会被合并掉。
- **选手数据**：抓 `prosettings.net/players/<选手>/`，按 `<section id="...">` 分段解析：
  - `cs2_crosshair` → 25 个 `cl_crosshair*` 参数（页面里每条都带 `data-field="<convar 名>"`，不是猜的）
  - `cs2_viewmodel` → `viewmodel_fov` / `offset_x/y/z` / `cl_usenewbob`
  - `cs2_bob` → `cl_bob_lower_amt` / `bobamt_lat` / `bobamt_vert` / `cl_bobcycle`
  - `cs2_video_settings` + `advanced_video` → 分辨率、宽高比、显示模式、V-Sync、MSAA、阴影/纹理/着色器/粒子/AO/HDR/FSR 档位
- **网络**：先直连，失败再走系统代理（实测某些代理对 prosettings 会 SSL 失败，直连正常）。断网时自动回退到 `cache\` 里的页面快照，并在界面标明「本地缓存」。

### 怎么应用（两条通道，都写）

| 通道 | 写入位置 | 生效时机 |
|---|---|---|
| **convar 存档**（主） | `730\local\cfg\cs2_user_convars_0_slot0.vcfg` | 重启 CS2 后自动加载 |
| **cfg 命令**（辅） | `730\local\cfg\cs2opt_<选手>.cfg` + `autoexec.cfg` 里挂 `exec` | 游戏控制台 `exec cs2opt_<选手>` 立即生效 |
| **视频设置** | `730\local\cfg\cs2_video.txt` | 重启 CS2 |

> **新界面（第七节的 WebView2 页面）不走这条写文件的通道**：准心和持枪视角改成「复制就能用」的两种东西，只有视频设置还写文件。详见七、界面（WebView2）里的「交互改动」。

vcfg / cs2_video.txt 都是 `"键"\t\t"值"` 的 KeyValues 结构，程序做**原地更新**：已有键改值、缺的键插到块尾，不动其他内容，改前备份到 `backup\pro_<时间戳>\`。

### 写入安全性（回归测试覆盖）

- **新增键插在 `"convars"` 块内**：vcfg 是 `"config"{ "convars"{ ... } }` 两层结构，插错到外层游戏读不到。程序按花括号深度匹配 `"convars"` 的闭合位置，实测 5 个新增键全部落在块内。
- **布尔值按原存档类型写**：`cl_crosshair_t` 原值是 `false` → 写 `false`；`cl_crosshair_drawoutline` 原值是数字 `2` → 写 `0` 而不是 `false`（数值型 convar 把 `true` 解析成 0，类型不一致会静默失效）。
- **旧 convar 名归一化**：prosettings 上部分选手（目前测到 **broky**）的页面仍是 CS:GO 旧键名，直接写等于没改。程序在解析后统一改名：

  | 旧键（游戏已废弃） | 新键（CS2 实际读取） |
  |---|---|
  | `cl_crosshairsize` | `cl_crosshair_length` |
  | `cl_crosshairthickness` | `cl_crosshair_thickness` |
  | `cl_crosshairgap` | `cl_crosshair_gap` |
  | `cl_crosshairalpha` | `cl_crosshaircolor_a` |
  | `cl_crosshaircolor` = Red/Green/… | 展开成 `cl_crosshaircolor_r/g/b` |
  | `cl_crosshairusealpha` / `cl_fixedcrosshairgap` / `cl_crosshairgap_useweaponvalue` | 无 CS2 对应项，丢弃 |

- **目标存档里的旧键不动**：实测两份真实存档（同一台机器前后两次设置）证明，游戏仍在同步派生旧键 ——
  `cl_crosshairsize = cl_crosshair_length × 0.2`、`cl_crosshairthickness = cl_crosshair_thickness × 0.1`
  （实测 `length=5 → size=0.999999`、`thickness=1 → thickness_old=0.1`，完全吻合）。
  所以程序只写新键，**不删除也不改写旧键**，留给游戏自己维护，避免删掉后被默认值回填。
- **不误伤其他配置**：实测 donk 全量应用后，非准星键 **72 个 → 0 改动 0 删除**；`cs2_video.txt` 33 键只改 9 个值、0 删除。
- **结构合法**：写入后花括号配平、无重复键。

### 实测（格式兼容）

```
broky（旧格式页面）: 4 个旧键自动改名 + 3 个无对应项丢弃 + 3 个目标机旧键清理
    → 写入 cl_crosshair_length=2 / cl_crosshair_thickness=1 / cl_crosshair_gap=-3 / cl_crosshaircolor_a=200
donk / m0NESY / niko（新格式）: 无回归，25~30 行 crosshair 命令零旧键
```

### 实测（donk / m0NESY / ZywOo）

```
抓取 donk 成功，队伍 Team Spirit
Crosshair 25 项 / Viewmodel 5 项 / Bob 4 项 / Video 20 项
convars 存档更新 18 项
cs2_video.txt 更新 9 项
autoexec.cfg 已挂载 exec cs2opt_donk
共写入 27 项
```
二次应用同一选手：`更新 0 项`（幂等，autoexec 标记块不会重复堆叠）。

解析结果与 donk 官方 config zip 交叉验证一致：`cl_crosshairstyle=4`（页面显示 "Static Cross"）、`cl_crosshaircolor_r/g/b=0/255/255`、`cl_crosshair_gap=1`、`viewmodel_fov=68`、`cl_bobcycle=0.98`。

### 三个必读限制

1. **必须在 CS2 关闭时应用**。游戏运行时退出会把内存里的 convar 写回存档，等于白改。程序检测到 `cs2.exe` 进程会直接中止并提示。
2. **视频设置里的档位数字是推导的**。`cs2_video.txt` 里的画质是纯数字、官方没公开档位对照，程序按 CS2 菜单下拉顺序映射（0 起）：阴影 `Low|Medium|High|Very High → 0|1|2|3`（有社区佐证），其余同理。映射不上的项会在结果里列成「未写入，需游戏内手动设置」，不会瞎写。
3. **分辨率/显示模式跨机器有风险**。选手常用 1280x960 / 4:3，套到不支持该模式的显示器上会黑屏或拉伸异常。所以视频项默认**不勾选**，勾了会二次确认。

### HDR 不自动套用（重要）

`setting.videocfg_hdr_detail` **不会被写入**。这项跟显示器 HDR 能力、系统 HDR 开关绑定：选手开了 HDR 不代表你的屏支持，硬套过去会让整片画面灰白发亮，而且游戏内亮度压到底也救不回来（HDR 的色调映射在系统和驱动层）。

之前的版本会把 `-1`（关闭）写成 `0`（Quality）＝ 直接给你开 HDR，症状就是「发白、降亮度只能降一点点」。现在这项只显示、不写入，需要的话在游戏内自己开。

**已经把画面搞白的，两种修法**：
- 点界面上的「**回滚视频设置**」→ 自动把最近一次 `backup\pro_*` 里的 `cs2_video.txt` 还原回去（会先存一份 `.beforeRollback`）
- 或游戏内「视频设置 → 高级 → 高动态范围」改回关闭

### 界面操作

1. **搜索框支持选手名和战队名**：输 `donk` 出选手，输 `Spirit` 出全部 Team Spirit 选手，输 `Vitality` 出全队；匹配不区分大小写，右侧状态栏显示「匹配 N 位」
2. 左列表点选 → 右侧显示该选手全部参数（列表项形如 `donk · Team Spirit`）
3. 勾选 **准心** / **持枪视角** / **视频设置**
4. 「应用到当前账号」→ 自动定位当前登录账号的 `730\local\cfg` 并写入
5. 「复制命令」→ 整段 convar 命令进剪贴板，游戏控制台直接粘贴（不写文件的应急通道）

实测（搜 `Spirit`）：
```
匹配 5 位 → donk · Team Spirit / magixx / sh1ro / tn1r / zont1x
```
实测（搜 `rain`，列表没收录）：
```
＋ 抓取 rain（不在列表，点此直接获取）→ 点击后：选手 rain  队伍 100 Thieves，25 项准星参数
并写回缓存，此后列表里直接有 rain · 100 Thieves
```
启动时自动补全（首次运行后台跑一次，约 5 秒）：
```
device → 100 Thieves       ← 列表里原本是错误拼写 dev1ce，已校正
s1mple → BC.Game
coldzera → Free Agent
aspas（VALORANT 选手，页面无 CS2 数据）→ 从列表剔除
```

### 网络错误怎么区分

抓失败时不会一律说"网络不通"，按 HTTP 状态分：

| 情况 | 提示 |
|---|---|
| 403 / 429 | 请求过于频繁被限流，等 1~2 分钟再试（多台机器共用出口 IP 时容易触发） |
| 404 | 该选手页面不存在 |
| 超时 | 访问超时，稍后重试或改用缓存页 |
| DNS/连接失败 | 这台机器外网不通 |

列表和抓过的选手页都有缓存，断网时自动回退，不会白屏。

---

## 五、云端选手数据（Supabase）

选手数据不再由每台客户机各自去抓 prosettings.net，而是抓一次存云端，所有机器从云端读。网吧一百台机器共用出口 IP 时互相把对方打到 403/429 的问题就此消失（见第二节那张状态码表）。

### 配置

exe 同目录放 `cs2opt-cloud.ini`，可以随 exe 一起发给别人：

```ini
SUPABASE_URL=https://xxxxxxxxxxxx.supabase.co
SUPABASE_ANON_KEY=eyJhbGciOiJIUzI1NiIs...
```

`service_role` **不写在这份 ini 里**。同步器会去找同目录的 `service.txt`（只放在你自己的机器上）。anon key 泄漏不要紧——真正决定权限的是行级安全策略：

| 身份 | players 表 | 说明 |
| --- | --- | --- |
| 匿名（anon key，未登录） | 只读 | 发出去的客户端靠这个读选手库 |
| 已登录账号 | 可读 + 可插入/覆盖 | 界面点「从 prosettings 抓取」，用自己的 token 直接覆盖云端 |
| 管理员（`is_admin()` 为真） | 额外可删除 | 清理错误行 |

也就是说**任何登录账号都能覆盖选手数据**，这换来的是「客户端自己点一下就能把某位选手刷成最新」。要收紧就把 `players auth insert/update` 换成白名单策略，见 `db/schema.sql` 里的注释。

### 注册闸门：邀请码

注册必须带邀请码，闸门在数据库侧（`auth.users` 上的 `BEFORE INSERT` 触发器 `trg_check_invite`），绕过客户端直接打 Auth API 也拦得住。

- 初始码由 `db/schema.sql` 插入：`CS2OPT-2026`（500 次）
- 管理员在客户端「一键优化」页的 **⑥ 邀请码** 卡片里查看当前码，点「重新生成」立即作废旧码并生成新的 `CS2OPT-XXXX-XXXX`
- 命令行/控制台管理见 [`docs/部署指南.md`](docs/部署指南.md) 第六节

### 同步

```bat
CS2Opt-sync.exe --sync-to-cloud                列表页的全部选手（约 105 位活跃选手）
CS2Opt-sync.exe --sync-to-cloud --from-list    全量：按 cache\teams-cs2.txt 的 763 位清单重抓
CS2Opt-sync.exe --sync-to-cloud --only donk    只同步一位（调试用）
CS2Opt-sync.exe --sync-to-cloud --limit 5      只同步前 5 位（首次验证用）
CS2Opt-sync.exe --sync-to-cloud --if-stale 7   云端数据不到 7 天就直接退出（计划任务用这个）
```

> 想要「所有有战队的选手」（含替补，约 760 位）必须带 `--from-list`，清单来自 `--sync-all --teams-only` 扫出来的 `cache\teams-cs2.txt`。不带它只抓 prosettings 列表页那 105 位活跃选手。

`--if-stale N` 会先查云端最新 `updated_at`，没过期就打印一行退出，**耗时不到 1 秒**。计划任务请用它——选手换准星是新闻事件，不是日更，没必要每天抓 104 个页面。

同步器没有 UAC 清单，**不需要管理员权限**，可以直接丢进计划任务：

```bat
schtasks /create /tn "CS2Opt cloud sync" ^
  /tr "\"C:\Tools\CS2Opt\CS2Opt-sync.exe\" --sync-to-cloud --if-stale 7" ^
  /sc daily /st 04:00 /ru SYSTEM
```

实测（2026-12-05）：**104/105 位成功，用时约 2 分钟，全程零限流**。唯一失败的 `aspas` 是 VALORANT 选手，页面没有 CS2 数据，属预期。串行抓取，每 5 位停 1.5 秒，别调快。

**不需要 Playwright / 无头浏览器**。带真实 Chrome UA + `Accept-Language` 的普通 `HttpWebRequest` 就能过 prosettings 的 Cloudflare——实测本机直连 200，而机房 IP 裸请求会被挡成 403。所以同步器放在你自己的电脑上跑，比放服务器上跑更可靠。

### 读云端

```bat
CS2Opt-sync.exe --pro-cloud donk     从云端读取并打印参数 + 生成的 cfg（不写任何文件）
```

实测输出与直抓 prosettings 完全一致：`cl_crosshairstyle "Static Cross"` → cfg 里 `"4"`，`cl_crosshair_t "No"` → `"0"`，准星 25 项 / 持枪视角 4 项 / bob 5 项 / 视频 16 项。

### 数据长什么样

```json
{
  "slug": "donk", "name": "donk", "team": "Team Spirit", "country": "RU",
  "real_name": "Danil donk Kryshkovets",
  "avatar_url": "https://prosettings.net/wp-content/uploads/donk-220x220-fitcontain-q99-gb283-s1.png",
  "convars_json":  { "cl_crosshair_length": "2", "cl_crosshair_t": "No", "cl_crosshairstyle": "Static Cross" },
  "typed_json":    { "cl_crosshair_length": "num", "cl_crosshair_t": "bool", "cl_crosshairstyle": "text" },
  "video_json":    { "setting.defaultres": "1280", "setting.videocfg_shadow_quality": "1" },
  "video_skipped": ["high_dynamic_range=Quality（HDR 跟显示器能力绑定，请在游戏内手动确认）"]
}
```

**两个关键设计，改之前先读：**

1. **云端存的是一手原始值，不是最终写入值**。`cl_crosshair_t` 存 `"No"` 而不是 `"false"`——写成 `false` 还是 `0`，取决于目标机存档里这个键原本是布尔还是数字（见第二节那个 `cl_crosshair_drawoutline` 的坑）。这个判断必须留在客户端的 `ParseKv` + `VcfgVal`，云端不知道目标机长什么样。
2. **`typed_json` 只标类型**（`bool|num|text`），配合原始值在客户端无损还原：生成 cfg 走 `CmdVal`（`No`→`0`），写 vcfg 走 `VcfgVal`（`No`→`true` 或 `1`）。归一化——旧键改名、索引色展开、视频档位映射、HDR 不写入——**全部已在服务端完成**，客户端只做渲染和写入，两端不可能漂移。

### 免费层的两个限制

- **7 天不活跃会 pause**，客户端拿到 503。每天跑一次 `--sync-to-cloud` 正好保活。
- **500 MB 数据库**。104 位选手的全部参数实测占用不到 3 MB，够放几十万个收藏。

### 头像和国旗

同步时会从选手页提取：

- `avatar_url`：`container-class="avatar_player-img"` 那个 `<img>` 的 src（220×220 PNG）
- `country`：国旗文件名 `flags/rounded-rectangle/ru.svg` → `RU`
- `real_name`：那个 `<img>` 的 alt（形如 `Danil donk Kryshkovets`），中间那段就是页面显示名（`m0NESY` 的大小写得以保留，存进 `name`）

104 位里 country 和 avatar **100% 覆盖**；战队名靠「选手页 description + 列表页映射」两路补齐，**103/104**（唯一没有战队的是 tenz，页面标的是 Free Agent）。另有 47 位的显示名保留了原大小写（`m0NESY` / `ZywOo` / `EliGE` / `XANTARES`），卡片上不会显示成全小写。

---

## 六、配置包上云（730 整包）

`cfg\730` 那 20 个文件现在可以推到云端，别的机器按名字拉回来。网吧母盘从此只需要带一个 exe + 一个 ini。

### 命令

```bat
:: 推送（目录 → 云端，自动打包 + 算 sha256 + 签名）
CS2Opt-sync.exe --pack-push "D:\CS2配置一键优化\cfg\730" --name 730-default --version v1

:: 列出
CS2Opt-sync.exe --pack-list

:: 拉取（下载 + 校验 + 解压到本地目录）
CS2Opt-sync.exe --pack-pull 730-default --out D:\packs\730
```

拉下来之后交给现有的覆盖逻辑，一行都不用改：

```bat
CS2Opt.exe --cfg "D:\packs\730" --scope 730
```

### 三道闸，缺一不可

配置包会解压进 `userdata\730`，这本质上是「从远端往用户磁盘写文件」，所以：

| 闸 | 防什么 | 做法 |
|---|---|---|
| **sha256** | 传输损坏、表被改 | 服务端存 hash，客户端重算比对，不一致整包拒绝 |
| **RSA-2048 验签** | 有人伪造一个“官方包”扔进 Storage | 签名覆盖 sha256 字符串；私钥只在推送机（`.supabase\pack-private.xml`），exe 里只有公钥 |
| **解压白名单** | 路径穿越、塞可执行文件 | 拒绝 `..`、绝对路径、盘符、`:`（ADS）；拒绝 `.exe/.dll/.bat/.ps1/.js/.reg` 等 |

源码在 [src/Pack.cs](src/Pack.cs)，三个闸分别是 `Pull` 里的 sha256 比对、`Verify`、`ExtractSafe`。

**实测（篡改表里的 sha256）：**

```
失败：sha256 不匹配：期望 0000…，实际 f28bda4b…（包被篡改或上传损坏）

恢复正确 hash 后：
OK   730-default v1  20 个文件  33 KB  已解压到 …
```

路径穿越那条不是理论风险：zip entry 名写成 `..\..\..\Windows\System32\x` 就会写到任意位置。`ExtractSafe` 对每个 entry 做 `Path.GetFullPath` 后必须落在目标目录内，**否则整包拒绝**（不是跳过那一个文件——跳过一个说明这个包本身已经不可信）。

### 实测

```
CS2Opt-sync.exe --pack-push "cfg\730" --name 730-default --version v1
  OK   730-default v1 → <uid>/pack-730-default-v1.zip  13349 bytes  sha256=f28bda4bf1017a04

CS2Opt-sync.exe --pack-list
  730-default      v1         13 KB  sha256=f28bda4bf1017a04

CS2Opt-sync.exe --pack-pull 730-default --out .supabase\pulled2
  OK   730-default v1  20 个文件  33 KB
```

回拉后与源目录**逐文件哈希比对：20 个文件 / 缺失 0 / 不一致 0**。

### 母盘部署

```bat
:: 母盘上做一次
CS2Opt-sync.exe --pack-pull 730-default --out C:\Tools\CS2Opt\pack
CS2Opt.exe --cfg "C:\Tools\CS2Opt\pack" --scope 730
```

配置改了就用 `--version v2` 重推，客户机用 `--version v2` 拉新版；旧版本还在 Storage 里，回滚就是拉回 `v1`。

### 权限

配置包按用户隔离：`packs` 表带 `user_id`，Storage 路径第一段必须是 `<你的 user id>`，RLS 策略强制校验。所以 `--pack-push` / `--pack-pull` 都要登录，凭据放在**本机** ini 的 `SUPABASE_EMAIL` / `SUPABASE_PASSWORD`，分发包里没有这两行。

---

## 七、界面（WebView2）

「职业选手设置」这个页签现在是一个真正的网页，跑在 WebView2 里。老的 WinForms 界面保留着，**WebView2 不可用时自动回退**，不会白屏也不会崩。

### 需要哪些文件

```
CS2Opt.exe
Microsoft.Web.WebView2.Core.dll       686 KB   ← NuGet Microsoft.Web.WebView2 1.0.4370.26
Microsoft.Web.WebView2.WinForms.dll    38 KB
WebView2Loader.dll                    191 KB   ← win-x64
ui\index.html                                   ← 前端就这一个文件
cs2opt-cloud.ini
```

运行时（Chromium 内核）两种来源，代码同一个，只差一个参数：

| 来源 | 条件 | 怎么配 |
|---|---|---|
| **Evergreen**（默认） | 系统装了 WebView2 Runtime（Win11 必带；Win10 装过新版 Edge 就有）| 什么都不用做 |
| **Fixed**（随包） | 目标机没有 Runtime | 把安装后的 `C:\Program Files (x86)\Microsoft\EdgeWebView\Application\<ver>\` 整个拷成 exe 旁的 `WebView2Runtime\` |

程序会先找 `WebView2Runtime\`，找不到再用系统的。你本机实测是 `158.0.4370.45`（evergreen）。

### 命令

```bat
CS2Opt.exe --pro-ui              打开界面并停在职业选手页
CS2Opt.exe --pro-ui donk         直接打开 donk 的详情
CS2Opt.exe --pro-ui Spirit       把 Spirit 填进搜索框
```

### 桥协议：前端只发命令，不碰网络也不碰文件

```
JS  →  C#   { "id": 12, "cmd": "players", "args": {} }
C#  →  JS   { "id": 12, "ok": true, "data": [ ... ] }
```

| 命令 | 作用 |
|---|---|
| `hello` | 环境信息（云端地址、Steam 账号、是否管理员）|
| `players` | 云端选手列表（slug / name / team / country / avatar / real_name）|
| `player` | 单选手详情：准心 / 持枪视角 / Bob / 视频映射 / 未写入项 / 生成的 cfg |
| `apply` | 应用（走 [Ops.ApplyProfile](src/Ops.cs)，内部还是原来的 `ProSettings.Apply`）|
| `copy` | 生成 convar 命令并塞剪贴板 |
| `steam` | 当前 Steam 账号与 userdata 路径 |

**为什么要过桥而不是让页面直接 `fetch` 云端**：

1. access token 永远不进页面 JS，页面拿不到凭据
2. 所有网络错误分类（403/429/超时/DNS）复用 `Cloud` 里那套，不用在 JS 里重写一遍
3. `apply` / `copy` 这类要写磁盘或剪贴板的动作，只能在 C# 里做，页面没有能力也没有权限

导航也被限制：`NavigationStarting` 里只放行 `https://app.local/`（本地 ui 目录映射的虚拟域名）和 `about:blank`，别的 URL 一律 cancel 并记进 `webui.log`。

### 两个页签都在网页里

整个窗口就是一个 WebView2，页签在网页内部切换（左上角「一键优化 / 职业选手」），WinForms 的 TabControl 只在 WebView2 不可用时才用。

| 页 | 内容 |
|---|---|
| **一键优化** | ① CS2 (730)：一键上传 / 一键下载 ② 关闭提高指针精确度 ③ NVIDIA 着色器缓存 → 无限制 ④ 云端配置包（历史版本）|
| **职业选手** | 766 位选手的卡片网格 + 详情 + 准星码 + 收藏 |

### 730 一键上传 / 下载

不再需要手选「配置来源目录」和「覆盖范围」——直接对着本机 Steam 里的 730 干活。

**① 只负责上传**，可以填备注：

```
① CS2 (730) 配置
账号 1240281137 · d:\steam\userdata\1240281137\730
配置 3 个文件 0.1 KB（不含 ugc 工坊缓存 0.1 MB）

[备注（可选，比如：打天梯用 / 1280x960）]  [上传 730 到云端]
```

**④ 是版本列表，下载按钮在这里**，备注排在最前面方便一眼挑：

```
④ 云端 730 版本
[刷新列表]  [□ 下载时先清空（保留 ugc 缓存）]  共 2 个

4:3 默认，平时用        20261205-1000  13 KB  12-05 14:43  [下载] [删除]
1280x960 拉伸，打天梯用  20261205-0930  13 KB  12-05 14:43  [下载] [删除]
```

- **上传**：备注就是版本键——**同一个备注 = 同一个版本，再传一次就覆盖它**；不填备注则自动用时间戳当备注，等于每次新建
  - 打包跳过任意层级的 `ugc`，签名后上传；存储对象路径是 `备注的 sha256 前 24 位`，同备注覆盖同一个对象，不留孤儿
- **下载**：点某行的「下载」就用那个版本覆盖本地 730（按**备注**定位，不是版本号）
  - 默认**合并覆盖**；勾「下载时先清空」则先删本地文件（`ugc` 一定保留）
  - 覆盖前自动备份到 `backup\730_<时间戳>\`
  - 检测到 `cs2.exe` 在跑会直接拒绝
- 唯一约束是 `packs (user_id, name, note)`
- 包体上限：单文件 64 MB 会被跳过；打包后超过 48 MB 直接拒绝（免费层单文件 50 MB）

实测：

```
推 A → 成功
再推 A → 成功（覆盖，列表仍是 1 条）
推 B → 成功（新增）
--pack-list → 共 2 个（A、B）
```

> 踩到的坑：`x-upsert` 覆盖已有对象走的是 Storage 的 **UPDATE**，而策略里只建了 select/insert/delete，所以第二次推同备注会 `400 new row violates row-level security policy`。补了 `packs bucket update` 策略（见 [.supabase/schema.sql](.supabase/schema.sql)）才通。

命令行也能用（脚本/无界面场景）：

```bat
CS2Opt-sync.exe --730-up          上传当前账号的 730
CS2Opt-sync.exe --730-down        覆盖为最新版本
CS2Opt-sync.exe --730-down --clean
CS2Opt-sync.exe --730-down 20261205-1425   指定历史版本
```

实测（在 `d:\steam\userdata\1240281137\730` 造了个测试目录）：

```
--730-up   → 包 0 KB，3 个文件（ugc 里那个 100 KB 的假文件被跳过）
             本地改成 // LOCAL BROKEN，加了个云端没有的 extra_not_in_pack.cfg
--730-down → OK 云端 20261205-1428 → 账号 1240281137 的 730：3 个文件 0.1 KB（合并覆盖）
             config.cfg 恢复成云端版本、ugc\big.bin 还在、extra_not_in_pack.cfg 也还在
             原文件已备份到 backup\730_20261205_142833_277
```

> 测试数据（那个测试 730 目录、3 个测试包、测试备份）已经清理掉，现在 `--pack-list` 是 `共 0 个`。

一键执行是逐个调 `run` 命令，结果直接打在页面下方的深色日志区，同时照旧写 `log.txt`。

```
桥：run { kind: "cfg"|"mouse"|"shader"|"probe"|"preview", ... }
返回：{ ok: true|false, text: "..." }
```

这三个动作仍然需要管理员权限（写 `userdata\730`、改 `HKCU`、调 `nvapi64.dll`），非管理员启动时顶部会挂一条黄色提示，页面照样能看、能复制准星码。

`sysinfo` 命令返回 `admin` / `exe` / `steam` / `defaultSrc` / `view`，页面靠它决定起始页签和默认配置目录；`pickfolder` 调起系统文件夹选择框，选完把路径回填到输入框。

页面里任何未捕获的脚本错误都会 `window.onerror` → `diag` 送回 C#，记进 `webui.log`，不会静默。

### 云端配置包面板（一键优化页第 ④ 块）

一键优化页最下面是配置包，命令行那套 `--pack-*` 现在都有界面入口：

```
刷新列表 → [名称] [版本] [大小] [上传时间] [拉取]
包名 / 版本 → 推送当前目录
```

- **拉取**：下载 → 校验 sha256 → 验签 → 解压到 **`%TEMP%\cs2opt-packs\<name>-<version>\`（不在程序目录留副本）** → **自动回填到 ① 的「配置来源」**，接着点「一键执行」就直接覆盖 730
- **推送**：把 ① 的目录打包、签名、上传；包名留空就用目录名，版本默认 `v1`
- **删除**：删表记录 + 云端 zip 一起删，弹二次确认；只能删自己的（走用户 token，RLS 拦别人的）
- **账户隔离**：列表只查 `user_id = 当前账号`，换账号看到的就是另一份
- **签名**：推送要 `.supabase\pack-private.xml`（只在你本机），没有就在按钮上直接报错，不会传一个没签名的包上去

桥上的命令：

| 命令 | 作用 |
|---|---|
| `packlist` | 云端包列表（name / version / size / created / sha）|
| `packpull` {name, version, out?} | 拉取 + 校验 + 解压，返回落地目录 |
| `packpush` {src, name, version} | 打包 + 签名 + 上传 + 写表 |

实测：`packlist 1 个` → 界面一行 `730-default · v1 · 13 KB · 12-05 10:58`，拉取按钮可用。

> `auth.dat` 是登录态（DPAPI 加密），删了就要重登：`CS2Opt-sync.exe --ui-login`。

### 交互改动（复制即用，不再一键写 730）

老的 WinForms 界面是「勾选 → 写文件」。新界面按需求改成三个区块，只有视频写盘：

| 区块 | 给什么 | 游戏里怎么用 |
|---|---|---|
| **Crosshair** | CS2 准星分享码 `CSZKo3bZd3afDGRt…` | 设置 → 游戏 → 准星 → 导入；或控制台 `apply_crosshair_code "码"` |
| **Viewmodel** | `viewmodel_fov 68; viewmodel_offset_x 2.5; viewmodel_offset_y 0; viewmodel_offset_z -1.5;` | 控制台粘贴回车，立即生效 |
| **Video** | 参数表 + 「应用到当前账号」 | 仍然写 `cs2_video.txt`，改前备份 |

两个区块各带一个 **Copy** 按钮，走 C# 的 `copy` 命令直接塞系统剪贴板（页面里用 `navigator.clipboard` 在 WebView2 里不可靠）。

**准星码在本地算，不联网也不写文件。** 算法在 [src/CrosshairCode.cs](src/CrosshairCode.cs)：

```
32 字节打包：样式/跟随后坐/中心点/T形、RGB+alpha、轮廓 RGBA、粗细+轮廓宽、
            gap(int16)、长度、扩散上限、分裂距离+内外透明度+尺寸比+镜内用色、镜内点缩放
→ b[0] = 其余 31 字节之和的低 8 位（校验）
→ 大端转 BigInt → 逐位除以 57 → 44 位
→ "CS" + 44 位（字符表跳过 I O l 0 1 等易混字符）
```

对照验证用的是 prosettings 自己的实现（`.supabase/copy-config.js`，用 node 跑同一份 convar，脚本见 `.supabase/decode-prosettings.js`）。

**一处有意的偏差**：prosettings 的 `rushHourConfigObj` 拿 convar 值做**区分大小写**的查表——`"Static Cross"` 变成 `"Static_Cross"`，与表里的 `static_cross` 匹配失败，于是落到默认 `style=7`；`cl_crosshair_drawoutline="No"` 同样查不到，落到默认 `outline=1`。本程序按**小写匹配**，donk 得到 `style=4`（Static Cross）、`outline=0`（No），和页面上那张参数表一致。

准星预览是按 convar 现画的 SVG（长度/粗细/gap/颜色/中心点/T 形都跟着参数变），不依赖任何图片。

### 启动闸门、注册与收藏

**没登录进不去主界面。** 启动后先弹全屏登录卡（`#gate`），登录/注册成功才放行；退出登录会重新弹出来。

登录卡里是「登录 / 注册」两个页签：

- **注册**：邮箱 + 密码（≥6 位）直接建号并登录，不用点邮件确认
- **注册是开放的**（项目里 `disable_signup=false` + `mailer_autoconfirm=true`）。谁拿到地址都能注册，但每个账号只能看见自己的收藏和配置包，RLS 兜着
- token 用 DPAPI 存 `auth.dat`，下次打开自动带登录态，过期自动 refresh
- **收藏按账号存云端**（`favorites` 表），换机器也在；顶部 chip `全部 / 收藏 N`，卡片右上角 `☆` 点一下变 `★`
- 退出登录 → 回到闸门，收藏和配置包列表一起清空

命令行：

| 命令 | 作用 |
|---|---|
| `--signup <email> <pw>` | 注册并登录 |
| `--ui-login` | 用 ini 里的凭据登录 |
| `--pack-list` | 优先复用 `auth.dat` 的登录态，和界面看到的一致 |

桥上的命令：`login` / `signup` / `logout` / `favorites` / `toggleFavorite`

实测：`token loaded ... alive=True`、`reply favorites ok=True`；换一个新注册的账号后 `packlist 0 个`——看不到别人上传的包。

### 列表外的选手
prosettings 的列表页只收录约 100 位主力。搜不到的人（rain、coldzera 之类）在搜索框里输名字，界面会给出「从 prosettings 抓取「xxx」」按钮：

```
点一下 → 现场抓选手页 → 归一化 → 存本地 cache\extra\<slug>.json
                  ↘ 这台机器配了 service_role 时，顺手写进云端（别的机器也就能搜到）
```

实测：

```
CS2Opt-sync.exe --pro-fetch rain  →  OK  rain · 100 Thieves · NO  convars=34 video=16  pushed=True
CS2Opt-sync.exe --pro-fetch kaze  →  OK  kaze · - · MY  convars=34 video=6  pushed=True
```

云端从 104 位涨到 106 位。没有 service_role 的机器（比如你朋友的）抓完只存本地，不写公共表；公共表仍然只有 service_role 能写，anon key 依旧是只读。

### 全量收录（763 位，覆盖所有有战队的 CS2 选手）

列表页只有 105 位，实在不够。prosettings 的 sitemap 里确实有全部选手页（`player-sitemap1..28`），但混着 VALORANT / LoL / Apex，逐个抓是几千次请求且大部分白抓。

**更省的路子：从战队页挖。** 每个战队页里有按游戏分组的阵容块：

```html
<section class="teammates" id="game-468">
  <header><h2>CS2 Player Roster</h2>…</header>
  <div class="cta-box player linked">
    <h4><a href="/players/joey/">Joey</a></h4>
    <picture class="country-flag-img"><img src="…/flags/rounded-rectangle/es.svg" alt="Spain"></picture>
    <div class="player_team"><a href="/teams/mouz-nxt/">MOUZ NXT</a>…</div>
  </div>
  …
```

一次请求拿到「一整队的 CS2 选手 + 国籍 + 战队」，而且天然满足「有战队」这个条件——不用抓几千个选手页再筛。

```bat
CS2Opt-sync.exe --sync-all --teams-only    只扫战队，出清单（约 9 分钟）
CS2Opt-sync.exe --sync-all --from-list     按清单抓选手页并上云（约 15 分钟）
CS2Opt-sync.exe --sync-all                 两步一次做完
```

实测（2026-12-05）：

```
战队 sitemap 1..8  →  394 支战队
扫完 394 支        →  217 支有 CS2 阵容，去重后 763 位选手，失败 0
清单               →  cache\teams-cs2.txt
```

清单是 `slug⇥战队⇥国籍⇥显示名` 四列，**763 行全部有战队、全部有国籍**，可以直接当白名单人工删人。抽查前几行：

```
0samas    JiJieHao         PS  0SAMAS
3gl       Rare Atom        CN  3gl
910       The Mongolz      MN  910
donk      Team Spirit      RU  donk
m0nesy    Falcons Esports  RU  m0NESY
```

覆盖全球 218 支队伍，国内的 TyLoo、Rare Atom、Lynn Vision、Wings Up、Steel Helmet 都在里面。

**最终云端规模**（2026-12-05）：

```
选手 766 位 / 有战队 764 位 / 有国籍 766 位 / 战队 218 支
只有一个无战队的例外：tenz、kaze（页面标的是 Free Agent / 无队）
抓取失败 0
```

国家队分布前列：BR 110 · RU 72 · DK 64 · PL 55 · UA 41 · SE 36 · US 32 · MN 25 · RO 24 · FR 24。

### 补齐战队名

`--sync-all` 第一版跑完发现 766 位里只有 416 位带战队——因为抓选手页时战队名来自 `<meta description>`，很多页面根本没写。清单里的战队名是从战队页拿的，更可靠，所以补了一步：

```bat
CS2Opt-sync.exe --fix-teams     用清单给云端补 team / country，不重抓选手页
```

实测：`补齐：战队 348 位，国籍 0 位；清单有但云端没有 1 位；失败 0` → 有战队的从 416 涨到 764。

`--sync-all` 之后再抓新人时也会自动用清单信息兜底（`Ops.FetchAndCache` 的 `fbTeam` / `fbCountry` 参数）。

`--from-list` 让第二轮抓取跳过 9 分钟的战队扫描，只补云端缺的人；`--sync-all` 随时可重跑，已有的会跳过。

### 实测

```
webui.log
11:18:21.269  env ok  runtime=158.0.4370.45  source=(evergreen)
11:18:21.535  navigate  https://app.local/index.html?open=donk
11:18:22.777  players  104 位
11:18:22.778  reply players ok=True
11:18:23.172  reply player ok=True
```

`--pro-ui donk` 打开即定位到 donk 的详情（准心 25 项 / 持枪视角 4 项 / Bob 5 项 / 视频 16 项）。

### 已知边界

- 管理员进程里 Chromium 沙箱起不来，初始化固定带 `--no-sandbox`。因为页面完全来自本地 `ui\` 且导航已经锁死，这个取舍可接受；**但不要往 `ui\` 里塞第三方页面**。
- 头像来自 prosettings 的 CDN，国旗来自 flagcdn。断网时会退化成首字母色块，不影响使用。
- 详情里「视频设置」默认不勾选，勾了会二次确认——这个逻辑从老界面原样保留下来了。

---

## 命令行（批量部署）

```
CS2Opt.exe --probe                        只读探测 NVIDIA 当前设置
CS2Opt.exe --shader unlimited             着色器缓存设为无限制
CS2Opt.exe --shader 1000                  设为 4GB（十六进制）
CS2Opt.exe --mouse                        只关提高指针精确度
CS2Opt.exe --preview "D:\pkg"           只预览落点，不写任何文件
CS2Opt.exe --cfg "D:\pkg"                 覆盖 730（自动识别结构，当前账号）
CS2Opt.exe --cfg "D:\pkg" --scope 730     强制整包按 730 根覆盖
CS2Opt.exe --cfg "D:\pkg" --scope cfg     强制只覆盖 local\cfg
CS2Opt.exe --cfg "D:\pkg" --all           覆盖本机全部账号

CS2Opt.exe --players                      列出全部选手（含战队）与数据来源
CS2Opt.exe --pro donk                     打印 donk 的全部参数 + 映射结果 + 生成的 cfg（不写任何文件）
CS2Opt.exe --pro-apply donk "D:\...\730\local\cfg"   直接应用（避开界面，给脚本用）
CS2Opt.exe --pro-ui                       打开界面并直接停在「职业选手设置」页
CS2Opt.exe --pro-ui Spirit                打开界面并预置筛选词（可做 Team Spirit 专用快捷方式）

CS2Opt-sync.exe --sync-to-cloud          抓取全部选手写入云端（无需管理员，约 2.5 分钟）
CS2Opt-sync.exe --pro-cloud donk         从云端读取并打印（不写任何文件）
```

不带参数 = 图形界面。

---

## 网吧部署建议

1. **母盘阶段（推荐）**：母盘上管理员跑一次，各项都验证生效 → 封盘下发。这样还原也不影响鼠标与 NVIDIA 设置。
2. **客户机阶段**：`pack\` 放配置包（或沿用 `cfg\`），开机脚本静默跑：
   ```bat
   start "" /wait "C:\Tools\CS2Opt.exe" --cfg "C:\Tools\CS2Opt\cfg"
   start "" /wait "C:\Tools\CS2Opt.exe" --shader unlimited
   start "" /wait "C:\Tools\CS2Opt.exe" --mouse
   ```
3. **想让顾客自己换职业选手准星**：把 exe 放桌面，让顾客自己开第二个页签选人应用。需要外网（prosettings.net 国内可直连，实测 1.2 s）。
4. 排查就一条：看 `log.txt`，每行都有 `成功/失败/信息` 前缀。

---

## 已知边界

- 覆盖是**合并覆盖**，不做镜像删除：包里没有的文件，目标机上的旧文件不会被删。要「目标机 730 完全等于母盘」，需先清空目标 730（程序不代劳，避免误删云存档）。
- 定位账号依赖 `loginusers.vdf`；账号从未在本机登录过时靠「覆盖全部账号」或唯一 userdata 目录回退。
- 全程要求管理员，命令行同样触发 UAC（写 `ProgramData\NVIDIA Corporation\Drs`、跨用户注册表所需）。
