/**
 * dsh-game-pet — host half.
 *
 * The Harness owns the model, the credentials and the prompt; this plugin
 * exposes them over three loopback routes so a tiny native shell (GamePet.exe)
 * can draw a pet that floats above a game window:
 *
 *   GET  /game-pet/ui            the panel page the shell loads into WebView2
 *   GET  /game-pet/assets/<f>    the pet sprites and any panel asset
 *   GET  /game-pet/state         what model and prompt this plugin resolved
 *   GET  /game-pet/ping          liveness, also republishes the bridge file
 *   POST /game-pet/ask           one screenshot-aware call, streamed as NDJSON
 *
 * The shell reads `<DSH_HOME>/game-pet/bridge.json` for the origin and the
 * shared token, and sends the token back in `X-GamePet-Token`. That keeps a
 * random local script from spending the account's tokens.
 */

import { randomBytes } from 'node:crypto';
import { promises as fs } from 'node:fs';
import { homedir } from 'node:os';
import { dirname, extname, join, resolve, sep } from 'node:path';
import { fileURLToPath } from 'node:url';

export const name = 'dsh-game-pet';

/** Only the web carrier is a hard dependency; the model is looked up lazily. */
export const inject = ['webServer'];

const PACKAGE_DIR = dirname(fileURLToPath(import.meta.url));
const WEB_DIR = join(PACKAGE_DIR, 'web');
const ASSET_DIR = join(WEB_DIR, 'assets');

const ROUTE_UI = '/game-pet/ui';
/** Registered without the trailing slash; prefix routes match whole segments. */
const ROUTE_ASSETS_BASE = '/game-pet/assets';
const ROUTE_ASSETS = ROUTE_ASSETS_BASE + '/';
const ROUTE_STATE = '/game-pet/state';
const ROUTE_PING = '/game-pet/ping';
const ROUTE_ASK = '/game-pet/ask';

/** A 1707x1067 JPEG of the FM window is ~300 KiB; base64 is ~400 KiB. */
const MAX_BODY_BYTES = 24 * 1024 * 1024;
const MAX_HISTORY_TURNS = 4;
const MAX_QUESTION_CHARS = 2000;

const DEFAULTS = {
  maxTokens: 900,
  temperature: 0.6,
};

const FALLBACK_PROMPT = [
  '你是玩家的游戏军师，坐在他旁边一起看屏幕。',
  '你会收到一张游戏截图和一个问题。先看清画面里真实存在的信息，再回答。',
  '只根据画面能确认的内容推理；画面里看不出来的就说看不出来，不要编。',
  '先给结论或第一动作，再给理由，控制在 200 字以内。',
  '用中文口语回答，不要用客套话和 markdown 标题。',
].join('\n');

const CONTENT_TYPES = {
  '.png': 'image/png',
  '.jpg': 'image/jpeg',
  '.jpeg': 'image/jpeg',
  '.webp': 'image/webp',
  '.gif': 'image/gif',
  '.svg': 'image/svg+xml',
  '.css': 'text/css; charset=utf-8',
  '.js': 'text/javascript; charset=utf-8',
  '.json': 'application/json; charset=utf-8',
  '.woff2': 'font/woff2',
  '.html': 'text/html; charset=utf-8',
};

function homeRoot() {
  const fromEnv = process.env.DSH_HOME;
  if (typeof fromEnv === 'string' && fromEnv.trim() !== '') return fromEnv.trim();
  return join(homedir(), '.dsh');
}

function stateDir() {
  return join(homeRoot(), 'game-pet');
}

function logger(ctx) {
  const base = typeof ctx?.logger === 'object' && ctx.logger !== null ? ctx.logger : null;
  return (message) => {
    try {
      if (base && typeof base.warn === 'function') base.warn(message);
      else console.warn('[dsh-game-pet] ' + message);
    } catch {
      /* logging must never break a route */
    }
  };
}

function sendJson(response, status, body) {
  try {
    const payload = JSON.stringify(body);
    response.writeHead(status, {
      'content-type': 'application/json; charset=utf-8',
      'cache-control': 'no-store',
      'content-length': Buffer.byteLength(payload),
    });
    response.end(payload);
  } catch {
    /* the socket may already be gone */
  }
}

