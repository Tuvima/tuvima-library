import assert from 'node:assert/strict';
import test from 'node:test';
import { sample } from '../../tools/reading-sample.mjs';
import { readZip } from '../../tools/lib/zip.mjs';

test('offline copies expose shifted, repeated and translated text and fixed page counters', () => {
    const { files, expected } = sample();
    assert.equal(new Set(Object.values(expected.hashes)).size, files.size);
    for (const [name, bytes] of files) {
        if (!name.endsWith('.epub')) continue;
        assert.equal(bytes.readUInt16LE(8), 0);
        const entries = readZip(bytes);
        assert.equal(entries[0].name, 'mimetype');
        const text = entries.find(e => e.name === 'logs.xhtml').data.toString();
        const logs = [...text.matchAll(/<p id="log-(\d+)">(.*?)<\/p>/g)];
        assert.equal(logs.length, 240);
        const at = phrase => logs.filter(m => m[2].replaceAll('<em>', '').replaceAll('</em>', '').includes(phrase)).map(m => Number(m[1]));
        assert.deepEqual(at(expected.character), expected.mentions);
        if (name === 'Registre.epub') {
            assert.deepEqual(at('clé argentée'), [60]);
        } else {
            assert.ok(bytes.length > 256 * 1024);
            assert.deepEqual(at(expected.key.line), [expected.key.log]);
            assert.deepEqual(at(expected.ambiguous.refrain), expected.ambiguous.logs);
            assert.equal(text.includes('Foreword'), name.includes('revised'));
        }
    }
    const comic = readZip(files.get('Counter.cbz'));
    assert.equal(comic.length, expected.pages);
    assert.equal(comic[99].name, '100.png');
    assert.equal(new Set(comic.map(p => p.data.toString('base64'))).size, expected.pages);
    const pdf = files.get('Counter.pdf').toString();
    assert.equal(pdf.match(/\/Type \/Page /g).length, expected.pages);
    assert.ok(pdf.slice(Number(pdf.match(/startxref\s+(\d+)/)[1])).startsWith('xref'));
});
