#!/usr/bin/env node
/*
 * 用真实字库位图渲染一张 800×480 的界面模拟图。
 *
 * 目的不是"画效果图"，而是拿 lv_font_conv 实际写进 C 数组的 4bpp 像素，
 * 按固件里的坐标摆一遍，检查换字体后标签会不会溢出、基线会不会跳。
 *
 * 用法：node render_screen.mjs --out ../../artifacts/screen-preview.png
 */

import fs from 'node:fs';
import path from 'node:path';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';

const require = createRequire(import.meta.url);
const lvRequire = createRequire(require.resolve('lv_font_conv/package.json'));
const collectFontData = require('lv_font_conv/lib/collect_font_data');
const { PNG } = lvRequire('pngjs');

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const FONT = 'C:/Windows/Fonts/HarmonyOS_Sans_SC_Regular.ttf';
const FILL = 'C:/Windows/Fonts/NotoSansSC-VF.ttf';
const SIZE = 16;

const W = 800;
const H = 480;

const TITLE = 'Korvo SoundPad · 默认方案 · 主页面';
const STATUS = '已连接';
const PAGE = '1 / 3';
const FOOTER = ['上一页', '下一页', '停止', '锁定'];
const LABELS = ['掌声', '笑声', '开枪', '爆炸', '技能冷却', '麦克风静音', '战歌', '嘲讽', '得逞',
                '撤退', '进攻', '集合', 'GG', '上号', '暂停'];

const ALL_TEXT = [TITLE, STATUS, PAGE, ...FOOTER, ...LABELS, '等待 Windows 连接', '—'].join('');
const SYMBOLS = [...new Set(ALL_TEXT)].join('');

async function loadGlyphs() {
    const data = await collectFontData({
        font: [
            { source_path: FONT, source_bin: fs.readFileSync(FONT), ranges: [{ symbols: SYMBOLS }] },
            { source_path: FILL, source_bin: fs.readFileSync(FILL), ranges: [{ symbols: SYMBOLS }] },
        ],
        size: SIZE,
        bpp: 4,
        no_kerning: true,
        no_compress: true,
        lcd: false,
        use_color_info: false,
    });
    return {
        glyphs: new Map(data.glyphs.map(g => [g.code, g])),
        ascent: Math.round(data.typoAscent),
        descent: Math.round(data.typoDescent),
    };
}

function hex(color) {
    return [(color >> 16) & 0xff, (color >> 8) & 0xff, color & 0xff];
}

function fillRect(img, x, y, w, h, color) {
    const [r, g, b] = hex(color);
    for (let yy = Math.max(0, y); yy < Math.min(H, y + h); yy++) {
        for (let xx = Math.max(0, x); xx < Math.min(W, x + w); xx++) {
            const o = (yy * W + xx) * 4;
            img.data[o] = r; img.data[o + 1] = g; img.data[o + 2] = b; img.data[o + 3] = 255;
        }
    }
}

function roundRect(img, x, y, w, h, radius, color, borderColor, borderWidth) {
    const [r, g, b] = hex(color);
    const [br, bg, bb] = hex(borderColor ?? color);
    const bw = borderWidth ?? 0;
    for (let yy = y; yy < y + h; yy++) {
        for (let xx = x; xx < x + w; xx++) {
            // 圆角判断：角落区域按到圆心的距离裁切
            let inside = true;
            const cx = xx < x + radius ? x + radius : (xx >= x + w - radius ? x + w - radius - 1 : xx);
            const cy = yy < y + radius ? y + radius : (yy >= y + h - radius ? y + h - radius - 1 : yy);
            if ((xx < x + radius || xx >= x + w - radius) && (yy < y + radius || yy >= y + h - radius)) {
                const dx = xx - cx;
                const dy = yy - cy;
                inside = dx * dx + dy * dy <= radius * radius;
            }
            if (!inside) continue;

            let onBorder = false;
            if (bw > 0) {
                const outer = (xx - x >= bw && xx < x + w - bw && yy - y >= bw && yy < y + h - bw);
                onBorder = !outer;
            }
            const o = (yy * W + xx) * 4;
            if (onBorder) { img.data[o] = br; img.data[o + 1] = bg; img.data[o + 2] = bb; }
            else { img.data[o] = r; img.data[o + 1] = g; img.data[o + 2] = b; }
            img.data[o + 3] = 255;
        }
    }
}

