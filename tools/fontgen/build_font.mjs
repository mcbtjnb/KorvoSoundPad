#!/usr/bin/env node
/*
 * Korvo SoundPad 字库生成器
 *
 * 为什么不用 lv_font_conv 命令行：中文 `--symbols` 参数在 Windows 下极易被
 * 代码页破坏（旧字库就是这样生成的，font.c 头部那串乱码就是证据）。这里直接
 * 调 lv_font_conv 的 JS API，字符集在内存里以 Unicode 码点构造，不经过命令行。
 *
 * 用法示例：
 *   node build_font.mjs --font C:/Windows/Fonts/HarmonyOS_Sans_SC_Regular.ttf \
 *        --size 16 --bpp 4 --cjk gbk \
 *        --output ../../firmware/main/soundpad_font.c --name lv_font_soundpad_16
 */

import fs from 'node:fs';
import path from 'node:path';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';

const require = createRequire(import.meta.url);
// lv_font_conv 把 opentype.js / pngjs 打包在自己的 node_modules 里，从它的
// package.json 位置解析，避免本工具目录再多装一份依赖。
const lvRequire = createRequire(require.resolve('lv_font_conv/package.json'));
const collectFontData = require('lv_font_conv/lib/collect_font_data');
const lvglWriter = require('lv_font_conv/lib/writers/lvgl');
const binWriter = require('lv_font_conv/lib/writers/bin');
const opentype = lvRequire('opentype.js');
const { PNG } = lvRequire('pngjs');

const __dirname = path.dirname(fileURLToPath(import.meta.url));

/* ---------------------------------------------------------------- 参数 */

function parseArgs(argv) {
    const args = {
        font: 'C:/Windows/Fonts/HarmonyOS_Sans_SC_Regular.ttf',
        fillFont: null,
        size: 16,
        bpp: 4,
        cjk: 'gbk',
        output: path.resolve(__dirname, '../../firmware/main/soundpad_font.c'),
        name: 'lv_font_soundpad_16',
        bin: null,
        compress: false,
        kerning: false,
        preview: null,
        scale: 4,
    };
    for (let i = 2; i < argv.length; i += 2) {
        const key = argv[i].replace(/^--/, '');
        const value = argv[i + 1];
        if (!(key in args)) throw new Error(`未知参数 --${key}`);
        if (typeof args[key] === 'boolean') args[key] = value !== '0' && value !== 'false';
        else if (typeof args[key] === 'number') args[key] = Number(value);
        else args[key] = value;
    }
    return args;
}

/* ------------------------------------------------------------ 字符集 */

// ASCII / 拉丁 / 标点 / 符号：界面和按键名里实际会出现的全部字符区。
const UNICODE_RANGES = [
    [0x0020, 0x007e, 'ASCII'],
    [0x00a0, 0x00ff, 'Latin-1'],
    [0x0100, 0x017f, 'Latin Extended-A'],
    [0x0370, 0x03ff, 'Greek'],
    [0x0400, 0x045f, 'Cyrillic'],
    [0x2000, 0x206f, 'General Punctuation'],
    [0x2070, 0x209f, 'Super/Subscript'],
    [0x20a0, 0x20bf, 'Currency'],
    [0x2100, 0x214f, 'Letterlike'],
    [0x2150, 0x218f, 'Number Forms'],
    [0x2190, 0x21ff, 'Arrows'],
    [0x2200, 0x22ff, 'Math Operators'],
    [0x2460, 0x24ff, 'Enclosed Alphanumerics'],
    [0x2500, 0x257f, 'Box Drawing'],
    [0x25a0, 0x25ff, 'Geometric Shapes'],
    [0x2600, 0x26ff, 'Misc Symbols'],
    [0x2700, 0x27bf, 'Dingbats'],
    [0x3000, 0x303f, 'CJK Punctuation'],
    [0xff00, 0xffef, 'Fullwidth Forms'],
];

// GB2312/GBK 汉字区。用系统 936 代码页反解，得到与中文输入法一致的集合。
function cjkCodepoints(scope) {
    if (scope === 'none') return [];
    const decoder = new TextDecoder('gbk');
    const skipDecode = scope === 'gb2312';
    const out = new Set();
    for (let lead = 0x81; lead <= 0xfe; lead++) {
        for (let trail = 0x40; trail <= 0xfe; trail++) {
            if (trail === 0x7f) continue;
            if (skipDecode && !(lead >= 0xb0 && lead <= 0xf7 && trail >= 0xa1)) continue;
            const ch = decoder.decode(Uint8Array.of(lead, trail));
            if (!ch || ch.length !== 1) continue;
            const cp = ch.codePointAt(0);
            if (cp >= 0x4e00 && cp <= 0x9fff) out.add(cp);
        }
    }
    return [...out].sort((a, b) => a - b);
}

