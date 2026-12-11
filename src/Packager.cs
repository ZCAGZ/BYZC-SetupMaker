// BYZCSetupMaker - 极简图形化 Inno Setup 安装包制作工具
// 目标框架：.NET Framework 4.0+（Windows 10 / 11 自带），用系统自带的 csc.exe 即可编译。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace InnoPack
{
    // ============================================================ 数据模型
    public class SourceItem
    {
        public string Path;          // 绝对路径
        public bool IsFolder;        // 是否是文件夹（递归打包）
        public string DestName;      // 打包到安装目录后的名称
        public string Label { get { return (IsFolder ? "[文件夹] " : "[文件] ") + Path; } }
    }

    /// <summary>[Setup] / 安装行为中的高级选项（由“高级选项”页填写，全部可留空使用默认值）</summary>
    public class AdvancedOptions
    {
        public string DefaultDirName = "";      // {autopf}\名称
        public string AppId = "";
        public string ArchitecturesAllowed = "";
        public string ArchitecturesInstallIn64BitMode = "";
        public string MinVersion = "";
        public string Compression = "";
        public string SolidCompression = "";    // yes / no
        public string WizardStyle = "";         // modern / classic
        public string PrivilegesRequired = "";  // admin / lowest / poweruser
        public string PrivilegesRequiredOverridesAllowed = "";
        public string ChangesAssociations = ""; // yes / no
        public string CloseApplications = "";   // yes / no / force
        public string RestartApplications = "";
        public string SetupMutex = "";
        public string UsePreviousAppDir = "";
        public string UsePreviousGroup = "";
        public string CreateUninstallRegKey = "";
        public string Uninstallable = "";
        public string DisableDirPage = "";
        public string DisableFinishedPage = "";
        public string DisableReadyPage = "";
        public string DisableWelcomePage = "";
        public string AllowNoIcons = "";
        public string WindowVisible = "";
        public string WindowResizable = "";
        public string WizardImageStretch = "";
        public string LicenseFile = "";         // 直接指定外部协议文件
        public string InfoBeforeFile = "";
        public string InfoAfterFile = "";
        public string SetupIconFile = "";
        public string OutputBaseFilename = "";
        public string ExtraSetup = "";          // 直接追加到 [Setup] 的原文
        public string ExtraFiles = "";          // 直接追加到 [Files] 的原文
        public string ExtraIcons = "";          // 直接追加到 [Icons] 的原文
        public string ExtraRun = "";            // 直接追加到 [Run] 的原文
        public string ExtraRegistry = "";       // 直接追加到 [Registry] 的原文
        public string ExtraTasks = "";          // 直接追加到 [Tasks] 的原文
        public string ExtraCode = "";           // 直接追加到 [Code] 的原文

        /// <summary>把“键=值”形式的额外指令整理成可写入脚本的行</summary>
        public static string Normalize(string block)
        {
            if (string.IsNullOrEmpty(block)) return "";
            StringBuilder sb = new StringBuilder();
            foreach (string raw in block.Replace("\r\n", "\n").Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith(";")) { sb.Append("; " + line.Substring(1) + "\r\n"); continue; }
                sb.Append(line + "\r\n");
            }
            return sb.ToString();
        }
    }

    public class PackageRequest
    {
        public List<SourceItem> Sources = new List<SourceItem>();
        public AdvancedOptions Adv = new AdvancedOptions();
        /// <summary>安装向导可选语言："chs" / "en" / "ja"，第一个为默认语言</summary>
        public List<string> Languages = new List<string>(new string[] { "chs", "en", "ja" });
        public bool DesktopIcon = true;
        public bool StartMenuIcon = true;
        public string IconPath = "";
        public string AppName = "";
        public string Version = "1.0.0";
        public string AppId = "";
        public string OutputDir = "";
        public string LicenseRtf = "";
        public string Publisher = "";
        public string PublisherUrl = "";
        public string SupportUrl = "";
        public string Email = "";
        public string Copyright = "";
        public string DefaultGroup = "";
        public string OutputBaseName = "";
        public string MainExeName;   // 主程序（安装目录内相对路径），可为空
        public bool RequireAdmin = true;      // 始终以管理员权限安装（卸载信息写入 HKLM）

        public bool HasLicense { get { return !string.IsNullOrEmpty(LicenseRtf); } }
    }

    // ============================================================ 安装包生成器
    public class SetupBuilder
    {
        [DllImport("kernel32.dll", EntryPoint = "CompareStringW", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern int CompareString(int locale, int flags, string s1, int len1, string s2, int len2);

        [DllImport("kernel32.dll")]
        static extern uint GetOEMCP();

        const int SORT_STRINGSORT = 0x1000;
        const int SORT_DIGITSASNUMBERS = 0x00000008;

        /// <summary>按安装目录中的名称排序（与 Inno 打包顺序一致，保证“第一个 exe 为主程序”可预期）</summary>
        public static int CompareInstallOrder(string a, string b)
        {
            a = a ?? ""; b = b ?? "";
            try
            {
                int r = CompareString(0x0400, SORT_STRINGSORT | SORT_DIGITSASNUMBERS, a, a.Length, b, b.Length);
                if (r != 0) return r - 2;
            }
            catch { }
            return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsExe(SourceItem s)
        {
            return !s.IsFolder && string.Equals(System.IO.Path.GetExtension(s.Path), ".exe", StringComparison.OrdinalIgnoreCase);
        }

        public static List<SourceItem> ExeItems(List<SourceItem> sources)
        {
            List<SourceItem> exes = new List<SourceItem>();
            foreach (SourceItem s in sources) if (IsExe(s)) exes.Add(s);
            exes.Sort(delegate (SourceItem x, SourceItem y) { return CompareInstallOrder(x.DestName, y.DestName); });
            return exes;
        }

        /// <summary>自动推断主程序：优先与软件同名的 exe，否则按名称排序的第一个</summary>
        public static SourceItem GuessMainExe(List<SourceItem> sources, string appName)
        {
            List<SourceItem> exes = ExeItems(sources);
            if (exes.Count == 0) return null;
            if (!string.IsNullOrEmpty(appName))
            {
                foreach (SourceItem s in exes)
                    if (string.Equals(System.IO.Path.GetFileNameWithoutExtension(s.DestName), appName, StringComparison.OrdinalIgnoreCase))
                        return s;
            }
            return exes[0];
        }

        public static string CleanFileName(string name)
        {
            if (name == null) return "";
            char[] invalid = System.IO.Path.GetInvalidFileNameChars();
            StringBuilder sb = new StringBuilder(name.Length);
            foreach (char c in name)
            {
                bool bad = false;
                for (int i = 0; i < invalid.Length; i++) if (invalid[i] == c) { bad = true; break; }
                sb.Append(bad ? '_' : c);
            }
            string r = sb.ToString().Trim().TrimEnd('.');
            return r.Length == 0 ? "Setup" : r;
        }

        /// <summary>根据软件名 + 发布者生成稳定的 AppId（升级安装时用于卸载旧版本）</summary>
        public static string AppIdFromName(string name, string publisher)
        {
            string seed = "InnoPack|" + publisher + "|" + name;
            using (System.Security.Cryptography.MD5 md5 = System.Security.Cryptography.MD5.Create())
            {
                byte[] h = md5.ComputeHash(Encoding.UTF8.GetBytes(seed));
                h[6] = (byte)((h[6] & 0x0F) | 0x30);
                h[8] = (byte)((h[8] & 0x3F) | 0x80);
                StringBuilder sb = new StringBuilder(36);
                for (int i = 0; i < 16; i++)
                {
                    if (i == 4 || i == 6 || i == 8 || i == 10) sb.Append('-');
                    sb.Append(h[i].ToString("x2"));
                }
                return sb.ToString().ToUpperInvariant();
            }
        }

        // ---------------------------------------------------- 生成 .iss
        public string BuildIss(PackageRequest r, string workDir, string defaultOutputDir)
        {
            StringBuilder sb = new StringBuilder();
            string mainRel = r.MainExeName;
            string mainLeaf = string.IsNullOrEmpty(mainRel) ? "" : System.IO.Path.GetFileName(mainRel);
            bool hasMain = !string.IsNullOrEmpty(mainRel);

            sb.Append("; 本文件由 BYZCSetupMaker 自动生成 " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\r\n");
            sb.Append("[Setup]\r\n");
            sb.Append("AppName=" + Q(r.AppName) + "\r\n");
            sb.Append("AppVersion=" + Q(r.Version) + "\r\n");
            sb.Append("AppId=" + Q(r.AppId) + "\r\n");
            if (!string.IsNullOrEmpty(r.Publisher)) sb.Append("AppPublisher=" + Q(r.Publisher) + "\r\n");
            sb.Append("AppPublisherURL=" + Q(r.PublisherUrl) + "\r\n");
            sb.Append("AppSupportURL=" + Q(r.SupportUrl) + "\r\n");
            sb.Append("AppUpdatesURL=" + Q(r.PublisherUrl) + "\r\n");
            sb.Append("AppCopyright=" + Q(r.Copyright) + "\r\n");
            sb.Append("VersionInfoVersion=" + Q(FileVersionFrom(r.Version)) + "\r\n");
            sb.Append("VersionInfoProductName=" + Q(r.AppName) + "\r\n");
            sb.Append("VersionInfoProductVersion=" + Q(r.Version) + "\r\n");
            if (!string.IsNullOrEmpty(r.Publisher)) sb.Append("VersionInfoCompany=" + Q(r.Publisher) + "\r\n");
            sb.Append("VersionInfoDescription=" + Q(r.AppName + " 安装程序") + "\r\n");
            sb.Append("VersionInfoCopyright=" + Q(r.Copyright) + "\r\n");
            sb.Append("DefaultDirName=" + Q(string.IsNullOrEmpty(r.Adv.DefaultDirName) ? "{autopf}\\" + CleanFileName(r.AppName) : r.Adv.DefaultDirName) + "\r\n");
            sb.Append("DefaultGroupName=" + Q(r.DefaultGroup) + "\r\n");
            sb.Append("DisableProgramGroupPage=yes\r\n");
            bool allowNoIcons = AdvYes(r.Adv.AllowNoIcons);
            if (allowNoIcons) sb.Append("AllowNoIcons=yes\r\n");
            // 高级选项：覆盖默认值（留空表示保持默认）
            AdvLine(sb, "ArchitecturesAllowed", r.Adv.ArchitecturesAllowed);
            AdvLine(sb, "ArchitecturesInstallIn64BitMode", r.Adv.ArchitecturesInstallIn64BitMode);
            AdvLine(sb, "MinVersion", r.Adv.MinVersion);
            AdvLine(sb, "Compression", r.Adv.Compression);
            AdvLine(sb, "SolidCompression", r.Adv.SolidCompression);
            AdvLine(sb, "WizardStyle", r.Adv.WizardStyle);
            AdvLine(sb, "PrivilegesRequiredOverridesAllowed", r.Adv.PrivilegesRequiredOverridesAllowed);
            AdvLine(sb, "ChangesAssociations", r.Adv.ChangesAssociations);
            AdvLine(sb, "CloseApplications", r.Adv.CloseApplications);
            AdvLine(sb, "RestartApplications", r.Adv.RestartApplications);
            AdvLine(sb, "SetupMutex", r.Adv.SetupMutex);
            AdvLine(sb, "UsePreviousAppDir", r.Adv.UsePreviousAppDir);
            AdvLine(sb, "UsePreviousGroup", r.Adv.UsePreviousGroup);
            AdvLine(sb, "CreateUninstallRegKey", r.Adv.CreateUninstallRegKey);
            AdvLine(sb, "Uninstallable", r.Adv.Uninstallable);
            AdvLine(sb, "DisableDirPage", r.Adv.DisableDirPage);
            AdvLine(sb, "DisableFinishedPage", r.Adv.DisableFinishedPage);
            AdvLine(sb, "DisableReadyPage", r.Adv.DisableReadyPage);
            AdvLine(sb, "DisableWelcomePage", r.Adv.DisableWelcomePage);
            AdvLine(sb, "WindowVisible", r.Adv.WindowVisible);
            AdvLine(sb, "WindowResizable", r.Adv.WindowResizable);
            AdvLine(sb, "WizardImageStretch", r.Adv.WizardImageStretch);
            if (!string.IsNullOrEmpty(r.Adv.InfoBeforeFile)) sb.Append("InfoBeforeFile=" + Q(r.Adv.InfoBeforeFile) + "\r\n");
            if (!string.IsNullOrEmpty(r.Adv.InfoAfterFile)) sb.Append("InfoAfterFile=" + Q(r.Adv.InfoAfterFile) + "\r\n");
            bool advIcon = !string.IsNullOrEmpty(r.Adv.SetupIconFile) && File.Exists(r.Adv.SetupIconFile);
            if (advIcon) sb.Append("SetupIconFile=" + Q(r.Adv.SetupIconFile) + "\r\n");
            else if (!string.IsNullOrEmpty(r.IconPath)) sb.Append("SetupIconFile=" + Q(r.IconPath) + "\r\n");
            if (hasMain) sb.Append("UninstallDisplayIcon={app}\\" + EscRel(mainRel) + "\r\n");
            sb.Append("OutputDir=" + Q(defaultOutputDir) + "\r\n");
            sb.Append("OutputBaseFilename=" + Q(string.IsNullOrEmpty(r.Adv.OutputBaseFilename) ? r.OutputBaseName : r.Adv.OutputBaseFilename) + "\r\n");
            if (string.IsNullOrEmpty(r.Adv.Compression))
            {
                sb.Append("Compression=lzma2/max\r\n");
                sb.Append("SolidCompression=yes\r\n");
            }
            if (string.IsNullOrEmpty(r.Adv.WizardStyle)) sb.Append("WizardStyle=modern\r\n");
            // 安装程序始终以管理员权限运行，避免 UAC 虚拟化 / 非提权运行导致的临时目录权限问题（错误 5）
            string priv = string.IsNullOrEmpty(r.Adv.PrivilegesRequired) ? "admin" : r.Adv.PrivilegesRequired;
            sb.Append("PrivilegesRequired=" + priv + "\r\n");
            sb.Append(AdvancedOptions.Normalize(r.Adv.ExtraSetup));
            // 说明：Inno Setup 7.1.1 没有 TempDir / SetupTempDirectory 指令（[Setup] 指令表里无此项），
            //       且 UseSetupLdr=no 会拆出 *-0.bin/*-1.bin 多个文件，不适合单文件分发，故保持默认单文件安装包。
            //       提权后由安装程序在管理员身份下创建 Vfs 临时目录，可避开普通用户 %TEMP% 权限不足导致的错误 5。
            if (string.IsNullOrEmpty(r.Adv.ArchitecturesAllowed)) sb.Append("ArchitecturesAllowed=x86compatible\r\n");
            if (string.IsNullOrEmpty(r.Adv.ArchitecturesInstallIn64BitMode)) sb.Append("ArchitecturesInstallIn64BitMode=x64compatible\r\n");
            if (string.IsNullOrEmpty(r.Adv.MinVersion)) sb.Append("MinVersion=6.1sp1\r\n");
            if (!string.IsNullOrEmpty(r.Adv.LicenseFile) && File.Exists(r.Adv.LicenseFile))
                sb.Append("LicenseFile=" + Q(r.Adv.LicenseFile) + "\r\n");
            else if (r.HasLicense) sb.Append("LicenseFile=" + Q(System.IO.Path.Combine(workDir, "license.rtf")) + "\r\n");
            // 未指定自定义图标时，使用 Inno Setup 自带的经典/现代样式向导图片（与原生安装界面一致）；
            // 指定了自定义图标时不指定图片，避免把正方形图标拉伸成竖条背景。
            if (string.IsNullOrEmpty(r.IconPath))
            {
                string wizBig = ResolveInnoIcon("WizModernImage.bmp");
                string wizSmall = ResolveInnoIcon("WizModernSmallImage.bmp");
                if (!string.IsNullOrEmpty(wizBig)) sb.Append("WizardImageFile=" + Q(wizBig) + "\r\n");
                if (!string.IsNullOrEmpty(wizSmall)) sb.Append("WizardSmallImageFile=" + Q(wizSmall) + "\r\n");
            }
            sb.Append("\r\n");

            sb.Append("[Languages]\r\n");
            // 简体中文用官方翻译（与编译器版本完全匹配）；英文用编译器自带 Default.isl；日语用官方翻译文件
            bool choseChs = false, choseEn = false;
            foreach (string lang in r.Languages)
            {
                if (lang == "chs" && !choseChs)
                {
                    choseChs = true;
                    sb.Append("Name: \"chs\"; MessagesFile: " + Q(System.IO.Path.Combine(workDir, "ChineseSimplified.isl")) + "\r\n");
                }
                else if (lang == "en" && !choseEn)
                {
                    choseEn = true;
                    string en = System.IO.Path.Combine(workDir, "Default.isl");
                    sb.Append("Name: \"en\"; MessagesFile: " + Q(en) + "\r\n");
                }
                else if (lang == "ja")
                {
                    string ja = System.IO.Path.Combine(workDir, "Japanese.isl");
                    if (File.Exists(ja)) sb.Append("Name: \"ja\"; MessagesFile: " + Q(ja) + "\r\n");
                }
            }
            if (!choseChs && !choseEn) sb.Append("Name: \"en\"; MessagesFile: \"compiler:Default.isl\"\r\n");
            if (System.IO.File.Exists(System.IO.Path.Combine(workDir, "ChineseTraditional.isl")) &&
                string.IsNullOrEmpty(Environment.GetEnvironmentVariable("INNOPACK_NO_CHT")))
                sb.Append("Name: \"cht\"; MessagesFile: " + Q(System.IO.Path.Combine(workDir, "ChineseTraditional.isl")) + "\r\n");
            sb.Append("\r\n");

            sb.Append("[Tasks]\r\n");
            if (r.DesktopIcon) sb.Append("Name: \"desktopicon\"; Description: " + Q("创建桌面快捷方式") + "; GroupDescription: " + Q("附加图标：") + "\r\n");
            sb.Append(AdvancedOptions.Normalize(r.Adv.ExtraTasks));
            sb.Append("\r\n");

            sb.Append("[Files]\r\n");
            List<SourceItem> ordered = new List<SourceItem>(r.Sources);
            ordered.Sort(delegate (SourceItem x, SourceItem y) { return CompareInstallOrder(Norm(x.DestName), Norm(y.DestName)); });
            foreach (SourceItem s in ordered)
            {
                if (s.IsFolder)
                    sb.Append("Source: " + Q(System.IO.Path.Combine(s.Path, "*")) + "; DestDir: " + Q("{app}\\" + Norm(s.DestName)) +
                              "; Flags: ignoreversion recursesubdirs createallsubdirs\r\n");
                else
                    sb.Append("Source: " + Q(s.Path) + "; DestDir: " + Q("{app}\\" + Norm(System.IO.Path.GetDirectoryName(s.DestName))) +
                              "; DestName: " + Q(System.IO.Path.GetFileName(s.DestName)) + "; Flags: ignoreversion\r\n");
            }
            sb.Append(AdvancedOptions.Normalize(r.Adv.ExtraFiles));
            sb.Append("\r\n");

            // [Icons]：allowNoIcons=yes 时才给快捷方式加 tasks 条件，否则取消勾选图标任务会导致图标不生成
            sb.Append("[Icons]\r\n");
            // 软件名称：用 ISPP 的 SetupSetting 在编译期取 [Setup] AppName；IsppQuote 会输出 ISPP 字符串定界符，避免与 [Icons] 字段的外层引号冲突
            if (hasMain && r.StartMenuIcon)
                sb.Append("Name: \"{group}\\" + "{#APPN}" + "\"; Filename: \"{app}\\" + EscRel(mainRel) + "\"; WorkingDir: \"{app}\\" + EscRel(System.IO.Path.GetDirectoryName(mainRel)) + "\"\r\n");
            if (hasMain && r.DesktopIcon)
                sb.Append("Name: \"{autodesktop}\\" + "{#APPN}" + "\"; Filename: \"{app}\\" + EscRel(mainRel) + "\"; WorkingDir: \"{app}\\" + EscRel(System.IO.Path.GetDirectoryName(mainRel)) + "\"" + (allowNoIcons ? "; Tasks: desktopicon" : "") + "\r\n");
            if (r.StartMenuIcon)
                sb.Append("Name: \"{group}\\卸载 " + "{#APPN}" + "\"; Filename: \"{uninstallexe}\"\r\n");
            sb.Append(AdvancedOptions.Normalize(r.Adv.ExtraIcons));
            sb.Append("\r\n");
            sb.Append("[Run]\r\n");
            if (hasMain)
                sb.Append("Filename: \"{app}\\" + EscRel(mainRel) + "\"; WorkingDir: \"{app}\\" + EscRel(System.IO.Path.GetDirectoryName(mainRel)) + "\"" +
                          "; Description: " + Q("立即运行{#APPN}") + "; Flags: nowait postinstall skipifsilent\r\n");
            sb.Append(AdvancedOptions.Normalize(r.Adv.ExtraRun));
            sb.Append("\r\n");
            if (!string.IsNullOrEmpty(AdvancedOptions.Normalize(r.Adv.ExtraRegistry)))
            {
                sb.Append("[Registry]\r\n");
                sb.Append(AdvancedOptions.Normalize(r.Adv.ExtraRegistry));
                sb.Append("\r\n");
            }
            string extraCode = AdvancedOptions.Normalize(r.Adv.ExtraCode);
            sb.Append(GenerateCode(hasMain, mainLeaf, r.AppName, true));
            if (extraCode.Length > 0)
            {
                // 把用户代码合并进已生成的 [Code] 段（去掉重复的段头）
                sb.Append("\r\n; ---- 用户自定义 [Code] ----\r\n");
                foreach (string line in extraCode.Replace("\r\n", "\n").Split('\n'))
                {
                    string t = line.Trim();
                    if (t.Length == 0) continue;
                    if (string.Equals(t, "[Code]", StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(t, "var", StringComparison.OrdinalIgnoreCase) &&
                        !sb.ToString().Contains("; ---- 用户自定义 [Code] ----")) continue;
                    sb.Append(line.TrimEnd() + "\r\n");
                }
            }
            return sb.ToString();
        }

        static bool AdvYes(string v) { return string.Equals(v, "yes", StringComparison.OrdinalIgnoreCase); }

        static void AdvLine(StringBuilder sb, string key, string value)
        {
            if (string.IsNullOrEmpty(value)) return;
            sb.Append(key + "=" + value + "\r\n");
        }

        /// <summary>卸载注册表根键：需要管理员权限时装到所有用户(HKLM)，否则装到当前用户(HKCU)</summary>
        static string UninstallRoot(PackageRequest r)
        {
            return r.RequireAdmin ? "HKLM" : "HKCU";
        }

        static string IsppString(string s)
        {
            if (s == null) s = "";
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", " ");
        }


        

        [System.Runtime.InteropServices.DllImport("shlwapi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern int PathMatchSpec(string file, string spec);

        /// <summary>目录中是否存在符合通配符的文件（不递归）</summary>
        static bool DirHasMatch(string dir, string pattern)
        {
            try
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return false;
                foreach (string f in Directory.GetFiles(dir, pattern))
                    if (PathMatchSpec(Path.GetFileName(f), pattern) >= 0) return true;
            }
            catch { }
            return false;
        }

        /// <summary>
        /// 查找当前系统中可用的 Inno Setup 自带图标文件：优先选用自带 Compiler 目录下的，
        /// 其次到已安装的 Inno Setup 目录里找。找不到返回 null（此时不指定图标，使用 Inno 默认图标）。
        /// </summary>
        public static string ResolveInnoIcon(string fileName)
        {
            System.Collections.Generic.List<string> dirs = new System.Collections.Generic.List<string>();
            try
            {
                string appDir = Path.GetDirectoryName(Application.ExecutablePath);
                dirs.Add(Path.Combine(Path.Combine(appDir, "Compiler"), "Icons"));
            }
            catch { }
            try
            {
                string iscc = FindIscc();
                if (!string.IsNullOrEmpty(iscc)) dirs.Add(Path.Combine(Path.GetDirectoryName(iscc), "Icons"));
            }
            catch { }
            dirs.Add(@"C:\Program Files (x86)\Inno Setup 6\Icons");
            dirs.Add(@"C:\Program Files\Inno Setup 6\Icons");
            dirs.Add(@"C:\Program Files\Inno Setup 7\Icons");
            foreach (string d in dirs)
            {
                try
                {
                    string p = Path.Combine(d, fileName);
                    if (File.Exists(p)) return p;
                }
                catch { }
            }
            return null;
        }

        static string Norm(string s)
        {
            return (s == null ? "" : s).Replace('/', '\\');
        }

        /// <summary>文件在安装目录中的相对路径：{ } 需要转义为 {{ }}</summary>
        static string EscRel(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return Norm(s).Replace("{", "{{").Replace("}", "}}");
        }

        static string GenerateCode(bool hasMain, string mainLeaf, string appName, bool requireAdmin)
        {
            string errRun = hasMain ? "无法启动 " + appName + "。请重新安装本程序。" : "本程序没有可启动的主程序。";
            string appIdKey = "{#SetupSetting(" + (char)34 + "AppId" + (char)34 + ")}_is1";
            StringBuilder sb = new StringBuilder();
            sb.Append("[Code]\r\n");
            sb.Append("var\r\n");
            sb.Append("  DataDirPage: TInputDirWizardPage;\r\n");
            sb.Append("  ErrorPage: TOutputMsgWizardPage;\r\n");
            sb.Append("  AppName: String;\r\n");
            sb.Append("  TempDirPath: String;\r\n");
            sb.Append("\r\n");
            sb.Append("function GetUninstallString: String;\r\n");
            sb.Append("var\r\n");
            sb.Append("  sUnInstPath: String;\r\n");
            sb.Append("  sUnInstallString: String;\r\n");
            sb.Append("begin\r\n");
            sb.Append("  Result := '';\r\n");
            sb.Append("  sUnInstPath := ExpandConstant('Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\" + appIdKey + "');\r\n");
            sb.Append("  if not RegQueryStringValue(" + "HKLM" + ", sUnInstPath, 'UninstallString', sUnInstallString) then\r\n");
            sb.Append("    RegQueryStringValue(HKCU, sUnInstPath, 'UninstallString', sUnInstallString);\r\n");
            sb.Append("  Result := sUnInstallString;\r\n");
            sb.Append("end;\r\n");
            sb.Append("\r\n");
            sb.Append("function IsUpgrade: Boolean;\r\n");
            sb.Append("begin\r\n");
            sb.Append("  Result := (GetUninstallString <> '');\r\n");
            sb.Append("end;\r\n");
            sb.Append("\r\n");
            sb.Append("procedure UninstallOldVersion;\r\n");
            sb.Append("var\r\n");
            sb.Append("  sUninstallString: String;\r\n");
            sb.Append("  ResultCode: Integer;\r\n");
            sb.Append("begin\r\n");
            sb.Append("  sUninstallString := GetUninstallString;\r\n");
            sb.Append("  if sUninstallString <> '' then begin\r\n");
            sb.Append("    sUninstallString := RemoveQuotes(sUninstallString);\r\n");
            sb.Append("    Exec(sUninstallString, '/VERYSILENT /NORESTART /SUPPRESSMSGBOXES', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);\r\n");
            sb.Append("  end;\r\n");
            sb.Append("end;\r\n");
            sb.Append("\r\n");
            sb.Append("procedure CurStepChanged(CurStep: TSetupStep);\r\n");
            sb.Append("begin\r\n");
            sb.Append("  if CurStep = ssInstall then begin\r\n");
            sb.Append("    if IsUpgrade then UninstallOldVersion;\r\n");
            sb.Append("  end;\r\n");
            sb.Append("end;\r\n");
            sb.Append("\r\n");
            // 专属临时目录：优先 %ProgramData%\InnoPack-Temp\<软件名>，不可写时改用 C:\InnoPack-Temp\<软件名>，
            // 避免 %TEMP% 目录权限不足导致“安装程序无法创建目录 …\Temp\Vfs-*.tmp，错误 5:拒绝访问”
            sb.Append("function PrepareTempDir(const Pref: String): Boolean;\r\n");
            sb.Append("var\r\n");
            sb.Append("  Probe: String;\r\n");
            sb.Append("begin\r\n");
            sb.Append("  Result := False;\r\n");
            sb.Append("  if Pref = '' then Exit;\r\n");
            sb.Append("  if not ForceDirectories(Pref) then Exit;\r\n");
            sb.Append("  Probe := AddBackslash(Pref) + 'innopack.probe';\r\n");
            sb.Append("  if SaveStringToFile(Probe, 'ok', False) then begin\r\n");
            sb.Append("    DeleteFile(Probe);\r\n");
            sb.Append("    Result := True;\r\n");
            sb.Append("  end;\r\n");
            sb.Append("end;\r\n");
            sb.Append("\r\n");
            sb.Append("function InitializeSetup(): Boolean;\r\n");
            sb.Append("var\r\n");
            sb.Append("  AltDir: String;\r\n");
            sb.Append("begin\r\n");
            sb.Append("  AppName := ExpandConstant('" + "{#APPN}" + "');\r\n");
            sb.Append("  Result := True;\r\n");
            sb.Append("  // 首选 %ProgramData% 下的专属临时目录\r\n");
            sb.Append("  TempDirPath := ExpandConstant('{commonappdata}\\InnoPack-Temp\\' + AppName);\r\n");
            sb.Append("  // 不可写时退回到 C 盘根目录下的专属临时目录\r\n");
            sb.Append("  if not PrepareTempDir(TempDirPath) then begin\r\n");
            sb.Append("    AltDir := 'C:\\InnoPack-Temp\\' + AppName;\r\n");
            sb.Append("    if PrepareTempDir(AltDir) then TempDirPath := AltDir\r\n");
            sb.Append("    else begin\r\n");
            sb.Append("      MsgBox(FmtMessage(" + S("无法创建临时目录 %1，也无法使用备用目录 %2。请以管理员身份运行安装程序，或检查该目录的权限。") + ", [ExpandConstant('{commonappdata}\\InnoPack-Temp\\' + AppName), AltDir]), mbError, MB_OK);\r\n");
            sb.Append("      Result := False;\r\n");
            sb.Append("    end;\r\n");
            sb.Append("  end;\r\n");
            sb.Append("end;\r\n");
            sb.Append("\r\n");
            // 安装结束（成功、失败或被取消）后清理临时目录
            sb.Append("procedure DeinitializeSetup();\r\n");
            sb.Append("begin\r\n");
            sb.Append("  if TempDirPath <> '' then begin\r\n");
            sb.Append("    DelTree(TempDirPath, True, True, True);\r\n");
            sb.Append("    if Copy(TempDirPath, 1, 15) = 'C:\\InnoPack-Tem' then\r\n");
            sb.Append("      RemoveDir('C:\\InnoPack-Temp');\r\n");
            sb.Append("  end;\r\n");
            sb.Append("end;\r\n");
            sb.Append("\r\n");
            sb.Append("procedure InitializeWizard;\r\n");
            sb.Append("begin\r\n");
            sb.Append("  ErrorPage := CreateOutputMsgPage(wpSelectDir, " + S("启动错误") + ", " + S(errRun) + ", '');\r\n");
            sb.Append("  DataDirPage := CreateInputDirPage(wpSelectDir,\r\n");
            sb.Append("    " + S("选择数据目录") + ", " + S("卸载时是否同时删除用户数据？") + ",\r\n");
            sb.Append("    " + S("用户数据目录用来保存配置、存档等内容。卸载程序时会询问是否一并删除。") + ",\r\n");
            sb.Append("    False, '');\r\n");
            sb.Append("  DataDirPage.Add('');\r\n");
            sb.Append("  DataDirPage.Values[0] := ExpandConstant('{userappdata}\\' + AppName);\r\n");
            sb.Append("end;\r\n");
            sb.Append("\r\n");
            sb.Append("procedure RegisterPreviousData(PreviousDataKey: Integer);\r\n");
            sb.Append("begin\r\n");
            sb.Append("  SetPreviousData(PreviousDataKey, 'DataDir', DataDirPage.Values[0]);\r\n");
            sb.Append("end;\r\n");
            sb.Append("\r\n");
            sb.Append("function ShouldSkipPage(PageID: Integer): Boolean;\r\n");
            sb.Append("begin\r\n");
            sb.Append("  Result := (PageID = ErrorPage.ID);\r\n");
            sb.Append("  if PageID = DataDirPage.ID then\r\n");
            sb.Append("    Result := (DataDirPage.Values[0] = '');\r\n");
            sb.Append("end;\r\n");
            sb.Append("\r\n");
            sb.Append("function NextButtonClick(CurPageID: Integer): Boolean;\r\n");
            sb.Append("begin\r\n");
            sb.Append("  Result := True;\r\n");
            sb.Append("  if (CurPageID = DataDirPage.ID) and (DataDirPage.Values[0] <> '') then\r\n");
            sb.Append("    if DirExists(DataDirPage.Values[0]) then\r\n");
            sb.Append("      Result := MsgBox(FmtMessage(" + S("目录 %1 已存在，是否继续？") + ", [DataDirPage.Values[0]]), mbConfirmation, MB_YESNO) = IDYES;\r\n");
            sb.Append("end;\r\n");
            sb.Append("\r\n");
            sb.Append("function PrepareToInstall(var NeedsRestart: Boolean): String;\r\n");
            sb.Append("var\r\n");
            sb.Append("  MainExe: String;\r\n");
            sb.Append("begin\r\n");
            sb.Append("  Result := '';\r\n");
            if (hasMain)
            {
                // PrepareToInstall 稍后才会运行，所以 MainExe 检查改到安装阶段执行（自定义目录与静默安装都适用）
                sb.Append("  if WizardSilent or (WizardDirValue <> ExpandConstant('{app}')) then begin\r\n");
                sb.Append("    MainExe := WizardDirValue + '\\" + EscRel(mainLeaf) + "';\r\n");
                sb.Append("    if not FileExists(MainExe) then Result := " + S("找不到主程序文件") + ";\r\n");
                sb.Append("  end;\r\n");
            }
            sb.Append("end;\r\n");
            sb.Append("\r\n");
            sb.Append("procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);\r\n");
            sb.Append("var\r\n");
            sb.Append("  DataDir: String;\r\n");
            sb.Append("  DataDirRef: String;\r\n");
            sb.Append("begin\r\n");
            sb.Append("  if CurUninstallStep = usPostUninstall then begin\r\n");
            sb.Append("    DataDirRef := ExpandConstant('Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\" + appIdKey + "');\r\n");
            sb.Append("    if not RegQueryStringValue(" + "HKLM" + ", DataDirRef, 'DataDir', DataDir) then\r\n");
            sb.Append("      RegQueryStringValue(HKLM, DataDirRef, 'DataDir', DataDir);\r\n");
            sb.Append("    if (DataDir <> '') and DirExists(DataDir) then\r\n");
            sb.Append("      if MsgBox(FmtMessage(" + S("是否同时删除用户数据目录 %1 ？") + ", [DataDir]), mbConfirmation, MB_YESNO) = IDYES then\r\n");
            sb.Append("        DelTree(DataDir, True, True, True);\r\n");
            sb.Append("  end;\r\n");
            sb.Append("end;\r\n");
            return sb.ToString();
        }

        // ---------------------------------------------------- 转义
        static string Q(string s)
        {
            return "\"" + (s == null ? "" : s.Replace("\"", "\"\"")) + "\"";
        }

        static string S(string s)
        {
            return "'" + (s == null ? "" : s.Replace("'", "''")) + "'";
        }

        static string FileVersionFrom(string ver)
        {
            Match m = Regex.Match(ver == null ? "" : ver, @"\d+(\.\d+){0,3}");
            if (m.Success) return m.Value;
            return "1.0.0.0";
        }

        // ---------------------------------------------------- 许可协议 -> RTF
        public static string BuildRtf(string text)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append(@"{\rtf1\ansi\ansicpg936\deff0\deflang2052{\fonttbl{\f0\fnil\fcharset134 " + BuildFontName("宋体") + ";}}");
            sb.Append(@"\viewkind4\uc1\pard\f0\fs20 ");
            text = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
            string[] lines = text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                if (i > 0) sb.Append(@"\par" + "\r\n");
                AppendRtfText(sb, lines[i]);
            }
            sb.Append("}");
            return sb.ToString();
        }

        static string BuildFontName(string name)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char c in name)
            {
                if (c < 128) sb.Append(c);
                else sb.Append(@"\u" + (int)c + "?");
            }
            return sb.ToString();
        }

        static void AppendRtfText(StringBuilder sb, string s)
        {
            foreach (char c in s)
            {
                if (c == '\\') sb.Append(@"\\");
                else if (c == '{') sb.Append(@"\{");
                else if (c == '}') sb.Append(@"\}");
                else if (c == '\t') sb.Append(@"\tab ");
                else if (c < 32) { }
                else if (c < 128) sb.Append(c);
                else sb.Append(@"\u" + (int)c + "?");
            }
        }

        // ==================================================== 宸ョ▼鏂囦欢瀵煎叆
        public class ImportResult
        {
            public string Kind = "";                 // "lst" 鎴?"iwz"
            public string BaseDir = "";
            public string AppName = "";
            public string Version = "";
            public string Publisher = "";
            public string PublisherUrl = "";
            public string Email = "";
            public string Copyright = "";
            public string DefaultDirName = "";
            public string DefaultGroup = "";
            public string MainExe = "";
            public string IconFile = "";
            public string LicenseFile = "";
            public readonly List<SourceItem> Items = new List<SourceItem>();
            public readonly List<string> Warnings = new List<string>();
        }

        static string HexUtf8(string s)
        {
            // Inno Setup 语言文件 / .lst 中的 <XXXX> 形式的 UTF-8 字节序列
            StringBuilder sb = new StringBuilder();
            foreach (byte b in Encoding.UTF8.GetBytes(s)) sb.Append("<" + b.ToString("X2") + ">");
            return sb.ToString();
        }

        static string UnhexUtf8(string s)
        {
            MatchCollection ms = Regex.Matches(s, "<([0-9A-Fa-f]{2})>");
            if (ms.Count == 0) return s;
            byte[] bytes = new byte[ms.Count];
            for (int i = 0; i < ms.Count; i++) bytes[i] = Convert.ToByte(ms[i].Groups[1].Value, 16);
            try { return Encoding.UTF8.GetString(bytes); }
            catch { return s; }
        }

        /// <summary>读取文本文件并自动判断编码（UTF-8 / UTF-16 / ANSI）</summary>
        public static string ReadTextAuto(string path)
        {
            byte[] b = File.ReadAllBytes(path);
            if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) return Encoding.UTF8.GetString(b, 3, b.Length - 3);
            if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) return Encoding.Unicode.GetString(b, 2, b.Length - 2);
            if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(b, 2, b.Length - 2);
            try
            {
                UTF8Encoding u = new UTF8Encoding(false, true);
                return u.GetString(b);
            }
            catch
            {
                try { return Encoding.GetEncoding(0).GetString(b); }
                catch { return Encoding.Default.GetString(b); }
            }
        }

        static string GetIniValue(Dictionary<string, string> map, params string[] keys)
        {
            foreach (string k in keys)
            {
                string v;
                if (map.TryGetValue(k.ToLowerInvariant(), out v) && !string.IsNullOrEmpty(v)) return v;
            }
            return "";
        }

        /// <summary>解析 Visual Basic 安装程序（Setup1 / PDW）生成的 .lst 文件</summary>
        public static ImportResult ParseLst(string path, string explicitBaseDir)
        {
            ImportResult r = new ImportResult();
            r.Kind = "lst";
            r.BaseDir = string.IsNullOrEmpty(explicitBaseDir) ? System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path)) : explicitBaseDir;
            Dictionary<string, string> map = new Dictionary<string, string>();
            Dictionary<string, string> sections = new Dictionary<string, string>();
            List<string> fileLines = new List<string>();
            List<string> iconLines = new List<string>();
            List<string> regLines = new List<string>();
            string section = "";
            string raw = ReadTextAuto(path);
            string[] lines = raw.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

            foreach (string rawLine in lines)
            {
                string line = rawLine.Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith("["))
                {
                    int e = line.IndexOf(']');
                    section = (e > 1 ? line.Substring(1, e - 1) : line.TrimStart('[')).Trim().ToLowerInvariant();
                    continue;
                }
                if (section == "files") { fileLines.Add(line); continue; }
                if (section == "icons" || section == "shortcuts") { iconLines.Add(line); continue; }
                if (section == "registry" || section == "reg") { regLines.Add(line); continue; }
                if (!sections.ContainsKey(section)) sections[section] = line;
                // 形如"键=值"的参数（表头或 [Setup] 节内）
                int eq = line.IndexOf('=');
                if (eq > 0)
                {
                    string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                    string v = line.Substring(eq + 1).Trim();
                    if (!map.ContainsKey(k)) map[k] = v;
                }
            }

            r.AppName = UnhexUtf8(GetIniValue(map, "AppName", "Title", "ApplicationName", "DisplayName", "Name", "ProductName", "SetupTitle"));
            r.Version = GetIniValue(map, "MajorVer", "MinorVer", "ProductVersion", "Version", "AppVersion", "Ver");
            string rev = GetIniValue(map, "RevisionVer", "Revision", "Build");
            string minor = GetIniValue(map, "MinorVer");
            string major = GetIniValue(map, "MajorVer");
            if (major.Length > 0 || minor.Length > 0)
                r.Version = (major.Length > 0 ? major : "1") + "." + (minor.Length > 0 ? minor : "0") + (rev.Length > 0 ? "." + rev : "");
            if (r.Version.Length == 0) r.Version = "1.0.0";
            r.Publisher = UnhexUtf8(GetIniValue(map, "CompanyName", "Company", "Publisher", "Vendor", "Manufacturer"));
            r.PublisherUrl = GetIniValue(map, "CompanyUrl", "PublisherUrl", "CompanyURL", "URL", "Homepage");
            r.Email = GetIniValue(map, "Email", "SupportEmail", "Contact");
            r.Copyright = UnhexUtf8(GetIniValue(map, "Copyright", "LegalCopyright"));
            r.DefaultDirName = UnhexUtf8(GetIniValue(map, "DefaultDir", "InstallDir", "TargetDir", "DefaultDirName"));
            r.DefaultGroup = UnhexUtf8(GetIniValue(map, "DefaultGroup", "ProgramGroup", "GroupName"));
            r.MainExe = UnhexUtf8(GetIniValue(map, "ExeName32", "ExeName", "MainExe", "Executable"));
            string icon = GetIniValue(map, "IconFile", "Icon");
            if (icon.Length > 0) r.IconFile = ResolveImportPath(r.BaseDir, icon);
            string lic = GetIniValue(map, "LicenseFile", "License", "Eula");
            if (lic.Length > 0) r.LicenseFile = ResolveImportPath(r.BaseDir, lic);

            // 文件列表：支持 "源文件 安装到子目录" / "源文件" / "Source=... Dest=..."
            foreach (string line in fileLines)
            {
                string src = null, dest = "";
                int eq = line.IndexOf('=');
                if (eq > 0 && line.Substring(0, eq).Trim().Equals("Source", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (string part in SplitParts(line.Substring(eq + 1), ';'))
                    {
                        int e2 = part.IndexOf('=');
                        if (e2 <= 0) { if (src == null || src.Length == 0) src = part; continue; }
                        string k = part.Substring(0, e2).Trim().ToLowerInvariant();
                        string v = part.Substring(e2 + 1).Trim().Trim('"');
                        if (k == "source") src = v;
                        else if (k == "dest" || k == "destdir" || k == "destname" || k == "destdir32") dest = v;
                    }
                }
                else
                {
                    string[] toks = TokenizeLstLine(line);
                    src = toks.Length > 0 ? toks[0] : null;
                    if (toks.Length > 1) dest = toks[1];
                }
                if (string.IsNullOrEmpty(src)) continue;
                AddImportItem(r, r.BaseDir, src, dest);
            }
            // 若一个文件都没解析到，尝试从表头的主文件推断
            {
                string file = GetIniValue(map, "File", "Source", "SourceFile", "MainFile");
                if (file.Length > 0) AddImportItem(r, r.BaseDir, file, "");
            }
            // 图标 / 快捷方式：只用来推断主程序
            {
                foreach (string line in iconLines)
                {
                    string[] toks = TokenizeLstLine(line);
                    if (toks.Length == 0) continue;
                    string exe = null;
                    foreach (string t in toks)
                    {
                        int e2 = t.IndexOf('=');
                        string v = e2 > 0 ? t.Substring(e2 + 1).Trim() : "";
                        if (v.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) { exe = v; break; }
                        if (t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) { exe = t; break; }
                    }
                    if (exe != null) { r.MainExe = System.IO.Path.GetFileName(exe); break; }
                }
            }
            if (regLines.Count > 0) r.Warnings.Add("忽略了 " + regLines.Count + " 条注册表项（可在“高级选项”的 [Registry] 中手工补上）。");
            if (r.Items.Count == 0) r.Warnings.Add("没有从 .lst 中找到可打包的文件，请手工添加。");
            return r;
        }

        static List<string> SplitParts(string line, char sep)
        {
            List<string> parts = new List<string>();
            StringBuilder cur = new StringBuilder();
            bool inQuote = false;
            foreach (char c in line)
            {
                if (c == '"') { inQuote = !inQuote; cur.Append(c); continue; }
                if (c == sep && !inQuote) { parts.Add(cur.ToString()); cur.Length = 0; continue; }
                cur.Append(c);
            }
            if (cur.Length > 0) parts.Add(cur.ToString());
            return parts;
        }

        static string[] TokenizeLstLine(string line)
        {
            List<string> toks = new List<string>();
            StringBuilder cur = new StringBuilder();
            bool inQuote = false;
            foreach (char c in line)
            {
                if (c == '"') { inQuote = !inQuote; continue; }
                if ((c == ',' || c == '\t' || c == ' ') && !inQuote) { if (cur.Length > 0) { toks.Add(cur.ToString()); cur.Length = 0; } continue; }
                cur.Append(c);
            }
            if (cur.Length > 0) toks.Add(cur.ToString());
            return toks.ToArray();
        }

        static string ResolveImportPath(string baseDir, string p)
        {
            if (string.IsNullOrEmpty(p)) return "";
            p = Environment.ExpandEnvironmentVariables(p.Trim().Trim('"'));
            if (System.IO.Path.IsPathRooted(p)) return p;
            // .lst 閲屼篃甯哥敤 ..\ 鎴?$DIR\ 褰㈠紡
            p = p.Replace("$DIR", "").Replace("%DIR%", "").TrimStart('\\');
            try { return System.IO.Path.GetFullPath(System.IO.Path.Combine(baseDir, p)); }
            catch { return p; }
        }

        static void AddImportItem(ImportResult r, string baseDir, string src, string dest)
        {
            string full = ResolveImportPath(baseDir, src);
            if (Directory.Exists(full))
            {
                SourceItem it = new SourceItem();
                it.Path = full;
                it.IsFolder = true;
                it.DestName = string.IsNullOrEmpty(dest) ? System.IO.Path.GetFileName(full) : dest.Replace('/', '\\').Trim('\\');
                r.Items.Add(it);
                return;
            }
            if (File.Exists(full))
            {
                SourceItem it = new SourceItem();
                it.Path = full;
                it.IsFolder = false;
                string leaf = System.IO.Path.GetFileName(full);
                it.DestName = string.IsNullOrEmpty(dest) || dest.IndexOf('.') < 0 && dest.IndexOf('\\') < 0
                    ? leaf
                    : dest.Replace('/', '\\').Trim('\\') + (dest.EndsWith(leaf, StringComparison.OrdinalIgnoreCase) ? "" : "\\" + leaf);
                r.Items.Add(it);
                return;
            }
            // 閫氶厤绗︼紙濡?*.dll锛夛細鎸夐€氶厤绗﹀睍寮€
            if (src.IndexOf('*') >= 0 || src.IndexOf('?') >= 0)
            {
                string dir = System.IO.Path.GetDirectoryName(full);
                string pat = System.IO.Path.GetFileName(full);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    bool any = false;
                    foreach (string f in Directory.GetFiles(dir, pat))
                    {
                        any = true;
                        SourceItem it = new SourceItem();
                        it.Path = f;
                        it.IsFolder = false;
                        it.DestName = System.IO.Path.GetFileName(f);
                        r.Items.Add(it);
                    }
                    if (any) return;
                }
            }
            r.Warnings.Add("找不到：" + src);
        }

        /// <summary>瑙ｆ瀽 InstallShield锛?ipr / .iwz 鍘嬬缉宸ョ▼锛?/summary>
        public static ImportResult ParseIwz(string path, string explicitBaseDir)
        {
            ImportResult r = new ImportResult();
            r.Kind = "iwz";
            r.BaseDir = string.IsNullOrEmpty(explicitBaseDir) ? System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path)) : explicitBaseDir;
            string text = "";
            bool zipped = false;
            try
            {
                byte[] head = new byte[4];
                using (FileStream fs = File.OpenRead(path)) fs.Read(head, 0, 4);
                zipped = head[0] == 0x50 && head[1] == 0x4B;
            }
            catch { }

            if (zipped)
            {
                try
                {
                    using (ZipArchive zip = new ZipArchive(new MemoryStream(File.ReadAllBytes(path)), ZipArchiveMode.Read))
                    {
                        ZipArchiveEntry best = null;
                        foreach (ZipArchiveEntry e in zip.Entries)
                        {
                            string n = e.FullName.ToLowerInvariant();
                            if (!(n.EndsWith(".ini") || n.EndsWith(".iss") || n.EndsWith(".txt") || n.EndsWith(".xml") || n.EndsWith(".ipr"))) continue;
                            if (best == null || n.Contains("project") || n.Contains("setup")) best = e;
                        }
                        if (best != null)
                        {
                            using (Stream s = best.Open())
                            using (StreamReader sr = new StreamReader(s, Encoding.UTF8, true))
                                text = sr.ReadToEnd();
                        }
                    }
                }
                catch (Exception ex) { r.Warnings.Add("解压 .iwz 失败：" + ex.Message); }
            }
            if (string.IsNullOrEmpty(text)) text = ReadTextAuto(path);
            return ParseInstallShieldText(r, text);
        }

        static ImportResult ParseInstallShieldText(ImportResult r, string text)
        {
            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            string section = "";
            List<string> comps = new List<string>();
            List<string> files = new List<string>();
            foreach (string rawLine in lines)
            {
                string line = rawLine.Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith("["))
                {
                    int e = line.IndexOf(']');
                    section = (e > 1 ? line.Substring(1, e - 1) : "").Trim().ToLowerInvariant();
                    continue;
                }
                if (section.StartsWith("comp") && (section.Contains("component") || section == "components")) { comps.Add(line); continue; }
                if (section.Contains("file")) { files.Add(line); continue; }
                if (section.Contains("media") || section.Contains("misc")) continue;

                // 形如 ProductName=xxx / ProductVersion=1.0.0 / Company=xxx
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                string v = line.Substring(eq + 1).Trim().Trim('"');
                if (v.Length == 0) continue;
                if (k.Contains("productname") || k == "appname" || k == "displayname") { if (r.AppName.Length == 0) r.AppName = v; }
                else if (k.Contains("productversion") || k == "appversion" || k == "version") { if (r.Version.Length == 0) r.Version = v; }
                else if (k.Contains("company") || k.Contains("publisher") || k.Contains("vendor")) { if (r.Publisher.Length == 0) r.Publisher = v; }
                else if (k.Contains("copyright")) { if (r.Copyright.Length == 0) r.Copyright = v; }
                else if (k.Contains("companyurl") || k.Contains("homepage") || k.Contains("publisherurl")) { if (r.PublisherUrl.Length == 0) r.PublisherUrl = v; }
                else if (k.Contains("versionnt") || k.Contains("install") && k.Contains("dir")) { if (r.DefaultDirName.Length == 0) r.DefaultDirName = v; }
                else if (k.Contains("group")) { if (r.DefaultGroup.Length == 0) r.DefaultGroup = v; }
                else if (k.EndsWith(".exe") && (k.Contains("target") || k.Contains("command") || k.Contains("exe") || k.Contains("file"))) { if (r.MainExe.Length == 0) r.MainExe = System.IO.Path.GetFileName(v); }
            }
            // 从组件里的文件路径推断安装内容（InstallShield 只记录相对路径）
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string f in files)
            {
                string leaf = System.IO.Path.GetFileName(f.Trim().Trim('"').Replace('/', '\\'));
                if (leaf.Length == 0 || !seen.Add(leaf)) continue;
                string cand = System.IO.Path.Combine(r.BaseDir, leaf);
                if (!File.Exists(cand)) cand = System.IO.Path.Combine(r.BaseDir, System.IO.Path.GetFileNameWithoutExtension(f));
                if (File.Exists(cand))
                {
                    SourceItem it = new SourceItem();
                    it.Path = cand;
                    it.IsFolder = false;
                    it.DestName = leaf;
                    r.Items.Add(it);
                }
            }
            if (comps.Count > 0) r.Warnings.Add("工程中共有 " + comps.Count + " 个组件；InstallShield 只记录相对路径，源文件请手工添加。");
            return r;
        }

        // ---------------------------------------------------- 查找编译器
        /// <summary>用户在设置里手动指定的 ISCC.exe 路径（空表示自动查找）</summary>
        public static string CustomIscc = "";
        /// <summary>用户在设置里手动指定的 wix.dll 路径（空表示自动查找）</summary>
        public static string CustomWixDll = "";
        /// <summary>用户在设置里手动指定的 dotnet.exe 路径（空表示自动查找）</summary>
        public static string CustomDotnet = "";

        /// <summary>用户指定的路径优先；无效则回退到自动查找</summary>
        public static string FindIscc()
        {
            if (!string.IsNullOrEmpty(CustomIscc) && File.Exists(CustomIscc)) return CustomIscc;
            return FindIsccAuto();
        }

        static string FindIsccAuto()
        {
            try
            {
                string compilerDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Application.ExecutablePath), "Compiler");
                string[] locals = new string[] {
                    System.IO.Path.Combine(compilerDir, "ISCC.exe"),
                    System.IO.Path.Combine(System.IO.Path.Combine(compilerDir, "InnoSetup"), "ISCC.exe") };
                foreach (string local in locals) if (File.Exists(local)) return local;
            }
            catch { }
            string[] keys = new string[] {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Inno Setup 6_is1",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Inno Setup 6_is1",
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Inno Setup 7_is1",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Inno Setup 7_is1" };
            foreach (string k in keys)
            {
                try
                {
                    object v = Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\" + k, "InstallLocation", null);
                    if (v != null)
                    {
                        string p = System.IO.Path.Combine(v.ToString(), "ISCC.exe");
                        if (File.Exists(p)) return p;
                    }
                }
                catch { }
            }
            string[] guesses = new string[] {
                @"C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
                @"C:\Program Files\Inno Setup 6\ISCC.exe",
                @"C:\Program Files\Inno Setup 7\ISCC.exe" };
            foreach (string g in guesses) if (File.Exists(g)) return g;
            try
            {
                string path = Environment.GetEnvironmentVariable("PATH");
                foreach (string part in path.Split(';'))
                {
                    try
                    {
                        string p = System.IO.Path.Combine(part.Trim(), "ISCC.exe");
                        if (File.Exists(p)) return p;
                    }
                    catch { }
                }
            }
            catch { }
            return null;
        }

        public class BuildResult
        {
            public bool Success;
            public string SetupExe;
            public string OutputDir;
            public string IssFile;
            public string Log;
        }

        public delegate void LogHandler(string line);

        /// <summary>在临时目录中创建一个本次打包专用的工作目录（并验证确实可写）</summary>
        public static string GetWorkDir()
        {
            System.Collections.Generic.List<string> bases = new System.Collections.Generic.List<string>();
            try
            {
                string t = System.IO.Path.GetTempPath();
                if (!string.IsNullOrEmpty(t)) bases.Add(t.TrimEnd('\\'));
            }
            catch { }
            try
            {
                string la = Environment.GetEnvironmentVariable("LOCALAPPDATA");
                if (!string.IsNullOrEmpty(la)) bases.Add(System.IO.Path.Combine(la, "Temp"));
            }
            catch { }
            try
            {
                string ud = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrEmpty(ud)) bases.Add(System.IO.Path.Combine(ud, "AppData", "Local", "Temp"));
            }
            catch { }
            try
            {
                string start = System.IO.Path.GetDirectoryName(Application.ExecutablePath);
                if (!string.IsNullOrEmpty(start)) bases.Add(start);
            }
            catch { }
            string name = "BYZCSetupMaker_" + DateTime.Now.ToString("yyyyMMddHHmmss") + "_" + Environment.TickCount.ToString().Replace("-", "");
            StringBuilder diag = new StringBuilder();
            foreach (string b in bases)
            {
                string d = System.IO.Path.Combine(b, name);
                try
                {
                    Directory.CreateDirectory(d);
                    string probe = System.IO.Path.Combine(d, "write_test.tmp");
                    System.IO.File.WriteAllText(probe, "ok");
                    System.IO.File.Delete(probe);
                    return d;
                }
                catch (Exception ex)
                {
                    diag.AppendLine(d + " : " + ex.GetType().Name + " " + ex.Message);
                    try { if (Directory.Exists(d)) Directory.Delete(d, true); }
                    catch { }
                }
            }
            throw new IOException("无法创建临时工作目录，已尝试：\r\n" + diag.ToString());
        }

        /// <summary>\u76ee\u6807\u6587\u4ef6\u662f\u5426\u88ab\u5176\u4ed6\u7a0b\u5e8f\u5360\u7528\uff08\u635f\u574f\u7684\u60c5\u51b5\u4e5f\u7b97\u4f5c\u5360\u7528\uff09</summary>
        static bool IsFileLocked(string path)
        {
            try
            {
                if (!File.Exists(path)) return false;
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    return false;
            }
            catch { return true; }
        }

        public BuildResult Build(PackageRequest r, LogHandler log)
        {
            BuildResult result = new BuildResult();
            string workDir = null;
            try
            {
                if (log == null) log = delegate (string s) { };
                string iscc = FindIscc();
                if (iscc == null)
                {
                    result.Log = "未找到 Inno Setup 编译器 ISCC.exe";
                    return result;
                }
                log("Inno Setup 编译器：" + iscc);

                workDir = GetWorkDir();
                Directory.CreateDirectory(workDir);
                result.IssFile = System.IO.Path.Combine(workDir, "setup.iss");

                CopyLanguages(workDir, log);

                PackageRequest r2 = Clone(r);
                if (!string.IsNullOrEmpty(r.IconPath) && File.Exists(r.IconPath))
                {
                    try
                    {
                        r2.IconPath = IconTools.PrepareSetupIcon(r.IconPath, workDir);
                        log("已处理图标（生成多尺寸 .ico 与安装向导图片）。");
                    }
                    catch (Exception ex)
                    {
                        log("图标处理失败，将使用默认图标：" + ex.Message);
                        r2.IconPath = "";
                    }
                }
                else r2.IconPath = "";

                if (r.HasLicense)
                {
                    File.WriteAllText(System.IO.Path.Combine(workDir, "license.rtf"), r.LicenseRtf, Encoding.ASCII);
                    log("已生成许可协议页。");
                }

                string outDir = string.IsNullOrEmpty(r.OutputDir)
                    ? System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Application.ExecutablePath), "输出")
                    : r.OutputDir;
                Directory.CreateDirectory(outDir);
                result.OutputDir = outDir;
                result.SetupExe = System.IO.Path.Combine(outDir, r.OutputBaseName + ".exe");

                string issText = BuildIss(r2, workDir, outDir);
                File.WriteAllText(result.IssFile, issText, Encoding.UTF8);
                log("已生成脚本：" + result.IssFile);
                log("调用编译器打包中，请稍候……");

                // 软件名称通过 ISPP 的 --define 传入，脚本中以 {#APPN} 引用：
                // 这样中文、空格、引号都不会与 [Icons] 字段的引号冲突
                string define = "\"" + "--define=APPN=" + r.AppName + "\"";
                // 若目标文件正被占用（例如上一次的安装程序还开着，或被杀毒软件扫描），
                // 换一个带时间戳的文件名，避免整个打包流程失败。
                string baseName = r.OutputBaseName;
                string setupPath = System.IO.Path.Combine(outDir, baseName + ".exe");
                if (IsFileLocked(setupPath))
                {
                    string alt = baseName + "_" + DateTime.Now.ToString("HHmmss");
                    log("\u76ee\u6807\u6587\u4ef6\u6b63\u88ab\u5360\u7528\uff0c\u6539\u4e3a\u8f93\u51fa\uff1a" + alt + ".exe");
                    baseName = alt;
                    result.SetupExe = System.IO.Path.Combine(outDir, baseName + ".exe");
                }

                ProcessStartInfo psi = new ProcessStartInfo(iscc, "/O\"" + outDir + "\" /F\"" + baseName + "\" " + define + " " + "\"" + result.IssFile + "\"");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.WorkingDirectory = workDir;
                psi.EnvironmentVariables["TEMP"] = workDir;
                psi.EnvironmentVariables["TMP"] = workDir;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.StandardOutputEncoding = Encoding.Default;
                psi.StandardErrorEncoding = Encoding.Default;

                StringBuilder all = new StringBuilder();
                using (Process p = new Process())
                {
                    p.StartInfo = psi;
                    p.OutputDataReceived += delegate (object o, DataReceivedEventArgs e)
                    {
                        if (e.Data == null) return;
                        string s = e.Data.Trim();
                        lock (all) all.AppendLine(s);
                        if (s.Length == 0) return;
                        if (s.StartsWith("--") || s.StartsWith("Compressing:") || s.StartsWith("Reading") || s.StartsWith("Storing") || s.StartsWith("Scanning") || s.StartsWith("Parsing") || s.StartsWith("Preprocessing") || s.StartsWith("Recompressing") || s.StartsWith("Compressing setup") || s.StartsWith("Creating")) return;
                        log(s);
                    };
                    p.ErrorDataReceived += delegate (object o, DataReceivedEventArgs e)
                    {
                        if (e.Data == null) return;
                        lock (all) all.AppendLine(e.Data);
                        log(e.Data);
                    };
                    p.Start();
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    p.WaitForExit();
                    p.WaitForExit();
                    result.Log = all.ToString();
                    result.Success = p.ExitCode == 0 && File.Exists(result.SetupExe);
                    try { string pdb = System.IO.Path.ChangeExtension(result.SetupExe, ".wixpdb"); if (File.Exists(pdb)) File.Delete(pdb); } catch { }
                    if (!result.Success) log("编译器返回错误码：" + p.ExitCode + "（详见上方日志）");
                }
                return result;
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Log = ex.ToString();
                log("错误：" + ex.Message);
                return result;
            }
            finally
            {
                if (workDir != null)
                {
                    try { if (Environment.GetEnvironmentVariable("INNOPACK_KEEP") != "1") Directory.Delete(workDir, true); }
                    catch { }
                }
            }
        }

        /// <summary>
        /// 准备语言文件：优先使用本机 Inno Setup 安装目录中的官方语言文件（与编译器版本完全匹配）；
        /// 找不到时退回程序目录 Compiler\Languages 下自带的中文翻译。
        /// </summary>
        void CopyLanguages(string workDir, LogHandler log)
        {
            string[] names = new string[] { "ChineseSimplified.isl", "ChineseTraditional.isl", "Japanese.isl", "Default.isl" };
            string iscc = null;
            try { iscc = FindIscc(); } catch { }
            string isccDir = string.IsNullOrEmpty(iscc) ? null : System.IO.Path.GetDirectoryName(iscc);
            string langsDir = string.IsNullOrEmpty(isccDir) ? null : System.IO.Path.Combine(isccDir, "Languages");
            string bundledDir = null;
            try { bundledDir = System.IO.Path.Combine(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Application.ExecutablePath), "Compiler"), "Languages"); }
            catch { }
            foreach (string name in names)
            {
                string dst = System.IO.Path.Combine(workDir, name);
                bool ok = false;
                foreach (string dir in new string[] { langsDir, isccDir })
                {
                    if (ok || string.IsNullOrEmpty(dir)) continue;
                    try
                    {
                        string src = System.IO.Path.Combine(dir, name);
                        if (File.Exists(src)) { File.Copy(src, dst, true); ok = true; }
                    }
                    catch { }
                }
                if (!ok && !string.IsNullOrEmpty(bundledDir))
                {
                    try
                    {
                        string src = System.IO.Path.Combine(bundledDir, name);
                        if (File.Exists(src)) { File.Copy(src, dst, true); ok = true; }
                    }
                    catch { }
                }
            }
            if (!File.Exists(System.IO.Path.Combine(workDir, "ChineseSimplified.isl")))
                log("警告：未找到简体中文语言文件（ChineseSimplified.isl），安装界面将使用默认语言。");
            // 日语文件缺失时从 GitHub 下载一份（仅在用户勾选日语时才会用到，缺失时自动跳过该语言）
            string jaDst = System.IO.Path.Combine(workDir, "Japanese.isl");
            if (!File.Exists(jaDst))
            {
                try
                {
                    ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072 | (SecurityProtocolType)12288;
                }
                catch { }
                string[] urls = new string[] {
                    "https://raw.githubusercontent.com/jrsoftware/issrc/is-6_7_4/Files/Languages/Japanese.isl",
                    "https://ghproxy.net/https://raw.githubusercontent.com/jrsoftware/issrc/is-6_7_4/Files/Languages/Japanese.isl" };
                foreach (string u in urls)
                {
                    try
                    {
                        byte[] data = null;
                        using (WebClient wc = new WebClient())
                        {
                            wc.Headers.Add("User-Agent", "InnoPack");
                            data = wc.DownloadData(u);
                        }
                        if (data != null && data.Length > 1000)
                        {
                            File.WriteAllBytes(jaDst, data);
                            log("已获取日语语言文件。");
                            break;
                        }
                    }
                    catch { }
                }
            }
            if (!File.Exists(System.IO.Path.Combine(workDir, "Default.isl")))
            {
                // 英文语言文件：直接使用编译器目录下的 Default.isl
                try
                {
                    foreach (string dir in new string[] { isccDir, langsDir })
                    {
                        if (string.IsNullOrEmpty(dir)) continue;
                        string src = System.IO.Path.Combine(dir, "Default.isl");
                        if (File.Exists(src)) { File.Copy(src, System.IO.Path.Combine(workDir, "Default.isl"), true); break; }
                    }
                }
                catch { }
            }
        }

        static PackageRequest Clone(PackageRequest r)
        {
            PackageRequest c = new PackageRequest();
            c.Sources = new List<SourceItem>(r.Sources);
            c.DesktopIcon = r.DesktopIcon; c.StartMenuIcon = r.StartMenuIcon;
            c.IconPath = r.IconPath; c.AppName = r.AppName; c.Version = r.Version;
            c.AppId = r.AppId; c.OutputDir = r.OutputDir; c.LicenseRtf = r.LicenseRtf;
            c.Publisher = r.Publisher; c.PublisherUrl = r.PublisherUrl; c.SupportUrl = r.SupportUrl;
            c.Email = r.Email; c.Copyright = r.Copyright; c.DefaultGroup = r.DefaultGroup;
            c.OutputBaseName = r.OutputBaseName; c.MainExeName = r.MainExeName;
            c.RequireAdmin = r.RequireAdmin;
            c.Adv = r.Adv;
            c.Languages = new List<string>(r.Languages);
            return c;
        }
        // ==================================================== MSI（WiX v4）输出
        /// <summary>从程序目录逐级向上查找 Compiler\子目录，返回命中的目录（找不到返回 null）</summary>
        static string FindInCompiler(string subDir)
        {
            try
            {
                DirectoryInfo dir = new DirectoryInfo(System.IO.Path.GetDirectoryName(Application.ExecutablePath));
                for (int i = 0; i < 4 && dir != null; i++)
                {
                    string candidate = System.IO.Path.Combine(System.IO.Path.Combine(dir.FullName, "Compiler"), subDir);
                    if (Directory.Exists(candidate)) return candidate;
                    dir = dir.Parent;
                }
            }
            catch { }
            return null;
        }

        /// <summary>查找 WiX CLI：优先内置 Compiler\WiX\wix.dll（配合系统 dotnet 运行）</summary>
        public static string[] FindWix()
        {
            // 用户手动指定优先
            if (!string.IsNullOrEmpty(CustomWixDll) && File.Exists(CustomWixDll))
            {
                string dn = !string.IsNullOrEmpty(CustomDotnet) && File.Exists(CustomDotnet)
                    ? CustomDotnet : FindDotnet();
                return new string[] { dn, CustomWixDll };
            }

            string wixDll = FindInCompiler("WiX");
            if (wixDll == null) return null;
            wixDll = System.IO.Path.Combine(wixDll, "wix.dll");
            if (!File.Exists(wixDll)) return null;
            return new string[] { FindDotnet(), wixDll };
        }

        static string FindDotnet()
        {
            if (!string.IsNullOrEmpty(CustomDotnet) && File.Exists(CustomDotnet)) return CustomDotnet;
            string pf = Environment.GetEnvironmentVariable("ProgramFiles");
            if (!string.IsNullOrEmpty(pf))
            {
                string p = System.IO.Path.Combine(pf, "dotnet", "dotnet.exe");
                if (File.Exists(p)) return p;
            }
            foreach (string env in new string[] { "ProgramW6432", "ProgramFiles(x86)" })
            {
                string baseDir = Environment.GetEnvironmentVariable(env);
                if (string.IsNullOrEmpty(baseDir)) continue;
                string p = System.IO.Path.Combine(baseDir, "dotnet", "dotnet.exe");
                if (File.Exists(p)) return p;
            }
            return "dotnet.exe"; // 交给 PATH 查找
        }

        /// <summary>根据“软件名 + 发布者”生成稳定的 UpgradeCode（同软件的不同版本共用，便于升级）</summary>
        public static string StableGuid(string key)
        {
            using (System.Security.Cryptography.MD5 md5 = System.Security.Cryptography.MD5.Create())
            {
                byte[] h = md5.ComputeHash(Encoding.UTF8.GetBytes("InnoPack|" + key));
                h[7] = (byte)((h[7] & 0x0F) | 0x50);
                h[8] = (byte)((h[8] & 0x3F) | 0x80);
                return new Guid(h).ToString("D").ToUpperInvariant();
            }
        }

        /// <summary>Windows Installer 标识符：只允许 ASCII 字母数字下划线，长度不超过 72</summary>
        public static string MsiId(string raw, string prefix)
        {
            StringBuilder sb = new StringBuilder(prefix);
            foreach (char c in (raw ?? ""))
            {
                if (c < 128 && (char.IsLetterOrDigit(c) || c == '_')) sb.Append(c);
                else sb.Append('_');
            }
            if (sb.Length > 72) sb.Length = 72;
            return sb.ToString();
        }

        static string XmlEsc(string s)
        {
            if (s == null) return "";
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;").Replace("'", "&apos;");
        }

        static string MsiVersion(string v)
        {
            Match m = Regex.Match(v == null ? "" : v, @"^(\d+)(?:\.(\d+))?(?:\.(\d+))?");
            if (!m.Success) return "1.0.0.0";
            int a = int.Parse(m.Groups[1].Value);
            int b = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 0;
            int c = m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0;
            return Math.Min(a, 255) + "." + Math.Min(b, 255) + "." + Math.Min(c, 65535) + ".0";
        }

        static string RelPath(string baseDir, string full)
        {
            string b = baseDir.TrimEnd('\\') + "\\";
            if (full.StartsWith(b, StringComparison.OrdinalIgnoreCase)) return full.Substring(b.Length);
            return System.IO.Path.GetFileName(full);
        }

        /// <summary>递归枚举要打包的文件：返回 (源文件绝对路径, 安装目录内相对路径)</summary>
        static List<string[]> EnumerateMsiFiles(PackageRequest r)
        {
            List<string[]> files = new List<string[]>();
            List<SourceItem> ordered = new List<SourceItem>(r.Sources);
            ordered.Sort(delegate (SourceItem x, SourceItem y) { return CompareInstallOrder(Norm(x.DestName), Norm(y.DestName)); });
            foreach (SourceItem s in ordered)
            {
                if (s.IsFolder)
                {
                    string root = Norm(s.DestName).TrimEnd('\\');
                    foreach (string f in Directory.GetFiles(s.Path, "*", SearchOption.AllDirectories))
                    {
                        string rel = RelPath(s.Path, f);
                        files.Add(new string[] { f, (root.Length == 0 ? "" : root + "\\") + rel });
                    }
                }
                else files.Add(new string[] { s.Path, Norm(s.DestName) });
            }
            return files;
        }

        /// <summary>生成 WiX v4 工程文件（.wxs）</summary>
        public static string BuildMsiScript(PackageRequest r, string workDir, string mainIconIco)
        {
            List<string[]> files = EnumerateMsiFiles(r);
            string productName = r.AppName;
            string manufacturer = string.IsNullOrEmpty(r.Publisher) ? "Unknown" : r.Publisher;
            string upgradeCode = StableGuid(productName + "|" + manufacturer);
            string mainRel = string.IsNullOrEmpty(r.MainExeName) ? null : Norm(r.MainExeName);

            // 主程序排第一，保证标志性文件是它
            int mainIdx = -1;
            if (mainRel != null)
                for (int i = 0; i < files.Count; i++)
                    if (string.Equals(files[i][1], mainRel, StringComparison.OrdinalIgnoreCase)) { mainIdx = i; break; }

            // 目录树：相对路径 -> 层级
            SortedDictionary<string, string> idMap = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase); // 相对目录 -> Directory Id
            idMap[""] = "INSTALLFOLDER";
            int dirSeq = 0;
            foreach (string[] f in files)
            {
                string dir = System.IO.Path.GetDirectoryName(f[1]);
                List<string> chain = new List<string>();
                string acc = "";
                foreach (string part in (dir ?? "").Split(new char[] { '\\' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    acc = acc.Length == 0 ? part : acc + "\\" + part;
                    chain.Add(acc);
                    if (!idMap.ContainsKey(acc))
                    {
                        dirSeq++;
                        idMap[acc] = "dir_" + dirSeq;
                    }
                }
            }

            StringBuilder w = new StringBuilder();
            w.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n");
            w.Append("<!-- \u672c\u6587\u4ef6\u7531 BYZCSetupMaker \u81ea\u52a8\u751f成 " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " -->\r\n");
            w.Append("<Wix xmlns=\"http://wixtoolset.org/schemas/v4/wxs\">\r\n");
            w.Append("  <Package Name=\"" + XmlEsc(productName) + "\" Manufacturer=\"" + XmlEsc(manufacturer) + "\" Version=\"" + MsiVersion(r.Version) + "\" UpgradeCode=\"" + upgradeCode + "\" Language=\"2052\" Scope=\"perMachine\">\r\n");
            w.Append("    <MajorUpgrade AllowSameVersionUpgrades=\"yes\" DowngradeErrorMessage=\"\u5df2\u5b89\u88c5\u66f4\u65b0\u7684\u7248\u672c\uff0c\u8bf7\u5148\u5378\u8f7d\u3002\" />\r\n");
            w.Append("    <MediaTemplate EmbedCab=\"yes\" />\r\n");
            if (!string.IsNullOrEmpty(mainIconIco))
            {
                w.Append("    <Icon Id=\"AppIcon\" SourceFile=\"" + XmlEsc(mainIconIco) + "\" />\r\n");
                w.Append("    <Property Id=\"ARPPRODUCTICON\" Value=\"AppIcon\" />\r\n");
            }
            if (r.HasLicense)
            {
                File.WriteAllText(System.IO.Path.Combine(workDir, "license_msi.rtf"), r.LicenseRtf, Encoding.ASCII);
                w.Append("    <WixVariable Id=\"WixUILicenseRtf\" Value=\"" + XmlEsc(System.IO.Path.Combine(workDir, "license_msi.rtf")) + "\" />\r\n");
            }
            w.Append("    <StandardDirectory Id=\"ProgramFiles64Folder\">\r\n");
            w.Append("      <Directory Id=\"INSTALLFOLDER\" Name=\"" + XmlEsc(CleanFileName(productName)) + "\">\r\n");
            WriteMsiDirs(w, "", idMap, 8);
            w.Append("      </Directory>\r\n");
            w.Append("    </StandardDirectory>\r\n");
            if (r.StartMenuIcon)
            {
                w.Append("    <StandardDirectory Id=\"ProgramMenuFolder\">\r\n");
                w.Append("      <Directory Id=\"AppShortcutFolder\" Name=\"" + XmlEsc(string.IsNullOrEmpty(r.DefaultGroup) ? productName : r.DefaultGroup) + "\" />\r\n");
                w.Append("    </StandardDirectory>\r\n");
            }
            if (r.DesktopIcon) w.Append("    <StandardDirectory Id=\"DesktopFolder\" />\r\n");

            List<string> refs = new List<string>();
            StringBuilder comps = new StringBuilder();
            comps.Append("  <Fragment>\r\n");
            comps.Append("    <ComponentGroup Id=\"MainFiles\">\r\n");
            int seq = 0;
            for (int i = 0; i < files.Count; i++)
            {
                seq++;
                string rel = files[i][1];
                string src = files[i][0];
                string dirRel = System.IO.Path.GetDirectoryName(rel) ?? "";
                string dirId = idMap.ContainsKey(dirRel) ? idMap[dirRel] : "INSTALLFOLDER";
                string fileId = MsiId("fil" + seq, "fil");
                string isMain = (i == mainIdx) ? "yes" : "no";

                comps.Append("    <Component Id=\"" + MsiId("cmp" + seq, "cmp") + "\" Directory=\"" + dirId + "\" Guid=\"*\">\r\n");
                comps.Append("      <File Id=\"" + fileId + "\" Source=\"" + XmlEsc(src) + "\" Name=\"" + XmlEsc(System.IO.Path.GetFileName(rel)) + "\" />\r\n");
                if (i == mainIdx && r.DesktopIcon)
                    comps.Append("      <Shortcut Id=\"DesktopShortcut\" Directory=\"DesktopFolder\" Name=\"" + XmlEsc(productName) + "\" Target=\"[#" + fileId + "]\" WorkingDirectory=\"INSTALLFOLDER\" />\r\n");
                if (i == mainIdx && r.StartMenuIcon)
                    comps.Append("      <Shortcut Id=\"StartMenuShortcut\" Directory=\"AppShortcutFolder\" Name=\"" + XmlEsc(productName) + "\" Target=\"[#" + fileId + "]\" WorkingDirectory=\"INSTALLFOLDER\" />\r\n");
                comps.Append("    </Component>\r\n");
                refs.Add("cmp" + seq);
            }

            // 卸载快捷方式（开始菜单）
            if (r.StartMenuIcon)
            {
                comps.Append("    <Component Id=\"UninstallShortcut\" Directory=\"AppShortcutFolder\" Guid=\"*\">\r\n");
                comps.Append("      <Shortcut Id=\"UninstallShortcutLink\" Directory=\"AppShortcutFolder\" Name=\"\u5378\u8f7d " + XmlEsc(productName) + "\" Target=\"[System64Folder]msiexec.exe\" Arguments=\"/x [ProductCode]\" />\r\n");
                comps.Append("      <RemoveFolder Id=\"RemoveShortcutFolder\" Directory=\"AppShortcutFolder\" On=\"uninstall\" />\r\n");
                comps.Append("      <RegistryValue Root=\"HKCU\" Key=\"Software\\InnoPack\\" + XmlEsc(CleanFileName(productName)) + "\" Name=\"UninstallShortcut\" Type=\"integer\" Value=\"1\" KeyPath=\"yes\" />\r\n");
                comps.Append("    </Component>\r\n");
                refs.Add("UninstallShortcut");
            }
            comps.Append("    </ComponentGroup>\r\n");
            comps.Append("  </Fragment>\r\n");

            w.Append("    <Feature Id=\"Main\" Title=\"" + XmlEsc(productName) + "\" Level=\"1\">\r\n");
            w.Append("      <ComponentGroupRef Id=\"MainFiles\" />\r\n");
            w.Append("    </Feature>\r\n");
            w.Append("  </Package>\r\n");
            w.Append(comps.ToString());
            w.Append("</Wix>\r\n");

            // 把 Id 修正：ComponentGroup 的 ComponentRef 需要显式列出（ComponentGroup 已包含，无需再写）
            return w.ToString();
        }

        /// <summary>在 INSTALLFOLDER 下递归输出 Directory 元素</summary>
        static void WriteMsiDirs(StringBuilder w, string parentRel, SortedDictionary<string, string> idMap, int indent)
        {
            string pad = new string(' ', indent);
            foreach (KeyValuePair<string, string> kv in idMap)
            {
                string rel = kv.Key;
                if (rel.Length == 0) continue;
                string parent = System.IO.Path.GetDirectoryName(rel) ?? "";
                if (!string.Equals(parent, parentRel, StringComparison.OrdinalIgnoreCase)) continue;
                w.Append(pad + "<Directory Id=\"" + kv.Value + "\" Name=\"" + XmlEsc(System.IO.Path.GetFileName(rel)) + "\">\r\n");
                WriteMsiDirs(w, rel, idMap, indent + 2);
                w.Append(pad + "</Directory>\r\n");
            }
        }

        /// <summary>生成 MSI</summary>
        public BuildResult BuildMsi(PackageRequest r, LogHandler log)
        {
            BuildResult result = new BuildResult();
            string workDir = null;
            try
            {
                if (log == null) log = delegate (string s) { };
                string[] wix = FindWix();
                if (wix == null)
                {
                    result.Log = "\u672a\u627e\u5230 WiX\uff08Compiler\\WiX\\wix.dll\uff09\u6216\u672c\u673a .NET \u8fd0\u884c\u65f6";
                    log("\u672a\u627e\u5230 MSI \u6784\u5efa\u5668\uff1a\u8bf7\u786e\u4fdd Compiler\\WiX\\wix.dll \u5b58\u5728\uff0c\u4e14\u5df2\u5b89\u88c5 .NET \u8fd0\u884c\u65f6 6.0 \u6216\u66f4\u9ad8\u7248\u672c\u3002");
                    return result;
                }
                log("MSI \u6784\u5efa\u5668\uff1a" + wix[1]);

                workDir = GetWorkDir();
                Directory.CreateDirectory(workDir);

                string outDir = string.IsNullOrEmpty(r.OutputDir)
                    ? System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Application.ExecutablePath), "\u8f93\u51fa")
                    : r.OutputDir;
                Directory.CreateDirectory(outDir);
                result.OutputDir = outDir;
                string baseName = CleanFileName(r.AppName) + "_v" + r.Version;
                result.SetupExe = System.IO.Path.Combine(outDir, baseName + ".msi");

                // 主程序图标（作为“应用和功能”里的产品图标）
                string mainIco = null;
                if (!string.IsNullOrEmpty(r.MainExeName) && File.Exists(r.MainExeName))
                {
                    try
                    {
                        mainIco = IconTools.PrepareSetupIcon(r.MainExeName, workDir);
                        log("\u5df2\u5904\u7406\u4e3b\u7a0b\u5e8f\u56fe\u6807\u3002");
                    }
                    catch (Exception ex) { log("\u56fe\u6807\u5904\u7406\u5931\u8d25\uff0c\u5c06\u4f7f\u7528\u9ed8\u8ba4\u56fe\u6807\uff1a" + ex.Message); }
                }
                else if (!string.IsNullOrEmpty(r.IconPath))
                {
                    try { mainIco = IconTools.PrepareSetupIcon(r.IconPath, workDir); }
                    catch { }
                }

                string wxsPath = System.IO.Path.Combine(workDir, "setup.wxs");
                File.WriteAllText(wxsPath, BuildMsiScript(r, workDir, mainIco), Encoding.UTF8);
                log("\u5df2\u751f\u6210\u5de5\u7a0b\u6587\u4ef6\uff1a" + wxsPath);
                log("\u8c03\u7528 WiX \u6253\u5305\u4e2d\uff0c\u8bf7\u7a0d\u5019\u2026\u2026");

                string work = System.IO.Path.Combine(workDir, "wixwork");
                Directory.CreateDirectory(work);

                ProcessStartInfo psi = new ProcessStartInfo(wix[0], "\"" + wix[1] + "\" build \"" + wxsPath + "\" -o \"" + result.SetupExe + "\" -intermediatefolder \"" + work + "\"");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.StandardOutputEncoding = Encoding.UTF8;
                psi.StandardErrorEncoding = Encoding.UTF8;
                // WiX 的 cab 压缩器会写入 %TEMP%\#cab*.cab，这里把它指向本次工作目录，避免 %TEMP% 权限问题
                psi.EnvironmentVariables["TEMP"] = work;
                psi.EnvironmentVariables["TMP"] = work;

                StringBuilder all = new StringBuilder();
                using (Process p = new Process())
                {
                    p.StartInfo = psi;
                    p.OutputDataReceived += delegate (object o, DataReceivedEventArgs e)
                    {
                        if (e.Data == null) return;
                        lock (all) all.AppendLine(e.Data);
                        if (e.Data.Trim().Length > 0) log(e.Data);
                    };
                    p.ErrorDataReceived += delegate (object o, DataReceivedEventArgs e)
                    {
                        if (e.Data == null) return;
                        lock (all) all.AppendLine(e.Data);
                        if (e.Data.Trim().Length > 0) log(e.Data);
                    };
                    p.Start();
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    p.WaitForExit();
                    p.WaitForExit();
                    result.Log = all.ToString();
                    result.Success = p.ExitCode == 0 && File.Exists(result.SetupExe);
                    try { string pdb = System.IO.Path.ChangeExtension(result.SetupExe, ".wixpdb"); if (File.Exists(pdb)) File.Delete(pdb); } catch { }
                    if (!result.Success) log("\u7f16\u8bd1\u5668\u8fd4\u56de\u9519\u8bef\u7801\uff1a" + p.ExitCode);
                }
                return result;
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Log = ex.ToString();
                log("\u9519\u8bef\uff1a" + ex.Message);
                return result;
            }
            finally
            {
                if (workDir != null)
                {
                    try { if (Environment.GetEnvironmentVariable("INNOPACK_KEEP") != "1") Directory.Delete(workDir, true); }
                    catch { }
                }
            }
        }

    }

    // ============================================================ 图标处理
    public static class IconTools
    {
        public static Image LoadImage(string path)
        {
            byte[] data = File.ReadAllBytes(path);
            if (data.Length >= 4 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47)
            {
                try
                {
                    using (MemoryStream ms = new MemoryStream(data))
                    using (Image img = Image.FromStream(ms))
                        return new Bitmap(img);
                }
                catch { }
            }
            try
            {
                using (MemoryStream ms = new MemoryStream(data))
                using (Image img = Image.FromStream(ms))
                    return new Bitmap(img);
            }
            catch { }
            // dll / exe / 其它没有图像资源格式：改用程序图标
            using (Icon ic = Icon.ExtractAssociatedIcon(path))
            {
                if (ic == null) throw new InvalidOperationException("无法读取图标：" + path);
                return ic.ToBitmap();
            }
        }

        /// <summary>居中按比例缩放绘制到 w x h 画布</summary>
        public static Bitmap Fit(Image src, int w, int h, bool transparent)
        {
            double s = Math.Min((double)w / src.Width, (double)h / src.Height);
            int sw = Math.Max(1, (int)Math.Round(src.Width * s)), sh = Math.Max(1, (int)Math.Round(src.Height * s));
            Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(transparent ? Color.Transparent : Color.White);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.DrawImage(src, (w - sw) / 2, (h - sh) / 2, sw, sh);
            }
            return bmp;
        }

        static Bitmap Square(Image src, int size, bool transparent)
        {
            double s = Math.Min((double)size / src.Width, (double)size / src.Height);
            int sw = Math.Max(1, (int)Math.Round(src.Width * s)), sh = Math.Max(1, (int)Math.Round(src.Height * s));
            Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(transparent ? Color.Transparent : Color.White);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.DrawImage(src, (size - sw) / 2, (size - sh) / 2, sw, sh);
            }
            return bmp;
        }

        /// <summary>
        /// 把任意图标/图片转换成安装程序用的多尺寸 .ico，
        /// 并根据图标自动生成 Inno Setup 的向导位图（WizModernImage/SmallImage、WizClassicImage/SmallImage）。
        /// </summary>
        public static string PrepareSetupIcon(string iconPath, string workDir)
        {
            Image master = LoadImage(iconPath);
            try
            {
                int[] sizes = new int[] { 16, 24, 32, 48, 64, 128, 256 };
                List<byte[]> pngs = new List<byte[]>();
                for (int i = 0; i < sizes.Length; i++)
                {
                    using (Bitmap b = Square(master, sizes[i], true))
                    using (MemoryStream ms = new MemoryStream())
                    {
                        b.Save(ms, ImageFormat.Png);
                        pngs.Add(ms.ToArray());
                    }
                }
                string icoPath = System.IO.Path.Combine(workDir, "setup.ico");
                using (FileStream fs = new FileStream(icoPath, FileMode.Create, FileAccess.Write))
                using (BinaryWriter bw = new BinaryWriter(fs))
                {
                    bw.Write((short)0); bw.Write((short)1); bw.Write((short)pngs.Count);
                    int offset = 6 + 16 * pngs.Count;
                    for (int i = 0; i < pngs.Count; i++)
                    {
                        int d = sizes[i];
                        bw.Write((byte)(d >= 256 ? 0 : d));
                        bw.Write((byte)(d >= 256 ? 0 : d));
                        bw.Write((byte)0); bw.Write((byte)0);
                        bw.Write((short)1); bw.Write((short)16);
                        bw.Write(pngs[i].Length);
                        bw.Write(offset);
                        offset += pngs[i].Length;
                    }
                    for (int i = 0; i < pngs.Count; i++) bw.Write(pngs[i]);
                }

                // 现代样式：164 x 314（右侧小图标 + 居中大图标）；经典样式：55 x 290、55 x 58
                using (Bitmap small55 = Fit(master, 55, 55, true))
                using (Bitmap big = Fit(master, 140, 140, true))
                using (Bitmap modern = new Bitmap(164, 314, PixelFormat.Format32bppArgb))
                {
                    using (Graphics g = Graphics.FromImage(modern))
                    {
                        using (LinearGradientBrush lg = new LinearGradientBrush(new Rectangle(0, 0, 164, 314), Color.White, Color.FromArgb(232, 239, 247), LinearGradientMode.Vertical))
                            g.FillRectangle(lg, 0, 0, 164, 314);
                        g.CompositingQuality = CompositingQuality.HighQuality;
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.SmoothingMode = SmoothingMode.HighQuality;
                        g.DrawImage(small55, 105, 4);
                        g.DrawImage(big, (164 - big.Width) / 2, 40);
                    }
                    modern.Save(System.IO.Path.Combine(workDir, "WizModernImage.bmp"), ImageFormat.Bmp);
                }
                small55_Save(master, System.IO.Path.Combine(workDir, "WizModernSmallImage.bmp"), 55, 55);
                using (Bitmap classic = new Bitmap(55, 290, PixelFormat.Format32bppArgb))
                using (Bitmap s58 = Square(master, 55, true))
                {
                    using (Graphics g = Graphics.FromImage(classic))
                    {
                        g.Clear(Color.White);
                        g.DrawImage(s58, 0, 0);
                    }
                    classic.Save(System.IO.Path.Combine(workDir, "WizClassicImage.bmp"), ImageFormat.Bmp);
                }
                small55_Save(master, System.IO.Path.Combine(workDir, "WizClassicSmallImage.bmp"), 55, 55);
                return icoPath;
            }
            finally
            {
                master.Dispose();
            }
        }

        static void small55_Save(Image master, string path, int w, int h)
        {
            using (Bitmap b = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            using (Bitmap s = Square(master, 55, true))
            {
                using (Graphics g = Graphics.FromImage(b))
                {
                    g.Clear(Color.White);
                    g.DrawImage(s, 0, 0);
                }
                b.Save(path, ImageFormat.Bmp);
            }
        }

        /// <summary>预览用：从 exe / ico / png 取图标</summary>
        public static Image LoadPreviewIcon(string path, int size)
        {
            try
            {
                if (path == null || !File.Exists(path)) return null;
                string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
                if (ext == ".exe" || ext == ".dll")
                {
                    using (Icon ic = Icon.ExtractAssociatedIcon(path))
                    {
                        if (ic == null) return null;
                        using (Bitmap b = ic.ToBitmap()) return Square(b, size, true);
                    }
                }
                if (ext == ".ico")
                {
                    using (Bitmap b = LoadBestIcon(path, size)) return Square(b, size, true);
                }
                using (Image img = LoadImage(path)) return Square(img, size, true);
            }
            catch { return null; }
        }

        /// <summary>把 .ico 的各个尺寸都读出来，选最接近的</summary>
        public static Bitmap LoadBestIcon(string icoPath, int size)
        {
            byte[] data = File.ReadAllBytes(icoPath);
            if (data.Length < 6) return null;
            int count = BitConverter.ToUInt16(data, 4);
            int best = -1, bestDiff = int.MaxValue;
            for (int i = 0; i < count; i++)
            {
                int o = 6 + 16 * i;
                if (o + 16 > data.Length) break;
                int w = data[o] == 0 ? 256 : data[o];
                int diff = Math.Abs(w - size);
                if (diff < bestDiff) { bestDiff = diff; best = o; }
            }
            if (best < 0) return null;
            int length = BitConverter.ToInt32(data, best + 8);
            int offset = BitConverter.ToInt32(data, best + 12);
            if (length <= 0 || offset + length > data.Length) return null;
            bool isPng = data[offset] == 0x89 && data[offset + 1] == 0x50;
            if (isPng)
            {
                using (MemoryStream ms = new MemoryStream(data, offset, length))
                using (Image img = Image.FromStream(ms))
                    return new Bitmap(img);
            }
            // BMP 图标：构造 ICO 文件流再读取
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter bw = new BinaryWriter(ms))
            {
                bw.Write((short)0); bw.Write((short)1); bw.Write((short)1);
                bw.Write((byte)(data[best] == 0 ? 0 : data[best]));
                bw.Write((byte)(data[best + 1] == 0 ? 0 : data[best + 1]));
                bw.Write((byte)0); bw.Write((byte)0);
                bw.Write(BitConverter.ToInt16(data, best + 4));
                bw.Write(BitConverter.ToInt16(data, best + 6));
                bw.Write(length); bw.Write(22);
                bw.Write(data, offset, length);
                bw.Flush();
                ms.Seek(0, SeekOrigin.Begin);
                using (Icon ic = new Icon(ms))
                    return ic.ToBitmap();
            }
        }
    }

    // ============================================================ 向导界面
    // ============================================================ 版本 / 关于
    /// <summary>程序版本与作者信息；版权声明、许可协议、更新日志以独立 txt 文件随程序分发</summary>
    public static class About
    {
        public const string AppNameZh = "BYZCSetupMaker";
        public const string AppNameEn = "BYZCSetupMaker";
        public const string Version = "1.0.1";
        public const string Author = "zcagz";
        public const string Email = "xk477@qq.com";
        public const string Blog = "byzc.rf.gd";
        public const string BlogUrl = "https://byzc.rf.gd";
        public const string Copyright = "Copyright (C) 2026 zcagz. All rights reserved.";

        /// <summary>文档所在目录：程序目录下的 docs；找不到时退回程序目录本身</summary>
        public static string DocDir()
        {
            try
            {
                string exeDir = System.IO.Path.GetDirectoryName(Application.ExecutablePath);
                string docs = System.IO.Path.Combine(exeDir, "docs");
                if (Directory.Exists(docs)) return docs;
                return exeDir;
            }
            catch { return null; }
        }

        /// <summary>读取随程序分发的文本文档（UTF-8 / UTF-16 自动识别），找不到返回 null</summary>
        public static string LoadDoc(string fileName)
        {
            string dir = DocDir();
            if (string.IsNullOrEmpty(dir)) return null;
            string path = System.IO.Path.Combine(dir, fileName);
            try
            {
                if (!File.Exists(path)) return null;
                return SetupBuilder.ReadTextAuto(path);
            }
            catch { return null; }
        }

        public static string MissingDoc(string fileName)
        {
            return "未找到文档 " + fileName + "。\r\n\r\n" +
                   "请确认程序目录下的 docs 文件夹是否完整。\r\n" +
                   "当前目录：" + (DocDir() ?? "（未知）");
        }
    }

    // ============================================================ 动效基础（缓动 + 圆角 + 图标 + 动画按钮）
    /// <summary>
    /// 极简缓动引擎。所有动画都是「从 A 单调走到 B」，用 EaseOutCubic 这类单调函数收尾，
    /// 数学上不会越过终点再退回来，所以视觉上绝不回弹。
    /// </summary>
    internal static class Anim
    {
        /// <summary>单调减速曲线：起步快、越接近终点越慢，全程不过冲</summary>
        public static double EaseOutCubic(double t)
        {
            if (t <= 0) return 0;
            if (t >= 1) return 1;
            double u = 1 - t;
            return 1 - u * u * u;
        }

        /// <summary>二次缓入缓出，同样是单调函数</summary>
        public static double EaseInOutQuad(double t)
        {
            if (t <= 0) return 0;
            if (t >= 1) return 1;
            return t < 0.5 ? 2 * t * t : 1 - Math.Pow(-2 * t + 2, 2) / 2;
        }

        public static int Lerp(int a, int b, double t) { return (int)Math.Round(a + (b - a) * t); }
        public static float LerpF(float a, float b, double t) { return (float)(a + (b - a) * t); }

        /// <summary>
        /// 可分离盒式模糊：先横后竖各跑一遍，O(n) 于像素数。
        /// 用法是「先缩小再模糊再放大」，所以即使跑三遍也很便宜。
        /// </summary>
        public static Bitmap Blur(Bitmap src, int radius, int passes)
        {
            if (src == null || radius <= 0 || passes <= 0) return src;
            Bitmap work = (Bitmap)src.Clone();
            int w = work.Width, h = work.Height;
            if (w <= 2 || h <= 2) { work.Dispose(); return src; }

            BitmapData bd = work.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            int stride = bd.Stride;
            byte[] buf = new byte[stride * h];
            Marshal.Copy(bd.Scan0, buf, 0, buf.Length);
            int r = Math.Max(1, radius);

            for (int pass = 0; pass < passes; pass++)
            {
                // 横向
                byte[] tmp = new byte[buf.Length];
                for (int y = 0; y < h; y++)
                {
                    int row = y * stride;
                    int sa = 0, sr = 0, sg = 0, sb = 0;
                    int cnt = 0;
                    // 先装填窗口 [0, r]
                    for (int k = -r; k <= r; k++)
                    {
                        int x = Math.Max(0, Math.Min(w - 1, k));
                        int o = row + x * 4;
                        sb += buf[o]; sg += buf[o + 1]; sr += buf[o + 2]; sa += buf[o + 3]; cnt++;
                    }
                    for (int x = 0; x < w; x++)
                    {
                        int o = row + x * 4;
                        tmp[o] = (byte)(sb / cnt); tmp[o + 1] = (byte)(sg / cnt);
                        tmp[o + 2] = (byte)(sr / cnt); tmp[o + 3] = (byte)(sa / cnt);
                        // 滑出 x-r，滑入 x+r+1
                        int xo = Math.Max(0, Math.Min(w - 1, x - r));
                        int xi = Math.Max(0, Math.Min(w - 1, x + r + 1));
                        int po = row + xo * 4, pi = row + xi * 4;
                        sb += buf[pi] - buf[po]; sg += buf[pi + 1] - buf[po + 1];
                        sr += buf[pi + 2] - buf[po + 2]; sa += buf[pi + 3] - buf[po + 3];
                    }
                }
                // 纵向
                for (int x = 0; x < w; x++)
                {
                    int sa = 0, sr = 0, sg = 0, sb = 0;
                    int cnt = 0;
                    for (int k = -r; k <= r; k++)
                    {
                        int y = Math.Max(0, Math.Min(h - 1, k));
                        int o = y * stride + x * 4;
                        sb += tmp[o]; sg += tmp[o + 1]; sr += tmp[o + 2]; sa += tmp[o + 3]; cnt++;
                    }
                    for (int y = 0; y < h; y++)
                    {
                        int o = y * stride + x * 4;
                        buf[o] = (byte)(sb / cnt); buf[o + 1] = (byte)(sg / cnt);
                        buf[o + 2] = (byte)(sr / cnt); buf[o + 3] = (byte)(sa / cnt);
                        int yo = Math.Max(0, Math.Min(h - 1, y - r));
                        int yi = Math.Max(0, Math.Min(h - 1, y + r + 1));
                        int po = yo * stride + x * 4, pi = yi * stride + x * 4;
                        sb += tmp[pi] - tmp[po]; sg += tmp[pi + 1] - tmp[po + 1];
                        sr += tmp[pi + 2] - tmp[po + 2]; sa += tmp[pi + 3] - tmp[po + 3];
                    }
                }
            }
            Marshal.Copy(buf, 0, bd.Scan0, buf.Length);
            work.UnlockBits(bd);
            return work;
        }

        /// <summary>
        /// 把源图缩到 1/scale 后模糊再放大回来——这是业界常用的「低成本近似高斯」做法。
        /// strength 0..1，0 表示不模糊。
        /// </summary>
        public static void DrawBlurred(Graphics g, Bitmap src, Rectangle dest, double strength)
        {
            if (src == null || dest.Width <= 0 || dest.Height <= 0) return;
            if (strength <= 0.001) { g.DrawImage(src, dest); return; }

            int scale = strength > 0.55 ? 5 : (strength > 0.25 ? 4 : 3);
            int sw = Math.Max(2, src.Width / scale);
            int sh = Math.Max(2, src.Height / scale);

            using (Bitmap small = new Bitmap(sw, sh, PixelFormat.Format32bppArgb))
            {
                using (Graphics sg = Graphics.FromImage(small))
                {
                    sg.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    sg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    sg.DrawImage(src, new Rectangle(0, 0, sw, sh));
                }
                int radius = Math.Max(1, (int)Math.Round(strength * 3.2));
                using (Bitmap blurred = Blur(small, radius, 2))
                {
                    InterpolationMode old = g.InterpolationMode;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(blurred, dest);
                    g.InterpolationMode = old;
                }
            }
        }

        public static Color LerpColor(Color a, Color b, double t)
        {
            return Color.FromArgb(Lerp(a.A, b.A, t), Lerp(a.R, b.R, t), Lerp(a.G, b.G, t), Lerp(a.B, b.B, t));
        }

        /// <summary>圆角矩形路径（半径上限为短边一半，避免退化）</summary>
        public static GraphicsPath Round(Rectangle r, int radius)
        {
            GraphicsPath p = new GraphicsPath();
            int d = Math.Max(0, Math.Min(radius, Math.Min(r.Width, r.Height) / 2)) * 2;
            if (d <= 1) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d - 1, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d - 1, r.Bottom - d - 1, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d - 1, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void Fill(Graphics g, Rectangle r, int radius, Color color)
        {
            if (r.Width <= 0 || r.Height <= 0 || color.A == 0) return;
            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath p = Round(r, radius))
            using (SolidBrush b = new SolidBrush(color)) g.FillPath(b, p);
            g.SmoothingMode = old;
        }

        public static void Stroke(Graphics g, Rectangle r, int radius, Color color, float width)
        {
            if (r.Width <= 0 || r.Height <= 0 || color.A == 0) return;
            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle rr = new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1);
            using (GraphicsPath p = Round(rr, radius))
            using (Pen pen = new Pen(color, width)) g.DrawPath(pen, p);
            g.SmoothingMode = old;
        }
    }

    /// <summary>按进度画出矢量图标（齿轮/地球/三横线/对勾/关闭/转圈）</summary>
    internal static class AnimIcon
    {
        public enum Kind { Gear, Lang, Menu, Check, Close, Spinner }

        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr h);

        /// <summary>把图标渲染成一个 Icon 对象（用于窗体的 .Icon 属性）；失败返回 null</summary>
        public static Icon Make(Kind kind, int size, double progress, Color color)
        {
            if (size <= 0) return null;
            Icon result = null;
            using (Bitmap bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp)) Draw(g, kind, new Rectangle(0, 0, size, size), progress, color);
                IntPtr h = bmp.GetHicon();
                try
                {
                    using (Icon tmp = Icon.FromHandle(h)) result = (Icon)tmp.Clone();
                }
                catch { result = null; }
                finally { DestroyIcon(h); }
            }
            return result;
        }

        public static void Draw(Graphics g, Kind kind, Rectangle r, double progress, Color color)
        {
            if (progress <= 0) return;
            SmoothingMode oldMode = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            int a = (int)Math.Round(255 * Math.Min(1, progress));
            Color c = Color.FromArgb(a, color.R, color.G, color.B);
            float s = Math.Min(r.Width, r.Height);
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;

            using (SolidBrush brush = new SolidBrush(c))
            using (Pen pen = new Pen(c, Math.Max(1.2f, s / 13f)))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;

                switch (kind)
                {
                    case Kind.Gear:
                        {
                            // 折线逼近齿轮外形；半径随进度从 0.88 长到 1.0，只放大不回缩，同时缓慢转 30°
                            float ro = s * 0.31f * (float)(0.88 + 0.12 * Math.Min(1, progress));
                            float ri = s * 0.225f;
                            const int teeth = 8;
                            double rot = (-90 + 360.0 * 0.30 * progress) * Math.PI / 180;
                            PointF[] pts = new PointF[teeth * 2];
                            for (int i = 0; i < teeth * 2; i++)
                            {
                                double ang = rot + i * Math.PI / teeth;
                                float rr = (i % 2 == 0) ? ro : ri;
                                pts[i] = new PointF(cx + (float)Math.Cos(ang) * rr, cy + (float)Math.Sin(ang) * rr);
                            }
                            g.FillPolygon(brush, pts);
                        }
                        break;

                    case Kind.Lang:
                        {
                            g.DrawEllipse(pen, cx - s * 0.30f, cy - s * 0.30f, s * 0.60f, s * 0.60f);
                            g.DrawArc(pen, cx - s * 0.12f, cy - s * 0.30f, s * 0.24f, s * 0.60f, 90, 180);
                            g.DrawArc(pen, cx - s * 0.12f, cy - s * 0.30f, s * 0.24f, s * 0.60f, -90, 180);
                            g.DrawLine(pen, cx - s * 0.27f, cy, cx + s * 0.27f, cy);
                        }
                        break;

                    case Kind.Menu:
                        {
                            float w = s * 0.52f, x0 = cx - w / 2, gap = s * 0.17f;
                            for (int i = 0; i < 3; i++)
                            {
                                float len = (float)Math.Min(1, Math.Max(0, progress * 1.8 - i * 0.25));
                                if (len <= 0) continue;
                                g.DrawLine(pen, x0, cy + (i - 1) * gap, x0 + w * len, cy + (i - 1) * gap);
                            }
                        }
                        break;

                    case Kind.Check:
                        {
                            float x0 = cx - s * 0.24f, y0 = cy + s * 0.02f;
                            float x1 = cx - s * 0.06f, y1 = cy + s * 0.19f;
                            float x2 = cx + s * 0.26f, y2 = cy - s * 0.21f;
                            if (progress < 0.42)
                            {
                                double t = progress / 0.42;
                                g.DrawLine(pen, x0, y0, Anim.LerpF(x0, x1, t), Anim.LerpF(y0, y1, t));
                            }
                            else
                            {
                                g.DrawLine(pen, x0, y0, x1, y1);
                                double t = (progress - 0.42) / 0.58;
                                g.DrawLine(pen, x1, y1, Anim.LerpF(x1, x2, t), Anim.LerpF(y1, y2, t));
                            }
                        }
                        break;

                    case Kind.Close:
                        {
                            float k = s * 0.21f;
                            g.DrawLine(pen, cx - k, cy - k, cx + k, cy + k);
                            if (progress > 0.4)
                            {
                                double t = (progress - 0.4) / 0.6;
                                g.DrawLine(pen, cx + k, cy - k, Anim.LerpF(cx + k, cx - k, t), Anim.LerpF(cy - k, cy + k, t));
                            }
                        }
                        break;

                    case Kind.Spinner:
                        {
                            float rad = s * 0.28f;
                            double start = progress * Math.PI * 2;
                            for (int i = 0; i < 8; i++)
                            {
                                double ang = start + i * Math.PI / 4;
                                int alpha = Math.Max(0, 255 - i * 30);
                                if (alpha < 16) continue;
                                float px = cx + (float)Math.Cos(ang) * rad;
                                float py = cy + (float)Math.Sin(ang) * rad;
                                using (SolidBrush b = new SolidBrush(Color.FromArgb(alpha, color.R, color.G, color.B)))
                                    g.FillEllipse(b, px - s * 0.05f, py - s * 0.05f, s * 0.10f, s * 0.10f);
                            }
                        }
                        break;
                }
            }
            g.SmoothingMode = oldMode;
        }
    }

    /// <summary>开启双缓冲的面板：滑入动画每帧重绘时不会闪</summary>
    internal class DoubleBufferedPanel : Panel
    {
        public DoubleBufferedPanel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            UpdateStyles();
        }
    }

    /// <summary>
    /// 动画按钮：悬停/按下时底色在 120ms 内平滑过渡到目标色并停住（位移量为 0，不回弹）。
    /// 也支持只用图标（齿轮、地球）。
    /// </summary>
    internal class FlatBtn : Button
    {
        static readonly System.Windows.Forms.Timer clock = new System.Windows.Forms.Timer { Interval = 16 };
        static readonly List<FlatBtn> active = new List<FlatBtn>();

        const double HoverMs = 120, PressMs = 90;

        double hoverTarget, pressTarget, hoverStart, pressStart, hoverAt, pressAt;
        double hover, press;

        Color normal, hoverColor, pressColor, fore = Color.Black;
        Color border = Color.Transparent;
        bool hasNormal, hasHover, hasPress;
        int radius = 6;
        AnimIcon.Kind? iconKind;

        static FlatBtn()
        {
            clock.Tick += delegate
            {
                List<FlatBtn> list = new List<FlatBtn>(active);
                foreach (FlatBtn b in list)
                {
                    if (b.IsDisposed) { active.Remove(b); continue; }
                    b.Step();
                }
            };
        }

        public FlatBtn()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            UseVisualStyleBackColor = false;
            Cursor = Cursors.Hand;
            MouseEnter += delegate { AnimateTo(ref hover, ref hoverTarget, ref hoverStart, ref hoverAt, 1, HoverMs); };
            MouseLeave += delegate
            {
                AnimateTo(ref hover, ref hoverTarget, ref hoverStart, ref hoverAt, 0, HoverMs);
                AnimateTo(ref press, ref pressTarget, ref pressStart, ref pressAt, 0, PressMs);
            };
            MouseDown += delegate { AnimateTo(ref press, ref pressTarget, ref pressStart, ref pressAt, 1, PressMs); };
            MouseUp += delegate { AnimateTo(ref press, ref pressTarget, ref pressStart, ref pressAt, 0, PressMs); };
        }

        void AnimateTo(ref double cur, ref double target, ref double start, ref double at, double to, double ms)
        {
            if (target == to) return;
            start = cur;          // 从当前进度继续，中途改变方向也不会跳
            target = to;
            at = Environment.TickCount + ms;
            if (!active.Contains(this)) active.Add(this);
            if (!clock.Enabled) clock.Start();
        }

        void Step()
        {
            int now = Environment.TickCount;
            bool busy = StepOne(ref hover, hoverTarget, hoverStart, hoverAt, now, HoverMs);
            busy |= StepOne(ref press, pressTarget, pressStart, pressAt, now, PressMs);
            Invalidate();
            if (!busy) active.Remove(this);
        }

        static bool StepOne(ref double cur, double target, double start, double at, int now, double ms)
        {
            double left = at - now;
            if (left <= 0) { cur = target; return false; }
            double t = 1 - left / ms;
            cur = start + (target - start) * Anim.EaseOutCubic(t);
            return true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            // 先把整块区域刷成父容器的底色，自己负责所有像素（Button 自带的边框/底纹不会露出来）
            Color backdrop = BaseColor();
            using (SolidBrush bg = new SolidBrush(backdrop)) g.FillRectangle(bg, ClientRectangle);
            if (Parent != null) { }

            Color back = BaseColor();
            if (hasHover && hover > 0) back = Anim.LerpColor(back, hoverColor, hover);
            if (hasPress && press > 0) back = Anim.LerpColor(back, pressColor, press);

            Rectangle r = new Rectangle(0, 0, Width, Height);
            if (back.A > 0) Anim.Fill(g, r, radius, back);
            if (border.A > 0) Anim.Stroke(g, r, radius, border, 1f);

            if (iconKind.HasValue)
            {
                float s = Math.Min(Width, Height) * 0.72f;
                Rectangle ir = new Rectangle((int)((Width - s) / 2f), (int)((Height - s) / 2f), (int)s, (int)s);
                AnimIcon.Draw(g, iconKind.Value, ir, 1, fore);
            }
            else
            {
                Color fc = fore;
                if (!Enabled) fc = Anim.LerpColor(fore, backdrop, 0.55);
                TextRenderer.DrawText(g, Text, Font, r, fc,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }
        }

        /// <summary>外观底色：非透明就用自己设定的色，透明时取父容器颜色（避免黑边）</summary>
        Color BaseColor()
        {
            if (hasNormal && normal.A != 0) return normal;
            if (BackColor.A != 0) return BackColor;
            return ParentBack();
        }

        Color ParentBack()
        {
            try
            {
                if (Parent != null && Parent.BackColor.A != 0) return Parent.BackColor;
                if (Parent != null && Parent.Parent != null) return Parent.Parent.BackColor;
            }
            catch { }
            return Color.White;
        }

        public void SetColors(Color n, Color h, Color p, Color text)
        {
            normal = n; hoverColor = h; pressColor = p; fore = text;
            hasNormal = true; hasHover = true; hasPress = true;
            BackColor = n;
            Invalidate();
        }

        /// <summary>只给文字着色，底色沿用父容器的（用于图标按钮）</summary>
        public void SetTextColor(Color c) { fore = c; Invalidate(); }
        public void SetBorderColor(Color c) { border = c; Invalidate(); }
        public void SetIcon(AnimIcon.Kind k) { iconKind = k; Invalidate(); }

        public int Radius { get { return radius; } set { radius = value; Invalidate(); } }
    }

    public class MainForm : Form
    {
        readonly Color Accent = Color.FromArgb(0, 99, 177);
        readonly Color AccentHover = Color.FromArgb(0, 82, 150);
        readonly Color LightBg = Color.FromArgb(241, 245, 250);
        readonly string[] StepTitles = new string[] {
            "选择文件或文件夹",
            "快捷方式与格式",
            "软件名称与协议",
            "开发者信息",
            "高级选项",
            "打包安装程序" };

        readonly List<Label> stepLabels = new List<Label>();

        Panel nav, content, footer;
        FlatBtn btnNext, btnPrev, btnCancel;
        Label lblTitle;
        TableLayoutPanel stepList;

        int step = 0;
        bool building;

        // 第 1 步
        readonly List<SourceItem> sources = new List<SourceItem>();
        ListBox lstSources;
        Button btnAddFile, btnAddFolder, btnRemove, btnUp, btnDown, btnImport;
        LinkLabel lnkMainExe;
        SourceItem mainExeManual;

        // 第 2 步
        CheckBox chkDesktop, chkStartMenu;
        ComboBox cmbFormat;   // 输出格式：exe（Inno 安装程序）/ msi（Wi-Fi MSI 安装包）
        TextBox txtGroup;
        // (说明文字直接放在页面上，无需字段)

        // 第 3 步
        TextBox txtName, txtVersion, txtLicense;
        string iconPath = "";

        Label lblIconHint;

        // 第 4 步
        TextBox txtPublisher, txtEmail, txtCopyright, txtPublisherUrl, txtSupportUrl;

        // 第 5 步
        TextBox txtOutput, txtLog;
        Button btnBrowseOutput;
        ProgressBar progress;
        Button btnOpenOut;

        // 第 1 步的次要操作按钮（可空）——主题里的控件处理通过 FlatBtn 类型分支照顾
        Button btnGetEnv;      // 环境缺失时显示的“下载环境”按钮
        bool autoStarted;
        string builtSetup;
        FlatBtn hdrGear;
        FlatBtn hdrAbout;
        Label navCredit;
        PictureBox hdrLogo;
        AdvancedOptions adv = new AdvancedOptions();

        string appId;
        string appIdName;
        string appIdPublisher;

        public MainForm()
        {
            Text = Tr("title") + "  v" + About.Version;
            AutoScaleMode = AutoScaleMode.None;
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(990, 730);
            MinimumSize = new Size(900, 680);
            BackColor = Color.White;
            Icon = CreateAppIcon();
            KeyPreview = true;

            Settings = LoadSettings();
            // 把用户手动指定的编译器路径交给查找逻辑（空串表示自动查找）
            SetupBuilder.CustomIscc = Settings.IsccPath ?? "";
            SetupBuilder.CustomWixDll = Settings.WixDllPath ?? "";
            SetupBuilder.CustomDotnet = Settings.DotnetPath ?? "";
            CurrentLang = Settings.Language;
            ApplyThemeColors();

            BuildShell();
            // 页面名称必须与步骤编号严格一致（page0..page5），代码里都靠 "page"+编号 取页
            Panel p0 = NewPage(0, false); BuildPage0(p0);
            Panel p1 = NewPage(1, false); BuildPage1(p1);
            Panel p2 = NewPage(2, false); BuildPage2(p2);
            Panel p3 = NewPage(3, true); BuildPage3(p3);
            Panel p4 = NewPage(4, false); BuildPage5(p4);       // 第 5 步：高级选项（Inno 指令）
            Panel p5 = NewPage(5, true); BuildPageBuild(p5);    // 第 6 步：打包安装程序

            FormClosing += OnFormClosing;
            Resize += delegate { LayoutChrome(); };
            ApplyUiLanguage();
            ApplyTheme();
            RefreshMainLabel();
            RefreshIconPreview();
            ShowStep(0);
        }


        /// <summary>窗口/任务栏图标：从内嵌资源 app.ico 读取</summary>
        static Icon CreateAppIcon()
        {
            try
            {
                using (Stream st = typeof(MainForm).Assembly.GetManifestResourceStream("InnoPack.app.ico"))
                {
                    if (st != null) return new Icon(st, new Size(32, 32));
                }
            }
            catch { }
            return null;
        }

        /// <summary>顶部横幅左上角的小图标（从同一个资源读取 PNG）</summary>
        static Image CreateLogoImage(int size)
        {
            try
            {
                using (Stream st = typeof(MainForm).Assembly.GetManifestResourceStream("InnoPack.app.png"))
                {
                    if (st == null) return null;
                    using (Image src = Image.FromStream(st))
                    {
                        Bitmap b = new Bitmap(size, size);
                        using (Graphics g = Graphics.FromImage(b))
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.SmoothingMode = SmoothingMode.HighQuality;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.DrawImage(src, new Rectangle(0, 0, size, size));
                        }
                        return b;
                    }
                }
            }
            catch { return null; }
        }

        // ---------------------------------------------------- 骨架
        // 布局说明：所有尺寸都是 96dpi 基准值，创建后用 ApplyScale() 统一缩放一次；
        // 之后由 LayoutChrome() 按窗口大小手动摆放（不依赖 Dock 顺序，避免内容压住标题/按钮）。
        void BuildShell()
        {
            // 图二式布局：侧栏承载品牌与导航，内容区独立；不使用通栏标题栏。
            // 1) 侧栏
            nav = new Panel();
            nav.BackColor = Color.FromArgb(240, 245, 243);
            nav.Paint += delegate (object s, PaintEventArgs e)
            {
                e.Graphics.Clear(nav.BackColor);
                if (stepContentTop <= 0) return;
                // 选中高亮：低圆角浅块 + 左侧竖条（由 nav 自绘，子控件盖不住）
                int top = MarkerTop(markerCur);
                Rectangle block = new Rectangle(10, top + 4, Math.Max(0, nav.ClientSize.Width - 20), Math.Max(0, StepRowH - 8));
                Anim.Fill(e.Graphics, block, 8, navActiveBg);
                Rectangle bar = new Rectangle(0, top + 13, 3, Math.Max(4, StepRowH - 26));
                Anim.Fill(e.Graphics, bar, 1, T_Accent);
            };
            Controls.Add(nav);

            hdrLogo = new PictureBox();
            hdrLogo.SizeMode = PictureBoxSizeMode.Zoom;
            hdrLogo.BackColor = Color.Transparent;
            hdrLogo.Image = CreateLogoImage(30);
            hdrLogo.SetBounds(22, 26, 30, 30);
            nav.Controls.Add(hdrLogo);

            Label logo = new Label();
            logo.Text = About.AppNameEn;
            logo.AutoSize = true;
            logo.BackColor = Color.Transparent;
            logo.Font = new Font("Microsoft YaHei UI", 13F, FontStyle.Bold);
            logo.ForeColor = Color.FromArgb(28, 34, 33);
            logo.Location = new Point(62, 26);
            nav.Controls.Add(logo);
            hdrTitle = logo;

            Label ver = new Label();
            ver.Text = "v" + About.Version;
            ver.AutoSize = true;
            ver.BackColor = Color.Transparent;
            ver.Font = new Font("Microsoft YaHei UI", 8F);
            ver.ForeColor = Color.FromArgb(150, 158, 156);
            ver.Location = new Point(63, 50);
            nav.Controls.Add(ver);
            hdrVer = ver;

            stepList = new TableLayoutPanel();
            stepList.BackColor = Color.Transparent;
            stepList.Location = new Point(0, 0);
            stepList.ColumnCount = 1;
            stepList.RowCount = StepTitles.Length;
            stepList.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < StepTitles.Length; i++)
            {
                stepList.RowStyles.Add(new RowStyle(SizeType.Absolute, StepRowH));
                Label l = new Label();
                l.Text = (i + 1) + ".  " + StepTitles[i];
                l.Dock = DockStyle.Fill;
                l.BackColor = Color.Transparent;
                l.TextAlign = ContentAlignment.MiddleLeft;
                l.Padding = new Padding(24, 0, 6, 0);
                l.ForeColor = Color.FromArgb(126, 134, 132);
                stepList.Controls.Add(l, 0, i);
                stepLabels.Add(l);
            }
            nav.Controls.Add(stepList);

            navTip = new Label();
            navTip.Text = Tr("tip") + "\r\n" + Tr("tipbody");
            navTip.ForeColor = Color.FromArgb(156, 164, 162);
            navTip.Font = new Font("Microsoft YaHei UI", 8.5F);
            navTip.BackColor = Color.Transparent;
            navTip.Padding = new Padding(22, 0, 12, 8);
            nav.Controls.Add(navTip);

            // 侧栏底部：关于 / 语言 / 设置
            hdrAbout = new FlatBtn();
            hdrAbout.Text = Loc("关于", "About", "情報");
            hdrAbout.Font = new Font(Font.FontFamily, 9F);
            hdrAbout.Size = new Size(60, 30);
            hdrAbout.Radius = 6;
            hdrAbout.Click += delegate { ShowAbout(); };
            nav.Controls.Add(hdrAbout);

            hdrGear = new FlatBtn();
            hdrGear.Size = new Size(38, 30);
            hdrGear.Radius = 6;
            hdrGear.SetIcon(AnimIcon.Kind.Gear);
            hdrGear.Click += delegate { ShowSettings(); };
            nav.Controls.Add(hdrGear);

            // 左下角版权署名
            navCredit = new Label();
            navCredit.Text = "\u00a9zcagz";
            navCredit.Font = new Font(Font.FontFamily, 8F);
            navCredit.ForeColor = T_Sub;
            navCredit.BackColor = Color.Transparent;
            navCredit.AutoSize = false;
            nav.Controls.Add(navCredit);

            // 2) 内容区：标题在上，页面填满剩余空间
            content = new Panel();
            content.BackColor = Color.White;
            Controls.Add(content);

            lblTitle = new Label();
            lblTitle.Font = new Font("Microsoft YaHei UI", 15F, FontStyle.Bold);
            lblTitle.ForeColor = Color.FromArgb(24, 29, 28);
            lblTitle.TextAlign = ContentAlignment.MiddleLeft;
            lblTitle.BackColor = Color.Transparent;
            content.Controls.Add(lblTitle);

            content.Resize += delegate
            {
                if (lblTitle != null) lblTitle.Width = content.ClientSize.Width;
                if (pageHost != null) pageHost.SetBounds(0, 64, content.ClientSize.Width, Math.Max(0, content.ClientSize.Height - 64));
            };
            pageHost = new Panel();
            pageHost.BackColor = Color.White;
            pageHost.Location = new Point(0, 64);
            content.Controls.Add(pageHost);

            // 3) 底部按钮栏
            footer = new Panel();
            footer.BackColor = Color.White;
            footer.Paint += delegate (object s, PaintEventArgs e)
            {
                e.Graphics.Clear(footer.BackColor);
                using (Pen p = new Pen(T_Border)) e.Graphics.DrawLine(p, 0, 0, footer.Width, 0);
            };
            Controls.Add(footer);

            btnCancel = FlatButton(Tr("cancel"), Color.White, Color.FromArgb(40, 48, 58), delegate { Close(); });
            btnCancel.Size = new Size(88, 34);
            btnCancel.Radius = 8;
            footer.Controls.Add(btnCancel);

            btnPrev = FlatButton(Tr("prev"), Color.White, Color.FromArgb(40, 48, 58), delegate { Prev(); });
            btnPrev.Size = new Size(108, 34);
            btnPrev.Radius = 8;
            footer.Controls.Add(btnPrev);

            btnNext = FlatButton(Tr("next"), Accent, Color.White, delegate { Next(); });
            btnNext.Size = new Size(120, 34);
            btnNext.Radius = 8;
            footer.Controls.Add(btnNext);

            Resize += delegate { LayoutChrome(); };
        }

        const int StepRowH = 44;
        const int NavTop = 96;
        Label hdrTitle, hdrVer;
        Color navActiveBg = Color.White;
        Label navTip;
        Panel pageHost;

        /// <summary>按窗口大小摆放横幅/导航/内容/页脚，以及内容区里的标题与当前页</summary>
        void LayoutChrome()
        {
            if (footer == null || nav == null || content == null) return;
            int W = ClientSize.Width, H = ClientSize.Height;

            // 面板开着时窗口被拉伸：同步更新遮罩层与面板尺寸，避免模糊背景错位
            if (slideLayer != null && slideLayer.Visible)
            {
                slideLayer.SetBounds(0, 0, Math.Max(1, W), Math.Max(1, H));
                int spw = Math.Max(320, Math.Min(W - 40, slidePanelWidth));
                slidePanel.SetBounds(W - (int)Math.Round(spw * slideP), 0, spw, Math.Max(1, H));
                if (slideTarget >= 1 && (slideTimer == null || !slideTimer.Enabled))
                {
                    GrabMainSnapshot();      // 窗口变大后重新抓一张快照
                    slideLayer.Invalidate(true);
                }
            }

            const int NavW = 250, FooterH = 64;
            int bodyH = Math.Max(0, H - FooterH);

            nav.SetBounds(0, 0, NavW, bodyH);
            content.SetBounds(NavW, 0, Math.Max(0, W - NavW), bodyH);
            footer.SetBounds(0, bodyH, W, FooterH);

            // 侧栏底部：关于（左） + 设置齿轮（右），下面一行版权署名
            int btnY = Math.Max(0, bodyH - 62);
            if (hdrAbout != null) hdrAbout.SetBounds(22, btnY, 60, 30);
            if (hdrGear != null) hdrGear.SetBounds(NavW - 22 - 38, btnY, 38, 30);
            if (navCredit != null) navCredit.SetBounds(22, btnY + 34, NavW - 44, 18);

            stepList.Padding = new Padding(0);
            stepList.SetBounds(0, NavTop, NavW, StepRowH * StepTitles.Length);
            stepContentTop = NavTop;
            navTip.SetBounds(0, NavTop + StepRowH * StepTitles.Length + 18, NavW, Math.Max(0, bodyH - (NavTop + StepRowH * StepTitles.Length + 18) - 60));

            stepList.BringToFront();
            navTip.BringToFront();
            nav.Invalidate();

            const int padH = 40, padTop = 34, padBottom = 8;
            lblTitle.SetBounds(padH, padTop, Math.Max(0, content.ClientSize.Width - padH * 2), 44);
            int contentTop = padTop + 52;
            if (pageHost != null) pageHost.SetBounds(0, contentTop, content.ClientSize.Width, Math.Max(0, content.ClientSize.Height - contentTop - padBottom));
            for (int i = 0; i < 6; i++)
            {
                Control c = pageHost.Controls["page" + i];
                if (c == null) continue;
                c.SetBounds(padH, 0, Math.Max(0, pageHost.ClientSize.Width - padH * 2), pageHost.ClientSize.Height);
                if (c.Visible)
                {
                    c.SetBounds(padH, 0, Math.Max(0, pageHost.ClientSize.Width - padH * 2), pageHost.ClientSize.Height);
                    LayoutPageContent(i, c);
                }
            }
            LayoutFooter();
        }

        /// <summary>直接按当前页尺寸摆放页面内的控件（等同于各页的 Resize 处理）</summary>
        void LayoutPageContent(int index, Control c)
        {
            int W = c.ClientSize.Width, H = c.ClientSize.Height;
            if (index == 0)
            {
                LayoutPage0((Panel)c);
                return;
            }
            if (index == 1) LayoutPage1(W);
            else if (index == 2) LayoutPage2(W, H);
            else if (index == 3) LayoutPage3(W);
            else if (index == 4) LayoutPage5(W, H);
            else if (index == 5) LayoutPageBuild(W, H);
        }

        /// <summary>窗口内容的缩放因子（按系统 DPI，最小 1.0）</summary>
        float layoutScale = 1f;

        void ApplyScale()
        {
            using (Graphics g = CreateGraphics())
            {
                layoutScale = Math.Max(1f, g.DpiX / 96f);
            }
            if (layoutScale > 1.01f) Scale(new SizeF(layoutScale, layoutScale));
        }

        FlatBtn FlatButton(string text, Color back, Color fore, EventHandler onClick)
        {
            FlatBtn b = new FlatBtn();
            b.Text = text;
            b.Font = Font;
            b.Size = new Size(96, 32);
            b.BackColor = back;
            b.ForeColor = fore;
            b.Radius = 6;
            b.SetColors(back, Anim.LerpColor(back, Color.Black, 0.10), Anim.LerpColor(back, Color.Black, 0.18), fore);
            b.Click += onClick;
            return b;
        }

        /// <summary>次要按钮：白底 + 细边框，悬停时底色平滑变深</summary>
        FlatBtn NewBtn(string text)
        {
            FlatBtn b = new FlatBtn();
            b.Text = text;
            b.Font = Font;
            b.Size = new Size(120, 32);
            b.Radius = 6;
            b.BackColor = T_InputBg;
            b.ForeColor = T_Text;
            b.SetColors(T_InputBg, Blend(T_InputBg, T_Text, 0.06), Blend(T_InputBg, T_Text, 0.12), T_Text);
            b.SetBorderColor(T_Border);
            return b;
        }

        void LayoutFooter()
        {
            if (btnNext == null || btnPrev == null || btnCancel == null) return;
            int y = (footer.Height - btnNext.Height) / 2;
            int right = footer.Width - 20;
            btnNext.Location = new Point(right - btnNext.Width, y);
            btnPrev.Location = new Point(btnNext.Left - 10 - btnPrev.Width, y);
            btnCancel.Location = new Point(btnPrev.Left - 10 - btnCancel.Width, y);
        }

        Panel NewPage(int index, bool scroll)
        {
            Panel p = new Panel();
            p.Name = "page" + index;
            p.Visible = index == 0;
            p.AutoScroll = scroll;
            pageHost.Controls.Add(p);
            p.BringToFront();
            return p;
        }

        void ShowStep(int s)
        {
            if (building) return;
            if (s > step && !ValidateStep(step)) return;
            if (s == 5) { PrepareOutputStep(); CheckEnvOnBuildPage(); }
            step = s;
            for (int i = 0; i < 6; i++) pageHost.Controls["page" + i].Visible = (i == s);
            lblTitle.Text = StepTitle(s);
            btnPrev.Enabled = s > 0;
            btnNext.Text = s == 5 ? Tr("buildagain") : Tr("next");
            btnNext.Visible = s != 5 || !autoStarted;
            btnCancel.Enabled = true;
            for (int i = 0; i < stepLabels.Count; i++)
            {
                Label l = stepLabels[i];
                if (i == s) { l.ForeColor = T_Accent; l.Font = new Font(Font.FontFamily, 9.5F, FontStyle.Bold); }
                else if (i < s) { l.ForeColor = Color.FromArgb(62, 142, 96); l.Font = new Font(Font.FontFamily, 9F, FontStyle.Regular); }
                else { l.ForeColor = Color.FromArgb(138, 145, 155); l.Font = new Font(Font.FontFamily, 9F, FontStyle.Regular); }
            }
            MoveStepMarker(s);
            if (s == 5 && !autoStarted)
            {
                autoStarted = true;
                btnNext.Visible = true;
                BeginInvoke((MethodInvoker)delegate { StartBuild(); });
            }
            LayoutChrome();
            LayoutFooter();
            if (IsHandleCreated) BeginInvoke((MethodInvoker)delegate { LayoutChrome(); LayoutFooter(); });
        }

        void Next()
        {
            if (step == 5) { StartBuild(); return; }
            ShowStep(step + 1);
        }

        void Prev() { if (step > 0 && !building) ShowStep(step - 1); }

        /// <summary>调试接口：强制切到指定步骤（跳过校验）</summary>
        internal void GoStepPublic(int i)
        {
            building = false;
            // 先退回第 0 步，让 state 归零；再直接设置目标步骤，完全绕过 ValidateStep
            step = 0;
            if (i == 5) { try { PrepareOutputStep(); CheckEnvOnBuildPage(); } catch { } }
            step = i;
            for (int k = 0; k < 6; k++)
            {
                Control pg = pageHost.Controls["page" + k];
                if (pg != null) pg.Visible = (k == i);
            }
            lblTitle.Text = StepTitle(i);
            MoveStepMarker(i);
            btnPrev.Enabled = i > 0;
            btnNext.Text = i == 5 ? Tr("buildagain") : Tr("next");
            btnNext.Visible = true;
            btnCancel.Enabled = true;
            for (int k = 0; k < stepLabels.Count; k++)
            {
                Label l = stepLabels[k];
                if (k == i) { l.ForeColor = T_Accent; l.Font = new Font(Font.FontFamily, 9.5F, FontStyle.Bold); }
                else if (k < i) { l.ForeColor = Color.FromArgb(62, 142, 96); l.Font = new Font(Font.FontFamily, 9F, FontStyle.Regular); }
                else { l.ForeColor = Color.FromArgb(138, 145, 155); l.Font = new Font(Font.FontFamily, 9F, FontStyle.Regular); }
            }
            LayoutChrome();
            LayoutFooter();
        }

        /// <summary>调试接口：重新套用主题</summary>
        internal void ApplyThemePublic() { ApplyTheme(); }

        /// <summary>调试接口：切换明暗主题</summary>
        internal void SetThemePublic(string t) { Settings.Theme = t; ApplyTheme(); }

        internal void OpenSettingsPublic() { ShowSettings(); }

        /// <summary>调试用：只把滑入面板本身画出来，绕过主窗体合成</summary>
        internal void RenderPanelOnly(Bitmap b)
        {
            if (slidePanel == null || slidePanel.Width <= 0) return;
            using (Graphics g = Graphics.FromImage(b)) g.Clear(slidePanel.BackColor);
            using (Bitmap pb = new Bitmap(slidePanel.Width, slidePanel.Height))
            {
                slidePanel.DrawToBitmap(pb, new Rectangle(0, 0, slidePanel.Width, slidePanel.Height));
                using (Graphics g = Graphics.FromImage(b)) g.DrawImage(pb, 0, 0);
            }
        }

        internal Size PanelSize() { return slidePanel == null ? Size.Empty : slidePanel.Size; }

        /// <summary>调试用：把滑入进度强行设到某个值，用于检查中途帧（模糊/位移）</summary>
        internal void ForceSlideProgress(double p)
        {
            if (slidePanel == null || slideLayer == null) return;
            slideP = p;
            slideTarget = 1;
            int W = ClientSize.Width, H = ClientSize.Height;
            int pw = Math.Max(320, Math.Min(W - 40, slidePanelWidth));
            slidePanel.SetBounds(W - (int)Math.Round(pw * p), 0, pw, H);
            slideLayer.Invalidate(true);
        }

        /// <summary>调试用：按真实叠放顺序把窗体画进位图（DrawToBitmap 会漏掉动态添加的层）</summary>
        internal void RenderFormPublic(Bitmap b)
        {
            using (Graphics g = Graphics.FromImage(b))
            {
                g.Clear(BackColor);
                for (int i = Controls.Count - 1; i >= 0; i--)
                {
                    Control c = Controls[i];
                    if (!c.Visible || c.Width <= 0 || c.Height <= 0) continue;
                    g.TranslateTransform(c.Left, c.Top);
                    RenderControl(g, c);
                    g.ResetTransform();
                }
            }
        }

        void RenderControl(Graphics g, Control c)
        {
            if (c == slideLayer)
            {
                // 滑入层是自绘的，DirectDrawToBitmap 抓不到，这里手动走一遍它的真实绘制
                using (Bitmap b2 = new Bitmap(Math.Max(1, c.Width), Math.Max(1, c.Height)))
                {
                    using (Graphics g2 = Graphics.FromImage(b2))
                    {
                        using (PaintEventArgs pe = new PaintEventArgs(g2, new Rectangle(0, 0, c.Width, c.Height)))
                            SlideLayerPaint(c, pe);
                        // 再把面板内容叠上去
                        if (slidePanel != null && slidePanel.Visible)
                        {
                            g2.TranslateTransform(slidePanel.Left, slidePanel.Top);
                            using (Bitmap pb = new Bitmap(Math.Max(1, slidePanel.Width), Math.Max(1, slidePanel.Height)))
                            {
                                slidePanel.DrawToBitmap(pb, new Rectangle(0, 0, slidePanel.Width, slidePanel.Height));
                                g2.DrawImage(pb, 0, 0);
                            }
                            g2.ResetTransform();
                        }
                    }
                    g.DrawImage(b2, 0, 0);
                }
                return;
            }
            try
            {
                using (Bitmap bmp = new Bitmap(Math.Max(1, c.Width), Math.Max(1, c.Height)))
                {
                    c.DrawToBitmap(bmp, new Rectangle(0, 0, c.Width, c.Height));
                    g.DrawImage(bmp, 0, 0);
                }
            }
            catch { }
        }
        internal void OpenAboutPublic() { ShowAbout(); }
        internal void ClosePanelPublic() { CloseSlidePanel(); }
        /// <summary>调试用：滑入动画是否已完全结束</summary>
        internal bool SlideDonePublic { get { return slideOpen && slideP >= 0.999 && (slideTimer == null || !slideTimer.Enabled); } }
        /// <summary>调试用：滑入/滑出动画是否正在进行</summary>
        internal bool SlideBusyPublic { get { return SlideBusy; } }
        // ==================================================================== 窗内滑入面板（设置 / 关于）
        //
        // 效果分三层同时推进：
        //   1) 主界面被「挤压」：整块内容缩小一点并略微向左前移动（窗口本身尺寸不变）
        //   2) 主界面随进度做运动模糊，模糊强度跟着滑动速度走 —— 滑动快时糊，停住时锐利
        //   3) 右侧面板用单调缓动滑入，全程不回弹
        //
        // 实现要点：主界面整体画进一张离屏位图，每帧按进度把它模糊后贴回，
        // 子控件在动画期间隐藏（只画快照），动画结束再恢复，避免每帧重排几百个控件。

        Panel slideLayer;          // 承载遮罩 + 面板，盖在最上层
        Panel slidePanel;          // 实际滑入的面板内容
        bool slideOpen;
        double slideP;             // 0 = 完全关闭，1 = 完全打开
        double slideTarget;        // 本次动画终点（0 或 1）
        double slideFrom;          // 本次动画起点（中途打断时取当时的 slideP）
        int slideAt;
        const int SlideMs = 420;
        System.Windows.Forms.Timer slideTimer;
        Bitmap mainSnapshot;       // 主界面快照（动画开始时抓一次）
        bool slideBlurEnabled = true;

        /// <summary>面板是否处于打开/动画中</summary>
        bool SlideBusy { get { return slideOpen || (slideTimer != null && slideTimer.Enabled); } }

        void EnsureSlideLayer()
        {
            if (slideLayer != null) return;
            // 必须用开双缓冲的自绘面板：普通 Panel 每帧先刷底色再画内容，会闪
            slideLayer = new DoubleBufferedPanel();
            slideLayer.BackColor = T_Overlay;
            slideLayer.Visible = false;
            slideLayer.Paint += SlideLayerPaint;
            Controls.Add(slideLayer);

            slidePanel = new DoubleBufferedPanel();
            slidePanel.BackColor = T_Bg;
            slidePanel.Paint += SlidePanelPaint;
            slideLayer.Controls.Add(slidePanel);

            if (slideTimer == null)
            {
                slideTimer = new System.Windows.Forms.Timer();
                slideTimer.Interval = 15;
                slideTimer.Tick += delegate { SlideTick(); };
            }
        }

        /// <summary>从右侧滑入一个面板</summary>
        void OpenSlidePanel(Panel page, int width)
        {
            EnsureSlideLayer();
            foreach (Control c in slidePanel.Controls) c.Dispose();
            slidePanel.Controls.Clear();
            page.Dock = DockStyle.Fill;
            slidePanel.Controls.Add(page);

            // 滑入层必须铺满整个客户区，否则面板没有可用空间
            slideLayer.SetBounds(0, 0, Math.Max(1, ClientSize.Width), Math.Max(1, ClientSize.Height));
            int pw0 = Math.Max(320, Math.Min(ClientSize.Width - 40, width));
            slidePanel.SetBounds(ClientSize.Width, 0, pw0, Math.Max(1, ClientSize.Height));

            slideLayer.Visible = true;
            slideLayer.BringToFront();
            slideOpen = true;
            slideP = 0;
            slideFrom = 0;
            slideTarget = 1;
            slideAt = Environment.TickCount;

            GrabMainSnapshot();
            SetMainVisible(false);          // 动画期间只显示快照
            slideLayer.Visible = true;

            if (!slideTimer.Enabled) slideTimer.Start();
            SlideTick();
        }

        void CloseSlidePanel()
        {
            if (!slideOpen) return;
            if (slideTarget <= 0) return;      // 已经在关了，别重复触发
            slideFrom = slideP;                // 从当前位置往回走
            slideTarget = 0;
            slideAt = Environment.TickCount;
            if (!slideTimer.Enabled) slideTimer.Start();
        }

        /// <summary>
        /// 统一的进度推进：slideP 永远在 [0,1] 之间，slideTarget 决定往哪边走。
        /// 打开时 0→1，关闭时 1→0，两者共用同一个时间轴，所以不会出现「关的时候又开一次」。
        /// </summary>
        void SlideTick()
        {
            if (slideLayer == null) return;

            double left = (slideAt + SlideMs) - Environment.TickCount;
            bool done = left <= 0;
            double t = done ? 1 : 1 - left / (double)SlideMs;
            double e = SlideOutCurve(t);

            // 从动画起点插值到目标值：slideFrom → slideTarget
            slideP = done ? slideTarget : slideFrom + (slideTarget - slideFrom) * e;

            // 面板位置：slideP=0 完全移出右侧，slideP=1 完全就位
            int W = ClientSize.Width, H = ClientSize.Height;
            int pw = Math.Max(320, Math.Min(W - 40, slidePanelWidth));
            int px = W - (int)Math.Round(pw * slideP);
            if (slidePanel.Bounds != new Rectangle(px, 0, pw, H)) slidePanel.SetBounds(px, 0, pw, H);

            slideLayer.Invalidate(true);

            if (!done) return;

            slideTimer.Stop();
            if (slideTarget <= 0)
            {
                // 关闭完成：彻底复位
                slideOpen = false;
                slideP = 0;
                slideLayer.Visible = false;
                foreach (Control c in slidePanel.Controls) c.Dispose();
                slidePanel.Controls.Clear();
                if (mainSnapshot != null) { mainSnapshot.Dispose(); mainSnapshot = null; }
                SetMainVisible(true);
            }
            else
            {
                // 打开完成：面板就位，主界面恢复可交互（但快照仍然保留用于模糊背景）
                slideP = 1;
                SetMainVisible(true);
            }
        }

        /// <summary>滑入曲线：起步略缓、中段快、尾部极慢收住；全程单调递增，绝不越过 1</summary>
        static double SlideOutCurve(double t)
        {
            if (t <= 0) return 0;
            if (t >= 1) return 1;
            return 1 - Math.Pow(1 - t, 3.2);
        }

        int slidePanelWidth = 520;

        /// <summary>抓一张主界面快照（不含滑入层）</summary>
        void GrabMainSnapshot()
        {
            int W = Math.Max(1, ClientSize.Width), H = Math.Max(1, ClientSize.Height);
            if (mainSnapshot != null && mainSnapshot.Width == W && mainSnapshot.Height == H) return;

            // 面板打开期间主控件是被隐藏的，抓图前临时恢复，抓完再隐藏
            List<Control> hidden = new List<Control>();
            foreach (Control c in Controls)
            {
                if (c == slideLayer) continue;
                if (!c.Visible && c.Width > 0 && c.Height > 0) { hidden.Add(c); }
            }
            foreach (Control c in hidden) c.Visible = true;

            Bitmap bmp = new Bitmap(W, H);
            try
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.Clear(BackColor);
                    foreach (Control c in Controls)
                    {
                        if (c == slideLayer) continue;
                        if (!c.Visible || c.Width <= 0 || c.Height <= 0) continue;
                        Bitmap part = null;
                        try
                        {
                            part = new Bitmap(c.Width, c.Height);
                            c.DrawToBitmap(part, new Rectangle(0, 0, c.Width, c.Height));
                            g.DrawImage(part, c.Bounds);
                        }
                        catch { }
                        finally { if (part != null) part.Dispose(); }
                    }
                }
            }
            finally
            {
                foreach (Control c in hidden) c.Visible = false;
            }

            if (mainSnapshot != null) mainSnapshot.Dispose();
            mainSnapshot = bmp;
        }

        void SetMainVisible(bool vis)
        {
            foreach (Control c in Controls)
            {
                if (c == slideLayer) continue;
                if (vis) c.Visible = true;
                else c.Visible = false;
            }
        }

        /// <summary>滑入层：画主界面快照（按进度缩放 + 模糊）+ 遮罩 + 面板阴影</summary>
        void SlideLayerPaint(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            int W = slideLayer.ClientSize.Width, H = slideLayer.ClientSize.Height;
            if (W <= 0 || H <= 0) return;
            // 用窗体底色打底（不能用遮罩色，否则缩放后四周会露出黑边）
            using (SolidBrush bg = new SolidBrush(BackColor)) g.FillRectangle(bg, 0, 0, W, H);

            // 1) 主界面：随进度整体缩小一点点并往左上退，营造被挤开的感觉
            if (mainSnapshot != null)
            {
                double p = Anim.EaseOutCubic(slideP);
                double sc = 1 - 0.030 * p;                 // 最多缩到 97%，轻微后移即可
                int dw = (int)Math.Round(mainSnapshot.Width * sc);
                int dh = (int)Math.Round(mainSnapshot.Height * sc);
                int dx = (int)Math.Round((W - dw) * 0.5 - 18 * p);   // 略向左让位
                int dy = (int)Math.Round((H - dh) * 0.5);

                // 背景模糊：随面板打开程度单调增强，完全打开时达到最大值并保持。
                // 用 sqrt 让前段涨得快、后段平滑收在高值，观感上更像景深而不是匀速加深。
                double blur = slideBlurEnabled ? 0.85 * Math.Sqrt(Math.Max(0, slideP)) : 0;

                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                Anim.DrawBlurred(g, mainSnapshot, new Rectangle(dx, dy, dw, dh), blur);
            }

            // 2) 遮罩：越打开越深
            int alpha = (int)Math.Round(110 * Anim.EaseOutCubic(slideP));
            if (IsOled) alpha = (int)Math.Round(alpha * 0.75);
            if (alpha > 0)
            {
                using (SolidBrush b = new SolidBrush(Color.FromArgb(alpha, slideLayer.BackColor))) g.FillRectangle(b, 0, 0, W, H);
            }

            // 3) 面板左侧一道柔和阴影，让它看起来浮在内容之上
            if (slidePanel != null && slidePanel.Left > 0)
            {
                int shW = 18;
                Rectangle sr = new Rectangle(slidePanel.Left - shW, 0, shW, H);
                using (LinearGradientBrush lg = new LinearGradientBrush(sr, Color.FromArgb(0, 0, 0, 0), Color.FromArgb(70, 0, 0, 0), LinearGradientMode.Horizontal))
                    g.FillRectangle(lg, sr);
            }
        }

        void SlidePanelPaint(object sender, PaintEventArgs e)
        {
            e.Graphics.Clear(slidePanel.BackColor);
            // 左侧一条 1px 分隔线
            using (Pen p = new Pen(T_Border)) e.Graphics.DrawLine(p, 0, 0, 0, slidePanel.Height);
        }

        // ---------------------------------------------------- 步骤高亮块动画
        // 高亮块由 nav 自己绘制，子控件不可能遮住它；
        // 位置在「旧行 → 新行」之间做单调插值：先快后慢、到点即停，绝不越过后退回。
        int markerFrom = -1, markerTo = 0, markerAt;
        const int MarkerMs = 260;
        System.Windows.Forms.Timer markerTimer;
        double markerCur = 0;
        int stepContentTop = 0;      // 步骤列表在 nav 里的起始 y

        int MarkerTop(double row)
        {
            return stepContentTop + (int)Math.Round(row * StepRowH);
        }

        /// <summary>按当前步骤移动高亮块（带竖直滑动过渡）</summary>
        void MoveStepMarker(int index)
        {
            if (nav == null || stepList == null) return;

            if (markerFrom < 0)
            {
                // 首次出现：直接到位，不做滑动
                markerFrom = markerTo = index;
                markerCur = index;
                nav.Invalidate();
                return;
            }
            if (index == markerTo && (markerTimer == null || !markerTimer.Enabled)) return;

            markerFrom = (int)Math.Round(markerCur);   // 从当前显示行接着走，中途换方向也不跳
            markerTo = index;
            markerAt = Environment.TickCount;

            if (markerTimer == null)
            {
                markerTimer = new System.Windows.Forms.Timer();
                markerTimer.Interval = 16;
                markerTimer.Tick += delegate { StepMarkerTick(); };
            }
            if (!markerTimer.Enabled) markerTimer.Start();
            StepMarkerTick();
        }

        void StepMarkerTick()
        {
            if (nav == null) return;
            double t = Math.Min(1.0, (Environment.TickCount - markerAt) / (double)MarkerMs);
            markerCur = markerFrom + (markerTo - markerFrom) * Anim.EaseOutCubic(t);
            if (t >= 1)
            {
                markerCur = markerTo;
                if (markerTimer != null) markerTimer.Stop();
            }
            nav.Invalidate();
        }

        Label Label(Control parent, string text, int x, int y, int w, int h)
        {
            Label l = new Label();
            l.Text = text;
            l.Location = new Point(x, y);
            l.Size = new Size(w, h);
            l.AutoSize = false;
            parent.Controls.Add(l);
            return l;
        }

        TextBox TextBox(Control parent, int x, int y, int w, string placeholder)
        {
            TextBox t = new TextBox();
            t.Location = new Point(x, y);
            t.Width = w;
            if (!string.IsNullOrEmpty(placeholder))
            {
                t.ForeColor = T_Sub;
                t.Text = placeholder;
                t.Tag = placeholder;
                t.GotFocus += delegate
                {
                    if (t.Text == (string)t.Tag) { t.Text = ""; t.ForeColor = T_Text; }
                };
                t.LostFocus += delegate
                {
                    if (t.Text.Length == 0) { t.Text = (string)t.Tag; t.ForeColor = T_Sub; }
                };
            }
            parent.Controls.Add(t);
            return t;
        }

        string Val(TextBox t)
        {
            if (t == null) return "";
            if (t.Tag != null && (string)t.Tag == t.Text) return "";
            return t.Text.Trim();
        }


        // ---------------------------------------------------- 第 6 步：高级选项（Inno Setup 指令）
        readonly List<Label> page5Labels = new List<Label>();
        TextBox txtAdvDir, txtAdvCompression, txtAdvArch, txtAdvPriv, txtAdvWizard, txtAdvOutput;
        ComboBox cmbAdvSolid, cmbAdvAssoc, cmbAdvClose;
        CheckBox chkLangZh, chkLangEn, chkLangJa;
        TextBox txtExtraSetup, txtExtraFiles, txtExtraIcons, txtExtraRun, txtExtraRegistry, txtExtraCode;

        static readonly string[][] ADV_COMBOS = new string[][] {
            new string[] { "", "SolidCompression", "yes", "no" },
            new string[] { "", "ChangesAssociations", "yes", "no" },
            new string[] { "", "CloseApplications", "yes", "no", "force" }
        };

        TextBox AdvRow(Panel p, Control parent, string caption, string placeholder, ref int y, int height)
        {
            Label l = new Label();
            l.Text = caption;
            l.Size = new Size(290, 20);
            l.ForeColor = T_Sub;
            l.Location = new Point(0, y);
            parent.Controls.Add(l);
            page5Labels.Add(l);
            TextBox t = new TextBox();
            t.SetBounds(0, y + 20, 320, 23);
            t.Multiline = height > 30;
            t.ScrollBars = height > 30 ? ScrollBars.Vertical : ScrollBars.None;
            t.Height = height;
            t.AcceptsReturn = height > 30;
            if (!string.IsNullOrEmpty(placeholder) && height <= 30) { t.Text = placeholder; t.ForeColor = T_Sub; t.Tag = placeholder; }
            parent.Controls.Add(t);
            y += height + 30;
            return t;
        }

        void BuildPage5(Panel p)
        {
            Label hint = Hint(p, Tr("advhint"));
            hint.Name = "advHint";
            page5Labels.Add(hint);

            TableLayoutPanel grid = new TableLayoutPanel();
            grid.ColumnCount = 2;
            grid.RowCount = 1;
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            p.Controls.Add(grid);

            Panel col1 = new Panel(); col1.BackColor = Color.Transparent;
            Panel col2 = new Panel(); col2.BackColor = Color.Transparent;
            grid.Controls.Add(col1, 0, 0);
            grid.Controls.Add(col2, 1, 0);

            int y = 0;
            y = 0;
            Label l = new Label(); l.Text = "DefaultDirName"; l.Size = new Size(290, 20); l.ForeColor = T_Sub; l.Location = new Point(0, y); col1.Controls.Add(l); page5Labels.Add(l);
            txtAdvDir = new TextBox(); txtAdvDir.SetBounds(0, y + 20, 320, 23); col1.Controls.Add(txtAdvDir); y += 50;
            l = new Label(); l.Text = "Compression"; l.Size = new Size(290, 20); l.ForeColor = T_Sub; l.Location = new Point(0, y); col1.Controls.Add(l); page5Labels.Add(l);
            txtAdvCompression = new TextBox(); txtAdvCompression.SetBounds(0, y + 20, 320, 23); col1.Controls.Add(txtAdvCompression); y += 50;
            l = new Label(); l.Text = "ArchitecturesAllowed / InstallIn64BitMode"; l.Size = new Size(320, 20); l.ForeColor = T_Sub; l.Location = new Point(0, y); col1.Controls.Add(l); page5Labels.Add(l);
            txtAdvArch = new TextBox(); txtAdvArch.SetBounds(0, y + 20, 320, 23); col1.Controls.Add(txtAdvArch); y += 50;
            l = new Label(); l.Text = "PrivilegesRequired"; l.Size = new Size(290, 20); l.ForeColor = T_Sub; l.Location = new Point(0, y); col1.Controls.Add(l); page5Labels.Add(l);
            txtAdvPriv = new TextBox(); txtAdvPriv.SetBounds(0, y + 20, 320, 23); col1.Controls.Add(txtAdvPriv); y += 50;
            l = new Label(); l.Text = "WizardStyle (modern / classic)"; l.Size = new Size(290, 20); l.ForeColor = T_Sub; l.Location = new Point(0, y); col1.Controls.Add(l); page5Labels.Add(l);
            txtAdvWizard = new TextBox(); txtAdvWizard.SetBounds(0, y + 20, 320, 23); col1.Controls.Add(txtAdvWizard); y += 50;
            l = new Label(); l.Text = "OutputBaseFilename"; l.Size = new Size(290, 20); l.ForeColor = T_Sub; l.Location = new Point(0, y); col1.Controls.Add(l); page5Labels.Add(l);
            txtAdvOutput = new TextBox(); txtAdvOutput.SetBounds(0, y + 20, 320, 23); col1.Controls.Add(txtAdvOutput); y += 50;

            int y2 = 0;
            cmbAdvSolid = AddCombo(col2, ref y2, "SolidCompression", new string[] { "", "yes", "no" });
            cmbAdvAssoc = AddCombo(col2, ref y2, "ChangesAssociations", new string[] { "", "yes", "no" });
            cmbAdvClose = AddCombo(col2, ref y2, "CloseApplications", new string[] { "", "yes", "no", "force" });

            l = new Label(); l.Text = Tr("advlang"); l.Size = new Size(320, 20); l.ForeColor = T_Sub; l.Location = new Point(0, y2); col2.Controls.Add(l); page5Labels.Add(l);
            y2 += 24;
            chkLangZh = new CheckBox(); chkLangZh.Text = "简体中文"; chkLangZh.AutoSize = true; chkLangZh.Checked = true; chkLangZh.Location = new Point(0, y2); col2.Controls.Add(chkLangZh); y2 += 26;
            chkLangEn = new CheckBox(); chkLangEn.Text = Tr("advenglish"); chkLangEn.AutoSize = true; chkLangEn.Checked = true; chkLangEn.Location = new Point(0, y2); col2.Controls.Add(chkLangEn); y2 += 26;
            chkLangJa = new CheckBox(); chkLangJa.Text = Tr("advjapanese"); chkLangJa.AutoSize = true; chkLangJa.Checked = true; chkLangJa.Location = new Point(0, y2); col2.Controls.Add(chkLangJa); y2 += 30;

            l = new Label(); l.Text = Loc("追加原始脚本（[Setup] / [Files] / [Icons] / [Run] / [Registry] / [Code]）",
                                          "Raw script fragments ([Setup] / [Files] / [Icons] / [Run] / [Registry] / [Code])",
                                          "スクリプト断片（[Setup] / [Files] / [Icons] / [Run] / [Registry] / [Code]）");
            l.Size = new Size(320, 20); l.ForeColor = T_Sub; l.Location = new Point(0, y2); col2.Controls.Add(l); page5Labels.Add(l);
            y2 += 24;
            txtExtraSetup = new TextBox(); txtExtraSetup.Multiline = true; txtExtraSetup.ScrollBars = ScrollBars.Vertical;
            txtExtraSetup.SetBounds(0, y2, 320, 56); col2.Controls.Add(txtExtraSetup);
            y2 += 60;
            txtExtraFiles = new TextBox(); txtExtraFiles.Multiline = true; txtExtraFiles.ScrollBars = ScrollBars.Vertical;
            txtExtraFiles.SetBounds(0, y2, 320, 56); col2.Controls.Add(txtExtraFiles);
            y2 += 60;
            txtExtraCode = new TextBox(); txtExtraCode.Multiline = true; txtExtraCode.ScrollBars = ScrollBars.Vertical;
            txtExtraCode.SetBounds(0, y2, 320, 56); col2.Controls.Add(txtExtraCode);

            p.Resize += delegate { LayoutPage5(p.ClientSize.Width, p.ClientSize.Height); };
        }

        ComboBox AddCombo(Panel col, ref int y, string caption, string[] items)
        {
            Label l = new Label(); l.Text = caption; l.Size = new Size(290, 20); l.ForeColor = T_Sub; l.Location = new Point(0, y); col.Controls.Add(l); page5Labels.Add(l);
            ComboBox c = new ComboBox();
            c.DropDownStyle = ComboBoxStyle.DropDownList;
            c.SetBounds(0, y + 20, 200, 24);
            c.Items.AddRange(items);
            c.SelectedIndex = 0;
            col.Controls.Add(c);
            y += 50;
            return c;
        }

        void LayoutPage5(int W, int H, Panel host)
        {
            if (W <= 0 || host == null) return;
            Label hint = page5Labels.Count > 0 ? page5Labels[0] : null;
            if (hint != null) { FitHeight(hint, W); hint.SetBounds(0, 0, W, hint.Height); }
            TableLayoutPanel grid = null;
            foreach (Control c in host.Controls) if (c is TableLayoutPanel) grid = (TableLayoutPanel)c;
            if (grid == null) return;
            int top = (hint == null ? 0 : hint.Height + 10);
            int gh = Math.Max(100, H - top);
            grid.SetBounds(0, top, W, gh);
            // 手动把两列撑开：TableLayoutPanel 在 SetBounds 后不一定立即重排
            for (int i = 0; i < grid.Controls.Count && i < 2; i++)
            {
                Control col = grid.Controls[i];
                int cw = Math.Max(120, (W - 6) / 2);
                col.SetBounds(i * (cw + 6), 0, cw, Math.Max(80, gh));
            }
            grid.PerformLayout();
        }

        void LayoutPage5(int W, int H) { LayoutPage5(W, H, pageHost.Controls["page4"] as Panel); }

        // ---------------------------------------------------- 导入按钮/设置按钮所需的公共方法
        string StepTitle(int i)
        {
            string[] keys = new string[] { "step0", "step1", "step2", "step3", "step4", "step5" };
            return Tr(keys[i]);
        }

        // ==================================================== 设置持久化
        public class AppSettings
        {
            public string Language = "zh";     // zh / en / ja
            public string Theme = "white";     // white / dark / gray / oled / blue
            public string OutputDir = "";
            public string Team = "";
            public string Email = "";
            public string Website = "";
            public bool SetupLangZh = true, SetupLangEn = true, SetupLangJa = true;
            public string IsccPath = "";       // 手动指定的 ISCC.exe
            public string WixDllPath = "";     // 手动指定的 wix.dll
            public string DotnetPath = "";     // 手动指定的 dotnet.exe
        }

        static string SettingsPath()
        {
            try
            {
                string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "InnoPack");
                Directory.CreateDirectory(dir);
                return System.IO.Path.Combine(dir, "settings.ini");
            }
            catch { return null; }
        }

        /// <summary>供 Program 等外部调用</summary>
        internal static AppSettings LoadSettingsPublic() { return LoadSettings(); }

        static AppSettings LoadSettings()
        {
            AppSettings s = new AppSettings();
            try
            {
                string p = SettingsPath();
                if (p == null || !File.Exists(p)) return s;
                Dictionary<string, string> m = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string line in File.ReadAllLines(p, Encoding.UTF8))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    m[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                }
                string v;
                if (m.TryGetValue("Language", out v) && v.Length > 0) s.Language = v;
                if (m.TryGetValue("Theme", out v) && v.Length > 0) s.Theme = v;
                if (m.TryGetValue("OutputDir", out v)) s.OutputDir = v;
                if (m.TryGetValue("Team", out v)) s.Team = v;
                if (m.TryGetValue("Email", out v)) s.Email = v;
                if (m.TryGetValue("Website", out v)) s.Website = v;
                if (m.TryGetValue("IsccPath", out v)) s.IsccPath = v;
                if (m.TryGetValue("WixDllPath", out v)) s.WixDllPath = v;
                if (m.TryGetValue("DotnetPath", out v)) s.DotnetPath = v;
            }
            catch { }
            return s;
        }

        void SaveSettings()
        {
            try
            {
                string p = SettingsPath();
                if (p == null) return;
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("Language=" + Settings.Language);
                sb.AppendLine("Theme=" + Settings.Theme);
                sb.AppendLine("OutputDir=" + Settings.OutputDir);
                sb.AppendLine("Team=" + Settings.Team);
                sb.AppendLine("Email=" + Settings.Email);
                sb.AppendLine("Website=" + Settings.Website);
                sb.AppendLine("IsccPath=" + Settings.IsccPath);
                sb.AppendLine("WixDllPath=" + Settings.WixDllPath);
                sb.AppendLine("DotnetPath=" + Settings.DotnetPath);
                File.WriteAllText(p, sb.ToString(), new UTF8Encoding(true));
            }
            catch { }
        }

        AppSettings Settings = new AppSettings();

        // ==================================================================== 主题
        Color T_Bg = Color.White, T_Text = Color.FromArgb(38, 46, 56), T_Sub = Color.FromArgb(70, 80, 92);
        Color T_Panel = Color.FromArgb(241, 245, 250), T_Border = Color.FromArgb(212, 221, 232);
        Color T_InputBg = Color.White, T_ListBg = Color.White, T_LogBg = Color.FromArgb(32, 36, 42);
        Color T_LogFg = Color.FromArgb(214, 224, 234), T_Accent = Color.FromArgb(0, 99, 177);
        Color T_AccentHover = Color.FromArgb(0, 82, 150);
        Color T_Sidebar = Color.FromArgb(238, 240, 242), T_Card = Color.FromArgb(246, 247, 248);
        Color T_Tile = Color.White;          // 面板里磁贴/卡片的底色
        Color T_TileHover = Color.FromArgb(240, 240, 240);
        Color T_Overlay = Color.FromArgb(0, 0, 0);   // 滑入面板背后那层遮罩

        /// <summary>当前主题标识：white / dark / gray / oled / blue</summary>
        string ThemeId { get { return Settings == null || string.IsNullOrEmpty(Settings.Theme) ? "white" : Settings.Theme; } }

        /// <summary>深色系主题（需要浅色文字）</summary>
        bool IsDark { get { return ThemeId == "dark" || ThemeId == "gray" || ThemeId == "oled"; } }

        /// <summary>OLED 极致黑：除文字/按钮/浮层外全部纯黑</summary>
        bool IsOled { get { return ThemeId == "oled"; } }

        void ApplyThemeColors()
        {
            switch (ThemeId)
            {
                case "dark":
                    T_Bg = Color.FromArgb(32, 35, 40);
                    T_Sidebar = Color.FromArgb(26, 29, 33);
                    T_Panel = Color.FromArgb(42, 46, 52);
                    T_Card = Color.FromArgb(42, 46, 52);
                    T_Border = Color.FromArgb(58, 63, 70);
                    T_Text = Color.FromArgb(232, 236, 242);
                    T_Sub = Color.FromArgb(148, 156, 166);
                    T_InputBg = Color.FromArgb(44, 48, 55);
                    T_ListBg = Color.FromArgb(40, 44, 50);
                    T_LogBg = Color.FromArgb(22, 24, 28);
                    T_LogFg = Color.FromArgb(198, 208, 220);
                    T_Accent = Color.FromArgb(88, 150, 226);
                    T_AccentHover = Color.FromArgb(66, 126, 202);
                    T_Tile = Color.FromArgb(44, 48, 55);
                    T_TileHover = Color.FromArgb(55, 60, 68);
                    T_Overlay = Color.FromArgb(0, 0, 0);
                    break;

                case "gray":
                    // 中性灰：没有色相，全部走灰度阶
                    T_Bg = Color.FromArgb(70, 72, 76);
                    T_Sidebar = Color.FromArgb(58, 60, 64);
                    T_Panel = Color.FromArgb(82, 84, 88);
                    T_Card = Color.FromArgb(82, 84, 88);
                    T_Border = Color.FromArgb(100, 102, 107);
                    T_Text = Color.FromArgb(240, 241, 243);
                    T_Sub = Color.FromArgb(178, 181, 186);
                    T_InputBg = Color.FromArgb(88, 90, 95);
                    T_ListBg = Color.FromArgb(84, 86, 90);
                    T_LogBg = Color.FromArgb(52, 54, 57);
                    T_LogFg = Color.FromArgb(226, 228, 231);
                    T_Accent = Color.FromArgb(196, 199, 204);
                    T_AccentHover = Color.FromArgb(220, 223, 227);
                    T_Tile = Color.FromArgb(88, 90, 95);
                    T_TileHover = Color.FromArgb(102, 105, 110);
                    T_Overlay = Color.FromArgb(0, 0, 0);
                    break;

                case "oled":
                    // 极致黑：背景/侧栏/输入区全 #000，只有文字、按钮和浮层有颜色
                    T_Bg = Color.Black;
                    T_Sidebar = Color.Black;
                    T_Panel = Color.Black;
                    T_Card = Color.Black;
                    T_Border = Color.FromArgb(38, 38, 38);
                    T_Text = Color.FromArgb(245, 245, 245);
                    T_Sub = Color.FromArgb(140, 140, 140);
                    T_InputBg = Color.Black;
                    T_ListBg = Color.Black;
                    T_LogBg = Color.Black;
                    T_LogFg = Color.FromArgb(210, 210, 210);
                    T_Accent = Color.FromArgb(88, 150, 226);
                    T_AccentHover = Color.FromArgb(110, 170, 240);
                    T_Tile = Color.FromArgb(18, 18, 18);
                    T_TileHover = Color.FromArgb(30, 30, 30);
                    T_Overlay = Color.FromArgb(0, 0, 0);
                    break;

                case "blue":
                    // 淡蓝色：低饱和的冷调
                    T_Bg = Color.FromArgb(232, 240, 250);
                    T_Sidebar = Color.FromArgb(220, 232, 246);
                    T_Panel = Color.FromArgb(223, 234, 247);
                    T_Card = Color.FromArgb(240, 246, 253);
                    T_Border = Color.FromArgb(196, 213, 232);
                    T_Text = Color.FromArgb(28, 44, 68);
                    T_Sub = Color.FromArgb(92, 112, 140);
                    T_InputBg = Color.FromArgb(248, 251, 255);
                    T_ListBg = Color.FromArgb(248, 251, 255);
                    T_LogBg = Color.FromArgb(24, 38, 58);
                    T_LogFg = Color.FromArgb(200, 216, 236);
                    T_Accent = Color.FromArgb(46, 110, 190);
                    T_AccentHover = Color.FromArgb(34, 92, 166);
                    T_Tile = Color.FromArgb(248, 251, 255);
                    T_TileHover = Color.FromArgb(232, 241, 252);
                    T_Overlay = Color.FromArgb(20, 40, 70);
                    break;

                default:   // white
                    T_Bg = Color.White;
                    T_Sidebar = Color.FromArgb(246, 247, 249);
                    T_Panel = Color.FromArgb(244, 245, 247);
                    T_Card = Color.FromArgb(249, 250, 251);
                    T_Border = Color.FromArgb(226, 228, 232);
                    T_Text = Color.FromArgb(32, 36, 42);
                    T_Sub = Color.FromArgb(120, 127, 138);
                    T_InputBg = Color.White;
                    T_ListBg = Color.White;
                    T_LogBg = Color.FromArgb(30, 34, 40);
                    T_LogFg = Color.FromArgb(212, 220, 230);
                    T_Accent = Color.FromArgb(54, 116, 200);
                    T_AccentHover = Color.FromArgb(40, 94, 172);
                    T_Tile = Color.White;
                    T_TileHover = Color.FromArgb(241, 245, 250);
                    T_Overlay = Color.FromArgb(18, 24, 34);
                    break;
            }
        }

        /// <summary>按比例把 c2 混进 c1（0=全 c1，1=全 c2）</summary>
        static Color Blend(Color c1, Color c2, double f)
        {
            int r = (int)Math.Round(c1.R + (c2.R - c1.R) * f);
            int g = (int)Math.Round(c1.G + (c2.G - c1.G) * f);
            int b = (int)Math.Round(c1.B + (c2.B - c1.B) * f);
            return Color.FromArgb(Math.Max(0, Math.Min(255, r)), Math.Max(0, Math.Min(255, g)), Math.Max(0, Math.Min(255, b)));
        }

        static Color Alpha(Color c, int a) { return Color.FromArgb(a, c.R, c.G, c.B); }

        void ApplyTheme()
        {
            ApplyThemeColors();
            BackColor = T_Bg;
            navActiveBg = IsDark ? Blend(T_Sidebar, Color.White, 0.10) : Color.White;

            footer.BackColor = T_Bg;
            nav.BackColor = T_Sidebar;
            content.BackColor = T_Bg;
            pageHost.BackColor = T_Bg;
            lblTitle.ForeColor = T_Text;
            navTip.ForeColor = T_Sub;

            if (hdrTitle != null) hdrTitle.ForeColor = T_Text;
            if (hdrVer != null) hdrVer.ForeColor = T_Sub;

            // 顶部图标按钮：平时完全透明，悬停时浮现一层淡灰
            Color hdrHover = Blend(T_Bg, T_Text, 0.10);
            Color hdrPress = Blend(T_Bg, T_Text, 0.18);
            if (hdrGear != null) { hdrGear.SetColors(Color.Transparent, hdrHover, hdrPress, T_Text); hdrGear.SetTextColor(T_Text); }
            if (hdrAbout != null) { hdrAbout.SetColors(Color.Transparent, hdrHover, hdrPress, T_Text); hdrAbout.SetTextColor(T_Text); }
            if (navCredit != null) navCredit.ForeColor = T_Sub;

            Color fieldHover = Blend(T_InputBg, T_Text, 0.06);
            Color fieldPress = Blend(T_InputBg, T_Text, 0.12);
            if (btnCancel != null) { btnCancel.SetColors(T_InputBg, fieldHover, fieldPress, T_Text); btnCancel.SetBorderColor(T_Border); btnCancel.BackColor = T_InputBg; btnCancel.ForeColor = T_Text; }
            if (btnPrev != null) { btnPrev.SetColors(T_InputBg, fieldHover, fieldPress, T_Text); btnPrev.SetBorderColor(T_Border); btnPrev.BackColor = T_InputBg; btnPrev.ForeColor = T_Text; }
            if (btnNext != null)
            {
                btnNext.SetColors(T_Accent, Anim.LerpColor(T_Accent, Color.Black, 0.12), Anim.LerpColor(T_Accent, Color.Black, 0.22), Color.White);
                btnNext.BackColor = T_Accent;
            }

            for (int i = 0; i < 6; i++)
            {
                Panel pg = pageHost.Controls["page" + i] as Panel;
                if (pg != null) { pg.BackColor = T_Bg; ThemeControls(pg); }
            }
            footer.Invalidate(); nav.Invalidate(); content.Invalidate();
            LayoutChrome();
        }

        void ThemeControls(Control parent)
        {
            foreach (Control c in parent.Controls)
            {
                if (c is TextBox)
                {
                    TextBox t = (TextBox)c;
                    bool placeholder = t.Tag != null && t.Text == (string)t.Tag;
                    t.BackColor = t.ReadOnly && t.Multiline ? T_LogBg : T_InputBg;
                    t.ForeColor = t.ReadOnly && t.Multiline ? T_LogFg : (placeholder ? T_Sub : T_Text);
                    // 设置/关于面板里的行内输入框有自绘圆角底壳，必须保持无边框
                    bool bareInput = t.Tag != null && (string)t.Tag == "input";
                    if (bareInput || (t.ReadOnly && t.Multiline)) t.BorderStyle = BorderStyle.None;
                    else t.BorderStyle = BorderStyle.FixedSingle;
                }
                else if (c is ListBox) { c.BackColor = T_ListBg; c.ForeColor = T_Text; }
                else if (c is Label) { c.ForeColor = c.Font.Bold ? T_Text : T_Sub; }
                else if (c is CheckBox) { c.ForeColor = T_Text; c.BackColor = Color.Transparent; }
                else if (c is FlatBtn)
                {
                    FlatBtn fb = (FlatBtn)c;
                    fb.BackColor = T_InputBg;
                    fb.ForeColor = T_Text;
                    fb.SetColors(T_InputBg, Blend(T_InputBg, T_Text, 0.06), Blend(T_InputBg, T_Text, 0.12), T_Text);
                }
                else if (c is Button && c != btnNext) { c.BackColor = T_InputBg; c.ForeColor = T_Text; }
                else if (c is LinkLabel) c.ForeColor = T_Accent;
                if (c.HasChildren) ThemeControls(c);
            }
        }

        // ==================================================================== 界面语言切换
        void ApplyUiLanguage()
        {
            CurrentLang = Settings.Language;
            Text = Tr("title");
            string[] keys = new string[] { "step0", "step1", "step2", "step3", "step4", "step5" };
            for (int i = 0; i < stepLabels.Count && i < keys.Length; i++)
                stepLabels[i].Text = (i + 1) + ".  " + Tr(keys[i]);
            navTip.Text = Tr("tip") + "\r\n" + Tr("tipbody");
            btnPrev.Text = Tr("prev");
            btnNext.Text = Tr("next");
            btnCancel.Text = Tr("cancel");
            btnAddFile.Text = Tr("addfile");
            btnAddFolder.Text = Tr("addfolder");
            btnImport.Text = Tr("import");
            btnRemove.Text = Tr("remove");
            btnUp.Text = Tr("up");
            btnDown.Text = Tr("down");
            page0Hint.Text = Tr("p0hint");
            page1Hint.Text = Tr("p0hint").Length > 0 ? page1Hint.Text : page1Hint.Text;
            chkDesktop.Text = Tr("desktop");
            chkStartMenu.Text = Tr("startmenu");
            page1GroupLabel.Text = Tr("group");
            page1FormatLabel.Text = Tr("format");
            int fi = cmbFormat.SelectedIndex;
            cmbFormat.Items.Clear();
            cmbFormat.Items.Add(Tr("fmt0"));
            cmbFormat.Items.Add(Tr("fmt1"));
            cmbFormat.SelectedIndex = fi < 0 ? 0 : fi;
            page1Note.Text = Tr("p1note");
            page2IconLabel.Text = Tr("iconlabel");
            page2IconPick.Text = Tr("iconpick");
            page2IconReset.Text = Tr("iconreset");
            page2LicLabel.Text = Tr("liclabel");
            page2Import.Text = Tr("licimport");
            page3Hint.Text = Tr("p3hint");
            page4OutLabel.Text = Tr("outdir");
            btnBrowseOutput.Text = Tr("browse");
            btnOpenOut.Text = Tr("openout");
            btnGetEnv.Text = Tr("getenv");
            btnNext.Text = step == 5 ? Tr("buildagain") : Tr("next");
            LayoutChrome();
            RefreshList();
            RefreshMainLabel();
        }

        // ==================================================================== 设置对话框
        // ==================================================================== 设置 / 关于 面板的通用行式布局
        //
        // 参照 Clash Verge 那种样式：分组标题在上，下面一块圆角底板，
        // 底板里每一行「左边文字 + 右边控件」横向排开，控件靠右对齐。
        // 这样圆角底板和直角控件不会打架 —— 控件都收在右侧一列里。

        const int RowH = 48;
        const int CardPadV = 8;

        /// <summary>分组标题（小号灰字）</summary>
        Label GroupTitle(Control parent, string text, int x, int y, int w)
        {
            Label l = new Label();
            l.Text = text;
            l.ForeColor = T_Sub;
            l.Font = new Font(Font.FontFamily, 9F);
            l.SetBounds(x, y, w, 20);
            l.BackColor = Color.Transparent;
            l.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            parent.Controls.Add(l);
            return l;
        }

        /// <summary>圆角底板：承载一组横向排列的选项行</summary>
        Panel RoundedCard(Control parent, int x, int y, int w, int h)
        {
            DoubleBufferedPanel card = new DoubleBufferedPanel();
            card.BackColor = T_Bg;
            card.SetBounds(x, y, w, h);
            card.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            card.Paint += delegate (object s, PaintEventArgs ev)
            {
                ev.Graphics.Clear(T_Bg);
                Anim.Fill(ev.Graphics, new Rectangle(0, 0, card.Width, card.Height), 10, T_Card);
            };
            parent.Controls.Add(card);
            return card;
        }

        /// <summary>行左边的说明文字</summary>
        Label RowCaption(Control card, string text, int row)
        {
            Label l = new Label();
            l.Text = text;
            l.ForeColor = T_Text;
            l.SetBounds(16, CardPadV + row * RowH + 14, 200, 22);
            l.BackColor = Color.Transparent;
            card.Controls.Add(l);
            return l;
        }

        /// <summary>
        /// 行右边的浅色输入栏：外面套一层自绘的圆角底色块，
        /// 里面放无边框 TextBox —— 这样能得到图二那种「整条白底」的观感，
        /// 单靠 TextBox 自己做不到（无边框时高度被字号锁死）。
        /// </summary>
        TextBox RowInput(Control card, string value, int row, int w)
        {
            int h = 30;
            int top = CardPadV + row * RowH + 8;

            DoubleBufferedPanel shell = new DoubleBufferedPanel();
            shell.BackColor = T_Card;
            shell.Tag = "inputshell";
            shell.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            shell.SetBounds(0, top, w, h);
            shell.Paint += delegate (object s, PaintEventArgs ev)
            {
                ev.Graphics.Clear(T_Card);
                Anim.Fill(ev.Graphics, new Rectangle(0, 0, shell.Width, shell.Height), 6, T_InputBg);
                Anim.Stroke(ev.Graphics, new Rectangle(0, 0, shell.Width, shell.Height), 6, T_Border, 1f);
            };
            card.Controls.Add(shell);

            TextBox t = new TextBox();
            t.Text = value;
            t.BorderStyle = BorderStyle.None;
            t.BackColor = T_InputBg;
            t.ForeColor = T_Text;
            t.TextAlign = HorizontalAlignment.Right;
            t.Tag = "input";
            t.SetBounds(12, 7, Math.Max(20, w - 24), 16);
            shell.Controls.Add(t);
            t.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            return t;
        }

        /// <summary>行右边的下拉框</summary>
        ComboBox RowCombo(Control card, string[] items, int sel, int row, int w)
        {
            ComboBox c = new ComboBox();
            c.DropDownStyle = ComboBoxStyle.DropDownList;
            c.BackColor = T_InputBg;
            c.ForeColor = T_Text;
            c.Items.AddRange(items);
            c.SelectedIndex = sel;
            c.Tag = "combo";
            c.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            c.SetBounds(0, CardPadV + row * RowH + 10, w, 26);
            card.Controls.Add(c);
            return c;
        }

        /// <summary>行最右侧的「…」按钮：点开可以自己选</summary>
        FlatBtn RowEllipsis(Control card, int row)
        {
            FlatBtn b = new FlatBtn();
            b.Text = "...";
            b.Font = new Font(Font.FontFamily, 9F, FontStyle.Bold);
            b.Size = new Size(38, 30);
            b.Radius = 7;
            b.Tag = "ellipsis";
            b.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            b.SetColors(T_InputBg, Blend(T_InputBg, T_Text, 0.06), Blend(T_InputBg, T_Text, 0.12), T_Sub);
            b.SetBounds(0, CardPadV + row * RowH + 8, 38, 30);
            card.Controls.Add(b);
            return b;
        }

        /// <summary>行右侧的状态徽标（已就绪 / 未找到）</summary>
        Label RowStatus(Control card, int row, int w)
        {
            Label l = new Label();
            l.Text = "";
            l.TextAlign = ContentAlignment.MiddleRight;
            l.BackColor = Color.Transparent;
            l.Tag = "status";
            l.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            l.SetBounds(0, CardPadV + row * RowH + 14, w, 22);
            card.Controls.Add(l);
            return l;
        }

        /// <summary>把底板里所有右侧控件的 Left 统一贴到右边缘</summary>
        void AlignRowControls(Panel card)
        {
            int right = card.Width - 16;
            foreach (Control c in card.Controls)
            {
                string tag = c.Tag as string;
                if (tag == null) continue;
                if (tag == "ellipsis" || tag == "combo" || tag == "status")
                    c.Left = right - c.Width;
                else if (tag == "inputshell")
                    c.Left = right - c.Width;
                else if (tag == "inputshell_btn")
                    c.Left = right - 38 - 8 - c.Width;   // 给右侧 … 按钮让出位置
            }
        }

        void ShowSettings()
        {
            if (SlideBusy) return;
            slidePanelWidth = Math.Max(480, Math.Min(600, ClientSize.Width - 120));
            int pw = slidePanelWidth;
            int padX = 24;
            // 给右侧滚动条留出位置，否则输入框会紧贴滚动条
            int cardW = pw - padX * 2 - 16;

            Panel page = new Panel();
            page.BackColor = T_Bg;

            // 关闭按钮：右上角小叉（与「关于」面板同位置同尺寸）
            FlatBtn bClose = new FlatBtn();
            bClose.Size = new Size(34, 34);
            bClose.Radius = 8;
            bClose.SetIcon(AnimIcon.Kind.Close);
            bClose.SetColors(Color.Transparent, T_TileHover, Blend(T_TileHover, T_Text, 0.10), T_Text);
            bClose.SetTextColor(T_Sub);
            bClose.SetBounds(pw - 56, 20, 34, 34);
            bClose.Click += delegate { CloseSlidePanel(); };
            page.Controls.Add(bClose);

            Label t = new Label();
            t.Text = Tr("settings");
            t.Font = new Font(Font.FontFamily, 15F, FontStyle.Bold);
            t.ForeColor = T_Text;
            t.SetBounds(padX, 22, pw - 100, 32);
            t.BackColor = Color.Transparent;
            page.Controls.Add(t);

            // ---- 可滚动主体
            Panel body = new Panel();
            body.AutoScroll = true;
            body.BackColor = T_Bg;
            body.SetBounds(0, 70, pw, 1);
            page.Controls.Add(body);

            int y = 0;

            // ==== 外观
            GroupTitle(body, Loc("外观", "Appearance", "外観"), padX, y, cardW); y += 24;
            Panel cardTheme = RoundedCard(body, padX, y, cardW, CardPadV * 2 + RowH * 2);
            int ctW = 170;
            string[] themes = new string[] {
                Loc("白色", "White", "ホワイト"),
                Loc("黑色", "Black", "ブラック"),
                Loc("灰色", "Gray", "グレー"),
                Loc("OLED 极致黑", "OLED Black", "OLED ブラック"),
                Loc("淡蓝色", "Light Blue", "ライトブルー") };
            RowCaption(cardTheme, Loc("主题", "Theme", "テーマ"), 0);
            ComboBox cTheme = RowCombo(cardTheme, themes, ThemeIndex(ThemeId), 0, ctW);
            RowCaption(cardTheme, Loc("界面语言", "Language", "言語"), 1);
            ComboBox cLang = RowCombo(cardTheme, new string[] { "简体中文", "English", "日本语" },
                Settings.Language == "en" ? 1 : (Settings.Language == "ja" ? 2 : 0), 1, ctW);
            y = cardTheme.Bottom + 22;

            // ==== 新建项目的默认值
            GroupTitle(body, Loc("新建项目的默认值", "Defaults for new projects", "新規プロジェクトの既定値"), padX, y, cardW); y += 24;
            Panel cardDef = RoundedCard(body, padX, y, cardW, CardPadV * 2 + RowH * 4);
            int inW = 260;

            RowCaption(cardDef, Loc("输出目录", "Output folder", "出力先"), 0);
            TextBox tOut = RowInput(cardDef, Settings.OutputDir, 0, inW - 46);
            tOut.Width = Math.Max(60, inW - 46);
            MarkWithButton(tOut);
            FlatBtn bOut = RowEllipsis(cardDef, 0);
            bOut.Click += delegate
            {
                using (FolderBrowserDialog d = new FolderBrowserDialog())
                {
                    if (Directory.Exists(tOut.Text)) d.SelectedPath = tOut.Text;
                    if (d.ShowDialog(this) == DialogResult.OK) tOut.Text = d.SelectedPath;
                }
            };

            RowCaption(cardDef, Loc("默认团队", "Default team", "既定チーム"), 1);
            TextBox tTeam = RowInput(cardDef, Settings.Team, 1, inW);

            RowCaption(cardDef, Loc("默认邮箱", "Default email", "既定メール"), 2);
            TextBox tMail = RowInput(cardDef, Settings.Email, 2, inW);

            RowCaption(cardDef, Loc("默认网站", "Default website", "既定サイト"), 3);
            TextBox tWeb = RowInput(cardDef, Settings.Website, 3, inW);
            y = cardDef.Bottom + 22;

            // ==== 构建环境
            GroupTitle(body, Loc("构建环境", "Build environment", "ビルド環境"), padX, y, cardW); y += 24;
            Panel cardEnv = RoundedCard(body, padX, y, cardW, CardPadV * 2 + RowH * 4 + 8);

            RowCaption(cardEnv, "Inno Setup", 0);
            Label sInno = RowStatus(cardEnv, 0, 120);

            RowCaption(cardEnv, "WiX Toolset", 1);
            Label sWix = RowStatus(cardEnv, 1, 120);

            RowCaption(cardEnv, Loc("ISCC.exe 路径", "ISCC.exe path", "ISCC.exe のパス"), 2);
            TextBox tIscc = RowInput(cardEnv, Settings.IsccPath, 2, inW - 46);
            MarkWithButton(tIscc);
            FlatBtn bIscc = RowEllipsis(cardEnv, 2);

            RowCaption(cardEnv, Loc("wix.dll 路径", "wix.dll path", "wix.dll のパス"), 3);
            TextBox tWix = RowInput(cardEnv, Settings.WixDllPath, 3, inW - 46);
            MarkWithButton(tWix);
            FlatBtn bWix = RowEllipsis(cardEnv, 3);
            y = cardEnv.Bottom + 14;

            // 环境检测说明
            Label envTip = new Label();
            envTip.Text = Loc("路径留空则自动查找；填写后优先使用指定路径。",
                              "Leave empty to auto-detect; a given path takes priority.",
                              "空欄なら自動検出。入力するとそのパスを優先します。");
            envTip.ForeColor = T_Sub;
            envTip.Font = new Font(Font.FontFamily, 8.5F);
            envTip.BackColor = Color.Transparent;
            envTip.SetBounds(padX + 4, y, cardW - 8, 18);
            envTip.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            body.Controls.Add(envTip);

            Action checkEnv = delegate
            {
                SetupBuilder.CustomIscc = tIscc.Text.Trim();
                SetupBuilder.CustomWixDll = tWix.Text.Trim();
                bool okInno = SetupBuilder.FindIscc() != null;
                bool okWix = SetupBuilder.FindWix() != null;
                Color good = IsDark ? Color.FromArgb(110, 200, 150) : Color.FromArgb(38, 140, 92);
                Color bad = IsDark ? Color.FromArgb(235, 130, 120) : Color.FromArgb(196, 70, 60);
                sInno.Text = okInno ? Loc("已就绪", "Ready", "準備完了") : Loc("未找到", "Missing", "見つかりません");
                sInno.ForeColor = okInno ? good : bad;
                sWix.Text = okWix ? Loc("已就绪", "Ready", "準備完了") : Loc("未找到", "Missing", "見つかりません");
                sWix.ForeColor = okWix ? good : bad;
            };

            bIscc.Click += delegate
            {
                OpenFileDialog d = new OpenFileDialog();
                d.Title = "选择 ISCC.exe";
                d.Filter = "ISCC.exe|ISCC.exe|可执行文件 (*.exe)|*.exe";
                if (File.Exists(tIscc.Text)) d.FileName = tIscc.Text;
                if (d.ShowDialog(this) == DialogResult.OK) { tIscc.Text = d.FileName; checkEnv(); }
            };
            bWix.Click += delegate
            {
                OpenFileDialog d = new OpenFileDialog();
                d.Title = "选择 wix.dll";
                d.Filter = "wix.dll|wix.dll|动态库 (*.dll)|*.dll";
                if (File.Exists(tWix.Text)) d.FileName = tWix.Text;
                if (d.ShowDialog(this) == DialogResult.OK) { tWix.Text = d.FileName; checkEnv(); }
            };
            checkEnv();

            // ==== 底部操作条
            Panel actions = new Panel();
            actions.BackColor = T_Bg;
            page.Controls.Add(actions);

            FlatBtn bOk = new FlatBtn();
            bOk.Text = Tr("save");
            bOk.Font = new Font(Font.FontFamily, 9.5F, FontStyle.Bold);
            bOk.Size = new Size(120, 36);
            bOk.Radius = 8;
            bOk.SetColors(T_Accent, T_AccentHover, Blend(T_Accent, Color.Black, 0.22), Color.White);
            actions.Controls.Add(bOk);

            FlatBtn bReset = new FlatBtn();
            bReset.Text = Loc("恢复默认", "Reset", "初期化");
            bReset.Font = new Font(Font.FontFamily, 9.5F);
            bReset.Size = new Size(110, 36);
            bReset.Radius = 8;
            bReset.SetColors(T_InputBg, Blend(T_InputBg, T_Text, 0.06), Blend(T_InputBg, T_Text, 0.12), T_Text);
            bReset.SetBorderColor(T_Border);
            actions.Controls.Add(bReset);

            bOk.SetBounds(Math.Max(0, pw - 148), 14, 120, 36);
            bReset.SetBounds(Math.Max(0, pw - 270), 14, 110, 36);

            Action layout = delegate
            {
                int hh = page.ClientSize.Height;
                int ww = page.ClientSize.Width;
                body.SetBounds(0, 70, ww, Math.Max(60, hh - 70 - 64));
                actions.SetBounds(0, Math.Max(0, hh - 64), ww, 64);
                bOk.SetBounds(Math.Max(8, ww - 24 - 120), 14, 120, 36);
                bReset.SetBounds(Math.Max(8, ww - 24 - 120 - 10 - 110), 14, 110, 36);
                bClose.SetBounds(Math.Max(8, ww - 56), 20, 34, 34);
                bClose.BringToFront();

                int cw = ww - padX * 2 - 16;
                foreach (Panel card in new Panel[] { cardTheme, cardDef, cardEnv })
                {
                    if (card == null) continue;
                    card.Width = cw;
                    AlignRowControls(card);
                }
                // 顶部文字与提示跟着变宽
                t.Width = Math.Max(80, ww - 100);
                envTip.Width = Math.Max(80, cw - 8);
                actions.BringToFront();
            };
            page.Resize += delegate { layout(); };

            bReset.Click += delegate
            {
                Settings.Theme = "white";
                Settings.Language = "zh";
                Settings.OutputDir = "";
                Settings.Team = "";
                Settings.Email = "";
                Settings.Website = "";
                Settings.IsccPath = "";
                Settings.WixDllPath = "";
                Settings.DotnetPath = "";
                SetupBuilder.CustomIscc = "";
                SetupBuilder.CustomWixDll = "";
                SetupBuilder.CustomDotnet = "";
                Font = new Font("Microsoft YaHei UI", 9F);
                SaveSettings();
                ApplyTheme();
                ApplyUiLanguage();
                ApplyDefaults(false);
                CloseSlidePanel();
            };

            bOk.Click += delegate
            {
                Settings.Language = cLang.SelectedIndex == 1 ? "en" : (cLang.SelectedIndex == 2 ? "ja" : "zh");
                Settings.Theme = ThemeIdFromIndex(cTheme.SelectedIndex);
                Settings.OutputDir = tOut.Text.Trim();
                Settings.Team = tTeam.Text.Trim();
                Settings.Email = tMail.Text.Trim();
                Settings.Website = tWeb.Text.Trim();
                Settings.IsccPath = tIscc.Text.Trim();
                Settings.WixDllPath = tWix.Text.Trim();
                SetupBuilder.CustomIscc = Settings.IsccPath;
                SetupBuilder.CustomWixDll = Settings.WixDllPath;
                SaveSettings();
                ApplyTheme();
                ApplyUiLanguage();
                ApplyDefaults(false);
                CloseSlidePanel();
            };

            // 主题下拉即时预览
            cTheme.SelectedIndexChanged += delegate
            {
                string id = ThemeIdFromIndex(cTheme.SelectedIndex);
                if (Settings.Theme == id) return;
                Settings.Theme = id;
                ApplyTheme();
            };

            OpenSlidePanel(page, pw);
            layout();
            BeginInvoke((MethodInvoker)delegate { layout(); });
        }

        /// <summary>把输入栏标记为「右侧还有 … 按钮」，布局时让开按钮宽度</summary>
        void MarkWithButton(Control textBox)
        {
            if (textBox != null && textBox.Parent != null)
            {
                textBox.Parent.Tag = "inputshell_btn";
                textBox.Parent.Width = Math.Max(60, textBox.Parent.Width);
            }
        }


        static int ThemeIndex(string id)
        {
            switch (id)
            {
                case "white": return 0;
                case "dark": return 1;
                case "gray": return 2;
                case "oled": return 3;
                case "blue": return 4;
                default: return 0;
            }
        }

        static string ThemeIdFromIndex(int i)
        {
            switch (i)
            {
                case 1: return "dark";
                case 2: return "gray";
                case 3: return "oled";
                case 4: return "blue";
                default: return "white";
            }
        }
        void ApplyDefaults(bool overwrite)
        {
            Func<TextBox, bool> empty = delegate (TextBox t) { return t != null && (t.Text.Trim().Length == 0 || (t.Tag != null && (string)t.Tag == t.Text)); };
            if (empty(txtPublisher) || overwrite) SetText(txtPublisher, Settings.Team);
            if (empty(txtEmail) || overwrite) SetText(txtEmail, Settings.Email);
            if (empty(txtPublisherUrl) || overwrite) SetText(txtPublisherUrl, Settings.Website);
            if (txtOutput != null && (txtOutput.Text.Trim().Length == 0 || overwrite))
                txtOutput.Text = string.IsNullOrEmpty(Settings.OutputDir)
                    ? System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Application.ExecutablePath), "输出")
                    : Settings.OutputDir;
        }

        void SetText(TextBox t, string v)
        {
            if (t == null || string.IsNullOrEmpty(v)) return;
            t.Text = v;
            t.ForeColor = T_Text;
        }

        // ==================================================================== 工程导入
        void ImportProject()
        {
            OpenFileDialog d = new OpenFileDialog();
            d.Title = Tr("import").Replace("...", "");
            d.Filter = Loc("Visual Basic 安装工程 (*.lst)|*.lst|InstallShield 工程 (*.iwz;*.ipr)|*.iwz;*.ipr|所有文件 (*.*)|*.*",
                           "Visual Basic setup (*.lst)|*.lst|InstallShield project (*.iwz;*.ipr)|*.iwz;*.ipr|All files (*.*)|*.*",
                           "Visual Basic セットアップ (*.lst)|*.lst|InstallShield プロジェクト (*.iwz;*.ipr)|*.iwz;*.ipr|すべてのファイル (*.*)|*.*");
            if (d.ShowDialog(this) != DialogResult.OK) return;

            string path = d.FileName;
            string baseDir = System.IO.Path.GetDirectoryName(path);
            // InstallShield 工程常把源文件放在同目录的 Files / Disk1 子目录
            string alt = "";
            if (Path.GetExtension(path).Equals(".iwz", StringComparison.OrdinalIgnoreCase) ||
                Path.GetExtension(path).Equals(".ipr", StringComparison.OrdinalIgnoreCase))
            {
                foreach (string cand in new string[] { "Files", "Disk1", "Media", "Setup" })
                {
                    string p = System.IO.Path.Combine(baseDir, cand);
                    if (Directory.Exists(p)) { alt = p; break; }
                }
            }
            if (alt.Length > 0)
            {
                string msg = Loc("检测到文件目录：" + alt + "\r\n是否从这里读取源文件？", "Found a payload folder:\r\n" + alt + "\r\nUse it as the source folder?", "ファイル フォルダーが見つかりました：\r\n" + alt + "\r\nここからソースを読み込みますか？");
                if (MessageBox.Show(this, msg, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) baseDir = alt;
            }

            SetupBuilder.ImportResult ir;
            try
            {
                if (Path.GetExtension(path).Equals(".lst", StringComparison.OrdinalIgnoreCase))
                    ir = SetupBuilder.ParseLst(path, baseDir);
                else ir = SetupBuilder.ParseIwz(path, baseDir);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, Loc("导入失败：", "Import failed: ", "インポート失敗：") + ex.Message, Text);
                return;
            }

            int added = 0;
            foreach (SourceItem it in ir.Items)
            {
                bool dup = false;
                foreach (SourceItem e in sources) if (string.Equals(e.Path, it.Path, StringComparison.OrdinalIgnoreCase)) { dup = true; break; }
                if (dup) continue;
                sources.Add(it);
                added++;
            }
            if (!string.IsNullOrEmpty(ir.AppName) && Val(txtName).Length == 0) SetText(txtName, ir.AppName);
            if (!string.IsNullOrEmpty(ir.Version)) SetText(txtVersion, ir.Version);
            if (!string.IsNullOrEmpty(ir.Publisher) && Val(txtPublisher).Length == 0) SetText(txtPublisher, ir.Publisher);
            if (!string.IsNullOrEmpty(ir.Email) && Val(txtEmail).Length == 0) SetText(txtEmail, ir.Email);
            if (!string.IsNullOrEmpty(ir.PublisherUrl) && Val(txtPublisherUrl).Length == 0) SetText(txtPublisherUrl, ir.PublisherUrl);
            if (!string.IsNullOrEmpty(ir.Copyright) && Val(txtCopyright).Length == 0) SetText(txtCopyright, ir.Copyright);
            if (!string.IsNullOrEmpty(ir.DefaultGroup) && Val(txtGroup).Length == 0) SetText(txtGroup, ir.DefaultGroup);
            if (!string.IsNullOrEmpty(ir.DefaultDirName)) adv.DefaultDirName = ir.DefaultDirName;
            if (!string.IsNullOrEmpty(ir.IconFile)) { iconPath = ir.IconFile; RefreshIconPreview(); }
            if (!string.IsNullOrEmpty(ir.LicenseFile) && File.Exists(ir.LicenseFile))
            {
                try { txtLicense.Text = SetupBuilder.ReadTextAuto(ir.LicenseFile); } catch { }
            }
            if (!string.IsNullOrEmpty(ir.MainExe))
            {
                foreach (SourceItem e in sources)
                    if (string.Equals(e.DestName, ir.MainExe, StringComparison.OrdinalIgnoreCase)) { mainExeManual = e; break; }
            }
            RefreshList();
            RefreshMainLabel();
            StringBuilder info = new StringBuilder();
            info.AppendLine(Loc("已从工程导入 " + added + " 项。", "Imported " + added + " item(s).", added + " 件をインポートしました。"));
            if (ir.Warnings.Count > 0) info.AppendLine().AppendLine(string.Join("\r\n", ir.Warnings.ToArray()));
            MessageBox.Show(this, info.ToString(), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // ==================================================== 多语言文案
        // 每一项：键, 中文, English, 日本語
        static readonly string[][] T =
        {
            new string[]{"title","BYZCSetupMaker - 安装包制作工具","BYZCSetupMaker - Installer Builder","BYZCSetupMaker - インストーラー作成ツール"},
            new string[]{"slogan","基于 Inno Setup 的图形化安装程序制作工具","Graphical installer builder powered by Inno Setup","Inno Setup ベースのインストーラー作成ツール"},
            new string[]{"step0","选择文件或文件夹","Select files or folders","ファイル/フォルダーを選択"},
            new string[]{"step1","快捷方式与格式","Shortcuts & format","ショートカットと形式"},
            new string[]{"step2","软件名称与协议","App name & license","アプリ名とライセンス"},
            new string[]{"step3","开发者信息","Developer info","開発者情報"},
            new string[]{"step4","高级选项","Advanced options","詳細オプション"},
            new string[]{"step5","打包安装程序","Build installer","インストーラーを作成"},
            new string[]{"tip","小提示","Tips","ヒント"},
            new string[]{"tipbody","· 可把文件/文件夹直接拖进列表\r\n· 支持导入 VB .lst 与 InstallShield .iwz\r\n· 左下角齿轮打开设置","· Drag files/folders into the list\r\n· Import VB .lst and InstallShield .iwz\r\n· Gear icon opens Settings","· ファイル/フォルダーをドラッグ＆ドロップ\r\n· VB .lst と InstallShield .iwz をインポート\r\n· 歯車アイコンで設定"},
            new string[]{"prev","< 上一步","< Back","< 戻る"},
            new string[]{"next","下一步 >","Next >","次へ >"},
            new string[]{"cancel","取消","Cancel","キャンセル"},
            new string[]{"buildagain","重新打包","Rebuild","再ビルド"},
            new string[]{"addfile","添加文件...","Add files...","ファイルを追加..."},
            new string[]{"addfolder","添加文件夹...","Add folder...","フォルダーを追加..."},
            new string[]{"import","导入工程...","Import project...","プロジェクトを読込..."},
            new string[]{"remove","移除","Remove","削除"},
            new string[]{"up","上移","Up","上へ"},
            new string[]{"down","下移","Down","下へ"},
            new string[]{"p0hint","把要打包的文件或文件夹加入下面的列表：","Add the files or folders you want to package:","パッケージするファイル/フォルダーを一覧に追加します："},
            new string[]{"p0exe","主程序：","Main executable: ","メイン実行ファイル: "},
            new string[]{"desktop","创建桌面快捷方式（安装时可选项，默认勾选）","Create a desktop shortcut (optional, checked by default)","デスクトップにショートカットを作成（既定でオン）"},
            new string[]{"startmenu","创建开始菜单快捷方式（同时创建“卸载 XXX”项）","Create Start Menu shortcuts (plus an uninstall entry)","スタートメニューにショートカットを作成（アンインストール項目も作成）"},
            new string[]{"group","开始菜单文件夹名称（留空则使用软件名称）：","Start Menu folder name (blank = app name):","スタートメニューのフォルダー名（空欄ならアプリ名）："},
            new string[]{"format","输出类型：","Output type:","出力形式："},
            new string[]{"fmt0","EXE 安装程序（Inno Setup，中文向导，可设置专属临时目录）","EXE setup (Inno Setup, multi-language wizard)","EXE セットアップ（Inno Setup、多言語ウィザード）"},
            new string[]{"fmt1","MSI 安装包（Windows Installer，适合组策略/域部署）","MSI package (Windows Installer, for GPO deployment)","MSI パッケージ（Windows Installer、グループポリシー向け）"},
            new string[]{"p1note","说明：EXE 安装程序始终以管理员权限运行（安装到 Program Files），并使用专属临时目录，结束后自动清理；MSI 安装包由 Windows Installer 接管安装与卸载。","Note: the EXE setup always runs elevated and uses its own temp folder, which is cleaned up afterwards; MSI packages are handled by Windows Installer.","説明：EXE セットアップは常に管理者権限で実行され、専用の一時フォルダーを使用後に削除します。MSI は Windows Installer が管理します。"},
            new string[]{"name","软件名称：","App name:","アプリ名："},
            new string[]{"nameph","例如：我的软件","e.g. My App","例：マイアプリ"},
            new string[]{"version","版本号：","Version:","バージョン："},
            new string[]{"iconlabel","程序图标（.ico / .exe / .png，留空则使用默认图标）：","App icon (.ico / .exe / .png, blank for default):","アプリアイコン（.ico / .exe / .png、空欄で既定）："},
            new string[]{"iconpick","选择图标...","Choose icon...","アイコンを選択..."},
            new string[]{"iconreset","恢复默认","Reset","既定に戻す"},
            new string[]{"liclabel","用户许可协议（安装时显示，用户必须接受才能继续；可留空）：","License agreement (shown during setup; may be empty):","使用許諾契約（セットアップ時に表示、空欄可）："},
            new string[]{"licimport","从文件导入 (.txt)","Import from file (.txt)","ファイルから読込 (.txt)"},
            new string[]{"p3hint","以下信息会写入安装程序，以及“设置 - 应用”中显示的卸载条目：","This information is written into the installer and the uninstall entry:","以下の情報はインストーラーとアンインストール項目に書き込まれます："},
            new string[]{"publisher","开发者 / 发布者：","Developer / publisher:","開発者 / 発行元："},
            new string[]{"email","电子邮箱：","Email:","メールアドレス："},
            new string[]{"copyright","版权信息：","Copyright:","著作権："},
            new string[]{"puburl","发布者网址：","Publisher URL:","発行元 URL："},
            new string[]{"supurl","支持网址：","Support URL:","サポート URL："},
            new string[]{"outdir","输出目录：","Output folder:","出力先："},
            new string[]{"browse","浏览...","Browse...","参照..."},
            new string[]{"openout","打开输出目录","Open output folder","出力先を開く"},
            new string[]{"getenv","下载缺失环境","Download toolchain","環境をダウンロード"},
            new string[]{"p4hint","可选：调整生成的安装脚本。全部留空表示使用默认值。","Optional: tune the generated setup script. Leave blank for defaults.","任意：生成されるスクリプトを調整します。空欄で既定値。"},
            new string[]{"advanced","高级设置（Inno Setup 指令）","Advanced setup directives","詳細ディレクティブ"},
            new string[]{"advhint","可直接填写 Inno Setup 指令，例如 Compression=lzma2/ultra64。留空即使用默认值。","Enter Inno Setup directives directly, e.g. Compression=lzma2/ultra64. Blank = default.","Inno Setup のディレクティブを直接入力できます（例：Compression=lzma2/ultra64）。空欄で既定値。"},
            new string[]{"advlang","安装程序里可选的语言：","Languages included in the setup:","セットアップに含める言語："},
            new string[]{"advchinese","简体中文","Simplified Chinese","簡体中国語"},
            new string[]{"advenglish","English","English","英語"},
            new string[]{"advjapanese","日本語","Japanese","日本語"},
            new string[]{"settings","设置","Settings","設定"},
            new string[]{"setui","界面语言：","Interface language:","表示言語："},
            new string[]{"settheme","主题：","Theme:","テーマ："},
            new string[]{"light","亮色","Light","ライト"},
            new string[]{"dark","暗色","Dark","ダーク"},
            new string[]{"thwhite","白色","White","ホワイト"},
            new string[]{"thblack","黑色","Black","ブラック"},
            new string[]{"thgray","灰色","Gray","グレー"},
            new string[]{"tholed","OLED 极致黑","OLED Black","OLED ブラック"},
            new string[]{"thblue","淡蓝色","Light Blue","ライトブルー"},
            new string[]{"setout","默认输出目录：","Default output folder:","既定の出力先："},
            new string[]{"setteam","默认团队 / 开发者：","Default team / developer:","既定のチーム / 開発者："},
            new string[]{"setemail","默认邮箱：","Default email:","既定のメール："},
            new string[]{"setweb","默认网站：","Default website:","既定の Web サイト："},
            new string[]{"checkenv","检测环境完整性","Check environment","環境をチェック"},
            new string[]{"instenv","手动安装环境","Install toolchain manually","環境を手動インストール"},
            new string[]{"save","保存","Save","保存"},
            new string[]{"ok","确定","OK","OK"},
            new string[]{"toastdone","已保存设置。","Settings saved.","設定を保存しました。"},
            new string[]{"envok","环境完整，可以正常打包。","Environment is complete.","環境は完全です。"},
            new string[]{"envbad","环境不完整：","Environment incomplete: ","環境が不完全です："},
        };

        static string Tr(string key)
        {
            string lang = CurrentLang;
            int col = lang == "en" ? 2 : (lang == "ja" ? 3 : 1);
            foreach (string[] row in T) if (row[0] == key) return row[col];
            return key;
        }

        static string CurrentLang = "zh";

        string Loc(string zh, string en, string ja)
        {
            return CurrentLang == "en" ? en : (CurrentLang == "ja" ? ja : zh);
        }

        // ==================================================================== 关于窗口
        void ShowAbout()
        {
            if (SlideBusy) return;
            slidePanelWidth = Math.Max(500, Math.Min(620, ClientSize.Width - 100));
            int pw = slidePanelWidth;
            int padX = 24;
            // 给右侧滚动条留出位置
            int cardW = pw - padX * 2 - 16;

            Panel page = new Panel();
            page.BackColor = T_Bg;

            // 关闭按钮：右上角小叉
            FlatBtn bClose = new FlatBtn();
            bClose.Size = new Size(34, 34);
            bClose.Radius = 8;
            bClose.SetIcon(AnimIcon.Kind.Close);
            bClose.SetColors(Color.Transparent, T_TileHover, Blend(T_TileHover, T_Text, 0.10), T_Text);
            bClose.SetTextColor(T_Sub);
            bClose.SetBounds(pw - 56, 20, 34, 34);
            bClose.Click += delegate { CloseSlidePanel(); };
            page.Controls.Add(bClose);

            // ---- 品牌区：图标 + 名称 + 版本
            PictureBox logo = new PictureBox();
            logo.SizeMode = PictureBoxSizeMode.Zoom;
            logo.BackColor = Color.Transparent;
            logo.Image = CreateLogoImage(44);
            logo.SetBounds(padX, 22, 44, 44);
            page.Controls.Add(logo);

            Label name = new Label();
            name.Text = About.AppNameEn;
            name.Font = new Font(Font.FontFamily, 16F, FontStyle.Bold);
            name.ForeColor = T_Text;
            name.AutoSize = true;
            name.BackColor = Color.Transparent;
            name.Location = new Point(padX + 56, 24);
            page.Controls.Add(name);

            Label ver = new Label();
            ver.Text = "v" + About.Version;
            ver.Font = new Font(Font.FontFamily, 9F);
            ver.ForeColor = T_Sub;
            ver.AutoSize = true;
            ver.BackColor = Color.Transparent;
            ver.Location = new Point(padX + 58, 52);
            page.Controls.Add(ver);

            // ---- 可滚动主体
            Panel body = new Panel();
            body.AutoScroll = true;
            body.BackColor = T_Bg;
            body.SetBounds(0, 88, pw, 1);
            page.Controls.Add(body);

            int y = 0;

            // ==== 签名信息（行式，右侧是对应的值/链接）
            GroupTitle(body, Loc("签名信息", "Signature", "署名"), padX, y, cardW); y += 24;
            Panel cardSign = RoundedCard(body, padX, y, cardW, CardPadV * 2 + RowH * 4);
            int valW = 240;
            int valRight = cardW - 16;

            RowCaption(cardSign, Loc("开发者", "Developer", "開発者"), 0);
            Label vDev = new Label();
            vDev.Text = About.Author;
            vDev.ForeColor = T_Text;
            vDev.BackColor = Color.Transparent;
            vDev.TextAlign = ContentAlignment.MiddleRight;
            vDev.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            vDev.SetBounds(valRight - valW, CardPadV + 14, valW, 22);
            cardSign.Controls.Add(vDev);

            RowCaption(cardSign, Loc("联系邮箱", "Email", "メール"), 1);
            LinkLabel mail = new LinkLabel();
            mail.Text = About.Email;
            mail.LinkColor = T_Accent;
            mail.ActiveLinkColor = T_AccentHover;
            mail.LinkBehavior = LinkBehavior.HoverUnderline;
            mail.BackColor = Color.Transparent;
            mail.TextAlign = ContentAlignment.MiddleRight;
            mail.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            mail.SetBounds(valRight - valW, CardPadV + RowH + 14, valW, 22);
            mail.LinkClicked += delegate
            {
                try { Process.Start("mailto:" + About.Email); }
                catch (Exception ex) { MessageBox.Show(page, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information); }
            };
            cardSign.Controls.Add(mail);

            RowCaption(cardSign, Loc("开发者博客", "Blog", "ブログ"), 2);
            LinkLabel blog = new LinkLabel();
            blog.Text = About.Blog;
            blog.LinkColor = T_Accent;
            blog.ActiveLinkColor = T_AccentHover;
            blog.LinkBehavior = LinkBehavior.HoverUnderline;
            blog.BackColor = Color.Transparent;
            blog.TextAlign = ContentAlignment.MiddleRight;
            blog.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            blog.SetBounds(valRight - valW, CardPadV + RowH * 2 + 14, valW, 22);
            blog.LinkClicked += delegate
            {
                try { Process.Start(About.BlogUrl); }
                catch (Exception ex) { MessageBox.Show(page, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information); }
            };
            cardSign.Controls.Add(blog);

            RowCaption(cardSign, Loc("版权所有", "Copyright", "著作権"), 3);
            Label vCp = new Label();
            vCp.Text = "© " + DateTime.Now.Year + " zcagz";
            vCp.ForeColor = T_Text;
            vCp.BackColor = Color.Transparent;
            vCp.TextAlign = ContentAlignment.MiddleRight;
            vCp.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            vCp.SetBounds(valRight - valW, CardPadV + RowH * 3 + 14, valW, 22);
            cardSign.Controls.Add(vCp);
            y = cardSign.Bottom + 22;

            // ==== 文档：标签页 + 圆角底板
            string[] tabTitles = new string[] {
                Loc("更新日志", "Changelog", "更新履歴"),
                Loc("版权声明", "Copyright notice", "著作権聲明"),
                Loc("用户许可协议", "License agreement", "使用許諾契約") };
            string[] tabFiles = new string[] { "CHANGELOG.txt", "COPYRIGHT.txt", "LICENSE.txt" };

            Panel tabBar = new Panel();
            tabBar.BackColor = Color.Transparent;
            tabBar.SetBounds(padX, y, cardW, 34);
            tabBar.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            body.Controls.Add(tabBar);

            Panel docCard = RoundedCard(body, padX, y + 42, cardW, 200);
            RichTextBox doc = new RichTextBox();
            doc.BorderStyle = BorderStyle.None;
            doc.ReadOnly = true;
            doc.BackColor = T_Card;
            doc.ForeColor = T_Text;
            doc.Font = new Font("Consolas", 9.5F);
            doc.DetectUrls = true;
            doc.SetBounds(14, 14, Math.Max(40, cardW - 28), 172);
            doc.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
            docCard.Controls.Add(doc);

            FlatBtn[] tabs = new FlatBtn[3];
            Action<int> selectTab = delegate (int idx)
            {
                for (int i = 0; i < tabs.Length; i++)
                {
                    bool on = (i == idx);
                    tabs[i].SetColors(on ? T_Accent : T_InputBg,
                                      on ? T_AccentHover : Blend(T_InputBg, T_Text, 0.06),
                                      Blend(T_Accent, Color.Black, 0.22),
                                      on ? Color.White : T_Text);
                    tabs[i].SetBorderColor(on ? T_Accent : T_Border);
                }
                string txt = About.LoadDoc(tabFiles[idx]);
                if (txt == null) txt = About.MissingDoc(tabFiles[idx]);
                doc.Text = txt.Replace("\r\n", "\n").Replace("\n", "\r\n");
                doc.SelectionStart = 0;
                doc.SelectionLength = 0;
            };

            for (int i = 0; i < 3; i++)
            {
                FlatBtn b = new FlatBtn();
                b.Text = tabTitles[i];
                b.Font = new Font(Font.FontFamily, 8.5F);
                b.Size = new Size(i == 0 ? 86 : 96, 32);
                b.Radius = 7;
                int idx = i;
                b.Click += delegate { selectTab(idx); };
                tabBar.Controls.Add(b);
                tabs[i] = b;
            }

            Action layout = delegate
            {
                int hh = page.ClientSize.Height;
                int ww = page.ClientSize.Width;
                int cw = ww - padX * 2 - 16;

                bClose.SetBounds(Math.Max(8, ww - 56), 20, 34, 34);
                bClose.BringToFront();

                body.SetBounds(0, 88, ww, Math.Max(120, hh - 88 - 16));

                // 卡片跟着变宽，右侧值右对齐
                cardSign.Width = cw;
                tabBar.Width = cw;
                docCard.Width = cw;

                int tabX = 0;
                foreach (FlatBtn b in tabs) { b.Left = tabX; tabX += b.Width + 8; }

                // 文档区高度：撑满剩余空间，但给底部留一点余量
                int docTop = y + 42;
                int docH = Math.Max(120, hh - 88 - docTop - 20);
                docCard.Height = docH;
                doc.SetBounds(14, 14, Math.Max(40, docCard.Width - 28), Math.Max(40, docH - 28));

                // 签名信息的值列跟着右移
                int vRight = cw - 16;
                int vw = Math.Min(240, Math.Max(120, cw / 2));
                vDev.SetBounds(vRight - vw, CardPadV + 14, vw, 22);
                mail.SetBounds(vRight - vw, CardPadV + RowH + 14, vw, 22);
                blog.SetBounds(vRight - vw, CardPadV + RowH * 2 + 14, vw, 22);
                vCp.SetBounds(vRight - vw, CardPadV + RowH * 3 + 14, vw, 22);

                // 滚动区总高度 = 内容底边 + 余量
                body.AutoScrollMinSize = new Size(0, docTop + docH + 24);
            };
            page.Resize += delegate { layout(); };

            OpenSlidePanel(page, pw);
            layout();
            selectTab(0);
            BeginInvoke((MethodInvoker)delegate { layout(); });
        }
        // ---------------------------------------------------- 第 1 步的辅助逻辑
        void AddSources(string[] paths)
        {
            int added = 0, skipped = 0;
            foreach (string path in paths)
            {
                try
                {
                    string full = System.IO.Path.GetFullPath(path);
                    bool isDir = Directory.Exists(full);
                    if (!isDir && !File.Exists(full)) { skipped++; continue; }
                    bool dup = false;
                    foreach (SourceItem s in sources)
                        if (string.Equals(s.Path, full, StringComparison.OrdinalIgnoreCase)) { dup = true; break; }
                    if (dup) { skipped++; continue; }
                    SourceItem item = new SourceItem();
                    item.Path = full;
                    item.IsFolder = isDir;
                    item.DestName = System.IO.Path.GetFileName(full.TrimEnd('\\', '/'));
                    if (string.IsNullOrEmpty(item.DestName)) { skipped++; continue; }
                    if (!isDir && string.Equals(item.DestName, "desktop.ini", StringComparison.OrdinalIgnoreCase)) { skipped++; continue; }
                    sources.Add(item);
                    added++;
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "无法添加：" + path + "\r\n" + ex.Message, Text);
                }
            }
            RefreshList();
            if (added > 0)
            {
                mainExeManual = null;
                RefreshMainLabel();
                RefreshIconPreview();
                if (Val(txtName).Length == 0 && txtName.Tag != null)
                {
                    string suggestion = SuggestName();
                    if (!string.IsNullOrEmpty(suggestion)) { txtName.ForeColor = Color.Black; txtName.Text = suggestion; }
                }
            }
            if (skipped > 0 && added == 0) MessageBox.Show(this, "所选项目已在列表中或无效。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        string SuggestName()
        {
            SourceItem m = CurrentMainExe();
            if (m != null) return System.IO.Path.GetFileNameWithoutExtension(m.DestName);
            if (sources.Count == 1 && sources[0].IsFolder) return sources[0].DestName;
            return "";
        }

        SourceItem CurrentMainExe()
        {
            if (mainExeManual != null && sources.Contains(mainExeManual)) return mainExeManual;
            return SetupBuilder.GuessMainExe(sources, Val(txtName));
        }

        void CycleMainExe()
        {
            List<SourceItem> exes = SetupBuilder.ExeItems(sources);
            if (exes.Count == 0)
            {
                MessageBox.Show(this, "列表中没有 .exe 程序文件。\r\n桌面快捷方式和开始菜单快捷方式需要指向一个 exe 程序。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            SourceItem cur = CurrentMainExe();
            int idx = exes.IndexOf(cur);
            mainExeManual = exes[(idx + 1) % exes.Count];
            RefreshMainLabel();
            RefreshIconPreview();
        }

        void RefreshMainLabel()
        {
            if (lnkMainExe == null) return;
            SourceItem m = CurrentMainExe();
            if (m == null) lnkMainExe.Text = "主程序：没有找到 .exe —— 不会创建程序快捷方式（点击此处重新检测）";
            else lnkMainExe.Text = "主程序（快捷方式将指向它）：" + m.DestName + "　[点击切换]";
        }

        void MoveItem(int dir)
        {
            if (lstSources == null) return;
            int i = lstSources.SelectedIndex, j = i + dir;
            if (i < 0 || j < 0 || j >= sources.Count) return;
            SourceItem t = sources[i]; sources[i] = sources[j]; sources[j] = t;
            RefreshList();
            lstSources.SelectedIndex = j;
        }

        /// <summary>新建一个铺满页面、自动换行、可纵向滚动的说明文字</summary>
        /// <summary>可换行的说明文字（高度由实际换行结果决定）</summary>
        Label Hint(Control parent, string text)
        {
            Label l = new Label();
            l.Text = text;
            l.AutoSize = false;
            l.Height = 22;
            l.ForeColor = Color.FromArgb(95, 105, 118);
            l.TextAlign = ContentAlignment.TopLeft;
            parent.Controls.Add(l);
            return l;
        }

        /// <summary>让标签按宽度自动计算换行后的高度</summary>
        static void FitHeight(Label l, int width)
        {
            if (l == null) return;
            l.Width = Math.Max(10, width);
            Size pref = TextRenderer.MeasureText(l.Text, l.Font, new Size(Math.Max(10, width), 2000), TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);
            l.Height = Math.Max(18, pref.Height + 4);
        }

        // ---------------------------------------------------- 第 1 步
        Label page0Hint;
        Panel page0Bottom;

        void BuildPage0(Panel p)
        {
            page0Hint = Hint(p, Tr("p0hint"));

            lstSources = new ListBox();
            lstSources.AllowDrop = true;
            lstSources.IntegralHeight = false;
            lstSources.HorizontalScrollbar = true;
            lstSources.BorderStyle = BorderStyle.None;
            lstSources.Margin = new Padding(0);
            lstSources.ItemHeight = 22;
            lstSources.DragEnter += delegate (object s, DragEventArgs e)
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy;
            };
            lstSources.DragDrop += delegate (object s, DragEventArgs e)
            {
                string[] files = (string[])e.Data.GetData(DataFormats.FileDrop);
                if (files != null) AddSources(files);
            };
            lstSources.SelectedIndexChanged += delegate { UpdateButtons(); };
            p.Controls.Add(lstSources);

            btnAddFile = NewBtn(Tr("addfile"));
            btnAddFile.Click += delegate
            {
                OpenFileDialog d = new OpenFileDialog();
                d.Title = Tr("addfile").Replace("...", "");
                d.Multiselect = true;
                d.Filter = "所有文件 (*.*)|*.*";
                if (d.ShowDialog(this) == DialogResult.OK) AddSources(d.FileNames);
            };
            p.Controls.Add(btnAddFile);

            btnAddFolder = NewBtn(Tr("addfolder"));
            btnAddFolder.Click += delegate
            {
                using (FolderBrowserDialog d = new FolderBrowserDialog())
                {
                    d.Description = Tr("addfolder").Replace("...", "");
                    if (d.ShowDialog(this) == DialogResult.OK) AddSources(new string[] { d.SelectedPath });
                }
            };
            p.Controls.Add(btnAddFolder);

            btnImport = NewBtn(Tr("import"));
            btnImport.Click += delegate { ImportProject(); };
            p.Controls.Add(btnImport);

            btnRemove = NewBtn(Tr("remove"));
            btnRemove.Click += delegate
            {
                int i = lstSources.SelectedIndex;
                if (i < 0) return;
                if (sources[i] == mainExeManual) mainExeManual = null;
                sources.RemoveAt(i);
                RefreshList();
                RefreshMainLabel();
            };
            p.Controls.Add(btnRemove);

            btnUp = NewBtn(Tr("up"));
            btnUp.Click += delegate { MoveItem(-1); };
            p.Controls.Add(btnUp);

            btnDown = NewBtn(Tr("down"));
            btnDown.Click += delegate { MoveItem(1); };
            p.Controls.Add(btnDown);

            page0Bottom = new Panel();
            lnkMainExe = new LinkLabel();
            lnkMainExe.Dock = DockStyle.Fill;
            lnkMainExe.TextAlign = ContentAlignment.MiddleLeft;
            lnkMainExe.LinkColor = Accent;
            lnkMainExe.LinkBehavior = LinkBehavior.HoverUnderline;
            lnkMainExe.LinkClicked += delegate
            {
                if (sources.Count == 0) { MessageBox.Show(this, "请先添加要打包的文件。", Text); return; }
                CycleMainExe();
            };
            page0Bottom.Controls.Add(lnkMainExe);
            p.Controls.Add(page0Bottom);

            p.Resize += delegate { LayoutPage0(p); };
            LayoutPage0(p);
            RefreshList();
            UpdateButtons();
        }

        /// <summary>第 1 步布局：左侧列表，右侧按钮竖排，底部显示主程序</summary>
        void LayoutPage0(Panel p)
        {
            if (lstSources == null || p.ClientSize.Width <= 0) return;
            int W = p.ClientSize.Width, H = p.ClientSize.Height;
            FitHeight(page0Hint, W);
            int hintH = page0Hint.Height + 14;
            int bottomH = 30;
            page0Bottom.SetBounds(0, Math.Max(0, H - bottomH), W, bottomH);
            const int btnW = 132, gap = 16, btnH = 38;
            int listW = Math.Max(200, W - btnW - gap);
            int listH = Math.Max(120, H - hintH - bottomH - 10);
            int x = listW + gap, y = hintH;
            lstSources.SetBounds(0, hintH, listW, listH);
            // 主操作两个，间距大一点，和次要操作分组
            btnAddFile.SetBounds(x, y, btnW, btnH); y += btnH + 8;
            btnAddFolder.SetBounds(x, y, btnW, btnH); y += btnH + 22;
            btnImport.SetBounds(x, y, btnW, btnH); y += btnH + 22;
            // 列表内操作
            btnRemove.SetBounds(x, y, btnW, btnH); y += btnH + 8;
            btnUp.SetBounds(x, y, btnW, btnH); y += btnH + 8;
            btnDown.SetBounds(x, y, btnW, btnH);
        }

        void UpdateButtons()
        {
            if (lstSources == null) return;
            int i = lstSources.SelectedIndex;
            btnRemove.Enabled = i >= 0;
            btnUp.Enabled = i > 0;
            btnDown.Enabled = i >= 0 && i < sources.Count - 1;
        }

        void RefreshList()
        {
            if (lstSources == null) return;
            object sel = lstSources.SelectedItem;
            lstSources.BeginUpdate();
            lstSources.Items.Clear();
            foreach (SourceItem s in sources) lstSources.Items.Add(s.Label);
            lstSources.EndUpdate();
            if (sel != null) { int i = lstSources.Items.IndexOf(sel); if (i >= 0) lstSources.SelectedIndex = i; }
            UpdateButtons();
        }

        // ---------------------------------------------------- 第 2 步
        Label page1Hint, page1Note, page1GroupLabel, page1FormatLabel;
        Panel page1GroupRow;

        void BuildPage1(Panel p)
        {
            page1Hint = Hint(p, "打包时会把下列选项写入安装程序，用户在安装时可以自行勾选：");

            chkDesktop = new CheckBox();
            chkDesktop.Text = "创建桌面快捷方式（安装时可选项，默认勾选）";
            chkDesktop.Checked = true;
            chkDesktop.AutoSize = true;
            p.Controls.Add(chkDesktop);

            chkStartMenu = new CheckBox();
            chkStartMenu.Text = "创建开始菜单快捷方式（同时创建“卸载 XXX”项）";
            chkStartMenu.Checked = true;
            chkStartMenu.AutoSize = true;
            chkStartMenu.CheckedChanged += delegate { if (txtGroup != null) txtGroup.Enabled = chkStartMenu.Checked; };
            p.Controls.Add(chkStartMenu);

            page1GroupLabel = Hint(p, "开始菜单文件夹名称（留空则使用软件名称）：");
            page1GroupLabel.ForeColor = Color.FromArgb(70, 80, 92);

            page1GroupRow = new Panel();
            txtGroup = new TextBox();
            txtGroup.Location = new Point(0, 2);
            txtGroup.Width = 360;
            page1GroupRow.Controls.Add(txtGroup);
            p.Controls.Add(page1GroupRow);

            page1FormatLabel = Hint(p, "输出类型：");
            page1FormatLabel.ForeColor = Color.FromArgb(70, 80, 92);
            cmbFormat = new ComboBox();
            cmbFormat.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbFormat.Items.Add("EXE 安装程序（Inno Setup，中文向导，可设置专属临时目录）");
            cmbFormat.Items.Add("MSI 安装包（Windows Installer，适合组策略/域部署）");
            cmbFormat.SelectedIndex = 0;
            p.Controls.Add(cmbFormat);

            page1Note = Hint(p, "说明：EXE 安装程序始终以管理员权限运行（安装到 Program Files），并使用专属临时目录（%ProgramData%\\InnoPack-Temp，不可写时用 C:\\InnoPack-Temp），结束后自动清理；MSI 安装包由 Windows Installer 接管安装与卸载。");
            page1Note.ForeColor = Color.FromArgb(60, 140, 90);

            p.Resize += delegate { LayoutPage1(p.ClientSize.Width); };
            p.PerformLayout();
        }

        // ---------------------------------------------------- 第 3 步
        Panel page2NameRow, page2IconRow, page2LicHeader;
        Label page2IconLabel, page2LicLabel, page2VerLabel;
        Button page2IconBox, page2IconPick, page2IconReset;
        LinkLabel page2Import;

        void BuildPage2(Panel p)
        {
            page2NameRow = new Panel();
            Label lblName = new Label();
            lblName.Text = "软件名称：";
            lblName.Location = new Point(0, 8);
            lblName.Size = new Size(76, 22);
            lblName.ForeColor = Color.FromArgb(70, 80, 92);
            page2NameRow.Controls.Add(lblName);

            txtName = new TextBox();
            txtName.Location = new Point(76, 6);
            txtName.Width = 240;
            txtName.ForeColor = T_Sub;
            txtName.Text = "例如：我的软件";
            txtName.Tag = "例如：我的软件";
            txtName.GotFocus += delegate { if (txtName.Text == (string)txtName.Tag) { txtName.Text = ""; txtName.ForeColor = T_Text; } };
            txtName.LostFocus += delegate { if (txtName.Text.Length == 0) { txtName.Text = (string)txtName.Tag; txtName.ForeColor = T_Sub; } };
            page2NameRow.Controls.Add(txtName);

            page2VerLabel = new Label();
            page2VerLabel.Text = "版本号：";
            page2VerLabel.Size = new Size(60, 22);
            page2VerLabel.ForeColor = Color.FromArgb(70, 80, 92);
            page2NameRow.Controls.Add(page2VerLabel);

            txtVersion = new TextBox();
            txtVersion.Text = "1.0.0";
            txtVersion.Size = new Size(90, 23);
            page2NameRow.Controls.Add(txtVersion);
            p.Controls.Add(page2NameRow);

            page2IconRow = new Panel();
            page2IconLabel = new Label();
            page2IconLabel.Text = "程序图标（.ico / .exe / .png，留空则使用默认图标）：";
            page2IconLabel.Location = new Point(0, 0);
            page2IconLabel.Size = new Size(420, 22);
            page2IconLabel.ForeColor = Color.FromArgb(70, 80, 92);
            page2IconRow.Controls.Add(page2IconLabel);

            page2IconBox = new Button();
            page2IconBox.Location = new Point(0, 26);
            page2IconBox.Size = new Size(76, 76);
            page2IconBox.BackColor = Color.White;
            page2IconBox.FlatStyle = FlatStyle.Flat;
            page2IconBox.FlatAppearance.BorderColor = Color.FromArgb(196, 204, 214);
            page2IconBox.Cursor = Cursors.Hand;
            page2IconBox.ImageAlign = ContentAlignment.MiddleCenter;
            page2IconBox.Click += delegate { BrowseIcon(); };
            page2IconRow.Controls.Add(page2IconBox);

            page2IconPick = NewBtn("选择图标...");
            page2IconPick.Size = new Size(104, 28);
            page2IconPick.Font = new Font(Font.FontFamily, 8.5F);
            page2IconPick.Click += delegate { BrowseIcon(); };
            page2IconRow.Controls.Add(page2IconPick);

            page2IconReset = NewBtn("恢复默认");
            page2IconReset.Size = new Size(104, 28);
            page2IconReset.Font = new Font(Font.FontFamily, 8.5F);
            page2IconReset.Click += delegate { iconPath = ""; RefreshIconPreview(); };
            page2IconRow.Controls.Add(page2IconReset);

            lblIconHint = new Label();
            lblIconHint.Size = new Size(320, 76);
            lblIconHint.ForeColor = Color.FromArgb(135, 145, 156);
            page2IconRow.Controls.Add(lblIconHint);
            p.Controls.Add(page2IconRow);

            page2LicHeader = new Panel();
            page2LicLabel = new Label();
            page2LicLabel.Text = "用户许可协议（安装时显示，用户必须接受才能继续；可留空）：";
            page2LicLabel.Location = new Point(0, 4);
            page2LicLabel.Size = new Size(500, 20);
            page2LicLabel.ForeColor = Color.FromArgb(70, 80, 92);
            page2LicHeader.Controls.Add(page2LicLabel);

            page2Import = new LinkLabel();
            page2Import.Text = "从文件导入 (.txt)";
            page2Import.AutoSize = true;
            page2Import.LinkColor = Accent;
            page2Import.Click += delegate { ImportLicense(); };
            page2LicHeader.Controls.Add(page2Import);
            p.Controls.Add(page2LicHeader);

            txtLicense = new TextBox();
            txtLicense.Multiline = true;
            txtLicense.ScrollBars = ScrollBars.Vertical;
            txtLicense.AcceptsReturn = true;
            txtLicense.Text = "版权所有。本软件按现状提供，不提供任何明示或暗示的担保。\r\n使用本软件即表示您同意以上条款。";
            p.Controls.Add(txtLicense);

            p.Resize += delegate { LayoutPage2(p.ClientSize.Width, p.ClientSize.Height); };
            p.PerformLayout();
        }

        void BrowseIcon()
        {
            OpenFileDialog d = new OpenFileDialog();
            d.Title = "选择程序图标";
            d.Filter = "图标/程序/图片 (*.ico;*.exe;*.png;*.bmp;*.jpg)|*.ico;*.exe;*.png;*.bmp;*.jpg|所有文件 (*.*)|*.*";
            if (d.ShowDialog(this) == DialogResult.OK)
            {
                iconPath = d.FileName;
                RefreshIconPreview();
            }
        }

        void RefreshIconPreview()
        {
            if (page2IconBox == null) return;
            Image img = null;
            if (!string.IsNullOrEmpty(iconPath)) img = IconTools.LoadPreviewIcon(iconPath, 64);
            if (img == null)
            {
                SourceItem m = CurrentMainExe();
                if (m != null) img = IconTools.LoadPreviewIcon(m.Path, 64);
            }
            if (img == null && this.Icon != null)
            {
                using (Bitmap b = this.Icon.ToBitmap()) img = new Bitmap(b, 40, 40);
            }
            page2IconBox.Image = img;
            if (lblIconHint != null)
                lblIconHint.Text = string.IsNullOrEmpty(iconPath)
                    ? "未选择图标：将使用主程序的图标作为安装程序图标。"
                    : "已选择：" + System.IO.Path.GetFileName(iconPath) + "\r\n打包时会自动生成多尺寸图标。";
        }

        void ImportLicense()
        {
            OpenFileDialog d = new OpenFileDialog();
            d.Title = "选择许可协议文本文件";
            d.Filter = "文本文件 (*.txt;*.md)|*.txt;*.md|所有文件 (*.*)|*.*";
            if (d.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                string text;
                using (FileStream fs = new FileStream(d.FileName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (StreamReader sr = new StreamReader(fs, true))
                    text = sr.ReadToEnd();
                txtLicense.Text = text;
            }
            catch (Exception ex) { MessageBox.Show(this, "读取文件失败：" + ex.Message, Text); }
        }

        // ---------------------------------------------------- 第 4 步
        readonly List<Panel> page3Rows = new List<Panel>();
        LinkLabel page3AutoCopyright;
        Label page3Hint;

        void BuildPage3(Panel p)
        {
            page3Hint = Hint(p, "以下信息会写入安装程序，以及“设置 - 应用”中显示的卸载条目：");
            txtPublisher = AddField(p, "开发者 / 发布者：", "例如：某某工作室");
            txtEmail = AddField(p, "电子邮箱：", "例如：support@example.com");
            txtCopyright = AddField(p, "版权信息：", "");
            txtPublisherUrl = AddField(p, "发布者网址：", "https://example.com");
            txtSupportUrl = AddField(p, "支持网址：", "https://example.com/support");

            page3AutoCopyright = new LinkLabel();
            page3AutoCopyright.Text = "自动生成版权信息";
            page3AutoCopyright.AutoSize = true;
            page3AutoCopyright.LinkColor = Accent;
            page3AutoCopyright.Click += delegate
            {
                string pub = Val(txtPublisher);
                txtCopyright.ForeColor = Color.Black;
                txtCopyright.Text = "Copyright © " + DateTime.Now.Year + (pub.Length > 0 ? " " + pub : "") + " 保留所有权利";
            };
            p.Controls.Add(page3AutoCopyright);

            p.Resize += delegate { LayoutPage3(p.ClientSize.Width); };
            p.PerformLayout();
        }

        /// <summary>添加一行“标签 + 输入框”</summary>
        TextBox AddField(Control parent, string caption, string placeholder)
        {
            Panel row = new Panel();
            Label l = new Label();
            l.Text = caption;
            l.Location = new Point(0, 7);
            l.Size = new Size(140, 22);
            l.ForeColor = Color.FromArgb(70, 80, 92);
            row.Controls.Add(l);
            TextBox box = TextBox(row, 144, 4, 320, placeholder);
            row.Resize += delegate { box.Width = Math.Max(150, row.Width - 146); };
            parent.Controls.Add(row);
            page3Rows.Add(row);
            return box;
        }

        // ---------------------------------------------------- 第 5 步
        Panel page4OutRow, page4StatusRow;
        Label page4OutLabel;

        void BuildPageBuild(Panel p)
        {
            page4OutRow = new Panel();
            page4OutLabel = new Label();
            page4OutLabel.Text = "输出目录：";
            page4OutLabel.Location = new Point(0, 8);
            page4OutLabel.Size = new Size(70, 22);
            page4OutLabel.ForeColor = Color.FromArgb(70, 80, 92);
            page4OutRow.Controls.Add(page4OutLabel);

            txtOutput = new TextBox();
            txtOutput.Location = new Point(74, 6);
            page4OutRow.Controls.Add(txtOutput);

            btnBrowseOutput = NewBtn("浏览...");
            btnBrowseOutput.Size = new Size(76, 25);
            btnBrowseOutput.Font = new Font(Font.FontFamily, 8.5F);
            btnBrowseOutput.Click += delegate { BrowseOutput(); };
            page4OutRow.Controls.Add(btnBrowseOutput);
            p.Controls.Add(page4OutRow);

            page4StatusRow = new Panel();
            progress = new ProgressBar();
            progress.Style = ProgressBarStyle.Marquee;
            progress.MarqueeAnimationSpeed = 0;
            progress.Location = new Point(0, 8);
            progress.Height = 18;
            page4StatusRow.Controls.Add(progress);

            btnOpenOut = NewBtn("打开输出目录");
            btnOpenOut.Size = new Size(108, 26);
            btnOpenOut.Font = new Font(Font.FontFamily, 8.5F);
            btnOpenOut.Visible = false;
            btnOpenOut.Click += delegate
            {
                string dir = builtSetup != null ? System.IO.Path.GetDirectoryName(builtSetup) : txtOutput.Text.Trim();
                if (!string.IsNullOrEmpty(builtSetup) && File.Exists(builtSetup)) RevealInExplorer(builtSetup);
                else if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) { try { Process.Start("explorer.exe", "\"" + dir + "\""); } catch { } }
            };
            page4StatusRow.Controls.Add(btnOpenOut);

            btnGetEnv = NewBtn("下载缺失环境");
            btnGetEnv.Size = new Size(128, 26);
            btnGetEnv.Font = new Font(Font.FontFamily, 8.5F);
            btnGetEnv.Visible = false;
            btnGetEnv.Click += delegate { DownloadMissing(); };
            page4StatusRow.Controls.Add(btnGetEnv);
            p.Controls.Add(page4StatusRow);

            txtLog = new TextBox();
            txtLog.Multiline = true;
            txtLog.ReadOnly = true;
            txtLog.ScrollBars = ScrollBars.Both;
            txtLog.WordWrap = false;
            txtLog.BackColor = Color.FromArgb(32, 36, 42);
            txtLog.ForeColor = Color.FromArgb(214, 224, 234);
            txtLog.BorderStyle = BorderStyle.None;
            txtLog.Font = new Font("Consolas", 9F);
            p.Controls.Add(txtLog);

            p.Resize += delegate { LayoutPageBuild(p.ClientSize.Width, p.ClientSize.Height); };
            p.PerformLayout();
        }

        // ---------------------------------------------------- 环境检测与在线下载
        public static string CompilerDir
        {
            get
            {
                try { return System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Application.ExecutablePath), "Compiler"); }
                catch { return null; }
            }
        }

        /// <summary>检查当前输出格式所需的环境，返回缺失项（null 表示齐全）</summary>
        bool NeedEnv(out DownloadItem item)
        {
            item = null;
            bool toMsi = cmbFormat.SelectedIndex == 1;
            if (toMsi)
            {
                if (SetupBuilder.FindWix() != null) return false;
                item = new DownloadItem();
                item.Name = "WiX Toolset（MSI 构建器）";
                item.Url = "https://github.com/wixtoolset/wix/releases/download/v7.0.1/wix-cli-x64.msi";
                item.SaveAs = "wix-cli-x64.msi";
                item.Kind = "wix";
                return true;
            }
            if (SetupBuilder.FindIscc() != null) return false;
            item = new DownloadItem();
            item.Name = "Inno Setup 编译器";
            item.Url = "https://github.com/jrsoftware/issrc/releases/download/is-6_7_4/innosetup-6.7.4.exe";
            item.SaveAs = "innosetup-6.7.4.exe";
            item.Kind = "inno";
            return true;
        }

        /// <summary>检测环境；缺失时询问并打开下载对话框。返回 true 表示环境已就绪</summary>
        bool DownloadMissing()
        {
            DownloadItem item;
            if (!NeedEnv(out item)) return true;

            string dir = CompilerDir;
            if (string.IsNullOrEmpty(dir))
            {
                MessageBox.Show(this, "无法确定程序目录，无法安装下载的环境。", Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
            DialogResult dr = MessageBox.Show(this,
                "本机缺少" + item.Name + "，请先下载安装后才能继续打包。\r\n\r\n" +
                "下载地址：" + item.Url + "\r\n\r\n是否现在下载？",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (dr != DialogResult.Yes) return false;

            using (DownloadForm f = new DownloadForm(item, dir))
            {
                f.ShowDialog(this);
                if (f.Success)
                {
                    Log("环境已就绪：" + f.InstalledPath);
                    btnGetEnv.Visible = false;
                }
                else
                {
                    Log("环境下载未完成：" + (f.Error == null ? "已取消" : f.Error.Message));
                }
            }
            DownloadItem again;
            bool ready = !NeedEnv(out again);
            btnGetEnv.Visible = !ready;
            return ready;
        }

        /// <summary>进入打包页时检测一次环境，缺失则提示下载</summary>
        void CheckEnvOnBuildPage()
        {
            DownloadItem item;
            bool missing = NeedEnv(out item);
            if (btnGetEnv != null) btnGetEnv.Visible = missing;
            if (missing) Log("提示：本机缺少" + item.Name + "，可点击“下载缺失环境”在线安装。");
        }

        void BrowseOutput()
        {
            using (FolderBrowserDialog d = new FolderBrowserDialog())
            {
                d.Description = "选择安装程序的输出目录";
                string cur = txtOutput.Text.Trim();
                if (cur.Length > 0 && Directory.Exists(cur)) d.SelectedPath = cur;
                if (d.ShowDialog(this) == DialogResult.OK) txtOutput.Text = d.SelectedPath;
            }
        }

        void PrepareOutputStep()
        {
            if (txtOutput.Text.Trim().Length == 0)
                ApplyDefaults(false);
            if (txtOutput.Text.Trim().Length == 0)
                txtOutput.Text = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Application.ExecutablePath), "输出");
        }

        void LayoutPage1(int W)
        {
            if (W <= 0) return;
            int y = 0;
                FitHeight(page1Hint, W); page1Hint.SetBounds(0, y, W, page1Hint.Height); y += page1Hint.Height + 10;
                chkDesktop.Location = new Point(2, y); y += 30;
                chkStartMenu.Location = new Point(2, y); y += 34;
                FitHeight(page1GroupLabel, W); page1GroupLabel.SetBounds(0, y, W, page1GroupLabel.Height); y += page1GroupLabel.Height + 6;
                page1GroupRow.SetBounds(0, y, W, 26); y += 34;
                FitHeight(page1FormatLabel, W); page1FormatLabel.SetBounds(0, y, W, page1FormatLabel.Height); y += page1FormatLabel.Height + 6;
                cmbFormat.SetBounds(0, y, Math.Max(320, Math.Min(560, W)), 24); y += 34;
                FitHeight(page1Note, W); page1Note.SetBounds(0, y + 6, W, page1Note.Height);
        }

        void LayoutPage2(int W, int H)
        {
            if (W <= 0) return;
                page2NameRow.SetBounds(0, 0, W, 34);
                page2VerLabel.Left = Math.Max(330, W - 160);
                txtVersion.Left = page2VerLabel.Right + 4;

                page2IconRow.SetBounds(0, 38, W, 104);
                page2IconPick.Location = new Point(86, 26);
                page2IconReset.Location = new Point(86, 62);
                lblIconHint.Location = new Point(202, 26);
                lblIconHint.Size = new Size(Math.Max(80, W - 204), 76);

                page2LicHeader.SetBounds(0, 148, W, 24);
                page2Import.Left = Math.Max(0, W - page2Import.Width);
                int licTop = 174;
                txtLicense.SetBounds(0, licTop, W, Math.Max(60, H - licTop));
        }

        void LayoutPage3(int W)
        {
            if (W <= 0) return;
            int y = 0;
                FitHeight(page3Hint, W); page3Hint.SetBounds(0, y, W, page3Hint.Height); y += page3Hint.Height + 10;
                foreach (Panel row in page3Rows) { row.SetBounds(0, y, W, 34); y += 38; }
                // “自动生成版权信息”放在版权行右侧
                Panel copyrightRow = page3Rows.Count > 2 ? page3Rows[2] : null;
                if (copyrightRow != null) page3AutoCopyright.Location = new Point(Math.Max(150, W - page3AutoCopyright.Width - 4), copyrightRow.Top + 8);
                page3AutoCopyright.BringToFront();
        }

        void LayoutPageBuild(int W, int H)
        {
            if (W <= 0) return;
                page4OutRow.SetBounds(0, 0, W, 34);
                btnBrowseOutput.Left = Math.Max(0, W - btnBrowseOutput.Width);
                txtOutput.Width = Math.Max(80, btnBrowseOutput.Left - 74 - 8);
                page4StatusRow.SetBounds(0, 38, W, 34);
                btnOpenOut.Left = Math.Max(0, W - btnOpenOut.Width);
                if (btnGetEnv != null) btnGetEnv.Left = Math.Max(0, W - btnGetEnv.Width - 116);
                progress.Width = Math.Max(60, W - 124);
                int logTop = 76;
                txtLog.SetBounds(0, logTop, W, Math.Max(60, H - logTop));
        }

        bool ValidateStep(int s)
        {
            if (s == 0)
            {
                if (sources.Count == 0)
                {
                    MessageBox.Show(this, "请至少添加一个要打包的文件或文件夹。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return false;
                }
                if (CurrentMainExe() == null)
                {
                    DialogResult dr = MessageBox.Show(this, "列表中没有 .exe 程序文件，安装后不会创建程序快捷方式。\r\n\r\n是否继续？", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                    if (dr != DialogResult.Yes) return false;
                }
                return true;
            }
            if (s == 2)
            {
                string name = Val(txtName);
                if (name.Length == 0)
                {
                    MessageBox.Show(this, "请输入软件名称。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    txtName.Focus();
                    return false;
                }
                if (name.IndexOfAny(new char[] { '\\', '/', ':', '*', '?', '"', '<', '>', '|' }) >= 0)
                {
                    MessageBox.Show(this, "软件名称不能包含这些字符： \\ / : * ? \" < > |", Text);
                    return false;
                }
                if (Val(txtVersion).Length == 0)
                {
                    MessageBox.Show(this, "请输入版本号。", Text);
                    return false;
                }
                return true;
            }
            if (s == 3)
            {
                string email = Val(txtEmail);
                if (email.Length > 0 && !Regex.IsMatch(email, @"^[^@\s]+@[^@\s]+\.[^@\s]+$"))
                {
                    MessageBox.Show(this, "电子邮箱格式不正确。", Text);
                    txtEmail.Focus();
                    return false;
                }
                return true;
            }
            return true;
        }

        // ---------------------------------------------------- 打包
        PackageRequest BuildRequest(string outputDir)
        {
            PackageRequest r = new PackageRequest();
            r.Sources = new List<SourceItem>(sources);
            r.DesktopIcon = chkDesktop.Checked;
            r.StartMenuIcon = chkStartMenu.Checked;
            r.IconPath = iconPath;
            r.AppName = Val(txtName);
            r.Version = Val(txtVersion);
            r.Publisher = Val(txtPublisher);
            r.Email = Val(txtEmail);
            r.Copyright = Val(txtCopyright);
            r.PublisherUrl = Val(txtPublisherUrl);
            r.SupportUrl = Val(txtSupportUrl);
            if (r.PublisherUrl.Length == 0 && r.SupportUrl.Length > 0) r.PublisherUrl = r.SupportUrl;
            if (r.SupportUrl.Length == 0 && r.PublisherUrl.Length > 0) r.SupportUrl = r.PublisherUrl;
            if (r.PublisherUrl.Length == 0 && r.Email.Length > 0) r.PublisherUrl = "mailto:" + r.Email;
            r.OutputDir = outputDir;
            string lic = txtLicense.Text;
            if (lic.Trim().Length > 0) r.LicenseRtf = SetupBuilder.BuildRtf(lic);
            SourceItem main = CurrentMainExe();
            r.MainExeName = main == null ? null : main.DestName;
            string group = Val(txtGroup);
            r.DefaultGroup = r.StartMenuIcon ? (group.Length == 0 ? r.AppName : group) : "";
            r.OutputBaseName = SetupBuilder.CleanFileName(r.AppName) + "_v" + r.Version + "_安装程序";
            SyncAdvanced();
            r.Adv = adv;
            r.Languages = new List<string>();
            if (chkLangZh.Checked) r.Languages.Add("chs");
            if (chkLangEn.Checked) r.Languages.Add("en");
            if (chkLangJa.Checked) r.Languages.Add("ja");
            if (r.Languages.Count == 0) r.Languages.Add("chs");
            return r;
        }

        /// <summary>把高级选项页的输入同步到 adv 对象</summary>
        void SyncAdvanced()
        {
            if (txtAdvDir == null) return;
            adv.DefaultDirName = txtAdvDir.Text.Trim();
            adv.Compression = txtAdvCompression.Text.Trim();
            adv.ArchitecturesAllowed = txtAdvArch.Text.Trim();
            adv.PrivilegesRequired = txtAdvPriv.Text.Trim();
            adv.WizardStyle = txtAdvWizard.Text.Trim();
            adv.OutputBaseFilename = txtAdvOutput.Text.Trim();
            adv.SolidCompression = Val2(cmbAdvSolid);
            adv.ChangesAssociations = Val2(cmbAdvAssoc);
            adv.CloseApplications = Val2(cmbAdvClose);
            adv.ExtraSetup = txtExtraSetup.Text;
            adv.ExtraFiles = txtExtraFiles.Text;
            adv.ExtraIcons = txtExtraIcons == null ? "" : txtExtraIcons.Text;
            adv.ExtraRun = txtExtraRun == null ? "" : txtExtraRun.Text;
            adv.ExtraRegistry = txtExtraRegistry == null ? "" : txtExtraRegistry.Text;
            adv.ExtraCode = txtExtraCode.Text;
        }

        static string Val2(ComboBox c)
        {
            return c == null || c.SelectedIndex <= 0 ? "" : c.SelectedItem.ToString();
        }

        void StartBuild()
        {
            if (building) return;
            if (!ValidateStep(0) || !ValidateStep(2) || !ValidateStep(3)) { ShowStep(2); return; }
            if (txtOutput.Text.Trim().Length == 0) PrepareOutputStep();
            string outDir = txtOutput.Text.Trim();
            try { Directory.CreateDirectory(outDir); }
            catch (Exception ex)
            {
                MessageBox.Show(this, "无法创建输出目录：" + ex.Message, Text);
                return;
            }
            bool toMsi = cmbFormat.SelectedIndex == 1;
            if (!toMsi && SetupBuilder.FindIscc() == null)
            {
                // 缺少 EXE 编译器：直接提供在线下载
                btnGetEnv.Visible = true;
                Log("未检测到 Inno Setup 编译器（ISCC.exe），已启用“下载缺失环境”。");
                if (!DownloadMissing()) return;
            }
            if (toMsi && SetupBuilder.FindWix() == null)
            {
                btnGetEnv.Visible = true;
                Log("未检测到 MSI 构建器（WiX），已启用“下载缺失环境”。");
                if (!DownloadMissing()) return;
            }
            string publisher = Val(txtPublisher), appName = Val(txtName);
            if (string.IsNullOrEmpty(appId) || appIdName != appName || appIdPublisher != publisher)
            {
                appId = SetupBuilder.AppIdFromName(appName, publisher);
                appIdName = appName;
                appIdPublisher = publisher;
            }
            PackageRequest r = BuildRequest(outDir);
            r.AppId = appId;

            building = true;
            btnNext.Enabled = false;
            btnPrev.Enabled = false;
            btnBrowseOutput.Enabled = false;
            txtOutput.Enabled = false;
            progress.MarqueeAnimationSpeed = 30;
            txtLog.Text = "";
            Log(toMsi ? "开始打包（MSI）……" : "开始打包（EXE）……");
            btnOpenOut.Visible = false;
            LayoutFooter();

            Thread t = new Thread(delegate ()
            {
                SetupBuilder sb2 = new SetupBuilder();
                SetupBuilder.BuildResult res = toMsi
                    ? sb2.BuildMsi(r, delegate (string line) { this.BeginInvoke((MethodInvoker)delegate { Log(line); }); })
                    : sb2.Build(r, delegate (string line) { this.BeginInvoke((MethodInvoker)delegate { Log(line); }); });
                this.BeginInvoke((MethodInvoker)delegate { BuildFinished(res); });
            });
            t.IsBackground = true;
            t.Start();
        }

        void Log(string s)
        {
            if (s == null) return;
            txtLog.AppendText(s + "\r\n");
        }

        void BuildFinished(SetupBuilder.BuildResult res)
        {
            building = false;
            progress.MarqueeAnimationSpeed = 0;
            btnNext.Enabled = true;
            btnPrev.Enabled = false;
            btnBrowseOutput.Enabled = true;
            txtOutput.Enabled = true;
            LayoutFooter();
            if (res.Success)
            {
                builtSetup = res.SetupExe;
                Log("");
                Log("==========================================");
                Log("打包成功！");
                Log("安装程序：" + res.SetupExe);
                Log("用户安装后，安装目录下会有 unins000.exe 卸载程序，");
                Log("并在“设置 - 应用”中登记，可随时卸载。");
                btnOpenOut.Visible = true;
                btnOpenOut.BringToFront();
                // 打包成功后直接打开安装程序所在目录并选中它（不运行程序、不弹询问框）
                RevealInExplorer(res.SetupExe);
            }
            else
            {
                Log("");
                Log("打包失败，请根据上方日志排查。");
                MessageBox.Show(this, "打包失败：\r\n\r\n" + LastLines(res.Log, 6) + "\r\n\r\n详细日志请查看程序窗口中的输出信息。", Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        /// <summary>
        /// 在资源管理器中打开文件所在目录并选中该文件（只打开文件夹，绝不运行程序）。
        /// </summary>
        static void RevealInExplorer(string file)
        {
            if (string.IsNullOrEmpty(file)) return;
            try
            {
                if (File.Exists(file))
                    Process.Start("explorer.exe", "/select,\"" + file + "\"");
                else
                {
                    string dir = System.IO.Path.GetDirectoryName(file);
                    if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                        Process.Start("explorer.exe", "\"" + dir + "\"");
                }
            }
            catch { }
        }

        static string LastLines(string s, int n)
        {
            if (string.IsNullOrEmpty(s)) return "（无输出）";
            string[] lines = s.Replace("\r\n", "\n").Split('\n');
            StringBuilder sb = new StringBuilder();
            int count = 0;
            for (int i = lines.Length - 1; i >= 0 && count < n; i--)
            {
                if (lines[i].Trim().Length == 0) continue;
                sb.Insert(0, lines[i] + "\r\n");
                count++;
            }
            return sb.ToString().TrimEnd();
        }

        void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            if (building)
            {
                DialogResult dr = MessageBox.Show(this, "正在打包中，确定要退出吗？", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (dr != DialogResult.Yes) e.Cancel = true;
            }
        }

        /// <summary>Esc 关闭滑入面板；面板打开时拦截其它快捷键，避免误触主界面</summary>
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (slideOpen)
            {
                if (e.KeyCode == Keys.Escape) { CloseSlidePanel(); e.Handled = true; return; }
            }
            base.OnKeyDown(e);
        }

    }

    static class Program
    {
        /// <summary>把设置里手动指定的编译器路径交给查找逻辑（CLI 模式也要用）</summary>
        static void ApplySavedCompilerPaths()
        {
            try
            {
                MainForm.AppSettings st = MainForm.LoadSettingsPublic();
                SetupBuilder.CustomIscc = st.IsccPath ?? "";
                SetupBuilder.CustomWixDll = st.WixDllPath ?? "";
                SetupBuilder.CustomDotnet = st.DotnetPath ?? "";
            }
            catch { }
        }

        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate (object s, ThreadExceptionEventArgs e)
            {
                MessageBox.Show("发生错误：\r\n" + e.Exception.Message, About.AppNameZh, MessageBoxButtons.OK, MessageBoxIcon.Error);
            };
            if (args.Length > 0 && args[0] == "--find-iscc")
            {
                ApplySavedCompilerPaths();
                string p = SetupBuilder.FindIscc();
                Console.WriteLine(p == null ? "" : p);
                return;
            }
            if (args.Length > 0 && args[0] == "--find-wix")
            {
                ApplySavedCompilerPaths();
                string[] w = SetupBuilder.FindWix();
                Console.WriteLine(w == null ? "" : (w[0] + " | " + w[1]));
                return;
            }
            if (args.Length > 0 && args[0] == "--build")
            {
                // 命令行模式（用于自动化测试）：InnoPack.exe --build 参数文件.xml
                //   <req name="软件名" version="1.0" output="D:\out" publisher="" email="" .../>
                //   <add path="D:\files" folder="true"/>
                //   <license>协议文本</license>
                Environment.Exit(RunCliBuild(args));
                return;
            }
            if (args.Length > 0 && args[0] == "--ui-shot")
            {
                // 调试用：把每个步骤页渲染成 PNG，便于检查界面与动画状态
                RunUiShot(args);
                return;
            }
            Application.Run(new MainForm());
        }

        /// <summary>调试用：等滑入动画真正走完</summary>
        static void WaitSlideDone(MainForm f)
        {
            for (int k = 0; k < 240; k++)
            {
                Application.DoEvents();
                System.Threading.Thread.Sleep(16);
                if (f.SlideDonePublic) break;
            }
            for (int k = 0; k < 10; k++) { Application.DoEvents(); System.Threading.Thread.Sleep(10); }
        }

        /// <summary>调试用：等关闭动画真正结束</summary>
        static void WaitSlideClosed(MainForm f)
        {
            for (int k = 0; k < 240; k++)
            {
                Application.DoEvents();
                System.Threading.Thread.Sleep(16);
                if (!f.SlideBusyPublic) break;
            }
            for (int k = 0; k < 6; k++) { Application.DoEvents(); System.Threading.Thread.Sleep(10); }
        }

        static void RunUiShot(string[] args)
        {
            string dir = args.Length > 1 ? args[1] : Path.GetTempPath();
            string theme = args.Length > 2 ? args[2] : "white";
            Directory.CreateDirectory(dir);
            MainForm f = new MainForm();
            f.SetThemePublic(theme);
            f.Show();
            f.Activate();
            Application.DoEvents();

            // 六个步骤页
            for (int i = 0; i < 6; i++)
            {
                f.GoStepPublic(i);
                Application.DoEvents();
                System.Threading.Thread.Sleep(420);
                Application.DoEvents();
                using (Bitmap b = new Bitmap(f.Width, f.Height))
                {
                    f.RenderFormPublic(b);
                    b.Save(Path.Combine(dir, "step" + i + "_" + theme + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                }
            }

            // 设置面板 / 关于面板（等到完全滑入再拍）
            f.GoStepPublic(0);
            Application.DoEvents();
            f.OpenSettingsPublic();
            WaitSlideDone(f);
            using (Bitmap b = new Bitmap(f.Width, f.Height))
            {
                f.RenderFormPublic(b);
                b.Save(Path.Combine(dir, "panel_settings_" + theme + ".png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            f.ClosePanelPublic();
            WaitSlideClosed(f);

            f.OpenAboutPublic();
            WaitSlideDone(f);
            using (Bitmap b = new Bitmap(f.Width, f.Height))
            {
                f.RenderFormPublic(b);
                b.Save(Path.Combine(dir, "panel_about_" + theme + ".png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            f.ClosePanelPublic();
            WaitSlideClosed(f);

            f.Close();
        }

        static int RunCliBuild(string[] args)
        {
            try
            {
                if (args.Length < 2) { Console.Error.WriteLine("缺少参数文件"); return 2; }
                // CLI 构建也要尊重设置里手动指定的编译器路径
                ApplySavedCompilerPaths();
                System.Xml.XmlDocument doc = new System.Xml.XmlDocument();
                doc.Load(args[1]);
                System.Xml.XmlElement rq = doc.DocumentElement;
                PackageRequest r = new PackageRequest();
                Func<string, string> a = delegate (string name)
                {
                    foreach (System.Xml.XmlAttribute at in rq.Attributes)
                        if (string.Equals(at.Name, name, StringComparison.OrdinalIgnoreCase))
                            return at.Value;
                    return null;
                };
                r.AppName = a("name");
                r.Version = a("version");
                r.Publisher = a("publisher");
                r.Email = a("email");
                r.Copyright = a("copyright");
                r.PublisherUrl = a("publisherUrl");
                r.SupportUrl = a("supportUrl");
                r.IconPath = a("icon");
                r.OutputDir = a("output");
                r.OutputBaseName = a("outname");
                if (string.IsNullOrEmpty(r.OutputBaseName))
                    r.OutputBaseName = SetupBuilder.CleanFileName(r.AppName ?? "Setup") + "_v" + (string.IsNullOrEmpty(r.Version) ? "1.0" : r.Version) + "_安装程序";
                r.RequireAdmin = a("privileges") == "admin" || a("requireadmin") == "true";
                r.MainExeName = a("mainexe");
                r.DefaultGroup = a("group");
                r.DesktopIcon = a("desktop") != "false";
                r.StartMenuIcon = a("startmenu") != "false";
                r.AppId = a("appid") ?? SetupBuilder.AppIdFromName(r.AppName, r.Publisher);
                foreach (System.Xml.XmlNode n in doc.SelectNodes("//add"))
                {
                    System.Xml.XmlElement e = (System.Xml.XmlElement)n;
                    SourceItem it = new SourceItem();
                    it.Path = e.GetAttribute("path");
                    it.IsFolder = e.GetAttribute("folder") == "true";
                    it.DestName = e.HasAttribute("dest") ? e.GetAttribute("dest") : Path.GetFileName(it.Path.TrimEnd('\\'));
                    r.Sources.Add(it);
                }
                // 高级选项（与界面“高级选项”页对应）
                r.Adv.DefaultDirName = a("defaultdirname") ?? "";
                r.Adv.Compression = a("compression") ?? "";
                r.Adv.SolidCompression = a("solid") ?? "";
                r.Adv.ArchitecturesAllowed = a("archallowed") ?? "";
                r.Adv.ArchitecturesInstallIn64BitMode = a("arch64") ?? "";
                r.Adv.PrivilegesRequired = a("privileges") ?? "";
                r.Adv.WizardStyle = a("wizardstyle") ?? "";
                r.Adv.OutputBaseFilename = a("outputbase") ?? "";
                r.Adv.ChangesAssociations = a("assoc") ?? "";
                r.Adv.ExtraSetup = a("extrasetup") ?? "";
                r.Adv.ExtraFiles = a("extrafiles") ?? "";
                r.Adv.ExtraCode = a("extracode") ?? "";
                string langs = a("langs");
                if (!string.IsNullOrEmpty(langs))
                {
                    r.Languages = new List<string>();
                    foreach (string lang in langs.Split(','))
                    {
                        string t = lang.Trim().ToLowerInvariant();
                        if (t.Length > 0) r.Languages.Add(t);
                    }
                    if (r.Languages.Count == 0) r.Languages.Add("chs");
                }
                System.Xml.XmlNode lic = doc.SelectSingleNode("//license");
                if (lic != null && lic.InnerText.Trim().Length > 0) r.LicenseRtf = SetupBuilder.BuildRtf(lic.InnerText);
                SetupBuilder sb2 = new SetupBuilder();
                bool toMsi = string.Equals(a("format"), "msi", StringComparison.OrdinalIgnoreCase);
                SetupBuilder.BuildResult res = toMsi
                    ? sb2.BuildMsi(r, delegate (string line) { Console.WriteLine(line); })
                    : sb2.Build(r, delegate (string line) { Console.WriteLine(line); });
                Console.WriteLine("SUCCESS=" + res.Success);
                Console.WriteLine("OUTPUT=" + res.SetupExe);
                Console.WriteLine("EXE=" + res.SetupExe);
                return res.Success ? 0 : 1;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                return 3;
            }
        }
    }
    public class DownloadItem
    {
        public string Name;     // 显示名
        public string Url;      // 下载地址
        public string SaveAs;   // 保存文件名
        public string Kind;     // inno / wix
    }

    /// <summary>下载对话框：进度条 + 速度曲线 + 实时速度/剩余时间，下载完成后自动安装</summary>
    public class DownloadForm : Form
    {
        readonly DownloadItem item;
        readonly string targetDir;
        readonly Label lblTitle, lblUrl, lblStatus;
        readonly ProgressBar bar;
        readonly Panel speedHost;
        readonly Button btnClose;
        readonly Queue<long> speeds = new Queue<long>();   // 最近 N 次采样速度（字节/秒）

        volatile bool cancelled;
        volatile bool finished;
        Exception error;
        string installedPath;

        public bool Success { get { return finished && error == null; } }
        public Exception Error { get { return error; } }
        public string InstalledPath { get { return installedPath; } }

        public DownloadForm(DownloadItem item, string targetDir)
        {
            this.item = item;
            this.targetDir = targetDir;
            Text = "下载 " + item.Name;
            AutoScaleMode = AutoScaleMode.None;
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(540, 250);
            FormClosing += delegate (object s, FormClosingEventArgs e)
            {
                if (!finished && !cancelled) { cancelled = true; e.Cancel = true; btnClose.Enabled = false; lblStatus.Text = "正在取消……"; }
            };

            lblTitle = new Label();
            lblTitle.Text = "正在下载" + item.Name;
            lblTitle.Font = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold);
            lblTitle.SetBounds(18, 14, 504, 26);
            Controls.Add(lblTitle);

            lblUrl = new Label();
            lblUrl.Text = item.Url;
            lblUrl.ForeColor = Color.FromArgb(125, 135, 145);
            lblUrl.AutoEllipsis = true;
            lblUrl.SetBounds(18, 42, 504, 18);
            Controls.Add(lblUrl);

            bar = new ProgressBar();
            bar.SetBounds(18, 68, 504, 22);
            bar.Minimum = 0;
            bar.Maximum = 100;
            Controls.Add(bar);

            speedHost = new Panel();
            speedHost.SetBounds(18, 98, 504, 54);
            speedHost.BackColor = Color.FromArgb(246, 248, 251);
            speedHost.Paint += SpeedPaint;
            Controls.Add(speedHost);

            lblStatus = new Label();
            lblStatus.Text = "准备中……";
            lblStatus.ForeColor = Color.FromArgb(70, 80, 92);
            lblStatus.SetBounds(18, 160, 504, 20);
            Controls.Add(lblStatus);

            btnClose = new Button();
            btnClose.Text = "取消";
            btnClose.SetBounds(432, 196, 90, 30);
            btnClose.Click += delegate
            {
                if (finished || error != null) { Close(); return; }
                cancelled = true;
                btnClose.Enabled = false;
                lblStatus.Text = "正在取消……";
            };
            Controls.Add(btnClose);
        }

        public void Start()
        {
            Thread t = new Thread(Run);
            t.IsBackground = true;
            t.Start();
        }

        void Ui(Action a)
        {
            if (IsDisposed) return;
            try { BeginInvoke(a); } catch { }
        }

        void SpeedPaint(object s, PaintEventArgs e)
        {
            long[] arr;
            lock (speeds) arr = speeds.ToArray();
            using (Pen line = new Pen(Color.FromArgb(214, 222, 232))) e.Graphics.DrawLine(line, 0, speedHost.Height - 1, speedHost.Width, speedHost.Height - 1);
            if (arr.Length == 0) return;
            long max = 1;
            foreach (long v in arr) if (v > max) max = v;
            int n = arr.Length;
            float w = speedHost.Width / (float)Math.Max(30, n);
            for (int i = 0; i < n; i++)
            {
                int h = (int)(arr[i] * (speedHost.Height - 4.0) / max);
                if (h < 1) h = 1;
                using (Brush b = new SolidBrush(Color.FromArgb(0, 120, 215)))
                    e.Graphics.FillRectangle(b, (n - 1 - i) * w, speedHost.Height - 2 - h, Math.Max(1f, w - 1), h);
            }
        }

        void Run()
        {
            string file = null;
            try
            {
                Directory.CreateDirectory(targetDir);
                file = Path.Combine(targetDir, item.SaveAs);
                if (File.Exists(file)) File.Delete(file);

                // 老系统默认 TLS1.0，GitHub/NuGet 早已禁用，这里强制开启 TLS1.2/1.3
                try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072 | (SecurityProtocolType)12288; } catch { }
                try { ServicePointManager.Expect100Continue = false; } catch { }
                try { ServicePointManager.DefaultConnectionLimit = 8; } catch { }
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(item.Url);
                req.UserAgent = "BYZCSetupMaker/1.0";
                req.Timeout = 20000;
                req.ReadWriteTimeout = 30000;
                req.AllowAutoRedirect = true;
                req.KeepAlive = false;
                req.Proxy = WebRequest.DefaultWebProxy;
                if (req.Proxy != null) req.Proxy.Credentials = CredentialCache.DefaultCredentials;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                    long total = resp.ContentLength;
                    long done = 0, lastBytes = 0;
                    DateTime last = DateTime.Now;
                    byte[] buf = new byte[131072];
                    using (Stream s = resp.GetResponseStream())
                    using (FileStream fs = new FileStream(file, FileMode.Create, FileAccess.Write))
                    {
                        int read;
                        while ((read = s.Read(buf, 0, buf.Length)) > 0)
                        {
                            if (cancelled) throw new OperationCanceledException("用户取消");
                            fs.Write(buf, 0, read);
                            done += read;
                            double ms = (DateTime.Now - last).TotalMilliseconds;
                            if (ms >= 300)
                            {
                                double speed = (done - lastBytes) / (ms / 1000.0);
                                lastBytes = done;
                                last = DateTime.Now;
                                long d = done, t2 = total;
                                lock (speeds) { speeds.Enqueue((long)speed); while (speeds.Count > 60) speeds.Dequeue(); }
                                Ui(delegate { UpdateProgress(d, t2, speed); });
                            }
                        }
                    }
                    Ui(delegate
                    {
                        bar.Style = ProgressBarStyle.Marquee;
                        lblStatus.Text = "下载完成，正在安装……";
                    });
                }

                installedPath = Install(file);
                finished = true;
                Ui(delegate
                {
                    bar.Style = ProgressBarStyle.Blocks;
                    bar.Value = 100;
                    lblStatus.Text = "完成，已就绪：" + installedPath;
                    lblStatus.ForeColor = Color.FromArgb(40, 140, 70);
                    btnClose.Text = "关闭";
                    btnClose.Enabled = true;
                });
            }
            catch (Exception ex)
            {
                error = ex;
                Ui(delegate
                {
                    bar.Style = ProgressBarStyle.Blocks;
                    lblStatus.Text = (ex is OperationCanceledException) ? "已取消" : ("失败：" + ex.Message);
                    lblStatus.ForeColor = Color.FromArgb(190, 40, 40);
                    btnClose.Text = "关闭";
                    btnClose.Enabled = true;
                });
            }
            finally
            {
                try { if (file != null && File.Exists(file)) File.Delete(file); } catch { }
            }
        }

        void UpdateProgress(long done, long total, double speed)
        {
            if (total > 0)
            {
                bar.Style = ProgressBarStyle.Blocks;
                bar.Value = (int)Math.Min(100, done * 100.0 / total);
            }
            string spd = speed > 0 ? FormatSize((long)speed) + "/s" : "-";
            string eta = (total > 0 && speed > 1) ? "剩余约 " + FormatTime((total - done) / speed) : "";
            lblStatus.Text = "已下载 " + FormatSize(done) + " / " + (total > 0 ? FormatSize(total) : "未知大小") + "   速度 " + spd + "   " + eta;
            speedHost.Invalidate();
        }

        static string FormatSize(long b)
        {
            if (b >= 1073741824L) return (b / 1073741824.0).ToString("0.00") + " GB";
            if (b >= 1048576L) return (b / 1048576.0).ToString("0.0") + " MB";
            if (b >= 1024L) return (b / 1024.0).ToString("0.0") + " KB";
            return b + " B";
        }

        static string FormatTime(double s)
        {
            if (s < 1) return "1 秒";
            if (s < 60) return ((int)s) + " 秒";
            if (s < 3600) return ((int)(s / 60)) + " 分 " + ((int)(s % 60)) + " 秒";
            return ((int)(s / 3600)) + " 小时";
        }

        string Install(string file)
        {
            if (item.Kind == "inno")
            {
                string dest = Path.Combine(targetDir, "InnoSetup");
                if (Directory.Exists(dest)) { try { Directory.Delete(dest, true); } catch { } }
                ProcessStartInfo psi = new ProcessStartInfo(file,
                    "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /DIR=\"" + dest + "\"");
                using (Process p = Process.Start(psi)) { p.WaitForExit(180000); }
                string iscc = Path.Combine(dest, "ISCC.exe");
                if (!File.Exists(iscc)) throw new IOException("Inno Setup 安装未完成，未找到 ISCC.exe");
                return iscc;
            }

            // WiX：GitHub 发布的是 wix-cli-x64.msi，直接静默安装到 Compiler\WiX
            string wixDir = Path.Combine(targetDir, "WiX");
            if (Directory.Exists(wixDir))
            {
                foreach (string sub in Directory.GetDirectories(wixDir)) { try { Directory.Delete(sub, true); } catch { } }
                foreach (string f2 in Directory.GetFiles(wixDir)) { try { File.Delete(f2); } catch { } }
            }
            else Directory.CreateDirectory(wixDir);
            ProcessStartInfo wi = new ProcessStartInfo("msiexec.exe",
                "/i \"" + file + "\" /qn /norestart INSTALLFOLDER=\"" + wixDir + "\"");
            using (Process p2 = Process.Start(wi)) { p2.WaitForExit(300000); }
            if (!File.Exists(Path.Combine(wixDir, "wix.dll"))) throw new IOException("WiX 安装未完成，未找到 wix.dll");
            return Path.Combine(wixDir, "wix.dll");
        }

        static void CopyDir(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (string f in Directory.GetFiles(from))
            {
                string low = f.ToLowerInvariant();
                if (low.Contains("win-arm64") || low.Contains("win-x86") || low.EndsWith(".pdb")) continue;
                File.Copy(f, Path.Combine(to, Path.GetFileName(f)), true);
            }
            foreach (string d in Directory.GetDirectories(from)) CopyDir(d, Path.Combine(to, Path.GetFileName(d)));
        }
    }

}




