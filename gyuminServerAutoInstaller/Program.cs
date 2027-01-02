using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

// 이 프로그램은 "modpack.json에 적힌 대로 맞추는 도구"입니다.
// 버전, 주소, 모드 목록은 전부 modpack.json에서 바꾸세요. 코드를 고칠 필요가 없습니다.
//
//   그냥 실행                       메뉴 (1: 설치/업데이트, 2: 원상복구)
//   modpack.json을 exe에 끌어다 놓기   링크 검사 + sha256 자동 입력 (관리자용)
//   --config <파일 또는 주소>          올리기 전의 modpack.json으로 시험 설치 (관리자용)

#region modpack.json 구조

public class FileItem
{
    public string name { get; set; }
    public string url { get; set; }
    public string mirrorUrl { get; set; }   // 선택: url이 안 될 때 쓸 예비 주소
    public string path { get; set; }        // mods에서는 생략 가능, files에서는 필수
    public string sha256 { get; set; }      // 선택: 적어 두면 내용까지 검사
    public string mode { get; set; }        // always(기본): 항상 맞춤 / once: 처음 한 번만 설치
}

public class ModpackConfig
{
    public string mcVersion { get; set; }
    public string neoForgeVersion { get; set; }
    public string neoForgeUrl { get; set; }         // 선택: 비우면 공식 주소 사용
    public string neoForgeSha256 { get; set; }      // 선택
    public string versionId { get; set; }           // 선택: versions 폴더 이름. 기본 neoforge-{버전}
    public int javaVersion { get; set; } = 21;
    public string javaUrl { get; set; }             // 선택: 비우면 Eclipse Temurin JRE 사용
    public string javaSha256 { get; set; }          // 선택
    public string profileName { get; set; } = "GyuminServer";
    public string profileIcon { get; set; }         // 선택: base64 PNG(128x128), 그 값이 담긴 파일의 https 주소, 또는 기본 아이콘 이름
    public string gameDirName { get; set; }         // 선택: 기본 _neoforge_{mcVersion}
    public int memoryMb { get; set; }               // 선택: 0이면 런처 기본값
    public bool downloadEnabled { get; set; } = true;   // false면 설치 차단 (서버를 운영하지 않을 때)
    public string disabledMessage { get; set; }     // 선택: 차단 중일 때 보여줄 문구
    public string notice { get; set; }              // 선택: 실행할 때 보여줄 공지
    public string minInstallerVersion { get; set; }     // 이보다 낮은 설치기는 실행 차단
    public string latestInstallerVersion { get; set; }  // 이보다 낮으면 안내만 표시
    public string installerUrl { get; set; }
    public List<FileItem> mods { get; set; } = new List<FileItem>();
    public List<FileItem> files { get; set; } = new List<FileItem>();
}

#endregion

#region 설치 기록 (.installer/state.json)

public class InstalledFile
{
    public string url { get; set; }
    public string sha256 { get; set; }
    public string mode { get; set; }
}

public class InstallState
{
    public string neoForgeVersionId { get; set; }   // 설치가 끝까지 성공한 버전만 기록
    public string javaArgs { get; set; }            // 설치기가 마지막으로 넣은 메모리 설정
    public Dictionary<string, InstalledFile> files { get; set; } = new Dictionary<string, InstalledFile>();
}

#endregion

/// <summary>원상복구에 쓰는 기록. 게임 폴더를 지워도 남도록 %LocalAppData%에 저장</summary>
public class UninstallRecord
{
    public List<string> gameDirs { get; set; } = new List<string>();     // .minecraft 안의 폴더 이름
    public List<string> addedFiles { get; set; } = new List<string>();   // NeoForge 설치로 새로 생긴 파일
}

/// <summary>사용자에게 그대로 보여줄 수 있는 오류</summary>
class InstallException : Exception
{
    public InstallException(string message, Exception inner = null) : base(message, inner) { }
}

/// <summary>실제로 설치할 파일 하나. Path는 게임 폴더 기준 상대 경로('/' 구분)</summary>
class PlannedFile
{
    public string Name, Path, Url, MirrorUrl, Sha256;
    public bool Once;
    public bool NeedsName;   // 주소만으로 파일명을 알 수 없어 서버에 물어봐야 함 (Path는 폴더)
    public string StagedPath, StagedSha256;
}

static class Program
{
    // ===== exe에 남는 값은 여기뿐입니다 =====
    static readonly string[] CONFIG_URLS =
    {
        "https://raw.githubusercontent.com/dukimi/gyuminserverDownloadServer/main/modpack.json"
    };
    static readonly Version INSTALLER_VERSION = new Version(2, 0, 0);
    const string PROFILE_KEY = "gyumin-server";
    // ======================================

    const string DEFAULT_NEOFORGE_URL = "https://maven.neoforged.net/releases/net/neoforged/neoforge/{0}/neoforge-{0}-installer.jar";
    const string DEFAULT_JAVA_URL = "https://api.adoptium.net/v3/binary/latest/{0}/ga/windows/x64/jre/hotspot/normal/eclipse";
    const string WORK_DIR = ".installer";
    static readonly string[] PROFILE_FILES = { "launcher_profiles.json", "launcher_profiles_microsoft_store.json" };
    static readonly string[] RESERVED_DIRS = { "assets", "bin", "config", "libraries", "logs", "mods", "resourcepacks",
                                               "runtime", "saves", "screenshots", "shaderpacks", "versions" };
    static readonly string[] LAUNCHER_PROCESSES = { "MinecraftLauncher", "Minecraft", "Minecraft.Gdk" };

    static readonly HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
    static readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
    static readonly UTF8Encoding utf8 = new UTF8Encoding(false);

    static int Main(string[] args) { return RunAsync(args).GetAwaiter().GetResult(); }

    static async Task<int> RunAsync(string[] args)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        http.DefaultRequestHeaders.UserAgent.ParseAdd("GyuminServerInstaller/" + INSTALLER_VERSION);
        Log.Open();

        int exitCode;
        try
        {
            Console.Title = "Minecraft GyuminServer NeoForge Modpack Installer v" + INSTALLER_VERSION;

            if (args.Length == 1 && File.Exists(args[0]))
                await CheckConfigFileAsync(args[0]);
            else if (args.Length == 2 && args[0] == "--config")
            {
                ShowBanner();
                await InstallAsync(new[] { args[1] });
            }
            else
                await ShowMenuAsync();
            exitCode = 0;
        }
        catch (InstallException ex)
        {
            Log.Line("\n[오류] " + ex.Message, ConsoleColor.Red);
            if (ex.InnerException != null) Log.FileOnly(ex.InnerException.ToString());
            exitCode = 1;
        }
        catch (Exception ex)
        {
            Log.Line("\n[오류] 예상하지 못한 문제가 발생했습니다: " + ex.Message, ConsoleColor.Red);
            Log.FileOnly(ex.ToString());
            exitCode = 1;
        }

