/**
 * Developer probe for the game-pet bridge, no desktop shell required.
 *
 *   node tools/ask-test.mjs "问题" [截图路径]
 *
 * Reads <DSH_HOME>/game-pet/bridge.json for the origin and token, sends one
 * ask, and prints the streamed NDJSON events as they arrive.
 */
import { readFile } from 'node:fs/promises';
import { homedir } from 'node:os';
import { join } from 'node:path';

const root = process.env.DSH_HOME && process.env.DSH_HOME.trim() !== '' ? process.env.DSH_HOME : join(homedir(), '.dsh');
const bridge = JSON.parse(await readFile(join(root, 'game-pet', 'bridge.json'), 'utf8'));

const question = process.argv[2] || '这张画面里有什么值得注意的地方？';
const imagePath = process.argv[3] || '';

const body = { question, context: { windowTitle: 'Football Manager 2023', app: 'fm' } };
if (imagePath !== '') {
  const data = await readFile(imagePath);
  const ext = imagePath.toLowerCase().endsWith('.png') ? 'image/png' : 'image/jpeg';
  body.image = { base64: data.toString('base64'), mime: ext };
  console.log('# image', imagePath, data.length, 'bytes');
}

const started = Date.now();
const response = await fetch(bridge.origin + '/game-pet/ask', {
  method: 'POST',
  headers: { 'content-type': 'application/json', 'x-game-pet-token': bridge.token },
  body: JSON.stringify(body),
});
console.log('# status', response.status, response.headers.get('content-type'));
if (response.status !== 200) {
  console.log(await response.text());
  process.exit(1);
}

const decoder = new TextDecoder();
let buffer = '';
let text = '';
for await (const chunk of response.body) {
  buffer += decoder.decode(chunk, { stream: true });
  let at;
  while ((at = buffer.indexOf('\n')) !== -1) {
    const line = buffer.slice(0, at).trim();
    buffer = buffer.slice(at + 1);
    if (line === '') continue;
    const event = JSON.parse(line);
    if (event.t === 'd') {
      text += event.text;
      process.stdout.write(event.text);
    } else if (event.t === 'u') {
      process.stdout.write('\n# usage ' + JSON.stringify(event.u) + '\n');
    } else if (event.t === 'done') {
      process.stdout.write('\n# done ' + JSON.stringify(event) + '\n');
    } else if (event.t === 'error') {
      process.stdout.write('\n# error ' + event.message + '\n');
    }
  }
}
console.log('# total', Date.now() - started, 'ms,', text.length, 'chars');
