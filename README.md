# PingMonitor

PingMonitor 是一个轻量 Windows 桌面网络监测工具，也提供可脚本调用的 CLI。应用基于 .NET 10 WPF、MahApps.Metro、系统 ICMP API 和 SQLite，GUI 与 CLI 发布为同一个单文件客户端。

## 功能

- 持续探测域名或 IP，选择普通 ping 或每次探测附带 Windows tracert。
- 实时页在本窗口首次开始监测后显示该批次最近 100 次采样和时延曲线，丢包会单独标记。停止后保留显示，下一次开始时切换到新批次。
- 实时和历史趋势图按实际数据范围绘制比例坐标，显示时延纵轴刻度和按采样时间定位的横轴刻度，丢包点仍单独标记。
- 实时监测目标支持手动输入，也会从数据库中的历史批次去重生成下拉选项。点击「开始」后目标立即进入历史列表。
- 监测期间关闭窗口会要求确认。选择「否」继续采样，选择「是」结束当前批次并退出。
- 用 MahApps.Metro 日期时间选择器选取历史查询边界，不能手动输入，开始和结束时间都可清空以取消该边界。结束时间包含所选的整秒。历史分析支持批次和目标多选，未选择时表示全部，多个目标会在同一图表中以不同颜色分别绘制。
- 统计样本数、成功数与成功率、丢包数与丢包率、最小值、最大值、平均值、中位数、P95、P99、标准差、平均相邻时延差、最长连续丢包和观测跨度。时延统计仅使用成功样本，丢包率使用全部样本。
- 多个客户端可同时运行。每次点击「开始」或执行 monitor 都创建新批次。历史分析可查看整批、叠加时间与目标筛选，或删除所选批次及其样本。
- 每次进入历史分析都会刷新批次和目标选项，同时保留仍然有效的已选项。筛选条件分成批次与目标、时间与快速范围、查询与导出三行。汇总表通过目标页签分别展示每个目标和全部目标的指标。
- 历史分析提供最近 1 分钟、5 分钟、1 小时、6 小时、7 天和今天快捷筛选。「今天」查询本地午夜至当前时间。明细支持单输入框过滤，条件以空格分隔并按 AND 组合，可用 target:域名、batch:12、status:丢包、latency:>100、latency:lost、time:2026-12-21、address:1.2.3.4 和 error:timeout。未加字段前缀的词会在整条记录中查找。按回车或点击筛选应用，CSV 导出使用当前已应用的明细过滤结果。查询期间会显示进度覆盖层，数据库读取与统计在后台执行，图表会抽样限制绘制点数。
- 历史分析结果可导出为 A4 PDF 汇总报告、Markdown 汇总报告及配套 PNG 图表，或导出筛选后的全部记录为 UTF-8 CSV。汇总报告包含查询条件、统计指标和趋势图，不包含逐条样本。
- CLI 支持人类可读汇总、明细和 JSON 输出。

## 环境

- Windows 10 或更新版本
- 构建需要 .NET 10 SDK。发布版包含运行时。
- ping 使用 Windows ICMP API。trace 使用 Windows 系统自带 tracert.exe

## 构建和启动

~~~powershell
.\build.ps1
# Windows ARM64
.\build.ps1 -Runtime win-arm64
~~~

脚本发布到 dist/<架构>/PingMonitor.exe。双击该文件或以 gui 参数启动桌面界面，同一个文件也接受下述 CLI 命令。使用 gui --db 文件可从窗口打开指定数据库。

项目版本由 Git tag 推导。发布构建需要完整 Git 历史和 tag，版本 tag 使用 v 前缀，例如 v1.0.0。MinVer 会据此设置程序集版本信息。

## GitHub Release

推送符合 vMAJOR.MINOR.PATCH 格式的 tag 会自动运行 .github/workflows/release.yml，发布 win-x64 和 win-arm64 单文件客户端、SHA-256 校验文件及 Release 描述。项目首个版本号为 1.0.0，发布命令如下：

~~~powershell
git tag v1.0.0
git push origin v1.0.0
~~~

Release 描述模板位于 release-notes.md。后续版本使用新的语义版本号 tag，例如 v1.0.1。

## CLI

~~~powershell
$client = '.\dist\win-x64\PingMonitor.exe'
& $client help | Out-Default

# 每秒 ping 一次，按 Ctrl+C 停止
& $client monitor --target 1.1.1.1 --interval 1 --timeout 1000 | Out-Default

