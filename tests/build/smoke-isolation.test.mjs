import test from 'node:test';
import assert from 'node:assert/strict';
import { chmodSync, existsSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { createServer } from 'node:net';
import { tmpdir } from 'node:os';
import { delimiter, join } from 'node:path';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const script = fileURLToPath(new URL('../smoke/New-IsolatedEngineDashboardSmoke.ps1', import.meta.url));

const freePort = () => new Promise((resolve, reject) => {
    const server = createServer();
    server.once('error', reject);
    server.listen(0, '127.0.0.1', () => {
        const { port } = server.address();
        server.close(() => resolve(port));
    });
});

// Stands in for `dotnet <app>.dll`: records the settings the app was given and answers its health check.
const fakeDotnet = `#!/usr/bin/env node
const { writeFileSync } = require('node:fs');
const { basename, join } = require('node:path');
const name = basename(process.argv[2], '.dll');
writeFileSync(join(process.env.SMOKE_RECORD_DIR, name + '.json'), JSON.stringify(process.env));
require('node:http').createServer((_, response) => response.end('ok'))
    .listen(Number(new URL(process.env.ASPNETCORE_URLS).port), '127.0.0.1');
setTimeout(() => process.exit(0), 60000);
`;

// Windows starts the built executables directly, so the stand-in only works elsewhere (CI runs this on Linux).
test('smoke apps never receive the shared data folder, AI runtimes or secrets key', { skip: process.platform === 'win32' }, async () => {
    const directory = mkdtempSync(join(tmpdir(), 'tuvima-isolation-test-'));
    try {
        writeFileSync(join(directory, 'dotnet'), fakeDotnet);
        chmodSync(join(directory, 'dotnet'), 0o755);
        const shared = join(directory, 'real-shared-data');
        const result = spawnSync('pwsh', ['-NoProfile', '-File', script, '-Start',
            '-EnginePort', String(await freePort()), '-DashboardPort', String(await freePort())], {
            encoding: 'utf8',
            timeout: 120000,
            env: {
                ...process.env,
                PATH: directory + delimiter + process.env.PATH,
                SMOKE_RECORD_DIR: directory,
                TUVIMA_DATA_DIR: shared,
                TUVIMA_AI_RUNTIME_DIR: join(shared, 'runtimes'),
                TUVIMA_SECRETS_KEY: 'not-a-real-key',
                TUVIMA_SECRETS_KEY_FILE: join(shared, 'root.key'),
                TUVIMA_PROVIDER_ANSWERS_MODE: 'record',
                TUVIMA_PROVIDER_ANSWERS_DIR: join(shared, 'answers'),
                TUVIMA_PROXY_PORT: '5999',
            },
        });
        assert.equal(result.status, 0, result.stdout + result.stderr);
        const root = /^Smoke fixture: (.+)$/m.exec(result.stdout)[1].trim();
        for (const app of ['MediaEngine.Api', 'MediaEngine.Web']) {
            const env = JSON.parse(readFileSync(join(directory, app + '.json'), 'utf8'));
            for (const name of ['TUVIMA_DATA_DIR', 'TUVIMA_AI_RUNTIME_DIR', 'TUVIMA_CONFIG_DIR', 'TUVIMA_DATA_PROTECTION_DIR',
                'TUVIMA_DB_PATH', 'TUVIMA_LIBRARY_ROOT', 'TUVIMA_MODELS_DIR', 'TUVIMA_BACKUP_DIR', 'TUVIMA_LOG_DIR']) {
                assert.ok(env[name]?.startsWith(root), `${app} ${name}=${env[name]}`);
            }
            for (const name of ['TUVIMA_SECRETS_KEY', 'TUVIMA_SECRETS_KEY_FILE', 'TUVIMA_PROVIDER_ANSWERS_MODE',
                'TUVIMA_PROVIDER_ANSWERS_DIR', 'TUVIMA_PROXY_PORT']) {
                assert.equal(env[name], undefined, `${app} ${name}`);
            }
        }
        assert.ok(!existsSync(root), 'the fixture is removed when -Keep is not used');
        assert.ok(!existsSync(shared));
    } finally {
        rmSync(directory, { recursive: true, force: true });
    }
});
