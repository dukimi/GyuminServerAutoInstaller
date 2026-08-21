using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

public class ModItem
{
    public string name { get; set; }
    public string url { get; set; }
}

public class ModpackConfig
{
    public string mcVersion { get; set; } = "1.21.1";
    public List<ModItem> mods { get; set; } = new List<ModItem>();
}

class Program
{
    private static readonly HttpClient http = new HttpClient();
    private static readonly JavaScriptSerializer serializer = new JavaScriptSerializer();

    private const string MODPACK_JSON_URL = "https://www.dropbox.com/scl/fi/ee01mrb84bszn8njn5aoa/modpack.json?rlkey=2oa35q7vtqt9dvqxer60y6cj0&st=ebkjgv01&dl=1";

    static async Task Main(string[] args)
    {
        Console.Title = "Minecraft GyuminServer NeoForge Modpack Auto Installer v1.1.0";

        string mcBaseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft");

        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.WriteLine("==================================================");
        Console.WriteLine(" Minecraft NeoForge 모드 규민 서버용 자동 설치기");
        Console.WriteLine("==================================================");
        Console.ResetColor();

        // 인터넷 연결 상태 확인
        Console.WriteLine("\n[검사] 인터넷 연결 상태 확인 중...");
        if (!await IsInternetAvailableAsync())
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine("\n[오류] 인터넷에 연결되어 있지 않습니다.");
            Console.WriteLine("네트워크 연결 상태를 확인한 후 다시 실행하세요.");
            Console.ResetColor();
            Console.WriteLine("\n아무 키나 누르면 프로그램을 종료합니다...");
            Console.ReadKey(true);
            return;
        }

