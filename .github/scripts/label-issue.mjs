// Labels a new issue: Claude Haiku 5.5 reads the title and text, picks one area label from .github/labels.json (the ones marked `area`; an
// issue that has one keeps it) and says whether bug, parity and multiplayer fit, then looks for an earlier issue it repeats: a shortlist
// from the titles and opening words of the open and recently updated issues, then a verdict over their text. A repeat gets the
// `possible duplicate` label and one comment naming the earlier issue; a repeat of an issue closed as fixed gets `possible regression` and
// a comment naming the issue and its fix. The issue is the one the event opened, or each of ISSUES
// (space-separated numbers, from a run by hand); DRY_RUN=true prints what would change instead. ANTHROPIC_API_KEY, GITHUB_TOKEN,
// GITHUB_EVENT_PATH.
import { readFileSync } from 'node:fs';
import Anthropic from '@anthropic-ai/sdk';
import { betaZodOutputFormat } from '@anthropic-ai/sdk/helpers/beta/zod';
import { z } from 'zod';
import { all, api } from './github.mjs';

const labels = JSON.parse(readFileSync(new URL('../labels.json', import.meta.url), 'utf8'));
const areas = labels.filter((l) => l.area);
const duplicateLabel = 'possible duplicate';
const regressionLabel = 'possible regression';
const dryRun = process.env.DRY_RUN === 'true';
const client = new Anthropic();

// The earlier issues a repeat is looked for in: every open one and those updated in this many days.
const recentDays = 90;

const Topic = z.object({
  area: z.enum([...areas.map((a) => a.name), 'none']),
  bug: z.boolean(),
  parity: z.boolean(),
  multiplayer: z.boolean(),
});
const Shortlist = z.object({ candidates: z.array(z.number().int()) });
const Verdict = z.object({ duplicateOf: z.number().int().nullable() });

const about = 'MeitouClient is a C# reimplementation of the game Kenshi\'s engine. In-game feedback reports end with a details table (version, '
  + 'platform, session mode), the load order and attachments; the reporter\'s own text is above them.';
const topicSystem = `${about} Read the GitHub issue below and answer:\n`
  + '- area: the one area of the project it is about, from this list, or "none" when no area fits (a question, praise, a request about '
  + 'the project itself):\n'
  + areas.map((a) => `  - ${a.name}: ${a.description}`).join('\n') + '\n'
  + '- bug: true when it reports something that does not work as it should (a crash, a glitch, wrong behaviour); false for a feature '
  + 'request, a question or praise.\n'
  + '- parity: true when the reporter says or shows that the original Kenshi behaves differently.\n'
  + '- multiplayer: true when it is about playing together (hosting or joining, servers, other players, what they see of each other); '
  + 'false for a report merely sent from a multiplayer session about something that would happen alone too.';
const shortlistSystem = `${about} Below are a new issue and a list of earlier issues (number, state, labels, title, the `
  + 'start of the reporter\'s text). List the numbers of up to 8 earlier issues that may report the same problem or ask for the same thing, most likely first, or none. The same area or '
  + 'similar words are not enough: it has to be the same problem. List every earlier issue that fits, not only the first.';
const verdictSystem = `${about} Below are a new issue and earlier issues that may repeat it, each with its text. Answer the number of the `
  + 'earlier issue that reports the same problem or asks for the same thing (the same symptom in the same place, not merely the same '
  + 'area), or null when none clearly does: a wrong flag costs more than a missed one, so a related but different problem, or a title '
  + 'that only names the same thing (a character, an item, a window) with another symptom, is null. When several do, answer the one whose text describes the problem most closely; an earlier '
  + 'issue with no text of its own counts only when its title names the same symptom.';

