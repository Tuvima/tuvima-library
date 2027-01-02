// Original, offline fixtures. Keep expected results outside the import directory.
import { createHash } from 'node:crypto';
import { mkdirSync, writeFileSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { crc32, deflateSync } from 'node:zlib';
import { createZip } from './lib/zip.mjs';

const sequence = (n, fn) => Array.from({ length: n }, (_, i) => fn(i + 1));
const part = (name, text) => ({ name, data: Buffer.from(text), store: true });
const xhtml = body => `<html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops"><head><title>Tide Ledger</title></head><body>${body}</body></html>`;
const line = 'The silver key turned twice in the tide clock.';
const refrain = 'The lantern went dark.';
const mentions = [2, 60, 119, 219];

function book(language, revised) {
    const french = language === 'fr';
    const title = french ? 'Le registre des marées' : 'Tide Ledger';
    const id = revised ? 'revised' : language;
    const sections = sequence(240, n => {
        const words = french ? 'Les vagues effaçaient les chiffres sur la digue. ' :
            'The waves slowly erased the numbers chalked on the seawall. ';
        const name = mentions.includes(n) ? (french ? 'Élise Morel répondit quand le bateau arriva à Port Lune. ' : 'Élise Morel replied as the boat arrived in Port Lune. ') : '';
        const key = n !== 60 ? '' : french ? 'La clé argentée tourna deux fois dans l’horloge des marées.' :
            revised ? 'The <em>silver key</em> turned twice in the tide clock.' : line;
        const echo = [12, 86].includes(n) ? (french ? 'La lanterne s’éteignit.' : refrain) : '';
        return `<p id="log-${n}">${n}. ${name}${key}${echo} ${words.repeat(22)}</p>`;
    });
    if (revised) sections.unshift('<p>Foreword to the second edition.</p>');
    return createZip([
        part('mimetype', 'application/epub+zip'),
        part('META-INF/container.xml', '<container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="content.opf" media-type="application/oebps-package+xml"/></rootfiles></container>'),
        part('content.opf', `<package version="3.0" unique-identifier="uid" xmlns="http://www.idpf.org/2007/opf">
<metadata xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:title>${title}</dc:title><dc:creator>Mira Lake</dc:creator>
<dc:language>${language}</dc:language><dc:identifier id="uid">urn:example:tide-ledger-${id}</dc:identifier>
<meta property="dcterms:modified">2026-01-01T00:00:00Z</meta></metadata>
<manifest><item id="nav" properties="nav" href="nav.xhtml" media-type="application/xhtml+xml"/>
<item id="notice" href="notice.xhtml" media-type="application/xhtml+xml"/>
<item id="logs" href="logs.xhtml" media-type="application/xhtml+xml"/></manifest>
<spine><itemref idref="notice"/><itemref idref="logs"/></spine></package>`),
        part('nav.xhtml', xhtml(`<nav epub:type="toc"><ol><li><a href="logs.xhtml">${title}</a></li></ol></nav>`)),
        part('notice.xhtml', xhtml(`<h1>${title}</h1><p>Copyright 2026 Mira Lake</p>` +
            (french ? '<p>Traduit par Camille Rivière</p><p>Titre original : Tide Ledger</p>' : ''))),
        part('logs.xhtml', xhtml(`<section><div>${sections.join('')}</div></section>`)),
    ]);
}

// A monochrome page counter, legible after scaling and on e-ink.
function page(n) {
    const uint = v => { const b = Buffer.alloc(4); b.writeUInt32BE(v); return b; };
    const chunk = (name, bytes) => {
        const payload = Buffer.concat([Buffer.from(name), bytes]);
        return Buffer.concat([uint(bytes.length), payload, uint(crc32(payload))]);
    };
    const glyphs = [0x7b6f, 0x2492, 0x73e7, 0x73cf, 0x5bc9, 0x79cf, 0x79ef, 0x7249, 0x7bef, 0x7bcf];
    const rows = Buffer.alloc(385 * 512, 255);
    for (let y = 0; y < 512; y++) rows[y * 385] = 0;
    Array.from(String(n).padStart(3, '0')).forEach((digit, i) => {
        for (let y = 0; y < 150; y++) for (let x = 0; x < 90; x++) {
            const bit = 14 - Math.floor(y / 30) * 3 - Math.floor(x / 30);
            if (glyphs[digit] & (1 << bit)) rows[(y + 181) * 385 + 28 + 120 * i + x] = 0;
        }
    });
    return { name: String(n).padStart(3, '0') + '.png', data: Buffer.concat([
        Buffer.from('89504e470d0a1a0a', 'hex'),
        chunk('IHDR', Buffer.concat([uint(384), uint(512), Buffer.from([8, 0, 0, 0, 0])])),
        chunk('IDAT', deflateSync(rows)), chunk('IEND', Buffer.alloc(0)),
    ]) };
}

function pdf(count) {
    const objects = ['<< /Type /Catalog /Pages 2 0 R >>',
        `<< /Type /Pages /Count ${count} /Kids [${sequence(count, i => (2 * i + 2) + ' 0 R').join(' ')}] >>`,
        '<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>'];
    for (let i = 1; i <= count; i++) {
        const content = `BT /F1 22 Tf 48 700 Td (Tide Ledger - Page ${i}) Tj ET\n`;
        objects.push(`<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R >> >> /Contents ${2 * i + 3} 0 R >>`,
            `<< /Length ${content.length} >>\nstream\n${content}endstream`);
    }
    let text = '%PDF-1.4\n';
    let table = '0000000000 65535 f \n';
    objects.forEach((body, i) => {
        table += String(text.length).padStart(10, '0') + ' 00000 n \n';
        text += `${i + 1} 0 obj\n${body}\nendobj\n`;
    });
    const size = objects.length + 1;
    return Buffer.from(text + `xref\n0 ${size}\n${table}trailer\n<< /Size ${size} /Root 1 0 R >>\nstartxref\n${text.length}\n%%EOF\n`);
}

export function sample() {
    const pages = 128;
    const files = new Map([
        ['Ledger.epub', book('en', false)],
        ['Ledger-revised.epub', book('en', true)],
        ['Registre.epub', book('fr', false)],
        ['Counter.cbz', createZip(sequence(pages, page))],
        ['Counter.pdf', pdf(pages)],
    ]);
    const hashes = Object.fromEntries(Array.from(files, ([name, data]) =>
        [name, createHash('sha256').update(data).digest('hex')]));
    return { files, expected: { hashes, pages, character: 'Élise Morel', mentions,
        key: { line, log: 60 }, ambiguous: { refrain, logs: [12, 86] } } };
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
    if (process.argv.length !== 3) throw new Error('Usage: node tools/reading-sample.mjs NEW_DIRECTORY');
    const dir = resolve(process.argv[2]);
    mkdirSync(dir);
    mkdirSync(join(dir, 'media'));
    const { files, expected } = sample();
    for (const [name, bytes] of files) writeFileSync(join(dir, 'media', name), bytes, { flag: 'wx' });
    writeFileSync(join(dir, 'expected.json'), JSON.stringify(expected, null, 2), { flag: 'wx' });
}
