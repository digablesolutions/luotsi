import test from 'node:test';
import assert from 'node:assert/strict';
import { matrix } from './compatibility.mjs';

const now = Date.parse('2026-12-16T00:00:00Z');
const run = {
  status: 'completed', conclusion: 'success', id: 8, head_sha: 'abc', head_branch: 'main',
  event: 'push', path: '.github/workflows/ci.yml', created_at: '2026-12-15T00:00:00Z',
  head_repository: { full_name: 'digablesolutions/luotsi' },
};
const job = { id: 17, run_id: 8, head_sha: 'abc', name: 'Validate Linux', status: 'completed', conclusion: 'success' };
const result = (source, jobs) => matrix('Development', 'main', 'abc', source, jobs, now).rows[1].checks;

test('only a matching host test can establish a host pass', () => {
  const checks = result(run, [job]);
  assert.equal(checks[0].status, 'Passed');
  assert.match(checks[0].url, /runs\/8\/job\/17$/);
  assert.ok(checks.slice(1).every(c => c.status === 'Unavailable'));
});

test('missing, mismatched and failed evidence cannot pass', () => {
  for (const source of [null, { ...run, conclusion: 'failure' }, { ...run, status: 'in_progress' },
    { ...run, head_branch: 'other' }, { ...run, head_repository: { full_name: 'other/luotsi' } },
    { ...run, path: '.github/workflows/release.yml' }, { ...run, head_sha: 'def' }, { ...run, event: 'pull_request' }]) {
    assert.ok(result(source, [job]).every(c => c.status !== 'Passed'));
  }
  assert.equal(result(run, [])[0].status, 'Unavailable');
  assert.equal(result(run, [{ ...job, run_id: 7 }])[0].status, 'Unavailable');
  assert.equal(result(run, [{ ...job, conclusion: 'failure' }])[0].status, 'Failed');
  assert.equal(result(run, [{ ...job, conclusion: 'skipped' }])[0].status, 'Unverified');
  assert.equal(result({ ...run, created_at: '2026-01-01' }, [job])[0].status, 'Stale');
});

test('stable uses a tag push and cannot borrow development evidence', () => {
  const release = { ...run, head_branch: 'v1', path: '.github/workflows/release.yml' };
  const jobs = [{ ...job, name: 'Validate source' }, { ...job, name: 'Package linux-x64' }];
  const stable = source => matrix('Stable', 'v1', 'abc', source, jobs, now).rows;
  assert.equal(stable(release)[0].checks[0].status, 'Passed');
  assert.equal(stable(release)[1].checks[1].status, 'Passed');
  assert.equal(stable(release)[1].checks[2].status, 'Unavailable');
  assert.ok(stable(run).every(row => row.checks.every(c => c.status !== 'Passed')));
});
