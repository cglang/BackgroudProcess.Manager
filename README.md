# BackgroudProcess.Manager（bpm）

一个极简的 Windows 后台进程守护工具：用一份 INI 配置声明「要跑哪些程序」，由 `bpm daemon` 常驻检查、拉起、重启，并把子进程的控制台输出落盘。

- 程序名（AssemblyName）：`bpm`
- 版本：`v0.1.0`
- 目标框架：.NET 10（AOT 发布，单个 exe，无运行时依赖）
- 运行平台：Windows

## 架构

```
bpm.exe                    CLI（人机入口）
  │  命名管道 \\.\pipe\bpm-<用户>-<会话>
  ▼
bpm daemon                守护进程（唯一执行者）
  ├─ Supervisor            对账循环：配置 ↔ 子进程
  ├─ ChildProcess × N      拉起 / 等待退出 / 退避重启 / 输出泵
  ├─ JobObject             守护进程异常死亡时连带结束子进程
  └─ 日志                  logs/<名称>.log、logs/daemon.log
```

职责边界：

| 组件 | 职责 |
| --- | --- |
| `bpm.ini`（配置文件） | 唯一事实来源：跑什么、怎么跑、要不要自动拉 |
| `bpm daemon` | 唯一的「拉起 / 停止 / 重启」执行者，同时负责日志落盘 |
| `bpm <命令>` | 只改配置 + 通过管道通知守护进程，不直接动子进程 |

守护进程与 CLI 之间没有配置文件写入竞争：**守护进程只读配置，CLI 只写配置**，写配置时用「临时文件 + 原子替换」，守护进程按修改时间自动重载。

## 配置文件

INI 格式，默认位置：

| 环境 | 配置文件 |
| --- | --- |
| Release | `%USERPROFILE%\.config\bpm\bpm.ini` |
| DEBUG | 程序所在目录 `bpm.ini` |

可用全局选项 `--config <文件>` 或环境变量 `BPM_CONFIG` 指定其他路径。日志默认在同目录的 `logs/` 下。

```ini
; 注释必须独占一行（不要写在值后面，因为 args 里可能有分号）

[web]
path = C:\apps\web\web.exe
args = --port 8080
cwd = C:\apps\web
auto_start = true
restart = always

[worker]
path = C:\apps\worker\worker.exe
args = --once
auto_start = true
restart = never

[debug-tool]
path = C:\tools\profile.exe
auto_start = false
```

每个 `[段名]` 就是一个条目，段名即 `bpm start/stop/logs` 里用的名称。

| 键 | 说明 | 默认 |
| --- | --- | --- |
| `path` | 可执行文件 / 脚本路径（必填）。支持 `%ENV%`、`~`，相对路径相对于配置文件目录 | - |
| `args` | 传给子进程的命令行，原样传给 `ProcessStartInfo.Arguments` | 空 |
| `cwd` | 工作目录 | `path` 所在目录 |
| `auto_start` | 守护进程启动时是否自动拉起 | `true` |
| `restart` | `always` = 退出后一直重试；`never` = 退出后不再重启 | `always` |
| `delay` | 首次拉起前等待的秒数，`0` = 立即启动（范围 0~86400） | `0` |
| `encoding` | 日志解码编码，中文控制台程序可写 `gbk` | `utf-8` |
| `log` | 自定义日志文件路径 | `logs/<名称>.log` |

`[defaults]` 段可以给所有条目提供默认值（条目里写了就覆盖）：

```ini
[defaults]
auto_start = true
encoding = gbk
```

`[daemon]` 段控制守护进程本身：

```ini
[daemon]
poll = 5                    ; 状态检查间隔（秒）
log_dir = logs              ; 日志目录，相对配置文件目录
log_max_mb = 10             ; 单个日志文件上限
log_keep = 3                ; 保留的轮转文件个数
stop_timeout = 5            ; 先请求关闭，超时后强杀进程树
kill_children_on_exit = true ; 守护进程被强杀时是否连带结束子进程
```

### 三种维护方式

| 需求 | 配置 |
| --- | --- |
| 自启动，失败后一直重启 | `auto_start = true` + `restart = always` |
| 自启动，失败后不重启 | `auto_start = true` + `restart = never` |
| 不自动启动（手动 `bpm start`） | `auto_start = false` |

`restart = always` 使用退避重试：连续失败按 1、2、4、8、16、30 秒递增，稳定运行 60 秒后重新从 1 秒开始，永不放弃。

`delay` 只作用于「首次拉起」：守护进程启动（或配置重载后自动拉起）会先等待指定秒数，期间状态为「等待启动」，`bpm stop` 可立即取消。手动 `bpm start` / `bpm restart` 会跳过延时立即启动；崩溃后的重启走退避，不叠加 `delay`。

## 安装 / 构建

```bash
dotnet build                 # 调试构建
dotnet publish -c Release -r win-x64   # AOT 发布
```

