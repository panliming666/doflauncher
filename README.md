# DOF Launcher · 阿拉德

面向现有 **100CN C# 接入方式**的独立 Windows 登录器。保留配套 DnfBridge 和证书校验，重新设计界面，并增加客户端在线更新与发布工具。后续 Rust 服务端对齐相同接入契约后，继续沿用这一接入方式。

![登录器界面](docs/preview.png)

## v0.2.0 独立运行目录

登录器自身完成 TLS 账号认证、会话和本机连接转发，再调用用户已有配套 DnfBridge 启动 DNF.exe。不会运行旧 100CN启动器、自动合并 MOD、应用内置修复、启动本地游戏服务或改写 Script.pvf。旧安装目录里的旧宿主不会被删除或调用。仅保留桥接组件与运行库；现有在线更新模块默认关闭（未配置清单）。服务端仍可设置自己的资源版本策略。

## 登录器和客户端分开安装

登录器可以放在其他目录或磁盘。打开设置选择游戏的 `客户端\DNF.exe`。游戏原有的 `客户端` 子目录名称仍需保留。正常登录仍会更新连接配置、锁及运行日志，登录器不会将通信组件或运行库复制到游戏目录。

- 推荐将已有配套的 `单机通信`、`运行库` 放在 `DOFLauncher.exe` 旁的 `Runtime` 目录中。之前的便携包可保留原来的 `服务端\单机通信` 和 `服务端\运行库`，仅更新 EXE。
- 查找顺序为登录器旁的 `单机通信`、`Runtime\单机通信`、`服务端\单机通信`，最后兼容游戏发行目录的 `服务端\单机通信`。发现不完整的桥接组件会报告缺失文件，避免拼装不同版本。
- 启动时根据本次游戏进程的日志显示图包、脚本、音效、频道和游戏连接的进度。日志不可读时可直接看游戏窗口。游戏端口接通不代表已经进城。
- 离线检查可运行 `DOFLauncher.exe --check-remote-client "D:\Games\100CN"`。将参数换成 `--check-bridge` 可实际启动并检查本机桥接组件，检查完毕即退出，不登录、不启动游戏。结果写入标准输出。
- GitHub 通用包只含登录器、示例配置和说明。桥接组件、游戏及玩家设置不上传。可随时退出新版后使用旧登录器，原客户端无需搬迁。

使用 `scripts/package-portable.ps1` 将已构建的自包含玩家 EXE、维护者提供的公开服务器设置、已验证版本的 Windows 接入组件 ZIP 合并；脚本校验接入包摘要，只提取单机通信与运行库两个接入目录，不复制本机路径、账号、密码、私钥或客户端资源。包内原始游戏文件仍由用户自行准备。自动更新的签名与文件摘要校验、TLS证书校验仍沿用原机制。自 v0.1.4 起，启动时不再以发行包预置的PVF摘要拒绝客户端；将当前 Script.pvf 的真实摘要提交给原启动宿主，由服务器决定是否兼容；v0.1.5 不再启动原宿主。
## 玩家使用（通用包）

1. 从项目发行版或维护者处取得 Windows x64 测试包，将玩家包解压到独立的可写目录，保留已有的配套依赖。
2. 启动`DOFLauncher.exe`，在设置中选择客户端目录并填写服务器IP。配套连接信息由维护者在发行包中预置，玩家不需要导入文件。原100CN启动组件需要管理员权限，启动时会出现Windows授权提示。
3. 登录器自动检查更新。有更新时点击“更新客户端”，下载和安装完成后按钮变为“开始游戏”；输入账号、密码后启动。
4. 文件损坏时点击左侧“修复”，执行完整校验。正常启动使用文件大小、修改时间和已校验摘要缓存，避免每次重新读取几十GB资源。

### 设置在哪里

点击左侧“设置”，选择客户端目录，填写服务器IP或域名即可；端口和连接身份由发行包预置，不需要玩家导入连接文件。选择整包中的“客户端”子目录时会自动识别根目录，已有配套连接资料也会自动读取。

“高级设置”中仍保留更新配置，默认折叠；暂时不使用自动更新时保持留空即可。本次不部署下载站点，文件存放和带宽方案后续确定。

服务器尚未部署也可以先开发、预览界面和保存IP；通用Release不会伪造服务器证书。部署完成后，由维护者按下方流程预置一次再分发，玩家操作仍只有选择目录和填写IP。

![设置窗口](docs/settings.png)

只记住账号，不保存密码。游戏运行期间不安装更新；下载暂停后可继续。未配置更新源时明确显示本地模式，不会伪装成已联网校验。

游戏客户端、启动宿主、`us100_client.dll`、DnfBridge和实际服务器连接配置仍来自同一配套发行版；本仓库不提供游戏资源或服务器私钥。

## 支持的更新

