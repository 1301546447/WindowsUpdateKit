# WindowsUpdateKit

为现有 Windows 桌面应用在原目录更新文件。适用于 .NET Framework 4.7.2 或兼容运行时。支持独立快捷方式、应用启动时接入、签名离线文件夹及 SQL Server 更新库。终端保存受管文件的基线，替换失败或启动时发现中断记录会先恢复。每次发布包含完整受管文件集合，压缩包和解包文件总量分别限制为 32 MiB。

## 第一次试用

1. 从版本发布页下载独立工具包，解压到可长期保留的目录。把待更新的软件安装在本地可写目录，备好它的下一版文件。离线模式每个软件使用单独的更新源文件夹。本机磁盘、共享目录和 U 盘均使用相同格式。
2. 发布电脑需要当前 Windows 用户证书库中的 RSA 签名证书（至少 2048 位），终端只需要其公钥证书。试用可在 Windows PowerShell 中运行下方命令，正式环境请使用自己管理的发布证书。
3. 打开“更新维护工具”，点“发布到文件夹”，选中所有受管文件、更新源目录和证书。以后每一版选择相同文件名，内容可以变化。公开预览的离线配置界面支持安装根目录文件。
4. 在终端打开维护工具，点“从文件夹配置终端”，依次选本地业务主程序、更新源目录和可信公钥。对照发布者提供的指纹，确认屏幕上的文件均允许更新，再保存快捷方式。终端会将当前安装文件登记为基线。
5. 从快捷方式启动，确认安装。断开更新源后仍可启动已完整安装的版本。需要回退已完成的发布时，用旧文件发布一个更高编号。发布根目录只给维护人员写权限，终端仅需读权限。

```powershell
$cert = New-SelfSignedCertificate -Subject 'CN=UpdateKit Local Demo' -Type CodeSigningCert -KeyAlgorithm RSA -KeyLength 2048 -CertStoreLocation Cert:\CurrentUser\My
Export-Certificate -Cert $cert -FilePath .\publisher.cer
(Get-FileHash .\publisher.cer -Algorithm SHA256).Hash
```

## 在现有 .NET 项目嵌入

下载同一发布页的 NuGet 组件包，将所在文件夹作为本地 NuGet 源，安装 WindowsUpdateKit。包会复制组件及 SoftwareUpdate 子目录中的启动器。在业务程序入口、加载业务模块之前调用：

```csharp
var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SoftwareUpdate", "terminal.json");
if (UpdateStartup.HandOff(path)) return;
```

引用命名空间 `HOH.SoftwareUpdate.Core.Runtime` 和 `System.IO`。配置由维护工具按上节生成。未配置的应用直接进入业务。完成交接后宿主必须退出，启动器会在更新结束后携原命令行参数重启。默认询问是否安装；无人值守的专用终端可在本机配置设置 `InstallAutomatically` 为 true。请在设备空闲、可以正常退出时发起更新。

## 构建与验证

Windows 开发机安装 .NET 10 或更高版本 SDK 和 .NET Framework 4.7.2 开发包，在仓库根目录运行 `.\build.ps1`。输出位于 out。用 Windows PowerShell 运行 `.\tests\smoke.ps1` 验证示例的两种启动方式。脚本使用临时测试目录及临时证书。示例程序位于 samples/Demo，每次正常启动都会把版本文本和参数写到同目录 demo.log。

## SQL Server 模式

在专用空更新库中用 Navicat 执行《初始化更新库.sql》（源码的 sql 目录或独立工具包内），脚本可整体运行。按脚本内的登记过程登记目标和受管文件，将发布与只读终端账号分别授予对应角色及目标权限。维护工具“连接发布”用于发布和撤回，“连接配置终端”生成安装目录 SoftwareUpdate 下的 terminal.json。独立启动器参数为此配置的绝对路径；嵌入程序使用同一份配置。数据库服务器证书须受终端信任。业务数据库结构的升级由各业务项目自行安排。

### 数据库发布历史

在专用更新库用 Navicat 整体执行新版《初始化更新库.sql》，再替换维护电脑上的“更新维护工具.exe”和同目录的 HOH.SoftwareUpdate.Core.dll。现有终端继续使用原启动器。脚本保留原有目标、授权和当前包。版本记录从执行脚本时的当前包开始，更早已被覆盖的文件需从原构建找回。

在维护工具中点“连接发布”，选中软件后打开“已发布文件”。同名且内容相同的文件合并显示。勾选旧文件点“退回并发布”，选择终端信任且与来源清单匹配的发布证书，生成下一个编号的完整签名包。未选文件沿用最近一次发布的内容，包括最近一次发布已撤回的情况。点“删除历史版本”会从该目标的历史包中清理所选文件内容，最近发布的文件版本始终受保护。上述操作只对拥有该软件发布权限的数据库账号开放。

## 现场边界

安装目录、终端配置和本地受信公钥应由可信维护人员管理。两个入口复用同一安装锁和恢复记录，日志位于终端状态目录或配置指定的位置。不同应用分别登记；首次登记前应核实本机文件来源。MIT 许可见 LICENSE。