# 运行有限次数，记录输出的批次号
& $client monitor --target 127.0.0.1 --mode trace --count 5 --db .\local.db | Out-Default
& $client batches --json --db .\local.db | ConvertFrom-Json

# 查询最近一小时，或通过实际批次号查询整批
& $client analyze | Out-Default
& $client analyze --batch 1 --json --db .\local.db | ConvertFrom-Json

# 查询指定时间和目标，使用 --details 查看逐条记录
& $client analyze --from '2026-12-17T08:00:00+08:00' --to '2026-12-17T09:00:00+08:00' --target 1.1.1.1 --details | Out-Default

# 查询结束后导出。Markdown 会在同目录生成配套 PNG 趋势图
& $client analyze --batch 1 --export pdf --export-path 'C:\Reports\ping-report.pdf' --db .\local.db | Out-Default
& $client analyze --from '2026-12-17T08:00:00+08:00' --export markdown --export-path 'C:\Reports\ping-report.md' --db .\local.db | Out-Default
& $client analyze --batch 1 --export csv --export-path 'C:\Reports\ping-details.csv' --db .\local.db | Out-Default

# monitor 达到次数或按 Ctrl+C 结束后导出本次批次
& $client monitor --target 1.1.1.1 --count 20 --export csv --export-path 'C:\Reports\ping-batch.csv' --db .\local.db | Out-Default

# 永久删除指定批次及其全部样本
& $client delete-batch --batch 1 --db .\local.db | Out-Default
~~~

PowerShell 中使用管道可等待 CLI 完成并获取输出。GUI 和 CLI 默认使用与 PingMonitor.exe 同目录的 monitor.db。可通过 --db 打开指定数据库，包括旧版的 %LOCALAPPDATA%\PingMonitor\monitor.db。采样以 UTC 写入，界面按本地时间显示。

monitor 和 analyze 支持 --export pdf|markdown|csv --export-path 文件路径。两个参数需要同时提供，输出目录不存在时会自动创建。PDF 为 A4 汇总报告，Markdown 为汇总报告并附同名 PNG 趋势图，均不含逐条样本。CSV 导出所选记录明细。analyze 导出当前查询条件的数据，monitor 在本次采样自然结束或 Ctrl+C 停止后导出刚创建的批次。使用 --json 时，JSON 保持在标准输出，导出完成消息写入标准错误。

批次号在同一个数据库内递增，删除后保留编号上限。旧数据库自动沿用各会话的原编号和样本。运行中的批次需先停止再删除。历史分析中的批次、目标、开始时间和结束时间都是可组合的查询条件。任意时间边界可留空，批次选「全部批次」时不限制批次。

## 统计定义

- 丢包率为失败样本数除以总样本数。没有样本时显示 0%。
- Min、Max、AVG、Median、P95 和 P99 对成功且有时延的样本计算。分位数使用线性插值。
- 抖动是相邻成功样本 RTT 绝对差的平均值，丢包会被跳过。
- 标准差是成功样本 RTT 的总体标准差。最长连续丢包按样本顺序统计失败样本连续段。
- 观测跨度为所选样本首尾时间差。一个样本的跨度为零。
- 每条样本保留时间、成功状态、RTT、解析 IP、错误信息和可选 traceroute 输出。

## 目录结构

~~~text
PingMonitor.csproj
Program.cs                    GUI 和 CLI 入口分发
App.xaml(.cs)                 WPF 应用启动
MainWindow.xaml(.cs)          实时监测和历史分析界面
Models/MonitorModels.cs       批次、样本及摘要模型
Data/                         SQLite 数据访问与默认路径
Services/                     探测、统计、图表及监测循环
Cli/                          CLI 参数处理和控制台接入
build.ps1                     发布单文件客户端
.github/workflows/release.yml tag 触发的构建与 GitHub Release 发布
release-notes.md              自动生成的 Release 描述模板
README.md
SKILL.md
~~~

## 开发说明

应用不实现自己的 ICMP 协议或图表引擎，分别使用 .NET Ping API 和 WPF 图元。PDF 报告使用 PDFsharp/MigraDoc，Markdown 和 CSV 使用 .NET 文件 API。trace 直接调用 Windows tracert.exe 并将输出保存在对应采样记录。SQLite 由 Microsoft.Data.Sqlite 提供。网络是否响应取决于目标主机及路径上的防火墙策略。
