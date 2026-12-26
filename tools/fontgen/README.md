# 字库生成工具

固件的界面文字全部走 LVGL 字库。LVGL 的字库是**编译进固件**的位图表，所以"支持哪些字"完全由生成时的字符集决定，运行时不会自动回退到系统字体。

## 为什么不用 lv_font_conv 命令行

旧版 `firmware/main/soundpad_font.c` 是这样生成的：

```text
--symbols 路脳鈥撯€斺€溾€濃€︺€併€傘€愩€戜竴涓婁笅...
```

`--symbols` 里那串中文在 Windows 控制台代码页转换时已经变成乱码，lv_font_conv 按乱码去字体里找字，最后只落到 **275 个随机汉字**。界面上任何没被"随机"到的常用字都会显示成方框——这就是"字库不足以覆盖"的根因。

本脚本改为直接调用 lv_font_conv 的 JS API，字符集在内存里用 Unicode 码点构造，不经过命令行参数，从机制上杜绝编码问题；同时输出覆盖统计和预览图，改字体前可以先看效果。

## 用法

```powershell
cd tools/fontgen
npm install                      # 只装 lv_font_conv
node build_font.mjs              # 默认 GBK + HarmonyOS 主字体
```

生成结果直接覆盖 `firmware/main/soundpad_font.c`（符号名 `lv_font_soundpad_16` 不变），随后 `idf.py build` 即可。

### 常用命令

```powershell
# GB2312（6763 汉字，体积小）
node build_font.mjs --cjk gb2312 --fillFont "C:/Windows/Fonts/NotoSansSC-VF.ttf"

# GBK（20902 汉字，覆盖生僻字）
node build_font.mjs --cjk gbk --fillFont "C:/Windows/Fonts/NotoSansSC-VF.ttf"

# 顺带生成一张预览图，确认中英文/符号/标点都能显示
node build_font.mjs --cjk gb2312 --fillFont "C:/Windows/Fonts/NotoSansSC-VF.ttf" `
    --preview ../../artifacts/font-preview.png --scale 3

