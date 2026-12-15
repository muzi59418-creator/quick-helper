<div align="center">
  <img src="src/ReplyMate/Assets/quick-helper.png" width="96" alt="回复小精灵图标">
  <h1>回复小精灵</h1>
  <p>在 Windows 本地整理常用话术、图片和附件，聊天时快速查找与复用。</p>
  <p><strong>当前预览版：0.2.6-preview.19</strong> · <a href="CHANGELOG.md">查看版本更新记录</a></p>
</div>

## 下载试用

[下载 Windows x64 预览版](https://github.com/muzi59418-creator/quick-helper/releases/tag/v0.2.6-preview.19)。解压后运行 `Start-Preview.cmd`。这是独立免安装测试版，无需另外安装 .NET；同目录 `PreviewData` 保存话术，首次试用不会覆盖其他目录中的版本。升级前请先备份话术与附件。

## 能做什么

- 分组管理、搜索和预览文字、图片及附件，支持导入和备份。
- 在一个富文本框里编辑文字和图片，文件在正文下方单独列出。设置中可下载话术导入模板，填好后上传并预览。
- 启用微信吸附并选中输入框后，支持条件下可双击话术正文区域填入文字草稿。左箭头是独立发送入口，不会代为填入；真实微信暂未启用该入口。
- 主窗口只保留系统托盘入口，设置等独立窗口仍可显示在任务栏。内置八款插画主题。

## 预览版限制

- 真实微信直发未开放。输入框或会话无法核对时不会强行填入。剪贴板里的图片、文件或不能验证恢复的格式不会被覆盖；必要时请改为手动粘贴。
- 真实微信的图文混排与任意文件待发送草稿仍未开放；企业微信和钉钉兼容性待实测。程序独立开发，不是微信、企业微信或钉钉的官方产品。
- 话术及附件保存在本地，不提供云同步。仓库不含实际话术、会话记录或个人配置。

## 从源码构建

在 Windows 安装 .NET 8 SDK，在项目根目录执行：

```powershell
powershell -File scripts/Build.ps1
```

该脚本编译并运行内置自测，不替换现用软件。Linux 可运行 `bash scripts/CloudCheck.sh` 做编译和逻辑检查，不代替 Windows 实机验收。