const numbers = (process.env.ISSUES ?? '').split(/[\s,#]+/).filter(Boolean);
const issues = numbers.length
  ? await Promise.all(numbers.map((n) => api(`/repos/{repo}/issues/${n}`)))
  : [JSON.parse(readFileSync(process.env.GITHUB_EVENT_PATH, 'utf8')).issue];
const earlier = await recentIssues();
const left = [...issues];
try {
  for (; left.length; left.shift()) await triage(left[0]);
} catch (e) {
  // An account out of credit is no fault of the run: it ends with a warning. That is a billing error (402), or a bad request (400) known by its
  // text; any other error fails the run.
  const outOfCredit = e instanceof Anthropic.APIError && (e.status === 402 || (e.status === 400 && e.message.includes('credit balance is too low')));
  if (!outOfCredit) throw e;
  console.log(`::warning::The Anthropic account is out of credit; not fully labelled: ${left.map((i) => `#${i.number}`).join(', ')}.`);
}

/** Adds the issue's topic labels, then flags it when it repeats an earlier issue; one that reports nothing (thanks, praise) repeats none. */
async function triage(issue) {
  const topic = await addTopicLabels(issue);
  if (topic && topic.area === 'none' && !topic.bug) return;

  await flagDuplicate(issue);
}

/**
 * Adds the area (unless the issue has one) and the bug, parity and multiplayer labels the model says fit; never removes a label. Returns the
 * model's answer, or null.
 */
async function addTopicLabels(issue) {
  const topic = await ask(issue, topicSystem, issueText(issue, 20000), Topic, 'medium');
  if (!topic) return null;

  const has = labelNames(issue);
  const hasArea = areas.some((a) => has.has(a.name));
  const wanted = [
    !hasArea && topic.area !== 'none' ? topic.area : null,
    topic.bug ? 'bug' : null,
    topic.parity ? 'parity' : null,
    topic.multiplayer ? 'multiplayer' : null,
  ];
  const add = wanted.filter((name) => name && !has.has(name));

  console.log(`#${issue.number}: area ${topic.area}, bug ${topic.bug}, parity ${topic.parity}, multiplayer ${topic.multiplayer}.`);
  if (add.length) await write(`/repos/{repo}/issues/${issue.number}/labels`, { labels: add });
  return topic;
}

/**
 * Labels the issue a possible duplicate and names the earlier issue in a comment, once; a repeat of an issue closed as fixed is a possible
 * regression instead, its comment naming the fix.
 */
async function flagDuplicate(issue) {
  const has = labelNames(issue);
  if (has.has(duplicateLabel) || has.has(regressionLabel)) return;

  const original = await duplicateOf(issue);
  if (!original) {
    console.log(`#${issue.number}: no earlier issue it repeats.`);
    return;
  }

  const fixed = original.state_reason === 'completed';
  const body = fixed ? await regressionComment(original) : `Possible duplicate of #${original.number}.`;
  console.log(`#${issue.number}: ${body}`);
  await write(`/repos/{repo}/issues/${issue.number}/labels`, { labels: [fixed ? regressionLabel : duplicateLabel] });
  await write(`/repos/{repo}/issues/${issue.number}/comments`, { body });
}

/** The comment on a repeat of a fixed issue: the issue and the commit that closed it, when a commit did. */
async function regressionComment(original) {
  const events = await all(`/repos/{repo}/issues/${original.number}/timeline`);
  const closing = events.filter((e) => e.event === 'closed' && e.commit_id).at(-1);
  const fix = closing ? `fixed in ${closing.commit_id.slice(0, 9)}` : 'closed as fixed';
  return `Reports the same problem as #${original.number}, ${fix}; possible regression.`;
}

/** The earlier issue the issue repeats, or null: the shortlist from titles, then the verdict over their text. */
async function duplicateOf(issue) {
  const before = earlier.filter((e) => e.number < issue.number);
  const listed = new Map(before.map((e) => [e.number, e]));
  const lines = before.map(titleLine).join('\n');
  const listing = `# New issue\n\n${issueText(issue, 3000)}\n\n# Earlier issues\n\n${lines}`;
  const shortlist = await ask(issue, shortlistSystem, listing, Shortlist, 'medium');
  const candidates = [...new Set(shortlist?.candidates ?? [])].filter((n) => listed.has(n)).slice(0, 8);
  if (!candidates.length) return null;

  console.log(`#${issue.number}: shortlist ${candidates.map((n) => `#${n}`).join(' ')}.`);

  const texts = candidates.map((n) => `## Earlier issue #${n} (${listed.get(n).state})\n\n${issueText(listed.get(n), 3000)}`).join('\n\n');
  const compared = `# New issue\n\n${issueText(issue, 6000)}\n\n# Earlier issues\n\n${texts}`;
  const verdict = await ask(issue, verdictSystem, compared, Verdict, 'high');

  // The answer comes from untrusted issue text, so only a number from the shortlist counts.
  return candidates.includes(verdict?.duplicateOf) ? listed.get(verdict.duplicateOf) : null;
}

/** Every open issue and every issue updated in the last recentDays, without pull requests. */
async function recentIssues() {
  const since = new Date(Date.now() - recentDays * 86_400_000).toISOString();
  const found = new Map();
  for (const path of ['/repos/{repo}/issues?state=open', `/repos/{repo}/issues?state=all&since=${since}`]) {
    for (const i of await all(path)) if (!i.pull_request) found.set(i.number, i);
  }
  return [...found.values()].sort((a, b) => b.number - a.number);
}

/** One line of the shortlist's list: number, state, labels, title and the start of the reporter's text. */
function titleLine(issue) {
  const names = [...labelNames(issue)].join(', ');
  const excerpt = reporterText(issue).replace(/\s+/g, ' ').slice(0, 160);
  return `#${issue.number} [${issue.state}${names ? `; ${names}` : ''}] ${issue.title}${excerpt ? ` | ${excerpt}` : ''}`;
}

/** The reporter's own words: a feedback issue's text above its details table, without the form's empty-text placeholder. */
function reporterText(issue) {
  const body = issue.body ?? '';
  const table = body.indexOf('\n| Meitou version');
  const text = table < 0 ? body : body.slice(0, table);
  return text.replace('_No description._', '').trim();
}

/** The issue's title and text, the text cut to the given length to keep requests small: the title and the start say what it is about. */
function issueText(issue, length) {
  return `${issue.title}\n\n${(issue.body ?? '').slice(0, length)}`;
}

/** The names of the issue's labels. */
function labelNames(issue) {
  return new Set(issue.labels.map((l) => l.name));
}

/** Sends a POST, or prints it on a dry run. */
async function write(path, body) {
  if (dryRun) {
    console.log(`  would POST ${path.replace('{repo}/', '')} ${JSON.stringify(body)}`);
    return;
  }
  await api(path, { method: 'POST', body });
}

/** The model's answer in the given schema, or null when it gives none. */
async function ask(issue, system, text, schema, effort) {
  const response = await client.beta.messages.stream({
    model: 'claude-haiku-5-5',
    max_tokens: 4000,
    system,
    messages: [{ role: 'user', content: text }],
    output_config: { effort, format: betaZodOutputFormat(schema) },
  }).finalMessage();

  // Haiku has no server-side fallback: a classifier refusal skips that step, it does not fail the run.
  if (response.stop_reason !== 'end_turn') {
    console.log(`#${issue.number}: stop_reason ${response.stop_reason}.`);
    return null;
  }
  return schema.parse(JSON.parse(response.content.filter((b) => b.type === 'text').map((b) => b.text).join('')));
}
