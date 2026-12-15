# DeepCharts Portable — Rithmic 测试账号接入

## 结论（基于二进制证据）

这套仓库**原生就带 Rithmic 能力**，不需要写协议转换器。证据：

| 证据 | 位置 |
|---|---|
| `FeedEnum.Rithmic = 6` / `Feed.Rithmic` | `app/Deepchart.Core.exe`、`app/bridge/VolumetricaBridge.exe` 的 .NET 元数据 |
| `Volumetrica.Connection.BrokerParams.RithmicParamInfo`，字段 `Username` / `Password` / `Gateway` / `IncludeCommissions` / `UseRTraderPro` | `app/Deepchart.Core.exe` |
| `RithmicServerGatewayEnum` 含 `RithmicPaperTrading*`（200–212）和 `RithmicTestOrangeburg`（2000） | Core 与 Bridge 都包含 |
| Rithmic RAPI 托管类型（`com.omnesys.rapi.REngine`、`REngineParams`、`RCallbacks` 等 60+ 个 TypeRef） | `app/bridge/VolumetricaBridge.exe` 引用 `rapiplus` 程序集 |
| 原生 `rapiplus.dll`（Rithmic RAPI+，`RithmicLoginOk / RithmicLoginNotOk`、`rithmic.com`） | `app/bridge/rapiplus.dll`（1.26 MB） |
| `userdata/Settings/general_settings.xml` 中 `SelectedFeed` 含 `Rithmic` | 该文件 |

所以 443 的 CQG MITM、假历史服务器、hosts 重定向**都不是 Rithmic 路径的一部分**。Rithmic 连接由 `VolumetricaBridge.exe` 里的 RAPI 客户端直连 Rithmic 网关。

## 为什么不直接用原来的 CQG 启动器

原启动器（`Deepchart.exe` / `scripts/start-deepcharts.ps1`）会：

- 改 hosts 把 4 个 CQG/DeepCharts 历史域名指到 127.0.0.1；
- 在 443 / 12010 起 MITM 代理与假历史服务；
- 装自签 CA。

这些对 Rithmic 登录本身不冲突（Rithmic 不解析这些域名），但有一个坑：`RithmicParamInfo` 继承自 `BaseParamInfo`，默认 **`UseVolServer = true`**（界面里是 “Add backup hist. data”）。一旦 hosts 里还留着 `depth-it.historical.deepcharts.com -> 127.0.0.1`，而本机又没有假历史服务在跑，Rithmic 连接的“备份历史数据”请求就会去 127.0.0.1 并超时，表现就是“能登录但图表/回填不工作”。这就是社区里 “rithmic data feed not connecting” 的典型成因之一。

## 接入步骤

### 1. 启动 Rithmic 模式（不起 MITM、不改 hosts）

```powershell
# 普通 PowerShell 即可；不需要管理员
cd C:\zhaoshanfinancehelper\DeepCharts-Portable
powershell -ExecutionPolicy Bypass -File .\scripts\start-deepcharts-rithmic.ps1

# 先看它将会做什么：
powershell -ExecutionPolicy Bypass -File .\scripts\start-deepcharts-rithmic.ps1 -DryRun

# 停止：
powershell -ExecutionPolicy Bypass -File .\scripts\start-deepcharts-rithmic.ps1 -Stop

# 如果之前跑过 CQG 安装器，可选：清掉 hosts 里的 4 条 CQG 重定向（需要管理员）
powershell -ExecutionPolicy Bypass -File .\scripts\start-deepcharts-rithmic.ps1 -RestoreCqgHosts
```

脚本只启动 `BridgeWrapper.exe --wait`（没有则 `VolumetricaBridge.exe`）和 `app\Deepchart.Core.exe`。

### 2. 准备 Rithmic 账号

- 用**Rithmic 用户名/密码**，不是 prop firm 后台登录名。
- 先在 RTrader Pro（或 `https://signup.rithmic.com/apps.html`）用同一套凭据登录，选对 **System**（Rithmic Test / Rithmic Paper Trading / 你的 prop firm），把弹出的风险披露/数据使用/路由协议全部 Accept。Rithmic 侧未签协议时会返回 “not authorized”，与密码是否正确无关。
- Rithmic Test（Orangeburg）账号一般由 Rithmic / API 提供方开通；Paper Trading 账号则是模拟盘。

