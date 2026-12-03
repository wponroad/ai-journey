# W05 D3 · Windows 上装 pgvector

> 2026-12-02
>
> 一句话：**PostgreSQL 装完只花 15 分钟，pgvector 花了两小时——三个卡点里没有一个是我操作错了，全是环境差异。**

## 这台机器的环境

先记下来，因为后面每条命令都依赖这些路径：

| 项 | 值 |
|---|---|
| PostgreSQL | **17.12**，装在 `D:\Program Files\PostgreSQL\17` |
| 服务名 | `postgresql-x64-17`（安装后自动启动） |
| 端口 | 5432 |
| Visual Studio | **18 Community**，`F:\Program Files\Microsoft Visual Studio\18\Community` |
| MSVC 编译器 | `14.51.36231` |
| Windows SDK | **10.0.19041.0**，在 **`D:\Windows Kits\10`** ← 注意不是 C 盘 |
| pgvector | 源码 master 分支，编译出版本 **0.8.7** |

**三处都不在默认位置**：PG 在 D 盘、VS 在 F 盘、SDK 在 D 盘。这就是后面所有麻烦的根源。

---

## 一、装 PostgreSQL（15 分钟，没难度）

下载：<https://www.enterprisedb.com/downloads/postgres-postgresql-downloads>

选 **Windows x86-64**，版本 16 或 17。

安装时只有三个地方要注意：

| 步骤 | 注意 |
|---|---|
| 密码 | **记下来**，后面每条 psql 命令都要用 |
| 端口 | 默认 5432，被占用就改 5433 |
| Stack Builder | 最后一步问要不要运行，**取消**，用不上 |

装完验证（把路径换成你的）：

```cmd
"D:\Program Files\PostgreSQL\17\bin\psql.exe" -U postgres -c "SELECT version();"
```

能出版本号就成功了。

### 加进 PATH 会省很多事

```cmd
setx PATH "%PATH%;D:\Program Files\PostgreSQL\17\bin"
```

**新开一个终端**才生效，之后可以直接写 `psql`。

### 嫌每次输密码麻烦

```cmd
set PGPASSWORD=你的密码
```

只对当前终端有效。别写进系统环境变量，那是明文密码。

---

## 二、编译 pgvector：三个坑

### 坑 1：GitHub 不通，但 `codeload` 通

这台机器上：

| 域名 | 结果 |
|---|---|
| `github.com` | 超时 |
| `raw.githubusercontent.com` | 超时 |
| `ghproxy.net` | 超时 |
| **`codeload.github.com`** | **200，1.8 秒** ✅ |

`codeload` 是 GitHub 下载源码压缩包的专用域名，**和主站是不同的线路**。

所以不用 `git clone`，直接下 zip：

```bash
mkdir -p /d/pgvector-build && cd /d/pgvector-build
curl -L -o pgvector.zip https://codeload.github.com/pgvector/pgvector/zip/refs/heads/master
unzip -q pgvector.zip
```

（Git Bash 里执行。留意 `unzip` 如果没有，用 PowerShell 的 `Expand-Archive`）

指定版本就把 URL 换掉：

```
https://codeload.github.com/pgvector/pgvector/zip/refs/tags/v0.8.0
```

### 坑 2：`corecrt.h` 找不到（最隐蔽的一个）

编译第一行就报：

```
crtdefs.h(10): fatal error C1083: 无法打开包括文件: "corecrt.h"
```

**这个错和 pgvector 一点关系都没有**，它是 Windows SDK 的头文件找不到。

原因是：`vcvars64.bat` 通过**注册表**找 SDK 的默认安装位置（`C:\Program Files (x86)\Windows Kits\10`），而这台机器的 SDK 装在了 `D:\Windows Kits\10`。

结果就是：编译器本身能用（`cl.exe` 找到了），但一个系统头文件都找不到。

**判断方法**：看这两个目录哪个存在

```cmd
dir "C:\Program Files (x86)\Windows Kits\10\Include"
dir "D:\Windows Kits"
```

**解法**：手动把 SDK 路径塞进 `INCLUDE` 和 `LIB`，在 `vcvars64.bat` 之后、`nmake` 之前。

完整命令（**在 cmd 里跑，不是 PowerShell**）：

```cmd
call "F:\Program Files\Microsoft Visual Studio\18\Community\VC\Auxiliary\Build\vcvars64.bat"

set "SDKINC=D:\Windows Kits\10\Include\10.0.19041.0"
set "SDKLIB=D:\Windows Kits\10\Lib\10.0.19041.0"
set "INCLUDE=%SDKINC%\ucrt;%SDKINC%\shared;%SDKINC%\um;%INCLUDE%"
set "LIB=%SDKLIB%\ucrt\x64;%SDKLIB%\um\x64;%LIB%"

set "PGROOT=D:\Program Files\PostgreSQL\17"
cd /d D:\pgvector-build\pgvector-master

nmake /F Makefile.win
```

> **注意**：这几行必须在**同一个 cmd 窗口**里连续执行。
> `set` 只影响当前窗口，关掉就没了；换一个窗口要重新 `call vcvars64.bat`。

成功的标志：

```
   正在创建库 vector.lib 和对象 vector.exp
copy sql\vector.sql sql\vector--0.8.7.sql
```

目录里能看到 `vector.dll`（约 274 KB）。

### 坑 3：`nmake install` 报「拒绝访问」

```
copy vector.dll "D:\Program Files\PostgreSQL\17\lib"
拒绝访问。
已复制 0 个文件。
```

**因为要往 `Program Files` 里写文件，必须有管理员权限。**

