# 编译 CS2Opt.exe（单文件绿色版，无需 VS/SDK，只用系统自带 .NET Framework 4.x csc）
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc  = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { $csc = "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe" }
if (-not (Test-Path $csc)) { throw "找不到 csc.exe" }

$out = Join-Path $root 'CS2Opt.exe'
$ico = Join-Path $root 'assets\cs2opt.ico'
if (-not (Test-Path $ico)) { throw "缺少 assets\cs2opt.ico，先跑 pwsh -File assets\make-icon.ps1" }
# 拼成整串再传，避免 PS 把 /opt:"$var",name 拆成两个参数
$mfArg  = "/win32manifest:$root\src\app.manifest"
$icoArg = "/win32icon:$ico"
$resArg = "/resource:$ico,CS2Opt.ico"
& $csc /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 `
  $mfArg $icoArg $resArg `
  /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll `
  /reference:System.Windows.Forms.dll /reference:System.Xml.dll `
  /reference:System.Net.Http.dll /reference:System.Web.Extensions.dll /reference:System.Security.dll `
  /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll /reference:System.Numerics.dll `
  /reference:"$root\Microsoft.Web.WebView2.Core.dll" /reference:"$root\Microsoft.Web.WebView2.WinForms.dll" `
  /out:"$out" "$root\src\AssemblyInfo.cs" "$root\src\Program.cs" "$root\src\ProSettings.cs" "$root\src\Cloud.cs" "$root\src\Pack.cs" "$root\src\Ops.cs" "$root\src\WebUi.cs" "$root\src\CrosshairCode.cs" "$root\src\TeamScan.cs"
if ($LASTEXITCODE -ne 0) { throw "编译失败，exit=$LASTEXITCODE" }

# 同步器：同一份源码，但不带 UAC 清单 —— 抓取/上传不需要管理员权限
$outSync = Join-Path $root 'CS2Opt-sync.exe'
& $csc /nologo /target:exe /platform:anycpu /optimize+ /codepage:65001 `
  $icoArg $resArg `
  /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll `
  /reference:System.Windows.Forms.dll /reference:System.Xml.dll `
  /reference:System.Net.Http.dll /reference:System.Web.Extensions.dll /reference:System.Security.dll `
  /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll /reference:System.Numerics.dll `
  /reference:"$root\Microsoft.Web.WebView2.Core.dll" /reference:"$root\Microsoft.Web.WebView2.WinForms.dll" `
  /out:"$outSync" "$root\src\AssemblyInfo.cs" "$root\src\Program.cs" "$root\src\ProSettings.cs" "$root\src\Cloud.cs" "$root\src\Pack.cs" "$root\src\Ops.cs" "$root\src\WebUi.cs" "$root\src\CrosshairCode.cs" "$root\src\TeamScan.cs"
if ($LASTEXITCODE -ne 0) { throw "同步器编译失败，exit=$LASTEXITCODE" }

$f = Get-Item $out
"OK  $($f.FullName)  $([math]::Round($f.Length/1KB,1)) KB  $($f.LastWriteTime)"
$g = Get-Item $outSync
"OK  $($g.FullName)  $([math]::Round($g.Length/1KB,1)) KB  $($g.LastWriteTime)"
