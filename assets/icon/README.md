# AGC 图标

**概念**：一条白色音频波形被薄荷色的水平目标线稳稳穿过——把内容响度“按住”在目标上。背景是圆角祖母绿方块，保留音频/控制类工具的强识别轮廓。

## 规范

| 项 | 值 |
| --- | --- |
| 画布 | 512 × 512，圆角半径 118 |
| 活动态背景 | `#07543C` → `#11B96C`（左上 → 右下） |
| 暂停态背景 | `#636C7A` → `#373E4A` |
| 波形 | 纯白，5 根圆角竖条 |
| 目标线 | `#CFFFE8`（92% 不透明度），比波形更宽，横穿中心 |
| 小尺寸 | 16 / 20 / 24 px 自动简化为 3 根更粗的竖条，避免糊成一团 |

状态配色与托盘语义一致：绿色 = 自动运行，灰色 = 暂停/旁路。

## 文件

| 文件 | 用途 |
| --- | --- |
| `agc.ico` | Windows 应用图标（16–256，含 20/40） |
| `agc-tray-active.ico` | 托盘活动态（16–64） |
| `agc-tray-paused.ico` | 托盘暂停态（16–64） |
| `agc-icon-512.png` | 主视觉 / 商店说明用 |
| `agc-icon.svg` | 矢量原稿，可继续编辑 |
| `png/{active,paused}-{size}.png` | 各尺寸透明 PNG |
| `preview.png` | 尺寸阶梯、明暗任务栏与双状态预览 |
| `generate_icons.py` | 生成脚本（Pillow + numpy） |

重新生成（在仓库根目录执行）：

```powershell
python assets/icon/generate_icons.py
```

脚本按尺寸分别绘制，而非由一张大图缩到 16 px；`.ico` 使用 32 位 DIB 帧，避免低版本组件读 PNG 帧出问题。

## 已接入程序

- `src/Agc/Agc.csproj` 用 `<ApplicationIcon>` 指定 `agc.ico`，并把两个托盘图标作为嵌入资源。
- `TrayApp` 用 `AppIcons.LoadTray(...)` 加载图标，暂停/恢复时在绿色与灰色图标之间切换。
- `SettingsWindow` 使用活动态图标作为窗口标题栏图标。