function textWidth(font, text) {
    let width = 0;
    for (const ch of text) {
        const glyph = font.glyphs.get(ch.codePointAt(0));
        width += glyph ? Math.round(glyph.advanceWidth) : Math.round(SIZE / 2);
    }
    return width;
}

function drawText(img, font, text, x, baseline, color, align = 'left') {
    let pen = x;
    if (align === 'center') pen = x - Math.round(textWidth(font, text) / 2);
    if (align === 'right') pen = x - textWidth(font, text);
    const [r, g, b] = hex(color);

    for (const ch of text) {
        const glyph = font.glyphs.get(ch.codePointAt(0));
        if (!glyph) { pen += Math.round(SIZE / 2); continue; }
        for (let row = 0; row < glyph.bbox.height; row++) {
            for (let col = 0; col < glyph.bbox.width; col++) {
                const value = glyph.pixels[row][col];
                if (!value) continue;
                const px = pen + glyph.bbox.x + col;
                const py = baseline - (glyph.bbox.y + glyph.bbox.height - 1 - row);
                if (px < 0 || py < 0 || px >= W || py >= H) continue;
                const o = (py * W + px) * 4;
                const a = value / 255;
                img.data[o] = Math.round(img.data[o] * (1 - a) + r * a);
                img.data[o + 1] = Math.round(img.data[o + 1] * (1 - a) + g * a);
                img.data[o + 2] = Math.round(img.data[o + 2] * (1 - a) + b * a);
            }
        }
        pen += Math.round(glyph.advanceWidth);
    }
}

const font = await loadGlyphs();
const img = new PNG({ width: W, height: H });
fillRect(img, 0, 0, W, H, 0x0b1420);

// 头部
fillRect(img, 0, 0, 800, 56, 0x111b29);
drawText(img, font, TITLE, 17, 9 + font.ascent, 0xf4f7fb);
drawText(img, font, STATUS, 783, 9 + font.ascent, 0x63d5b4, 'right');

// 5×3 按键
LABELS.forEach((label, slot) => {
    const col = slot % 5;
    const row = Math.floor(slot / 5);
    const x = 17 + col * (146 + 9);
    const y = 66 + row * (102 + 8);
    roundRect(img, x, y, 146, 102, 15, 0x26364a, 0x34445a, 1);
    // 未配置图标时，标签位于 bottom_mid 上方 26px 处
    drawText(img, font, label, x + 73, y + 102 - 26 - font.descent, 0xf4f7fb, 'center');
});

// 底部
fillRect(img, 0, 408, 800, 72, 0x111b29);
const button = (x, w, text) => {
    roundRect(img, x, 408 + 8, w, 40, 10, 0x243247);
    drawText(img, font, text, x + w / 2, 408 + 8 + 20 + font.ascent / 2 - 3, 0xf4f7fb, 'center');
};
button(17, 82, FOOTER[0]);
button(108, 82, FOOTER[1]);
drawText(img, font, PAGE, 395, 408 + 19 + font.ascent, 0x9aa7b8, 'center');
button(596, 82, FOOTER[2]);
button(687, 96, FOOTER[3]);

const out = process.argv.includes('--out')
    ? process.argv[process.argv.indexOf('--out') + 1]
    : path.resolve(__dirname, '../../artifacts/screen-preview.png');
fs.mkdirSync(path.dirname(path.resolve(out)), { recursive: true });
fs.writeFileSync(path.resolve(out), PNG.sync.write(img));
console.log(JSON.stringify({ out: path.resolve(out), glyphs: font.glyphs.size, ascent: font.ascent, descent: font.descent }, null, 2));
