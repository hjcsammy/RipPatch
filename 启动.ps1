<#
.SYNOPSIS
    RipPatch 启动器（双击用）。

.DESCRIPTION
    放在仓库根目录。双击本文件（或它同目录的 启动.cmd）即可：

      第一次：自动把程序编译出来（会检查并补装 .NET 11 SDK、拉取依赖）
      以后  ：直接打开界面，不再编译，几秒钟

    编译产物用自包含发布（publish\），所以之后就算换了台没装 .NET 的机器，
    把 publish\RipPatch-win-x64 整个目录拷过去也能直接跑。

    出问题时窗口不会一闪就没 —— 它会把错误留在屏幕上等你看。

.PARAMETER GamePath
    游戏路径。给了它（并给 Output）就走命令行导出，不开界面。

.PARAMETER Output
    导出目录。

.PARAMETER Force
    强制重新编译（代码改过、或者怀疑产物坏了时用）。

.PARAMETER NoBuild
    不编译，只启动。没编译过就直接报错。

.PARAMETER Dev
    本机测试最新代码：忽略 publish\ 里的旧自包含包，先重新编译，再启动 bin\Release。
    改完代码想立刻看到效果时用这个；平时双击启动不需要它。

.PARAMETER Background
    隐藏启动（启动.cmd 无参数双击时使用）：不保留控制台窗口；
    需要构建时会提示，出错时用对话框显示原因。

.EXAMPLE
    双击运行 → 打开界面

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File 启动.ps1 -Dev
    用当前源码的最新构建打开界面（跳过 publish\ 旧包）

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File 启动.ps1 -GamePath "D:\Game" -Output "D:\Export"
    命令行导出
#>
[CmdletBinding()]
param(
    [string]$GamePath,
    [string]$Output,
    [string]$Only,
    [switch]$Force,
    [switch]$NoBuild,
    [switch]$Dev,
    [switch]$Background
)

$ErrorActionPreference = 'Stop'

$root = $PSScriptRoot
$publishedExe = Join-Path $root 'publish\RipPatch-win-x64\RipPatch.exe'
$builtExe = Join-Path $root 'RipPatch\bin\Release\net11.0\RipPatch.exe'
$arp = Join-Path $root 'tools\arp.ps1'

function Say($text, $color = 'Gray') {
    if ($color -eq 'Gray') { Write-Host $text } else { Write-Host $text -ForegroundColor $color }
}

function Show-BackgroundNotice([string]$text) {
    if (-not $Background) { return }
    Add-Type -AssemblyName System.Windows.Forms
    [System.Windows.Forms.MessageBox]::Show($text, 'RipPatch', 'OK', 'Information') | Out-Null
}

# ---------------------------------------------------------------- 找可执行文件

function Resolve-Exe {
    # -Dev：测试最新代码，直接锁定 bin\Release，不看 publish\ 里的旧包。
    if ($Dev) {
        if (Test-Path -LiteralPath $builtExe) { return $builtExe }
        return $null
    }

    # 自包含发布是首选：不依赖机器上装了什么，目录也能整个拷走。
    # 但它必须是新的 —— 旧发布包也要先用，等于让用户看着上一版界面找新功能。
    if ((Test-Path -LiteralPath $publishedExe) -and -not (Test-BuildStale $publishedExe)) {
        return $publishedExe
    }

    # 发布缺失或已经过期：退回本机编译产物（必要时调用方会先重建）。
    # bin\Release 是 framework-dependent 的，换台没装 .NET 的机器就跑不起来，
    # 所以它只在这台开发机上充当「最新代码」的载体。
    if (Test-Path -LiteralPath $builtExe) { return $builtExe }
    if (Test-Path -LiteralPath $publishedExe) { return $publishedExe }
    return $null
}

function Test-Published {
    return (Test-Path -LiteralPath $publishedExe)
}

# ---------------------------------------------------------------- 源码新鲜度
#
# 双击启动的语义是「用我刚改的代码打开」。原来的判定只看 publish\ 在不在，
# 改了代码再双击，用的还是上一次发布的旧程序，界面上看不到新东西。
# 这里在每次启动前比较一次源码与产物的时间戳，源码更新就自动重建。
#
# 为什么重建 bin\Release 而不是重新 publish：
#   publish 要几分钟，日常改一行代码不值当；bin\Release 是 framework-dependent 的，
#   在这台装了 .NET 11 的机器上跑得起来，拿来测试足够。
#   publish\ 仍然只在没有 bin、或者你显式 -Force 时才做。

