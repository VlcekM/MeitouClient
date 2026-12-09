// Deletes outside issue, PR conversation, and PR review comments (and closes + locks outside issues) that contain download-and-execute
// malware lures (ClickFix PowerShell irm/iex, encoded PowerShell, curl/wget piped or substituted into a shell, mshta/certutil/bitsadmin/regsvr32).
import { appendFileSync, readFileSync } from 'node:fs';
import { pathToFileURL } from 'node:url';
import { api } from './github.mjs';

const EXEMPT = new Set(['OWNER', 'MEMBER', 'COLLABORATOR']);

const NAMED_ENTITIES = { amp: '&', lt: '<', gt: '>', quot: '"', apos: "'", nbsp: ' ' };

/** Strip invisible characters, HTML comments/inline formatting tags, HTML entities, and PowerShell intra-word backticks (e.g. i`e`x -> iex). */
export function normalize(text) {
  return String(text ?? '')
    .replace(/<!--[\s\S]*?-->/g, '')
    .replace(/<\/?(?:b|i|u|s|em|strong|span|code|sub|sup|small|mark|ins|del|kbd|var|samp)\b[^>]*>/gi, '')
    .replace(/&#x([0-9a-f]+);|&#(\d+);|&([a-z]+);/gi, (m, hex, dec, named) => {
      if (hex) return String.fromCodePoint(parseInt(hex, 16));
      if (dec) return String.fromCodePoint(parseInt(dec, 10));
      return NAMED_ENTITIES[named.toLowerCase()] ?? m;
    })
    .replace(/[\u200B-\u200D\uFEFF\u00AD]/g, '')
    .replace(/(?<=[A-Za-z0-9])`(?=[A-Za-z0-9])/g, '');
}

const PS_EXEC = '(?:iex|invoke-expression)';
const PS_FETCH = '(?:irm|invoke-restmethod|iwr|invoke-webrequest|downloadstring|downloadfile|net\\.webclient)';
const PS_PROXIMITY_A = new RegExp(`\\b${PS_EXEC}\\b[\\s\\S]{0,240}\\b${PS_FETCH}\\b`, 'i');
const PS_PROXIMITY_B = new RegExp(`\\b${PS_FETCH}\\b[\\s\\S]{0,240}\\b${PS_EXEC}\\b`, 'i');
const SHELL_INTERP = '(?:\\/[\\w./-]*\\/)?(?:(?:ba|z|da|k)?sh|python3?|perl|ruby|node)';

const RULES = [
  {
    name: 'powershell-download-exec',
    // iex / Invoke-Expression within 240 chars of a remote fetch verb (irm, iwr, DownloadString/File, Net.WebClient)
    test: (s) => PS_PROXIMITY_A.test(s) || PS_PROXIMITY_B.test(s),
  },
  {
    name: 'powershell-encoded-command',
    // powershell / pwsh with -enc / -ec / /enc / -EncodedCommand (or any prefix of encodedcommand) followed by a base64 blob
    test: (s) =>
      /\b(?:powershell|pwsh)(?:\.exe)?\b[^\n]{0,120}\s[-/](?:ec|encodedcommand|encodedcomman|encodedcomma|encodedcomm|encodedcom|encodedco|encodedc|encoded|encode|encod|enco|enc|en|e)\s+[A-Za-z0-9+/=]{20,}/i.test(
        s,
      ),
  },
  {
    name: 'shell-pipe-exec',
    // curl or wget piped into a shell/interpreter, or passed via bash -c "$(curl ...)" / bash <(curl ...)
    test: (s) =>
      new RegExp(`\\b(?:curl|wget)\\b[^\\n|]{1,240}\\|\\s*(?:sudo(?:\\s+-[A-Za-z]+)*\\s+)?${SHELL_INTERP}\\b`, 'i').test(s) ||
      new RegExp(`${SHELL_INTERP}\\b[^\\n]{0,60}(?:-c\\s+["']?\\$\\(|<\\s*\\()\\s*(?:curl|wget)\\b`, 'i').test(s),
  },
  {
    name: 'base64-pipe-shell',
    // base64 decode piped into a shell/interpreter
    test: (s) =>
      new RegExp(`\\bbase64\\s+(?:-d|--decode)\\b[^\\n|]{0,120}\\|\\s*(?:sudo(?:\\s+-[A-Za-z]+)*\\s+)?${SHELL_INTERP}\\b`, 'i').test(s),
  },
  {
    name: 'windows-lolbin-remote',
    // mshta http(s)/vbscript/javascript, certutil -urlcache, bitsadmin /transfer, regsvr32 /i:http
    test: (s) =>
      /\bmshta(?:\.exe)?\s+["']?(?:https?:|vbscript:|javascript:)/i.test(s) ||
      /\bcertutil(?:\.exe)?\b[^\n]{0,120}-urlcache\b/i.test(s) ||
      /\bbitsadmin(?:\.exe)?\b[^\n]{0,120}\/transfer\b/i.test(s) ||
      /\bregsvr32(?:\.exe)?\b[^\n]{0,120}\/i:https?:/i.test(s),
  },
];

/** Returns the name of the first matching malware lure rule, or null. */
export function matchSpam(text) {
  const clean = normalize(text);
  for (const rule of RULES) {
    if (rule.test(clean)) return rule.name;
  }
  return null;
}

/** Whether a GitHub user/association pair is exempt from automated moderation. */
export function isExempt(user, authorAssociation) {
  return user?.type === 'Bot' || EXEMPT.has(authorAssociation);
}

function summarize(line) {
  console.log(line);
  if (process.env.GITHUB_STEP_SUMMARY) {
    appendFileSync(process.env.GITHUB_STEP_SUMMARY, `${line}\n`, 'utf8');
  }
}

async function deleteComment(path, label) {
  try {
    await api(path, { method: 'DELETE' });
    summarize(`Deleted ${label}.`);
  } catch (err) {
    if (String(err.message).includes(': 404 ')) {
      summarize(`Skipped ${label} (already deleted).`);
      return;
    }
    throw err;
  }
}

async function main() {
  const eventPath = process.env.GITHUB_EVENT_PATH;
  const eventName = process.env.GITHUB_EVENT_NAME;
  if (!eventPath || !eventName) {
    console.log('No GitHub event payload; nothing to check.');
    return;
  }

  const event = JSON.parse(readFileSync(eventPath, 'utf8'));

  if (eventName === 'issue_comment') {
    const { comment, issue } = event;
    if (!comment || !issue || isExempt(comment.user, comment.author_association)) return;

    const rule = matchSpam(comment.body);
    if (!rule) return;

    await deleteComment(
      `/repos/{repo}/issues/comments/${comment.id}`,
      `comment ${comment.id} on #${issue.number} by @${comment.user?.login ?? 'unknown'} (rule: ${rule})`,
    );
    return;
  }

  if (eventName === 'pull_request_review_comment') {
    const { comment, pull_request: pr } = event;
    if (!comment || !pr || isExempt(comment.user, comment.author_association)) return;

    const rule = matchSpam(comment.body);
    if (!rule) return;

    await deleteComment(
      `/repos/{repo}/pulls/comments/${comment.id}`,
      `PR review comment ${comment.id} on #${pr.number} by @${comment.user?.login ?? 'unknown'} (rule: ${rule})`,
    );
    return;
  }

  if (eventName === 'issues') {
    const { issue } = event;
    if (!issue || isExempt(issue.user, issue.author_association)) return;

    const rule = matchSpam(`${issue.title ?? ''}\n${issue.body ?? ''}`);
    if (!rule) return;

    const patched = await api(`/repos/{repo}/issues/${issue.number}`, {
      method: 'PATCH',
      body: { state: 'closed', state_reason: 'not_planned' },
    });
    const closed = patched?.state === 'closed';
    await api(`/repos/{repo}/issues/${issue.number}/lock`, {
      method: 'PUT',
      body: { lock_reason: 'spam' },
    });
    summarize(
      `${closed ? 'Closed and locked' : 'Locked (close returned non-closed state)'} #${issue.number} by @${issue.user?.login ?? 'unknown'} as spam (rule: ${rule}).`,
    );
  }
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  await main();
}