        if (exitCode != 0 && Log.FilePath != null)
            Log.Line("자세한 기록: " + Log.FilePath, ConsoleColor.DarkGray);
        Pause("\n아무 키나 누르면 프로그램을 종료합니다...");
        return exitCode;
    }

    // ---------------------------------------------------------------- 메뉴

    static async Task ShowMenuAsync()
    {
        ShowBanner();
        MenuItem("1", "설치하기", "모드를 다운로드 후 설치합니다.", ConsoleColor.Green);
        MenuItem("2", "제거하기", "모드를 설치하기 전 상태로 되돌립니다", ConsoleColor.Yellow);
        MenuItem("0", "종료", "프로그램을 종료합니다.", ConsoleColor.Gray);
        Log.Line("  " + new string('-', 60), ConsoleColor.DarkGray);
        while (true)
        {
            string choice = Ask("\n  번호를 선택하세요 > ");
            if (choice == "1") { await InstallAsync(CONFIG_URLS); return; }
            if (choice == "2") { Uninstall(); return; }
            if (choice == "0" || choice == null) return;
        }
    }

    static void ShowBanner()
    {
        Log.Line("\n  " + new string('=', 60), ConsoleColor.DarkGray);
        Log.Line("   Minecraft NeoForge 규민서버용 모드 자동 설치기     v" + INSTALLER_VERSION, ConsoleColor.Cyan);
        Log.Line("  " + new string('=', 60) + "\n", ConsoleColor.DarkGray);
    }

    static void MenuItem(string key, string title, string description, ConsoleColor color)
    {
        Console.ForegroundColor = color;
        Console.Write($"   [{key}] {title}");
        Console.ResetColor();
        // 한글은 두 칸을 차지하므로 화면 너비로 계산해서 설명 위치를 맞춤
        int width = title.Sum(c => c >= 0x1100 ? 2 : 1);
        Console.ForegroundColor = ConsoleColor.DarkGray;
        Console.WriteLine(new string(' ', Math.Max(2, 20 - width)) + description);
        Console.ResetColor();
    }

    /// <summary>키 하나를 입력받음. 입력이 없으면 null</summary>
    static string Ask(string question)
    {
        Console.Write(question);
        if (Console.IsInputRedirected) return Console.ReadLine()?.Trim().ToLowerInvariant();
        char key = char.ToLowerInvariant(Console.ReadKey(true).KeyChar);
        Console.WriteLine(key);
        return key.ToString();
    }

    // ---------------------------------------------------------------- 설치 흐름

    static async Task InstallAsync(string[] configSources)
    {
        string mcDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft");
        List<string> profileFiles = PROFILE_FILES.Select(f => Path.Combine(mcDir, f)).Where(File.Exists).ToList();
        if (profileFiles.Count == 0)
            throw new InstallException("Minecraft 런처 정보를 찾을 수 없습니다.\nMinecraft 런처에서 게임을 1회 이상 켠 후 다시 실행하세요.");

        Log.Line("\n[1/4] 모드 정보를 불러오는 중...");
        ModpackConfig config = await FetchConfigAsync(configSources);
        if (!config.downloadEnabled)
        {
            Log.Line("\n[안내] " + (string.IsNullOrWhiteSpace(config.disabledMessage)
                ? "지금은 서버를 운영하지 않아 모드를 다운로드할 수 없습니다."
                : config.disabledMessage), ConsoleColor.Yellow);
            return; // 이미 설치된 파일은 건드리지 않음
        }
        List<PlannedFile> plan = BuildPlan(config);

        CheckInstallerVersion(config);
        if (!string.IsNullOrWhiteSpace(config.notice))
            Log.Line("\n[공지] " + config.notice + "\n", ConsoleColor.Yellow);

        string gameDir = Path.Combine(mcDir, config.gameDirName);
        string workDir = Path.Combine(gameDir, WORK_DIR);
        Log.Line($"  >> Minecraft {config.mcVersion} / NeoForge {config.neoForgeVersion} / 파일 {plan.Count}개");
        Pause("\n설치를 시작하려면 아무 키나 누르세요...");
        WaitUntilMinecraftClosed();

        Directory.CreateDirectory(workDir);
        UninstallRecord record = LoadRecord();
        AddUnique(record.gameDirs, config.gameDirName);
        SaveRecord(record);
        string statePath = Path.Combine(workDir, "state.json");
        InstallState state = LoadState(statePath);

        await ResolveNamesAsync(plan, state);

        Log.Line("\n[2/4] NeoForge 확인 중...");
        await EnsureNeoForgeAsync(config, mcDir, workDir, profileFiles, state, statePath);

        Log.Line("\n[3/4] 모드와 설정 파일 확인 중...");
        await SyncFilesAsync(plan, gameDir, workDir, state, statePath);
        CopyVanillaOptions(mcDir, gameDir);

        Log.Line("\n[4/4] 런처 프로필 설정 중...");
        string icon = await LoadIconAsync(config.profileIcon);
        UpdateProfiles(config, gameDir, profileFiles, state, icon);
        SaveState(statePath, state);

        Log.Line("\n===========================================================", ConsoleColor.Green);
        Log.Line(" 설치가 완료되었습니다! 아래처럼 눌러 플레이하세요.", ConsoleColor.Green);
        Log.Line($" Minecraft 런처 실행 -> [{config.profileName}] 선택 -> 플레이", ConsoleColor.Green);
        Log.Line("===========================================================", ConsoleColor.Green);
    }

    static void CheckInstallerVersion(ModpackConfig config)
    {
        Version required, latest;
        bool tooOld = Version.TryParse(config.minInstallerVersion ?? "", out required) && INSTALLER_VERSION < required;
        bool outdated = Version.TryParse(config.latestInstallerVersion ?? "", out latest) && INSTALLER_VERSION < latest;
        string link = string.IsNullOrEmpty(config.installerUrl) ? "" : "\n새 버전 받기: " + config.installerUrl;

        if (tooOld)
            throw new InstallException($"이 설치기({INSTALLER_VERSION})는 너무 오래되었습니다. {required} 이상이 필요합니다.{link}");
        if (outdated)
            Log.Line($"\n[안내] 새 설치기 {latest} 버전이 있습니다. 지금 버전으로도 계속할 수 있습니다.{link}", ConsoleColor.Yellow);
    }

    static void WaitUntilMinecraftClosed()
    {
        while (IsMinecraftRunning())
        {
            Log.Line("\n[경고] Minecraft 또는 런처가 실행 중입니다. 완전히 종료하세요.", ConsoleColor.Red);
            if (Console.IsInputRedirected) throw new InstallException("Minecraft가 실행 중이라 설치할 수 없습니다.");
            Pause("종료한 후 아무 키나 누르면 다시 확인합니다...");
        }
    }

    static bool IsMinecraftRunning()
    {
        if (LAUNCHER_PROCESSES.Any(n => Process.GetProcessesByName(n).Length > 0)) return true;

        // javaw는 다른 Java 프로그램도 쓰는 이름이라 창 제목까지 확인
        foreach (Process p in Process.GetProcessesByName("javaw"))
        {
            try { if (p.MainWindowTitle.StartsWith("Minecraft", StringComparison.OrdinalIgnoreCase)) return true; }
            catch (InvalidOperationException) { } // 확인하는 사이 종료된 프로세스
        }
        return false;
    }

    // ---------------------------------------------------------------- modpack.json

    static async Task<ModpackConfig> FetchConfigAsync(string[] sources)
    {
        var errors = new List<string>();
        foreach (string source in sources)
        {
            try
            {
                string text = File.Exists(source)
                    ? File.ReadAllText(source)
                    : utf8.GetString(await WithRetryAsync(() => http.GetByteArrayAsync(CheckUrl(source))));
                ModpackConfig config = ParseConfig(text);
                if (config.downloadEnabled) BuildPlan(config); // 내용이 잘못된 JSON이면 예비 주소로 넘어감
                return config;
            }
            catch (Exception ex)
            {
                errors.Add("  - " + ex.Message);
                Log.FileOnly(source + "\n" + ex);
            }
        }
        throw new InstallException("모드 정보(modpack.json)를 불러오지 못했습니다. 인터넷 연결을 확인하세요.\n" + string.Join("\n", errors));
    }

    static ModpackConfig ParseConfig(string text)
    {
        ModpackConfig config;
        try { config = json.Deserialize<ModpackConfig>(text.TrimStart('\uFEFF')); }
        catch (Exception ex) { throw new InstallException("modpack.json 형식이 잘못되었습니다: " + ex.Message, ex); }

        if (config == null || string.IsNullOrWhiteSpace(config.mcVersion) || string.IsNullOrWhiteSpace(config.neoForgeVersion))
            throw new InstallException("modpack.json에 mcVersion 또는 neoForgeVersion이 없습니다.");

        if (string.IsNullOrWhiteSpace(config.neoForgeUrl)) config.neoForgeUrl = string.Format(DEFAULT_NEOFORGE_URL, config.neoForgeVersion);
        if (string.IsNullOrWhiteSpace(config.javaUrl)) config.javaUrl = string.Format(DEFAULT_JAVA_URL, config.javaVersion);
        if (string.IsNullOrWhiteSpace(config.versionId)) config.versionId = "neoforge-" + config.neoForgeVersion;
        if (string.IsNullOrWhiteSpace(config.gameDirName)) config.gameDirName = "_neoforge_" + config.mcVersion;
        if (NormalizePath(config.versionId).Contains("/") || NormalizePath(config.gameDirName).Contains("/"))
            throw new InstallException("versionId와 gameDirName에는 폴더 이름 하나만 적을 수 있습니다.");
        // 원상복구 때 게임 폴더를 통째로 지우므로, 마인크래프트 기본 폴더 이름은 금지
        if (RESERVED_DIRS.Contains(config.gameDirName, StringComparer.OrdinalIgnoreCase))
            throw new InstallException("gameDirName에 쓸 수 없는 이름입니다: " + config.gameDirName);
        return config;
    }

    static List<PlannedFile> BuildPlan(ModpackConfig config)
    {
        var plan = new List<PlannedFile>();
        foreach (FileItem item in config.mods ?? new List<FileItem>()) plan.Add(ToPlanned(item, "mods/"));
        foreach (FileItem item in config.files ?? new List<FileItem>()) plan.Add(ToPlanned(item, null));

        if (plan.Count == 0) throw new InstallException("modpack.json에 설치할 파일이 없습니다.");
        CheckDuplicates(plan.Where(p => !p.NeedsName));
        return plan;
    }

    static void CheckDuplicates(IEnumerable<PlannedFile> plan)
    {
        var duplicate = plan.GroupBy(p => p.Path, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (duplicate != null) throw new InstallException("modpack.json에 같은 파일이 두 번 있습니다: " + duplicate.Key);
    }

    static PlannedFile ToPlanned(FileItem item, string defaultFolder)
    {
        string label = item.name ?? item.url ?? "(이름 없음)";
        if (string.IsNullOrWhiteSpace(item.url)) throw new InstallException($"[{label}] url이 없습니다.");
        Uri uri = CheckUrl(item.url);

        string path = string.IsNullOrWhiteSpace(item.path) ? defaultFolder : item.path;
        if (path == null) throw new InstallException($"[{label}] files 항목에는 path가 필요합니다.");
        // 폴더만 지정된 경우(mods 기본값 포함): 주소가 확장자로 끝나면 그 이름을, 아니면 서버에 물어봄
        bool needsName = false;
        if (path.EndsWith("/") || path.EndsWith("\\"))
        {
            string fromUrl = Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
            needsName = defaultFolder == "mods/"
                ? !fromUrl.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)
                : Path.GetExtension(fromUrl).Length == 0;
            path = path.Substring(0, path.Length - 1);
            if (!needsName) path += "/" + fromUrl;
        }
        path = NormalizePath(path);

        string mode = (item.mode ?? "always").Trim().ToLowerInvariant();
        if (mode != "always" && mode != "once") throw new InstallException($"[{label}] mode는 always 또는 once만 쓸 수 있습니다.");

        return new PlannedFile
        {
            Name = item.name ?? (needsName ? item.url : Path.GetFileName(path)),
            NeedsName = needsName,
            Path = path,
            Url = item.url,
            MirrorUrl = string.IsNullOrWhiteSpace(item.mirrorUrl) ? null : item.mirrorUrl,
            Sha256 = CleanHash(item.sha256),
            Once = mode == "once"
        };
    }

    /// <summary>주소에 파일명이 없는 항목의 실제 파일명을 정함</summary>
    static async Task ResolveNamesAsync(List<PlannedFile> plan, InstallState state)
    {
        foreach (PlannedFile file in plan.Where(f => f.NeedsName))
        {
            // 같은 주소로 설치한 적이 있으면 그때 이름을 그대로 사용 (서버에 다시 묻지 않음)
            string known = state.files.FirstOrDefault(p => p.Value.url == file.Url
                && p.Key.StartsWith(file.Path + "/", StringComparison.OrdinalIgnoreCase)).Key;
            if (known != null) file.Path = NormalizePath(known);
            else
            {
                string fileName;
                try { fileName = await WithRetryAsync(() => GetServerFileNameAsync(file.Url)); }
                catch (InstallException ex) when (file.MirrorUrl != null)
                {
                    Log.FileOnly(ex.ToString());
                    fileName = await WithRetryAsync(() => GetServerFileNameAsync(file.MirrorUrl));
                }
                catch (InstallException ex) { throw new InstallException($"[{file.Name}] {ex.Message}", ex); }

                // 서버도 이름을 알려주지 않으면 name을 사용
                if (fileName == null)
                {
                    // name이 없는 항목은 Name에 주소가 들어 있으므로 주소의 마지막 부분을 사용
                    string label = file.Name == file.Url ? new Uri(file.Url).AbsolutePath.TrimEnd('/').Split('/').Last() : file.Name;
                    fileName = SafeFileName(new string(label.Where(c => "<>:\"|?*/\\".IndexOf(c) < 0).ToArray()))
                               ?? HashText(file.Url).Substring(0, 12);
                }
                // NeoForge는 .jar 파일만 모드로 읽음
                if (file.Path.Equals("mods", StringComparison.OrdinalIgnoreCase) && !fileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                    fileName += ".jar";
                file.Path = NormalizePath(file.Path + "/" + fileName);
            }
            file.NeedsName = false;
        }
        CheckDuplicates(plan);
    }

    /// <summary>응답 헤더의 파일명, 없으면 리다이렉트된 최종 주소의 파일명. 둘 다 없으면 null</summary>
    static async Task<string> GetServerFileNameAsync(string url)
    {
        using (HttpResponseMessage response = await http.GetAsync(CheckUrl(url), HttpCompletionOption.ResponseHeadersRead))
        {
            if (!response.IsSuccessStatusCode) throw new HttpStatusException(response.StatusCode);
            var disposition = response.Content.Headers.ContentDisposition;
            string name = SafeFileName(disposition?.FileNameStar ?? disposition?.FileName);
            if (name != null) return name;

            string last = SafeFileName(Uri.UnescapeDataString(response.RequestMessage.RequestUri.AbsolutePath.Split('/').Last()));
            return last != null && Path.GetExtension(last).Length > 0 ? last : null;
        }
    }

    /// <summary>서버가 보낸 이름에서 경로와 Windows에서 못 쓰는 글자를 제거</summary>
    static string SafeFileName(string name)
    {
        if (name == null) return null;
        name = name.Trim().Trim('"').Replace('\\', '/').Split('/').Last();
        name = new string(name.Select(c => c < 32 || "<>:\"|?*".IndexOf(c) >= 0 ? '_' : c).ToArray()).Trim().TrimEnd('.', ' ');
        return name.Length == 0 ? null : name;
    }

    static string CleanHash(string hash)
    {
        if (string.IsNullOrWhiteSpace(hash)) return null;
        hash = hash.Trim().ToLowerInvariant();
        if (hash.Length != 64 || !hash.All(Uri.IsHexDigit)) throw new InstallException("sha256 값이 잘못되었습니다: " + hash);
        return hash;
    }

    static Uri CheckUrl(string url)
    {
        Uri uri;
        if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || !(uri.Scheme == "https" || (uri.Scheme == "http" && uri.IsLoopback)))
            throw new InstallException("https로 시작하는 올바른 주소가 아닙니다: " + url);
        return uri;
    }

    /// <summary>게임 폴더를 벗어나거나 Windows에서 쓸 수 없는 경로를 거부</summary>
    static string NormalizePath(string path)
    {
        string[] parts = path.Replace('\\', '/').Split('/');
        foreach (string part in parts)
        {
            bool bad = part.Length == 0 || part == "." || part == ".." || part.EndsWith(".") || part != part.Trim()
                       || part.Any(c => c < 32 || "<>:\"|?*".IndexOf(c) >= 0)
                       || part.Equals(WORK_DIR, StringComparison.OrdinalIgnoreCase);
            if (bad) throw new InstallException("사용할 수 없는 경로입니다: " + path);
        }
        return string.Join("/", parts);
    }

    static string FullPath(string gameDir, string relative)
    {
        return Path.Combine(gameDir, relative.Replace('/', Path.DirectorySeparatorChar));
    }

    // ---------------------------------------------------------------- NeoForge

    static async Task EnsureNeoForgeAsync(ModpackConfig config, string mcDir, string workDir, List<string> profileFiles, InstallState state, string statePath)
    {
        string versionJson = Path.Combine(mcDir, "versions", config.versionId, config.versionId + ".json");

        // 폴더만 보면 "설치하다 만 것"도 통과하므로, 끝까지 성공했다는 기록까지 확인
        if (state.neoForgeVersionId == config.versionId && File.Exists(versionJson))
        {
            Log.Line($"  >> {config.versionId} 이미 설치되어 있습니다.");
            return;
        }

        string javaDir = Path.Combine(workDir, "java");
        string javaZip = Path.Combine(workDir, "java.zip");
        string installerJar = Path.Combine(workDir, "neoforge-installer.jar");

        // 설치기 실행용 Java. 게임은 런처에 내장된 Java로 실행되므로 PC에 따로 설치하지 않고, 끝나면 지움
        Log.Line("  >> 설치에 필요한 Java를 받는 중... (PC에 설치되지 않으며, 끝나면 삭제됩니다)");
        await DownloadAsync(config.javaUrl, null, javaZip, CleanHash(config.javaSha256), true);
        DeleteDirectory(javaDir);
        ExtractZip(javaZip, javaDir);
        string javaExe = Directory.GetFiles(javaDir, "java.exe", SearchOption.AllDirectories).FirstOrDefault();
        if (javaExe == null) throw new InstallException("받은 Java 압축 파일에 java.exe가 없습니다. javaUrl을 확인하세요.");

        Log.Line("  >> NeoForge 설치 파일을 받는 중...");
        await DownloadAsync(config.neoForgeUrl, null, installerJar, CleanHash(config.neoForgeSha256), true);

        Log.Line("  >> NeoForge 설치 중... (몇 분 걸릴 수 있습니다. 창을 닫지 마세요)");
        // NeoForge 설치기는 기존 "NeoForge" 프로필을 덮어씀. 원래대로 되돌리고 서버 전용 프로필만 따로 추가
        Dictionary<string, byte[]> originals = profileFiles.ToDictionary(f => f, File.ReadAllBytes);
        HashSet<string> before = SnapshotSharedFiles(mcDir);
        int exitCode;
        try { exitCode = await RunProcessAsync(javaExe, $"-jar \"{installerJar}\" --installClient", workDir); }
        finally
        {
            foreach (var original in originals) WriteAtomic(original.Key, original.Value);
            UninstallRecord record = LoadRecord();
            foreach (string added in SnapshotSharedFiles(mcDir).Where(f => !before.Contains(f))) AddUnique(record.addedFiles, added);
            SaveRecord(record);
        }

        if (exitCode != 0 || !File.Exists(versionJson))
            throw new InstallException($"NeoForge 설치에 실패했습니다. (종료 코드 {exitCode})\n인터넷 연결을 확인하고 다시 실행하세요.");

        state.neoForgeVersionId = config.versionId;
        SaveState(statePath, state);
        Log.Line($"  >> {config.versionId} 설치 완료", ConsoleColor.Green);

        try { DeleteDirectory(javaDir); File.Delete(javaZip); File.Delete(installerJar); }
        catch (Exception ex) { Log.FileOnly("임시 파일 정리 실패: " + ex.Message); } // 남아도 문제없음
    }

    /// <summary>실행하면서 마지막 로그 한 줄과 경과 시간을 계속 갱신해 보여줌. 전체 로그는 install.log에 저장</summary>
    static async Task<int> RunProcessAsync(string exe, string arguments, string workingDir)
    {
        var psi = new ProcessStartInfo(exe, arguments)
        {
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        var recent = new Queue<string>();
        string last = "시작하는 중...";
        DataReceivedEventHandler onLine = (s, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            Log.FileOnly(e.Data);
            lock (recent)
            {
                last = e.Data.Trim();
                recent.Enqueue(last);
                if (recent.Count > 10) recent.Dequeue();
            }
        };
        using (var proc = new Process { StartInfo = psi })
        {
            proc.OutputDataReceived += onLine;
            proc.ErrorDataReceived += onLine;
            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            var watch = Stopwatch.StartNew();
            Task exited = Task.Run(() => proc.WaitForExit());
            for (int tick = 0; await Task.WhenAny(exited, Task.Delay(200)) != exited; tick++)
            {
                string line;
                lock (recent) line = last;
                Log.Status($"      {"|/-\\"[tick % 4]} {(int)watch.Elapsed.TotalMinutes:00}:{watch.Elapsed.Seconds:00}  {line}");
            }
            await exited;
            Log.ClearStatus();

            if (proc.ExitCode != 0)
                lock (recent)
                    foreach (string line in recent) Log.Line("      " + line, ConsoleColor.DarkGray);
            return proc.ExitCode;
        }
    }

    static void ExtractZip(string zipPath, string targetDir)
    {
        string root = Path.GetFullPath(targetDir) + Path.DirectorySeparatorChar;
        using (var stream = File.OpenRead(zipPath))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
        {
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                string target = Path.GetFullPath(Path.Combine(root, entry.FullName));
                if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InstallException("압축 파일에 잘못된 경로가 있습니다.");
                if (entry.FullName.EndsWith("/")) { Directory.CreateDirectory(target); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                using (var input = entry.Open())
                using (var output = File.Create(target)) input.CopyTo(output);
            }
        }
    }

    // ---------------------------------------------------------------- 모드 / 파일 맞추기

    static async Task SyncFilesAsync(List<PlannedFile> plan, string gameDir, string workDir, InstallState state, string statePath)
    {
        string stagingDir = Path.Combine(workDir, "staging");
        Directory.CreateDirectory(stagingDir);

        List<PlannedFile> needed = plan.Where(f => NeedsInstall(f, gameDir, state)).ToList();
        Log.Line($"  >> 최신 상태 {plan.Count - needed.Count}개 / 받을 파일 {needed.Count}개");

        // 1) 전부 임시 폴더에 먼저 받음. 하나라도 실패하면 기존 모드는 건드리지 않음
        var failed = new List<string>();
        for (int i = 0; i < needed.Count; i++)
        {
            PlannedFile file = needed[i];
            Log.Line($"  [{i + 1}/{needed.Count}] {file.Name}");
            file.StagedPath = Path.Combine(stagingDir, HashText(file.Url + "|" + file.Sha256));
            try
            {
                if (!File.Exists(file.StagedPath)) // 지난번에 받다 멈췄다면 받은 것은 재사용
                    await DownloadAsync(file.Url, file.MirrorUrl, file.StagedPath, file.Sha256, IsZipType(file.Path));
                file.StagedSha256 = HashFile(file.StagedPath);
            }
            catch (InstallException ex)
            {
                failed.Add($"  - {file.Name}: {ex.Message}");
                Log.FileOnly(ex.ToString());
            }
        }
        if (failed.Count > 0)
            throw new InstallException($"파일 {failed.Count}개를 받지 못해 설치를 중단했습니다. 기존 모드는 그대로 두었습니다.\n"
                + string.Join("\n", failed) + "\n다시 실행하면 받지 못한 파일만 이어서 받습니다.");

        // 2) 받은 파일 목록을 먼저 기록해 두면, 교체 중에 꺼져도 다음 실행 때 이어서 정리할 수 있음
        bool firstRun = state.files.Count == 0;
        var planned = new HashSet<string>(plan.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
        List<string> obsolete = state.files.Keys.Where(p => !planned.Contains(p)).ToList();
        foreach (PlannedFile f in needed) SetRecord(state, f, f.StagedSha256);
        foreach (PlannedFile f in plan.Except(needed))
        {
            string full = FullPath(gameDir, f.Path);
            InstalledFile old = FindRecord(state, f.Path);
            SetRecord(state, f, f.Once ? old?.sha256 : HashFile(full));
        }

        try
        {
            if (firstRun) BackupUnknownMods(gameDir, planned);
            SaveState(statePath, state);

            foreach (string path in obsolete)
            {
                string full = FullPath(gameDir, NormalizePath(path));
                if (state.files[path].mode != "once" && File.Exists(full)) // once 파일은 사용자 것이므로 남김
                {
                    File.Delete(full);
                    Log.Line($"  [제거] {path}", ConsoleColor.Yellow);
                }
                state.files.Remove(path);
            }
            foreach (PlannedFile file in needed)
            {
                string full = FullPath(gameDir, file.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(full));
                if (File.Exists(full)) File.Delete(full);
                File.Move(file.StagedPath, full);
            }
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            throw new InstallException("파일을 교체하지 못했습니다. Minecraft를 완전히 종료한 후 다시 실행하세요.\n" + ex.Message, ex);
        }
        SaveState(statePath, state);
        DeleteDirectory(stagingDir);

        List<string> extra = ListMods(gameDir).Where(m => !planned.Contains("mods/" + m)).ToList();
        if (extra.Count > 0)
            Log.Line($"  [안내] 직접 추가한 모드 {extra.Count}개는 그대로 두었습니다: {string.Join(", ", extra)}\n"
                + "         게임이 켜지지 않으면 이 모드부터 빼 보세요.", ConsoleColor.Yellow);
        Log.Line("  >> 모드와 설정 파일이 모두 최신입니다.", ConsoleColor.Green);
    }

    static bool NeedsInstall(PlannedFile file, string gameDir, InstallState state)
    {
        string full = FullPath(gameDir, file.Path);
        InstalledFile record = FindRecord(state, file.Path);

        if (file.Once) return record == null && !File.Exists(full);
        if (!File.Exists(full)) return true;
        if (file.Sha256 != null) return HashFile(full) != file.Sha256;
        // sha256이 없으면: 같은 주소에서 받았고, 그 뒤로 파일이 깨지지 않았는지 확인
        return record == null || record.url != file.Url || record.sha256 != HashFile(full);
    }

    static InstalledFile FindRecord(InstallState state, string path)
    {
        return state.files.FirstOrDefault(p => p.Key.Equals(path, StringComparison.OrdinalIgnoreCase)).Value;
    }

    static void SetRecord(InstallState state, PlannedFile file, string sha256)
    {
        foreach (string key in state.files.Keys.Where(k => k.Equals(file.Path, StringComparison.OrdinalIgnoreCase)).ToList())
            state.files.Remove(key);
        state.files[file.Path] = new InstalledFile { url = file.Url, sha256 = sha256, mode = file.Once ? "once" : "always" };
    }

    static IEnumerable<string> ListMods(string gameDir)
    {
        string modsDir = Path.Combine(gameDir, "mods");
        return Directory.Exists(modsDir) ? Directory.GetFiles(modsDir, "*.jar").Select(Path.GetFileName) : new string[0];
    }

    /// <summary>1.x 설치기가 남긴 구버전 모드가 새 모드와 겹치지 않도록, 첫 실행 때만 백업 폴더로 옮김</summary>
    static void BackupUnknownMods(string gameDir, HashSet<string> planned)
    {
        List<string> unknown = ListMods(gameDir).Where(m => !planned.Contains("mods/" + m)).ToList();
        if (unknown.Count == 0) return;

        string backupName = "mods_backup_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
        string backupDir = Path.Combine(gameDir, backupName);
        Directory.CreateDirectory(backupDir);
        foreach (string mod in unknown) File.Move(Path.Combine(gameDir, "mods", mod), Path.Combine(backupDir, mod));
        Log.Line($"  [안내] 목록에 없는 기존 모드 {unknown.Count}개를 {backupName} 폴더로 옮겼습니다.", ConsoleColor.Yellow);
    }

    static void CopyVanillaOptions(string mcDir, string gameDir)
    {
        string source = Path.Combine(mcDir, "options.txt"), target = Path.Combine(gameDir, "options.txt");
        if (File.Exists(target) || !File.Exists(source)) return;
        File.Copy(source, target);
        Log.Line("  >> 기존 게임 설정(options.txt)을 복사했습니다.");
    }

    // ---------------------------------------------------------------- 런처 프로필

    static void UpdateProfiles(ModpackConfig config, string gameDir, List<string> profileFiles, InstallState state, string icon)
    {
        string javaArgs = config.memoryMb > 0 ? $"-Xmx{LimitMemory(config.memoryMb)}M" : null;

        foreach (string file in profileFiles)
        {
            Dictionary<string, object> root;
            try { root = json.Deserialize<Dictionary<string, object>>(File.ReadAllText(file)); }
            catch (Exception ex) { throw new InstallException($"런처 프로필 파일을 읽지 못했습니다: {Path.GetFileName(file)}", ex); }
            if (root == null) root = new Dictionary<string, object>();

            var profiles = root.ContainsKey("profiles") ? root["profiles"] as Dictionary<string, object> : null;
            if (profiles == null) root["profiles"] = profiles = new Dictionary<string, object>();

            string now = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'");
            var profile = profiles.ContainsKey(PROFILE_KEY) ? profiles[PROFILE_KEY] as Dictionary<string, object> : null;
            bool isNew = profile == null;
            if (isNew)
                profiles[PROFILE_KEY] = profile = new Dictionary<string, object> { { "created", now }, { "type", "custom" }, { "icon", "Grass" } };

            profile["name"] = config.profileName;
            if (icon != null) profile["icon"] = icon; // 값이 없거나 잘못되면 기존 아이콘 유지
            profile["lastVersionId"] = config.versionId;
            profile["gameDir"] = gameDir;
            profile["lastUsed"] = now;

            // 사용자가 런처에서 직접 바꾼 메모리 설정은 덮어쓰지 않음
            string current = profile.ContainsKey("javaArgs") ? profile["javaArgs"] as string : null;
            if (isNew || current == state.javaArgs)
            {
                if (javaArgs != null) profile["javaArgs"] = javaArgs;
                else profile.Remove("javaArgs");
            }

            string backup = file + ".gyumin-backup";
            if (!File.Exists(backup)) File.Copy(file, backup); // 처음 상태 보관
            WriteAtomic(file, utf8.GetBytes(json.Serialize(root)));
        }
        state.javaArgs = javaArgs;
        Log.Line($"  >> [{config.profileName}] 프로필 준비 완료");
    }

    /// <summary>값이 주소이면 파일(base64 텍스트 또는 PNG)을 받아서 처리. 실패해도 설치는 계속</summary>
    static async Task<string> LoadIconAsync(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || !value.Trim().StartsWith("http", StringComparison.OrdinalIgnoreCase))
            return ResolveIcon(value);
        try
        {
            byte[] bytes = await WithRetryAsync(() => http.GetByteArrayAsync(CheckUrl(value.Trim())));
            bool isPng = bytes.Length > 4 && bytes[0] == 0x89 && bytes[1] == 'P';
            string content = isPng ? Convert.ToBase64String(bytes) : utf8.GetString(bytes).TrimStart('\uFEFF').Trim();
            // 파일 내용은 이미지여야 함 (짧은 글자가 아이콘 이름으로 처리되지 않도록)
            if (!content.StartsWith("iVBORw0KGgo") && !content.StartsWith("data:image/png;base64,"))
                return IconWarning("주소의 파일이 base64 PNG가 아닙니다.");
            return ResolveIcon(content);
        }
        catch (InstallException ex) { return IconWarning(ex.Message); }
    }

    /// <summary>profileIcon 값을 런처가 읽는 형식으로 바꿈. 쓸 수 없는 값이면 null</summary>
    static string ResolveIcon(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        value = value.Trim();

        const string PREFIX = "data:image/png;base64,";
        string data;
        if (value.StartsWith(PREFIX, StringComparison.OrdinalIgnoreCase)) data = value.Substring(PREFIX.Length);
        else if (value.StartsWith("iVBORw0KGgo")) data = value;     // 앞머리 없이 base64만 적은 PNG
        else if (value.Length <= 40 && value.All(c => char.IsLetterOrDigit(c) || c == '_')) return value; // 기본 아이콘 이름
        else return IconWarning("base64 PNG 값이 아닙니다.");

        byte[] png;
        try { png = Convert.FromBase64String(data); }
        catch (FormatException) { return IconWarning("base64 값이 잘렸거나 잘못되었습니다."); }

        // PNG 서명과 크기(16~23번째 바이트) 확인
        if (png.Length < 24 || png[0] != 0x89 || png[1] != 'P' || png[2] != 'N' || png[3] != 'G')
            return IconWarning("PNG 이미지가 아닙니다.");
        int width = (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19];
        int height = (png[20] << 24) | (png[21] << 16) | (png[22] << 8) | png[23];
        if (width != 128 || height != 128) return IconWarning($"크기가 128x128이어야 합니다. (현재 {width}x{height})");

        return PREFIX + Convert.ToBase64String(png);
    }

    static string IconWarning(string reason)
    {
        Log.Line("  [안내] 프로필 아이콘을 적용하지 못했습니다: " + reason, ConsoleColor.Yellow);
        return null;
    }

    /// <summary>PC 메모리의 절반을 넘지 않도록 제한 (최소 2GB)</summary>
    static int LimitMemory(int requestedMb)
    {
        try
        {
            var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
            if (GlobalMemoryStatusEx(ref status))
                return Math.Min(requestedMb, Math.Max(2048, (int)(status.ullTotalPhys / 1024 / 1024 / 2)));
        }
        catch (Exception ex) { Log.FileOnly("메모리 확인 실패: " + ex.Message); }
        return requestedMb;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);

    // ---------------------------------------------------------------- 원상복구

    static string RecordPath => Path.Combine(Log.Folder, "installed.json");

    static UninstallRecord LoadRecord()
    {
        if (!File.Exists(RecordPath)) return new UninstallRecord();
        try
        {
            UninstallRecord record = json.Deserialize<UninstallRecord>(File.ReadAllText(RecordPath)) ?? new UninstallRecord();
            if (record.gameDirs == null) record.gameDirs = new List<string>();
            if (record.addedFiles == null) record.addedFiles = new List<string>();
            return record;
        }
        catch (Exception ex)
        {
            Log.FileOnly("원상복구 기록이 손상되었습니다: " + ex.Message);
            return new UninstallRecord();
        }
    }

    static void SaveRecord(UninstallRecord record)
    {
        Directory.CreateDirectory(Log.Folder);
        WriteAtomic(RecordPath, utf8.GetBytes(json.Serialize(record)));
    }

    static void AddUnique(List<string> list, string value)
    {
        if (!list.Contains(value, StringComparer.OrdinalIgnoreCase)) list.Add(value);
    }

    /// <summary>NeoForge 설치기가 파일을 추가하는 libraries, versions 폴더의 파일 목록</summary>
    static HashSet<string> SnapshotSharedFiles(string mcDir)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string folder in new[] { "libraries", "versions" })
        {
            string root = Path.Combine(mcDir, folder);
            if (!Directory.Exists(root)) continue;
            foreach (string file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
                result.Add(file.Substring(mcDir.Length + 1).Replace('\\', '/'));
        }
        return result;
    }

    static void Uninstall()
    {
        string mcDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft");
        UninstallRecord record = LoadRecord();

        // 기록에 있는 폴더 + 설치 기록(.installer)이 남아 있는 폴더
        var names = new List<string>(record.gameDirs);
        if (Directory.Exists(mcDir))
            foreach (string dir in Directory.GetDirectories(mcDir))
                if (File.Exists(Path.Combine(dir, WORK_DIR, "state.json"))) AddUnique(names, Path.GetFileName(dir));
        names = names.Where(n => !string.IsNullOrWhiteSpace(n) && NormalizePath(n) == n && !n.Contains("/")
                                 && !RESERVED_DIRS.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
        List<string> gameDirs = names.Select(n => Path.Combine(mcDir, n)).Where(Directory.Exists).ToList();

        if (gameDirs.Count == 0 && record.addedFiles.Count == 0)
        {
            Log.Line("\n[안내] 되돌릴 설치 기록이 없습니다.", ConsoleColor.Yellow);
            return;
        }

        Log.Line("\n다음 항목을 삭제합니다.", ConsoleColor.Yellow);
        foreach (string dir in gameDirs) Log.Line("  - 게임 폴더 (모드, 설정, 직접 넣은 파일 포함): " + dir);
        Log.Line("  - 서버용 런처 프로필, 설치기가 추가한 NeoForge 파일");
        if (Ask("\n계속하시겠습니까? (Y/n): ") != "y") { Log.Line("취소했습니다."); return; }
        bool deleteWorlds = Ask("싱글플레이 월드와 스크린샷도 삭제할까요? (Y/n): ") == "y";
        WaitUntilMinecraftClosed();

        // 설치했던 NeoForge 버전
        var versions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string dir in gameDirs)
        {
            string id = LoadState(Path.Combine(dir, WORK_DIR, "state.json")).neoForgeVersionId;
            if (!string.IsNullOrEmpty(id) && NormalizePath(id) == id && !id.Contains("/")) versions.Add(id);
        }
        foreach (string file in record.addedFiles.Where(f => f.StartsWith("versions/")))
            versions.Add(file.Split('/')[1]);

        // 중간에 실패해도 다시 시도할 수 있도록 먼저 기록
        record.gameDirs = names;
        foreach (string id in versions) AddUnique(record.addedFiles, $"versions/{id}/{id}.json");
        SaveRecord(record);

        try
        {
            if (!deleteWorlds) BackupPersonalFiles(gameDirs);
            RemoveProfiles(mcDir, gameDirs);
            foreach (string dir in gameDirs) DeleteDirectory(dir);
            foreach (string id in versions) DeleteDirectory(Path.Combine(mcDir, "versions", NormalizePath(id)));
            RemoveLibraries(mcDir, record.addedFiles);
            File.Delete(RecordPath);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            throw new InstallException("파일을 삭제하지 못했습니다. Minecraft와 열려 있는 게임 폴더를 닫고 다시 실행하세요.\n" + ex.Message, ex);
        }
        Log.Line("\n삭제가 완료되었습니다.", ConsoleColor.Green);
    }

    static void BackupPersonalFiles(List<string> gameDirs)
    {
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string backupRoot = Path.Combine(desktop, "GyuminServer_backup_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        bool saved = false;
        foreach (string gameDir in gameDirs)
            foreach (string source in Directory.GetDirectories(gameDir))
            {
                string name = Path.GetFileName(source);
                bool personal = name == "saves" || name == "screenshots" || name.StartsWith("mods_backup_");
                if (!personal || !Directory.EnumerateFileSystemEntries(source).Any()) continue;
                CopyDirectory(source, Path.Combine(backupRoot, Path.GetFileName(gameDir), name));
                saved = true;
            }
        if (saved) Log.Line("  >> 개인 파일을 보관했습니다: " + backupRoot, ConsoleColor.Green);
    }

    // 바탕화면이 다른 드라이브일 수 있어 이동 대신 복사 (원본은 뒤에서 삭제)
    static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (string file in Directory.GetFiles(source)) File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        foreach (string dir in Directory.GetDirectories(source)) CopyDirectory(dir, Path.Combine(target, Path.GetFileName(dir)));
    }

    static void RemoveProfiles(string mcDir, List<string> gameDirs)
    {
        foreach (string file in PROFILE_FILES.Select(f => Path.Combine(mcDir, f)))
        {
            if (File.Exists(file))
            {
                Dictionary<string, object> root;
                try { root = json.Deserialize<Dictionary<string, object>>(File.ReadAllText(file)); }
                catch (Exception ex) { throw new InstallException($"런처 프로필 파일을 읽지 못했습니다: {Path.GetFileName(file)}", ex); }
                var profiles = root != null && root.ContainsKey("profiles") ? root["profiles"] as Dictionary<string, object> : null;
                if (profiles != null)
                {
                    profiles.Remove(PROFILE_KEY);
                    // 예전(1.x) 설치기가 게임 폴더를 바꿔 둔 프로필은 기본 폴더로 되돌림
                    foreach (var profile in profiles.Values.OfType<Dictionary<string, object>>())
                        if (profile.ContainsKey("gameDir") && gameDirs.Contains(profile["gameDir"] as string, StringComparer.OrdinalIgnoreCase))
                            profile.Remove("gameDir");
                    WriteAtomic(file, utf8.GetBytes(json.Serialize(root)));
                }
            }
            File.Delete(file + ".gyumin-backup");
        }
    }

    static void RemoveLibraries(string mcDir, List<string> addedFiles)
    {
        // 다른 Forge/NeoForge 버전이 남아 있으면 라이브러리를 함께 쓸 수 있으므로 지우지 않음
        string versionsDir = Path.Combine(mcDir, "versions");
        if (Directory.Exists(versionsDir) && Directory.GetDirectories(versionsDir)
                .Any(d => Path.GetFileName(d).IndexOf("forge", StringComparison.OrdinalIgnoreCase) >= 0))
        {
            Log.Line("  >> 다른 Forge/NeoForge 버전이 있어 공용 라이브러리는 남겨 둡니다.");
            return;
        }
        string libraries = Path.Combine(mcDir, "libraries");
        foreach (string relative in addedFiles.Where(f => f.StartsWith("libraries/")))
        {
            string full = FullPath(mcDir, NormalizePath(relative));
            if (!File.Exists(full)) continue;
            File.Delete(full);
            for (string dir = Path.GetDirectoryName(full);
                 dir.Length > libraries.Length && !Directory.EnumerateFileSystemEntries(dir).Any();
                 dir = Path.GetDirectoryName(dir))
                Directory.Delete(dir);
        }
    }

    // ---------------------------------------------------------------- 다운로드

    static async Task DownloadAsync(string url, string mirrorUrl, string savePath, string sha256, bool mustBeZip)
    {
        try { await WithRetryAsync(() => DownloadOnceAsync(url, savePath, sha256, mustBeZip)); }
        catch (InstallException ex) when (mirrorUrl != null)
        {
            Log.Line("      예비 주소로 다시 시도합니다. (" + ex.Message + ")", ConsoleColor.Yellow);
            await WithRetryAsync(() => DownloadOnceAsync(mirrorUrl, savePath, sha256, mustBeZip));
        }
    }

    /// <summary>.part 파일로 받고, 검사를 모두 통과했을 때만 최종 이름으로 바꿈</summary>
    static async Task<bool> DownloadOnceAsync(string url, string savePath, string sha256, bool mustBeZip)
    {
        string part = savePath + ".part";
        using (HttpResponseMessage response = await http.GetAsync(CheckUrl(url), HttpCompletionOption.ResponseHeadersRead))
        {
            if (!response.IsSuccessStatusCode) throw new HttpStatusException(response.StatusCode);
            long total = response.Content.Headers.ContentLength ?? -1, received = 0;

            using (Stream input = await response.Content.ReadAsStreamAsync())
            using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[81920];
                while (true)
                {
                    Task<int> read = input.ReadAsync(buffer, 0, buffer.Length);
                    if (!read.IsCompleted && await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(60))) != read)
                        throw new IOException("60초 동안 응답이 없습니다.");
                    int count = await read;
                    if (count == 0) break;
                    output.Write(buffer, 0, count);
                    received += count;
                    Log.Progress(received, total);
                }
            }
            Log.EndProgress();
            if (total >= 0 && received != total) throw new IOException("다운로드가 중간에 끊겼습니다.");
        }

        if (mustBeZip && !LooksLikeZip(part))
            throw new InstallException("받은 파일이 올바른 모드/압축 파일이 아닙니다. 웹페이지 주소가 아닌 직접 다운로드 링크인지 확인하세요.");
        if (sha256 != null && HashFile(part) != sha256)
            throw new InstallException("받은 파일의 sha256이 modpack.json과 다릅니다.");

        if (File.Exists(savePath)) File.Delete(savePath);
        File.Move(part, savePath);
        return true;
    }

    class HttpStatusException : Exception
    {
        public readonly bool Permanent;
        public HttpStatusException(HttpStatusCode code) : base($"서버 응답 오류 {(int)code}")
        {
            Permanent = code == HttpStatusCode.NotFound || code == HttpStatusCode.Gone || code == HttpStatusCode.Forbidden;
        }
    }

    static async Task<T> WithRetryAsync<T>(Func<Task<T>> action)
    {
        const int attempts = 3;
        for (int i = 1; ; i++)
        {
            string reason;
            try { return await action(); }
            catch (InstallException) { throw; } // 다시 해도 같은 결과인 오류
            catch (HttpStatusException ex) when (ex.Permanent) { throw new InstallException(ex.Message, ex); }
            catch (Exception ex) when (ex is HttpRequestException || ex is IOException || ex is WebException || ex is TaskCanceledException || ex is HttpStatusException)
            {
                reason = ex is TaskCanceledException ? "응답 시간 초과" : (ex.InnerException ?? ex).Message;
                Log.EndProgress();
                Log.FileOnly(ex.ToString());
                if (i == attempts) throw new InstallException("다운로드 실패: " + reason, ex);
            }
            Log.Line($"      다시 시도합니다 ({i}/{attempts - 1}): {reason}", ConsoleColor.Yellow);
            await Task.Delay(TimeSpan.FromSeconds(2 * i));
        }
    }

    // ---------------------------------------------------------------- 관리자용: 링크 검사 + sha256 입력

    static async Task CheckConfigFileAsync(string path)
    {
        Log.Line("[관리자용] modpack.json 검사: 모든 링크를 받아 보고 sha256을 채웁니다.", ConsoleColor.Cyan);
        string text = File.ReadAllText(path);
        List<PlannedFile> plan = BuildPlan(ParseConfig(text));
        var root = json.Deserialize<Dictionary<string, object>>(text.TrimStart('\uFEFF'));
        List<Dictionary<string, object>> entries = new[] { "mods", "files" }
            .Where(root.ContainsKey).Select(k => root[k]).OfType<ArrayList>()
            .SelectMany(list => list.Cast<Dictionary<string, object>>()).ToList();

        await ResolveNamesAsync(plan, new InstallState());

        string temp = Path.Combine(Path.GetTempPath(), "gyumin-check-" + Guid.NewGuid().ToString("N"));
        int failed = 0;
        try
        {
            for (int i = 0; i < plan.Count; i++) // plan과 entries는 같은 순서
            {
                PlannedFile file = plan[i];
                Log.Line($"  [{i + 1}/{plan.Count}] {file.Name} -> {file.Path}");
                try
                {
                    await DownloadAsync(file.Url, null, temp, null, IsZipType(file.Path));
                    string hash = HashFile(temp);
                    if (file.Sha256 != null && file.Sha256 != hash) Log.Line("      파일 내용이 바뀌어 sha256을 갱신합니다.", ConsoleColor.Yellow);
                    string key = entries[i].Keys.FirstOrDefault(k => k.Equals("sha256", StringComparison.OrdinalIgnoreCase)) ?? "sha256";
                    entries[i][key] = hash;
                }
                catch (InstallException ex)
                {
                    failed++;
                    Log.Line("      실패: " + ex.Message, ConsoleColor.Red);
                }
            }
        }
        finally { File.Delete(temp); File.Delete(temp + ".part"); }

        if (failed > 0) throw new InstallException($"링크 {failed}개에 문제가 있습니다. modpack.json은 바꾸지 않았습니다.");
        File.Copy(path, path + ".bak", true);
        var pretty = new StringBuilder();
        WriteJson(pretty, root, 0);
        WriteAtomic(path, utf8.GetBytes(pretty.Append("\n").ToString()));
        Log.Line("\n모든 링크가 정상입니다. 이 modpack.json을 GitHub에 올리면 됩니다.", ConsoleColor.Green);
    }

    static void WriteJson(StringBuilder sb, object value, int depth)
    {
        string pad = new string(' ', (depth + 1) * 2), end = new string(' ', depth * 2);
        if (value is Dictionary<string, object> map)
        {
            int i = 0;
            sb.Append("{\n");
            foreach (var pair in map)
            {
                sb.Append(pad).Append(Quote(pair.Key)).Append(": ");
                WriteJson(sb, pair.Value, depth + 1);
                sb.Append(++i < map.Count ? ",\n" : "\n");
            }
            sb.Append(end).Append("}");
        }
        else if (value is ArrayList list)
        {
            if (list.Count == 0) { sb.Append("[]"); return; }
            sb.Append("[\n");
            for (int i = 0; i < list.Count; i++)
            {
                sb.Append(pad);
                WriteJson(sb, list[i], depth + 1);
                sb.Append(i + 1 < list.Count ? ",\n" : "\n");
            }
            sb.Append(end).Append("]");
        }
        else if (value is string s) sb.Append(Quote(s));
        else sb.Append(json.Serialize(value));
    }

    static string Quote(string s)
    {
        var sb = new StringBuilder("\"");
        foreach (char c in s)
        {
            if (c == '"' || c == '\\') sb.Append('\\').Append(c);
            else if (c == '\n') sb.Append("\\n");
            else if (c < 32) sb.Append("\\u").Append(((int)c).ToString("x4"));
            else sb.Append(c);
        }
        return sb.Append('"').ToString();
    }

    // ---------------------------------------------------------------- 공통 도구

    static InstallState LoadState(string path)
    {
        if (!File.Exists(path)) return new InstallState();
        try
        {
            InstallState state = json.Deserialize<InstallState>(File.ReadAllText(path)) ?? new InstallState();
            if (state.files == null) state.files = new Dictionary<string, InstalledFile>();
            return state;
        }
        catch (Exception ex)
        {
            Log.FileOnly("설치 기록이 손상되어 새로 만듭니다: " + ex.Message);
            return new InstallState();
        }
    }

    static void SaveState(string path, InstallState state) { WriteAtomic(path, utf8.GetBytes(json.Serialize(state))); }

    /// <summary>쓰는 도중에 꺼져도 원본이 깨지지 않도록 임시 파일에 쓴 뒤 교체</summary>
    static void WriteAtomic(string path, byte[] data)
    {
        string temp = path + ".tmp";
        File.WriteAllBytes(temp, data);
        if (File.Exists(path)) File.Replace(temp, path, null);
        else File.Move(temp, path);
    }

    static void DeleteDirectory(string path) { if (Directory.Exists(path)) Directory.Delete(path, true); }

    static bool IsZipType(string path)
    {
        return path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
    }

    static bool LooksLikeZip(string path)
    {
        using (var s = File.OpenRead(path)) return s.ReadByte() == 'P' && s.ReadByte() == 'K';
    }

    static string HashFile(string path)
    {
        using (var sha = SHA256.Create())
        using (var s = File.OpenRead(path)) return ToHex(sha.ComputeHash(s));
    }

    static string HashText(string text)
    {
        using (var sha = SHA256.Create()) return ToHex(sha.ComputeHash(utf8.GetBytes(text)));
    }

    static string ToHex(byte[] bytes) { return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant(); }

    static void Pause(string message)
    {
        if (Console.IsInputRedirected) return;
        Console.WriteLine(message);
        Console.ReadKey(true);
    }
}