        // 마인크래프트 및 런처 실행 여부 확인
        Console.WriteLine("[검사] 런처 실행 여부 확인 중...");
        if (IsMinecraftRunning())
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine("\n[경고] Minecraft 또는 런처가 현재 실행 중입니다.");
            Console.WriteLine("Minecraft와 런처를 완전히 종료한 후 다시 실행하세요.");
            Console.ResetColor();
            Console.WriteLine("\n아무 키나 누르면 프로그램을 종료합니다...");
            Console.ReadKey(true);
            return;
        }

        if (!Directory.Exists(mcBaseDir))
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine("\n[경고] .minecraft 폴더를 찾을 수 없습니다.");
            Console.WriteLine("Minecraft 런처를 실행해 게임을 1회 이상 켠 후 다시 실행하세요.");
            Console.ResetColor();
            Console.WriteLine("\n아무 키나 누르면 프로그램을 종료합니다...");
            Console.ReadKey(true);
            return;
        }

        // 서버에서 modpack.json 가져오기
        Console.WriteLine("\n[1/5] 다운로드 할 모드 정보를 불러오는 중...");
        ModpackConfig config = await FetchModpackConfigAsync(MODPACK_JSON_URL);

        if (config == null || config.mods == null || config.mods.Count == 0)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine("  >> 모드 설정파일(modpack.json)을 불러오지 못했습니다.");
            Console.ResetColor();
            Console.ReadKey(true);
            return;
        }

        string mcVersion = string.IsNullOrEmpty(config.mcVersion) ? "1.21.1" : config.mcVersion;
        string customGameDir = Path.Combine(mcBaseDir, $"_neoforge_{mcVersion}");
        string customModsDir = Path.Combine(customGameDir, "mods");

        Console.WriteLine($"  >> Ver: {mcVersion} / {config.mods.Count}개 모드 다운로드 준비가 완료되었습니다.");
        Console.WriteLine("\n설치를 시작하려면 아무 키나 누르세요...");
        Console.ReadKey(true);

        // Java 검사 및 설치
        Console.WriteLine("\n[2/5] Java 설치 준비 중...");
        if (!IsJavaInstalled())
        {
            Console.WriteLine("  -> Java가 설치되어 있지 않습니다. Java 21 다운로드를 진행합니다.");
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine("  -> 아래 다운로드가 완료되면 \"관리자 권한 허용(예) -> Next -> Next -> Close\"를 눌러 설치를 진행하세요.");
            Console.ResetColor();
            await InstallJava21Async();
        }
        else
        {
            Console.WriteLine("  >> Java가 정상 설치되어 있습니다.");
        }

        // NeoForge 설치 상태 엄격한 검사 및 조건부 설치
        Console.WriteLine("\n[3/5] NeoForge 설치 상태 확인 중...");

        string versionsDir = Path.Combine(mcBaseDir, "versions");
        bool isNeoForgeInstalled = Directory.Exists(customGameDir) &&
                                  Directory.Exists(versionsDir) &&
                                  Directory.GetDirectories(versionsDir, "*neoforge*").Length > 0;

        if (isNeoForgeInstalled)
        {
            Console.WriteLine("  >> NeoForge_1.21.1 이미 설치되어 있습니다.");
        }
        else
        {
            Console.WriteLine("  >> NeoForge 설치가 필요합니다. 인스톨러 다운로드를 진행합니다.");
            await RunNeoForgeInstallerAsync();
        }

        // 게임 디렉터리 연동 및 설정 파일 복사
        Console.WriteLine($"\n[4/5] 게임 디렉터리 경로 설정 중... ({customGameDir})");
        SetGameDirectory(mcBaseDir, customGameDir);

        // JSON 기반 모드 다운로드 (진행 바 적용 및 구버전 정리)
        Console.WriteLine($"\n[5/5] 서버에서 모드 파일 다운로드 중...");
        await DownloadModsFromJsonAsync(customModsDir, config.mods);

        // 완료
        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine("\n===========================================================");
        Console.WriteLine(" 모든 모드 설치 및 기본 설정이 완료되었습니다!");
        Console.WriteLine("'Minecraft 기본 런처 실행 -> NeoForge 선택 -> 플레이'를 눌러 플레이하세요!");
        Console.WriteLine("===========================================================");
        Console.ResetColor();
        Console.WriteLine("아무 키나 누르면 설치 프로그램을 종료합니다...");
        Console.ReadKey(true);
    }

    // 인터넷 연결 확인 메서드
    static async Task<bool> IsInternetAvailableAsync()
    {
        try
        {
            using (var ping = new Ping())
            {
                var reply = await ping.SendPingAsync("8.8.8.8", 2000);
                return reply.Status == IPStatus.Success;
            }
        }
        catch
        {
            return false;
        }
    }

    // 마인크래프트 관련 프로세스 실행 여부 확인 메서드
    static bool IsMinecraftRunning()
    {
        string[] processNames = { "MinecraftLauncher", "Minecraft", "Minecraft.Gdk", "javaw" };

        foreach (string name in processNames)
        {
            if (Process.GetProcessesByName(name).Length > 0)
            {
                return true;
            }
        }
        return false;
    }

    static async Task<ModpackConfig> FetchModpackConfigAsync(string url)
    {
        try
        {
            string json = await http.GetStringAsync(url);
            return serializer.Deserialize<ModpackConfig>(json);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  >> 파일 읽기 오류: {ex.Message}");
            return null;
        }
    }

    static bool IsJavaInstalled()
    {
        try
        {
            var psi = new ProcessStartInfo("java", "-version")
            {
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using (var proc = Process.Start(psi))
            {
                if (proc == null) return false;
                proc.WaitForExit();
                return proc.ExitCode == 0;
            }
        }
        catch
        {
            return false;
        }
    }

    static async Task InstallJava21Async()
    {
        string javaUrl = "https://download.oracle.com/java/21/latest/jdk-21_windows-x64_bin.exe";
        string tempInstaller = Path.Combine(Path.GetTempPath(), "jdk-21_windows-x64_bin.exe");

        bool success = await DownloadFileWithProgressAsync(javaUrl, tempInstaller, "Java 21 Installer");

        if (success)
        {
            try
            {
                var psi = new ProcessStartInfo(tempInstaller)
                {
                    UseShellExecute = true,
                    Verb = "runas" // 관리자 권한(UAC) 승인 창 요청
                };

                using (var proc = Process.Start(psi))
                {
                    if (proc != null)
                    {
                        await Task.Run(() => proc.WaitForExit());
                    }
                }

                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine("\n===================================================");
                Console.WriteLine(">> Java 적용을 위해 프로그램 종료 후 설치파일을 다시 실행하세요.");
                Console.WriteLine(" ");
                Console.WriteLine("> Java 설치를 완료하고 다시 실행한 이후에도 이 문구가 반복해서 뜬다면");
                Console.WriteLine("> 시스템 재시작 후 다시 실행하세요.");
                Console.WriteLine("===================================================");
                Console.ResetColor();
                Console.WriteLine("아무 키나 누르면 프로그램을 종료합니다...");
                Console.ReadKey(true);
                Environment.Exit(0);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // UAC 창에서 사용자가 '아니요'를 눌렀을 때 처리
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine("\n  >> [오류] 관리자 권한 승인(UAC)이 거부되었습니다. 관리자 권한을 허용해야 정상적으로 설치됩니다.");
                Console.ResetColor();
                Console.WriteLine("아무 키나 누르면 프로그램을 종료합니다...");
                Console.ReadKey(true);
                Environment.Exit(0);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  >> Java 21 실행 실패: {ex.Message}");
                Console.ReadKey(true);
                Environment.Exit(0);
            }
        }
    }

    static async Task RunNeoForgeInstallerAsync()
    {
        string neoForgeInstallerUrl = "https://maven.neoforged.net/releases/net/neoforged/neoforge/21.1.248/neoforge-21.1.248-installer.jar";
        string tempJar = Path.Combine(Path.GetTempPath(), "neoforge-installer.jar");

        bool success = await DownloadFileWithProgressAsync(neoForgeInstallerUrl, tempJar, "NeoForge Installer");

        if (success)
        {
            try
            {
                var psi = new ProcessStartInfo("java", $"-jar \"{tempJar}\" --installClient")
                {
                    UseShellExecute = false,
                    CreateNoWindow = false
                };

                using (var proc = Process.Start(psi))
                {
                    if (proc != null)
                    {
                        await Task.Run(() => proc.WaitForExit());
                        Console.WriteLine("  >> NeoForge 설치가 완료되었습니다.");
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  >> NeoForge 실행 실패: {ex.Message}");
                Console.ReadKey(true);
                Environment.Exit(0);
            }
        }
    }

    static void SetGameDirectory(string mcDir, string customGameDir)
    {
        try
        {
            if (!Directory.Exists(customGameDir)) Directory.CreateDirectory(customGameDir);

            // options.txt 파일 복사 처리
            string sourceOptions = Path.Combine(mcDir, "options.txt");
            string destOptions = Path.Combine(customGameDir, "options.txt");

            if (File.Exists(destOptions))
            {
                Console.WriteLine("  >> options.txt가 이미 존재하여 설정을 유지합니다.");
            }
            else if (File.Exists(sourceOptions))
            {
                File.Copy(sourceOptions, destOptions, false);
                Console.WriteLine("  >> 기존 options.txt 설정 파일을 기본값 설정으로 복사했습니다.");
            }
            else
            {
                Console.WriteLine("  >> options.txt 파일이 없어 기본값 설정 복사를 건너뜁니다.");
            }

            // launcher_profiles.json 프로필 경로 연동
            string profilesPath = Path.Combine(mcDir, "launcher_profiles.json");
            if (!File.Exists(profilesPath)) return;

            string jsonText = File.ReadAllText(profilesPath);
            var rootNode = serializer.Deserialize<Dictionary<string, object>>(jsonText);

            if (rootNode != null && rootNode.ContainsKey("profiles") && rootNode["profiles"] is Dictionary<string, object> profiles)
            {
                bool isUpdated = false;

                foreach (var profilePair in profiles)
                {
                    if (profilePair.Value is Dictionary<string, object> profile)
                    {
                        string lastVersion = profile.ContainsKey("lastVersionId") ? profile["lastVersionId"]?.ToString()?.ToLower() : null;
                        string name = profile.ContainsKey("name") ? profile["name"]?.ToString()?.ToLower() : null;

                        if ((lastVersion != null && (lastVersion.Contains("neoforge") || lastVersion.Contains("forge"))) ||
                            (name != null && (name.Contains("neoforge") || name.Contains("forge"))))
                        {
                            profile["gameDir"] = customGameDir;
                            isUpdated = true;
                            Console.WriteLine($"  >> [{profile["name"]}] 게임 디렉터리 연동 완료");
                        }
                    }
                }

                if (isUpdated)
                {
                    string updatedJson = serializer.Serialize(rootNode);
                    File.WriteAllText(profilesPath, updatedJson);
                    Console.WriteLine("  >> launcher_profiles.json 저장 완료");
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  >> 게임 디렉터리 및 설정 처리 실패: {ex.Message}");
            Console.ReadKey(true);
            Environment.Exit(0);
        }
    }

    static async Task DownloadModsFromJsonAsync(string targetModsDir, List<ModItem> mods)
    {
        if (!Directory.Exists(targetModsDir)) Directory.CreateDirectory(targetModsDir);

        // 서버 JSON에서 제공하는 최신 파일명(Key)과 URL(Value) 매핑 생성
        var serverModFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in mods)
        {
            if (string.IsNullOrEmpty(mod.url)) continue;
            try
            {
                string fileName = Path.GetFileName(new Uri(mod.url).AbsolutePath);
                if (!string.IsNullOrEmpty(fileName) && !serverModFiles.ContainsKey(fileName))
                {
                    serverModFiles.Add(fileName, mod.url);
                }
            }
            catch { }
        }

        // [구버전/불필요 모드 삭제] 로컬 mods 폴더의 .jar 파일 검사
        string[] localFiles = Directory.GetFiles(targetModsDir, "*.jar");
        foreach (string localFilePath in localFiles)
        {
            string localFileName = Path.GetFileName(localFilePath);

            // 서버 목록에 없는 파일이라면 (구버전이거나 삭제된 모드)
            if (!serverModFiles.ContainsKey(localFileName))
            {
                try
                {
                    File.Delete(localFilePath);
                    Console.ForegroundColor = ConsoleColor.Yellow;
                    Console.WriteLine($"  [구버전/제거] {localFileName} 파일을 삭제했습니다.");
                    Console.ResetColor();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"  >> 구버전 파일 삭제 실패 ({localFileName}): {ex.Message}");
                }
            }
        }

        // [최신 모드 다운로드] 서버 목록을 순회하며 없는 파일만 받기
        for (int i = 0; i < mods.Count; i++)
        {
            var mod = mods[i];
            if (string.IsNullOrEmpty(mod.url)) continue;

            try
            {
                string fileName = Path.GetFileName(new Uri(mod.url).AbsolutePath);
                string savePath = Path.Combine(targetModsDir, fileName);

                // 같은 이름의 파일이 이미 존재하면 최신 버전이 설치되어 있는 것이므로 건너뜀
                if (File.Exists(savePath))
                {
                    Console.WriteLine($"  [{i + 1}/{mods.Count}] {mod.name} : 이미 최신 버전이 존재합니다.");
                    continue;
                }

                // 파일이 없으면 (새 모드 or 구버전 삭제 후 새 버전 설치) 다운로드 진행
                string label = $"[{i + 1}/{mods.Count}] {mod.name}";
                await DownloadFileWithProgressAsync(mod.url, savePath, label);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  >> {mod.name} 처리 중 오류 발생: {ex.Message}");
            }
        }
    }

    static async Task<bool> DownloadFileWithProgressAsync(string url, string savePath, string label)
    {
        try
        {
            using (var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
            {
                response.EnsureSuccessStatusCode();

                long? totalBytes = response.Content.Headers.ContentLength;

                using (var stream = await response.Content.ReadAsStreamAsync())
                using (var fileStream = new FileStream(savePath, FileMode.Create, FileAccess.Write, FileShare.None, 8192, true))
                {
                    byte[] buffer = new byte[8192];
                    long totalBytesRead = 0;
                    int bytesRead;

                    while ((bytesRead = await stream.ReadAsync(buffer, 0, buffer.Length)) > 0)
                    {
                        await fileStream.WriteAsync(buffer, 0, bytesRead);
                        totalBytesRead += bytesRead;

                        if (totalBytes.HasValue && totalBytes.Value > 0)
                        {
                            double progress = (double)totalBytesRead / totalBytes.Value * 100;
                            DrawProgressBar((int)progress, label, totalBytesRead, totalBytes.Value);
                        }
                        else
                        {
                            double mbRead = totalBytesRead / (1024.0 * 1024.0);
                            Console.Write($"\r  >> {label} 다운로드 중... ({mbRead:F1} MB)");
                        }
                    }
                }
            }
            Console.WriteLine();
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"\n  >> {label} 다운로드 실패: {ex.Message}");
            return false;
        }
    }

    static void DrawProgressBar(int progress, string label, long currentBytes, long totalBytes)
    {
        int totalBlocks = 20;
        int filledBlocks = (int)Math.Round((progress / 100.0) * totalBlocks);
        string bar = new string('#', filledBlocks) + new string('-', totalBlocks - filledBlocks);

        double currentMB = currentBytes / (1024.0 * 1024.0);
        double totalMB = totalBytes / (1024.0 * 1024.0);

        Console.Write($"\r  [{bar}] {progress,3}% ({currentMB:F1}MB/{totalMB:F1}MB) - {label}");
    }
}
