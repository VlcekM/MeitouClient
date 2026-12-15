// Creates or updates the labels in .github/labels.json (kept by hand; label-issue.mjs reads it, `area` marks the area labels, which GitHub
// is not sent). Labels not in the file are left alone.
import { readFileSync } from 'node:fs';
import { all, api } from './github.mjs';

const wanted = JSON.parse(readFileSync(new URL('../labels.json', import.meta.url), 'utf8'));
const have = new Map((await all('/repos/{repo}/labels')).map((l) => [l.name, l]));
for (const { name, color, description } of wanted) {
  const old = have.get(name);
  if (!old) {
    await api('/repos/{repo}/labels', { method: 'POST', body: { name, color, description } });
    console.log(`created ${name}`);
  } else if (old.color !== color || (old.description ?? '') !== description) {
    await api(`/repos/{repo}/labels/${encodeURIComponent(name)}`, { method: 'PATCH', body: { color, description } });
    console.log(`updated ${name}`);
  }
}