// 不可见 / 不参与显示的码点。它们既画不出字形，lv_font_conv 又会把原字符写进
// C 注释，GCC 的 -Wbidi-chars 会把 bidi 控制符当成错误（-Werror 直接编译失败）。
const INVISIBLE = new Set([
    0x00ad,                                     // soft hyphen
    0x200b, 0x200c, 0x200d, 0x200e, 0x200f,     // 零宽、LRM/RLM
    0x202a, 0x202b, 0x202c, 0x202d, 0x202e,     // LRE/RLE/PDF/LRO/RLO
    0x2028, 0x2029,                             // 行/段分隔符
    0x2060, 0x2061, 0x2062, 0x2063, 0x2064,     // 词连接符、不可见运算符
    0x2066, 0x2067, 0x2068, 0x2069,             // LRI/RLI/FSI/PDI
    0x206a, 0x206b, 0x206c, 0x206d, 0x206e, 0x206f,
    0xfeff,                                     // BOM / 零宽不换行空格
    0xfff9, 0xfffa, 0xfffb,                     // 注释锚点
]);

// 除了不可见字符，还要剔除少数"字形尺寸异常"的码点。它们本身能画，但会把
// 字库的 line_height 撑大（例如 U+3031/3032 竖排假名重复符高 31px，而 16px
// 正文只有 22px 行高），导致所有标签的排版都被带偏。
const EXCLUDED_GLYPHS = new Set([
    0x302a, 0x302b, 0x302c, 0x302d, 0x302e, 0x302f, // 声调符号
    0x3031, 0x3032, 0x3033, 0x3034, 0x3035,         // 竖排假名重复符
]);

function isRenderable(cp) {
    if (cp < 0x20 || (cp >= 0x7f && cp <= 0x9f)) return false;
    if (INVISIBLE.has(cp) || EXCLUDED_GLYPHS.has(cp)) return false;
    return true;
}

function buildSymbolString(cjk) {
    const codepoints = new Set();
    for (const [start, end] of UNICODE_RANGES) {
        for (let cp = start; cp <= end; cp++) {
            if (isRenderable(cp)) codepoints.add(cp);
        }
    }
    for (const cp of cjkCodepoints(cjk)) codepoints.add(cp);
    return [...codepoints].sort((a, b) => a - b).map(cp => String.fromCodePoint(cp)).join('');
}

/* ------------------------------------------------------------ 字体信息 */

function loadFont(path) {
    const buf = fs.readFileSync(path);
    const ab = buf.buffer.slice(buf.byteOffset, buf.byteOffset + buf.byteLength);
    return opentype.parse(ab);
}

// 字符集里字体真正拥有的码点 / 缺字列表
function analyzeCoverage(font, symbols) {
    const have = [];
    const missing = [];
    for (const ch of symbols) {
        const cp = ch.codePointAt(0);
        let idx = 0;
        try {
            idx = font.charToGlyphIndex(ch);
        } catch {
            idx = 0;
        }
        (idx ? have : missing).push(cp);
    }
    return { have, missing };
}

/* ------------------------------------------------------------ 生成 */

