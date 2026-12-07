// 配置包上云：打包 → sha256 → RSA 签名 → 上传 Storage → 下载 → 验签 → 安全解压
// 私钥只在推送机（.supabase\pack-private.xml），exe 里只有公钥，只能验不能签
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace CS2Opt
{
    sealed class PackMeta
    {
        public string id { get; set; }
        public string user_id { get; set; }
        public string name { get; set; }
        public string version { get; set; }
        public string sha256 { get; set; }
        public string sig { get; set; }
        public string storage_path { get; set; }
        public long size_bytes { get; set; }
        public string note { get; set; }
        public string created_at { get; set; }
        public bool is_public { get; set; }
    }

    static class Pack
    {
        // 与 .supabase\pack-public.xml 一致；换密钥时同步改这里并重新编译
        const string PublicKeyXml =
            "<RSAKeyValue><Modulus>6Fy9/ImacIr+aZ2pB1z1muUU7hMI5weBUQkPzRuuIXCMj/dz/gYlv22Gcq5OQC+wk+Rvxuy0uhuA1XPMh06CGQCIut+CmkMHs7aa540QlsRb37Ud9WObi8SDp7qZpKllxWT8C4LFIjZM48aheyT+2XiAZBt8WRmFeTQtKHnyvgpYgLXVI8nl3U/9V6eFk/P+Z9P+FDNRADg7b8DNqv53OCMz+4Ff3JFSyTGVhLBWCgWmfXuxIN65YjM3Bv2wAKlBcAUugcqXLF4xM5KEW/Pu+q2VfE1sYBC5JAbkAE4Dk9b/8SATLsQV+6pcixduVanZZyYIfy5VjceX5bMFReYBYQ==</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>";

        static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };

        // 配置包里不该出现的东西：写进 730 目录后如果被误执行就是事故
        static readonly HashSet<string> BlockedExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".exe", ".dll", ".com", ".scr", ".msi", ".bat", ".cmd", ".ps1", ".psm1",
            ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta", ".lnk", ".pif", ".reg",
        };

        public static string Sha256Of(string path)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(path))
                return Hex(sha.ComputeHash(fs));
        }

        static string Hex(byte[] b)
        {
            var sb = new StringBuilder(b.Length * 2);
            foreach (var x in b) sb.Append(x.ToString("x2"));
            return sb.ToString();
        }

        // 备注做唯一键：用它算个纯 ASCII 的存储文件名，绕开中文 URL 编码问题
        static string Sha256Text(string s)
        {
            using (var sha = SHA256.Create())
                return Hex(sha.ComputeHash(Encoding.UTF8.GetBytes(s ?? "")));
        }

        // ── 打包：可排除顶层目录、跳过超大文件 ──
        public static string Build(string srcDir, string zipPath, string[] excludeTopDirs,
                                   long maxFileBytes, out int skippedFiles, out long skippedBytes)
        {
            if (File.Exists(zipPath)) File.Delete(zipPath);
            skippedFiles = 0;
            skippedBytes = 0;

            string root = Path.GetFullPath(srcDir).TrimEnd('\\');
            var ex = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (excludeTopDirs != null) foreach (var d in excludeTopDirs) ex.Add(d);

            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
                {
                    string rel = f.Substring(root.Length).TrimStart('\\');
                    string[] parts = rel.Split('\\');

                    // 任意层级的排除目录（730 的工坊缓存是 local\ugc\...，不是顶层 ugc）
                    if (ex.Count > 0)
                    {
                        bool skip = false;
                        foreach (var p in parts)
                            if (ex.Contains(p)) { skip = true; break; }
                        if (skip)
                        {
                            skippedFiles++;
                            try { skippedBytes += new FileInfo(f).Length; } catch { }
                            continue;
                        }
                    }

                    long len = 0;
                    try { len = new FileInfo(f).Length; } catch { }
                    if (maxFileBytes > 0 && len > maxFileBytes)
                    {
                        skippedFiles++;
                        skippedBytes += len;
                        continue;
                    }

                    var entry = zip.CreateEntry(rel.Replace('\\', '/'), CompressionLevel.Optimal);
                    using (var es = entry.Open())
                    using (var fs = File.OpenRead(f))
                        fs.CopyTo(es);
                }
            }
            return Sha256Of(zipPath);
        }

        public static string Build(string srcDir, string zipPath)
        {
            int sf; long sb;
            return Build(srcDir, zipPath, null, 0, out sf, out sb);
        }

        // ── 签名 / 验签 ──
        public static string Sign(string sha256, string privateKeyXml)
        {
            using (var rsa = new RSACryptoServiceProvider())
            {
                rsa.PersistKeyInCsp = false;
                rsa.FromXmlString(privateKeyXml);
                var sig = rsa.SignData(Encoding.UTF8.GetBytes(sha256), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                return Convert.ToBase64String(sig);
            }
        }

        public static bool Verify(string sha256, string sigB64)
        {
            if (string.IsNullOrEmpty(sha256) || string.IsNullOrEmpty(sigB64)) return false;
            try
            {
                using (var rsa = new RSACryptoServiceProvider())
                {
                    rsa.PersistKeyInCsp = false;
                    rsa.FromXmlString(PublicKeyXml);
                    return rsa.VerifyData(Encoding.UTF8.GetBytes(sha256),
                        Convert.FromBase64String(sigB64),
                        HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                }
            }
            catch { return false; }
        }

        // ── Storage 上传 / 下载（走登录 token，RLS 要求路径第一段 = user id）──
        static bool Upload(string objectPath, byte[] bytes, out string err)
        {
            err = null;
            string url = CloudCfg.Url + "/storage/v1/object/packs/" + objectPath;
            var req = new HttpRequestMessage(HttpMethod.Post, url);
            req.Headers.Add("apikey", CloudCfg.AnonKey);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Cloud.AccessToken);
            req.Headers.Add("x-upsert", "true");
            req.Content = new ByteArrayContent(bytes);
            req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            var r = Http.SendAsync(req).GetAwaiter().GetResult();
            if (r.IsSuccessStatusCode) return true;
            err = Cloud.ErrorText(r);
            return false;
        }

        static byte[] Download(string objectPath, out string err)
        {
            err = null;
            string url = CloudCfg.Url + "/storage/v1/object/packs/" + objectPath;
            var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Add("apikey", CloudCfg.AnonKey);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Cloud.AccessToken);
            var r = Http.SendAsync(req).GetAwaiter().GetResult();
            if (!r.IsSuccessStatusCode) { err = Cloud.ErrorText(r); return null; }
            return r.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
        }

        // ── 查表：只看自己账户上传的包 ──
        public static List<PackMeta> List(out string err)
        {
            return List(false, out err);
        }

        // all = true 时不过滤 user_id（管理员用，靠 RLS 放行）
        public static List<PackMeta> List(bool all, out string err)
        {
            err = null;
            if (!Cloud.EnsureAuth(out err)) return null;
            string url = CloudCfg.Url + "/rest/v1/packs"
                       + "?select=id,user_id,name,version,note,sha256,sig,storage_path,size_bytes,created_at"
                       + (all || Cloud.UserId.Length == 0 ? "" : "&user_id=eq." + Uri.EscapeDataString(Cloud.UserId))
                       + "&order=created_at.desc";
            var r = Cloud.Send(HttpMethod.Get, url, null, true);
            if (!r.IsSuccessStatusCode) { err = Cloud.ErrorText(r); return null; }
            try { return Json.Deserialize<List<PackMeta>>(r.Content.ReadAsStringAsync().GetAwaiter().GetResult()) ?? new List<PackMeta>(); }
            catch (Exception ex) { err = "解析失败：" + ex.Message; return null; }
        }

        // note 优先（唯一键），note 为空时才按 version 查
        public static PackMeta Find(string name, string note, string version, out string err)
        {
            err = null;
            if (!Cloud.EnsureAuth(out err)) return null;
            bool byNote = !string.IsNullOrEmpty(note);
            string url = CloudCfg.Url + "/rest/v1/packs"
                       + "?select=id,user_id,name,version,note,sha256,sig,storage_path,size_bytes,created_at"
                       + (string.IsNullOrEmpty(name) ? "" : "&name=eq." + Uri.EscapeDataString(name))
                       + (byNote ? "&note=eq." + Uri.EscapeDataString(note) : "")
                       + (!byNote && !string.IsNullOrEmpty(version) ? "&version=eq." + Uri.EscapeDataString(version) : "")
                       + (Cloud.UserId.Length > 0 ? "&user_id=eq." + Uri.EscapeDataString(Cloud.UserId) : "")
                       + "&order=created_at.desc&limit=1";
            var r = Cloud.Send(HttpMethod.Get, url, null, true);
            if (!r.IsSuccessStatusCode) { err = Cloud.ErrorText(r); return null; }
            try
            {
                var list = Json.Deserialize<List<PackMeta>>(r.Content.ReadAsStringAsync().GetAwaiter().GetResult());
                if (list == null || list.Count == 0)
                {
                    err = "云端没有这个配置包：" + (byNote ? note : (name + " " + version));
                    return null;
                }
                return list[0];
            }
            catch (Exception ex) { err = "解析失败：" + ex.Message; return null; }
        }

        // ── 推送：zip 文件 → 云端（Push 和 Ops.Upload730 共用）──
        // 唯一键是「备注」：同备注 = 同一个版本，覆盖；不填备注就用版本号当备注，等于每次新建
        public static bool PushZip(string zipPath, string sha256, string name, string version, string note,
                                   string privateKeyXml, int skippedFiles, long skippedBytes,
                                   out string info, out string err)
        {
            info = null;
            err = null;
            if (!Cloud.EnsureAuth(out err)) return false;
            // 私钥可选：这台机器没有私钥就不签名，下载时退化成只验 sha256

            string key = string.IsNullOrEmpty(note) ? version : note.Trim();
            string sig = string.IsNullOrEmpty(privateKeyXml) ? null : Sign(sha256, privateKeyXml);
            long size = new FileInfo(zipPath).Length;

            // 对象路径跟着备注走：同备注覆盖同一个对象，不留孤儿
            string objectPath = Cloud.UserId + "/" + SafeName(name) + "/" + Sha256Text(key).Substring(0, 24) + ".zip";

            if (!Upload(objectPath, File.ReadAllBytes(zipPath), out err)) return false;

            var row = new Dictionary<string, object>
            {
                { "user_id",      Cloud.UserId },
                { "name",         name },
                { "version",      version },
                { "note",         key },
                { "size_bytes",   size },
                { "sha256",       sha256 },
                { "sig",          sig },
                { "storage_path", objectPath },
                { "is_public",    false },
            };

            // 同备注已存在就按 id 更新（PATCH 走 RLS 的 UPDATE 策略，比 upsert 稳）
            string fe;
            var exist = Find(name, key, null, out fe);
            if (exist != null)
            {
                var fields = new Dictionary<string, object>(row);
                fields.Remove("user_id");
                fields.Remove("name");
                fields.Remove("note");
                if (!Cloud.UpdateRow("packs", exist.id, fields, out err)) return false;
            }
            else
            {
                if (!Cloud.InsertRow("packs", row, out err)) return false;   // 用用户 token 走 RLS，不依赖 service_role
            }

            info = string.Format("{0}「{1}」{2}  {3:0.0} KB   {4}",
                name, key, version, size / 1024.0,
                skippedFiles > 0 ? string.Format("（跳过 {0} 个文件 {1:0.0} MB）", skippedFiles, skippedBytes / 1048576.0) : "");
            return true;
        }

        public static bool Push(string srcDir, string name, string version, string note, string privateKeyXml,
                                long maxFileBytes, out string info, out string err)
        {
            info = null;
            err = null;
            if (!Cloud.EnsureAuth(out err)) return false;

            string tmp = Path.Combine(Path.GetTempPath(), "cs2opt-pack-" + Guid.NewGuid().ToString("N") + ".zip");
            try
            {
                int sf; long sb;
                string sha = Build(srcDir, tmp, null, maxFileBytes, out sf, out sb);
                return PushZip(tmp, sha, name, version, note, privateKeyXml, sf, sb, out info, out err);
            }
            finally { try { File.Delete(tmp); } catch { } }
        }

        // ── 下载 + 两道校验（不解压，交给调用方决定落点）──
        public static bool Fetch(string name, string note, string version, out byte[] bytes, out PackMeta meta, out string err)
        {
            bytes = null;
            meta = Find(name, note, version, out err);
            if (meta == null) return false;

            bytes = Download(meta.storage_path, out err);
            if (bytes == null) return false;

            byte[] hash;
            using (var sha = SHA256.Create()) hash = sha.ComputeHash(bytes);
            string got = Hex(hash);
            if (!string.Equals(got, meta.sha256, StringComparison.OrdinalIgnoreCase))
            {
                err = "sha256 不匹配：期望 " + meta.sha256 + "，实际 " + got + "（包被篡改或上传损坏）";
                bytes = null;
                return false;
            }

            // 有签名就必须验；没有签名（别的机器上传的）只靠 sha256
            if (!string.IsNullOrEmpty(meta.sig) && !Verify(meta.sha256, meta.sig))
            {
                err = "签名校验失败：这个包不是用本项目的私钥签的，拒绝解压";
                bytes = null;
                return false;
            }
            return true;
        }

        // ── 解压（防路径穿越 + 可执行文件黑名单；cleanAll 时可保留指定子目录）──
        public static void ExtractSafe(byte[] zipBytes, string destDir, bool cleanAll, string[] keepDirs,
                                       out int files, out long total)
        {
            string root = Path.GetFullPath(destDir).TrimEnd('\\') + "\\";
            Directory.CreateDirectory(root);
            files = 0;
            total = 0;

            if (cleanAll)
            {
                var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (keepDirs != null) foreach (var d in keepDirs) keep.Add(d);

                foreach (var d in Directory.GetDirectories(root))
                    if (!keep.Contains(Path.GetFileName(d))) Directory.Delete(d, true);
                foreach (var f in Directory.GetFiles(root)) File.Delete(f);
            }

            using (var ms = new MemoryStream(zipBytes))
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Read))
            {
                foreach (var e in zip.Entries)
                {
                    if (string.IsNullOrEmpty(e.Name)) continue;   // 目录项

                    string rel = e.FullName.Replace('/', '\\');

                    if (rel.Contains("..") || Path.IsPathRooted(rel) || rel.Contains(":"))
                        throw new Exception("配置包含非法路径，整包拒绝：" + e.FullName);

                    string ext = Path.GetExtension(e.Name);
                    if (BlockedExt.Contains(ext))
                        throw new Exception("配置包含可执行文件，整包拒绝：" + e.FullName);

                    string dest = Path.GetFullPath(Path.Combine(root, rel));
                    if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        throw new Exception("配置包越界写入，整包拒绝：" + e.FullName);

                    string pdir = Path.GetDirectoryName(dest);
                    if (!string.IsNullOrEmpty(pdir)) Directory.CreateDirectory(pdir);
                    using (var es = e.Open())
                    using (var fs = File.Create(dest))
                        es.CopyTo(fs);

                    files++;
                    total += e.Length;
                }
            }
        }

        // ── 拉取到空目录（命令行 --pack-pull 用）──
        public static bool Pull(string name, string note, string version, string destDir, out string info, out string err)
        {
            info = null;
            PackMeta meta;
            byte[] bytes;
            if (!Fetch(name, note, version, out bytes, out meta, out err)) return false;

            try
            {
                int files; long total;
                ExtractSafe(bytes, destDir, true, null, out files, out total);
                info = string.Format("{0} {1}  {2} 个文件  {3} KB  已解压到 {4}",
                    meta.name, meta.version, files, total / 1024, destDir);
                return true;
            }
            catch (Exception ex) { err = ex.Message; return false; }
        }

        static string SafeName(string s)
        {
            var sb = new StringBuilder();
            foreach (var c in (s ?? "").Trim())
                sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.' ? c : '_');
            var r = sb.ToString();
            return r.Length == 0 ? "pack" : r;
        }
    }
}
