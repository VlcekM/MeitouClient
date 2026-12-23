// Keeps a Discord channel's FAQ index in step with the wiki's "Frequently asked questions" page: every question becomes a link to
// its own spot on the page, grouped by the page's sections, posted by the bot and edited in place whenever the page changes.
// Usage: node faq-feed.mjs <path to Frequently-asked-questions.md>
// Environment: BOT_TOKEN, CHANNEL (the FAQ channel's id), FAQ_URL (the page's address). Without BOT_TOKEN or CHANNEL it only prints
// the messages it would post (a dry run). The bot's index messages are the ones carrying FOOTER; it edits those, posts any extra
// message the index needs and deletes surplus ones, and leaves everything else in the channel alone.
import { readFileSync, appendFileSync } from 'node:fs';

const FOOTER = 'Updated automatically from the wiki';
const LIMITS = { description: 4096, embeds: 10, total: 6000, content: 2000 };
const pageUrl = process.env.FAQ_URL ?? 'https://github.com/VlcekM/MeitouClient/wiki/Frequently-asked-questions';

/** GitHub's heading anchor: lower case, punctuation dropped, spaces to hyphens, a repeated anchor numbered -1, -2, ... */
function anchors(titles) {
  const seen = new Map();
  return titles.map(t => {
    const a = t.trim().toLowerCase().replace(/[^\p{L}\p{M}\p{N}\p{Pc}\- ]/gu, '').replace(/ /g, '-');
    const n = seen.get(a) ?? 0;
    seen.set(a, n + 1);
    return n === 0 ? a : `${a}-${n}`;
  });
}

/** The page's sections (## headings, the contents list left out) with their questions (### headings) and each question's anchor. */
function sections(markdown) {
  const headings = [];
  let fenced = false;
  for (const line of markdown.replace(/\r\n/g, '\n').split('\n')) {
    if (/^\s*(```|~~~)/.test(line)) fenced = !fenced;
    const m = !fenced && /^(#{1,6})\s+(.+?)\s*#*\s*$/.exec(line);
    if (m) headings.push({ level: m[1].length, title: m[2] });
  }
  const ids = anchors(headings.map(h => h.title.replace(/[*`]/g, '')));
  const out = [];
  headings.forEach((h, i) => {
    if (h.level === 2) out.push({ title: h.title, questions: [] });
    else if (h.level === 3 && out.length && out.at(-1).title !== 'Contents') out.at(-1).questions.push({ title: h.title, anchor: ids[i] });
  });
  return out.filter(s => s.title !== 'Contents' && s.questions.length);
}

// Discord shows a backslash escape inside link text as it is, so the text is left as written and only the characters that would
// end the link early (square brackets) are dropped; an underscore inside a word never turns into italics.
const linkText = t => t.replace(/[*`[\]]/g, '');

/** The index as Discord messages: one embed per section (a section too long for one embed continues in the next), packed into
 * as few messages as the limits allow, the first message opening with a link to the whole page. */
function messages(secs) {
  const embeds = [];
  for (const s of secs) {
    let lines = [];
    const flush = () => {
      embeds.push({ title: embeds.at(-1)?.section === s.title ? `${s.title} (continued)` : s.title, description: lines.join('\n'), section: s.title });
      lines = [];
    };
    for (const q of s.questions) {
      const line = `- [${linkText(q.title)}](${pageUrl}#${q.anchor})`;
      if (lines.length && [...lines, line].join('\n').length > LIMITS.description) flush();
      lines.push(line);
    }
    flush();
  }
  const out = [];
  for (const e of embeds) {
    const size = e.title.length + e.description.length;
    const last = out.at(-1);
    if (!last || last.embeds.length === LIMITS.embeds || last.size + size + FOOTER.length > LIMITS.total) out.push({ embeds: [], size: 0 });
    out.at(-1).embeds.push({ title: e.title, description: e.description });
    out.at(-1).size += size;
  }
  return out.map((m, i) => {
    m.embeds.at(-1).footer = { text: FOOTER };
    return { content: i === 0 ? `**[Frequently asked questions](<${pageUrl}>)**: click a question to jump to its answer.` : '', embeds: m.embeds };
  });
}