# 一个新程序，早于这些文件就算「旧了」。只列会改变行为的
# 源文件和构建描述，不扫 bin/obj/publish（那里面全是产物，扫了永远不相等）。
#
# 每项是「目录 + 过滤 + 是否递归」。不能用 `RipPatch\**\*.cs` 这种写法：
# Split-Path 会把 `**` 当成真实目录名，Test-Path 直接失败，等于什么都没扫到。
$sourceScans = @(
    @{ Dir = 'RipPatch\Api';           Filter = '*.cs'; Recurse = $true },
    @{ Dir = 'RipPatch\Patches';       Filter = '*.cs'; Recurse = $true },
    @{ Dir = 'RipPatch\Patching';      Filter = '*.cs'; Recurse = $true },
    @{ Dir = 'RipPatch\Sprites';       Filter = '*.cs'; Recurse = $true },
    @{ Dir = 'RipPatch\Shader';        Filter = '*.cs'; Recurse = $true },
    @{ Dir = 'RipPatch\Desktop';       Filter = '*.cs'; Recurse = $true },
    @{ Dir = 'RipPatch\Desktop';       Filter = '*.axaml'; Recurse = $true },
    @{ Dir = 'RipPatch';               Filter = '*.cs'; Recurse = $false },
    @{ Dir = 'RipPatch';               Filter = '*.csproj'; Recurse = $false }
)

# 排除的目录：编译中间产物、依赖库。Plugins 是 Unity 编辑器脚本，
# 不参与编译、但会原样复制到输出，改了它不该触发 C# 编译（那会白等几十秒）。
$excludedPattern = '\\(bin|obj)\\|\\Plugins\\'

function Get-NewestSourceTime {
    $newest = [datetime]::MinValue
    foreach ($scan in $sourceScans) {
        $dir = Join-Path $root $scan.Dir
        if (-not (Test-Path -LiteralPath $dir)) { continue }
        Get-ChildItem -LiteralPath $dir -Filter $scan.Filter -File -Recurse:$scan.Recurse -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -notmatch $excludedPattern } |
            ForEach-Object {
                if ($_.LastWriteTime -gt $newest) { $newest = $_.LastWriteTime }
            }
    }
    return $newest
}

# 产物是否比源码旧（只比较 exe 的时间）。
function Test-BuildStale([string]$exe) {
    if (-not (Test-Path -LiteralPath $exe)) { return $true }

    $newestSource = Get-NewestSourceTime
    if ($newestSource -eq [datetime]::MinValue) { return $false }

    return $newestSource -gt (Get-Item -LiteralPath $exe).LastWriteTime
}

# 只要 bin\Release 里没有程序、或者程序比源码旧，就编译一次。
# 用 arp.ps1 build：它会顺带把 Desktop 视图等资源复制到输出目录。
function Ensure-BuildUpToDate {
    $needBuild = (-not (Test-Path -LiteralPath $builtExe)) -or (Test-BuildStale $builtExe)
    if (-not $needBuild) {
        return
    }
    if (-not (Test-Path -LiteralPath $arp)) {
        throw "找不到 $arp。启动器必须放在仓库根目录（和 tools\ 同级）。"
    }

    Show-BackgroundNotice '正在准备 RipPatch（首次启动或检测到代码更新），可能需要几分钟。完成后会自动打开窗口。'
    Say '检测到源码比上次编译新，正在重新编译（只编译不发布，通常几十秒）...' 'Cyan'
    Say '改过的东西会自动带上，不用手动跑任何命令。' 'DarkGray'
    Say ''

    $argList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $arp, 'build', '-Configuration', 'Release')
    & powershell @argList
    $code = $LASTEXITCODE
    if ($code -ne 0 -or -not (Test-Path -LiteralPath $builtExe)) {
        throw "编译失败（退出码 $code）。上面的红色文字就是原因，也可以单独跑 `"$arp doctor`" 看环境。"
    }
    Say ''
    Say '编译完成。' 'Green'
    Say ''
}

#
# 有没有可以直接启动的程序（按当前模式判断）。
# 每次进来都现算，不缓存 —— 用户的直觉是「双击一下就该用上我刚改的东西」。
function Test-Ready {
    $candidate = Resolve-Exe
    return $null -ne $candidate
}


# -Dev 模式：只编译 Release，不发布自包含包（省掉几分钟的 publish）。
function Build-Dev {
    if (-not (Test-Path -LiteralPath $arp)) {
        throw "找不到 $arp。启动器必须放在仓库根目录（和 tools\ 同级）。"
    }
    Show-BackgroundNotice '正在编译 RipPatch，完成后会自动打开窗口。'
    Say '编译当前代码（Release）...' 'Cyan'
    Say 'Avalonia 视图资源会随构建复制到 bin\Release\net11.0，改完界面也能立刻看到。' 'DarkGray'
    Say ''

    $argList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $arp, 'build', '-Configuration', 'Release')
    & powershell @argList
    $code = $LASTEXITCODE

    if ($code -ne 0 -or -not (Test-Path -LiteralPath $builtExe)) {
        throw "编译失败（退出码 $code）。上面的红色文字就是原因，也可以单独跑 `"$arp doctor`" 看环境。"
    }
    Say ''
    Say '编译完成。' 'Green'
    Say ''
}

