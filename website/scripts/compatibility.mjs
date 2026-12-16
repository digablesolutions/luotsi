import { execFileSync } from 'node:child_process';
import { writeFileSync } from 'node:fs';
import { pathToFileURL } from 'node:url';

const repo = 'digablesolutions/luotsi';
const hosts = [
  ['win-x64', 'Windows x64', 'Validate solution'],
  ['linux-x64', 'Linux x64', 'Validate Linux'],
  ['osx-arm64', 'Mac arm64', null],
  ['osx-x64', 'Mac Intel', null],
];

export function matrix(channel, ref, sha, run, jobs, now = Date.now()) {
  const stable = channel === 'Stable';
  const base = 'https://github.com/' + repo;
  const bound = run?.status === 'completed' && run.event === 'push' &&
    run.head_sha === sha && run.head_branch === ref && run.head_repository?.full_name === repo &&
    run.path === '.github/workflows/' + (stable ? 'release' : 'ci') + '.yml';
  const date = bound ? run.created_at.slice(0, 10) : null;
  const runUrl = bound ? base + '/actions/runs/' + run.id : null;

  function cell(name) {
    if (!name) return { status: 'Unavailable', url: null };
    const job = bound && jobs.find(j => j.name === name && j.run_id === run.id && j.head_sha === sha);
    if (!job) return { status: 'Unavailable', url: null };
    const url = runUrl + '/job/' + job.id;
    if (['failure', 'timed_out'].includes(job.conclusion)) return { status: 'Failed', url };
    if (run.conclusion !== 'success' || job.conclusion !== 'success' || job.status !== 'completed')
      return { status: 'Unverified', url };
    const age = now - Date.parse(run.created_at);
    return { status: age >= 0 && age <= 30 * 86400000 ? 'Passed' : 'Stale', url };
  }

  return {
    generated: new Date(now).toISOString().slice(0, 10),
    channel, ref, sha, date, runUrl, conclusion: bound ? run.conclusion : 'unavailable',
    rows: hosts.map(([rid, label, suite]) => ({
      label,
      checks: [
        cell(stable ? (rid === 'win-x64' ? 'Validate source' : null) : suite),
        cell((stable ? 'Package ' : 'Publish ') + rid),
        cell('native-archives / Run ' + rid + ' archive'),
        cell(!stable && rid === 'linux-x64' ? 'Android emulator proof' : null),
        cell(null), // Physical lab runs need independent binary and device provenance.
      ],
    })),
  };
}

function api(path) {
  return JSON.parse(execFileSync('gh', ['api', 'repos/' + repo + '/' + path], { encoding: 'utf8' }));
}

function collect(channel, ref, workflow) {
  const sha = execFileSync('gh', ['api', 'repos/' + repo + '/commits/' + encodeURIComponent(ref),
    '--jq', '.sha'], { encoding: 'utf8' }).trim();
  const query = new URLSearchParams({ event: 'push', head_sha: sha, per_page: '30' });
  const runs = api('actions/workflows/' + workflow + '.yml/runs?' + query).workflow_runs;
  const run = runs.find(r => r.head_branch === ref);
  const jobs = run?.status === 'completed' ? api('actions/runs/' + run.id + '/jobs?per_page=100').jobs : [];
  return matrix(channel, ref, sha, run, jobs);
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const results = [
    collect('Development', 'main', 'ci'),
    collect('Stable', api('releases/latest').tag_name, 'release'),
  ];
  writeFileSync(new URL('../src/components/compatibility.json', import.meta.url),
    JSON.stringify(results, null, 2) + '\n');
}
