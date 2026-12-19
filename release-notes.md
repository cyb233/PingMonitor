# PingMonitor {{VERSION}}

PingMonitor 是一个 Windows 网络持续监测客户端，提供图形界面和命令行操作。GUI 与 CLI 包含在同一个独立可执行文件中。

## 功能

- 持续 ping 或 trace 域名和 IP，并将每次结果保存到 SQLite。
- 实时显示当前批次最近 100 次探测和时延趋势。
- 按批次、目标和时间范围查询历史记录，查看丢包率、平均值、P95、P99、最大值等统计指标。
- 将汇总报告导出为 A4 PDF 或 Markdown，将明细导出为 CSV。
- 支持 CLI 自动采样、历史分析、批次管理和结束时导出。

## 下载

选择与 Windows 设备架构匹配的文件。

- `PingMonitor-{{VERSION}}-win-x64.exe` 适用于 Intel 和 AMD 64 位 Windows。
- `PingMonitor-{{VERSION}}-win-arm64.exe` 适用于 ARM64 Windows。

Release 客户端包含 .NET 运行时。将文件放在有写入权限的目录后即可运行。SQLite 数据库默认保存在客户端同目录。trace 模式使用 Windows 自带的 `tracert.exe`。

## 校验

下载 `SHA256SUMS.txt` 并运行 PowerShell 命令核对文件哈希。

```powershell
Get-FileHash .\PingMonitor-{{VERSION}}-win-x64.exe -Algorithm SHA256
```

