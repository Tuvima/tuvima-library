import test from 'node:test';
import assert from 'node:assert/strict';
import { existsSync, readFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { basename, join } from 'node:path';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const script = fileURLToPath(new URL('../smoke/New-IsolatedEngineDashboardSmoke.ps1', import.meta.url));

// Builds the disposable fixture only (no -Start), so nothing is launched.
test('smoke fixture is created with a library for every synthetic media type', () => {
    const result = spawnSync('pwsh', ['-NoProfile', '-File', script], { encoding: 'utf8', timeout: 60000 });
    assert.equal(result.status, 0, result.stdout + result.stderr);
    const printed = /^Smoke fixture: (.+)$/m.exec(result.stdout);
    assert.ok(printed, result.stdout);
    const root = printed[1].trim();
    assert.ok(basename(root).startsWith('tuvima-smoke-') && root.startsWith(join(tmpdir(), 'tuvima-smoke-')), root);
    try {
        const read = path => JSON.parse(readFileSync(join(root, 'config', path), 'utf8'));
        const kinds = new Map(read('library_kinds.json').kinds.map(kind => [kind.key, kind.area]));
        const { libraries } = read('libraries.json');
        assert.deepEqual(libraries.map(library => library.category).sort(), ['Audiobooks', 'Books', 'Movies', 'Music', 'TV']);
        const seedSource = readFileSync(script, 'utf8');
        for (const library of libraries) {
            assert.equal(library.area, kinds.get(library.kind_key), library.name);
            assert.ok(seedSource.includes(library.id), library.name);
            for (const source of library.sources) {
                assert.match(source.id, /^[0-9a-f-]{36}$/);
                assert.equal(source.access_mode, 'read_only');
                assert.ok(source.path.startsWith(root) && existsSync(source.path), source.path);
            }
        }
        assert.equal(read('ai.json').dev_skip_download, true);
    } finally {
        rmSync(root, { recursive: true, force: true });
    }
});
