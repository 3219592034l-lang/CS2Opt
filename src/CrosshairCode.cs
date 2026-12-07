// CS2 准星分享码编码器（Rush Hour 格式，"CS" + 44 位 base57）
// 算法对齐 prosettings.net 的 copy-config.js：encodeRushHourCrosshair
// 布局（32 字节，b[0] 是校验）：
//   0 校验  1 版本  2-3 屏幕高  4 样式/跟随后坐/中心点/T 形
//   5-8 RGB+alpha  9-12 轮廓 RGBA  13 粗细+轮廓宽
//   14-15 gap(int16)  16 长度  17 扩散上限
//   18-21 打包位（分裂距离/内外透明度/尺寸比/镜内准星用色）
//   22 镜内点缩放  23-31 保留
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace CS2Opt
{
    static class CrosshairCode
    {
        const string Dict = "ABCDEFGHJKLMNOPQRSTUVWXYZabcdefhijkmnopqrstuvwxyz23456789";
        const int DictLen = 57;

        // prosettings 的样式表（下标即 style 值）
        static readonly string[][] StyleTable =
        {
            new[] { "Dynamic Cross" },
            new[] { "Dynamic Circle" },
            new[] { "Dynamic Cross (Classic)", "Dynamic Cross (Legacy)" },
            new[] { "Static Circle" },
            new[] { "Static Cross" },
            new[] { "Dynamic Cross (Legacy/Shot Feedback)", "Static Cross (Shot Feedback)" },
            new[] { "Dot Only" },
            new[] { "Dynamic Quadrant", "Dynamic Quad" },
            new[] { "Static Square" },
            new[] { "Static Quadrant" },
        };

        static int Clamp(double v, double min, double max)
        {
            if (double.IsNaN(v)) v = 0;
            return (int)Math.Round(Math.Max(min, Math.Min(max, v)), MidpointRounding.AwayFromZero);
        }

        static int Scale100(double v, double min, double max)
        {
            if (double.IsNaN(v)) v = 0;
            double c = Math.Min(Math.Max(v, min), max);
            return (int)Math.Round(100 * (c - min), MidpointRounding.AwayFromZero);
        }

        static double Num(IDictionary<string, string> cv, string k, double def)
        {
            string s;
            if (!cv.TryGetValue(k, out s) || s == null) return def;
            double d;
            return double.TryParse(s.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out d) ? d : def;
        }

        static bool Yes(IDictionary<string, string> cv, string k)
        {
            string s;
            if (!cv.TryGetValue(k, out s) || s == null) return false;
            s = s.Trim().ToLowerInvariant();
            return s == "yes" || s == "true" || s == "1";
        }

        // "No" → 0，"Yes" → 1，"Half" → 2；查不到就按 prosettings 的默认值 1
        static int OutlineOf(IDictionary<string, string> cv)
        {
            string s;
            if (!cv.TryGetValue("cl_crosshair_drawoutline", out s) || s == null) return 1;
            switch (s.Trim().ToLowerInvariant())
            {
                case "no": case "false": case "0": return 0;
                case "yes": case "true": case "1": return 1;
                case "half": case "2": return 2;
                default: return 1;
            }
        }

        // prosettings 是把 convar 值转小写下划线再去表里找；这里保持同样行为
        static int StyleOf(IDictionary<string, string> cv)
        {
            string s;
            if (!cv.TryGetValue("cl_crosshairstyle", out s) || s == null) return 7;
            string key = s.Trim().ToLowerInvariant().Replace(' ', '_');

            for (int i = 0; i < StyleTable.Length; i++)
                foreach (var name in StyleTable[i])
                {
                    var n = name.ToLowerInvariant().Replace(' ', '_');
                    if (string.Equals(n, key, StringComparison.OrdinalIgnoreCase))
                        return i;
                }

            // 值是数字就直接用
            double d;
            if (double.TryParse(s.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out d)) return Clamp(d, 0, 31);
            return 7;
        }

        public static string Debug(IDictionary<string, string> cv)
        {
            string s;
            cv.TryGetValue("cl_crosshairstyle", out s);
            string o;
            cv.TryGetValue("cl_crosshair_drawoutline", out o);
            return string.Format("style raw={0} → {1}   outline raw={2} → {3}   gap={4} len={5} thr={6} spread={7}",
                s, StyleOf(cv), o, OutlineOf(cv),
                Num(cv, "cl_crosshair_gap", 4), Num(cv, "cl_crosshair_length", 8),
                Num(cv, "cl_crosshair_thickness", 2), Num(cv, "cl_crosshair_dynamic_spread_limit", 255));
        }

        public static string Encode(IDictionary<string, string> cv)
        {
            int style = StyleOf(cv);

            int gap = Clamp(Num(cv, "cl_crosshair_gap", 4), -3840, 3840) & 0xFFFF;
            int screenH = Clamp(Num(cv, "cl_crosshair_screen_height", 1080), 240, 65535);

            long packed = (Clamp(Num(cv, "cl_crosshair_dynamic_splitdist", 3), 0, 127)
                         | (long)Scale100(Num(cv, "cl_crosshair_dynamic_splitalpha_innermod", 0), 0, 1) << 7
                         | (long)Scale100(Num(cv, "cl_crosshair_dynamic_splitalpha_outermod", 1), 0.3, 1) << 14
                         | (long)Scale100(Num(cv, "cl_crosshair_dynamic_maxdist_splitratio", 1), 0, 1) << 21
                         | (Yes(cv, "cl_ironsight_usecrosshaircolor") ? 0x10000000L : 0L)) & 0xFFFFFFFFL;

            var b = new byte[32];
            b[1] = 1;
            b[2] = (byte)(screenH & 255);
            b[3] = (byte)(screenH >> 8);
            b[4] = (byte)((31 & style)
                        | (Yes(cv, "cl_crosshair_recoil") ? 32 : 0)
                        | (Yes(cv, "cl_crosshairdot") ? 64 : 0)
                        | (Yes(cv, "cl_crosshair_t") ? 128 : 0));
            b[5] = (byte)Clamp(Num(cv, "cl_crosshaircolor_r", 0), 0, 255);
            b[6] = (byte)Clamp(Num(cv, "cl_crosshaircolor_g", 255), 0, 255);
            b[7] = (byte)Clamp(Num(cv, "cl_crosshaircolor_b", 0), 0, 255);
            b[8] = (byte)Clamp(Num(cv, "cl_crosshaircolor_a", 255), 0, 255);
            b[9] = (byte)Clamp(Num(cv, "cl_crosshairoutline_r", 0), 0, 255);
            b[10] = (byte)Clamp(Num(cv, "cl_crosshairoutline_g", 0), 0, 255);
            b[11] = (byte)Clamp(Num(cv, "cl_crosshairoutline_b", 0), 0, 255);
            b[12] = (byte)Clamp(Num(cv, "cl_crosshairoutline_a", Num(cv, "cl_crosshaircolor_a", 255)), 0, 255);
            b[13] = (byte)(Clamp(Num(cv, "cl_crosshair_thickness", 2), 0, 32) | (Clamp(OutlineOf(cv), 0, 2) << 6));
            b[14] = (byte)(gap & 255);
            b[15] = (byte)((gap >> 8) & 255);
            b[16] = (byte)Clamp(Num(cv, "cl_crosshair_length", 8), 0, 255);
            b[17] = (byte)Clamp(Num(cv, "cl_crosshair_dynamic_spread_limit", 255), 0, 255);
            b[18] = (byte)(packed & 255);
            b[19] = (byte)((packed >> 8) & 255);
            b[20] = (byte)((packed >> 16) & 255);
            b[21] = (byte)((packed >> 24) & 255);
            b[22] = (byte)Clamp(Num(cv, "cl_ironsight_dot_scale", 1), 0.1, 2);

            int sum = 0;
            for (int i = 1; i < b.Length; i++) sum += b[i];
            b[0] = (byte)(sum & 255);

            // 大端字节数组 → BigInteger（小端 + 末尾 0 保证正）→ 逐位除以 57
            var le = new byte[33];
            for (int i = 0; i < 32; i++) le[i] = b[31 - i];
            var n = new BigInteger(le);

            var sb = new StringBuilder(46);
            for (int i = 0; i < 44; i++)
            {
                sb.Append(Dict[(int)(n % DictLen)]);
                n /= DictLen;
            }
            return "CS" + sb.ToString();
        }

        // 持枪视角命令串：viewmodel_fov 68; viewmodel_offset_x 2.5; ...
        public static string ViewmodelCommand(IDictionary<string, string> cv)
        {
            var parts = new List<string>();
            foreach (var k in new[] { "viewmodel_fov", "viewmodel_offset_x", "viewmodel_offset_y", "viewmodel_offset_z" })
            {
                string v;
                if (cv.TryGetValue(k, out v) && v != null) parts.Add(k + " " + v.Trim());
            }
            return parts.Count == 0 ? null : string.Join("; ", parts.ToArray()) + ";";
        }
    }
}
