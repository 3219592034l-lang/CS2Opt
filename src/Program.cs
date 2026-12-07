// CS2 网吧一键优化（单文件绿色版）
// 功能：1) 覆盖 730 配置  2) 关闭提高指针精确度  3) NVIDIA 着色器缓存=无限制
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

namespace CS2Opt
{
    // ───────────────────────────── 日志 ─────────────────────────────
    static class Log
    {
        static readonly object _lk = new object();
        public static string Path;

        public static void Init(string exeDir)
        {
            try
            {
                Path = System.IO.Path.Combine(exeDir, "log.txt");
                var probe = System.IO.Path.Combine(exeDir, ".wtest");
                File.WriteAllText(probe, "1");
                File.Delete(probe);
            }
            catch
            {
                var alt = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "CS2Opt");
                Directory.CreateDirectory(alt);
                Path = System.IO.Path.Combine(alt, "log.txt");
            }
        }

        public static void W(string msg)
        {
            var line = string.Format("[{0:yyyy-MM-dd HH:mm:ss}] {1}", DateTime.Now, msg);
            try { lock (_lk) { File.AppendAllText(Path, line + Environment.NewLine, Encoding.UTF8); } }
            catch { }
            Console.WriteLine(line);
        }

        public static void OK(string msg) { W("成功  " + msg); }
        public static void FAIL(string msg) { W("失败  " + msg); }
        public static void INFO(string msg) { W("信息  " + msg); }
    }

    // ───────────────────────── 路径 / 注册表工具 ─────────────────────────
    static class Util
    {
        public static string ExeDir
        {
            get { return AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'); }
        }

        public static string Norm(string p)
        {
            if (string.IsNullOrWhiteSpace(p)) return null;
            p = p.Replace('/', '\\').Trim().TrimEnd('\\');
            return p;
        }

        public static string ReadReg(RegistryKey root, string sub, string name)
        {
            try
            {
                using (var k = root.OpenSubKey(sub))
                {
                    if (k == null) return null;
                    var v = k.GetValue(name);
                    return v == null ? null : v.ToString();
                }
            }
            catch { return null; }
        }

        public static bool WriteRegStr(RegistryKey root, string sub, string name, string val)
        {
            using (var k = root.CreateSubKey(sub))
            {
                if (k == null) return false;
                k.SetValue(name, val, RegistryValueKind.String);
            }
            return true;
        }

        public static bool IsAdmin()
        {
            try
            {
                using (var id = WindowsIdentity.GetCurrent())
                    return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }
    }

    // ───────────────────────── Steam 定位 ─────────────────────────
    sealed class SteamInfo
    {
        public string Root;                 // 规范化后的 Steam 根目录
        public string AutoLoginUser;        // 注册表里的自动登录账号名
        public string SteamId64;            // 当前账号 SteamID64
        public long AccountId;              // 32 位账号 ID（userdata 常用名）
        public readonly List<string> Candidates = new List<string>(); // userdata 目录候选名
    }

    static class Steam
    {
        const long SteamIdBase = 76561197960265728L;

        public static SteamInfo Locate()
        {
            var si = new SteamInfo();
            string root = Util.ReadReg(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath");
            if (string.IsNullOrWhiteSpace(root))
            {
                var exe = Util.ReadReg(Registry.CurrentUser, @"Software\Valve\Steam", "SteamExe");
                if (!string.IsNullOrWhiteSpace(exe)) root = System.IO.Path.GetDirectoryName(Util.Norm(exe));
            }
            if (string.IsNullOrWhiteSpace(root))
                root = Util.ReadReg(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath");
            if (string.IsNullOrWhiteSpace(root))
                root = Util.ReadReg(Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath");

            si.Root = Util.Norm(root);
            si.AutoLoginUser = Util.ReadReg(Registry.CurrentUser, @"Software\Valve\Steam", "AutoLoginUser");

            if (si.Root == null) return si;

            // 从 loginusers.vdf 反查当前账号 SteamID64
            var users = ParseLoginUsers(System.IO.Path.Combine(si.Root, @"config\loginusers.vdf"));
            string id64 = null;
            if (!string.IsNullOrWhiteSpace(si.AutoLoginUser))
            {
                foreach (var kv in users)
                    if (string.Equals(kv.Value.AccountName, si.AutoLoginUser, StringComparison.OrdinalIgnoreCase))
                    { id64 = kv.Key; break; }
            }
            if (id64 == null && users.Count == 1)
                foreach (var kv in users) { id64 = kv.Key; break; }

            if (id64 != null)
            {
                si.SteamId64 = id64;
                long v;
                if (long.TryParse(id64, out v)) si.AccountId = v - SteamIdBase;
            }
            return si;
        }

        sealed class UserRec { public string AccountName; public bool MostRecent; }

        static Dictionary<string, UserRec> ParseLoginUsers(string path)
        {
            var res = new Dictionary<string, UserRec>();
            try
            {
                if (!File.Exists(path)) return res;
                string cur = null;
                foreach (var raw in File.ReadAllLines(path, Encoding.UTF8))
                {
                    var line = raw.Trim();
                    var mId = Regex.Match(line, "^(?:\"|\\s)*\"?(\\d{12,20})\"?\\s*$");
                    if (mId.Success && !line.StartsWith("\"users\""))
                    {
                        var id = mId.Groups[1].Value;
                        if (!res.ContainsKey(id)) res[id] = new UserRec();
                        cur = id;
                        continue;
                    }
                    if (cur == null) continue;
                    var mAcc = Regex.Match(line, "^\"AccountName\"\\s+\"([^\"]*)\"", RegexOptions.IgnoreCase);
                    if (mAcc.Success) { res[cur].AccountName = mAcc.Groups[1].Value; continue; }
                    var mMR = Regex.Match(line, "^\"MostRecent\"\\s+\"1\"", RegexOptions.IgnoreCase);
                    if (mMR.Success) res[cur].MostRecent = true;
                }
            }
            catch { }
            return res;
        }

        // userdata 下真实存在的该账号目录名
        public static List<string> ResolveUserdataDirs(SteamInfo si, out List<string> allNumeric)
        {
            allNumeric = new List<string>();
            var hit = new List<string>();
            var ud = System.IO.Path.Combine(si.Root, "userdata");
            if (!Directory.Exists(ud)) return hit;
            foreach (var d in Directory.GetDirectories(ud))
            {
                var n = System.IO.Path.GetFileName(d);
                if (!Regex.IsMatch(n, "^\\d{6,20}$")) continue;
                allNumeric.Add(n);
                if (si.SteamId64 != null && n == si.SteamId64) hit.Add(n);
                else if (si.AccountId > 0 && n == si.AccountId.ToString(CultureInfo.InvariantCulture)) hit.Add(n);
            }
            return hit;
        }

    }

    // ───────────────────── 功能一：覆盖 730 配置 ─────────────────────
    static class CfgTask
    {
        // 备份上限：整个 730 可能含数百 MB 的 ugc 缓存，全量备份会拖慢并撑爆磁盘
        // ponytail: 超限文件只记日志不备份；要全量备份改下面两个常量即可
        const long BackupFileLimit = 32L * 1024 * 1024;
        const long BackupTotalLimit = 2L * 1024 * 1024 * 1024;

        // scope: 0=自动识别  1=整个 730（源即 730 根）  2=仅 local\cfg
        public static void ResolveSource(string srcDir, int scope, out string srcRoot, out string prefix)
        {
            if (scope == 2) { srcRoot = srcDir; prefix = @"local\cfg"; return; }
            if (scope == 1) { srcRoot = srcDir; prefix = ""; return; }
            var sub = System.IO.Path.Combine(srcDir, "730");
            if (Directory.Exists(System.IO.Path.Combine(sub, "local"))) { srcRoot = sub; prefix = ""; return; }
            if (Directory.Exists(System.IO.Path.Combine(srcDir, "local"))) { srcRoot = srcDir; prefix = ""; return; }
            srcRoot = srcDir; prefix = @"local\cfg";
        }

        // 统一入口：解析源根 / 目标前缀 / 文件清单，并处理"多套一层 730"的情况
        public static void PrepareSource(string srcDir, int scope, out string srcRoot, out string prefix, out string[] files)
        {
            ResolveSource(srcDir, scope, out srcRoot, out prefix);
            files = Directory.Exists(srcRoot) ? Directory.GetFiles(srcRoot, "*", SearchOption.AllDirectories) : new string[0];

            // 不管判定成哪种模式，只要相对路径还以 730\ 开头，就说明源根定位高了一层
            // —— 这种情况若不剥离，整包会被塞进 local\cfg\730\...，也就是"730 里又套了个 730"
            for (int guard = 0; guard < 3 && files.Length > 0; guard++)
            {
                var probe = files[0].Substring(srcRoot.Length).TrimStart('\\');
                if (!probe.StartsWith("730\\", StringComparison.OrdinalIgnoreCase)) break;
                var inner = System.IO.Path.Combine(srcRoot, "730");
                if (!Directory.Exists(inner)) break;
                Log.W("源目录里多套了一层 730，已自动剥离：" + srcRoot + " → " + inner);
                srcRoot = inner;
                prefix = "";
                files = Directory.GetFiles(srcRoot, "*", SearchOption.AllDirectories);
            }

            if (files.Length > 0)
            {
                var probe = files[0].Substring(srcRoot.Length).TrimStart('\\');
                if (probe.StartsWith("cfg\\", StringComparison.OrdinalIgnoreCase)
                    && !Directory.Exists(System.IO.Path.Combine(srcRoot, "local")))
                    Log.W("源目录下还有 cfg\\ 一层，你选的可能高了一层，建议改选 " + System.IO.Path.Combine(srcRoot, "cfg"));
            }
        }

        // 预览：执行前先看清楚每个文件会落到哪
        public static string Preview(string srcDir, bool allAccounts, int scope)
        {
            var sb = new StringBuilder();
            if (string.IsNullOrWhiteSpace(srcDir) || !Directory.Exists(srcDir))
                return "配置来源文件夹不存在：" + srcDir;

            string srcRoot, prefix;
            string[] files;
            PrepareSource(srcDir, scope, out srcRoot, out prefix, out files);
            if (files.Length == 0) return "配置来源文件夹里没有文件：" + srcRoot;

            var si = Steam.Locate();
            if (si.Root == null) return "未找到 Steam 路径，请先运行 Steam 并登录。";

            List<string> all;
            var targets = Steam.ResolveUserdataDirs(si, out all);
            if (allAccounts) targets = all;
            if (targets.Count == 0) return "未定位到当前登录账号的 userdata 目录。";

            var gameDir = System.IO.Path.Combine(si.Root, "userdata", targets[0], "730");
            sb.AppendLine("源目录 ：" + srcRoot);
            sb.AppendLine("识别为 ：" + ScopeText(scope, prefix));
            sb.AppendLine("目标   ：" + gameDir);
            sb.AppendLine("账号   ：" + string.Join(", ", targets.ToArray()) + (allAccounts ? "（全部）" : "（当前）"));
            sb.AppendLine(string.Format("共 {0} 个文件，将写入：", files.Length));
            sb.AppendLine();
            int n = 0;
            foreach (var f in files)
            {
                if (n >= 15) { sb.AppendLine("  ...（其余 " + (files.Length - 15) + " 个）"); break; }
                var rel = f.Substring(srcRoot.Length).TrimStart('\\');
                sb.AppendLine("  " + rel + "   →   " + System.IO.Path.Combine(gameDir, prefix, rel));
                n++;
            }
            sb.AppendLine();
            sb.AppendLine("目标 730 当前" + (Directory.Exists(gameDir) ? "已存在，覆盖为合并覆盖（不会删除包里没有的文件）" : "不存在，执行时会被跳过并报错"));
            return sb.ToString();
        }

        static string ScopeText(int scope, string prefix)
        {
            var mode = scope == 2 ? "强制 仅 local\\cfg" : (scope == 1 ? "强制 整个 730" : "自动识别");
            return mode + " → 写入位置 730\\" + prefix;
        }

        public static string Run(string srcDir, bool allAccounts, int scope, out int okCount, out int failCount)
        {
            okCount = 0; failCount = 0;
            var sb = new StringBuilder();

            if (string.IsNullOrWhiteSpace(srcDir) || !Directory.Exists(srcDir))
                return "配置来源文件夹不存在：" + srcDir;

            string srcRoot, prefix;
            string[] srcFiles;
            PrepareSource(srcDir, scope, out srcRoot, out prefix, out srcFiles);
            if (srcFiles.Length == 0)
                return "配置来源文件夹里没有文件：" + srcRoot;
            Log.INFO(string.Format("配置来源：{0}（{1} 个文件）", srcRoot, srcFiles.Length));
            Log.INFO(ScopeText(scope, prefix));
            if (prefix.Length == 0 && !Directory.Exists(System.IO.Path.Combine(srcRoot, "local")))
                Log.W("提示：源包内没有 local\\ 目录，按「源即 730 根」写入；只想改 cfg 请选「仅 local\\cfg」");

            var si = Steam.Locate();
            if (si.Root == null)
            {
                Log.FAIL("未找到 Steam 路径（注册表 HKCU\\Software\\Valve\\Steam 下无 SteamPath）");
                return "未找到 Steam：请先运行一次 Steam 并登录账号。\r\n（读取注册表 HKCU\\Software\\Valve\\Steam\\SteamPath 失败）";
            }
            Log.INFO("Steam 根目录：" + si.Root);
            if (!Directory.Exists(si.Root))
                return "注册表里的 Steam 路径不存在（盘符可能已变化）：" + si.Root;

            List<string> allNumeric;
            var targets = Steam.ResolveUserdataDirs(si, out allNumeric);

            if (allAccounts)
            {
                targets = allNumeric;
                Log.INFO("模式：覆盖全部账号，userdata 下共 " + allNumeric.Count + " 个账号目录");
            }
            else
            {
                Log.INFO("当前账号：AutoLoginUser=" + (si.AutoLoginUser ?? "(无)") +
                         " SteamID64=" + (si.SteamId64 ?? "(未解析)"));
                if (targets.Count == 0 && allNumeric.Count == 1)
                {
                    targets = allNumeric;
                    Log.INFO("未匹配到登录账号，回退到唯一 userdata 目录：" + allNumeric[0]);
                }
            }

            if (targets.Count == 0)
            {
                Log.FAIL("未定位到目标账号的 userdata 目录");
                return "未定位到当前账号的 userdata 目录。\r\nSteam 路径：" + si.Root +
                       "\r\n请确认已用目标账号登录过一次 Steam（userdata 下会生成该账号数字文件夹）。";
            }

            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff"); // 毫秒，避免连跑复用同一备份目录
            string backupRoot = System.IO.Path.Combine(Util.ExeDir, "backup", stamp);
            int created = 0, skipped730 = 0;

            foreach (var u in targets)
            {
                var gameDir = System.IO.Path.Combine(si.Root, "userdata", u, "730");
                if (!Directory.Exists(gameDir))
                {
                    skipped730++;
                    Log.FAIL("账号 " + u + " 没有 730 目录（该账号未运行过 CS2）：" + gameDir);
                    sb.AppendLine("账号 " + u + "：缺少 730 目录，已跳过。");
                    continue;
                }
                created++;

                int backed = 0, skipBk = 0, wrote = 0;
                long bkBytes = 0;
                foreach (var f in srcFiles)
                {
                    var rel = f.Substring(srcRoot.Length).TrimStart('\\');
                    var dst = System.IO.Path.Combine(gameDir, prefix, rel);
                    if (File.Exists(dst))
                    {
                        var len = new FileInfo(dst).Length;
                        if (len > BackupFileLimit || bkBytes + len > BackupTotalLimit) skipBk++;
                        else
                        {
                            var bk = System.IO.Path.Combine(backupRoot, u, prefix, rel);
                            try
                            {
                                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(bk));
                                File.Copy(dst, bk, true);
                                backed++; bkBytes += len;
                            }
                            catch (Exception ex) { skipBk++; Log.W("备份失败 " + dst + " : " + ex.Message); }
                        }
                    }
                    try
                    {
                        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dst));
                        File.Copy(f, dst, true);
                        wrote++; okCount++;
                    }
                    catch (Exception ex)
                    {
                        failCount++;
                        Log.FAIL("写入失败 " + dst + " : " + ex.Message);
                    }
                }
                var dstRoot = System.IO.Path.Combine(gameDir, prefix);
                Log.OK(string.Format("账号 {0}：写入 {1}/{2} 个文件，备份 {3} 个原文件{4} → {5}",
                    u, wrote, srcFiles.Length, backed,
                    skipBk > 0 ? "，跳过备份 " + skipBk + " 个（超限）" : "", dstRoot));
                sb.AppendLine(string.Format("账号 {0}：覆盖 {1} 个文件 → {2}（备份 {3} 个{4}）",
                    u, wrote, dstRoot, backed,
                    skipBk > 0 ? "，跳过 " + skipBk + " 个超限文件" : ""));
            }

            if (created == 0)
                return "没有可写入的 730 目录。\r\n" + sb.ToString();

            sb.AppendLine();
            sb.AppendLine("备份目录：" + backupRoot);
            sb.AppendLine("提示：Steam 云存档会把 730\\local 下的配置同步回去，覆盖前请完全退出 Steam 与 CS2，");
            sb.AppendLine("      或临时关闭该游戏的 Steam 云同步；覆盖完成后不要再让旧客户端写一遍。");
            return sb.ToString();
        }
    }

    // ───────────────────── 功能二：关闭提高指针精确度 ─────────────────────
    static class MouseTask
    {
        const uint SPI_SETMOUSE = 0x0004;
        const uint SPIF_UPDATEINIFILE = 0x01;
        const uint SPIF_SENDCHANGE = 0x02;

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool SystemParametersInfo(uint uiAction, uint uiParam, IntPtr pvParam, uint fWinIni);

        public static string Run()
        {
            const string sub = @"Control Panel\Mouse";
            bool ok = true;
            ok &= Util.WriteRegStr(Registry.CurrentUser, sub, "MouseSpeed", "0");
            ok &= Util.WriteRegStr(Registry.CurrentUser, sub, "MouseThreshold1", "0");
            ok &= Util.WriteRegStr(Registry.CurrentUser, sub, "MouseThreshold2", "0");
            if (!ok) { Log.FAIL("写入 HKCU\\Control Panel\\Mouse 失败"); return "写入鼠标注册表失败（权限不足？）"; }
            Log.OK("注册表已写入：MouseSpeed=0 / MouseThreshold1=0 / MouseThreshold2=0");

            // 立即生效：SPI_SETMOUSE 参数为 int[3] {Threshold1, Threshold2, Speed}
            IntPtr p = Marshal.AllocHGlobal(sizeof(int) * 3);
            try
            {
                Marshal.WriteInt32(p, 0, 0);
                Marshal.WriteInt32(p, 4, 0);
                Marshal.WriteInt32(p, 8, 0);
                bool r = SystemParametersInfo(SPI_SETMOUSE, 0, p, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
                if (r) Log.OK("SystemParametersInfo(SPI_SETMOUSE) 已刷新，设置立即生效");
                else Log.FAIL("SystemParametersInfo 刷新失败，错误码 " + Marshal.GetLastWin32Error() + "（重启/注销后生效）");
            }
            finally { Marshal.FreeHGlobal(p); }

            // 回读校验
            var v1 = Util.ReadReg(Registry.CurrentUser, sub, "MouseSpeed");
            var v2 = Util.ReadReg(Registry.CurrentUser, sub, "MouseThreshold1");
            var v3 = Util.ReadReg(Registry.CurrentUser, sub, "MouseThreshold2");
            Log.INFO(string.Format("回读：MouseSpeed={0} Threshold1={1} Threshold2={2}", v1, v2, v3));

            return string.Format("提高指针精确度：已关闭（MouseSpeed={0}, Threshold1={1}, Threshold2={2}）\r\n" +
                "注意：网吧若装有还原卡/无盘还原，重启后该设置会恢复。\r\n" +
                "      长期生效请改无盘母盘（母盘改完再下发），或配合还原策略排除该项。", v1, v2, v3);
        }
    }

    // ───────────────────── 功能三：NVIDIA 着色器缓存 ─────────────────────
    static class NvTask
    {
        // NVAPI DRS 设置 ID
        const uint SETTING_SHADER_CACHE_SIZE = 0x00AC8497; // Shader Cache - Cache Size
        const uint SETTING_SHADER_CACHE_ENABLE = 0x00198FFF; // Shader Cache - Enable
        public const uint CACHE_UNLIMITED = 0xFFFFFFFF;

        const int NVDRS_DWORD_TYPE = 0;
        const int NVDRS_CURRENT_PROFILE_LOCATION = 0;

        [StructLayout(LayoutKind.Sequential, Pack = 8, CharSet = CharSet.Unicode)]
        struct NVDRS_SETTING
        {
            public uint version;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 2048)] public string settingName;
            public uint settingId;
            public int settingType;
            public int settingLocation;
            public uint isCurrentPredefined;
            public uint isPredefinedValid;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4100)] public byte[] predefinedValue;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4100)] public byte[] currentValue;
        }

        [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr QI64(uint id);

        [DllImport("nvapi.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr QI32(uint id);

        static IntPtr QI(uint id)
        {
            if (IntPtr.Size == 8) return QI64(id);
            return QI32(id);
        }

        delegate int D_Initialize();
        delegate int D_Unload();
        delegate int D_CreateSession(ref IntPtr phSession);
        delegate int D_DestroySession(IntPtr hSession);
        delegate int D_LoadSettings(IntPtr hSession);
        delegate int D_SaveSettings(IntPtr hSession);
        delegate int D_GetBaseProfile(IntPtr hSession, ref IntPtr phProfile);
        delegate int D_SetSetting(IntPtr hSession, IntPtr hProfile, ref NVDRS_SETTING pSetting, uint x, uint y);
        delegate int D_GetSetting(IntPtr hSession, IntPtr hProfile, uint settingId, ref NVDRS_SETTING pSetting, ref uint x);

        static T Fn<T>(uint id) where T : class
        {
            IntPtr p = QI(id);
            if (p == IntPtr.Zero) return null;
            return (T)(object)Marshal.GetDelegateForFunctionPointer(p, typeof(T));
        }

        static NVDRS_SETTING NewSetting(uint id, uint value)
        {
            var s = new NVDRS_SETTING();
            s.version = (uint)Marshal.SizeOf(typeof(NVDRS_SETTING)) | (1u << 16);
            s.settingName = "";
            s.settingId = id;
            s.settingType = NVDRS_DWORD_TYPE;
            s.settingLocation = NVDRS_CURRENT_PROFILE_LOCATION;
            s.predefinedValue = new byte[4100];
            s.currentValue = new byte[4100];
            BitConverter.GetBytes(value).CopyTo(s.currentValue, 0);
            return s;
        }

        static uint GetDword(NVDRS_SETTING s)
        {
            if (s.currentValue == null || s.currentValue.Length < 4) return 0;
            return BitConverter.ToUInt32(s.currentValue, 0);
        }

        static string Describe(uint id, uint v)
        {
            if (id == SETTING_SHADER_CACHE_ENABLE) return v == 0 ? "关 (0)" : "开 (" + v + ")";
            return SizeName(v);
        }

        static string SizeName(uint v)
        {
            switch (v)
            {
                case 0xFFFFFFFF: return "无限制 (Unlimited)";
                case 0x0: return "已禁用 (Disabled)";
                case 0x400: return "1GB";
                case 0x800: return "2GB";
                case 0x1000: return "4GB";
                case 0x2000: return "8GB";
                case 0x4000: return "16GB";
                default: return string.Format("0x{0:X} ({1} MB)", v, v / 1024);
            }
        }

        // 只读探测（不写库）
        public static string Probe()
        {
            var sb = new StringBuilder();
            if (IntPtr.Size != 8) { sb.AppendLine("进程为 32 位，仅支持 nvapi.dll 路径，建议使用 64 位版本。"); }
            var init = Fn<D_Initialize>(0x0150E828);
            if (init == null) return "nvapi64.dll 未加载或无 NvAPI_Initialize，本机没有 NVIDIA 驱动。";
            int st = init();
            sb.AppendLine("NvAPI_Initialize = " + st);
            if (st != 0) return sb.ToString() + "（无 NVIDIA 显卡或驱动未就绪）";

            IntPtr sess = IntPtr.Zero;
            var create = Fn<D_CreateSession>(0x0694D52E);
            var load = Fn<D_LoadSettings>(0x375DBD6B);
            var getBase = Fn<D_GetBaseProfile>(0xDA8466A0);
            var getSet = Fn<D_GetSetting>(0x73BF8338);       // legacy 4+1
            var getSet2 = Fn<D_GetSetting>(0xEA99498D);
            var destroy = Fn<D_DestroySession>(0xDAD9CFF8);
            var unload = Fn<D_Unload>(0xD22BDD7E);

            st = create(ref sess);
            sb.AppendLine("CreateSession = " + st + " h=" + sess);
            if (st != 0) return sb.ToString();
            sb.AppendLine("LoadSettings = " + load(sess));
            IntPtr hb = IntPtr.Zero;
            sb.AppendLine("GetBaseProfile = " + getBase(sess, ref hb) + " h=" + hb);

            foreach (var id in new uint[] { SETTING_SHADER_CACHE_SIZE, SETTING_SHADER_CACHE_ENABLE })
            {
                var s = NewSetting(id, 0);
                uint x = 0;
                int r = getSet != null ? getSet(sess, hb, id, ref s, ref x) : -1;
                sb.AppendLine(string.Format("旗标 0x{0:X8} GetSetting(0x73BF8338) = {1} 值={2}",
                    id, r, r == 0 ? Describe(id, GetDword(s)) : "n/a"));
                if (r != 0 && getSet2 != null)
                {
                    var s2 = NewSetting(id, 0); uint x2 = 0;
                    int r2 = getSet2(sess, hb, id, ref s2, ref x2);
                    sb.AppendLine(string.Format("旗标 0x{0:X8} GetSetting(0xEA99498D) = {1} 值={2}",
                        id, r2, r2 == 0 ? Describe(id, GetDword(s2)) : "n/a"));
                }
            }
            destroy(sess);
            if (unload != null) unload();
            return sb.ToString();
        }

        public static string Run(uint cacheValue, out bool applied)
        {
            applied = false;
            var sb = new StringBuilder();
            Log.INFO("NVIDIA 检测：nvapi 加载中（进程位数 " + (IntPtr.Size * 8) + "）");

            var init = Fn<D_Initialize>(0x0150E828);
            if (init == null) { Log.FAIL("nvapi 未找到"); return "本机没有 NVIDIA 驱动（nvapi64.dll 缺失），已跳过着色器缓存设置。"; }
            int st = init();
            if (st != 0) { Log.FAIL("NvAPI_Initialize = " + st); return "NVIDIA 驱动未就绪（NvAPI_Initialize=" + st + "），已跳过。"; }

            IntPtr sess = IntPtr.Zero;
            var create = Fn<D_CreateSession>(0x0694D52E);
            var destroy = Fn<D_DestroySession>(0xDAD9CFF8);
            var load = Fn<D_LoadSettings>(0x375DBD6B);
            var save = Fn<D_SaveSettings>(0xFCBC7E14);
            var getBase = Fn<D_GetBaseProfile>(0xDA8466A0);
            var getSet = Fn<D_GetSetting>(0x73BF8338);
            var getSet2 = Fn<D_GetSetting>(0xEA99498D);
            var setSet = Fn<D_SetSetting>(0x577DD202);
            var setSet2 = Fn<D_SetSetting>(0x8A2CF5F5);
            var unload = Fn<D_Unload>(0xD22BDD7E);

            if (create == null || load == null || save == null || getBase == null || setSet == null)
            {
                Log.FAIL("NVAPI DRS 函数地址解析失败");
                return "NVIDIA DRS 接口不可用（驱动过旧或函数被屏蔽），请在 NVIDIA 控制面板手动设置。";
            }

            st = create(ref sess);
            if (st != 0) { Log.FAIL("DRS_CreateSession = " + st); return "创建 NVAPI 会话失败（" + st + "）。"; }
            try
            {
                if (load(sess) != 0) { Log.FAIL("DRS_LoadSettings 失败"); return "读取 NVIDIA 设置库失败。"; }
                IntPtr hb = IntPtr.Zero;
                int rgb = getBase(sess, ref hb);
                if (rgb != 0 || hb == IntPtr.Zero) { Log.FAIL("DRS_GetBaseProfile = " + rgb); return "获取全局 Profile 失败（" + rgb + "）。"; }

                // 写入：着色器缓存大小 = 无限制
                var s = NewSetting(SETTING_SHADER_CACHE_SIZE, cacheValue);
                int r = setSet(sess, hb, ref s, 0, 0);
                if (r != 0 && setSet2 != null) { Log.W("SetSetting(0x577DD202)=" + r + "，改用新 ID 重试"); r = setSet2(sess, hb, ref s, 0, 0); }
                if (r != 0)
                {
                    Log.FAIL("写入着色器缓存大小失败，错误码 " + r);
                    return "写入着色器缓存大小失败（NVAPI 错误码 " + r + "）。驱动版本可能过旧（需 R440 及以上）。";
                }
                Log.OK("已写入 Shader Cache Size = " + SizeName(cacheValue) + string.Format(" (0x{0:X})", cacheValue));

                // 顺带开着色器缓存开关
                var s2 = NewSetting(SETTING_SHADER_CACHE_ENABLE, 1);
                int r2 = setSet(sess, hb, ref s2, 0, 0);
                if (r2 != 0 && setSet2 != null) r2 = setSet2(sess, hb, ref s2, 0, 0);
                Log.INFO("Shader Cache Enable 写入结果 = " + r2);

                int rs = save(sess);
                if (rs != 0) { Log.FAIL("DRS_SaveSettings = " + rs); return "保存 NVIDIA 设置库失败（" + rs + "），设置未持久化。"; }
                Log.OK("DRS_SaveSettings 完成");

                // 回读校验
                string now = "n/a";
                var chk = NewSetting(SETTING_SHADER_CACHE_SIZE, 0);
                uint x = 0;
                int rc = getSet != null ? getSet(sess, hb, SETTING_SHADER_CACHE_SIZE, ref chk, ref x) : -1;
                if (rc != 0 && getSet2 != null) { chk = NewSetting(SETTING_SHADER_CACHE_SIZE, 0); rc = getSet2(sess, hb, SETTING_SHADER_CACHE_SIZE, ref chk, ref x); }
                if (rc == 0)
                {
                    now = SizeName(GetDword(chk));
                    Log.OK("回读 Shader Cache Size = " + now);
                    applied = GetDword(chk) == cacheValue;
                }
                else Log.FAIL("回读失败，错误码 " + rc);

                sb.AppendLine("NVIDIA 着色器缓存：" + now);
                sb.AppendLine("（已写入全局 Profile；部分新版 NVIDIA App/驱动会用自己的 UI 缓存显示，" +
                              "重启 NVIDIA 控制面板或重启电脑后该值保持一致即为生效）");
                return sb.ToString();
            }
            finally
            {
                try { destroy(sess); } catch { }
                if (unload != null) { try { unload(); } catch { } }
            }
        }
    }

    // ───────────────────────── 主界面 ─────────────────────────
    sealed class MainForm : Form
    {
        // ── 一键优化页 ──
        readonly CheckBox chkCfg = new CheckBox();
        readonly CheckBox chkAll = new CheckBox();
        readonly ComboBox cmbScope = new ComboBox();
        readonly CheckBox chkMouse = new CheckBox();
        readonly CheckBox chkShader = new CheckBox();
        readonly TextBox txtSrc = new TextBox();
        readonly Button btnBrowse = new Button();
        readonly Button btnRun = new Button();
        readonly Button btnLog = new Button();
        readonly Button btnProbe = new Button();
        readonly Button btnPreview = new Button();
        readonly TextBox txtOut = new TextBox();

        // ── 职业选手页 ──
        readonly TextBox txtSearch = new TextBox();
        readonly Button btnRefresh = new Button();
        readonly Label lblProSrc = new Label();
        readonly ListBox lstPlayers = new ListBox();
        readonly TextBox txtPreview = new TextBox();
        readonly CheckBox chkCross = new CheckBox();
        readonly CheckBox chkVm = new CheckBox();
        readonly CheckBox chkVideo = new CheckBox();
        readonly Button btnApplyPro = new Button();
        readonly Button btnCopyCfg = new Button();
        readonly Button btnRollback = new Button();
        readonly Label lblProMsg = new Label();
        List<ProSettings.PlayerEntry> _players = new List<ProSettings.PlayerEntry>();
        string _playerSrc = "";
        ProSettings.Player _cur;
        string _err;
        string _initFilter;
        int _startTab;

        // 标题栏/任务栏图标：优先读嵌入的多帧 ico（16~256 都清晰），兜底用 exe 自带图标
        static Icon AppIcon()
        {
            try
            {
                using (var s = typeof(MainForm).Assembly.GetManifestResourceStream("CS2Opt.ico"))
                    if (s != null) return new Icon(s);
            }
            catch { }
            try { return Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
            catch { return null; }
        }

        public MainForm(int startTab, string initFilter)
        {

            _startTab = startTab;
            Text = "CS2Opt";
            Icon = AppIcon();
            Font = new Font("Microsoft YaHei UI", 9f);
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(1060, 740);
            MinimumSize = new Size(860, 580);
            MaximizeBox = true;
            FormBorderStyle = FormBorderStyle.Sizable;

            var tab = new TabControl { Dock = DockStyle.Fill };
            var page1 = new TabPage("一键优化") { Padding = new Padding(0) };
            var page2 = new TabPage("职业选手设置") { Padding = new Padding(0) };

            // ═════════════ Tab1：一键优化 ═════════════
            var lbl1 = new Label
            {
                Text = "① 覆盖 CS2 (730) 配置",
                Location = new Point(16, 16),
                AutoSize = true,
                Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold)
            };
            txtSrc.SetBounds(16, 42, 470, 26);
            txtSrc.ReadOnly = true;
            txtSrc.BackColor = Color.White;
            btnBrowse.SetBounds(494, 41, 110, 28);
            btnBrowse.Text = "选择文件夹...";
            btnBrowse.Click += (s, e) =>
            {
                using (var d = new FolderBrowserDialog())
                {
                    d.Description = "选择配置来源文件夹。带 local\\ 的包会整个覆盖 730，纯 cfg 包会覆盖到 730\\local\\cfg";
                    if (Directory.Exists(txtSrc.Text)) d.SelectedPath = txtSrc.Text;
                    if (d.ShowDialog() == DialogResult.OK) { txtSrc.Text = d.SelectedPath; chkCfg.Checked = true; }
                }
            };

            chkCfg.Text = "执行时覆盖 730 配置";
            chkCfg.SetBounds(16, 76, 260, 24);
            chkCfg.Checked = true;

            chkAll.Text = "覆盖全部账号（默认只覆盖当前登录账号）";
            chkAll.SetBounds(280, 76, 320, 24);

            var lblScope = new Label { Text = "覆盖范围：", Location = new Point(16, 110), AutoSize = true };
            cmbScope.SetBounds(96, 106, 260, 26);
            cmbScope.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbScope.Items.AddRange(new object[]
            {
                "自动识别（源包带 local\\ 就整个 730）",
                "整个 730（源目录即 730 根）",
                "仅 local\\cfg（只换配置）"
            });
            cmbScope.SelectedIndex = 0;

            chkMouse.Text = "② 关闭“提高指针精确度”（MouseSpeed/Threshold1/Threshold2 = 0）";
            chkMouse.SetBounds(16, 142, 600, 24);
            chkMouse.Checked = true;

            chkShader.Text = "③ NVIDIA 着色器缓存大小 → 无限制（NVAPI 写入全局 Profile）";
            chkShader.SetBounds(16, 170, 600, 24);
            chkShader.Checked = true;

            btnRun.SetBounds(16, 206, 160, 36);
            btnRun.Text = "一键执行";
            btnRun.Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold);
            btnRun.Click += (s, e) => DoRun();

            btnProbe.SetBounds(186, 206, 130, 36);
            btnProbe.Text = "检测 NVIDIA";
            btnProbe.Click += (s, e) =>
            {
                txtOut.Text = "== NVIDIA 探测 ==" + Environment.NewLine + NvTask.Probe();
                Log.INFO("手动探测 NVIDIA 完成");
            };

            btnPreview.SetBounds(446, 206, 120, 36);
            btnPreview.Text = "预览落点";
            btnPreview.Click += (s, e) =>
            {
                txtOut.Text = CfgTask.Preview(txtSrc.Text, chkAll.Checked, cmbScope.SelectedIndex);
            };

            btnLog.SetBounds(326, 206, 110, 36);
            btnLog.Text = "打开日志";
            btnLog.Click += (s, e) =>
            {
                try { System.Diagnostics.Process.Start("notepad.exe", Log.Path); }
                catch { MessageBox.Show("日志路径：" + Log.Path); }
            };

            txtOut.SetBounds(16, 252, 604, 240);
            txtOut.Multiline = true;
            txtOut.ReadOnly = true;
            txtOut.ScrollBars = ScrollBars.Vertical;
            txtOut.BackColor = Color.FromArgb(250, 250, 250);
            txtOut.Font = new Font("Consolas", 9f);

            page1.Controls.AddRange(new Control[] { lbl1, txtSrc, btnBrowse, chkCfg, chkAll, lblScope, cmbScope,
                chkMouse, chkShader, btnRun, btnProbe, btnLog, btnPreview, txtOut });

            // ═════════════ Tab2：职业选手设置 ═════════════
            var lbl2 = new Label
            {
                Text = "④ 职业选手 Crosshair / Viewmodel / Video（数据源 prosettings.net）",
                Location = new Point(16, 14),
                AutoSize = true,
                Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold)
            };

            txtSearch.SetBounds(16, 44, 250, 26);
            txtSearch.ForeColor = Color.Gray;
            txtSearch.Text = "选手名或战队名，如 donk / Spirit";
            _initFilter = initFilter;
            txtSearch.GotFocus += (s, e) =>
            {
                if (txtSearch.ForeColor == Color.Gray) { txtSearch.Text = ""; txtSearch.ForeColor = Color.Black; }
            };
            txtSearch.TextChanged += (s, e) => { if (txtSearch.ForeColor == Color.Black) FilterPlayers(); };

            btnRefresh.SetBounds(274, 43, 120, 28);
            btnRefresh.Text = "刷新选手列表";
            btnRefresh.Click += (s, e) => LoadPlayerList();

            lblProSrc.SetBounds(402, 50, 220, 20);
            lblProSrc.Text = "";

            lstPlayers.SetBounds(16, 80, 230, 320);
            lstPlayers.IntegralHeight = false;
            lstPlayers.SelectedIndexChanged += (s, e) =>
            {
                var pe = lstPlayers.SelectedItem as ProSettings.PlayerEntry;
                if (pe != null) LoadPlayer(pe.Slug);
            };

            txtPreview.SetBounds(256, 80, 364, 320);
            txtPreview.Multiline = true;
            txtPreview.ReadOnly = true;
            txtPreview.ScrollBars = ScrollBars.Both;
            txtPreview.WordWrap = false;
            txtPreview.BackColor = Color.FromArgb(250, 250, 250);
            txtPreview.Font = new Font("Consolas", 9f);

            chkCross.Text = "准心";
            chkCross.AutoSize = true;
            chkCross.Checked = true;

            chkVm.Text = "持枪视角";
            chkVm.AutoSize = true;
            chkVm.Checked = true;

            chkVideo.Text = "视频设置（分辨率/画质，跨硬件慎用）";
            chkVideo.AutoSize = true;

            // 用流式布局横排，避免高 DPI 下文字被裁或互相压住
            var flowOpts = new FlowLayoutPanel();
            flowOpts.SetBounds(12, 408, 610, 30);
            flowOpts.FlowDirection = FlowDirection.LeftToRight;
            flowOpts.WrapContents = false;
            flowOpts.AutoScroll = false;
            flowOpts.Controls.Add(chkCross);
            flowOpts.Controls.Add(chkVm);
            flowOpts.Controls.Add(chkVideo);

            btnApplyPro.SetBounds(16, 442, 180, 36);
            btnApplyPro.Text = "应用到当前账号";
            btnApplyPro.Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold);
            btnApplyPro.Click += (s, e) => ApplyPro();

            btnCopyCfg.SetBounds(200, 442, 120, 36);
            btnCopyCfg.Text = "复制命令";
            btnCopyCfg.Click += (s, e) => CopyProCfg();

            btnRollback.SetBounds(324, 442, 140, 36);
            btnRollback.Text = "回滚视频设置";
            btnRollback.Click += (s, e) => RollbackVideo();

            lblProMsg.SetBounds(16, 486, 600, 20);
            lblProMsg.Text = "";

            page2.Controls.AddRange(new Control[] { lbl2, txtSearch, btnRefresh, lblProSrc, lstPlayers, txtPreview,
                flowOpts, btnApplyPro, btnCopyCfg, btnRollback, lblProMsg });

            tab.TabPages.Add(page1);
            tab.TabPages.Add(page2);
            if (startTab > 0 && startTab < tab.TabPages.Count) tab.SelectedIndex = startTab;
            Controls.Add(tab);

            // 默认配置来源：exe 同目录下的 pack\（优先）或 cfg\
            var p1 = Path.Combine(Util.ExeDir, "pack");
            var p2 = Path.Combine(Util.ExeDir, "cfg");
            if (Directory.Exists(p1)) txtSrc.Text = p1;
            else if (Directory.Exists(p2)) txtSrc.Text = p2;

            var si = Steam.Locate();
            txtOut.Text = si.Root != null
                ? "Steam：" + si.Root + Environment.NewLine +
                  "账号：" + (si.AutoLoginUser ?? "(未登录)") + "  SteamID64=" + (si.SteamId64 ?? "?") +
                  Environment.NewLine + Environment.NewLine + "勾选要执行的项目后点【一键执行】。"
                : "未检测到 Steam 安装路径，请确认 Steam 已运行并登录。" + Environment.NewLine +
                  "（读取 HKCU\\Software\\Valve\\Steam\\SteamPath）";

            if (!TryAttachWebUi()) LoadPlayerList();
        }

        // 装得上 WebView2 就整窗换成网页界面，装不上就保留原来的 WinForms 界面（可回退）
        bool TryAttachWebUi()
        {
            try
            {
                if (!WebUi.RuntimePresent())
                {
                    Log.W("未检测到 WebView2 Runtime，继续使用旧界面");
                    return false;
                }
                var wv = WebUi.Attach(this, _initFilter, _startTab);
                Controls.Clear();
                Controls.Add(wv);
                Log.OK("已切换到 WebView2 界面");
                return true;
            }
            catch (Exception ex)
            {
                Log.W("WebView2 初始化失败，回退旧界面：" + ex.Message);
                return false;
            }
        }

        // ── 后台任务 ──
        void RunAsync(Action work, Action done)
        {
            var t = new System.Threading.Thread(delegate()
            {
                try { work(); }
                catch (Exception ex) { Log.FAIL("后台任务异常：" + ex.Message); }
                finally
                {
                    if (done != null) { try { BeginInvoke(done); } catch { } }
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        // ═════════════ 职业选手 ═════════════
        void LoadPlayerList()
        {
            btnRefresh.Enabled = false;
            lblProSrc.Text = "加载中...";
            RunAsync(
                delegate()
                {
                    string src;
                    _players = ProSettings.GetPlayerList(out src);
                    _playerSrc = src;
                },
                delegate()
                {
                    btnRefresh.Enabled = true;
                    if (!string.IsNullOrEmpty(_initFilter)) { txtSearch.ForeColor = Color.Black; txtSearch.Text = _initFilter; }
                    lblProSrc.Text = "共 " + _players.Count + " 位（" + _playerSrc + "）";
                    FilterPlayers();
                    if (lstPlayers.Items.Count > 0 && lstPlayers.SelectedIndex < 0) lstPlayers.SelectedIndex = 0;
                    BackfillTeams();
                });
        }

        // 列表里有几位只在菜单位出现、拿不到战队的选手，启动后后台补一次（按战队搜才搜得到）
        // 列表里有几位只在菜单位出现、拿不到战队的选手，启动后后台补一次（按战队搜才搜得到）
        // 注意：后台线程只做网络抓取，所有对 _players 的修改都回主线程做，否则会和 UI 遍历撞车崩进程
        void BackfillTeams()
        {
            var missing = new List<ProSettings.PlayerEntry>();
            foreach (var e in _players) if (string.IsNullOrEmpty(e.Team)) missing.Add(e);
            if (missing.Count == 0 || missing.Count > 12) return;
            lblProSrc.Text += "  补全战队 " + missing.Count + " 位…";

            var got = new List<KeyValuePair<ProSettings.PlayerEntry, string>>();
            var dead = new List<ProSettings.PlayerEntry>();
            RunAsync(
                delegate()
                {
                    foreach (var e in missing)
                    {
                        try
                        {
                            string err;
                            var pl = ProSettings.FetchPlayer(e.Slug, out err);
                            if (pl != null && !string.IsNullOrEmpty(pl.Team))
                                got.Add(new KeyValuePair<ProSettings.PlayerEntry, string>(e, pl.Team));
                            else if (pl == null && err != null && err.Contains("没解析到"))
                                dead.Add(e);   // 页面没有 CS2 数据，多半是别的项目的选手
                        }
                        catch { }
                    }
                },
                delegate()
                {
                    foreach (var kv in got)
                    {
                        kv.Key.Team = kv.Value;
                        ProSettings.AddToCache(kv.Key.Slug, kv.Value);
                    }
                    foreach (var d in dead)
                    {
                        _players.Remove(d);
                        ProSettings.RemoveFromCache(d.Slug);
                    }
                    // Team 变了，ListBox 缓存的项文本要重建才会刷新
                    var keep = lstPlayers.SelectedItem;
                    FilterPlayers();
                    if (keep != null)
                    {
                        int idx = lstPlayers.Items.IndexOf(keep);
                        if (idx >= 0) lstPlayers.SelectedIndex = idx;
                    }
                    lblProSrc.Text = (txtSearch.ForeColor == Color.Black && txtSearch.Text.Trim().Length > 0 ? "匹配 " : "共 ")
                        + (txtSearch.ForeColor == Color.Black && txtSearch.Text.Trim().Length > 0 ? lstPlayers.Items.Count.ToString() : _players.Count.ToString())
                        + " 位（" + _playerSrc + "）";
                });
        }

        void FilterPlayers()
        {
            var kw = txtSearch.ForeColor == Color.Black ? txtSearch.Text.Trim() : "";
            lstPlayers.BeginUpdate();
            lstPlayers.Items.Clear();
            int n = 0;
            bool exact = false;
            foreach (var pe in _players)
            {
                if (kw.Length == 0
                    || pe.Slug.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0
                    || (pe.Team ?? "").IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    lstPlayers.Items.Add(pe);
                    n++;
                    if (string.Equals(pe.Slug, kw, StringComparison.OrdinalIgnoreCase)) exact = true;
                }
            }
            // 列表页只收录主力选手，rain / device 这类不在表里 —— 给个直接抓取的入口
            if (kw.Length > 0 && n == 0 && !exact && Regex.IsMatch(kw, "^[A-Za-z0-9_\\.\\-]+$"))
                lstPlayers.Items.Add(new ProSettings.PlayerEntry { Slug = kw, IsDirect = true });

            lstPlayers.EndUpdate();
            lblProSrc.Text = kw.Length > 0
                ? "匹配 " + n + " 位（" + _playerSrc + "）"
                : "共 " + _players.Count + " 位（" + _playerSrc + "）";
        }

        void LoadPlayer(string slug)
        {
            lblProMsg.Text = "抓取 " + slug + " ...";
            txtPreview.Text = "正在从 prosettings.net 获取 " + slug + " 的设置...";
            _err = null;
            RunAsync(
                delegate()
                {
                    string err;
                    var pl = ProSettings.FetchPlayer(slug, out err);
                    _cur = pl;
                    _err = err;
                },
                delegate()
                {
                    if (_cur == null || !string.Equals(_cur.Slug, slug, StringComparison.OrdinalIgnoreCase))
                    {
                        txtPreview.Text = "获取失败：" + (_err ?? "未知错误");
                        lblProMsg.Text = "失败";
                        return;
                    }
                    if (!string.IsNullOrEmpty(_cur.Team))
                    {
                        ProSettings.AddToCache(_cur.Slug, _cur.Team);
                        bool exists = false;
                        foreach (var e in _players)
                            if (string.Equals(e.Slug, _cur.Slug, StringComparison.OrdinalIgnoreCase)) { e.Team = _cur.Team; exists = true; break; }
                        if (!exists) _players.Add(new ProSettings.PlayerEntry { Slug = _cur.Slug, Team = _cur.Team });
                    }
                    txtPreview.Text = ProSettings.Preview(_cur);
                    txtPreview.SelectionStart = 0;
                    txtPreview.ScrollToCaret();
                    lblProMsg.Text = "已加载 " + _cur.Slug + "（" + _cur.Crosshair.Count + " 项准星参数）";
                });
        }

        string TargetCfgDir(out string why)
        {
            why = null;
            var si = Steam.Locate();
            if (si.Root == null) { why = "未找到 Steam 路径，请先运行 Steam 并登录。"; return null; }
            List<string> all;
            var hits = Steam.ResolveUserdataDirs(si, out all);
            string target = hits.Count > 0 ? hits[0] : (all.Count == 1 ? all[0] : null);
            if (target == null) { why = "未定位到当前登录账号的 userdata 目录。"; return null; }
            var cfg = Path.Combine(si.Root, "userdata", target, "730", "local", "cfg");
            if (!Directory.Exists(cfg))
            {
                why = "账号 " + target + " 没有 730\\local\\cfg 目录。\r\n先用该账号进一次 CS2，再回来应用。\r\n路径：" + cfg;
                return null;
            }
            return cfg;
        }

        void ApplyPro()
        {
            if (_cur == null) { MessageBox.Show("先在左侧选一位选手。", "提示"); return; }
            if (!chkCross.Checked && !chkVm.Checked && !chkVideo.Checked)
            { MessageBox.Show("至少勾选一项（准星 / 视模型 / 视频设置）。", "提示"); return; }

            string why;
            var cfgDir = TargetCfgDir(out why);
            if (cfgDir == null) { MessageBox.Show(why, "无法应用", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }

            if (chkVideo.Checked)
            {
                var r = MessageBox.Show(
                    "视频设置项包含分辨率、显示模式和画质档位，与显卡/显示器强相关。\r\n" +
                    "在别人的机器上套用可能导致黑屏或分辨率不支持。\r\n\r\n原文件会先备份，确定继续？",
                    "确认", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (r != DialogResult.Yes) return;
            }

            var res = ProSettings.Apply(_cur, chkCross.Checked, chkVm.Checked, chkVideo.Checked, cfgDir, _cur.Slug);
            txtPreview.Text = res.Text.ToString();
            txtPreview.SelectionStart = 0;
            lblProMsg.Text = "已应用，共写入 " + res.Changes + " 项";
            MessageBox.Show(res.Text.ToString(), "应用完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        void CopyProCfg()
        {
            if (_cur == null) { MessageBox.Show("先在左侧选一位选手。", "提示"); return; }
            var body = ProSettings.BuildCfg(_cur, chkCross.Checked, chkVm.Checked);
            if (body.Trim().Length == 0) { MessageBox.Show("没有可复制的命令（未勾选准星/视模型）。", "提示"); return; }
            try
            {
                Clipboard.SetText(body);
                lblProMsg.Text = "命令已复制，游戏控制台可直接粘贴";
            }
            catch (Exception ex) { MessageBox.Show("复制失败：" + ex.Message); }
        }
        // 视频设置写坏了（比如 HDR 被打开导致画面发白）就一键回到上次应用前的状态
        void RollbackVideo()
        {
            var bkRoot = Path.Combine(Util.ExeDir, "backup");
            if (!Directory.Exists(bkRoot)) { MessageBox.Show("没有找到备份目录：" + bkRoot); return; }
            string latest = null;
            foreach (var d in Directory.GetDirectories(bkRoot, "pro_*"))
                if (latest == null || string.Compare(d, latest, StringComparison.OrdinalIgnoreCase) > 0) latest = d;
            if (latest == null) { MessageBox.Show("没有找到任何视频设置备份。"); return; }

            var src = Path.Combine(latest, "cs2_video.txt");
            if (!File.Exists(src))
            {
                MessageBox.Show("最新的备份里没有 cs2_video.txt：\r\n" + latest + "\r\n\r\n" +
                    "（备份只保留当时被改动过的那几个文件）", "无法回滚");
                return;
            }

            string why;
            var cfgDir = TargetCfgDir(out why);
            if (cfgDir == null) { MessageBox.Show(why, "无法回滚"); return; }

            try
            {
                var procs = System.Diagnostics.Process.GetProcessesByName("cs2");
                if (procs.Length > 0) { MessageBox.Show("请先完全退出 CS2 再回滚。", "提示"); return; }

                var dst = Path.Combine(cfgDir, "cs2_video.txt");
                if (File.Exists(dst))
                    File.Copy(dst, dst + ".beforeRollback", true);
                File.Copy(src, dst, true);
                Log.OK("已从备份恢复 cs2_video.txt：" + src + " → " + dst);
                MessageBox.Show("已恢复：" + latest + "\r\n→ " + dst +
                    "\r\n\r\n重启 CS2 后生效。", "回滚完成");
            }
            catch (Exception ex)
            {
                Log.FAIL("回滚失败：" + ex.Message);
                MessageBox.Show("回滚失败：" + ex.Message);
            }
        }


        // ═════════════ 一键优化 ═════════════
        void DoRun()
        {
            if (!Util.IsAdmin())
            {
                MessageBox.Show("当前不是管理员权限，部分操作可能失败。\r\n请右键 → 以管理员身份运行。", "提示",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            btnRun.Enabled = false;
            var sb = new StringBuilder();
            Log.W("========== 开始执行 ==========");
            Log.INFO("exe 目录：" + Util.ExeDir + "  管理员：" + Util.IsAdmin());

            try
            {
                if (chkCfg.Checked)
                {
                    sb.AppendLine("【① 730 配置】");
                    int ok, fail;
                    var r = CfgTask.Run(txtSrc.Text, chkAll.Checked, cmbScope.SelectedIndex, out ok, out fail);
                    sb.AppendLine(r ?? "完成");
                    if (fail > 0) sb.AppendLine("有 " + fail + " 个文件写入失败，详见日志。");
                    sb.AppendLine();
                }

                if (chkMouse.Checked)
                {
                    sb.AppendLine("【② 提高指针精确度】");
                    sb.AppendLine(MouseTask.Run());
                    sb.AppendLine();
                }

                if (chkShader.Checked)
                {
                    sb.AppendLine("【③ NVIDIA 着色器缓存】");
                    bool applied;
                    sb.AppendLine(NvTask.Run(NvTask.CACHE_UNLIMITED, out applied));
                    sb.AppendLine();
                }

                sb.AppendLine("日志文件：" + Log.Path);
            }
            catch (Exception ex)
            {
                Log.FAIL("未捕获异常：" + ex);
                sb.AppendLine("发生异常：" + ex.Message);
            }
            finally
            {
                btnRun.Enabled = true;
                txtOut.Text = sb.ToString();
                Log.W("========== 执行结束 ==========");
                MessageBox.Show("执行完毕，详情见窗口与 log.txt。", "完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Log.Init(Util.ExeDir);

            if (args.Length > 0 && args[0].Equals("--730-up", StringComparison.OrdinalIgnoreCase))
            {
                if (!CloudCfg.Load(Util.ExeDir)) { Console.WriteLine("失败：读不到 cs2opt-cloud.ini"); return; }
                if (!EnsureCliAuth()) { Console.WriteLine("失败：未登录（先 --ui-login）"); return; }
                string note = null;
                for (int i = 1; i < args.Length; i++)
                    if (args[i].Equals("--note", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                        note = args[++i];
                string i730, e730;
                if (!Ops.Upload730(note, out i730, out e730)) { Console.WriteLine("失败：" + e730); return; }
                Console.WriteLine("OK  " + i730);
                return;
            }
            if (args.Length > 0 && args[0].Equals("--730-down", StringComparison.OrdinalIgnoreCase))
            {
                if (!CloudCfg.Load(Util.ExeDir)) { Console.WriteLine("失败：读不到 cs2opt-cloud.ini"); return; }
                if (!EnsureCliAuth()) { Console.WriteLine("失败：未登录（先 --ui-login）"); return; }
                bool clean = false;
                string note = null;
                for (int i = 1; i < args.Length; i++)
                {
                    if (args[i].Equals("--clean", StringComparison.OrdinalIgnoreCase)) clean = true;
                    else if (args[i].Equals("--note", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) note = args[++i];
                    else if (!args[i].StartsWith("--")) note = args[i];
                }

                string i730, e730;
                if (!Ops.Download730(note, null, clean, out i730, out e730)) { Console.WriteLine("失败：" + e730); return; }
                Console.WriteLine("OK  " + i730);
                return;
            }
            if (args.Length > 2 && args[0].Equals("--signup", StringComparison.OrdinalIgnoreCase))
            {
                if (!CloudCfg.Load(Util.ExeDir)) { Console.WriteLine("失败：读不到 cs2opt-cloud.ini"); return; }
                string es;
                string inv = args.Length > 3 ? args[3] : null;
                if (!Cloud.Signup(args[1].Trim(), args[2], inv, out es)) { Console.WriteLine("失败：" + es); return; }
                Cloud.SaveToken(Path.Combine(Util.ExeDir, "auth.dat"));
                Console.WriteLine("OK  已注册并登录 " + Cloud.Email + "  id=" + Cloud.UserId);
                return;
            }
            if (args.Length > 0 && args[0].Equals("--ui-login", StringComparison.OrdinalIgnoreCase))
            {
                if (!CloudCfg.Load(Util.ExeDir)) { Console.WriteLine("失败：读不到 cs2opt-cloud.ini"); return; }
                if (CloudCfg.UserEmail.Length == 0 || CloudCfg.UserPassword.Length == 0)
                { Console.WriteLine("失败：ini 里缺少 SUPABASE_EMAIL / SUPABASE_PASSWORD"); return; }
                string el;
                if (!Cloud.Login(CloudCfg.UserEmail, CloudCfg.UserPassword, out el))
                { Console.WriteLine("失败：" + el); return; }
                Cloud.SaveToken(Path.Combine(Util.ExeDir, "auth.dat"));
                Console.WriteLine("OK  已登录 " + Cloud.Email + "，token 已存 auth.dat（下次打开界面自动带登录态）");
                return;
            }
            if (args.Length > 0 && args[0].Equals("--fix-teams", StringComparison.OrdinalIgnoreCase))
            {
                FixTeams();
                return;
            }
            if (args.Length > 0 && args[0].Equals("--sync-all", StringComparison.OrdinalIgnoreCase))
            {
                SyncAll(args);
                return;
            }
            if (args.Length > 0 && args[0].Equals("--sync-to-cloud", StringComparison.OrdinalIgnoreCase))
            {
                SyncToCloud(args);
                return;
            }
            if (args.Length > 0 && (args[0].Equals("--pack-push", StringComparison.OrdinalIgnoreCase)
                                 || args[0].Equals("--pack-pull", StringComparison.OrdinalIgnoreCase)
                                 || args[0].Equals("--pack-list", StringComparison.OrdinalIgnoreCase)))
            {
                PackCmd(args);
                return;
            }
            if (args.Length > 0 && args[0].Equals("--probe", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine(NvTask.Probe());
                return;
            }
            if (args.Length > 0 && args[0].Equals("--mouse", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine(MouseTask.Run());
                return;
            }
            if (args.Length > 1 && args[0].Equals("--cfg", StringComparison.OrdinalIgnoreCase))
            {
                int okc, failc;
                bool all = false;
                int scope = 0;
                for (int i = 2; i < args.Length; i++)
                {
                    var a = args[i];
                    if (a.Equals("--all", StringComparison.OrdinalIgnoreCase)) all = true;
                    else if (a.Equals("--scope", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    {
                        var v = args[++i];
                        if (v.Equals("730", StringComparison.OrdinalIgnoreCase) || v.Equals("whole", StringComparison.OrdinalIgnoreCase)) scope = 1;
                        else if (v.Equals("cfg", StringComparison.OrdinalIgnoreCase)) scope = 2;
                        else scope = 0;
                    }
                }
                Console.WriteLine(CfgTask.Run(args[1], all, scope, out okc, out failc));
                Console.WriteLine(string.Format("写入 {0} 个文件，失败 {1} 个", okc, failc));
                return;
            }
            if (args.Length > 1 && args[0].Equals("--preview", StringComparison.OrdinalIgnoreCase))
            {
                int sc = 0;
                for (int i = 2; i < args.Length; i++)
                {
                    if (args[i].Equals("--scope", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    {
                        var vv = args[++i];
                        sc = vv.Equals("730", StringComparison.OrdinalIgnoreCase) ? 1 : (vv.Equals("cfg", StringComparison.OrdinalIgnoreCase) ? 2 : 0);
                    }
                }
                Console.WriteLine(CfgTask.Preview(args[1], false, sc));
                return;
            }
            if (args.Length > 1 && args[0].Equals("--pro", StringComparison.OrdinalIgnoreCase))
            {
                string e2;
                var pl = ProSettings.FetchPlayer(args[1], out e2);
                if (pl == null) { Console.WriteLine("失败：" + e2); return; }
                Console.WriteLine(ProSettings.Preview(pl));
                List<string> sk;
                var vkv = ProSettings.BuildVideoKv(pl, out sk);
                Console.WriteLine("--- 视频映射到 cs2_video.txt ---");
                foreach (var kv in vkv) Console.WriteLine("  " + kv.Key + " = " + kv.Value);
                if (sk.Count > 0) Console.WriteLine("  未映射: " + string.Join(", ", sk.ToArray()));
                Console.WriteLine("--- 生成 cfg ---");
                Console.Write(ProSettings.BuildCfg(pl, true, true));
                return;
            }
            if (args.Length > 1 && args[0].Equals("--pro-fetch", StringComparison.OrdinalIgnoreCase))
            {
                if (!CloudCfg.Load(Util.ExeDir)) { Console.WriteLine("失败：读不到 cs2opt-cloud.ini"); return; }
                string ef;
                bool pushed;
                var row = Ops.FetchAndCache(args[1], out ef, out pushed);
                if (row == null) { Console.WriteLine("失败：" + ef); return; }
                Console.WriteLine(string.Format("OK  {0} · {1} · {2}  convars={3} video={4}  pushed={5}",
                    row.slug, row.team ?? "-", row.country ?? "--",
                    row.convars_json == null ? 0 : row.convars_json.Count,
                    row.video_json == null ? 0 : row.video_json.Count, pushed));
                Console.WriteLine("本地缓存：" + System.IO.Path.Combine(Ops.ExtraDir, row.slug + ".json"));
                return;
            }
            if (args.Length > 1 && args[0].Equals("--crosshair-code", StringComparison.OrdinalIgnoreCase))
            {
                if (!CloudCfg.Load(Util.ExeDir)) { Console.WriteLine("失败：读不到 cs2opt-cloud.ini"); return; }
                string ec;
                var row = Cloud.Player(args[1], out ec);
                if (row == null) { Console.WriteLine("失败：" + ec); return; }
                var pl = ProSettings.FromRow(row);
                Console.WriteLine("debug: " + CrosshairCode.Debug(pl.Crosshair));
                Console.WriteLine("准星码   = " + CrosshairCode.Encode(pl.Crosshair));
                Console.WriteLine("viewmodel 命令   = " + CrosshairCode.ViewmodelCommand(pl.Viewmodel));
                return;
            }
            if (args.Length > 1 && args[0].Equals("--pro-cloud", StringComparison.OrdinalIgnoreCase))
            {
                if (!CloudCfg.Load(Util.ExeDir)) { Console.WriteLine("失败：读不到 cs2opt-cloud.ini"); return; }
                string ec;
                var row = Cloud.Player(args[1], out ec);
                if (row == null) { Console.WriteLine("失败：" + ec); return; }

                var payload = new ProSettings.CloudPayload
                {
                    Slug = row.slug, Name = row.name, Team = row.team,
                    Country = row.country, RealName = row.real_name, Avatar = row.avatar_url,
                };
                foreach (var kv in row.Convars()) payload.Convars[kv.Key] = kv.Value;
                foreach (var kv in row.Typed()) payload.Types[kv.Key] = kv.Value;
                foreach (var kv in row.Video()) payload.Video[kv.Key] = kv.Value;
                if (row.video_skipped != null) payload.VideoSkipped.AddRange(row.video_skipped);

                var pl = ProSettings.FromCloud(payload);
                Console.WriteLine(string.Format("云端：{0} · {1} · {2}  （真名 {3}）",
                    row.slug, row.team ?? "-", row.country ?? "--", row.real_name ?? "-"));
                Console.WriteLine("头像：" + (row.avatar_url ?? "无"));
                Console.WriteLine(ProSettings.Preview(pl));
                Console.WriteLine("--- 生成 cfg ---");
                Console.Write(ProSettings.BuildCfg(pl, true, true));
                return;
            }
            if (args.Length > 0 && args[0].Equals("--players", StringComparison.OrdinalIgnoreCase))
            {
                string src;
                var list = ProSettings.GetPlayerList(out src);
                Console.WriteLine("来源：" + src + "  共 " + list.Count + " 位");
                Console.WriteLine(string.Join(", ", list.ConvertAll(x => x.ToString()).ToArray()));
                return;
            }
            if (args.Length > 1 && args[0].Equals("--pro-apply", StringComparison.OrdinalIgnoreCase))
            {
                string e2;
                var pl = ProSettings.FetchPlayer(args[1], out e2);
                if (pl == null) { Console.WriteLine("失败：" + e2); return; }
                var dir = args.Length > 2 ? args[2] : null;
                if (dir == null)
                {
                    Console.WriteLine("用法：CS2Opt.exe --pro-apply <选手> <730\\local\\cfg 目录>");
                    return;
                }
                var res = ProSettings.Apply(pl, true, true, true, dir, pl.Slug);
                Console.WriteLine(res.Text.ToString());
                Console.WriteLine("共写入 " + res.Changes + " 项");
                return;
            }
            if (args.Length > 1 && args[0].Equals("--shader", StringComparison.OrdinalIgnoreCase))
            {
                uint v;
                var raw = args[1].Trim();
                if (raw.Equals("unlimited", StringComparison.OrdinalIgnoreCase)) v = NvTask.CACHE_UNLIMITED;
                else if (!uint.TryParse(raw, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v))
                { Console.WriteLine("用法：CS2Opt.exe --shader unlimited | --shader <十六进制值，如 1000>"); return; }
                bool ap;
                Console.WriteLine(NvTask.Run(v, out ap));
                Console.WriteLine("写入后回读一致 = " + ap);
                return;
            }
            int startTab = 0;
            string initFilter = null;
            foreach (var a in args)
                if (a.Equals("--pro-ui", StringComparison.OrdinalIgnoreCase) || a.Equals("--tab2", StringComparison.OrdinalIgnoreCase))
                    startTab = 1;
                else if (!a.StartsWith("--"))
                    initFilter = a;


            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(startTab, initFilter));
        }

        // 用战队清单补齐云端缺的战队名 / 国籍（选手页的 description 不一定写战队）
        static void FixTeams()
        {
            if (!CloudCfg.Load(Util.ExeDir)) { Console.WriteLine("失败：读不到 cs2opt-cloud.ini"); return; }
            if (CloudCfg.ServiceKey.Length == 0) { Console.WriteLine("失败：缺少 service_role"); return; }

            string cache = Path.Combine(Util.ExeDir, "cache", "teams-cs2.txt");
            var members = ReadMemberList(cache);
            if (members.Count == 0) { Console.WriteLine("失败：" + cache + " 不存在或为空"); return; }

            string err;
            var cloud = Cloud.Players(out err);
            if (cloud == null) { Console.WriteLine("失败：读云端 " + err); return; }

            var bySlug = new Dictionary<string, PlayerRow>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in cloud) if (r != null) bySlug[r.slug] = r;

            int ft = 0, fc = 0, miss = 0, fail = 0;
            foreach (var m in members)
            {
                PlayerRow r;
                if (!bySlug.TryGetValue(m.Slug, out r)) { miss++; continue; }

                string t = string.IsNullOrEmpty(r.team) ? m.Team : null;
                string c = string.IsNullOrEmpty(r.country) ? m.Country : null;
                if (t == null && c == null) continue;

                if (!Cloud.PatchPlayer(m.Slug, t, c, out err))
                {
                    fail++;
                    Console.WriteLine("失败  " + m.Slug + "  " + err);
                    continue;
                }
                if (t != null) ft++;
                if (c != null) fc++;
            }
            Console.WriteLine(string.Format("补齐：战队 {0} 位，国籍 {1} 位；清单有但云端没有 {2} 位；失败 {3}",
                ft, fc, miss, fail));
        }

        // ─────────── 全量：扫所有战队 → 拿全部 CS2 队员 → 逐个抓 → 上云 ───────────
        // 命令行入口统一的登录准备：先试 auth.dat，再退回 ini 凭据
        static bool EnsureCliAuth()
        {
            try
            {
                if (Cloud.LoadToken(Path.Combine(Util.ExeDir, "auth.dat")))
                {
                    string e0;
                    if (Cloud.EnsureAuth(out e0))
                    {
                        Console.WriteLine("账号：" + Cloud.Email + "   id=" + Cloud.UserId + "（界面登录态）");
                        return true;
                    }
                }
            }
            catch { }

            if (CloudCfg.UserEmail.Length == 0 || CloudCfg.UserPassword.Length == 0) return false;

            string err;
            if (!Cloud.Login(CloudCfg.UserEmail, CloudCfg.UserPassword, out err))
            {
                Console.WriteLine("失败：登录云端 " + err);
                return false;
            }
            Console.WriteLine("账号：" + Cloud.Email + "   id=" + Cloud.UserId + "（ini 凭据）");
            return true;
        }

        static void SyncAll(string[] args)
        {
            if (!CloudCfg.Load(Util.ExeDir)) { Console.WriteLine("失败：读不到 cs2opt-cloud.ini"); return; }
            if (CloudCfg.ServiceKey.Length == 0) { Console.WriteLine("失败：缺少 service_role，无法写云端"); return; }

            bool teamsOnly = false;
            bool fromList = false;
            int limit = 0;
            for (int i = 1; i < args.Length; i++)
            {
                var a = args[i];
                if (a.Equals("--teams-only", StringComparison.OrdinalIgnoreCase)) teamsOnly = true;
                else if (a.Equals("--from-list", StringComparison.OrdinalIgnoreCase)) fromList = true;
                else if (a.Equals("--limit", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    int.TryParse(args[++i], out limit);
            }

            string err;
            string cache = Path.Combine(Util.ExeDir, "cache", "teams-cs2.txt");

            List<TeamScan.Member> members;
            if (fromList)
            {
                members = ReadMemberList(cache);
                if (members.Count == 0)
                {
                    Console.WriteLine("失败：" + cache + " 不存在或是空的，先跑一次 --sync-all --teams-only");
                    return;
                }
                Console.WriteLine("复用清单：已收录 " + members.Count + " 位（跳过战队扫描）");
            }
            else
            {
                members = TeamScan.ScanAll(msg => Console.WriteLine(msg), out err);
                if (members == null) { Console.WriteLine("失败：" + err); return; }
            }

            // 清单留一份在本地，方便复查哪些人被收录
            Directory.CreateDirectory(Path.GetDirectoryName(cache));
            var sb = new StringBuilder();
            foreach (var m in members)
                sb.AppendLine((m.Slug ?? "") + "\t" + (m.Team ?? "") + "\t" + (m.Country ?? "") + "\t" + (m.Name ?? ""));
            File.WriteAllText(cache, sb.ToString(), Encoding.UTF8);
            Console.WriteLine("候选队员 " + members.Count + " 位 → " + cache);

            if (teamsOnly) { Console.WriteLine("--teams-only：只扫描，未抓选手页"); return; }

            var have = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var cloud = Cloud.Players(out err);
            if (cloud != null) foreach (var r in cloud) if (r != null) have.Add(r.slug);
            Console.WriteLine("云端已有 " + have.Count + " 位，本次只补差额");

            int ok = 0, fail = 0, skip = 0;
            foreach (var m in members)
            {
                if (limit > 0 && ok >= limit) break;
                if (have.Contains(m.Slug)) { skip++; continue; }

                bool pushed;
                string e2;
                var row = Ops.FetchAndCache(m.Slug, m.Team, m.Country, out e2, out pushed);
                if (row == null) { Console.WriteLine("失败  " + m.Slug + "  " + e2); fail++; continue; }

                ok++;
                Console.WriteLine(string.Format("OK    {0,-16} {1,-20} {2}  convars={3}  pushed={4}",
                    row.slug, row.team ?? m.Team ?? "-", row.country ?? m.Country ?? "--",
                    row.convars_json == null ? 0 : row.convars_json.Count, pushed));

                System.Threading.Thread.Sleep(150);
                if (ok % 25 == 0)
                    Console.WriteLine("--- 进度：新抓 " + ok + " / 跳过 " + skip + " / 失败 " + fail + " / 候选 " + members.Count);
            }
            Console.WriteLine(string.Format("完成：新抓 {0}，已有跳过 {1}，失败 {2}", ok, skip, fail));
        }

        static List<TeamScan.Member> ReadMemberList(string path)
        {
            var list = new List<TeamScan.Member>();
            if (!File.Exists(path)) return list;
            foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
            {
                var p = line.Split('\t');
                if (p.Length < 1 || p[0].Trim().Length == 0) continue;
                list.Add(new TeamScan.Member
                {
                    Slug = p[0].Trim(),
                    Team = p.Length > 1 ? p[1].Trim() : null,
                    Country = p.Length > 2 ? p[2].Trim() : null,
                    Name = p.Length > 3 ? p[3].Trim() : null,
                });
            }
            return list;
        }

        // ─────────── 抓取并同步到云端（不需要管理员权限）───────────
        // 复用 ProSettings 的抓取与归一化，只把落点从 vcfg 文件换成 players 表
        static void SyncToCloud(string[] args)
        {
            if (!CloudCfg.Load(Util.ExeDir))
            {
                Console.WriteLine("失败：读不到 cs2opt-cloud.ini（需要 SUPABASE_URL / SUPABASE_ANON_KEY）");
                return;
            }
            if (CloudCfg.ServiceKey.Length == 0)
            {
                Console.WriteLine("失败：缺少 service_role key，无法写入云端");
                return;
            }
            Console.WriteLine("云端：" + CloudCfg.Url);

            int limit = 0;
            int stale = 0;
            string only = null;
            bool fromList = false;
            for (int i = 1; i < args.Length; i++)
            {
                if (args[i].Equals("--limit", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    int.TryParse(args[++i], out limit);
                else if (args[i].Equals("--if-stale", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    int.TryParse(args[++i], out stale);
                else if (args[i].Equals("--only", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    only = args[++i];
                else if (args[i].Equals("--from-list", StringComparison.OrdinalIgnoreCase))
                    fromList = true;
            }

            if (stale > 0)
            {
                string fe;
                if (Cloud.IsFresh(stale, out fe))
                {
                    Console.WriteLine("云端数据还在 " + stale + " 天有效期内，跳过抓取。");
                    return;
                }
                if (!string.IsNullOrEmpty(fe)) Console.WriteLine("检查新鲜度失败（" + fe + "），继续抓取。");
            }

            string src;
            List<ProSettings.PlayerEntry> list;
            if (only != null)
            {
                list = new List<ProSettings.PlayerEntry>();
                list.Add(new ProSettings.PlayerEntry { Slug = only });
                src = "指定选手";
            }
            else if (fromList)
            {
                // 全量重抓：用战队扫描留下的完整清单（766 位，含替补），而不是列表页那 105 位
                var members = ReadMemberList(Path.Combine(Util.ExeDir, "cache", "teams-cs2.txt"));
                if (members.Count == 0)
                {
                    Console.WriteLine("失败：cache\\teams-cs2.txt 不存在或为空，先跑一次 --sync-all --teams-only");
                    return;
                }
                list = new List<ProSettings.PlayerEntry>();
                foreach (var m in members) list.Add(new ProSettings.PlayerEntry { Slug = m.Slug, Team = m.Team });
                src = "teams-cs2.txt 清单";
            }
            else list = ProSettings.GetPlayerList(out src);
            Console.WriteLine("来源：" + src + "  待同步 " + list.Count + " 位");

            int ok = 0, fail = 0;
            foreach (var e in list)
            {
                if (limit > 0 && ok >= limit) break;

                string err;
                var p = ProSettings.FetchPlayer(e.Slug, out err);
                if (p == null) { Console.WriteLine("失败  " + e.Slug + "  " + err); fail++; continue; }

                var payload = ProSettings.ToCloudPayload(p);
                if (string.IsNullOrEmpty(payload.Team) && !string.IsNullOrEmpty(e.Team))
                    payload.Team = e.Team;   // 页面上没写战队时，用列表页拿到的「选手↔战队」映射补上

                if (!Cloud.SyncPlayer(payload, Ops.TeamRankOf(payload.Team), Ops.PlayerRankOf(payload.Slug), out err))
                {
                    Console.WriteLine("失败  " + e.Slug + "  写云端：" + err);
                    fail++;
                    continue;
                }
                ok++;
                Console.WriteLine(string.Format("OK    {0,-14} {1,-16} {2}  convars={3} video={4}{5}",
                    payload.Slug, payload.Team ?? "", payload.Country ?? "--",
                    payload.Convars.Count, payload.Video.Count,
                    (string.IsNullOrEmpty(payload.Name) || payload.Name == payload.Slug) ? "" : "  name=" + payload.Name));

                if (ok % 5 == 0) System.Threading.Thread.Sleep(1500);   // 礼貌间隔，别把 prosettings 抓穿
            }
            Console.WriteLine(string.Format("完成：成功 {0}，失败 {1}", ok, fail));
        }

        // ─────────── 配置包：上传 / 下载 / 列表 ───────────
        static void PackCmd(string[] args)
        {
            if (!CloudCfg.Load(Util.ExeDir)) { Console.WriteLine("失败：读不到 cs2opt-cloud.ini"); return; }

            // 优先用界面上已登录的账号，命令行和 UI 看到的是同一份数据
            string tokenPath = Path.Combine(Util.ExeDir, "auth.dat");
            string err;
            bool authed = false;
            if (Cloud.LoadToken(tokenPath))
            {
                string e0;
                if (Cloud.EnsureAuth(out e0))
                {
                    Console.WriteLine("账号：" + Cloud.Email + "   id=" + Cloud.UserId + "（界面登录态）");
                    authed = true;
                }
            }
            if (!authed)
            {
                if (CloudCfg.UserEmail.Length == 0 || CloudCfg.UserPassword.Length == 0)
                {
                    Console.WriteLine("失败：既没有登录态，cs2opt-cloud.ini 里也没有 SUPABASE_EMAIL / SUPABASE_PASSWORD");
                    return;
                }
                if (!Cloud.Login(CloudCfg.UserEmail, CloudCfg.UserPassword, out err))
                {
                    Console.WriteLine("失败：登录云端 " + err);
                    return;
                }
                Console.WriteLine("账号：" + Cloud.Email + "   id=" + Cloud.UserId + "（ini 凭据）");
            }

            string cmd = args[0].ToLowerInvariant();
            string name = null, version = "v1", keyFile = null, outDir = null, src = null, note = null;
            for (int i = 1; i < args.Length; i++)
            {
                var a = args[i].ToLowerInvariant();
                if (a == "--name" && i + 1 < args.Length) name = args[++i];
                else if (a == "--version" && i + 1 < args.Length) version = args[++i];
                else if (a == "--key" && i + 1 < args.Length) keyFile = args[++i];
                else if (a == "--note" && i + 1 < args.Length) note = args[++i];
                else if (a == "--out" && i + 1 < args.Length) outDir = args[++i];
                else if (!a.StartsWith("--") && src == null) src = args[i];
            }

            if (cmd == "--pack-list")
            {
                var list = Pack.List(out err);
                if (list == null) { Console.WriteLine("失败：" + err); return; }
                Console.WriteLine("共 " + list.Count + " 个配置包");
                foreach (var m in list)
                    Console.WriteLine(string.Format("  {0,-16} {1,-5} {2,7} KB  sha256={3}",
                        m.name, m.version, m.size_bytes / 1024,
                        m.sha256.Length > 16 ? m.sha256.Substring(0, 16) : m.sha256));
                return;
            }

            if (cmd == "--pack-push")
            {
                if (src == null)
                {
                    Console.WriteLine("用法：--pack-push <目录> [--name X] [--version v1] [--key 私钥文件]");
                    return;
                }
                if (name == null) name = new DirectoryInfo(Path.GetFullPath(src).TrimEnd('\\')).Name;

                string priv = null;
                if (keyFile != null)
                {
                    if (!File.Exists(keyFile)) { Console.WriteLine("失败：指定的私钥不存在：" + keyFile); return; }
                    priv = File.ReadAllText(keyFile).Trim();
                }
                else priv = Ops.ReadPrivateKey();
                if (priv == null) Console.WriteLine("信息  没有私钥，这个包不签名（下载时只校验 sha256）");

                string info;
                if (!Pack.Push(src, name, version, note, priv, 64L * 1024 * 1024, out info, out err))
                { Console.WriteLine("失败：" + err); return; }
                Console.WriteLine("OK   " + info);
                return;
            }

            if (name == null) name = src;   // pull 的位置参数就是包名
            if (name == null)
            {
                Console.WriteLine("用法：--pack-pull <name> [--version v1] [--out 目录]");
                return;
            }
            if (outDir == null) outDir = Path.Combine(Util.ExeDir, "packs", name + "-" + version);

            string pinfo;
            if (!Pack.Pull(name, note, version, outDir, out pinfo, out err)) { Console.WriteLine("失败：" + err); return; }
            Console.WriteLine("OK   " + pinfo);
            Console.WriteLine("下一步：CS2Opt.exe --cfg \"" + outDir + "\" --scope 730");
        }
    }
}