# 同时导出 LVGL 二进制字库（备用，固件当前不用）
node build_font.mjs --cjk gbk --bin ../../artifacts/soundpad_16.bin
```

> 预览图里的像素就是 lv_font_conv 实际写入 C 数组的 4bpp 位图，不是用 Pillow 另画的示意图，所以能真实反映屏幕效果。

需要看整体界面效果时，用 `render_screen.mjs` 按固件里的真实坐标渲染一张 800×480 模拟图（同样是字库真实位图）：

```powershell
node render_screen.mjs --out ../../artifacts/screen-preview.png
```

换字体后跑一次，能直接看出标签是否溢出按键、标题是否被截断。

## 参数

| 参数 | 默认 | 说明 |
| --- | --- | --- |
| `--font` | `C:/Windows/Fonts/HarmonyOS_Sans_SC_Regular.ttf` | 主字体（决定整体风格与汉字） |
| `--fillFont` | 无 | 补字字体，只补主字体缺失的码点（如 ♪ ✓ ☀） |
| `--size` | `16` | 字号像素 |
| `--bpp` | `4` | 位深：1/2/4/8，4 在 16px 汉字上兼顾体积与观感 |
| `--cjk` | `gbk` | 汉字范围：`gb2312` / `gbk` / `none` |
| `--output` | `firmware/main/soundpad_font.c` | 输出 C 文件 |
| `--name` | `lv_font_soundpad_16` | C 里的字体变量名 |
| `--bin` | 无 | 另存一份 LVGL `.bin` 字库 |
| `--compress` | `false` | lv_font_conv 的 RLE 压缩。**只有在固件开启 `CONFIG_LV_USE_FONT_COMPRESSED` 时才能用**，否则文字全空 |
| `--kerning` | `false` | 字距调整，中文界面用不上，关掉省体积 |
| `--preview` | 无 | 预览图输出路径 |
| `--scale` | `4` | 预览图放大倍数 |

## 覆盖范围

固定包含的 Unicode 区（字体里没有的会自动跳过并计入缺字统计）：

```text
ASCII、Latin-1、拉丁扩展 A、希腊、西里尔、通用标点、上下标、货币、
字母式符号、数字形式、箭头、数学运算符、带圈字符、制表符边框、
几何图形、杂项符号、装饰符号、CJK 标点、全角形式
```

汉字按 `--cjk` 追加：`gb2312` 为 6763 字，`gbk` 为 20902 字（用系统 936 代码页反解，与中文输入法字符集一致）。

## 体积参考（16px / 4bpp / 不压缩字距）

| 方案 | 字形数 | C 源码 | 位图 | 生成的 app 镜像 |
| --- | --- | --- | --- | --- |
| GB2312 + 符号补字（当前固件） | 8167 | 6.3 MB | 0.94 MB | 1.79 MB |
| GBK + 符号补字 | 约 2.2 万 | 18.3 MB | 2.7 MB | 约 3.5 MB |

实测的符号覆盖（HarmonyOS + Noto 补字）：西里尔 96/96、希腊 125/144、CJK 标点 64/64、全角约 240/240；箭头、数学运算符、几何图形、杂项符号只覆盖字体里实际存在的那部分（约三到五成），缺的主要是冷门制表符、带圈数字、装饰符号。这些字符画不出来时会显示占位框，不影响中文。

两种都放得进 `firmware/partitions.csv` 里 4 MB 的 factory 分区，但 **GBK 必须额外开启**：

```ini
# firmware/sdkconfig.defaults
CONFIG_LV_FONT_FMT_TXT_LARGE=y
```

原因：LVGL 默认的 `bitmap_index` 只有 20 位（约 1 MB 位图），GBK 的 2.7 MB 位图会触发 `#error "Too large font or glyphs"`。脚本检测到这种情况会在终端给出提示。GB2312 的 0.94 MB 在默认上限内，不需要改配置。

## 四个容易踩的坑

1. **编码**：不要用命令行 `--symbols` 传中文，Windows 代码页会把它变成乱码（旧字库就是这么坏的）。
2. **不可见控制符**：通用标点区里含 U+200E/200F、U+202A–202E 等 bidi 控制符，lv_font_conv 会把它们写进 C 注释，GCC 的 `-Wbidi-chars` 在 `-Werror` 下直接编译失败。脚本已统一过滤（`INVISIBLE` 表）。
3. **压缩**：`--compress true` 会把 `bitmap_format` 写成 1，LVGL 只有在 `CONFIG_LV_USE_FONT_COMPRESSED=y` 时才解析这种位图；否则**整屏文字全部消失**（不是缺字，是一个字都不画）。本项目固件没开这个选项，所以默认 `--compress false`。生成后可自查：C 文件里 `.bitmap_format` 必须是 `0`。
4. **行高被异常字形撑大**：CJK 符号区的 `〱〲`（U+3031/3032）字形高 31px，会让整个字库 `line_height` 从 22 变成 31，所有标签排版跟着偏。脚本已用 `EXCLUDED_GLYPHS` 剔除这类字符。

## 字体与许可

| 字体 | 用途 | 许可 |
| --- | --- | --- |
| HarmonyOS Sans SC | 主字体（中文 + 拉丁 + 标点） | 华为免费发布，允许商用，不得单独售卖字体 |
| Noto Sans SC（思源黑体） | 补字（♪ ✓ ☀ 等符号） | SIL Open Font License 1.1 |

生成物是**位图**而不是字体程序本身；如果将来要换字体，改 `--font` / `--fillFont` 重新生成即可。

## 注意

- 字体变量名变更会牵连 `firmware/main/soundpad_ui.c` 里的 `LV_FONT_DECLARE`，非必要不要改 `--name`。
- 生成的 `.c` 有十几万行，**不要手改**，任何调整都改脚本后重新生成。
- 换字体后建议跑一次预览图，确认标点、全角符号和常用汉字都还在。