function sendText(response, status, text, contentType) {
  try {
    response.writeHead(status, {
      'content-type': contentType || 'text/plain; charset=utf-8',
      'cache-control': 'no-store',
      'content-length': Buffer.byteLength(text),
    });
    response.end(text);
  } catch {
    /* the socket may already be gone */
  }
}

function readBody(request, limit) {
  return new Promise((resolveBody, reject) => {
    const chunks = [];
    let size = 0;
    let settled = false;
    const fail = (error) => {
      if (settled) return;
      settled = true;
      reject(error);
    };
    request.on('data', (chunk) => {
      if (settled) return;
      size += chunk.length;
      if (size > limit) {
        fail(new Error('请求体过大（截图上限 24 MiB）'));
        request.destroy();
        return;
      }
      chunks.push(chunk);
    });
    request.on('end', () => {
      if (settled) return;
      settled = true;
      resolveBody(Buffer.concat(chunks));
    });
    request.on('error', (error) => fail(error));
  });
}

/** Resolve the provider/model the pet should speak with. */
function resolveSelection(ctx, config) {
  const provider = typeof config?.provider === 'string' ? config.provider.trim() : '';
  const model = typeof config?.model === 'string' ? config.model.trim() : '';
  const reasoningEffort =
    typeof config?.reasoningEffort === 'string' && config.reasoningEffort.trim() !== ''
      ? config.reasoningEffort.trim()
      : undefined;
  if (provider !== '' && model !== '') return { provider, model, reasoningEffort, source: 'config' };

  let selection = null;
  try {
    const service = ctx.get('agentDefaultModel');
    if (service && typeof service.currentSelection === 'function') selection = service.currentSelection();
  } catch {
    selection = null;
  }
  if (selection && typeof selection === 'object') {
    const nested = selection.model;
    if (typeof nested === 'object' && nested !== null) {
      const nestedProvider = typeof nested.provider === 'string' ? nested.provider : '';
      const nestedModel = typeof nested.model === 'string' ? nested.model : '';
      if (nestedProvider !== '' && nestedModel !== '') {
        return { provider: nestedProvider, model: nestedModel, reasoningEffort, source: 'agent-default' };
      }
    }
    const flatProvider = typeof selection.provider === 'string' ? selection.provider : '';
    const flatModel = typeof selection.model === 'string' ? selection.model : '';
    if (flatProvider !== '' && flatModel !== '') {
      return { provider: flatProvider, model: flatModel, reasoningEffort, source: 'agent-default' };
    }
  }
  return { provider: '', model: '', reasoningEffort, source: 'unresolved' };
}

/** User override first, then the packaged prompt, then the built-in one. */
async function readSystemPrompt(warn) {
  const candidates = [join(stateDir(), 'prompt.md'), join(PACKAGE_DIR, 'prompt.md')];
  for (const candidate of candidates) {
    try {
      const text = await fs.readFile(candidate, 'utf8');
      if (text.trim() !== '') return { text: text.trim(), file: candidate };
    } catch {
      /* try the next candidate */
    }
  }
  return { text: FALLBACK_PROMPT, file: '' };
}

function safeAssetPath(name) {
  if (typeof name !== 'string' || name === '') return null;
  if (name.includes('\0')) return null;
  const decoded = decodeURIComponent(name);
  if (decoded.includes('\0') || decoded.includes('..')) return null;
  const target = resolve(ASSET_DIR, decoded);
  const root = resolve(ASSET_DIR) + sep;
  if (!target.startsWith(root)) return null;
  return target;
}

function normalizeHistory(raw) {
  if (!Array.isArray(raw)) return [];
  const turns = [];
  for (const entry of raw.slice(-MAX_HISTORY_TURNS * 2)) {
    if (entry === null || typeof entry !== 'object') continue;
    const text = typeof entry.text === 'string' ? entry.text.trim() : '';
    if (text === '') continue;
    const role = entry.role === 'assistant' ? 'assistant' : 'user';
    turns.push({ role, text: text.slice(0, 4000) });
  }
  return turns;
}

