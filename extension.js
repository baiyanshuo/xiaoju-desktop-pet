const vscode = require('vscode');
const { spawn } = require('node:child_process');
const fs = require('node:fs');
const path = require('node:path');
const { createInterface } = require('node:readline');
const { MAX_PREVIEW_LENGTH, createPreview, validateSettings, explain } = require('./diagnosis');
const { createLiveChecks } = require('./live');
const { watchLauncher } = require('./launcher');

const SETTINGS_KEY = 'bugPet.modelSettings';
function secretKey(endpoint) {
  return `bugPet.apiKey:${new URL(endpoint).origin}`;
}

function activate(context) {
  let companion;
  let capture;
  let request;
  let sequence = 0;
  let suspended = false;
  const live = createLiveChecks(context, (hasDiagnostic, fix, note, location) => {
    if (companion) send(companion, { type: 'hint', hasDiagnostic, text: fix || '', note, location });
  });

  function settings() {
    return context.globalState.get(SETTINGS_KEY, {});
  }

  // Provision this same user's standalone client only during its explicit installation.
  // No key is logged, put on a command line, or written to an intermediate file.
  async function provisionDesktop() {
    if (process.platform !== 'win32' || !process.env.LOCALAPPDATA) return;
    const dir = path.join(process.env.LOCALAPPDATA, 'Xiaoju');
    const marker = path.join(dir, 'setup.request');
    if (!fs.existsSync(marker) || fs.existsSync(path.join(dir, 'model.dat'))) return;
    if (Date.now() - fs.statSync(marker).mtimeMs > 15 * 60000) return;
    const active = settings();
    if (!active.endpoint || !active.model) return;
    const key = await context.secrets.get(secretKey(active.endpoint));
    if (!key) return;
    fs.unlinkSync(marker);
    const helper = spawn(context.asAbsolutePath('dist/BugPet.exe'), ['--initialize'],
      { stdio: ['pipe','ignore','ignore'], windowsHide: true });
    helper.on('error', () => {});
    helper.stdin.on('error', () => {});
    helper.stdin.end(JSON.stringify({ ...active, key }) + '\n', 'utf8');
  }
  void provisionDesktop().catch(() => {});

  function send(process, message) {
    if (process === companion && process.stdin.writable) {
      process.stdin.write(JSON.stringify(message) + '\n');
    }
  }

  async function handle(process, message) {
    switch (message.action) {
      case 'closed':
        desktop?.close();
        break;
      case 'capture': {
        if (suspended) return;
        request?.abort();
        const id = ++sequence;
        capture = undefined;
        const editor = vscode.window.activeTextEditor;
        const state = await live.read(editor);
        if (process !== companion || id !== sequence) return;
        if (state.stale) {
          send(process, { type: 'failure', text: '文件已切换或更改，请再点一下小橘。' });
          return;
        }
        const preview = createPreview(editor, state.issue ? [state.issue] : []);
        capture = { ...preview, id, state };
        const activeSettings = settings();
        send(process, { type: 'preview', ...preview, id, fix: state.fix?.label,
          endpoint: activeSettings.endpoint || '', model: activeSettings.model, autoAnalyze: activeSettings.autoAnalyze });
        break;
      }
      case 'correct': {
        if (!capture || capture.id !== message.id || !capture.state.fix) return;
        const error = await live.correct(capture.state);
        send(process, { type: 'corrected', id: message.id, error: Boolean(error), text: error || '已修正，可用 Ctrl+Z 撤销' });
        break;
      }
      case 'settings': {
        send(process, { type: 'settings', ...settings() });
        break;
      }
      case 'saveSettings': {
        try {
          const next = validateSettings(message.endpoint, message.model);
          next.autoAnalyze = message.autoAnalyze === true;
          if (message.keyAction === 'replace') await context.secrets.store(secretKey(next.endpoint), message.key);
          if (message.keyAction === 'clear') await context.secrets.delete(secretKey(next.endpoint));
          await context.globalState.update(SETTINGS_KEY, next);
          send(process, { type: 'settingsSaved', endpoint: next.endpoint, model: next.model });
        } catch (error) {
          send(process, { type: 'settingsError', text: error.message });
        }
        break;
      }
      case 'analyze': {
        if (!capture || message.id !== capture.id) return;
        const { text, id, requestId } = message;
        const reply = { type: 'result', id, requestId };
        const activeSettings = settings();
        if (message.endpoint !== activeSettings.endpoint || !activeSettings.endpoint || !activeSettings.model) {
          send(process, { ...reply, error: true, text: '请先配置模型 API，再确认发送地址。' });
          return;
        }
        if (typeof text !== 'string' || !text.trim() || text.length > MAX_PREVIEW_LENGTH
            || (!capture.hasDiagnostic && text.replace(/\r\n/g, '\n').trim() === capture.text.trim())) {
          send(process, { ...reply, error: true, text: '请填写实际报错，并将预览控制在 16000 个字符以内。' });
          return;
        }
        request?.abort();
        const controller = new AbortController();
        request = controller;
        try {
          const key = await context.secrets.get(secretKey(activeSettings.endpoint));
          if (controller.signal.aborted) return;
          const answer = await explain(activeSettings, key, text, controller.signal, usage => { reply.usage = usage; });
          if (!controller.signal.aborted) send(process, { ...reply, text: answer });
        } catch (error) {
          if (!controller.signal.aborted) send(process, { ...reply, error: true, text: error.message });
        } finally {
          if (request === controller) request = undefined;
        }
        break;
      }
      case 'cancel':
        request?.abort();
        break;
    }
  }

  function show() {
    if (process.platform !== 'win32') {
      void vscode.window.showInformationMessage('报错桌宠的桌面窗口目前支持 Windows。');
      return;
    }
    suspended = false;
    if (companion) {
      live.start();
      send(companion, { type: 'show' });
      return;
    }
    const child = spawn(context.asAbsolutePath('dist/BugPet.exe'), [], {
      stdio: ['pipe', 'pipe', 'ignore'],
    });
    companion = child;
    live.start();
    child.stdin.on('error', () => {});
    const lines = createInterface({ input: child.stdout, crlfDelay: Infinity });
    lines.on('line', line => {
      if (companion !== child) return;
      try {
        void handle(child, JSON.parse(line)).catch(() => {
          send(child, { type: 'failure', text: '桌宠无法读取编辑器或配置，请再试一次。' });
        });
      } catch {
        send(child, { type: 'failure', text: '桌宠收到无法读取的消息，请再试一次。' });
      }
    });
    child.once('error', () => {
      void vscode.window.showErrorMessage('桌宠启动失败。请重新安装 VSIX 扩展，并确认 Windows 支持 .NET Framework 4.x。');
    });
    child.once('close', code => {
      lines.close();
      if (companion !== child) return;
      companion = undefined;
      live.stop();
      capture = undefined;
      request?.abort();
      if (code) void vscode.window.showErrorMessage('桌宠窗口已异常退出，可以从状态栏重新打开。');
    });
  }

  const launcher = vscode.window.createStatusBarItem(vscode.StatusBarAlignment.Right, 50);
  launcher.text = '$(bug) 报错桌宠';
  launcher.tooltip = '显示报错桌宠';
  launcher.command = 'bugPet.show';
  launcher.show();
  const desktop = watchLauncher(context, show, () => {
    suspended = true;
    live.stop();
    if (companion) send(companion, { type: 'standby' });
  });
  const launchCommand = vscode.commands.registerCommand('bugPet.show', () => {
    desktop?.claim();
    show();
  });
  const diagnoseCommand = vscode.commands.registerCommand('bugPet.diagnose', () => {
    desktop?.claim();
    show();
    if (companion) return handle(companion, { action: 'capture' });
  });
  context.subscriptions.push(launcher, launchCommand, diagnoseCommand, {
    dispose() {
      request?.abort();
      companion?.stdin.end();
    },
  });
}

module.exports = { activate };