async function discord(path, { method = 'GET', body } = {}) {
  for (let attempt = 0; ; attempt++) {
    const r = await fetch(`https://discord.com/api/v10${path}`, {
      method,
      headers: {
        Authorization: `Bot ${process.env.BOT_TOKEN}`,
        // Discord's Cloudflare answers a bot call with a browser-like User-Agent with 40333 "internal network error".
        'User-Agent': 'DiscordBot (https://github.com/VlcekM/MeitouClient, 1.0)',
        ...(body ? { 'Content-Type': 'application/json' } : {}),
      },
      body: body ? JSON.stringify(body) : undefined,
    });
    if (r.status === 429 && attempt < 3) {
      const wait = (await r.json()).retry_after ?? 1;
      await new Promise(done => setTimeout(done, Math.ceil(wait * 1000)));
      continue;
    }
    if (!r.ok) throw new Error(`${method} ${path}: ${r.status} ${await r.text()}`);
    return r.status === 204 ? null : r.json();
  }
}

/** The part of a message the index controls, for telling whether an edit would change anything. */
const shape = m => JSON.stringify({
  content: m.content ?? '',
  embeds: (m.embeds ?? []).map(e => ({ title: e.title ?? '', description: e.description ?? '', footer: e.footer?.text ?? '' })),
});

function summary(line) {
  console.log(line);
  if (process.env.GITHUB_STEP_SUMMARY) appendFileSync(process.env.GITHUB_STEP_SUMMARY, `${line}\n`);
}

async function main() {
  const file = process.argv[2];
  if (!file) throw new Error('usage: node faq-feed.mjs <Frequently-asked-questions.md>');
  const wanted = messages(sections(readFileSync(file, 'utf8')));
  const count = wanted.reduce((n, m) => n + m.embeds.reduce((k, e) => k + e.description.split('\n').length, 0), 0);
  if (!count) throw new Error(`no questions found in ${file}; the channel was left as it is`);
  const channel = (process.env.CHANNEL ?? '').trim();
  if (!process.env.BOT_TOKEN || !channel) {
    summary(`Dry run (no bot token or channel set): ${count} questions in ${wanted.length} message(s).`);
    console.log(JSON.stringify(wanted.map(m => ({ ...m, allowed_mentions: { parse: [] } })), null, 2));
    return;
  }

  const me = await discord('/users/@me');
  const recent = await discord(`/channels/${channel}/messages?limit=100`);
  const ours = recent
    .filter(m => m.author?.id === me.id && m.embeds?.some(e => e.footer?.text === FOOTER))
    .sort((a, b) => (BigInt(a.id) < BigInt(b.id) ? -1 : 1));

  // Index messages read top to bottom in the order posted; when more are needed than exist, the extra ones are posted after the
  // existing ones, so the order holds as long as nothing else is posted in the channel between them.
  let edited = 0, posted = 0, deleted = 0;
  for (let i = 0; i < wanted.length; i++) {
    const body = { ...wanted[i], allowed_mentions: { parse: [] } };
    if (i < ours.length) {
      if (shape(ours[i]) === shape(wanted[i])) continue;
      await discord(`/channels/${channel}/messages/${ours[i].id}`, { method: 'PATCH', body });
      edited++;
    } else {
      await discord(`/channels/${channel}/messages`, { method: 'POST', body });
      posted++;
    }
  }
  for (const extra of ours.slice(wanted.length)) {
    await discord(`/channels/${channel}/messages/${extra.id}`, { method: 'DELETE' });
    deleted++;
  }
  summary(`FAQ index: ${count} questions in ${wanted.length} message(s); ${edited} edited, ${posted} posted, ${deleted} deleted.`);
}

main().catch(e => { console.error(e.message); process.exit(1); });