function mimeAllowed(mediaType) {
  return mediaType === 'image/png' || mediaType === 'image/jpeg' || mediaType === 'image/webp';
}

function normalizeMediaType(raw) {
  const value = typeof raw === 'string' ? raw.trim().toLowerCase() : '';
  if (mimeAllowed(value)) return value;
  if (value === 'image/jpg' || value === 'image/pjpeg') return 'image/jpeg';
  return '';
}

export function apply(ctx, config = {}) {
  const warn = logger(ctx);
  const slug = 'game-pet';
  const bridgePath = join(stateDir(), 'bridge.json');
  const tokenPath = join(stateDir(), 'token.txt');

  const state = {
    token: '',
    origin: '',
    published: false,
    ready: false,
    lastError: '',
  };

  const settings = {
    maxTokens: Number.isFinite(Number(config?.maxTokens)) ? Number(config.maxTokens) : DEFAULTS.maxTokens,
    temperature: Number.isFinite(Number(config?.temperature)) ? Number(config.temperature) : DEFAULTS.temperature,
  };

  const ensureToken = async () => {
    if (state.token !== '') return state.token;
    try {
      const existing = (await fs.readFile(tokenPath, 'utf8')).trim();
      if (existing.length >= 16) {
        state.token = existing;
        return state.token;
      }
    } catch {
      /* first boot */
    }
    const generated = randomBytes(24).toString('hex');
    try {
      await fs.mkdir(stateDir(), { recursive: true });
      await fs.writeFile(tokenPath, generated, 'utf8');
    } catch (error) {
      warn('无法保存 token：' + String(error));
    }
    state.token = generated;
    return state.token;
  };

  const publishBridge = async (force) => {
    try {
      const token = await ensureToken();
      let origin = '';
      try {
        origin = ctx.webServer.getOrigin();
      } catch {
        return false;
      }
      if (origin === '' || origin === undefined || origin === null) return false;
      if (!force && state.published && state.origin === origin) return true;
      const payload = {
        origin,
        token,
        pid: process.pid,
        version: '0.1.0',
        updatedAt: new Date().toISOString(),
      };
      await fs.mkdir(stateDir(), { recursive: true });
      await fs.writeFile(bridgePath, JSON.stringify(payload, null, 2), 'utf8');
      state.origin = origin;
      state.published = true;
      state.ready = true;
      return true;
    } catch (error) {
      state.lastError = String(error);
      return false;
    }
  };

  /** `getOrigin()` throws until the listener binds, so retry briefly in the background. */
  const scheduleBridgePublish = () => {
    let attempts = 0;
    let cancelled = false;
    const stop = () => {
      cancelled = true;
    };
    const tick = async () => {
      if (cancelled) return;
      attempts += 1;
      const ok = await publishBridge(attempts === 1);
      if (ok) return;
      if (attempts >= 120) {
        warn('未能发布 bridge.json：webServer 一直没有绑定端口');
        return;
      }
      setTimeout(() => {
        void tick();
      }, 250);
    };
    void tick();
    ctx.effect(() => stop);
  };

  /**
   * HTTP header names are case-insensitive, but a carrier is free to hand us
   * the map with its original casing, so look the token up case-insensitively
   * instead of trusting one spelling.
   */
  const headerValue = (request, name) => {
    const headers = request && request.headers ? request.headers : null;
    if (headers === null) return undefined;
    const direct = headers[name] !== undefined ? headers[name] : headers[name.toLowerCase()];
    if (direct !== undefined) return direct;
    const wanted = name.toLowerCase();
    for (const key of Object.keys(headers)) {
      if (key.toLowerCase() === wanted) return headers[key];
    }
    return undefined;
  };

  const requireToken = (request) => {
    const header = headerValue(request, 'x-game-pet-token');
    const value = Array.isArray(header) ? header[0] : header;
    const ok = typeof value === 'string' && state.token !== '' && value.trim() === state.token;
    if (!ok) {
      try {
        const keys = request && request.headers ? Object.keys(request.headers) : [];
        void fs
          .appendFile(
            join(stateDir(), 'debug.log'),
            new Date().toISOString() + ' 401 keys=' + JSON.stringify(keys) + ' raw=' + JSON.stringify(value) + '\n',
          )
          .catch(() => {});
      } catch {
        /* diagnostics only */
      }
    }
    return ok;
  };

  const servedUi = async (request, response) => {
    try {
      void publishBridge(false);
      const html = await fs.readFile(join(WEB_DIR, 'index.html'), 'utf8');
      sendText(response, 200, html, 'text/html; charset=utf-8');
    } catch (error) {
      sendText(response, 500, 'panel page is missing: ' + String(error));
    }
  };

  const servedAsset = async (request, response) => {
    try {
      const raw = String(request.url || '');
      const queryAt = raw.indexOf('?');
      const pathOnly = queryAt === -1 ? raw : raw.slice(0, queryAt);
      if (!pathOnly.startsWith(ROUTE_ASSETS)) {
        sendText(response, 404, 'not found');
        return;
      }
      const rel = pathOnly.slice(ROUTE_ASSETS.length);
      const target = safeAssetPath(rel);
      if (target === null) {
        sendText(response, 404, 'not found');
        return;
      }
      const data = await fs.readFile(target);
      const type = CONTENT_TYPES[extname(target).toLowerCase()] || 'application/octet-stream';
      response.writeHead(200, {
        'content-type': type,
        'cache-control': 'no-cache',
        'content-length': data.length,
      });
      response.end(data);
    } catch {
      sendText(response, 404, 'not found');
    }
  };

  const servedState = async (request, response) => {
    const selection = resolveSelection(ctx, config);
    const prompt = await readSystemPrompt(warn);
    sendJson(response, 200, {
      ok: true,
      version: '0.1.0',
      provider: selection.provider,
      model: selection.model,
      selectionSource: selection.source,
      maxTokens: settings.maxTokens,
      temperature: settings.temperature,
      promptFile: prompt.file,
      bridgeFile: bridgePath,
      origin: state.origin,
      assetDir: ASSET_DIR,
    });
  };

  const servedPing = async (request, response) => {
    void publishBridge(true);
    sendJson(response, 200, { ok: true, ts: Date.now(), ready: state.ready });
  };

  const handleAsk = async (request, response) => {
    if (request.method !== 'POST') {
      sendJson(response, 405, { error: 'method not allowed' });
      return;
    }
    if (!requireToken(request)) {
      sendJson(response, 401, { error: 'missing or wrong X-GamePet-Token' });
      return;
    }

    let body;
    try {
      const raw = await readBody(request, MAX_BODY_BYTES);
      body = JSON.parse(raw.toString('utf8') || '{}');
    } catch (error) {
      sendJson(response, 400, { error: String(error && error.message ? error.message : error) });
      return;
    }
    if (body === null || typeof body !== 'object') {
      sendJson(response, 400, { error: 'body must be an object' });
      return;
    }

    const question = typeof body.question === 'string' ? body.question.trim().slice(0, MAX_QUESTION_CHARS) : '';
    if (question === '') {
      sendJson(response, 400, { error: 'question 不能为空' });
      return;
    }

    const selection = resolveSelection(ctx, config);
    if (selection.provider === '' || selection.model === '') {
      sendJson(response, 503, { error: '没有可用的模型：请在插件配置里写 provider/model，或设置默认模型' });
      return;
    }

    const startedAt = Date.now();
    const controller = new AbortController();
    const abort = (reason) => {
      if (!controller.signal.aborted) controller.abort(reason);
    };
    request.on('aborted', () => abort('client-aborted'));
    response.on('close', () => abort('client-closed'));

    response.writeHead(200, {
      'content-type': 'application/x-ndjson; charset=utf-8',
      'cache-control': 'no-store',
      'x-accel-buffering': 'no',
    });
    const emit = (payload) => {
      if (response.writableEnded || response.destroyed) return;
      try {
        response.write(JSON.stringify(payload) + '\n');
      } catch {
        abort('write-failed');
      }
    };

    try {
      const attachments = ctx.get('attachments');
      const llm = ctx.get('llm');
      if (!llm) throw new Error('llm 服务不可用');

      const parts = [];
      let imageNote = '（本轮没有截图，只能凭文字回答。）';
      const image = body.image;
      if (image !== null && typeof image === 'object' && typeof image.base64 === 'string' && image.base64 !== '') {
        const mediaType = normalizeMediaType(image.mime);
        if (mediaType === '') throw new Error('截图格式不支持：' + String(image.mime));
        if (!attachments) throw new Error('attachments 服务不可用，无法保存截图');
        const data = Buffer.from(image.base64, 'base64');
        if (data.length === 0) throw new Error('截图内容为空');
        const ref = await attachments.saveImage({ data, mediaType, name: 'game-pet-capture' });
        parts.push({ type: 'image', attachment: ref });
        imageNote = '';
      }

      const context = body.context !== null && typeof body.context === 'object' ? body.context : {};
      const windowTitle = typeof context.windowTitle === 'string' ? context.windowTitle.slice(0, 200) : '';
      const appName = typeof context.app === 'string' ? context.app.slice(0, 80) : '';
      const header = [];
      if (windowTitle !== '' || appName !== '') {
        header.push('【当前窗口】' + [appName, windowTitle].filter((v) => v !== '').join(' · '));
      }

      const text = [imageNote, ...header, question].filter((line) => line !== '').join('\n');
      parts.push({ type: 'text', text });

      const messages = [];
      for (const turn of normalizeHistory(body.history)) {
        messages.push({ role: turn.role, content: [{ type: 'text', text: turn.text }] });
      }
      messages.push({ role: 'user', content: parts });

      const prompt = await readSystemPrompt(warn);
      const options = {
        provider: selection.provider,
        model: selection.model,
        system: prompt.text,
        messages,
        maxTokens: settings.maxTokens,
        temperature: settings.temperature,
        signal: controller.signal,
      };
      if (selection.reasoningEffort !== undefined) options.reasoningEffort = selection.reasoningEffort;

      let finishKind = 'stop';
      let failure = '';
      for await (const chunk of llm.stream(options)) {
        if (chunk.type === 'text-delta') emit({ t: 'd', text: chunk.text });
        else if (chunk.type === 'usage') emit({ t: 'u', u: chunk.usage });
        else if (chunk.type === 'finish') {
          finishKind = chunk.reason && chunk.reason.kind ? chunk.reason.kind : 'stop';
          if (chunk.reason && chunk.reason.failure && chunk.reason.failure.message) {
            failure = chunk.reason.failure.message;
          }
        }
      }

      if (finishKind === 'error') {
        emit({ t: 'error', message: failure || '模型调用失败' });
      } else if (finishKind === 'aborted') {
        emit({ t: 'error', message: '已取消' });
      } else {
        emit({ t: 'done', finish: finishKind, ms: Date.now() - startedAt, model: selection.model });
      }
    } catch (error) {
      const message = String(error && error.message ? error.message : error);
      state.lastError = message;
      emit({ t: 'error', message });
    } finally {
      try {
        response.end();
      } catch {
        /* already closed */
      }
    }
  };

  const register = (route, label) => {
    try {
      ctx.effect(() => ctx.webServer.register(route));
    } catch (error) {
      warn('无法注册 ' + label + '：' + String(error));
    }
  };

  void ensureToken().then(() => {
    scheduleBridgePublish();
  });

  register({ kind: 'exact', path: ROUTE_UI, handler: servedUi }, ROUTE_UI);
  register({ kind: 'prefix', path: ROUTE_ASSETS_BASE, handler: servedAsset }, ROUTE_ASSETS_BASE);
  register({ kind: 'exact', path: ROUTE_STATE, handler: servedState }, ROUTE_STATE);
  register({ kind: 'exact', path: ROUTE_PING, handler: servedPing }, ROUTE_PING);
  register({ kind: 'exact', path: ROUTE_ASK, handler: handleAsk }, ROUTE_ASK);

  warn('game-pet 路由已就绪（' + slug + '）');
}