async function generate(opts) {
    const symbols = buildSymbolString(opts.cjk);
    const primary = loadFont(opts.font);
    const primaryCoverage = analyzeCoverage(primary, symbols);

    const fontEntries = [{
        source_path: opts.font,
        source_bin: fs.readFileSync(opts.font),
        ranges: [{ symbols }],
        autohint_off: false,
        autohint_strong: false,
    }];

    // 主字体缺的码点交给补字字体（例如 HarmonyOS 缺少 ♪ ✓ ☀ 这类符号）。
    // 只补缺口，不覆盖主字体已有的字形，保证风格统一。
    let unresolved = primaryCoverage.missing;
    let filled = [];
    if (opts.fillFont) {
        const gapSymbols = primaryCoverage.missing
            .sort((a, b) => a - b)
            .map(cp => String.fromCodePoint(cp))
            .join('');
        if (gapSymbols) {
            const fillFont = loadFont(opts.fillFont);
            const fillCoverage = analyzeCoverage(fillFont, gapSymbols);
            filled = fillCoverage.have;
            unresolved = fillCoverage.missing;
            if (filled.length) {
                fontEntries.push({
                    source_path: opts.fillFont,
                    source_bin: fs.readFileSync(opts.fillFont),
                    ranges: [{ symbols: gapSymbols }],
                    autohint_off: false,
                    autohint_strong: false,
                });
            }
        }
    }

    const convertArgs = {
        font: fontEntries,
        size: opts.size,
        bpp: opts.bpp,
        format: 'lvgl',
        output: opts.output,
        lv_font_name: opts.name,
        lv_include: 'lvgl.h',
        no_compress: !opts.compress,
        no_prefilter: false,
        no_kerning: !opts.kerning,
        lcd: false,
        lcd_v: false,
        use_color_info: false,
        fallback: null,
    };

    const started = Date.now();
    const fontData = await collectFontData(convertArgs);
    const files = lvglWriter(convertArgs, fontData);
    const cSource = files[opts.output] ? files[opts.output].toString('utf8') : null;
    if (!cSource) throw new Error('lvgl writer 未返回期望的输出文件');

    const coverage = {
        requested: symbols.length,
        have: primaryCoverage.have,
        filled,
        missing: unresolved,
    };
    const body = rewriteHeader(cSource, opts, coverage, fontData.glyphs.length);
    fs.mkdirSync(path.dirname(opts.output), { recursive: true });
    fs.writeFileSync(opts.output, body, 'utf8');

    // LVGL 默认 glyph bitmap_index 只有 20 位（1 MB）。GBK 这类大字库会超限，
    // 编译时报 #error，需要在 sdkconfig 里打开 LV_FONT_FMT_TXT_LARGE。
    if (cSource.includes('LV_FONT_FMT_TXT_LARGE')) {
        console.warn('\n[warn] 位图超过 1 MB：编译前请在 sdkconfig / sdkconfig.defaults 中设置\n' +
                     '       CONFIG_LV_FONT_FMT_TXT_LARGE=y\n' +
                     '       并把 firmware/partitions.csv 的 factory 分区调到 4M 以上。\n');
    }

    // 压缩字库要求固件开启 LV_USE_FONT_COMPRESSED，否则所有文字都画不出来。
    if (opts.compress) {
        console.warn('\n[warn] 已启用 RLE 压缩（bitmap_format=1）：固件必须设置\n' +
                     '       CONFIG_LV_USE_FONT_COMPRESSED=y，否则界面文字会全部消失。\n' +
                     '       保持默认 --compress false 可以避免这个坑。\n');
    }

    let binBytes = 0;
    if (opts.bin) {
        const binArgs = { ...convertArgs, format: 'bin', output: opts.bin };
        const binFiles = binWriter(binArgs, fontData);
        const binData = binFiles[opts.bin];
        if (!binData) throw new Error('bin writer 未返回期望的输出文件');
        fs.mkdirSync(path.dirname(path.resolve(opts.bin)), { recursive: true });
        fs.writeFileSync(opts.bin, binData);
        binBytes = binData.length;
    }

    return {
        fontData,
        coverage,
        bytes: Buffer.byteLength(body, 'utf8'),
        binBytes,
        elapsedMs: Date.now() - started,
        glyphCount: fontData.glyphs.length,
    };
}

// lv_font_conv 会把整个 --symbols 原样写进注释；二万多汉字会生成 60KB 注释。
// 换成可读的摘要，真正的字符集定义以本脚本为准。
function rewriteHeader(source, opts, coverage, glyphCount) {
    const end = source.indexOf('******************************************************************************/');
    const fillLine = opts.fillFont && coverage.filled.length
        ? ` * 补字: ${path.basename(opts.fillFont)}（主字体缺口 ${coverage.filled.length} 个）\n`
        : '';
    const header = `/*******************************************************************************
 * Korvo SoundPad LVGL 字库 —— 由 tools/fontgen/build_font.mjs 生成，请勿手改。
 *
 * 字体: ${path.basename(opts.font)}
 * 字号: ${opts.size}px  位深: ${opts.bpp}bpp  压缩: ${opts.compress ? 'RLE' : '关闭'}
${fillLine} * 覆盖: ASCII/拉丁/标点/箭头/数学/几何/符号/CJK 标点/全角 + CJK ${opts.cjk.toUpperCase()}
 * 字形: ${glyphCount} 个（字符集 ${coverage.requested} 个，仍缺 ${coverage.missing.length} 个）
 *
 * 重新生成:
 *   node tools/fontgen/build_font.mjs --cjk ${opts.cjk}${opts.fillFont ? ` --fillFont ${path.basename(opts.fillFont)}` : ''}
 ******************************************************************************/`;
    if (end < 0) return source;
    return header + source.slice(end + '******************************************************************************/'.length);
}

