# 端口监控（PortMonitor）

Windows 端口监控工具，可查看 TCP/UDP 端口占用情况，并按需结束占用端口的进程。

## 功能

- 枚举本机 TCP/UDP 连接（IPv4 + IPv6）
- 显示协议、地址、端口、连接状态、PID、进程名与路径
- 按端口、进程名、PID 搜索过滤
- 打开软件后自动展示 Windows 当前生效的 TCP/UDP 排除端口范围（IPv4 + IPv6），支持按端口筛选
- 确认后以管理员权限尝试解除指定的完整排除范围
- 手动刷新与自动刷新
- 结束进程（普通权限失败时按需 UAC 提权）
- 补充 Docker 端口映射显示（WSL2 转发异常时仍可看到容器声明的端口）
- 操作日志写入 `{安装目录}/log/{年}/{月}/{年-月-日}.log`
- 设置：浅色/深色/跟随系统主题、强调色、字体大小、自动刷新间隔

## 开发

### 环境要求

| 依赖 | 用途 | 下载 |
|------|------|------|
| [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) | 编译、运行、发布 | Windows x64 安装包 |

> **注意：** 项目目标框架为 .NET 8，但 `PortMonitor.slnx` 解决方案文件需要 **.NET SDK 9.0.200 或更高版本** 才能被 `dotnet build` 加载。若仅安装 .NET 8 SDK，请直接构建或发布单个 `src\PortMonitor.csproj`。

安装后验证：

```powershell
dotnet --version
```

### 本地运行

```powershell
cd 项目根目录
dotnet build src\PortMonitor.csproj
dotnet run --project src\PortMonitor.csproj
```

### 构建与离线测试

正常构建解决方案：

```powershell
dotnet build PortMonitor.slnx
```

首次构建可能需要联网还原 NuGet 依赖；依赖已还原后，构建可加 `--no-restore` 跳过还原：

```powershell
dotnet build PortMonitor.slnx --no-restore
```

若只安装了 .NET 8 SDK（无法直接加载 `.slnx`），可以直接构建测试项目：

```powershell
dotnet build tests\ExcludedPortRange.Tests\ExcludedPortRange.Tests.csproj
```

构建完成后直接运行测试 DLL：

```powershell
dotnet tests\ExcludedPortRange.Tests\bin\Debug\net8.0-windows\ExcludedPortRange.Tests.dll
```

运行测试需要 .NET 8 桌面运行时。测试程序默认只执行离线检查（不启用 `--live`）；`--live` 是可选参数，传入后会读取本机排除端口范围和 WinNAT 状态。

### 查看和解除排除端口范围

软件打开后会自动读取并展示当前全部 Windows TCP/UDP 排除端口范围。顶部搜索框输入端口号（1–65535）可筛选出包含该端口的完整范围，清空搜索即可恢复全部范围；协议筛选也会作用于排除范围。点击「刷新」会同时重新读取端口占用和排除范围。点击「解除此范围」会先要求确认，再通过 UAC 尝试解除整个当前生效的范围，并重新读取核实结果。排除范围可能由系统组件或其他软件管理，界面显示的范围本身不代表确定来源。

如果要临时释放某个被动态排除的端口（例如 8080），请在搜索框输入单个端口号，点击包含该端口的「临时释放端口」，确认后程序会按 `net stop winnat` 流程暂停整个 Windows NAT 服务，并确认 IPv4/IPv6 当前排除范围都不再覆盖该端口。此操作可能影响 WSL、Docker 和其他依赖 WinNAT 的网络；端口项目启动后必须点击「恢复 WinNAT」。程序只会恢复本次由自己暂停的 WinNAT，关闭窗口时也会提示未恢复的状态。

## 发布与打包

打包前请先进入项目根目录（包含 `src`、`installer`、`scripts` 的目录）。

### 打包依赖

| 依赖 | 是否必需 | 用途 | 下载 |
|------|----------|------|------|
| .NET 8 SDK | **必需** | 执行 `dotnet publish` | https://dotnet.microsoft.com/download/dotnet/8.0 |
| [Inno Setup 6](https://jrsoftware.org/isdl.php) | 仅安装包方式需要 | 生成 `.exe` 安装程序 | https://jrsoftware.org/isdl.php |

检查 Inno Setup 6 是否已安装：

```powershell
Test-Path "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
```

返回 `True` 表示已安装；默认安装路径为 `C:\Program Files (x86)\Inno Setup 6\`。

---

### 方式一：绿色版（单个 exe）

适合自用或拷贝给他人直接运行，**目标电脑无需安装 .NET**。

```powershell
dotnet publish src\PortMonitor.csproj `
  -c Release `
  -r win-x64 `
  --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:DebugType=None `
  -p:DebugSymbols=false `
  -o publish
```

**输出位置：**

| 文件 | 说明 |
|------|------|
| `publish\PortMonitor.exe` | 可执行文件（约 150 MB，含运行时） |

> 若未加 `DebugSymbols=false`，可能还会生成 `PortMonitor.pdb`（调试符号，仅开发用）。分发给用户时**只需 `PortMonitor.exe`**，`.pdb` 可删除。

双击 `publish\PortMonitor.exe` 即可运行。

---

### 方式二：安装包（推荐对外分发）

生成带安装向导的 Setup 程序，安装到 `C:\Program Files\端口监控\`。

**步骤 1：** 确保已安装 [Inno Setup 6](https://jrsoftware.org/isdl.php)

**步骤 2：** 一键发布（推荐）

```powershell
.\scripts\publish.ps1
```

脚本会按自身所在目录定位项目根目录，可在任意当前目录下调用。

脚本会自动：

1. 执行 `dotnet publish`，生成 `publish\PortMonitor.exe`
2. 若检测到 Inno Setup，编译 `installer\setup.iss`

**输出位置：**

| 文件 | 说明 |
|------|------|
| `publish\PortMonitor.exe` | 中间产物（绿色版 exe） |
| `dist\PortMonitor-Setup-1.0.0.exe` | **最终安装包**（发给用户） |

若未安装 Inno Setup，脚本仍会生成 `publish\` 下的绿色版，并提示未找到 Inno Setup。

**手动编译安装包（可选）：**

先完成上面的 `dotnet publish`，再执行：

```powershell
& "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" installer\setup.iss
```

或在 Inno Setup 中打开 `installer\setup.iss`，点击「编译」。

---

### 修改版本号

发新版本时，请同步修改：

- `src\PortMonitor.csproj` → `<Version>1.0.0</Version>`
- `installer\setup.iss` → `#define MyAppVersion "1.0.0"`

---

### 目录说明

| 目录 | 说明 | 可否删除 |
|------|------|----------|
| `publish/` | `dotnet publish` 输出 | 可删，重新 publish 即可 |
| `dist/` | Inno Setup 生成的安装包 | 可删，重新编译即可 |
| `src/bin/`、`src/obj/` | 编译缓存 | 可删，`dotnet clean` 清理 |

以上目录均已在 `.gitignore` 中，无需提交到 Git。

## 技术栈

- C# + WPF (.NET 8)
- MVVM (CommunityToolkit.Mvvm)
- Serilog 文件日志
- Windows IP Helper API
- Inno Setup 安装程序