### 3. 在 DeepChart 里添加连接

1. 顶部菜单 **Connections → Add Connection**。
2. **Feed Source**：`Rithmic`（新版本还提供 `Rithmic RAPI`，本仓库的二进制是合并式 Gateway 枚举，两者都走 `rapiplus`）。
3. **Username / Password**：Rithmic 凭据。
4. **Gateway**：下拉里把 Server+Gateway 合并成了一个枚举，按账号选：
   - 测试账号：`Rithmic Test Orangeburg`（代码枚举值 `RithmicTestOrangeburg` = 2000）
   - 模拟盘：`Rithmic Paper Trading Chicago`（或 Frankfurt/Singapore 等就近）
   - 自营账户：对应 prop firm 名字那一项（ApexChicago、TopstepTraderChicago 等）
5. **Login Info**：`Add backup hist. data`（`UseVolServer`）建议**取消勾选**，避免走 DeepCharts 备份历史接口；`Include Commissions` 按需。
6. **Advanced**：`Use RTrader Pro` 保持关闭（直连 RAPI）。如果账号被要求经 RTrader Pro 插件登录，再安装 RTrader Pro 后打开它，或改用 `Rithmic` 协议项。
7. 保存后点 **Connect**。
8. 连接成功后 **Options → Symbol Manager**，把交易所（CME/CBOT/NYMEX/COMEX）的 Data Feed 指向该 Rithmic 连接，再开价格图。

### 4. 验证

- Connections 面板状态从 Connecting → Connected；Connection log 里应有 Rithmic 登录成功、合约/账户枚举。
- Symbol Manager 里对应交易所显示为已连接。
- 打开 ES/NQ 价格图能看到实时逐笔与历史 K 线。

## 排障

| 现象 | 排查 |
|---|---|
| Connecting 卡住/失败 | 先在 RTrader Pro 里用同一账号+同一个 System/Gateway 登录，确认能过协议页；再回 DeepChart 试 |
| 能登录、没行情 | 检查 Gateway/Server 是否与账号所属系统一致；Symbol Manager 是否绑定到该 Rithmic 连接 |
| 有实时价、没历史 K 线 | 关闭 `UseVolServer`（备份历史数据），或 `-RestoreCqgHosts` 清 hosts 后重启 |
| Rithmic 协议页未签 | 在 RTrader Pro 里 Accept；Rithmic 侧返回 not authorized |
| 多平台同时登录失败 | Rithmic 允许多平台的场景通常是 RTrader Pro 插件共享登录；直连 RAPI 时先退出其它占用登录的客户端再试 |

## 单元测试

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\test-rithmic-mode.ps1
```

32 条断言（无 Pester、无管理员、无网络、不启动进程）：脚本文法解析、CQG hosts 域名的精确匹配/误匹配、hosts 清理只删 4 条 CQG 重定向、静态检查确认 Rithmic 模式不启动 MITM/假历史服务/防火墙/证书、`-DryRun` 子进程退出码与输出、README/文档存在性。CI 在 `.github/workflows/test-rithmic-mode.yml`。

## 已验证 / 未验证边界

- 已验证：二进制元数据/字符串确认 `Rithmic` feed、`RithmicParamInfo`、RAPI 引用、`rapiplus.dll`、`RithmicTestOrangeburg` 与 `RithmicPaperTrading*` 枚举都在包内；脚本已做 `-DryRun` 路径检查与 PowerShell 语法解析。
- 未验证：用真实 Rithmic 测试账号完成端到端登录。原因：本机没有测试凭据，且不在这台机器上发起对 Rithmic 的网络连通性/登录测试。需要你在有凭据的环境执行上面的第 1–3 步，把 Connection log 贴出来即可继续定位。
- 潜在阻断点（需要实测才能排除）：Rithmic 服务器可能按 `AppName/AppVersion` 做应用授权；桥二进制里的 AppName 由字符串加密常量给出，如果 Rithmic 侧拒绝该 App 身份，需要换用 `Use RTrader Pro` 插件路径或 Rithmic 新协议（二进制里 `rapiplus` 同时含旧 RAPI 与新 RAPI 的入口）。
