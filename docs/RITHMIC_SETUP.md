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

**重要（2026-12-15 实测）：** 仓库里预编译的 `app\BridgeWrapper.exe` 不能用于 Rithmic 模式。它虽然和 `launcher\BridgeWrapper.cs` 同名，但二进制里是旧版 DeepCharts Launcher 的逻辑，会启动 `bridge_mitm_proxy.py`（443）和 `vol_hist_server.py`（12010），还会另起一个 `Deepchart.Core.exe`。Rithmic 启动脚本现在绕过它，直接启动 `app\bridge\VolumetricaBridge.exe`；`-Stop` 也会按命令行清理这两个 Python 代理进程。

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
cd C:\path\to\DeepCharts-Portable
powershell -ExecutionPolicy Bypass -File .\scripts\start-deepcharts-rithmic.ps1

# 先看它将会做什么：
powershell -ExecutionPolicy Bypass -File .\scripts\start-deepcharts-rithmic.ps1 -DryRun

# 停止：
powershell -ExecutionPolicy Bypass -File .\scripts\start-deepcharts-rithmic.ps1 -Stop

# 如果之前跑过 CQG 安装器，可选：清掉 hosts 里的 4 条 CQG 重定向（需要管理员）
powershell -ExecutionPolicy Bypass -File .\scripts\start-deepcharts-rithmic.ps1 -RestoreCqgHosts
```

脚本直接启动 `app\bridge\VolumetricaBridge.exe` 和 `app\Deepchart.Core.exe`，**不启动** `BridgeWrapper.exe`。旧脚本把 Python CQG 代理拉起来就是因为它调用了这个打错包的 wrapper；修复后启动时不会出现 443/12010 的 Python 监听。

### 2. 准备 Rithmic 账号

- 用**Rithmic 用户名/密码**，不是 prop firm 后台登录名。
- 先在 RTrader Pro（或 `https://signup.rithmic.com/apps.html`）用同一套凭据登录，选对 **System**（Rithmic Test / Rithmic Paper Trading / 你的 prop firm），把弹出的风险披露/数据使用/路由协议全部 Accept。Rithmic 侧未签协议时会返回 “not authorized”，与密码是否正确无关。
- Rithmic Test（Orangeburg）账号一般由 Rithmic / API 提供方开通；Paper Trading 账号则是模拟盘。

### 3. 在 DeepChart 里添加连接

1. 顶栏 **Feed → Feed Settings → Add Connection**（没有单独的 Connections 菜单）。
2. **Feed Source**：`Rithmic`（新版本还提供 `Rithmic RAPI`，本仓库的二进制是合并式 Gateway 枚举，两者都走 `rapiplus`）。
3. **Username / Password**：Rithmic 凭据。
4. **Gateway**：下拉里把 Server+Gateway 合并成了一个枚举，按账号选：
   - 测试账号：`Rithmic Test Orangeburg`（代码枚举值 `RithmicTestOrangeburg` = 2000）
   - 模拟盘：`Rithmic Paper Trading Chicago`（或 Frankfurt/Singapore 等就近）
   - 自营账户：对应 prop firm 名字那一项（ApexChicago、TopstepTraderChicago 等）
5. **Login Info**：`Add backup hist. data`（`UseVolServer`）建议**取消勾选**，避免走 DeepCharts 备份历史接口；`Include Commissions` 按需。
6. **Advanced**：`Use RTrader Pro` 保持关闭（直连 RAPI）。如果账号被要求经 RTrader Pro 插件登录，再安装 RTrader Pro 后打开它，或改用 `Rithmic` 协议项。
7. 点 **Save**（保存会关闭 Feed Settings）。再打开顶栏 **Feed** 下拉菜单，**单击刚保存的连接名**开始连接；窗口里没有单独的 Connect 按钮。
8. 连接成功后 **Options → Symbol Manage**，把交易所（CME/CBOT/NYMEX/COMEX）的 Data Feed 指向该 Rithmic 连接，再开价格图。

### 4. 验证

- 看顶栏 Feed 连接名的状态点，**并以最新 `%APPDATA%\Volumetrica\rithLog*.log` 为准**：成功时应出现登录成功/合约账户枚举，而不是 `LoginFailed`。
- 若日志出现 `Market Data Connection Login Failed ... |LoginFailed|MarketData|13`，说明 TCP 已连到 Rithmic，登录请求被服务端认证/授权拒绝；这不是本地代理卡住。先核对凭据、账号所属 prop firm 的 System/Gateway，并确认已在 RTrader Pro 接受协议。
- Symbol Manage 里对应交易所显示为已连接，再打开 ES/NQ 价格图看实时与历史 K 线。

## 排障

| 现象 | 排查 |
|---|---|
| Connecting 卡住/失败 | 看 `%APPDATA%\Volumetrica\rithLog*.log` 的最新返回。出现 `LoginFailed` 时先核对凭据，并在 RTrader Pro 用同一账号+同一个 System/Gateway 登录确认能过协议页；再回 DeepChart 试 |
| 能登录、没行情 | 检查 Gateway/Server 是否与账号所属系统一致；Symbol Manager 是否绑定到该 Rithmic 连接 |
| 有实时价、没历史 K 线 | 关闭 `UseVolServer`（备份历史数据），或 `-RestoreCqgHosts` 清 hosts 后重启 |
| Rithmic 协议页未签 | 在 RTrader Pro 里 Accept；Rithmic 侧返回 not authorized |
| 多平台同时登录失败 | Rithmic 允许多平台的场景通常是 RTrader Pro 插件共享登录；直连 RAPI 时先退出其它占用登录的客户端再试 |

## 单元测试

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\test-rithmic-mode.ps1
```

40 条断言（无 Pester、无管理员、无网络、不启动进程）：脚本文法解析、CQG hosts 域名的精确匹配/误匹配、hosts 清理只删 4 条 CQG 重定向、CQG Python 代理命令行识别、静态检查确认 Rithmic 模式不启动旧 `BridgeWrapper`、MITM/假历史服务、防火墙或证书，`-DryRun` 子进程退出码与输出、README/文档存在性。CI 在 `.github/workflows/test-rithmic-mode.yml`。

## 已验证 / 未验证边界

- 已验证：二进制元数据/字符串确认 `Rithmic` feed、`RithmicParamInfo`、RAPI 引用、`rapiplus.dll`、`RithmicTestOrangeburg` 与 `RithmicPaperTrading*` 枚举都在包内；脚本已做 `-DryRun` 路径检查与 PowerShell 语法解析。
- 已验证（本机真实账号，2026-12-15）：Gateway 2000 下 Rithmic RAPI 日志出现 `Market Data Connection Opened`，随后服务器返回 `Market Data Connection Login Failed ... |LoginFailed|MarketData|13`；之前试过的 100/200/107/206 同样失败。尚未成功登录，也没有真实行情。
- 未验证：成功登录及后续行情。现有证据是 Rithmic 服务端拒绝认证/授权，需要正确的 Rithmic 凭据、账号所属 prop firm 的 Gateway，以及在 RTrader Pro 中签完协议。
- 潜在阻断点（需要实测才能排除）：Rithmic 服务器可能按 `AppName/AppVersion` 做应用授权；桥二进制里的 AppName 由字符串加密常量给出，如果 Rithmic 侧拒绝该 App 身份，需要换用 `Use RTrader Pro` 插件路径或 Rithmic 新协议（二进制里 `rapiplus` 同时含旧 RAPI 与新 RAPI 的入口）。