/// <summary>화면 출력과 로그 파일 기록</summary>
static class Log
{
    static readonly object gate = new object();
    static StreamWriter writer;
    static DateTime lastDraw;
    static bool drawing;
    public static string FilePath { get; private set; }
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GyuminServerInstaller");

    static int statusWidth;

    /// <summary>같은 줄을 덮어써서 상태 표시 (창 너비를 넘지 않게 자름)</summary>
    public static void Status(string text)
    {
        if (Console.IsOutputRedirected) return;
        int max;
        try { max = Console.WindowWidth - 1; } catch (IOException) { max = 79; }
        if (max < 20) max = 79; // 창 너비를 알 수 없는 환경
        var line = new StringBuilder();
        int width = 0;
        foreach (char c in text)
        {
            int w = c >= 0x1100 ? 2 : 1; // 한글 등은 두 칸
            if (width + w > max) break;
            line.Append(c < 32 ? ' ' : c);
            width += w;
        }
        Console.Write("\r" + line + new string(' ', Math.Max(0, statusWidth - width)));
        statusWidth = width;
    }

    public static void ClearStatus()
    {
        if (statusWidth == 0) return;
        Console.Write("\r" + new string(' ', statusWidth) + "\r");
        statusWidth = 0;
    }

    public static void Open()
    {
        try
        {
            string dir = Folder;
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "install.log");
            writer = new StreamWriter(path, false, new UTF8Encoding(false)) { AutoFlush = true };
            FilePath = path;
        }
        catch (Exception) { writer = null; } // 로그를 못 써도 설치는 진행
    }

    public static void Line(string text, ConsoleColor? color = null)
    {
        if (color.HasValue) Console.ForegroundColor = color.Value;
        Console.WriteLine(text);
        if (color.HasValue) Console.ResetColor();
        FileOnly(text);
    }

    public static void FileOnly(string text)
    {
        lock (gate) writer?.WriteLine($"{DateTime.Now:HH:mm:ss} {text}");
    }

    public static void Progress(long current, long total)
    {
        if (Console.IsOutputRedirected) return;
        if (current != total && (DateTime.UtcNow - lastDraw).TotalMilliseconds < 100) return;
        lastDraw = DateTime.UtcNow;
        drawing = true;

        double mb = current / 1048576.0;
        if (total <= 0) { Console.Write($"\r      {mb:F1} MB   "); return; }
        int percent = (int)Math.Min(100, current * 100 / total), filled = percent / 5;
        Console.Write($"\r      [{new string('#', filled)}{new string('-', 20 - filled)}] {percent,3}% ({mb:F1}/{total / 1048576.0:F1} MB)   ");
    }

    public static void EndProgress()
    {
        if (drawing) Console.WriteLine();
        drawing = false;
    }
}