---
name: ping-monitor
description: 在 Windows 上使用 PingMonitor 采样域名或 IP 的 ICMP 时延与丢包，按需保存 tracert 路由，按批次查询统计或删除用户指定的历史数据。
---

# 使用 PingMonitor

## 安装时配置

安装技能时完成以下检查并更新已安装的这份 SKILL.md。每次调用客户端时，将以下配置载入当前 PowerShell 会话。$client 为空时先完成安装检查，$database 为空时使用客户端的默认数据库。

~~~powershell
$client = ''
$database = ''
~~~

1. **查找 Release 客户端。** 优先检查用户提供的路径和已保存的路径，再通过 `Get-Command PingMonitor.exe -CommandType Application -All` 及用户的下载、桌面或已知解压目录查找。找到唯一且能确认是 PingMonitor Release 的客户端即可使用。找不到、来源不明确或有多个候选时，请用户提供或选择已解压的 `PingMonitor.exe` 完整路径。
2. **核对运行环境。** 确认当前 Windows 版本受 .NET 10 支持，候选客户端与系统架构匹配（x64 或 ARM64），且当前执行环境能启动 Windows 程序。Release 已内置 .NET 运行时和 SQLite。检查 `Get-Command tracert.exe -CommandType Application` 能否找到 Windows 自带的 `tracert.exe`。[Microsoft Learn 的 Windows 支持表](https://learn.microsoft.com/dotnet/core/install/windows#supported-versions)
3. **验证客户端和数据库目录。** 把候选绝对路径赋给 `$client`，再用 `& $client help | Out-Default` 检查退出码为 0 且输出包含 PingMonitor 用法。在预期使用的数据库目录中生成一个唯一的临时数据库路径。将同一路径通过 `--db` 传给 `monitor --target 127.0.0.1 --count 1` 和 `analyze --batch 1 --json`，确认退出码均为 0 且 `metrics.Successful` 为 1。自检后清理本次生成的临时数据库及其 SQLite 辅助文件。默认数据库目录是 EXE 所在目录。如果该目录或已有数据库不可写，告知用户并确认可写的 `--db` 路径，再用对应目录自检。
4. **保存验证通过的配置。** 把解析后的 EXE 绝对路径写入 $client。若已确认使用自定义数据库，把其绝对路径写入 $database。保留路径中的空格，路径内的单引号用两个单引号转义。缺少运行所需条件或自检失败时，向用户说明具体缺项或错误、受影响的功能及下一步。若仅缺少 tracert.exe，可完成 ping 环境验证，并告知用户 trace 暂不可用。客户端移动或更换后重新验证并更新这里的路径。

## 采样并分析

1. 确定目标、模式、次数和数据库路径。有限任务使用 --count，省略此参数会持续运行，直到终端 Ctrl+C 或 GUI 停止。自检可用 127.0.0.1。需要路由时选择 --mode trace，并为逐跳等待留出时间。
2. 记录监测输出的批次号。一个数据库中的批次号不会因删除而复用。共享数据库可能有其它监测进程，所以用本次输出的编号定位自己的数据。
3. 用 analyze --batch N --json 读取整个批次，或附加 --from 和 --to 限制时间。带时区的 ISO 8601 时间可跨机器复用。以下用法中的 123 应替换为实际批次号。

~~~powershell
$dbArgs = @()
if ($database) { $dbArgs = @('--db', $database) }
& $client monitor --target 127.0.0.1 --count 5 @dbArgs | Out-Default
& $client batches --json @dbArgs | ConvertFrom-Json
$result = & $client analyze --batch 123 --json @dbArgs | ConvertFrom-Json
$result.metrics
~~~

CLI 可在任务结束时自动导出文件。analyze 导出当前查询条件的结果，monitor 导出本次新建批次的数据，达到 --count 或 Ctrl+C 停止后生成文件。两个导出参数必须同时指定。PDF 为 A4 汇总报告，Markdown 会附带同目录同名 PNG 趋势图，CSV 包含逐条明细。

~~~powershell
& $client analyze --batch 123 --export pdf --export-path 'C:\Reports\ping-report.pdf' @dbArgs | Out-Default
& $client analyze --batch 123 --export markdown --export-path 'C:\Reports\ping-report.md' @dbArgs | Out-Default
& $client analyze --batch 123 --export csv --export-path 'C:\Reports\ping-details.csv' @dbArgs | Out-Default
& $client monitor --target 1.1.1.1 --count 20 --export csv --export-path 'C:\Reports\ping-batch.csv' @dbArgs | Out-Default
~~~

导出目录会在需要时创建。搭配 --json 查询时，JSON 写入标准输出，导出完成状态写入标准错误。

PowerShell 中用管道等待此图形子系统程序完成并读取输出。文本命令可用 Out-Default，JSON 可用 ConvertFrom-Json。使用进程 API 时，捕获 stdout、stderr 并等待进程退出。GUI 和 CLI 默认使用与 PingMonitor.exe 同目录的 monitor.db。安装时指定了自定义数据库，或本次任务指定了数据库时，采样、分析及管理命令均传入对应的 --db 路径。

## 解释与管理结果

- 报告批次号、目标、时间范围、样本数、丢包率及所需 RTT 指标。RTT 单位是毫秒，仅成功样本参与计算。指标为 null 表示缺少可用于计算的样本。TraceOutput 包含可选的逐跳文本。
- 使用 batches --json 核对数据库、批次号、目标和 IsRunning。仅在用户要求删除对应批次时执行 delete-batch --batch N；该命令会永久删除批次及全部样本。运行中的批次要先停止。
- 需要图表时，用同一 EXE 执行 gui，使用自定义数据库时传入 --db。在「历史分析」中可组合选择目标、批次、开始时间和结束时间，再点击「查询」。开始或结束时间均可清空，空值表示不限制该时间边界。日期时间通过选择器设置，查询期间界面会显示进度状态。
- 查询完成后，可在查询按钮右侧导出不含逐条记录的 A4 PDF 或 Markdown 汇总报告。Markdown 报告会引用同目录下的配套 PNG 趋势图。需要原始记录时导出 CSV，内容遵循当前查询筛选条件。