function Build-IfNeeded {
    if (-not (Test-Path -LiteralPath $arp)) {
        throw "找不到 $arp。启动器必须放在仓库根目录（和 tools\ 同级）。"
    }
    Show-BackgroundNotice '正在准备 RipPatch（首次启动或检测到代码更新），可能需要几分钟。完成后会自动打开窗口。'
    if ($Force) {
        Say '按 -Force 重新发布 ...' 'Cyan'
    } else {
        Say '第一次启动，正在准备程序（自动安装依赖 + 编译，大约几分钟）...' 'Cyan'
        Say '以后再启动就不用等这一步了。' 'DarkGray'
    }
    Say ''

    # 走 arp.ps1 publish：自包含产物，换台机器也能直接跑。
    # 用 -File 起独立进程，输出直接继承，进度条正常显示。
    $argList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $arp, 'publish')
    if ($Force) { $argList += '-Force' }
    & powershell @argList
    $code = $LASTEXITCODE

    if ($code -ne 0 -or -not (Test-Path -LiteralPath $publishedExe)) {
        throw "编译失败（退出码 $code）。上面的红色文字就是原因，也可以单独跑 `"$arp doctor`" 看环境。"
    }
    Say ''
    Say '准备完成。' 'Green'
    Say ''
}

function Start-App([string]$exe) {
    $argList = @()
    $mode = '桌面界面'

    if ($GamePath) {
        if (-not $Output) { throw '给了 -GamePath 但没给 -Output。导出需要两个路径。' }
        if (-not (Test-Path -LiteralPath $GamePath)) { throw "找不到游戏路径：$GamePath" }
        $argList += $GamePath, $Output
        $mode = "命令行导出 → $Output"
        if ($Only) { $argList += '--only', $Only }
    } elseif ($Only) {
        throw '-Only 需要配合 -GamePath 和 -Output（命令行导出）使用。'
    }

    Say "启动：$mode" 'Cyan'
    Say "程序：$exe" 'DarkGray'
    Say ''

    # apphost 不会自动发现 %USERPROFILE%\.dotnet 里解压安装的运行时；
    # publish 是自包含的，但退回 bin\Release 的框架依赖产物时显式指定 DOTNET_ROOT。
    if (-not $env:DOTNET_ROOT) {
        $userDotnet = Join-Path $env:USERPROFILE '.dotnet'
        $userRuntime = Join-Path $userDotnet 'shared\Microsoft.NETCore.App'
        if ((Test-Path -LiteralPath (Join-Path $userDotnet 'dotnet.exe')) -and
            (Get-ChildItem -LiteralPath $userRuntime -Directory -Filter '11.*' -ErrorAction SilentlyContinue)) {
            $env:DOTNET_ROOT = $userDotnet
        }
    }

    $exeDir = Split-Path -Parent $exe

    if (-not $GamePath) {
        # Detach the desktop app from this launcher so the console can close
        # immediately. The app keeps its own directory as working directory
        # so settings and logs still land next to the binary.
        $proc = Start-Process -FilePath $exe -WorkingDirectory $exeDir -PassThru
        Start-Sleep -Milliseconds 1500
        if ($proc.HasExited -and $proc.ExitCode -ne 0) {
            throw "程序异常退出（退出码 $($proc.ExitCode)）。日志：$(Join-Path $exeDir 'RipPatch.Headless.log')"
        }
        return
    }

    # CLI export stays synchronous so stdout remains attached.
    Push-Location $exeDir
    try {
        & $exe @argList
        $code = $LASTEXITCODE
    } finally {
        Pop-Location
    }

    if ($code -ne 0) {
        throw "程序异常退出（退出码 $code）。日志：$(Join-Path (Split-Path -Parent $exe) 'RipPatch.Headless.log')"
    }
}

# ---------------------------------------------------------------- 主流程

try {
    # 触发构建的条件（按优先级）：
    #   -Dev        → 只编译不发布，并锁定 bin\Release
    #   -Force      → 无条件重新发布（打可分发的包时用）
    #   没有发布产物 → 首次运行，或之前只 build 过
    #   源码比产物新 → 普通双击也会自动增量编译一次，保证「双击就是最新代码」
    #
    # 只有 bin\Release 而没有 publish\ 时也要构建：bin 是 framework-dependent 的，
    # 换个没装 .NET 的机器就跑不起来，不能算「准备好了」。
    if ($Dev) {
        if ($NoBuild) {
            if (-not (Test-Ready)) {
                throw "还没有编译过的程序，且指定了 -NoBuild。先别加 -NoBuild 跑一次 -Dev。"
            }
            Say '按 -NoBuild 跳过了编译，直接启动 bin\Release 里的现有程序。' 'Yellow'
        } else {
            Build-Dev
        }
    } elseif ($Force) {
        Build-IfNeeded
    } elseif (-not (Test-Published)) {
        if ($NoBuild) {
            if (-not (Test-Ready)) {
                throw "还没有编译过的程序，且指定了 -NoBuild。先双击启动器（或跑 `"$arp publish`"）编译一次。"
            }
            Say '按 -NoBuild 跳过了发布，将使用 bin\Release 里的程序（需要本机装有 .NET 11 运行时）。' 'Yellow'
        } else {
            Build-IfNeeded
        }
    } elseif ($NoBuild) {
        Say '按 -NoBuild 跳过了「源码是否更新」的检查，直接用现有程序。' 'Yellow'
    } else {
        # 普通双击：先看两处产物谁还能用。
        #   publish\ 还新（源码没超过它）→ 直接启动它，自包含，最快。
        #   publish\ 缺失或过期           → 用 bin\Release；它比源码旧就先增量编译。
        # 这样「双击就是最新代码」在两种状态下都成立，而不用每次都重新发布。
        $publishedUsable = (Test-Path -LiteralPath $publishedExe) -and -not (Test-BuildStale $publishedExe)
        if (-not $publishedUsable) {
            if (-not (Test-Path -LiteralPath $publishedExe)) {
                Say '还没有发布包，改用本机编译的版本启动。' 'DarkGray'
            } else {
                Say '发布包过期（上次发布之后又改过代码），改用本机最新编译的版本启动。' 'DarkGray'
                Say '要更新发布包（分发给别人才需要）请跑：.\tools\arp.ps1 package' 'DarkGray'
            }
            if (Test-BuildStale $builtExe) {
                Ensure-BuildUpToDate
            }
            Start-App $builtExe
            exit 0
        }
    }

    $exe = Resolve-Exe
    if (-not $exe) {
        if ($Dev) { throw "编译完了但找不到 $builtExe，请检查 bin\Release 目录。" }
        throw '编译完了但找不到 exe，请检查 publish\ 目录。'
    }

    Start-App $exe
}
catch {
    Say ''
    Say '──────────────────────────────────────────────' 'Red'
    Say (' 出错了：' + $_.Exception.Message) 'Red'
    Say '──────────────────────────────────────────────' 'Red'
    Say ''
    Say '这个窗口先别关，把上面所有内容截图或复制发出来即可。' 'Yellow'
    Say ''
    Say '常见情况：' 'Gray'
    Say '  · 没装 .NET 11 SDK      → 重跑一次，启动器会自动装' 'Gray'
    Say '  · 发布包不完整或 .NET 11 缺失 → 重跑启动器，或重新解压完整的发布包' 'Gray'
    Say '  · 网络访问不了 GitHub   → 检查代理' 'Gray'
    Say ''
    if ($Background) {
        try {
            Add-Type -AssemblyName System.Windows.Forms
            [System.Windows.Forms.MessageBox]::Show(
                "RipPatch 启动失败：`n`n$($_.Exception.Message)`n`n请查看程序目录里的 RipPatch.Headless.log。",
                'RipPatch', 'OK', 'Error') | Out-Null
        } catch { }
    } elseif ($Host.Name -eq 'ConsoleHost') {
        Read-Host '按 Enter 键关闭'
    }
    exit 1
}
