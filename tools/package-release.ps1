param(
    [string]$Configuration = "Release",
    [string]$Version = "",
    [string]$OutDir = "",
    [ValidateSet("All", "Full", "NoRuntime")]
    [string]$Variant = "All",
    # Test packages also carry tools/game-test, for trying the build in the game
    [switch]$WithGameTest
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$propsPath = Join-Path $repoRoot "Directory.Build.props"
if (-not $Version) {
    [xml]$props = Get-Content $propsPath
    $Version = $props.Project.PropertyGroup.VersionPrefix
    if (-not $Version) { throw "No VersionPrefix in $propsPath" }
}
if (-not $OutDir) { $OutDir = Join-Path $repoRoot "dist" }

# The plugin packages in dist/ are built separately: stop when one is older than its source
& (Join-Path $PSScriptRoot "check-plugins.ps1")

$baseName = "XIV-VFXStudio-v$Version-win-x64"
$stageRoot = Join-Path $env:TEMP "vfxstudio-pkg-$Version"
$commonDir = Join-Path $stageRoot "common"
$appDir = Join-Path $commonDir "app"

Write-Host "=== Packaging $baseName ($Configuration, Variant=$Variant) ===" -ForegroundColor Cyan
if (Test-Path $stageRoot) { Remove-Item $stageRoot -Recurse -Force }
New-Item -ItemType Directory -Path $appDir | Out-Null

# 1. Build GUI & CLI once with unified version
$guiOut = Join-Path $stageRoot "build-gui"
$cliOut = Join-Path $stageRoot "build-cli"

Write-Host "[1/6] Building GUI (XIV-VFXStudio)..."
dotnet build (Join-Path $repoRoot "src\VfxEditor.App\VfxEditor.App.csproj") `
    -c $Configuration -p:Platform=x64 -p:VersionPrefix=$Version `
    -o $guiOut --nologo
if ($LASTEXITCODE -ne 0) { throw "GUI build failed" }

Write-Host "[2/6] Building CLI (vfx)..."
dotnet build (Join-Path $repoRoot "src\VfxEditor.Cli\VfxEditor.Cli.csproj") `
    -c $Configuration -p:Platform=x64 -p:VersionPrefix=$Version `
    -o $cliOut --nologo
if ($LASTEXITCODE -ne 0) { throw "CLI build failed" }

# 2. Merge GUI + CLI into single shared app/ folder (zero duplicate DLLs)
Write-Host "[3/6] Merging GUI and CLI into shared app/ directory..."
Copy-Item -Path (Join-Path $guiOut "*") -Destination $appDir -Recurse -Force
Get-ChildItem -Path $cliOut -Force | ForEach-Object {
    $dest = Join-Path $appDir $_.Name
    if ($_.Name -like "vfx.*" -or -not (Test-Path $dest)) {
        Copy-Item -Path $_.FullName -Destination $dest -Recurse -Force
    }
}
# Copy licensed x64 VC++ redistributable DLLs alongside app/ for clean Windows installs.
Write-Host "Copying VC++ runtime dependencies..."
$vcRedistRoots = @()
if ($env:VCToolsRedistDir -and (Test-Path $env:VCToolsRedistDir)) { $vcRedistRoots += $env:VCToolsRedistDir }
if ($env:VSINSTALLDIR) {
    $vsRedistRoot = Join-Path $env:VSINSTALLDIR "VC\Redist\MSVC"
    if (Test-Path $vsRedistRoot) { $vcRedistRoots += $vsRedistRoot }
}
$programFilesVsRoot = Join-Path $env:ProgramFiles "Microsoft Visual Studio"
if (Test-Path $programFilesVsRoot) {
    Get-ChildItem -Path $programFilesVsRoot -Directory | ForEach-Object {
        Get-ChildItem -Path $_.FullName -Directory | ForEach-Object {
            $vsRedistRoot = Join-Path $_.FullName "VC\Redist\MSVC"
            if (Test-Path $vsRedistRoot) { $vcRedistRoots += $vsRedistRoot }
        }
    }
}
$vcRuntimeDir = $null
foreach ($root in ($vcRedistRoots | Select-Object -Unique)) {
    $matches = Get-ChildItem -Path $root -Filter "vcruntime140.dll" -Recurse -ErrorAction SilentlyContinue | Where-Object { $_.Directory.Parent.Name -eq "x64" -and $_.Directory.Parent.Parent.Name -like "14.*" -and $_.Directory.Name -like "Microsoft.VC*.CRT" }
    foreach ($match in ($matches | Sort-Object FullName -Descending)) {
        $candidate = $match.Directory.FullName
        if ((Test-Path (Join-Path $candidate "vcruntime140_1.dll")) -and (Test-Path (Join-Path $candidate "vcruntime140.dll"))) {
            $vcRuntimeDir = $candidate
            break
        }
    }
    if ($vcRuntimeDir) { break }
}
if (-not $vcRuntimeDir) {
    throw "VC++ x64 redistributable DLLs were not found under the Visual Studio redist folders. Install the Visual C++ build tools/redist, then retry. Official download: https://aka.ms/vc14/vc_redist.x64.exe"
}
foreach ($name in @("vcruntime140.dll", "vcruntime140_1.dll")) {
    Copy-Item -Path (Join-Path $vcRuntimeDir $name) -Destination $appDir -Force
}
# Bundle the official x64 Vulkan Loader so ImGuiImpl.dll can load even when Windows
# has no system Vulkan Runtime installed. Keep the upstream license with the DLL.
$vulkanRuntimeVersion = "1.4.363.0"
$vulkanRuntimeUrl = "https://sdk.lunarg.com/sdk/download/$vulkanRuntimeVersion/windows/vulkan-runtime-components.zip"
$vulkanRuntimeSha256 = "A25A927AA8B9F0371048F1861CF88AC3B9BC9B1FB332C42D897C8AB32695769A"
$vulkanArchive = Join-Path $env:TEMP "XIV-VFXStudio-vulkan-runtime-$vulkanRuntimeVersion.zip"
$vulkanExtractDir = Join-Path $stageRoot "vulkan-runtime-components"
Write-Host "Copying Vulkan Loader $vulkanRuntimeVersion..."
if (-not (Test-Path $vulkanArchive)) {
    Invoke-WebRequest -Uri $vulkanRuntimeUrl -OutFile $vulkanArchive -UseBasicParsing
}
$downloadedHash = (Get-FileHash -Path $vulkanArchive -Algorithm SHA256).Hash
if ($downloadedHash -ne $vulkanRuntimeSha256) {
    throw "Vulkan Runtime archive SHA-256 mismatch: expected $vulkanRuntimeSha256, got $downloadedHash"
}
Expand-Archive -Path $vulkanArchive -DestinationPath $vulkanExtractDir -Force
$vulkanSourceDir = Join-Path $vulkanExtractDir "VulkanRT-X64-$vulkanRuntimeVersion-Components"
$vulkanLoader = Join-Path $vulkanSourceDir "x64\vulkan-1.dll"
$vulkanLicense = Join-Path $vulkanSourceDir "VulkanRT-License.txt"
if (-not (Test-Path $vulkanLoader) -or -not (Test-Path $vulkanLicense)) {
    throw "Official Vulkan Runtime archive is missing vulkan-1.dll or its license."
}
Copy-Item -Path $vulkanLoader -Destination (Join-Path $appDir "vulkan-1.dll") -Force
Copy-Item -Path $vulkanLicense -Destination (Join-Path $appDir "VulkanRT-License.txt") -Force
# Strip .pdb in Release packages and prune non-win-x64 native runtimes to keep archive lean
if ($Configuration -ieq "Release") {
    Get-ChildItem -Path $appDir -Filter "*.pdb" -Recurse | Remove-Item -Force -ErrorAction SilentlyContinue
}
$appRuntimes = Join-Path $appDir "runtimes"
if (Test-Path $appRuntimes) {
    Get-ChildItem -Path $appRuntimes -Directory | Where-Object { $_.Name -notin @("win-x64", "win") } | Remove-Item -Recurse -Force
}

# 3. Compile tiny root launchers (use bundled .\runtime if present; otherwise verify system .NET 10 x64 or open download page)
Write-Host "[4/6] Building root launchers (XIV-VFXStudio.exe & vfx.exe)..."
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { throw "csc.exe not found at $csc" }
$iconPath = Join-Path $repoRoot "src\VfxEditor.App\Assets\app.ico"

$runtimeHelperCode = @'
static class RuntimeCheck {
    public const string DownloadUrl = "https://dotnet.microsoft.com/download/dotnet/10.0";

    public static bool HasSystemDotNet10() {
        var roots = new System.Collections.Generic.List<string>();
        string envRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        if (!string.IsNullOrEmpty(envRoot)) roots.Add(envRoot);
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrEmpty(pf)) roots.Add(Path.Combine(pf, "dotnet"));
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(local)) roots.Add(Path.Combine(local, "Microsoft", "dotnet"));
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(home)) roots.Add(Path.Combine(home, ".dotnet"));
        string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (string dir in pathEnv.Split(';')) {
            string d = dir.Trim();
            if (d.Length > 0 && File.Exists(Path.Combine(d, "dotnet.exe"))) roots.Add(d);
        }
        foreach (string r in roots) {
            try {
                string shared = Path.Combine(r, "shared", "Microsoft.NETCore.App");
                if (!Directory.Exists(shared)) continue;
                foreach (string verDir in Directory.GetDirectories(shared)) {
                    string name = Path.GetFileName(verDir);
                    if (name != null && name.StartsWith("10.")) return true;
                }
            } catch { }
        }
        return false;
    }

    public static void OpenDownloadPage() {
        try {
            Process.Start(new ProcessStartInfo(DownloadUrl) { UseShellExecute = true });
        } catch { }
    }
}
'@

