import { test } from 'node:test';
import assert from 'node:assert/strict';
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';

const script = fileURLToPath(new URL('../../.github/scripts/provider-report.ps1', import.meta.url));

function report(t, xml, outcome) {
  const dir = mkdtempSync(join(tmpdir(), 'provider-report-'));
  t.after(() => rmSync(dir, { recursive: true, force: true }));
  const path = join(dir, 'sample.trx');
  const summary = join(dir, 'summary.md');
  writeFileSync(path, xml);
  const result = spawnSync('pwsh', ['-NoProfile', '-File', script, '-Path', path, '-Outcome', outcome], {
    encoding: 'utf8', env: { ...process.env, GITHUB_STEP_SUMMARY: summary },
  });
  if (result.error) throw result.error;
  return { ...result, summary: readFileSync(summary, 'utf8') };
}

function fixture(failures) {
  return `<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
    <Results>
      <UnitTestResult testName="Passed" outcome="Passed" />
      ${failures.map((message, i) => `<UnitTestResult testName="Lookup${i}(private)" outcome="Failed">
        <Output><ErrorInfo><Message>${message}</Message></ErrorInfo>
        <StdOut>private Live lookup: HTTP 503</StdOut></Output></UnitTestResult>`).join('')}
    </Results>
    <ResultSummary><Counters total="${failures.length + 1}" passed="1" failed="${failures.length}"/></ResultSummary>
  </TestRun>`;
}

test('diagnoses each failed lookup independently and never copies remote text', t => {
  const run = report(t, fixture([
    'Live lookup: HTTP 503', 'Live lookup: HTTP 429', 'Live lookup: Transport',
    'TUVIMA_TEST_TMDB_API_KEY must be injected by the live-provider workflow.',
    'Live lookup: HTTP 401', 'Live lookup: HTTP 404',
    'Assert.NotEmpty() Failure: private Live lookup: HTTP 503', 'Live lookup: Mixed or unknown failures',
  ]), 'failure');
  assert.equal(run.status, 0, run.stderr);
  assert.match(run.summary, /1 passed, 8 failed out of 9/);
  ['Provider error', 'Provider rate limit', 'Transport', 'Configuration', 'Access',
    'Possible regression', 'Possible regression', 'Possible regression'].forEach((category, i) =>
    assert.ok(run.summary.includes(`Lookup${i} — ${category}`), run.summary));
  assert.doesNotMatch(run.summary + run.stdout, /private|API_KEY/);
});

test('a completed run must agree with the test process', t => {
  const run = report(t, fixture([]), 'success');
  assert.equal(run.status, 0, run.stderr);
  assert.match(run.summary, /1 passed, 0 failed/);
  for (const xml of [fixture([]), '<TestRun/>', '<broken']) {
    const invalid = report(t, xml, 'failure');
    assert.notEqual(invalid.status, 0);
    assert.match(invalid.summary, /incomplete run/);
  }
});
