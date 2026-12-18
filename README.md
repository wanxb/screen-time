# 屏幕时间

一款轻量的 Windows 屏幕时间工具，专注统计本机软件使用时长，并在连续使用过久时用温和的全屏提醒提示你休息。

## 下载

[访问官网](https://time.bbing.xyz/) · [下载最新版 Windows x64](https://github.com/wanxb/screen-time/releases/latest/download/ScreenTime-win-x64.zip)

下载压缩包后解压，运行 `ScreenTime.exe` 即可，不需要额外安装 .NET 运行环境。

## 预览

<!-- 与官网共用截图，避免界面更新后两处预览不一致。 -->
![主界面预览](site/dashboard.webp)

![设置界面预览](site/settings.webp)

[查看休息提醒与素材示例](https://time.bbing.xyz/#reminders)

![液态玻璃界面预览](src/ScreenTime/Assets/preview_3.png)

## 功能

- 统计今日和每周的软件使用时长
- 按工作、社交、娱乐、学习、系统、其他分类查看占比
- 显示连续使用时长与下次休息时间，处理空闲、锁屏、睡眠与跨日统计
- 支持全屏休息提醒，默认形象和自定义图片或短视频可预览
- 可调素材大小、入场方向、背景模糊和是否允许提前关闭正式提醒
- 关闭看板后可在托盘继续运行，支持暂停统计和托盘动画
- 支持浅色、深色、跟随系统和液态玻璃主题
- 支持开机自启动
- 数据保存在本机 AppData，不上传云端

## 隐私

屏幕时间只记录软件名、进程名、可执行路径、活跃秒数、分类和提醒记录。不会记录键盘输入、截图录屏、聊天文档内容、浏览器 URL 或账号数据。

## 鸣谢 / 灵感来源

- 提醒方式 [Cat Gatekeeper](https://chromewebstore.google.com/detail/elbikiflgfhjdjmficnigpeegjbhdidh?utm_source=item-share-cb)
- 托盘图标 [RunCat365](https://github.com/Kyome22/RunCat365)

## 开发

```powershell
dotnet build src\ScreenTime\ScreenTime.csproj
dotnet run --project src\ScreenTime\ScreenTime.csproj
```

## 测试

```powershell
dotnet build tests\ScreenTime.Tests\ScreenTime.Tests.csproj
tests\ScreenTime.Tests\bin\Debug\net8.0-windows\ScreenTime.Tests.exe
```
