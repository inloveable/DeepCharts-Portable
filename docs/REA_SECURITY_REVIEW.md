# DeepCharts-Portable 二进制安全审查（REA 7.1.0）

审查日期：2026-12-15
目标仓库：`C:\zhaoshanfinancehelper\DeepCharts-Portable`（fork `inloveable/DeepCharts-Portable`，master `497b9a0`）
工具：REA 7.1.0（Node 24.24.0）+ 本地 ILSpy 8.2（复核方法体用途）+ Authenticode 检查

## 结论

**不能证明这两个二进制与官方二进制一致；现有证据反而表明它们不是“未修改的官方原件”。**

- 仓库 README 第 31 行自己写的是 `Patched Deepchart trading platform`（`README.md:31`）。
- 官方安装包只能从 `my.deepcharts.com` 登录后下载，没有公开下载链接（[官方安装文档](https://www.deepcharts.com/helpcenter/article/installation-and-first-configuration)），本次没有官方同版本二进制可比对。
- 三个核心文件都没有 Authenticode 签名，无法用发布者签名建立任何完整性/来源信任。
- 仓库历史中，这三个文件从初始提交 `7355383` 到当前 HEAD 的 SHA-256 完全一致（没有被仓库后续替换），但这是“仓库内自洽”，不是“与官方一致”。

## 文件指纹

| 文件 | SHA-256 | 大小 | 版本 / MVID | 签名 |
|---|---|---|---|---|
| `app/Deepchart.Core.exe` | `712733346f37ad7f680faf50ce2033388e4017b1bf8105f8cc64c9373469776d` | 4,569,088 | file 14.4.3.0；assembly `Deepchart` 1.0.0.0；MVID `2c604c04-2d50-41cb-f98f-91c8f22f8f71` | 无 |
| `app/bridge/VolumetricaBridge.exe` | `c4c8b2ad1a664be90a64d03a3499a1d8357179f3f775922d987dd57e50142a3a` | 1,391,104 | file 7.5.2.0；assembly `VolumetricaBridge` 1.0.0.0；MVID `86fa1741-4fae-46ee-d253-3348059bc6d0` | 无 |
| `app/bridge/rapiplus.dll` | `ca024a97ed3e88fa85f696f10e8377bcaf82bb7a2b0ab0b2745fb74856308a90` | 1,260,544 | R | API.NET 12.1.0.0（x86 / PE32）；程序集 `rapiplus` | 无 |

历史哈希一致性：`7355383:app/Deepchart.Core.exe`、`1ad00ce` 与 HEAD 的 SHA-256 均为 `712733…776d`；Bridge 均为 `c4c8…2a3a`；rapiplus 均为 `ca02…8a90`。

## REA 审查结果

### 身份与结构（`inspect-managed-artifact` / `inspect-managed-members`）

- `Deepchart.Core.exe`：.NET Framework 4.8（CLI v4.0.30319），x86-64，PE32+，3 个 section；2,074 个 TypeDef、19,086 个 MethodDef、17,385 个 FieldDef、18,632 个 CustomAttribute、46 个 P/Invoke；Module.name = `Deepchart.exe`。Evidence：`ev_10e234c397313eb196c1595a0e620d0bb8ffd64bffffa109ad5a268095a2340f`、`ev_e8bbb1add3bf3f55d42b628b33b994e818f3c2e7746c867a7090e52957f2ee1c`。
- `VolumetricaBridge.exe`：.NET Framework 4.8，x86-64，PE32+，3 个 section；1,048 个 TypeDef、9,666 个 MethodDef、6,577 个 FieldDef、4,087 个 CustomAttribute、46 个 P/Invoke。Evidence：`ev_1f6f9b949aaec82dec91d7581b14089ea9d5e4914e2d35466073a129fdaa1a9a`、`ev_5cfb90c0bb1d46f2a7c9abd9380c759ac0af6fcabd97ff0341c7a29de211ca4f`。
- `rapiplus.dll`：x86（32-bit）PE32，.NET；assembly `rapiplus` 12.1.0.0。Evidence：`ev_8065fd9bfe1ab78e1b24a8c0f44fed5c12d27cb736546dd96a250e2124e0bf67`。

### 保护与加固（`inspect-binary-hardening` / `inspect-pe-*`）

- `dynamic_base`（ASLR）、`high_entropy_va`、`nx_compat` 开启；`guard_cf` 关闭；`force_integrity` 关闭。
- Authenticode 目录：不存在；Debug 目录：不存在；Strong Name：无。
- PE overlay：不存在；TLS / Load Config：不存在。
- 即：该二进制不可被签名验证，静态检查也没有“签名覆盖”这一层篡改证据。Evidence：`ev_464ead50f4d8bc4612fd675b2f591d3681e8cd2d47ced74b3266891e1d851185`、`ev_ea73a4391c18752647a9df4ee4fe5b4c9456c5eadd02863bdc62bb58c4054672`、`ev_f9ab9050e42bc1f0b40f024c3b1d817a9ecc5bf5138258ede92f047f9757c872`、`ev_2c96b4d2e072b31c2b2676b27f654717159b8169c6c19d725274987a2354223a`。

### 混淆

- Core 元数据里出现 `<Eazfuscator CI>.c` 命名空间；大量空命名空间类型和非可读标识符（1,829 个类型 namespace 为空，另有 91 个在 `-` 命名空间）。本审查中 ILSpy/REA 均观察到大量字符串在 IL 采集中为 0 个可读 `ldstr` 字面量（Bridge `user_strings.state=complete`、literals=0，说明字符串常量被 Eazfuscator 加密）。这使“逐行确认无后门”在静态上不可能完成。

### 原生边界（`inspect-managed-native-boundaries`）

- Core（46 个 P/Invoke）：`user32.dll`（窗口/键盘/显示器等 37 个）、`gdi32.dll`（3）、`kernel32.dll`（`GetModuleHandle`、`ProcessIdToSessionId`）、`ncrypt.dll`（`NCryptOpenStorageProvider`、`NCryptImportKey`、`NCryptEncrypt`、`NCryptFreeObject`）。
- Bridge（46 个）：与 Core 基本一致的 UI P/Invoke，加上 `VolRtDLL.dll`（`Connect/Disconnect/Initialize/Subscribe`）；同样有 `ncrypt.dll` 的 4 个调用。
- 没有被导入的原生进程创建/注册表/网络 API；这些能力若存在，是走 .NET 托管 API（见下）。
- Evidence：`ev_ba8794dfb08de34505b0a59ec491ba34b6769b9e6d5b1d17aa4d96e6c748a53b`、`ev_697f366137f43c4d473de97b80988fea4d1457f6ef07d30086b5b0f570dba57b`。

### 托管能力（`call_edges` 对完整成员证据的映射）

两者都存在下列可被调用的能力：

- `System.Diagnostics.Process` / `ProcessStartInfo`（`Start`、`GetProcessesByName` 等）：Core 8 个调用点、Bridge 5 个调用点。已核对 Core 的 `OnStartup` 里是单实例检查；主窗口里有从事件处理器调用 `Process.Start(string)`（典型用途是打开 URL/外部程序）；Bridge 的 5 个调用点位于通用工具/更新相关类型，未逐一判定用途。
- `Microsoft.Win32.Registry`（`CurrentUser` 读写；Bridge 另有 `LocalMachine` 读取）：11 个 Core 调用点 / 13 个 Bridge 调用点；典型为设置存储。
- 文件/目录读写（`File.ReadAllText/WriteAllText/Delete`、`Directory.CreateDirectory/GetFiles` 等）。
- 屏幕抓取：`System.Drawing.Graphics.CopyFromScreen`（Core 1 个调用点、Bridge 1 个调用点）——截屏能力，需结合调用点确认是否为截图功能。
- 网络：Bridge 里有 `TcpClient/Socket`、Fleck WebSocket、RestSharp；Core 有 RestSharp/websocket-sharp——与行情/桥接程序定位一致。
- 加密：`Rfc2898DeriveBytes`、BouncyCastle、`RNGCryptoServiceProvider`。
- 反射调用：`Assembly.GetExecutingAssembly`、`Assembly.GetManifestResourceStream`、`MethodBase.Invoke` 等（Eazfuscator 的字符串解密与通用对象持久化也会用到）。

**这些能力本身不等于恶意**（官方程序大概率也有同样的界面/设置/联网/截图能力）；但它们是审计时需要解释的“高能力面”，而且由于混淆，无法证明每个调用点都只被正常功能使用。

### 发布暴露审计（`audit-release-exposure app`）

- 全目录扫描可见性：70 个成员不可读、5 个文本成员可读、4 个镜像；`native.pdb_path` 为低危暴露：`BouncyCastle.Crypto.pdb`、`Flee.Net45.dll` 记录 `C:\Projects\Git\Flee\src\Flee.Net45\obj\Release\Flee.Net45.pdb`（BSL 第三方库自带，不是 DeepCharts 的问题）。
- 未发现随包携带的明文凭据标记命中。Evidence：`ev_1165e670b55eabb95e83d1214dcf5c4eb0ab8ca9d699eb527eee9a3c8050bffe`。

## 为什么不能下“和官方一致”的结论

1. 需要**同一版本**的官方原件（`Deepchart.Core.exe` file 14.4.3.0；`VolumetricaBridge.exe` 7.5.2.0；`rapiplus.dll` 12.1.0.0）才能做比对；官方下载在 my.deepcharts.com 登录门后，本次拿不到。
2. 即使版本号相同，构建也可能不同；REA 的 `compare-managed-members` 需要“基线文件 + 候选文件”。仅凭当前文件无法证明其与官方一致。
3. README 自述“Patched”，且仓库中没有官方来源/校验和；没有签名覆盖，无法用密码学手段校验。
4. 该分发包的**外围**（不是这两个 exe 本身）明确改变了系统行为：自签 CA 安装、hosts 重定向、443 TLS MITM、登录字段替换为 `AMPConnect`、假历史行情服务器、Defender 排除项。这些都不是官方安装器的行为，哪怕 exe 本身未被改动，整个运行环境的信任边界也已经改变。

## 若你提供官方原件，下一步可比对的命令

```powershell
# 同一版本官方 Core（例如从 my.deepcharts.com 下载的 DeepchartsInstaller.zip 解出）
Get-FileHash <official>\Deepchart.Core.exe -Algorithm SHA256
# 若等于 712733346f37ad7f680faf50ce2033388e4017b1bf8105f8cc64c9373469776d，
# 则与仓库文件逐字节一致；否则一定不同。

$env:PATH = 'C:\zhaoshanfinancehelper\.tools\node24\node-v24.24.0-win-x64;' + $env:PATH
npx -y rea-agents@latest compare-managed-members `
  <official>\Deepchart.Core.exe `
  C:\zhaoshanfinancehelper\DeepCharts-Portable\app\Deepchart.Core.exe --json
```

对 `VolumetricaBridge.exe`、`rapiplus.dll` 同理。若哈希不同，`compare-managed-members` 提供成员级差异；方法体级差异再用 REA 完整成员证据里的 CIL digest 或 ILSpy/dnlib 做逐方法 diff。

## 备注

- REA 输出目录：`C:\zhaoshanfinancehelper\analysis\rea\`（`core.*`、`bridge.*`、`rapi.*`、`app.release.json` 等）。
- 本次没有运行 `Deepchart.Core.exe` / `VolumetricaBridge.exe`，没有向任何交易网关发起网络连接。
