/* Game Pet panel.
 *
 * This page never touches the network: the native shell owns the HTTP call and
 * forwards the streamed answer over the WebView2 message channel. That keeps
 * the bridge token out of the page and lets the whole panel be restyled here
 * without recompiling the shell.
 *
 * Open http://127.0.0.1:<port>/game-pet/ui in a normal browser to iterate on
 * the CSS; the panel renders read-only there and says so.
 */
(function () {
  'use strict';

  var app = document.getElementById('app');
  var feed = document.getElementById('feed');
  var meta = document.getElementById('meta');
  var avatar = document.getElementById('avatar');
  var input = document.getElementById('q');
  var sendBtn = document.getElementById('send');
  var closeBtn = document.getElementById('close');
  var recaptureBtn = document.getElementById('recapture');
  var hint = document.getElementById('hint');

  var bridge = window.chrome && window.chrome.webview ? window.chrome.webview : null;
  var history = [];
  var state = 'idle';
  var currentAnswer = null;
  var captureInfo = null;

  var AVATARS = {
    idle: '/game-pet/assets/pet-idle.png',
    thinking: '/game-pet/assets/pet-think.png',
    done: '/game-pet/assets/pet-happy.png'
  };

  function post(message) {
    if (bridge) bridge.postMessage(message);
  }

  function setState(next) {
    state = next;
    app.setAttribute('data-state', next);
    sendBtn.disabled = next === 'thinking';
    if (next === 'thinking') {
      avatar.src = AVATARS.thinking;
    } else if (next === 'done') {
      avatar.src = AVATARS.done;
      window.setTimeout(function () {
        if (state !== 'thinking') avatar.src = AVATARS.idle;
      }, 1800);
    } else {
      avatar.src = AVATARS.idle;
    }
  }

  function showHint(text) {
    if (!text) {
      hint.hidden = true;
      hint.textContent = '';
      return;
    }
    hint.hidden = false;
    hint.textContent = text;
  }

  function atBottom() {
    return feed.scrollHeight - feed.scrollTop - feed.clientHeight < 48;
  }

  function scrollToBottom() {
    feed.scrollTop = feed.scrollHeight;
  }

  function clearEmpty() {
    var empty = feed.querySelector('.empty');
    if (empty) empty.remove();
  }

  function renderEmpty() {
    feed.innerHTML =
      '<div class="empty">我已经看到画面了。<br>在下面问一句，比如“现在该怎么调整”。</div>';
  }

  function addAsk(text) {
    clearEmpty();
    var node = document.createElement('div');
    node.className = 'ask';
    node.textContent = text;
    feed.appendChild(node);
    scrollToBottom();
  }

  function addAnswer() {
    clearEmpty();
    var node = document.createElement('div');
    node.className = 'answer';
    feed.appendChild(node);
    scrollToBottom();
    return node;
  }

  function addThinking(label) {
    clearEmpty();
    var node = document.createElement('div');
    node.className = 'answer thinking';
    node.innerHTML = '<span></span><span class="dots"></span>';
    node.firstChild.textContent = label || '看着画面想';
    feed.appendChild(node);
    scrollToBottom();
    return node;
  }

  function addError(text) {
    clearEmpty();
    var node = document.createElement('div');
    node.className = 'answer error';
    node.textContent = text;
    feed.appendChild(node);
    scrollToBottom();
  }

  function setMeta() {
    var parts = [];
    if (captureInfo && captureInfo.width) {
      parts.push('画面 ' + captureInfo.width + '×' + captureInfo.height);
    }
    if (meta.dataset.windowTitle) parts.push(meta.dataset.windowTitle);
    meta.textContent = parts.length ? parts.join(' · ') : '正在等待画面…';
    meta.title = meta.textContent;
  }

  function submit() {
    var question = input.value.trim();
    if (question === '' || state === 'thinking') return;
    addAsk(question);
    input.value = '';
    autosize();
    setState('thinking');
    currentAnswer = addThinking('看着画面想');
    post({ type: 'ask', question: question, history: history.slice(-8) });
    history.push({ role: 'user', text: question });
  }

  function autosize() {
    input.style.height = 'auto';
    input.style.height = Math.min(input.scrollHeight, 96) + 'px';
  }

  function onMessage(event) {
    var message = event.data;
    if (typeof message === 'string') {
      try {
        message = JSON.parse(message);
      } catch (error) {
        return;
      }
    }
    if (!message || typeof message.type !== 'string') return;

    if (message.type === 'context') {
      meta.dataset.windowTitle = message.windowTitle || '';
      if (typeof message.app === 'string') meta.dataset.app = message.app;
      setMeta();
      return;
    }

    if (message.type === 'captured') {
      captureInfo = { width: message.width || 0, height: message.height || 0 };
      setMeta();
      return;
    }

    if (message.type === 'delta') {
      if (!currentAnswer) currentAnswer = addThinking('看着画面想');
      var stick = atBottom();
      if (currentAnswer.classList.contains('thinking')) {
        currentAnswer.classList.remove('thinking');
        currentAnswer.innerHTML = '';
        currentAnswer.textContent = '';
      }
      currentAnswer.textContent += message.text || '';
      if (stick) scrollToBottom();
      return;
    }

    if (message.type === 'done') {
      if (!currentAnswer) currentAnswer = addAnswer();
      currentAnswer.classList.remove('thinking');
      var text = currentAnswer.textContent || '';
      if (text.trim() === '') currentAnswer.textContent = '（模型没有输出内容）';
      history.push({ role: 'assistant', text: text });
      currentAnswer = null;
      setState('done');
      return;
    }

    if (message.type === 'error') {
      if (currentAnswer && currentAnswer.classList.contains('thinking')) {
        currentAnswer.remove();
      }
      currentAnswer = null;
      addError(message.message || '出错了');
      setState('idle');
      return;
    }

    if (message.type === 'reset') {
      history = [];
      currentAnswer = null;
      feed.innerHTML = '';
      renderEmpty();
      setState('idle');
      return;
    }

    if (message.type === 'hint') {
      showHint(message.text || '');
      return;
    }

    if (message.type === 'focus') {
      input.focus();
      input.select();
    }
  }

  input.addEventListener('input', autosize);
  input.addEventListener('keydown', function (event) {
    if (event.key === 'Enter' && !event.shiftKey) {
      event.preventDefault();
      submit();
    }
  });
  sendBtn.addEventListener('click', submit);
  closeBtn.addEventListener('click', function () {
    post({ type: 'close' });
  });
  recaptureBtn.addEventListener('click', function () {
    post({ type: 'recapture' });
    showHint('已重新截取当前窗口');
    window.setTimeout(function () {
      showHint('');
    }, 1500);
  });

  document.addEventListener('keydown', function (event) {
    if (event.key === 'Escape') post({ type: 'close' });
  });

  if (bridge) {
    bridge.addEventListener('message', onMessage);
  } else {
    showHint('浏览器预览模式：这里只用于调样式，提问要走桌面壳。');
    fetch('/game-pet/state')
      .then(function (response) {
        return response.json();
      })
      .then(function (data) {
        if (data && data.model) {
          meta.textContent = '模型 ' + data.model + '（预览模式）';
        }
      })
      .catch(function () {});
  }

  renderEmpty();
  setState('idle');
  autosize();
  window.setTimeout(function () {
    if (bridge) input.focus();
  }, 60);
  post({ type: 'ready' });
})();
