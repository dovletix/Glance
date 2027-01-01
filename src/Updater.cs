using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Glance
{
    public sealed class UpdateStatus
    {
        public string State = "";
        public string Latest = "";
        public string Notes = "";
        public string Error = "";
        public DateTime CheckedUtc = DateTime.MinValue;
    }

    public sealed class Updater
    {
        const string ReleaseApi = "https://api.github.com/repos/" + AppMeta.Repo + "/releases/latest";
        const string DownloadPrefix = AppMeta.RepoUrl + "/releases/download/";
        static readonly TimeSpan CheckInterval = TimeSpan.FromHours(12);

        readonly object gate = new object();
        readonly UpdateStatus status = new UpdateStatus();
        Release release;
        DateTime lastCheckStartedUtc;

        public event Action Changed;

        public UpdateStatus GetStatus()
        {
            lock (gate)
            {
                return new UpdateStatus
                {
                    State = status.State,
                    Latest = status.Latest,
                    Notes = status.Notes,
                    Error = status.Error,
                    CheckedUtc = status.CheckedUtc
                };
            }
        }

        public void CheckInBackground()
        {
            lock (gate)
            {
                if (IsBusy()) return;
                BeginCheck(DateTime.UtcNow);
            }
            StartCheckThread();
        }

        public void AutoUpdateTick(AppSettings settings)
        {
            if (settings == null || !settings.AutoUpdate) return;

            bool install;
            lock (gate)
            {
                if (IsBusy()) return;
                install = status.State == "available";
                if (!install)
                {
                    DateTime now = DateTime.UtcNow;
                    if (now - settings.LastUpdateCheckUtc < CheckInterval ||
                        now - lastCheckStartedUtc < CheckInterval)
                        return;
                    settings.LastUpdateCheckUtc = now;
                    BeginCheck(now);
                }
            }

            if (install)
            {
                InstallInBackground(null);
                return;
            }

            settings.Save();
            StartCheckThread(delegate
            {
                if (settings.AutoUpdate) InstallInBackground(null);
            });
        }

        void BeginCheck(DateTime now)
        {
            lastCheckStartedUtc = now;
            status.State = "checking";
            status.Error = "";
        }

        void StartCheckThread(Action onAvailable = null)
        {
            NotifyChanged();
            StartThread(delegate
            {
                CheckLatest();
                if (onAvailable != null && GetStatus().State == "available") onAvailable();
            });
        }

        bool IsBusy()
        {
            return status.State == "checking" || status.State == "downloading" || status.State == "installing";
        }

        void CheckLatest()
        {
            Release found = null;
            string error = "";
            try
            {
                using (HttpClient http = CreateClient(TimeSpan.FromSeconds(30)))
                using (HttpResponseMessage response = http.GetAsync(ReleaseApi).GetAwaiter().GetResult())
                {
                    if (response.StatusCode == HttpStatusCode.NotFound)
                        throw new InvalidDataException("на GitHub пока нет опубликованных версий.");
                    response.EnsureSuccessStatusCode();
                    found = ParseRelease(response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
                }
            }
            catch (InvalidDataException ex) { error = ex.Message; }
            catch (Exception ex)
            {
                AppLog.Write("update check " + ex.Message);
                error = "не удалось получить данные с GitHub.";
            }

            lock (gate)
            {
                release = found;
                status.CheckedUtc = DateTime.UtcNow;
                status.Error = error.Length == 0 ? "" : "Не удалось проверить обновления: " + error;
                status.Latest = found == null ? "" : found.Tag;
                status.Notes = found == null ? "" : found.Notes;
                status.State = found == null ? "error" :
                    IsNewer(found.Version, AppMeta.CurrentVersion) ? "available" : "uptodate";
            }
            NotifyChanged();
        }

        static Release ParseRelease(string json)
        {
            Dictionary<string, object> root;
            try { root = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json); }
            catch (ArgumentException) { throw new InvalidDataException("GitHub вернул некорректный ответ."); }
            catch (InvalidOperationException) { throw new InvalidDataException("GitHub вернул некорректный ответ."); }
            if (root == null) throw new InvalidDataException("GitHub вернул пустой ответ.");

            string tag = ReadString(root, "tag_name");
            Version version;
            if (!Regex.IsMatch(tag, @"\A[vV]?[0-9]+(?:\.[0-9]+){1,3}(?:[-+][0-9A-Za-z._+-]+)?\z") ||
                !Version.TryParse(tag.TrimStart('v', 'V').Split('-', '+')[0], out version))
                throw new InvalidDataException("не удалось определить номер версии релиза.");

            object rawAssets;
            IList assets = root.TryGetValue("assets", out rawAssets) ? rawAssets as IList : null;
            string assetError = "в релизе нет установщика .msi.";
            if (assets != null)
            {
                foreach (object rawAsset in assets)
                {
                    Dictionary<string, object> asset = rawAsset as Dictionary<string, object>;
                    if (asset == null || !ReadString(asset, "name").EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
                        continue;
                    string digest = ReadString(asset, "digest");
                    if (!Regex.IsMatch(digest, @"\Asha256:[0-9a-f]{64}\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                    {
                        assetError = "у установщика отсутствует корректная контрольная сумма SHA-256.";
                        continue;
                    }
                    string url = ReadString(asset, "browser_download_url");
                    Uri uri;
                    if (!url.StartsWith(DownloadPrefix, StringComparison.Ordinal) ||
                        !Uri.TryCreate(url, UriKind.Absolute, out uri) ||
                        !uri.AbsoluteUri.StartsWith(DownloadPrefix, StringComparison.Ordinal))
                    {
                        assetError = "в релизе указана недопустимая ссылка на установщик.";
                        continue;
                    }
                    string notes = ReadString(root, "body");
                    return new Release
                    {
                        Tag = tag,
                        Version = version,
                        Notes = notes.Length > 2000 ? notes.Substring(0, 2000) : notes,
                        Url = uri,
                        Sha256 = digest.Substring(7)
                    };
                }
            }
            throw new InvalidDataException(assetError);
        }

        static string ReadString(Dictionary<string, object> values, string key)
        {
            object value;
            return values.TryGetValue(key, out value) ? (value as string ?? "") : "";
        }

        public void InstallInBackground(Action<string> onError)
        {
            Release selected;
            lock (gate)
            {
                if (status.State != "available") return;
                selected = release;
                status.State = "downloading";
                status.Error = "";
            }
            NotifyChanged();
            StartThread(delegate { DownloadAndInstall(selected, onError); });
        }

        void DownloadAndInstall(Release selected, Action<string> onError)
        {
            string temp = null;
            try
            {
                string dir = Path.Combine(AppLog.DataDir(), "updates");
                Directory.CreateDirectory(dir);
                foreach (string old in Directory.GetFiles(dir, "*.msi")) TryDelete(old);
                string file = Path.Combine(dir, "Glance-" + selected.Tag + ".msi");
                temp = file + ".tmp";
                Download(selected.Url, temp);
                using (SHA256 sha = SHA256.Create())
                using (FileStream stream = File.OpenRead(temp))
                {
                    string actual = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
                    if (!string.Equals(actual, selected.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("контрольная сумма установщика не совпала.");
                }
                File.Move(temp, file);
                temp = null;

                lock (gate) status.State = "installing";
                NotifyChanged();
                LaunchInstaller(file, Path.Combine(dir, "update-msi.log"));
            }
            catch (Exception ex)
            {
                if (temp != null) TryDelete(temp);
                AppLog.Write("update install " + ex.Message);
                string detail = ex is InvalidDataException ? ex.Message : "не удалось загрузить или запустить установщик.";
                string error = "Не удалось установить обновление: " + detail;
                lock (gate)
                {
                    status.State = "error";
                    status.Error = error;
                }
                NotifyChanged();
                if (onError != null)
                {
                    try { onError(error); }
                    catch (Exception callbackError) { AppLog.Write("update callback " + callbackError.Message); }
                }
            }
        }

        static void Download(Uri url, string temp)
        {
            using (HttpClient http = CreateClient(TimeSpan.FromMinutes(5)))
            using (HttpResponseMessage response = http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult())
            {
                response.EnsureSuccessStatusCode();
                using (Stream source = response.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                using (FileStream dest = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                using (CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5)))
                    source.CopyToAsync(dest, 81920, timeout.Token).GetAwaiter().GetResult();
            }
        }

        static void LaunchInstaller(string file, string log)
        {
            ProcessStartInfo start;
            if (Autostart.IsAdmin())
            {
                start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                    "/d /v:off /c msiexec /i \"%GLANCE_UPDATE_MSI%\" /qn /norestart /l*v \"%GLANCE_UPDATE_LOG%\" && " +
                    "(schtasks /Run /TN Glance >nul 2>&1 || start \"\" \"%GLANCE_UPDATE_EXE%\")");
                start.WorkingDirectory = Environment.SystemDirectory;
                start.UseShellExecute = false;
                start.CreateNoWindow = true;
                start.EnvironmentVariables["GLANCE_UPDATE_MSI"] = file;
                start.EnvironmentVariables["GLANCE_UPDATE_LOG"] = log;
                start.EnvironmentVariables["GLANCE_UPDATE_EXE"] = Application.ExecutablePath;
            }
            else
            {
                start = new ProcessStartInfo(
                    Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                    "-NoProfile -WindowStyle Hidden -Command \"$p = Start-Process -FilePath msiexec.exe -ArgumentList @('/i', $env:GLANCE_UPDATE_MSI, '/passive', '/norestart') -PassThru -Wait; if ($p.ExitCode -eq 0 -or $p.ExitCode -eq 3010) { Start-Process -FilePath $env:GLANCE_UPDATE_EXE }\"");
                start.WorkingDirectory = Environment.SystemDirectory;
                start.UseShellExecute = false;
                start.CreateNoWindow = true;
                start.EnvironmentVariables["GLANCE_UPDATE_MSI"] = file;
                start.EnvironmentVariables["GLANCE_UPDATE_EXE"] = Application.ExecutablePath;
            }

            using (Process process = Process.Start(start))
            {
                if (process == null) throw new InvalidOperationException("Не удалось запустить процесс установки.");
            }
        }

        static void TryDelete(string file)
        {
            try { File.Delete(file); }
            catch (IOException ex) { AppLog.Write("update cleanup " + ex.Message); }
            catch (UnauthorizedAccessException ex) { AppLog.Write("update cleanup " + ex.Message); }
        }

        static HttpClient CreateClient(TimeSpan timeout)
        {
            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
            HttpClient http = new HttpClient(new HttpClientHandler { UseProxy = false });
            http.Timeout = timeout;
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Glance/" + AppMeta.VersionString);
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return http;
        }

        static void StartThread(ThreadStart action)
        {
            Thread thread = new Thread(action);
            thread.IsBackground = true;
            thread.Start();
        }

        void NotifyChanged()
        {
            Action handler = Changed;
            if (handler == null) return;
            foreach (Action subscriber in handler.GetInvocationList())
            {
                try { subscriber(); }
                catch (Exception ex) { AppLog.Write("update notification " + ex.Message); }
            }
        }

        public static bool IsNewer(Version candidate, Version current)
        {
            if (candidate == null || current == null) return false;
            Version candidateVersion = new Version(candidate.Major, candidate.Minor,
                Math.Max(0, candidate.Build), Math.Max(0, candidate.Revision));
            Version currentVersion = new Version(current.Major, current.Minor,
                Math.Max(0, current.Build), Math.Max(0, current.Revision));
            return candidateVersion.CompareTo(currentVersion) > 0;
        }

        sealed class Release
        {
            public string Tag;
            public Version Version;
            public string Notes;
            public Uri Url;
            public string Sha256;
        }
    }
}
