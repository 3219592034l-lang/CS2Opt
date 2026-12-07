# 打出可分发客户端：只放白名单文件，压缩后自检有没有混进敏感件
$ErrorActionPreference = 'Stop'
$root  = Split-Path -Parent $MyInvocation.MyCommand.Path
$dist  = Join-Path $root 'dist'
$stage = Join-Path $dist 'CS2Opt'
$zip   = Join-Path $dist 'CS2Opt-客户端.zip'

# 每次都从干净目录开始（上次就是没清，把 auth.dat 和 webview-data 卷进去了）
if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
New-Item -ItemType Directory -Force "$stage\ui" | Out-Null

$allow = @(
  'CS2Opt.exe',
  'CS2Opt-sync.exe',
  'Microsoft.Web.WebView2.Core.dll',
  'Microsoft.Web.WebView2.WinForms.dll',
  'WebView2Loader.dll',
  'cs2opt-cloud.ini'
)
foreach ($f in $allow) {
  $src = Join-Path $root $f
  if (-not (Test-Path $src)) { throw "缺少 $f，先跑 build.ps1" }
  Copy-Item $src (Join-Path $stage $f)
}
Copy-Item (Join-Path $root 'ui\index.html') (Join-Path $stage 'ui\index.html')

# 签名私钥：按你的要求跟客户端一起发，不设防
$keySrc = Join-Path $root '.supabase\pack-private.xml'
if (Test-Path $keySrc) {
  Copy-Item $keySrc (Join-Path $stage 'pack-private.xml')
} else {
  Write-Warning "没有 .supabase\pack-private.xml，这个包里的客户端上传 730 会不带签名"
}

$readme = @"
CS2Opt 客户端 —— 使用说明
=====================================

【第一次用】
1. 双击 CS2Opt.exe（会弹 UAC，点「是」）
2. 出现登录卡：
   - 有账号：填邮箱 + 密码，点「登录」
   - 没账号：切到「注册」，填邮箱 + 密码（至少 6 位）+ 邀请码（向管理员索取），点「注册并登录」
3. 登录后进入主界面

【两个页签】

一键优化
  ① CS2 (730) 配置
     · 备注框随便写（比如「打天梯用」），点「上传 730 到云端」
     · 要恢复某个版本，在下面 ④ 的列表里点那一行的「下载」
     · 同一个备注再传一次会覆盖那个版本；不同备注 = 不同版本
     · 上传会跳过 ugc 工坊缓存，整个包通常只有几百 KB
  ② 关闭「提高指针精确度」
  ③ NVIDIA 着色器缓存 → 无限制
  三个都勾上，点「一键执行」

职业选手
  · 选手库 766 位（覆盖所有有战队的 CS2 职业选手）
  · 点卡片看参数，准星码点 Copy，游戏里「设置 → 游戏 → 准星 → 导入」
  · 持枪视角那行命令点 Copy，游戏控制台粘贴回车即生效
  · 搜不到的人，直接点「从 prosettings 抓取」
  · 卡片右上角 ☆ 可以收藏，收藏跟着账号走

【必须知道的】
· 需要管理员权限（要写 Steam 目录、注册表、显卡驱动）
· 上传/下载 730 之前，务必完全退出 CS2
· 显示「没定位到 730」= 这个 Steam 账号还没进过一次 CS2，先进游戏一次
· 登录态存在 auth.dat，删了要重登
· 收藏、730 版本都在云端，换电脑登同一个账号就能看到
· 窗口可以拉大拉小，UI 会自适应

【常见问题】
Q: 双击后弹「已阻止」/ SmartScreen 拦截
A: 点「更多信息」→「仍要运行」。这是未签名的自制程序，杀毒也可能误报。

Q: 界面空白 / 一闪而过
A: 这台机器没装 WebView2 运行时。Win10/11 装了新版 Edge 一般都有；
   没有的话去微软官网下「WebView2 Runtime」装上再开。
   程序检测不到运行时会自动退回老的 WinForms 界面。

Q: 上传 730 报「没定位到 730」
A: 用那个 Steam 账号进一次 CS2，让它在 userdata 里建出 730 目录。

Q: 提示「这台机器没有私钥，包未签名」
A: 正常。只有开发机有私钥；你的包靠 sha256 校验完整性，不影响用。
"@
[IO.File]::WriteAllText((Join-Path $stage '使用说明.txt'), $readme,
  (New-Object System.Text.UTF8Encoding $true))

Compress-Archive -Path "$stage\*" -DestinationPath $zip -CompressionLevel Optimal

# ── 自检：分发包里不许出现任何敏感件 ──
Add-Type -AssemblyName System.IO.Compression.FileSystem
$names = [IO.Compression.ZipFile]::OpenRead($zip).Entries | ForEach-Object { $_.FullName }
$badKeys = @('auth.dat', 'cred.dat', '.supabase', 'service.txt', 'dbpass',
             'webview-data', 'log.txt', 'webui.log', 'backup', 'cache')
$hit = @()
foreach ($n in $names) { foreach ($b in $badKeys) { if ($n -like "*$b*") { $hit += $n } } }
if ($hit.Count -gt 0) { throw ("分发包里混进了敏感文件：" + (($hit | Select-Object -Unique) -join ', ')) }

$size = [math]::Round((Get-Item $zip).Length / 1MB, 2)
"OK  $zip  $size MB"
"--- 包内清单 ---"
$names | ForEach-Object { "  $_" }