$guiShimSrc = Join-Path $stageRoot "GuiLauncher.cs"
@"
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
$runtimeHelperCode
static class Launcher {
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    static string Quote(string a) {
        if (a.Length == 0) return "\"\"";
        if (a.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return a;
        var sb = new StringBuilder("\"");
        int bs = 0;
        foreach (char c in a) {
            if (c == '\\') bs++;
            else if (c == '"') { sb.Append('\\', bs * 2 + 1).Append('"'); bs = 0; }
            else { sb.Append('\\', bs).Append(c); bs = 0; }
        }
        sb.Append('\\', bs * 2).Append('"');
        return sb.ToString();
    }
    [STAThread]
    static void Main(string[] args) {
        string root = AppDomain.CurrentDomain.BaseDirectory;
        string target = Path.Combine(root, "app", "XIV-VFXStudio.exe");
        string rt = Path.Combine(root, "runtime");
        bool hasBundled = Directory.Exists(Path.Combine(rt, "shared", "Microsoft.NETCore.App"));
        if (!hasBundled && !RuntimeCheck.HasSystemDotNet10()) {
            const uint MB_YESNO = 0x04;
            const uint MB_ICONWARNING = 0x30;
            const int IDYES = 6;
            string msg = "未检测到 .NET 10 (x64) 运行时，无法启动 XIV-VFXStudio。\n\n"
                       + "点击「是」将自动打开微软官方 .NET 10 下载页（安装后重新打开即可，或改用自带运行时的完整版）。\n\n"
                       + ".NET 10 (x64) runtime is required to run XIV-VFXStudio.\n"
                       + "Click Yes to open the Microsoft .NET 10 download page now.";
            if (MessageBoxW(IntPtr.Zero, msg, "XIV-VFXStudio — 缺少 .NET 10 运行时", MB_YESNO | MB_ICONWARNING) == IDYES) {
                RuntimeCheck.OpenDownloadPage();
            }
            return;
        }
        var psi = new ProcessStartInfo(target) {
            UseShellExecute = false,
            WorkingDirectory = root,
            Arguments = string.Join(" ", Array.ConvertAll(args, Quote))
        };
        if (hasBundled) {
            psi.EnvironmentVariables["DOTNET_ROOT"] = rt;
            psi.EnvironmentVariables["DOTNET_MULTILEVEL_LOOKUP"] = "0";
        }
        Process.Start(psi);
    }
}
"@ | Set-Content -Path $guiShimSrc -Encoding UTF8

$cliShimSrc = Join-Path $stageRoot "CliLauncher.cs"
@"
using System;
using System.Diagnostics;
using System.IO;
using System.Text;
$runtimeHelperCode
static class CliLauncher {
    static string Quote(string a) {
        if (a.Length == 0) return "\"\"";
        if (a.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return a;
        var sb = new StringBuilder("\"");
        int bs = 0;
        foreach (char c in a) {
            if (c == '\\') bs++;
            else if (c == '"') { sb.Append('\\', bs * 2 + 1).Append('"'); bs = 0; }
            else { sb.Append('\\', bs).Append(c); bs = 0; }
        }
        sb.Append('\\', bs * 2).Append('"');
        return sb.ToString();
    }
    static int Main(string[] args) {
        string root = AppDomain.CurrentDomain.BaseDirectory;
        string target = Path.Combine(root, "app", "vfx.exe");
        string rt = Path.Combine(root, "runtime");
        bool hasBundled = Directory.Exists(Path.Combine(rt, "shared", "Microsoft.NETCore.App"));
        if (!hasBundled && !RuntimeCheck.HasSystemDotNet10()) {
            Console.Error.WriteLine("[XIV-VFXStudio] 未检测到 .NET 10 (x64) 运行时 / .NET 10 (x64) runtime not found.");
            Console.Error.WriteLine("[XIV-VFXStudio] 下载地址 / Download: " + RuntimeCheck.DownloadUrl);
            if (!Console.IsInputRedirected) {
                RuntimeCheck.OpenDownloadPage();
            }
            return 1;
        }
        var psi = new ProcessStartInfo(target) {
            UseShellExecute = false,
            Arguments = string.Join(" ", Array.ConvertAll(args, Quote))
        };
        if (hasBundled) {
            psi.EnvironmentVariables["DOTNET_ROOT"] = rt;
            psi.EnvironmentVariables["DOTNET_MULTILEVEL_LOOKUP"] = "0";
        }
        using (var proc = Process.Start(psi)) {
            proc.WaitForExit();
            return proc.ExitCode;
        }
    }
}
"@ | Set-Content -Path $cliShimSrc -Encoding UTF8

$guiExe = Join-Path $commonDir "XIV-VFXStudio.exe"
$cliExe = Join-Path $commonDir "vfx.exe"
& $csc /nologo /optimize+ /target:winexe /platform:x64 "/win32icon:$iconPath" "/out:$guiExe" $guiShimSrc
if ($LASTEXITCODE -ne 0) { throw "GUI launcher compilation failed" }
& $csc /nologo /optimize+ /target:exe /platform:x64 "/win32icon:$iconPath" "/out:$cliExe" $cliShimSrc
if ($LASTEXITCODE -ne 0) { throw "CLI launcher compilation failed" }

# 4. Copy docs, license, and plugins into common payload (examples are excluded from release archives)
Copy-Item -Path (Join-Path $repoRoot "LICENSE"), (Join-Path $repoRoot "README.md"), (Join-Path $repoRoot "mcp-config.example.json") -Destination $commonDir -Force
$pluginsDir = Join-Path $commonDir "plugins"
New-Item -ItemType Directory -Path $pluginsDir -Force | Out-Null
foreach ($f in @("ffxiv_vfx.zip", "VfxStudio.zip", "README.md")) {
    $src = Join-Path $repoRoot "dist\$f"
    if (Test-Path $src) { Copy-Item -Path $src -Destination $pluginsDir -Force }
}

$gameTest = Join-Path $repoRoot "tools\game-test"
if ($WithGameTest -and (Test-Path $gameTest)) {
    Copy-Item -Path $gameTest -Destination $commonDir -Recurse -Force
    Copy-Item -Path (Join-Path $repoRoot "tests\regression.ps1") -Destination (Join-Path $commonDir "game-test") -Force # check.ps1 runs it
}

if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir -Force | Out-Null }

function Write-ZipWithHash([string]$srcFolder, [string]$archiveName) {
    $zipPath = Join-Path $OutDir "$archiveName.zip"
    if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
    Compress-Archive -Path $srcFolder -DestinationPath $zipPath -CompressionLevel Optimal
    $hash = (Get-FileHash -Path $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $archiveName.zip" | Set-Content -Path "$zipPath.sha256" -Encoding ASCII
    $sizeMB = [Math]::Round((Get-Item $zipPath).Length / 1MB, 2)
    Write-Host "  Archive : $zipPath ($sizeMB MB)" -ForegroundColor Green
    Write-Host "  SHA-256 : $zipPath.sha256 ($hash)"
}

# 5. Package NoRuntime variant (requires system .NET 10 runtime; prompts to download if missing)
if ($Variant -in @("All", "NoRuntime")) {
    Write-Host "[5/6] Compressing NoRuntime package (no bundled .NET runtime, no examples)..."
    $noRtName = "$baseName-no-runtime"
    $noRtDir = Join-Path $stageRoot $noRtName
    Copy-Item -Path $commonDir -Destination $noRtDir -Recurse -Force
    Write-ZipWithHash $noRtDir $noRtName
}

# 6. Package Full variant (bundles isolated .NET 10 runtime, no examples)
if ($Variant -in @("All", "Full")) {
    Write-Host "[6/6] Bundling isolated .NET 10 runtime & compressing Full package..."
    $candidates = @(
        $env:DOTNET_ROOT,
        (Split-Path -Parent (Get-Command dotnet).Source),
        "C:\Program Files\dotnet"
    ) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -Unique

    $dotnetRoot = $null
    $fxrVer = $null
    $rtVer = $null
    foreach ($cand in $candidates) {
        $fxrDir = Join-Path $cand "host\fxr"
        $ncDir = Join-Path $cand "shared\Microsoft.NETCore.App"
        if ((Test-Path $fxrDir) -and (Test-Path $ncDir)) {
            $f = (Get-ChildItem $fxrDir -Directory | Where-Object { $_.Name -like "10.*" } | Sort-Object Name -Descending | Select-Object -First 1).Name
            $r = (Get-ChildItem $ncDir -Directory | Where-Object { $_.Name -like "10.*" } | Sort-Object Name -Descending | Select-Object -First 1).Name
            if ($f -and $r) {
                $dotnetRoot = $cand
                $fxrVer = $f
                $rtVer = $r
                break
            }
        }
    }
    if (-not $dotnetRoot) { throw "Could not find installed .NET 10 runtime in: $($candidates -join ', ')" }
    Write-Host "  Using .NET runtime $rtVer (fxr $fxrVer) from $dotnetRoot"

    $fullDir = Join-Path $stageRoot $baseName
    Copy-Item -Path $commonDir -Destination $fullDir -Recurse -Force
    $runtimeDir = Join-Path $fullDir "runtime"
    New-Item -ItemType Directory -Path (Join-Path $runtimeDir "host\fxr\$fxrVer"), (Join-Path $runtimeDir "shared\Microsoft.NETCore.App\$rtVer") -Force | Out-Null
    Copy-Item -Path (Join-Path $dotnetRoot "host\fxr\$fxrVer\*") -Destination (Join-Path $runtimeDir "host\fxr\$fxrVer") -Recurse -Force
    Copy-Item -Path (Join-Path $dotnetRoot "shared\Microsoft.NETCore.App\$rtVer\*") -Destination (Join-Path $runtimeDir "shared\Microsoft.NETCore.App\$rtVer") -Recurse -Force

    Write-ZipWithHash $fullDir $baseName
}

Write-Host ""
Write-Host "Done!" -ForegroundColor Green
