#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace VfxEditor.Standalone.Core {
    public enum UpdateStatus {
        Unknown,
        Checking,
        UpToDate,
        UpdateAvailable,
        NoReleaseYet,
        Error,
    }

    public sealed class UpdateCheckResult {
        public UpdateStatus Status { get; init; }
        public string CurrentVersion { get; init; } = "";
        public string LatestVersion { get; init; } = "";
        public string ReleaseName { get; init; } = "";
        public string ReleaseUrl { get; init; } = "";
        public string ReleaseNotes { get; init; } = "";
        public string AssetName { get; init; } = "";
        public string AssetUrl { get; init; } = "";
        public long AssetSize { get; init; }
        public string Sha256Url { get; init; } = "";
        public DateTimeOffset? PublishedAt { get; init; }
        public bool FromCache { get; init; }
        public bool IsIgnored { get; init; }
        public string ErrorMessage { get; init; } = "";

        public bool HasUpdate => Status == UpdateStatus.UpdateAvailable;
        public bool CanAutoDownload => HasUpdate && !string.IsNullOrEmpty( AssetUrl );
    }

    public sealed class UpdateInstallInfo {
        public string InstallRoot { get; init; } = "";
        public bool IsSeparatedLayout { get; init; }
        public bool HasBundledRuntime { get; init; }
        public bool IsDevBuild { get; init; }
        public bool HasGuiLauncher { get; init; }
        public bool HasCliLauncher { get; init; }
        public bool CanSelfUpdate => !IsDevBuild && !string.IsNullOrEmpty( InstallRoot ) && Directory.Exists( InstallRoot );
    }

    /// <summary>
    /// Shared GitHub Releases update checker and unified single-directory self-updater for both GUI and CLI.
    /// Updating replaces the shared app/ directory and root launchers so GUI (XIV-VFXStudio.exe) and CLI (vfx.exe) stay in lockstep.
    /// </summary>
    public static class UpdateService {
        public const string DefaultRepo = "sparkbarry/XIV-VFXStudio";
        public static readonly TimeSpan AutoCheckInterval = TimeSpan.FromHours( 24 );

        private sealed class StateFile {
            public bool AutoCheck { get; set; } = true;
            public DateTime? LastCheckedUtc { get; set; }
            public string IgnoredVersion { get; set; } = "";
            public string LatestVersion { get; set; } = "";
            public string ReleaseName { get; set; } = "";
            public string ReleaseUrl { get; set; } = "";
            public string ReleaseNotes { get; set; } = "";
            public string AssetName { get; set; } = "";
            public string AssetUrl { get; set; } = "";
            public long AssetSize { get; set; }
            public string Sha256Url { get; set; } = "";
            public DateTimeOffset? PublishedAt { get; set; }
        }

        private sealed class GitHubRelease {
            [JsonPropertyName( "tag_name" )] public string TagName { get; set; } = "";
            [JsonPropertyName( "name" )] public string Name { get; set; } = "";
            [JsonPropertyName( "html_url" )] public string HtmlUrl { get; set; } = "";
            [JsonPropertyName( "body" )] public string Body { get; set; } = "";
            [JsonPropertyName( "published_at" )] public DateTimeOffset? PublishedAt { get; set; }
            [JsonPropertyName( "draft" )] public bool Draft { get; set; }
            [JsonPropertyName( "prerelease" )] public bool Prerelease { get; set; }
            [JsonPropertyName( "assets" )] public List<GitHubAsset> Assets { get; set; } = new();
        }

        private sealed class GitHubAsset {
            [JsonPropertyName( "name" )] public string Name { get; set; } = "";
            [JsonPropertyName( "browser_download_url" )] public string DownloadUrl { get; set; } = "";
            [JsonPropertyName( "size" )] public long Size { get; set; }
        }

        private static readonly object StateLock = new();
        private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

        private static HttpClient CreateHttp( TimeSpan timeout ) {
            var handler = new HttpClientHandler {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            };
            var http = new HttpClient( handler ) { Timeout = timeout };
            http.DefaultRequestHeaders.UserAgent.Add( new ProductInfoHeaderValue( "XIV-VFXStudio", CurrentVersion ) );
            http.DefaultRequestHeaders.Accept.Add( new MediaTypeWithQualityHeaderValue( "application/vnd.github+json" ) );
            return http;
        }

        public static string Repository =>
            Environment.GetEnvironmentVariable( "VFXSTUDIO_UPDATE_REPO" ) is { Length: > 0 } env ? env.Trim() : DefaultRepo;

        public static string ReleasesPageUrl => $"https://github.com/{Repository}/releases";

        public static string CurrentVersion {
            get {
                var asm = Assembly.GetEntryAssembly() ?? typeof( UpdateService ).Assembly;
                var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
                if( !string.IsNullOrWhiteSpace( info ) ) {
                    var plus = info.IndexOf( '+' );
                    return NormalizeVersionString( plus >= 0 ? info[..plus] : info );
                }
                var v = asm.GetName().Version;
                return v != null ? $"{v.Major}.{v.Minor}.{Math.Max( 0, v.Build )}" : "0.0.0";
            }
        }

        private static string ConfigDir {
            get {
                if( Environment.GetEnvironmentVariable( "VFX_CONFIG_DIR" ) is { Length: > 0 } dir ) return dir;
                if( Dalamud.PluginInterface?.ConfigDirectory?.ToString() is { Length: > 0 } plugDir ) return plugDir;
                return Path.Combine( Environment.GetFolderPath( Environment.SpecialFolder.ApplicationData ), "VfxEditorStandalone" );
            }
        }

        private static string StatePath => Path.Combine( ConfigDir, "update-state.json" );

        public static bool AutoCheckEnabled {
            get => LoadState().AutoCheck;
            set {
                lock( StateLock ) {
                    var state = LoadState();
                    if( state.AutoCheck == value ) return;
                    state.AutoCheck = value;
                    SaveState( state );
                }
            }
        }

        public static void IgnoreVersion( string version ) {
            lock( StateLock ) {
                var state = LoadState();
                state.IgnoredVersion = NormalizeVersionString( version );
                SaveState( state );
            }
        }

        public static void ClearIgnoredVersion() {
            lock( StateLock ) {
                var state = LoadState();
                state.IgnoredVersion = "";
                SaveState( state );
            }
        }

        /// <summary>Returns cached update status without performing network I/O.</summary>
        public static UpdateCheckResult GetCachedResult() {
            var state = LoadState();
            if( string.IsNullOrEmpty( state.LatestVersion ) ) {
                return new UpdateCheckResult { Status = UpdateStatus.Unknown, CurrentVersion = CurrentVersion };
            }
            return BuildResultFromState( state, fromCache: true );
        }

        /// <summary>
        /// Checks GitHub Releases (or VFXSTUDIO_UPDATE_FEED override) for a newer unified GUI+CLI release.
        /// Uses a 24-hour local cache unless <paramref name="force"/> is true.
        /// </summary>
        public static async Task<UpdateCheckResult> CheckForUpdatesAsync( bool force = false, CancellationToken ct = default ) {
            var state = LoadState();
            var current = CurrentVersion;

            if( !force && state.LastCheckedUtc is { } last && ( DateTime.UtcNow - last ) < AutoCheckInterval && !string.IsNullOrEmpty( state.LatestVersion ) ) {
                return BuildResultFromState( state, fromCache: true );
            }

            try {
                string rawJson;
                var feedOverride = Environment.GetEnvironmentVariable( "VFXSTUDIO_UPDATE_FEED" );
                if( !string.IsNullOrWhiteSpace( feedOverride ) && File.Exists( feedOverride ) ) {
                    rawJson = await File.ReadAllTextAsync( feedOverride, ct ).ConfigureAwait( false );
                }
                else {
                    var url = !string.IsNullOrWhiteSpace( feedOverride )
                        ? feedOverride.Trim()
                        : $"https://api.github.com/repos/{Repository}/releases/latest";

                    using var http = CreateHttp( TimeSpan.FromSeconds( 6 ) );
                    using var resp = await http.GetAsync( url, ct ).ConfigureAwait( false );
                    if( resp.StatusCode == HttpStatusCode.NotFound ) {
                        return new UpdateCheckResult {
                            Status = UpdateStatus.NoReleaseYet,
                            CurrentVersion = current,
                            ReleaseUrl = ReleasesPageUrl,
                        };
                    }
                    if( resp.StatusCode == HttpStatusCode.Forbidden || ( int )resp.StatusCode == 429 ) {
                        return new UpdateCheckResult {
                            Status = UpdateStatus.Error,
                            CurrentVersion = current,
                            ReleaseUrl = ReleasesPageUrl,
                            ErrorMessage = "GitHub API 访问受限，请稍后再试¦GitHub API rate limit reached, please try again later",
                        };
                    }
                    resp.EnsureSuccessStatusCode();
                    rawJson = await resp.Content.ReadAsStringAsync( ct ).ConfigureAwait( false );
                }

                var release = JsonSerializer.Deserialize<GitHubRelease>( rawJson, JsonOpts );
                if( release == null || string.IsNullOrWhiteSpace( release.TagName ) ) {
                    return new UpdateCheckResult {
                        Status = UpdateStatus.NoReleaseYet,
                        CurrentVersion = current,
                        ReleaseUrl = ReleasesPageUrl,
                    };
                }

                var latest = NormalizeVersionString( release.TagName );
                var installInfo = DetectInstall();
                var preferNoRuntime = !installInfo.IsDevBuild && !installInfo.HasBundledRuntime;
                var asset = PickUnifiedAsset( release.Assets, preferNoRuntime );
                var shaAsset = PickSha256Asset( release.Assets, asset?.Name );

                lock( StateLock ) {
                    state = LoadState();
                    state.LastCheckedUtc = DateTime.UtcNow;
                    state.LatestVersion = latest;
                    state.ReleaseName = string.IsNullOrWhiteSpace( release.Name ) ? $"v{latest}" : release.Name;
                    state.ReleaseUrl = string.IsNullOrWhiteSpace( release.HtmlUrl ) ? ReleasesPageUrl : release.HtmlUrl;
                    state.ReleaseNotes = release.Body ?? "";
                    state.AssetName = asset?.Name ?? "";
                    state.AssetUrl = asset?.DownloadUrl ?? "";
                    state.AssetSize = asset?.Size ?? 0;
                    state.Sha256Url = shaAsset?.DownloadUrl ?? "";
                    state.PublishedAt = release.PublishedAt;
                    SaveState( state );
                }

                return BuildResultFromState( state, fromCache: false );
            }
            catch( OperationCanceledException ) {
                throw;
            }
            catch( Exception e ) {
                return new UpdateCheckResult {
                    Status = UpdateStatus.Error,
                    CurrentVersion = current,
                    ReleaseUrl = ReleasesPageUrl,
                    ErrorMessage = e.Message,
                };
            }
        }

        /// <summary>Detects whether the app/CLI is running from a packaged unified single-directory installation.</summary>
        public static UpdateInstallInfo DetectInstall() {
            var baseDir = Path.GetFullPath( AppContext.BaseDirectory ).TrimEnd( Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar );
            var normalized = baseDir.Replace( '\\', '/' );
            var isDev = normalized.Contains( "/bin/Debug/", StringComparison.OrdinalIgnoreCase )
                || normalized.Contains( "/bin/Release/", StringComparison.OrdinalIgnoreCase )
                || normalized.Contains( "/bin/x64/", StringComparison.OrdinalIgnoreCase )
                || normalized.EndsWith( "/bin/Debug", StringComparison.OrdinalIgnoreCase )
                || normalized.EndsWith( "/bin/Release", StringComparison.OrdinalIgnoreCase );

            if( isDev ) {
                return new UpdateInstallInfo { InstallRoot = baseDir, IsDevBuild = true };
            }

            var leaf = Path.GetFileName( baseDir );
            var parent = Path.GetDirectoryName( baseDir );
            if( string.Equals( leaf, "app", StringComparison.OrdinalIgnoreCase ) && !string.IsNullOrEmpty( parent ) ) {
                var hasRuntime = Directory.Exists( Path.Combine( parent, "runtime" ) );
                var hasGui = File.Exists( Path.Combine( parent, "XIV-VFXStudio.exe" ) ) || File.Exists( Path.Combine( parent, "FFXIV-VFX-Studio.exe" ) );
                var hasCli = File.Exists( Path.Combine( parent, "vfx.exe" ) );
                if( hasRuntime || hasGui || hasCli ) {
                    return new UpdateInstallInfo {
                        InstallRoot = parent,
                        IsSeparatedLayout = true,
                        HasBundledRuntime = hasRuntime,
                        IsDevBuild = false,
                        HasGuiLauncher = hasGui,
                        HasCliLauncher = hasCli,
                    };
                }
            }

            return new UpdateInstallInfo {
                InstallRoot = baseDir,
                IsSeparatedLayout = false,
                HasBundledRuntime = Directory.Exists( Path.Combine( baseDir, "runtime" ) ),
                IsDevBuild = false,
                HasGuiLauncher = File.Exists( Path.Combine( baseDir, "XIV-VFXStudio.exe" ) ) || File.Exists( Path.Combine( baseDir, "FFXIV-VFX-Studio.exe" ) ),
                HasCliLauncher = File.Exists( Path.Combine( baseDir, "vfx.exe" ) ),
            };
        }

        /// <summary>
        /// Downloads the unified release zip (containing both GUI and CLI), verifies SHA-256 if provided,
        /// extracts it to a staging directory, and launches a detached updater script that waits for all
        /// GUI + CLI processes in this install directory to exit, replaces everything together, and optionally relaunches the GUI.
        /// </summary>
        public static async Task<(bool Ok, string Message)> DownloadAndApplyUpdateAsync(
            UpdateCheckResult update,
            bool relaunchGui,
            Action<string, float>? progress = null,
            string? installRootOverride = null,
            CancellationToken ct = default ) {
            if( update == null || !update.CanAutoDownload ) {
                return (false, "当前发布版本未包含可自动下载的压缩包，请前往 GitHub Releases 手动下载¦No downloadable release zip found; please download from GitHub Releases");
            }

            var install = string.IsNullOrWhiteSpace( installRootOverride )
                ? DetectInstall()
                : new UpdateInstallInfo {
                    InstallRoot = Path.GetFullPath( installRootOverride ),
                    IsSeparatedLayout = Directory.Exists( Path.Combine( installRootOverride, "app" ) ) || Directory.Exists( Path.Combine( installRootOverride, "runtime" ) ),
                    IsDevBuild = false,
                };

            if( !install.CanSelfUpdate ) {
                return (false, "当前为开发构建目录，请前往 GitHub Releases 下载正式发行包¦Running from a development build directory; download the release package from GitHub Releases");
            }

            var workRoot = Path.Combine( StudioPaths.UpdateTempDir, NormalizeVersionString( update.LatestVersion ) );
            var zipPath = Path.Combine( workRoot, string.IsNullOrWhiteSpace( update.AssetName ) ? "update.zip" : update.AssetName );
            var stageDir = Path.Combine( workRoot, "stage" );

            try {
                if( Directory.Exists( workRoot ) ) Directory.Delete( workRoot, true );
                Directory.CreateDirectory( workRoot );

                // 1. Download (supports local file:// or filesystem paths for offline/automated testing)
                progress?.Invoke( "正在下载更新包…¦Downloading update package…", 0.05f );
                if( File.Exists( update.AssetUrl ) ) {
                    File.Copy( update.AssetUrl, zipPath, true );
                }
                else if( Uri.TryCreate( update.AssetUrl, UriKind.Absolute, out var uri ) && uri.IsFile ) {
                    File.Copy( uri.LocalPath, zipPath, true );
                }
                else {
                    using var http = CreateHttp( TimeSpan.FromMinutes( 10 ) );
                    using var resp = await http.GetAsync( update.AssetUrl, HttpCompletionOption.ResponseHeadersRead, ct ).ConfigureAwait( false );
                    resp.EnsureSuccessStatusCode();
                    var total = resp.Content.Headers.ContentLength ?? update.AssetSize;
                    await using var src = await resp.Content.ReadAsStreamAsync( ct ).ConfigureAwait( false );
                    await using var dst = File.Create( zipPath );
                    var buffer = new byte[65536];
                    long readTotal = 0;
                    int n;
                    while( ( n = await src.ReadAsync( buffer, ct ).ConfigureAwait( false ) ) > 0 ) {
                        await dst.WriteAsync( buffer.AsMemory( 0, n ), ct ).ConfigureAwait( false );
                        readTotal += n;
                        if( total > 0 ) {
                            var frac = 0.05f + 0.70f * Math.Clamp( ( float )readTotal / total, 0f, 1f );
                            progress?.Invoke( $"正在下载 {FormatBytes( readTotal )} / {FormatBytes( total )}…¦Downloading {FormatBytes( readTotal )} / {FormatBytes( total )}…", frac );
                        }
                    }
                }

                // 2. Verify SHA-256. A downloaded package is only installed with a matching checksum;
                //    a local package (offline tests) may come without one.
                var localPackage = File.Exists( update.AssetUrl ) || ( Uri.TryCreate( update.AssetUrl, UriKind.Absolute, out var assetUri ) && assetUri.IsFile );
                if( string.IsNullOrWhiteSpace( update.Sha256Url ) ) {
                    if( !localPackage ) return (false, "这个版本没有发布校验文件 (.sha256)，为安全起见没有自动安装，请到 GitHub Releases 手动下载¦This release has no checksum (.sha256); not installed automatically, please download it from GitHub Releases");
                }
                else {
                    progress?.Invoke( "正在校验文件完整性 (SHA-256)…¦Verifying SHA-256 checksum…", 0.78f );
                    var expectedHash = await FetchExpectedSha256Async( update.Sha256Url, update.AssetName, ct ).ConfigureAwait( false );
                    if( string.IsNullOrEmpty( expectedHash ) ) {
                        return (false, "校验文件里找不到这个更新包的 SHA-256，没有安装¦The checksum file has no SHA-256 for this package; not installed");
                    }
                    var actualHash = ComputeSha256( zipPath );
                    if( !string.Equals( expectedHash, actualHash, StringComparison.OrdinalIgnoreCase ) ) {
                        return (false, $"更新包校验失败（SHA-256 不匹配）¦Checksum verification failed (expected {expectedHash[..12]}..., got {actualHash[..12]}...)");
                    }
                }

                // 3. Extract and locate payload root (handles zips with or without a single top-level folder)
                progress?.Invoke( "正在解压更新包…¦Extracting update package…", 0.85f );
                ZipFile.ExtractToDirectory( zipPath, stageDir, overwriteFiles: true );
                var payloadRoot = UnwrapSingleTopDir( stageDir );
                var hasGui = File.Exists( Path.Combine( payloadRoot, "XIV-VFXStudio.exe" ) ) || File.Exists( Path.Combine( payloadRoot, "app", "XIV-VFXStudio.exe" ) );
                var hasCli = File.Exists( Path.Combine( payloadRoot, "vfx.exe" ) ) || File.Exists( Path.Combine( payloadRoot, "app", "vfx.exe" ) );
                if( !hasGui && !hasCli ) {
                    return (false, "更新包结构无效：未找到 XIV-VFXStudio.exe 或 vfx.exe¦Invalid update archive: missing XIV-VFXStudio.exe / vfx.exe");
                }

                // 4. Write detached PowerShell script to wait for exit and atomically update GUI + CLI in the same install root
                progress?.Invoke( "正在准备应用更新…¦Preparing to apply update…", 0.95f );
                var scriptPath = Path.Combine( workRoot, "apply-update.ps1" );
                var relaunchExe = relaunchGui ? Path.Combine( install.InstallRoot, "XIV-VFXStudio.exe" ) : "";
                var script = BuildApplyScript( payloadRoot, install.InstallRoot, relaunchExe, Environment.ProcessId, workRoot );
                await File.WriteAllTextAsync( scriptPath, script, new UTF8Encoding( encoderShouldEmitUTF8Identifier: true ), ct ).ConfigureAwait( false );

                var psi = new ProcessStartInfo {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = Path.GetTempPath(),
                };
                Process.Start( psi );

                progress?.Invoke( "更新已就绪，正在重启以完成安装…¦Update staged; restarting to apply…", 1f );
                return (true, $"更新 v{update.LatestVersion} 已下载，正在同时更新桌面端与 CLI…¦Update v{update.LatestVersion} ready; updating GUI & CLI together…");
            }
            catch( OperationCanceledException ) {
                throw;
            }
            catch( Exception e ) {
                return (false, $"自动更新失败：{e.Message}¦Auto-update failed: {e.Message}");
            }
        }

        /// <summary>Why the last update could not be applied (the updater script leaves a note), once; null when it went fine.</summary>
        public static string? TakeLastFailure() {
            var note = Path.Combine( StudioPaths.CacheRoot, "update-failed.txt" );
            try {
                if( !File.Exists( note ) ) return null;
                var text = File.ReadAllText( note ).Trim();
                File.Delete( note );
                return text;
            }
            catch { return null; }
        }

        public static void OpenReleasesPage( string? url = null ) {
            var target = string.IsNullOrWhiteSpace( url ) ? ReleasesPageUrl : url;
            try {
                Process.Start( new ProcessStartInfo { FileName = target, UseShellExecute = true } );
            }
            catch { }
        }

        public static bool IsNewerVersion( string candidate, string current ) {
            var cParts = ParseVersionParts( candidate );
            var curParts = ParseVersionParts( current );
            var max = Math.Max( cParts.Main.Length, curParts.Main.Length );
            for( var i = 0; i < max; i++ ) {
                var a = i < cParts.Main.Length ? cParts.Main[i] : 0;
                var b = i < curParts.Main.Length ? curParts.Main[i] : 0;
                if( a != b ) return a > b;
            }
            // Stable release is newer than prerelease of same numeric version (e.g., 0.4.0 > 0.4.0-beta.1)
            if( string.IsNullOrEmpty( cParts.Pre ) != string.IsNullOrEmpty( curParts.Pre ) ) {
                return string.IsNullOrEmpty( cParts.Pre );
            }
            return ComparePrerelease( cParts.Pre, curParts.Pre ) > 0;
        }

        /// <summary>As semantic versioning orders them: part by part, numbers by value (beta.10 is after beta.2) and before words.</summary>
        private static int ComparePrerelease( string a, string b ) {
            var (left, right) = (a.Split( '.' ), b.Split( '.' ));
            for( var i = 0; i < Math.Min( left.Length, right.Length ); i++ ) {
                var leftIsNumber = ulong.TryParse( left[i], NumberStyles.None, CultureInfo.InvariantCulture, out var x );
                var rightIsNumber = ulong.TryParse( right[i], NumberStyles.None, CultureInfo.InvariantCulture, out var y );
                var order = leftIsNumber && rightIsNumber ? x.CompareTo( y )
                    : leftIsNumber != rightIsNumber ? ( leftIsNumber ? -1 : 1 )
                    : string.Compare( left[i], right[i], StringComparison.OrdinalIgnoreCase );
                if( order != 0 ) return order;
            }
            return left.Length.CompareTo( right.Length );
        }

        public static string NormalizeVersionString( string? raw ) {
            if( string.IsNullOrWhiteSpace( raw ) ) return "0.0.0";
            var s = raw.Trim();
            if( s.StartsWith( "v", StringComparison.OrdinalIgnoreCase ) ) s = s[1..];
            return s;
        }

        public static string FormatBytes( long bytes ) {
            if( bytes <= 0 ) return "0 B";
            if( bytes < 1024 ) return $"{bytes} B";
            if( bytes < 1024 * 1024 ) return $"{bytes / 1024.0:F1} KB";
            return $"{bytes / ( 1024.0 * 1024.0 ):F1} MB";
        }

        private static (int[] Main, string Pre) ParseVersionParts( string raw ) {
            var norm = NormalizeVersionString( raw ).Split( '+' )[0]; // build metadata does not count
            var dash = norm.IndexOf( '-' );
            var mainStr = dash >= 0 ? norm[..dash] : norm;
            var pre = dash >= 0 ? norm[( dash + 1 )..] : "";
            var segs = mainStr.Split( '.', StringSplitOptions.RemoveEmptyEntries )
                .Select( s => int.TryParse( s, out var v ) ? v : 0 )
                .ToArray();
            return (segs.Length > 0 ? segs : new[] { 0 }, pre);
        }

        private static GitHubAsset? PickUnifiedAsset( List<GitHubAsset>? assets, bool preferNoRuntime ) {
            if( assets == null || assets.Count == 0 ) return null;
            var zips = assets.Where( a =>
                !string.IsNullOrWhiteSpace( a.Name )
                && a.Name.EndsWith( ".zip", StringComparison.OrdinalIgnoreCase )
                && !a.Name.Equals( "VfxStudio.zip", StringComparison.OrdinalIgnoreCase )
                && !a.Name.Equals( "ffxiv_vfx.zip", StringComparison.OrdinalIgnoreCase )
                && !a.Name.Contains( "blender", StringComparison.OrdinalIgnoreCase )
                && !a.Name.Contains( "dalamud", StringComparison.OrdinalIgnoreCase )
                && !a.Name.Contains( "plugin", StringComparison.OrdinalIgnoreCase )
            ).ToList();
            if( zips.Count == 0 ) return null;
            static bool IsNoRt( GitHubAsset a ) => a.Name.Contains( "no-runtime", StringComparison.OrdinalIgnoreCase );
            if( preferNoRuntime ) {
                return zips.FirstOrDefault( a => IsNoRt( a ) && a.Name.Contains( "win-x64", StringComparison.OrdinalIgnoreCase ) )
                    ?? zips.FirstOrDefault( IsNoRt )
                    ?? zips.FirstOrDefault( a => a.Name.Contains( "win-x64", StringComparison.OrdinalIgnoreCase ) )
                    ?? zips[0];
            }
            return zips.FirstOrDefault( a => !IsNoRt( a ) && a.Name.Contains( "win-x64", StringComparison.OrdinalIgnoreCase ) && !a.Name.Contains( "cli-only", StringComparison.OrdinalIgnoreCase ) )
                ?? zips.FirstOrDefault( a => !IsNoRt( a ) && a.Name.Contains( "Studio", StringComparison.OrdinalIgnoreCase ) )
                ?? zips.FirstOrDefault( a => !IsNoRt( a ) )
                ?? zips[0];
        }

        private static GitHubAsset? PickSha256Asset( List<GitHubAsset>? assets, string? zipName ) {
            if( assets == null || assets.Count == 0 ) return null;
            if( !string.IsNullOrEmpty( zipName ) ) {
                var exact = assets.FirstOrDefault( a => a.Name.Equals( zipName + ".sha256", StringComparison.OrdinalIgnoreCase ) );
                if( exact != null ) return exact;
            }
            return assets.FirstOrDefault( a => a.Name.Contains( "SHA256", StringComparison.OrdinalIgnoreCase ) );
        }

        private static async Task<string> FetchExpectedSha256Async( string shaUrl, string assetName, CancellationToken ct ) {
            string text;
            if( File.Exists( shaUrl ) ) {
                text = await File.ReadAllTextAsync( shaUrl, ct ).ConfigureAwait( false );
            }
            else if( Uri.TryCreate( shaUrl, UriKind.Absolute, out var uri ) && uri.IsFile ) {
                text = await File.ReadAllTextAsync( uri.LocalPath, ct ).ConfigureAwait( false );
            }
            else {
                using var http = CreateHttp( TimeSpan.FromSeconds( 10 ) );
                text = await http.GetStringAsync( shaUrl, ct ).ConfigureAwait( false );
            }

            foreach( var rawLine in text.Split( '\n', StringSplitOptions.RemoveEmptyEntries ) ) {
                var line = rawLine.Trim();
                if( line.Length < 64 ) continue;
                var parts = line.Split( new[] { ' ', '\t', '*' }, StringSplitOptions.RemoveEmptyEntries );
                if( parts.Length == 1 && parts[0].Length == 64 ) return parts[0];
                if( parts.Length >= 2 && parts[0].Length == 64 ) {
                    if( string.IsNullOrEmpty( assetName ) || parts[^1].EndsWith( assetName, StringComparison.OrdinalIgnoreCase ) ) {
                        return parts[0];
                    }
                }
            }
            return "";
        }

        private static string ComputeSha256( string filePath ) {
            using var fs = File.OpenRead( filePath );
            var hash = SHA256.HashData( fs );
            return Convert.ToHexString( hash ).ToLowerInvariant();
        }

        private static string UnwrapSingleTopDir( string dir ) {
            var files = Directory.GetFiles( dir );
            var subdirs = Directory.GetDirectories( dir );
            if( files.Length == 0 && subdirs.Length == 1 ) return subdirs[0];
            return dir;
        }

        private static string BuildApplyScript( string payloadRoot, string installRoot, string relaunchExe, int callerPid, string workRoot ) {
            static string Esc( string s ) => s.Replace( "'", "''" );
            return $$"""
                $ErrorActionPreference = 'Stop'
                $payload = '{{Esc( payloadRoot )}}'
                $target = '{{Esc( installRoot )}}'
                $relaunch = '{{Esc( relaunchExe )}}'
                $callerPid = {{callerPid}}
                $workRoot = '{{Esc( workRoot )}}'
                $logPath = Join-Path '{{Esc( StudioPaths.CacheRoot )}}' 'xiv-vfxstudio-update.log'

                function Write-Log([string]$msg) {
                    $ts = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss')
                    Add-Content -LiteralPath $logPath -Value "[$ts] $msg" -Encoding UTF8
                }

                # A rename on the same drive; virus scanners can hold a file for a moment, so try for a few seconds
                function Move-Entry([string]$from, [string]$to) {
                    for ($try = 1; ; $try++) {
                        try {
                            if (Test-Path -LiteralPath $from -PathType Container) { [System.IO.Directory]::Move($from, $to) }
                            else { [System.IO.File]::Move($from, $to) }
                            return
                        } catch {
                            if ($try -ge 10) { throw }
                            Start-Sleep -Milliseconds 500
                        }
                    }
                }

                $newDir = Join-Path $target 'update.new'
                $oldDir = Join-Path $target 'update.old'
                $swapped = @()
                $keepOld = $false
                $exited = $false
                try {
                    Write-Log "Starting unified update from '$payload' to '$target' (caller PID $callerPid)"

                    # Wait for caller process and any GUI/CLI processes under $target to exit
                    $targetPrefix = $target.TrimEnd('\', '/') + '\'
                    $deadline = (Get-Date).AddSeconds(120)
                    $blocking = @()
                    while ((Get-Date) -lt $deadline) {
                        $blocking = @()
                        $caller = Get-Process -Id $callerPid -ErrorAction SilentlyContinue
                        if ($caller) { $blocking += $caller }
                        foreach ($name in @('XIV-VFXStudio', 'FFXIV-VFX-Studio', 'vfx')) {
                            $procs = Get-Process -Name $name -ErrorAction SilentlyContinue
                            foreach ($p in $procs) {
                                try {
                                    $pPath = $p.MainModule.FileName
                                    if ($pPath -and $pPath.StartsWith($targetPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
                                        $blocking += $p
                                    }
                                } catch {}
                            }
                        }
                        if ($blocking.Count -eq 0) { break }
                        Start-Sleep -Milliseconds 300
                    }

                    if ($blocking.Count -gt 0) {
                        # Still running after two minutes: replace nothing (the files are in use) and leave the install as it was
                        $names = ($blocking | ForEach-Object { "$($_.ProcessName) ($($_.Id))" }) -join ', '
                        throw "Still running after 120 s, update not applied: $names"
                    }

                    $exited = $true
                    Start-Sleep -Milliseconds 400

                    # 1. Copy everything new next to the install first. Running out of space or a bad package ends here, with nothing replaced.
                    foreach ($dir in @($newDir, $oldDir, (Join-Path $target 'app.old'), (Join-Path $target 'runtime.old'))) {
                        if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath $dir -Recurse -Force }
                    }
                    Write-Log "Copying the new version..."
                    Copy-Item -LiteralPath $payload -Destination $newDir -Recurse -Force
                    New-Item -ItemType Directory -Path $oldDir -Force | Out-Null

                    # app/ and runtime/ are replaced whole, so no old DLLs stay behind; other folders (plugins/) keep files the user added
                    $items = @()
                    foreach ($name in @('app', 'runtime')) {
                        if (Test-Path -LiteralPath (Join-Path $newDir $name)) { $items += $name }
                    }
                    foreach ($entry in Get-ChildItem -LiteralPath $newDir -Force) {
                        if ($entry.Name -in @('app', 'runtime', 'data')) { continue }
                        if ($entry.PSIsContainer) {
                            foreach ($file in Get-ChildItem -LiteralPath $entry.FullName -Recurse -Force -File) {
                                $items += $file.FullName.Substring($newDir.Length + 1)
                            }
                        } else { $items += $entry.Name }
                    }

                    # 2. Swap by renaming. app/, runtime/ and the launchers only work together: when one fails, all of them go back.
                    try {
                        foreach ($item in $items) {
                            $dest = Join-Path $target $item
                            $kept = Join-Path $oldDir $item
                            foreach ($file in @($dest, $kept)) {
                                $parent = Split-Path -Parent $file
                                if (-not (Test-Path -LiteralPath $parent -PathType Container)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
                            }
                            if (Test-Path -LiteralPath $dest) {
                                Move-Entry $dest $kept
                                $swapped = @([pscustomobject]@{ Dest = $dest; Kept = $kept }) + $swapped
                            } else {
                                $swapped = @([pscustomobject]@{ Dest = $dest; Kept = '' }) + $swapped
                            }
                            Move-Entry (Join-Path $newDir $item) $dest
                        }
                    } catch {
                        $reason = "$_"
                        Write-Log "Replacing files failed, putting the old version back: $reason"
                        $stuck = @()
                        foreach ($entry in $swapped) {
                            try {
                                if (Test-Path -LiteralPath $entry.Dest) { Remove-Item -LiteralPath $entry.Dest -Recurse -Force }
                                if ($entry.Kept) { Move-Entry $entry.Kept $entry.Dest }
                            } catch {
                                Write-Log "Could not put back $($entry.Dest): $_"
                                $stuck += $entry.Dest
                            }
                        }
                        if ($stuck.Count -gt 0) {
                            $keepOld = $true
                            throw "$reason; could not put back: $($stuck -join ', ') (the old files are in $oldDir)"
                        }
                        throw $reason
                    }

                    Write-Log "Update applied successfully."
                }
                catch {
                    Write-Log "ERROR: $_"
                    try { Set-Content -LiteralPath (Join-Path '{{Esc( StudioPaths.CacheRoot )}}' 'update-failed.txt') -Value "$_" -Encoding UTF8 } catch {}
                }
                finally {
                    # Also after a failure: the old version is back in place and tells the user why
                    if ($exited -and $relaunch -and (Test-Path -LiteralPath $relaunch)) {
                        Write-Log "Relaunching $relaunch"
                        try { Start-Process -FilePath $relaunch -WorkingDirectory $target } catch { Write-Log "Relaunch failed: $_" }
                    }
                    Start-Sleep -Seconds 1
                    $leftovers = @($newDir, $workRoot)
                    if (-not $keepOld) { $leftovers += $oldDir }
                    foreach ($dir in $leftovers) {
                        if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue }
                    }
                    Write-Log "Finished."
                }
                """;
        }

        private static UpdateCheckResult BuildResultFromState( StateFile state, bool fromCache ) {
            var current = CurrentVersion;
            var latest = NormalizeVersionString( state.LatestVersion );
            var isNewer = IsNewerVersion( latest, current );
            var isIgnored = isNewer && string.Equals( NormalizeVersionString( state.IgnoredVersion ), latest, StringComparison.OrdinalIgnoreCase );
            return new UpdateCheckResult {
                Status = isNewer ? UpdateStatus.UpdateAvailable : UpdateStatus.UpToDate,
                CurrentVersion = current,
                LatestVersion = latest,
                ReleaseName = state.ReleaseName,
                ReleaseUrl = string.IsNullOrWhiteSpace( state.ReleaseUrl ) ? ReleasesPageUrl : state.ReleaseUrl,
                ReleaseNotes = state.ReleaseNotes,
                AssetName = state.AssetName,
                AssetUrl = state.AssetUrl,
                AssetSize = state.AssetSize,
                Sha256Url = state.Sha256Url,
                PublishedAt = state.PublishedAt,
                FromCache = fromCache,
                IsIgnored = isIgnored,
            };
        }

        private static StateFile LoadState() {
            try {
                if( File.Exists( StatePath ) ) {
                    return JsonSerializer.Deserialize<StateFile>( File.ReadAllText( StatePath ), JsonOpts ) ?? new StateFile();
                }
            }
            catch { }
            return new StateFile();
        }

        private static void SaveState( StateFile state ) {
            try {
                Directory.CreateDirectory( ConfigDir );
                File.WriteAllText( StatePath, JsonSerializer.Serialize( state, JsonOpts ) );
            }
            catch { }
        }
    }
}