产物：`BackgroudProcess.Manager/bin/Release/net10.0-windows7.0/win-x64/publish/bpm.exe`，把它放进 PATH 即可。

## 命令

```bash
bpm / bpm list                 # 列出配置与运行状态（默认命令）
bpm daemon                     # 前台运行守护进程（调试用，Ctrl+C 退出）
bpm daemon --detach            # 后台启动守护进程（推荐）
bpm daemon status              # 守护进程信息
bpm daemon stop                # 停止守护进程（会先停掉全部子进程）

bpm start|run   <名称|序号>     # 启动子进程
bpm stop        <名称|序号>     # 停止子进程
bpm restart|rs  <名称|序号>     # 重启子进程

bpm logs [名称|序号] [-n 100] [-f]   # 查看日志，-f 跟随输出（tail -f）
bpm add    <名称> <路径> [选项]
bpm remove <名称|序号>
bpm edit   <名称|序号> <键> <值>

bpm reload                     # 让守护进程立即重读配置
bpm config                     # 显示配置文件 / 日志目录 / 守护进程状态
bpm version
```

`<序号>` 是 `bpm list` 表格里从上往下的序号（从 1 开始），数字优先按序号解析，也可以直接写名称。

全局选项：`--config, -c <文件>`、`--quiet, -q`（后台模式只写日志）。

### add 选项

```bash
bpm add web "C:\apps\web\web.exe" --args "--port 8080" --cwd "C:\apps\web"
bpm add worker "C:\apps\worker\worker.exe" --no-auto --restart never --encoding gbk
```

| 选项 | 说明 |
| --- | --- |
| `--args, -a <参数>` | 传给子进程的参数 |
| `--cwd, -w <目录>` | 工作目录 |
| `--auto` / `--no-auto, -n` | 是否自动启动（默认 `--auto`） |
| `--restart, -r <always\|never>` | 退出后是否重试（默认 `always`） |
| `--delay, -d <秒>` | 首次拉起前等待的秒数（默认 `0`） |
| `--encoding, -e <编码>` | 日志解码编码 |
| `--log <文件>` | 自定义日志文件 |

### 状态说明

| 状态 | 含义 |
| --- | --- |
| 运行中 | 子进程存活 |
| 启动中 | 正在拉起 |
| 等待启动 | 处于 `delay` 延时中，尚未拉起 |
| 等待重启 | 已退出或启动失败，退避等待后重试 |
| 已失败 | 启动失败 / 异常退出且 `restart = never`，不再重试 |
| 已退出 | 正常退出且 `restart = never` |
| 已停止 | 从未启动，或被手动 `bpm stop` |
| 未守护 | 守护进程没在运行，只能看到配置 |

## 日志

- 子进程的 stdout / stderr 全部写入 `logs/<名称>.log`，同时记录 `[bpm] 启动 pid=…` / `[bpm] 进程退出 (code=…)` 这类生命周期事件。
- 超过 `log_max_mb` 自动轮转：`name.log` → `name.1.log` → `name.2.log` …，保留 `log_keep` 个。
- 守护进程自身的日志在 `logs/daemon.log`，带时间戳。
- 日志文件统一用 UTF-8 保存；子进程输出用 `encoding` 指定的编码解码（中文程序建议 `gbk`）。

## 开机自启

守护进程用「用户 + 会话」命名管道，所以推荐用**登录时触发**的计划任务：

```bat
schtasks /create /tn bpm-daemon ^
  /tr "\"C:\tools\bpm.exe\" daemon --quiet" ^
  /sc onlogon /f

schtasks /run    /tn bpm-daemon
schtasks /delete /tn bpm-daemon /f
```

`/sc onstart` 会在会话 0 里跑，和交互式会话的 CLI 不是同一个实例，除非改成 `Global\` 命名并要求管理员权限——本项目默认不做这种「真服务」模式。

## 设计取舍

- **子进程归属**：所有子进程被挂进一个 Job Object（`KILL_ON_JOB_CLOSE`）。守护进程正常退出会先停子进程；被强杀 / 崩溃时系统也会一并结束它们，不留孤儿。不想这样就把 `kill_children_on_exit` 设为 `false`（此时崩溃会留下孤儿进程）。
- **手动停止是粘性的**：`bpm stop` 之后守护进程不会自己把它拉起来，只有 `bpm start` / `bpm restart` 或重启守护进程才会恢复。改配置也不会把它重新拉起（避免「改了配置，之前停掉的进程又自己回来了」）。
- **配置热更新**：守护进程每个检查周期比对配置文件的时间戳，变了就重载。`path/args/cwd/encoding/log` 变化会重启对应子进程；`auto_start` 由 `false` 改为 `true` 会拉起未运行的条目；`auto_start` 改为 `false` 只是不再自动拉起，不会杀掉正在跑的进程。
- **单实例**：命名互斥体保证同一用户同一会话只有一个守护进程。
- **不做的事**：不做 CPU / 内存监控、不做崩溃上报、不做远程控制。守护进程只做「状态检查 + 重启 + 记日志」。
