# TaskKiller 构建

原生 C++ 版使用 Zig 0.14.1 构建。将完整的 Windows x86_64 工具包解压到项目根目录下的 `.tools/zig-0.14.1/`，保留 `zig.exe` 同级的 `lib/` 目录。

在项目根目录下运行以下 PowerShell 命令，生成 `taskkiller.exe`。

```powershell
$env:TASKKILLER_ZIG = (Resolve-Path '.tools\zig-0.14.1\zig.exe').Path
.\build.bat
```

`.tools/` 用于存放本地构建工具，已由 `.gitignore` 忽略，无需提交。