`nmake install` 会重新走一遍编译流程（可能又碰到坑 2），所以**更稳的做法是只做复制**。

**以管理员身份**开 PowerShell（右键开始菜单 →「终端(管理员)」），跑：

```powershell
$src = "D:\pgvector-build\pgvector-master"
$pg  = "D:\Program Files\PostgreSQL\17"

Copy-Item "$src\vector.dll"      "$pg\lib\"             -Force
Copy-Item "$src\vector.control"  "$pg\share\extension\" -Force
Copy-Item "$src\sql\vector*.sql" "$pg\share\extension\" -Force

# 验证
Get-ChildItem "$pg\share\extension" -Filter "vector*" | Select-Object Name
```

只要这三个位置对，就不需要 `nmake install`：

| 源文件 | 目标目录 |
|---|---|
| `vector.dll` | `PostgreSQL\17\lib\` |
| `vector.control` | `PostgreSQL\17\share\extension\` |
| `sql\vector*.sql` | `PostgreSQL\17\share\extension\` |

---

## 三、验证装好了

### 0. 先看这个：最容易漏的一步

如果 `CREATE EXTENSION vector;` 报：

```
错误:  扩展 "vector" 不可用
详情:  无法打开扩展控制文件 ".../share/extension/vector.control": No such file or directory
```

**不是编译失败，是文件没复制过去。**

逐项检查：

```cmd
dir "D:\Program Files\PostgreSQL\17\lib\vector.dll"
dir "D:\Program Files\PostgreSQL\17\share\extension\vector*"
```

两个都空 = 复制那一步没做，或者**用了非管理员的 PowerShell**。

普通 PowerShell 里 `Copy-Item` 到 `Program Files` 会**静默失败**（或者报 Access denied 但很容易被后面的输出淹没）。

判断当前窗口是不是管理员：**标题栏有没有「管理员:」这几个字**。

### 1. 文件到位

```cmd
dir "D:\Program Files\PostgreSQL\17\lib\vector.dll"
dir "D:\Program Files\PostgreSQL\17\share\extension\vector*"
```

### 2. 扩展能加载

```cmd
set PGPASSWORD=你的密码

"D:\Program Files\PostgreSQL\17\bin\psql.exe" -U postgres -c "CREATE DATABASE ragkb;"
"D:\Program Files\PostgreSQL\17\bin\psql.exe" -U postgres -d ragkb -c "CREATE EXTENSION vector;"
"D:\Program Files\PostgreSQL\17\bin\psql.exe" -U postgres -d ragkb -c "SELECT extversion FROM pg_extension WHERE extname='vector';"
```

最后一条输出 `0.8.7` 就全通了。

### 3. 真的能算相似度吗

```sql
-- 建表
CREATE TABLE t (id int, emb vector(3));

-- 插两条
INSERT INTO t VALUES (1, '[1,0,0]'), (2, '[0,1,0]');

-- 按距离排序（<=> 是余弦距离，越小越像）
SELECT id, emb <=> '[1,0,0]' AS dist FROM t ORDER BY dist;
```

`id=1` 的 dist 应该是 0（完全相同），`id=2` 是 1（正交）。

**这一步验证的是「扩展真的在工作」，而不只是「文件放对了」。**

---

## 四、如果重来一次

按这个顺序做，能省一小时：

| 步骤 | 时间 | 关键点 |
|---|---|---|
| 1. 装 PostgreSQL | 15 min | 记密码、取消 Stack Builder |
| 2. 查 SDK 在哪 | 1 min | `dir "C:\Program Files (x86)\Windows Kits\10"` 和 `dir D:\Windows Kits` |
| 3. 下源码 | 2 min | 用 `codeload.github.com`，不用 `git clone` |
| 4. 编译 | 3 min | **先确认 INCLUDE 里有没有 `ucrt`** |
| 5. 管理员复制文件 | 2 min | 三个 Copy-Item，不跑 `nmake install` |
| 6. 建库 + CREATE EXTENSION | 2 min | 用 `extversion` 确认 |

**第 4 步的判断方法**，比报错后再查快得多：

```cmd
call "...\vcvars64.bat"
echo %INCLUDE%
```

如果输出里**没有 `ucrt`**，就一定会在编译第一步失败，直接去补 SDK 路径，别浪费时间。

---

## 五、这几条能复用到别的地方

| 经验 | 适用范围 |
|---|---|
| `codeload.github.com` 和 `github.com` 是不同线路 | 任何 GitHub 被墙但要下源码的场景 |
| Windows C++ 编译报「找不到系统头文件」→ 查 `INCLUDE` 里有没有 `ucrt` | 任何要编译 C 扩展的场景（Python 原生包、PG 扩展、Redis 模块） |
| `Program Files` 下的写入一律要管理员 | 所有 Windows 软件安装 |
| `nmake install` 会重跑编译，装文件用 `Copy-Item` 更稳 | 同上 |

---

## 附：这次的环境探测命令（Windows）

装之前先跑一遍，能提前知道会遇到哪个坑：

```powershell
# PostgreSQL 装在哪、服务在不在
Get-Service | Where-Object { $_.Name -like '*postgre*' }
Get-Process postgres -ErrorAction SilentlyContinue | Select-Object Id, Path
netstat -ano | Select-String ":5432"

# VS 有没有 C++ 工具链
& "C:\Program Files (x86)\Microsoft Visual Studio\Installer\vswhere.exe" `
    -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath

# Windows SDK 在哪（关键）
foreach ($k in @("C:\Program Files (x86)\Windows Kits\10","C:\Program Files\Windows Kits","D:\Windows Kits")) {
    if (Test-Path $k) { "SDK: $k" }
}
```
