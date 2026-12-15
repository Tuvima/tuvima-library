import { test } from 'node:test';
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const launcher = fileURLToPath(new URL('../../tools/Start-TuvimaApp.ps1', import.meta.url));

test('Engine launch only requires a free HTTPS port when a development certificate is available', () => {
    // Load just the two decisions under test. Never start apps or change the machine certificate store.
    const check = String.raw`
        $ErrorActionPreference = 'Stop'
        $errors = $null
        $ast = [Management.Automation.Language.Parser]::ParseFile($env:TEST_LAUNCHER, [ref]$null, [ref]$errors)
        if ($errors) { throw $errors[0] }
        foreach ($name in 'Set-TuvimaEngineUrls', 'Wait-ForTuvimaPortRelease') {
            $definition = $ast.Find({ param($node)
                $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name
            }, $true)
            . ([scriptblock]::Create($definition.Extent.Text))
        }

        function dotnet {
            $script:commands += $args -join ' '
            $global:LASTEXITCODE = $script:result
        }
        function Test-TcpPortOpen([int]$Port) {
            $script:ports += $Port
            return $false
        }

        foreach ($case in 'missing', 'valid', 'samples') {
            $commands = @()
            $ports = @()
            $TestMedia = if ($case -eq 'samples') { 'books' } else { '' }
            $result = if ($case -eq 'missing') { 6 } else { 0 }
            Set-TuvimaEngineUrls
            Wait-ForTuvimaPortRelease
            $expected = if ($TestMedia) { '' } else { 'dev-certs https --check' }
            if (($commands -join ',') -ne $expected) { throw "Unexpected certificate command in $case" }
            $expectedUrls = 'http://localhost:61495'
            $expectedPorts = '61495,5016'
            if ($case -eq 'valid') {
                $expectedUrls = "https://localhost:61494;$expectedUrls"
                $expectedPorts = "61494,$expectedPorts"
            }
            if ($env:ASPNETCORE_URLS -ne $expectedUrls -or ($ports -join ',') -ne $expectedPorts) {
                throw "Wrong listeners in $case - $env:ASPNETCORE_URLS ($ports)"
            }
        }
    `;
    const result = spawnSync('pwsh', ['-NoProfile', '-NonInteractive', '-Command', check], {
        encoding: 'utf8', env: { ...process.env, TEST_LAUNCHER: launcher },
    });
    assert.equal(result.status, 0, result.error?.message ?? result.stderr + result.stdout);
});
