/**
 * GitHub web-session helper for the repository hand-off.
 *
 * The file the user left (`cookie.txt`) is a browser "Copy as cURL": one URL
 * plus the session cookie header. This script turns it into authenticated web
 * requests, because a browser session cannot authenticate `git push`.
 *
 *   node tools/github.mjs whoami
 *   node tools/github.mjs create <repo-name> "description"
 *   node tools/github.mjs check <owner>/<repo>
 *
 * Secrets are never printed.
 */
import { readFile } from 'node:fs/promises';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const cookiePath = join(dirname(here), 'cookie.txt');

/** Pull the URL and the -b cookie string out of a copied cURL command. */
export async function loadSession() {
  const raw = await readFile(cookiePath, 'utf8');
  const text = raw.replace(/\\\r?\n/g, ' ');
  let url = '';
  const urlMatch = text.match(/--url\s+'([^']+)'/);
  if (urlMatch) url = urlMatch[1];
  let cookie = '';
  const cookieMatch = text.match(/(?:-b|--cookie)\s+'([^']+)'/);
  if (cookieMatch) cookie = cookieMatch[1];
  if (cookie === '') {
    const dbl = text.match(/(?:-b|--cookie)\s+"([^"]+)"/);
    if (dbl) cookie = dbl[2];
  }
  cookie = cookie.replace(/\\u003B/gi, ';').replace(/\\u003D/gi, '=').replace(/\\"/g, '"');
  if (url === '' || cookie === '') throw new Error('cookie.txt has no --url or -b cookie');
  return { url, cookie };
}

function client(session) {
  return async function request(path, init = {}) {
    const target = path.startsWith('http') ? path : 'https://github.com' + path;
    const headers = {
      cookie: session.cookie,
      'user-agent': 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) gamepet-helper',
      accept: 'text/html,application/xhtml+xml,application/json',
      'accept-language': 'zh-CN,zh;q=0.9,en;q=0.8',
      ...(init.headers || {}),
    };
    const response = await fetch(target, { ...init, headers, redirect: 'follow' });
    const text = await response.text();
    return { status: response.status, url: response.url, text, headers: response.headers };
  };
}

function authenticityToken(html) {
  const form = html.match(/name="authenticity_token"[^>]*value="([^"]+)"/);
  if (form) return form[1];
  const meta = html.match(/name="csrf-token"[^>]*content="([^"]+)"/);
  if (meta) return meta[1];
  // Modern settings pages carry it as a data attribute on a file input.
  const data = html.match(/value="([^"]+)"\s+data-csrf="true"/);
  if (data) return data[1];
  const loose = html.match(/data-csrf="([^"]+)"/);
  return loose ? loose[1] : '';
}

export function whoami(sql) {
  const patterns = [
    /"login":"([A-Za-z0-9-]+)"/,
    /\/apps\/" data-login="([A-Za-z0-9-]+)"/,
    /<meta name="user-login" content="([^"]+)"/,
    /"viewer":\{"login":"([^"]+)"/,
  ];
  for (const pattern of patterns) {
    const found = sql.match(pattern);
    if (found) return found[1];
  }
  return '';
}

async function main() {
  const session = await loadSession();
  const request = client(session);
  const [command, ...rest] = process.argv.slice(2);

  if (command === 'whoami' || !command) {
    const page = await request('/');
    const login = whoami(page.text);
    console.log('session url   :', session.url);
    console.log('cookie bytes  :', session.cookie.length);
    console.log('http status   :', page.status);
    console.log('signed in as  :', login || '(could not detect)');
    if (!login) console.log('hint          : the page was probably the signed-out home page');
    return;
  }

  if (command === 'create') {
    const name = rest[0];
    const description = rest[1] || '';
    if (!name) throw new Error('create needs a repository name');

    const form = await request('/new');
    const login = whoami(form.text) || whoami((await request('/')).text);

    // /new is a React page without a form token; the settings page still
    // carries one, and it is accepted for repository creation.
    const settings = await request('/settings/profile');
    const token = authenticityToken(settings.text);
    console.log('new page      :', form.status, 'user=', login || '?', 'token=', token ? 'yes' : 'no');
    if (!token) throw new Error('no CSRF token found; the session may have expired');

    const body = new URLSearchParams();
    body.set('authenticity_token', token);
    body.set('owner', login);
    body.set('repository[name]', name);
    body.set('repository[description]', description);
    body.set('repository[visibility]', 'public');
    body.set('repository[auto_init]', 'false');
    const created = await request('/repositories', {
      method: 'POST',
      headers: { 'content-type': 'application/x-www-form-urlencoded', referer: 'https://github.com/new' },
      body: body.toString(),
    });
    console.log('create status :', created.status);
    console.log('landed at     :', created.url);
    if (created.status >= 400) {
      const text = created.text;
      const json = text.trim().startsWith('{') ? text : '';
      if (json !== '') {
        console.log('body          :', json.slice(0, 900));
      } else {
        const errors = [...text.matchAll(/class="[^"]*error[^"]*"[^>]*>([^<]{3,200})</g)].map((m) => m[1].trim());
        console.log('errors        :', errors.slice(0, 5).join(' | ') || '(none parsed)');
        console.log('body slice    :', text.slice(0, 500).replace(/\s+/g, ' '));
      }
      return;
    }
    const html = created.text;
    const clone = html.match(/href="(https:\/\/github\.com\/[^"]+\.git)"/);
    console.log('clone hint    :', clone ? clone[1] : '(none)');
    console.log('full name     :', login + '/' + name);
    return;
  }

  if (command === 'check') {
    const repo = rest[0];
    const page = await request('/' + repo);
    console.log('repo page     :', page.status, page.url);
    return;
  }

  throw new Error('unknown command: ' + command);
}

if (process.argv[1] && fileURLToPath(import.meta.url) === process.argv[1]) {
  main().catch((error) => {
    console.error('failed:', error.message);
    process.exit(1);
  });
}
