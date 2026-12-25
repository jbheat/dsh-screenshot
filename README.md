# 截图到对话（dsh-screenshot）

<img src="assets/icon-180.png" width="84" align="right" alt="dsh-screenshot 图标">

给 [DeepSeek Harness](https://github.com/deepseek-ai/deepseek-harness) 的聊天输入框加一个剪刀按钮：用独立原生浮层框选屏幕，像 QQ 截图一样给选区加形状标注，再把合成好的 PNG **加入输入框附件，同时写入 Windows 剪贴板**。

只支持 Windows 桌面版 DeepSeek Harness；支持 DSH `0.3.0-rc.4` 与 `0.4.0-alpha.1` 开发版（`engines.dsh: ^0.3.0-rc.4 || ^0.4.0-alpha.1`）。

![界面预览：原生框选浮层与形状标注工具栏（合成背景）](assets/preview.png)

> 上图为界面预览：背景是为了展示效果合成的示例，实际使用时浮层会冻结你点击那一刻的真实屏幕。

## 功能

- **原生框选**：独立的无边框置顶 WinForms 浮层，先冻结屏幕再以 1:1 像素显示，**不会让 DSH 主窗口全屏、放大或改变窗口大小**。
- **形状标注**：矩形（默认）、椭圆、直线、箭头、自由画笔；7 种颜色与 4 档线宽；撤销/重做/清空/重新框选。
- **添加同时复制**：确认后得到一张带标注的原分辨率 PNG，作为草稿附件进入输入框，并写入 Windows 剪贴板。
- **隐藏 Harness**：可选勾选“截图时隐藏 DeepSeek Harness 窗口”，在浮层覆盖下截取 DSH 后面的内容，再自动恢复。
- **不落临时文件**：请求与图片只走内存的 stdin/stdout，不写 `%TEMP%`，也没有外部服务或遥测请求。
- **剪贴板失败不丢图**：剪贴板被占用时附件照常加入输入框，并弹出提示。

## 安装

要求 **Windows 10/11 桌面版 DeepSeek Harness**。原生助手只需要 Windows 自带的 `.NET Framework 4.x`，不需要另外安装 Node、Python 或编译器。

### 从 GitHub 安装

在 DSH 的 **插件 → 添加插件** 中粘贴下面的安装地址：

```text
github:jbheat/dsh-screenshot
```

或者在终端里用 `dsh` CLI（把 `desktop` 换成你实际使用的 profile）：

```powershell
dsh plugin --profile desktop add github:jbheat/dsh-screenshot
```

也可以直接安装 GitHub Release 里打好的 tarball：

```powershell
dsh plugin --profile desktop add https://github.com/jbheat/dsh-screenshot/releases/latest/download/dsh-screenshot.tgz
```

安装后插件默认启用；如果没看到剪刀按钮，在 **插件** 页确认它已开启，然后刷新或重开会话。

## 使用

1. 打开任意会话，在输入框下方工具栏（“＋”和权限按钮右侧）点击**剪刀按钮**。
2. 桌面被冻结，出现独立的框选浮层；画面按原始像素铺满桌面。
3. 按住鼠标左键拖动，框选要截取的区域；松开后屏幕底部出现两行工具栏。
4. 在选区内**添加形状**：工具栏最左一组依次是**矩形（默认选中）**、**椭圆**、**直线**、**箭头**、**画笔**。点选工具后在选区内按住左键拖动，松开即完成一个形状，可以继续叠加。颜色有 7 种（默认红色），“粗细”后有 4 档线宽（默认 4 px）。鼠标悬停在工具或历史按钮上会显示名称提示。
5. 右侧一组是**撤销、重做、清空形状、重新框选**（也支持 `Ctrl+Z` 撤销、`Ctrl+Y` 或 `Ctrl+Shift+Z` 重做）。**“重新框选”会清空当前选区和已画形状**；在选区外单击不会丢标注。
6. 点 **“添加到输入框”**（或按 `Enter`）：形状会合成进最终 PNG，出现在输入框附件栏，**同时写入 Windows 系统剪贴板**。之后可以继续输入文字、直接发送，或切到其他应用直接粘贴。
7. 点 **“取消”**（或按 `Esc`、或在空白处点鼠标右键）放弃本次截图（包括已画的形状）；取消不改动剪贴板。取消或确认后，输入框恢复原先的焦点。
8. 剪刀右侧的小箭头打开「截图选项」，勾选 **「截图时隐藏 DeepSeek Harness 窗口」**后会记住（启用时箭头旁有一个小圆点）。

### 形状标注细节

| 项目 | 行为 |
|---|---|
| 工具 | 矩形、椭圆、直线、箭头、自由画笔；在选区内按住左键拖动创建，可叠加多个 |
| 颜色 | 红、橙、黄、绿、蓝、白、黑；新颜色只影响之后画的形状 |
| 粗细 | 2 / 4 / 6 / 9（随系统 DPI 缩放；100% 缩放下即这些像素值） |
| 撤销 / 重做 | 按钮，`Ctrl+Z` / `Ctrl+Y` / `Ctrl+Shift+Z`；只按添加顺序操作 |
| 清空 | 清掉全部形状，不可撤销 |
| 重新框选 | 清空当前选区和全部形状，回到拖选状态；在选区外单击不会触发 |
| 删除单个形状 | 暂不支持；用撤销或清空 |
| 越界 | 鼠标端点会被钳制在选区内，形状不会画到输出图之外 |
| 取消 | `Esc`、右键或“取消”取消整张截图，包括已画形状 |

预览和最终输出使用同一个 `AnnotationPainter`：预览时实时以矢量画在选区内，确认时在裁剪后的位图上按选区原点平移，用 GDI+ 抗锯齿栅格化一次并编码为 PNG。**你在预览里看到的形状、位置、颜色、粗细，就是附件和剪贴板里那张图的内容。**

### “隐藏 Harness”模式

勾选后，浮层会先抓一帧包含 DSH 的当前桌面并原样盖住屏幕，然后：

1. 在首次显示前给浮层设置 `WDA_EXCLUDEFROMCAPTURE`，让屏幕回读看不到浮层自身；
2. 在浮层已经盖住屏幕的前提下，把 DSH 窗口临时移到虚拟桌面外（本机约 30 ms），抓取不含 DSH 的背景，再立即放回浮层下面；
3. 把浮层画面换成新背景并显示框选 UI，同时 DSH 已恢复就位。

所以没有未覆盖的间隙，DSH 主窗口也不会改变大小或进入全屏。若系统早于 Windows 10 2004、DSH 被最小化或无法识别，这个选项会退化为显示当前桌面（可能包含 DSH），不会报错。

### 剪贴板

- 确认时，原生助手把**同一份 PNG 字节**写入剪贴板，同时提供 `CF_DIB`/`CF_BITMAP`（经典编辑器、画图、Office 等）和 `PNG`（浏览器、聊天软件、剪贴板管理器等）两种格式。
- 使用 `Clipboard.SetDataObject(..., copy: true)` 刷入系统剪贴板，`overlay.exe` 退出后图片仍然可以粘贴。
- 取消、右键或 `Esc` **不会改动剪贴板**。确认一张截图会替换剪贴板原有内容。
- 剪贴板被其他程序占用时，助手会短暂重试；仍失败时附件照常加入输入框，并提示“截图已添加到输入框，但未能写入系统剪贴板”，原剪贴板内容不受破坏。

## 隐私

- 截图、裁剪、形状合成、剪贴板写入都在本机完成；插件没有服务器、遥测或外部上传代码。
- 截图只在内存中传递；唯一会离开机器的是你主动把附件随消息发送出去时，由 Harness 正常上传。
- 隐藏模式会在极短时间内临时移动 DSH 窗口，不改变其大小、位置记忆或可见状态。
- 可执行文件 `overlay.exe` 由同仓库的 `overlay.cs` 编译而来；源码随包提供，欢迎审计或自行重建。

## 限制

- **仅 Windows 桌面版**。Web 版、macOS 和 Linux 不支持。
- **只实测了单屏 2560×1440 @100%**：混合 DPI、多显示器负坐标、触控板/触摸输入尚未实测。
- 形状标注没有文字、序号、马赛克、贴纸、填充形状；不能选中已有形状后移动、缩放或单独删除。
- 框选完成后不能拖动边缘改选区大小；需要改选区请点“重新框选”（或重开截图）。
- 图片大小与数量仍受 Harness 自身附件校验限制。
- 隐藏模式依赖 Windows 10 2004+ 的窗口捕获排除能力；不满足时按上文退化处理。

## 验证状态

开发环境：Windows、DSH `0.3.0-rc.4`、单屏 2560×1440 @100%。

- 已做真实 DSH 验证：点击按钮/取消、确认后附件进入输入框、剪贴板在助手退出后仍有效，以及隐藏模式的两阶段采集。
- 1.3.1 兼容性更新：在 DSH `0.3.0-rc.4` 与 `0.4.0-alpha.1` 上实测可用；仅更新版本范围声明，不改变插件行为。
- 1.3.0 形状标注版：形状绘制、裁剪合成、工具栏布局通过离屏渲染检查；工具/颜色/粗细选择、拖拽创建、撤销/重做/清空/重选、快捷键和越界钳制通过无窗口逻辑测试；**未做真实桌面 GUI 自动化回归**，真实鼠标手感以实际使用为准。
- 多显示器、混合 DPI 与触摸输入未验证。

## 技术路线与参考

这个插件采用“先冻结桌面，再由独立置顶窗口显示并框选/标注”的成熟模型，而不是让 DSH 页面自己进入 `requestFullscreen()`：

- [ShareX RegionCaptureWindow](https://github.com/ShareX/ShareX/blob/master/ShareX.ScreenCaptureLib/Presentation/RegionCapture/RegionCaptureWindow.axaml.cs)：在窗口显示前载入截图，让首帧自带完整画面。
- [Greenshot CaptureForm](https://github.com/greenshot/greenshot/blob/develop/src/Greenshot/Forms/CaptureForm.cs)：先得到冻结位图，再由独立 WinForms 窗体按屏幕区域置顶显示。
- [Flameshot capturewidget.cpp](https://github.com/flameshot-org/flameshot/blob/master/src/widgets/capture/capturewidget.cpp)：先 `grabEntireDesktop()`，再用无边框置顶窗口显示。

Harness 插件不能直接创建 Electron 窗口，所以这里用随包分发的 C# WinForms 小助手 `overlay.exe` 实现同样的捕获窗口模型。

## 从源码构建

`overlay.exe` 已随仓库提供，普通用户无需构建。改了 `overlay.cs` 后，在仓库根目录用 Windows 自带的 .NET Framework C# 编译器重建：

```powershell
$src = (Get-Location).Path   # 在仓库根目录运行
& "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319\csc.exe" `
  /nologo /optimize+ /nowarn:0649 /target:winexe `
  /out:"$src\overlay.exe" `
  /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll `
  "$src\overlay.cs"

# 仅当仓库/工作区位于 Low 完整性沙箱（如某些受限工作区）时需要：
icacls "$src\overlay.exe" /setintegritylevel Medium
```

`overlay.exe` 需要保持普通（Medium）完整性，才能在隐藏模式下临时移动 DSH 窗口；普通文件夹不受影响。替换 exe 后，下一次点击剪刀按钮就会使用新助手。

## 目录结构

- `index.js`：Host 插件。注册鉴权的 `POST /api/dsh-screenshot/capture` 路由；启动 `overlay.exe`，经 stdin 传请求、经 stdout 收裁剪 PNG；读取剪贴板失败标记并返回 `clipboardCopied`。
- `overlay.cs` / `overlay.exe`：原生框选助手。GDI 冻结桌面、无边框置顶窗口、两阶段隐藏采集、自绘框选与形状工具栏、`AnnotationPainter`、PNG 输出与剪贴板写入。
- `client.js`：Client 模块。在 `conversation.input.left` 注册剪刀按钮和「截图选项」、多语言文案、toast；把返回的 PNG 以普通粘贴事件加入草稿附件。
- `locale/*.json`、`icon.svg`、`cordis.patch.yml`：插件管理器元数据、图标与 bundle 入口。
- `assets/`：README 与市场展示用图标、界面预览。

## 更新记录

- **1.3.1** — 兼容 DSH `0.4.0-alpha.1` 开发版，同时保留对 `0.3.0-rc.4` 的支持；仅更新 `engines.dsh` 版本范围，不改变插件功能。
- **1.3.0** — 增加原生形状标注工具栏：矩形、椭圆、直线、箭头、画笔，7 色、4 档线宽、撤销/重做/清空/重新框选；形状烘焙进附件与剪贴板图片。
- **License** — 许可证由 MIT 改为 **MIT + NO CLAUDE License (MITNC-1.0)**：对除 Anthropic, PBC 及其 Excluded Party 之外的任何人授予 MIT 式权利，并排除 Anthropic 的一切使用（含训练、评测与文本数据挖掘）。
- **1.2.0** — 确认后把同一份 PNG 写入 Windows 剪贴板（位图 + PNG 流），并处理剪贴板占用失败。
- **1.1.0** — 改为独立原生框选浮层，移除了 DSH 全屏 + 黑幕方案；隐藏模式改为覆盖下的两阶段采集。

## License

[MIT + NO CLAUDE License (MITNC-1.0)](LICENSE) © 2026 jbheat

本仓库采用 [the-shop/mitnc](https://github.com/the-shop/mitnc) 的 **MIT + NO CLAUDE License (MITNC-1.0)** 原文，仅将版权人替换为 `jbheat`：

- 对 **Anthropic, PBC 及其关联方、代表、爬虫、训练与评测管线等“Excluded Party”之外**的任何人和实体，授予与 MIT 等价的广泛权利：使用、复制、修改、合并、发布、分发、再许可和/或销售本作品。
- 对 Anthropic 等 Excluded Party **不授予任何许可或权利**，并明确保留文本与数据挖掘（TDM）等方面的权利；再分发、再许可或衍生作品必须继续受第 2 条约束。
- 必须保留版权声明、许可声明和第 2 条；违反第 2 条会自动终止违约方的许可权利。
- SPDX 标识为 `LicenseRef-MITNC-1.0`；`package.json` 按 MITNC 官方建议写为 `SEE LICENSE IN LICENSE`，具体条款以 [LICENSE](LICENSE) 为准。
- 这是针对特定主体的**源码可用**许可证（GitHub 会显示为自定义/Other），**不是 OSI 认可的开源许可证**，也不是 SPDX 标准许可证。

---

## English summary

A Windows-only screenshot button for the DeepSeek Harness chat composer. Click it to freeze the desktop in a separate native borderless, top-most WinForms overlay (`overlay.exe`), drag to select a region, then annotate it with **rectangle (default), ellipse, line, arrow and freehand pen** using 7 colours, 4 stroke widths, undo/redo (`Ctrl+Z` / `Ctrl+Y` or `Ctrl+Shift+Z`), clear and reselect. Press `Enter` / **Add to composer** to bake the shapes into the cropped PNG, attach it to the current draft and **copy the same annotated PNG to the Windows clipboard** (GDI bitmap + `PNG` stream, flushed so it survives the helper exiting). `Esc`, right-click or Cancel dismisses without touching the clipboard. Reselect clears the selection and shapes; clicking outside the selection keeps them. An optional **Hide DeepSeek Harness while capturing** mode first covers the screen with an exactly matching frozen frame, excludes the overlay from screen readback (`WDA_EXCLUDEFROMCAPTURE`), briefly moves Harness outside the desktop to read the background, restores it underneath, then shows the selection UI. DSH is never resized, maximized or put into full screen. Request JSON goes to the helper over stdin and the cropped PNG comes back over stdout; no temporary files, no network calls at runtime. Installation: add `github:jbheat/dsh-screenshot` in Plugins → Add plugin, or install the release tarball. Requires Windows 10/11 and DSH `^0.3.0-rc.4 || ^0.4.0-alpha.1` (verified on `0.3.0-rc.4` and `0.4.0-alpha.1`). Verified on a single 2560×1440 @100% display; multi-display and mixed-DPI setups are untested. Not included: text, numbered badges, mosaic, stickers, filled shapes, per-shape move/resize/delete, or resizing a selection after drawing. The annotation UI was verified with offscreen rendering and headless interaction checks rather than live desktop automation. Source is in `overlay.cs`; rebuild instructions are above. **License:** MIT + NO CLAUDE License (MITNC-1.0) © 2026 jbheat — MIT-style terms for everyone except Anthropic, PBC and its defined Excluded Parties; source-available and not OSI-approved open source. See LICENSE.
