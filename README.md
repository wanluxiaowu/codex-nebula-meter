# Nebula Meter

**在 Windows 的 Codex 窗口旁，一眼查看 APINebula 余额和当前所选会话的费用。**

<img src="plugins/nebula-meter/assets/capsule.png" width="309" alt="浅色胶囊示例：余额与本次用量">

这是一个非官方 Codex 插件，包含一个本地技能和一款 C# / WPF 悬浮窗。插件负责打开面板、检查运行状态、管理启动联动；金额由本机窗口呈现，不注入或修改 Codex 客户端。**图片仅为模拟数据。**

| 你想做什么 | 操作 |
| --- | --- |
| 看账户余额 | 右键胶囊 → 方式二，在本机验证并保存系统访问令牌。也可选方式一手动校准。 |
| 看对话费用 | 左键展开，在下拉框固定会话。默认跟随最近写入日志的会话，不一定是前台标签页。 |
| 随 Codex 启动 | 右键勾选「随 Codex 启动」。最小化时一起隐藏，关闭 Codex 窗口后停止查账。 |
| 排查同步 | 分开查看账户、用量和账单状态。遇到限流等待指定时间；重复刷新不会提前请求。 |

## 安装：任选一种

需要 Windows 桌面环境、.NET Framework 4.8、已配置 APINebula 的本地 Codex。程序仅读取当前提供方为 `https://apinebula.cc` 或 `https://apinebula.cc/v1` 的配置，使用 `auth.json` 内的 `OPENAI_API_KEY`。仅用环境变量、其他域名或浏览器登录的配置不适用。

### A. 使用 Codex 插件

本地版请在解压后的仓库根目录运行 `codex plugin marketplace add .`，再执行下面后两条命令。仅在远程 v1.1.3 标签发布后，才可使用完整的 GitHub 安装命令：

```powershell
codex plugin marketplace add wanluxiaowu/codex-nebula-meter --ref v1.1.3
codex plugin add nebula-meter@nebula-tools
codex plugin list
```

源码包为 `codex-nebula-meter-1.1.3.zip`，解压到固定位置。在含 `.agents` 与 `plugins` 的目录中将第一条命令换为 `codex plugin marketplace add .`。若 Git 无法访问私有仓库，优先采用此方式。

在新会话中说「打开星云余额悬浮窗」「检查 Nebula Meter 的运行状态」或「让余额悬浮窗随 Codex 启动」。安装本身不启动进程、不改启动项。首次打开时脚本在本机从源码编译并运行离线测试。需允许本地 PowerShell 脚本和桌面进程运行。

### B. 仅使用 Windows 便携版

使用随附的 `NebulaMeter-Windows-1.1.3.zip`，解压到固定位置，双击 `NebulaMeter.exe`。无需插件或管理员权限。可用 `Get-FileHash .\NebulaMeter-Windows-1.1.3.zip` 对照 `SHA256SUMS.txt`。程序未做发布者签名。

**已有独立版？** 两种方式共用本地偏好与单实例锁。检测到 `OtherInstallation` 表示启动快捷方式由另一位置的版本管理。可继续使用原面板；需要迁移时，先在原面板取消联动并退出，再用插件打开并重新勾选。不要同时部署两份启动项。

## 如何读数

<img src="plugins/nebula-meter/assets/detail.png" width="350" alt="深色详情示例：固定会话、Token 与账单匹配情况">

- **账户余额**：账户授权约 60 秒更新；手动校准按同一 Key 的用量变化估算，无法感知充值、退款或其他 Key 消费。令牌限额不是账户余额。
- **本次**：约 2 秒检查本地用量事件，启动时同步一次账单，之后有消费信号时通常每 5 分钟核对一次，空闲暂停，按模型、时间和 Token 数据做一对一匹配。没有共同请求 ID，可能漏配或误配，非平台正式对话级结算。
- **`≈`** 表示含估算，**部分** 表示未能为所有记录计价，**旧** 表示上次同步值。定价与换算参数见 [Meter.cs](plugins/nebula-meter/source/Meter.cs) 和 [Nebula.cs](plugins/nebula-meter/source/Nebula.cs)。以平台账单为准。

完整操作、计费边界和令牌设置见 [使用说明](plugins/nebula-meter/GUIDE.md)。

## v1.1.3 按需同步

出现「账单同步冷却中」时，倒计时结束后自动重试，无需反复点刷新。限流后会暂时延长查账间隔，余额查询和本地估算各自独立。重启需要先在线核实账单所属账户，冷却期内可能暂时显示旧余额。

统一保存到 `%USERPROFILE%\.codex\nebula-meter`。首次启动合并旧偏好、加密授权和限流状态，不删除原文件。加密缓存按 Key 独立保留最近约 50,000 笔已收到的账单；不能补回平台不再返回且未缓存的记录。断网时显示上次成功同步值和时间，恢复后自动刷新。

## 数据边界

本地读取 Codex 配置、会话索引和会话文件中的计量事件。只向 `apinebula.cc` 请求用量、账单和可选账户信息，不把聊天内容发送到平台。账户授权通过 Windows 当前用户 DPAPI 保护；同一用户下的程序仍可能访问。系统访问令牌可能具有额外权限，不愿授权可手动校准。不要在对话、Git、Issue 或截图中提供任何凭据。

## 构建与验证

在仓库根目录运行以下命令。构建脚本会先运行离线测试，再使用系统 .NET Framework 编译器生成程序。无需真实 API 访问或外部 NuGet 包。

```powershell
.\plugins\nebula-meter\source\build.ps1 -OutputPath "$PWD\NebulaMeter.exe"
.\plugins\nebula-meter\skills\nebula-meter\scripts\meter.ps1 -Action Status
```

脚本还支持 `Open`、`Build`、`EnableLink`、`DisableLink`。`Build` 的输出路径为 `%LOCALAPPDATA%\NebulaMeter\app\1.1.3`，与上面手动指定的构建路径不同。`Status` 仅检查进程锁、可执行文件和快捷方式，不查询余额。

## 卸载

先在浮窗设置取消联动，退出面板，等待约 2 秒。插件安装用户再执行：

```powershell
codex plugin remove nebula-meter@nebula-tools
codex plugin marketplace remove nebula-tools
```

卸载插件不会删除独立程序和本机偏好。确认不再使用任何版本后，按使用说明清理新旧数据目录，并在平台撤销可选系统访问令牌。