/* ------------------------------------------------------------ 预览 */

const SAMPLE_LINES = [
    'Korvo SoundPad 5x3',
    '等待 Windows 连接 · 已连接 · 锁定 / 解锁',
    '上一页  下一页  停止  1 / 3',
    '音效 笑声 掌声 开枪 爆炸 技能冷却 麦克风静音',
    'ABCabc0123 !@#$%^&*()[]{}<>?/\\|~`',
    '“引号”‘单引’—破折号…省略号《书名号》【方括号】',
    '←↑→↓ ★☆ ●○ ■□ ✓✔ ✕ ✖ ♪ ♫ ☀ ☁ ☂ ☃',
    '①②③ ⅓ ½ ² ³ ° ± × ÷ ≈ ≠ ≤ ≥ ∞',
];

function drawText(fontData, lines, scale) {
    const glyphs = new Map(fontData.glyphs.map(g => [g.code, g]));
    const lineHeight = Math.round(fontData.typoAscent - fontData.typoDescent + (fontData.typoLineGap || 0));
    const baseLine = Math.round(fontData.typoAscent);
    const width = 860;
    const pad = 10;
    const height = pad * 2 + lines.length * (lineHeight + 6);

    const img = new PNG({ width: width * scale, height: height * scale, fill: true });
    for (let i = 0; i < img.data.length; i += 4) {
        img.data[i] = 0x0b; img.data[i + 1] = 0x14; img.data[i + 2] = 0x20; img.data[i + 3] = 255;
    }

    lines.forEach((line, li) => {
        const baseline = pad + li * (lineHeight + 6) + baseLine;
        let pen = pad;
        for (const ch of line) {
            const cp = ch.codePointAt(0);
            const glyph = glyphs.get(cp);
            if (!glyph) { pen += Math.round(fontData.size / 2); continue; }
            for (let row = 0; row < glyph.bbox.height; row++) {
                for (let col = 0; col < glyph.bbox.width; col++) {
                    const value = glyph.pixels[row][col];
                    if (!value) continue;
                    const x = pen + glyph.bbox.x + col;
                    const y = baseline - (glyph.bbox.y + glyph.bbox.height - 1 - row);
                    if (x < 0 || y < 0 || x >= width || y >= height) continue;
                    for (let sy = 0; sy < scale; sy++) {
                        for (let sx = 0; sx < scale; sx++) {
                            const o = ((y * scale + sy) * width * scale + (x * scale + sx)) * 4;
                            const a = value / 255;
                            img.data[o] = Math.round(0x0b * (1 - a) + 0xf4 * a);
                            img.data[o + 1] = Math.round(0x14 * (1 - a) + 0xf7 * a);
                            img.data[o + 2] = Math.round(0x20 * (1 - a) + 0xfb * a);
                        }
                    }
                }
            }
            pen += Math.round(glyph.advanceWidth);
        }
    });

    return PNG.sync.write(img);
}

/* ------------------------------------------------------------ main */

const opts = parseArgs(process.argv);
const result = await generate(opts);

if (opts.preview) {
    fs.mkdirSync(path.dirname(path.resolve(opts.preview)), { recursive: true });
    fs.writeFileSync(path.resolve(opts.preview), drawText(result.fontData, SAMPLE_LINES, opts.scale));
}

const missingCjk = result.coverage.missing.filter(cp => cp >= 0x3400 && cp <= 0x9fff);
console.log(JSON.stringify({
    output: opts.output,
    font: path.basename(opts.font),
    fillFont: opts.fillFont ? path.basename(opts.fillFont) : null,
    size: opts.size,
    bpp: opts.bpp,
    cjk: opts.cjk,
    glyphs: result.glyphCount,
    requested: result.coverage.requested,
    filled: result.coverage.filled.length,
    missingTotal: result.coverage.missing.length,
    missingCjk: missingCjk.length,
    missingSample: result.coverage.missing.slice(0, 24).map(cp => 'U+' + cp.toString(16).toUpperCase()),
    fileKB: Math.round(result.bytes / 1024),
    binKB: result.binBytes ? Math.round(result.binBytes / 1024) : null,
    seconds: Math.round(result.elapsedMs / 1000),
    preview: opts.preview ? path.resolve(opts.preview) : null,
}, null, 2));