- 维护者扫描完整客户端，生成**全文件目录清单**；玩家只下载缺失或改变的文件，可跨过多个旧版本直接到最新版。
- HTTPS下载、P-256签名清单、SHA256文件校验、HTTP Range续传；不支持Range的服务器自动重新下载该文件。
- 下载到缓存后再安装；逐文件备份、持久化事务记录、安装失败恢复、下次启动恢复未完成事务。
- 保留键位、截图、账号记录、连接地址和证书钉住配置。PVF变更时只更新既有`remote100.json`中的PVF摘要，其余字段保留。
- 仅删除发布清单明确声明或此前受本更新器托管而被新版移除的文件，不扫描删除其他本地文件。
- 不在游戏运行时替换文件；并发登录器/更新操作互斥。

这是**文件级增量**，不是NPK/PVF的二进制差分。若一个大NPK内部变动，需要下载整个NPK。第一版不通过自身更新通道替换正在运行的登录器EXE；登录器本体升级仍使用新的玩家包。

## 维护者发布

发布工具位于维护者包中，名称为 `DOFLauncher.Publish.exe`。私钥存放在发布电脑的独立目录，切勿上传至网页目录、客户端或Git仓库。

### 服务器预置（维护者一次配置，玩家不用操作）

服务器部署后，用它生成的公开`connection.json`预置到已经解压的玩家发行包：

```powershell
.\DOFLauncher.Publish.exe preset-server `
  --root D:\DOF-Player-Package `
  --connection D:\Deploy\connection.json
```

将生成的`launcher.settings.json`和`DOFLauncher.exe`一起分发。此命令只提取端口、证书指纹和PVF身份，不复制账号、密码或其他字段，也不会把发布电脑的客户端绝对路径设给玩家。玩家仅填写IP，程序自动生成旧启动宿主所需的内部配置。

源代码构建也可直接传`pwsh -File scripts/build.ps1 -ServerConnectionFile D:\Deploy\connection.json`，生成带预置资料的玩家ZIP。没有该参数时生成通用测试包，不能声称已绑定实际服务器。

```powershell
# 首次生成发布密钥
.\DOFLauncher.Publish.exe keygen D:\DOF-PublishKeys

# 扫描准备好的完整客户端，生成新的独立发布目录
.\DOFLauncher.Publish.exe publish `
  --source D:\DNF100 `
  --out D:\DOF-Releases\release-1 `
  --key D:\DOF-PublishKeys\update.private.pem `
  --release 1 --version 1.0.0 --channel 100cn-stable

# 将“公钥”和正式HTTPS更新地址写入玩家发行版的配置
.\DOFLauncher.Publish.exe configure `
  --root D:\DNF100 `
  --url https://updates.example.com/100cn-stable/manifest.json `
  --public-key D:\DOF-PublishKeys\update.public.pem
```

发布目录有`manifest.json`、`manifest.json.sig`和`objects/`。上传对象文件后，最后发布清单与签名；新版本使用**递增整数**`--release`，显示版本`--version`不用于字符串大小比较。域名是示例，首次正式分发前必须配置自己的HTTPS文件地址。

需要公告可传`--notes D:\更新说明.txt`；每行一条。需要清理旧版管理文件可传`--previous D:\DOF-Releases\release-1\manifest.json`，发布工具会合并已删除路径，首次接入的旧客户端也可正确清理。禁止把签名不匹配的同序号清单直接覆盖发布；修订时增加发布序号。

发布扫描仅覆盖`客户端/`、`服务端/100CN典藏启动器/`、`服务端/单机通信/`，跳过个人配置、数据库和密钥。发布前仍应检查生成清单，确保输入是客户端发行版，而不是开发目录。

### 目录结构

```text
DNF100/
  DOFLauncher.exe
  launcher.settings.json       # 发布者配置；不包含密码或私钥
  客户端/
    DNF.exe
    Script.pvf
    remote100.json             # 沿用现有连接配置
    100Plugins/us100_client.dll
  服务端/
    100CN典藏启动器/100CN启动器.exe
    单机通信/DnfBridge.exe
```

可把更新文件托管在独立HTTPS静态站点或对象存储前端，不需要替换游戏登录网关或额外启动一套GM服务。服务器应支持Range并按声明返回正确Content-Length/Content-Range。清单下载不自动跟随重定向；使用最终HTTPS地址。

## 构建与检查

需要Windows和.NET 10 SDK。所有项目只使用.NET标准组件，无额外NuGet依赖。

```powershell
dotnet build DOFLauncher.slnx -c Release
dotnet run --project tests/DOFLauncher.Tests -c Release
pwsh -File scripts/build.ps1
```

`artifacts/`包含独立运行的玩家包和维护者工具包。`--render <输出PNG> <宽> <高>`只用于原生WPF离屏布局检查；它不是游戏或GPU/DPI验收证明。

## 验证范围

更新器有真实本机HTTP及文件事务回归，包含签名拒绝、续传、取消、损坏、保护路径、并发、失败恢复、旧计划拒绝、删除及完整修复。测试只用合成客户端文件，不会访问线上服务器或玩家数据库。

C#接入保留现有`--launcher-stdio`及`CN100_RESULT`契约；不将账号密码放进命令行。**本仓库初版尚未连接实际游戏服务器完成注册、选角和进图验收；正式更新域名也需要由维护者配置。** 编译和更新器通过不代表真实游戏全流程已经通过。

源码来源、验收记录与后续事项见[实现说明](docs/implementation.md)。
