const fs = require('node:fs');
const path = require('node:path');
const vscode = require('vscode');

// Only a time-limited "show" signal is accepted. The launcher cannot request analysis.
function watchLauncher(context, show, hide) {
  if (process.platform !== 'win32' || !process.env.LOCALAPPDATA) return;
  const dir = path.join(process.env.LOCALAPPDATA, 'Programs', 'BugPet-VSCode', 'Mikan');
  if (!fs.existsSync(dir) || path.resolve(process.execPath).toLowerCase() !== path.join(dir, '..', 'Code.exe').toLowerCase()) return;
  const signal = path.join(dir, 'show.request');
  const owner = path.join(dir, 'current.window');
  const mine = String(process.pid);
  let active = false;
  function ownerId() {
    try { return fs.readFileSync(owner, 'utf8'); } catch { return ''; }
  }
  function claim() {
    if (ownerId() !== mine) fs.writeFileSync(owner, mine);
    active = true;
  }
  function check() {
    const current = ownerId();
    if (active && current !== mine) {
      active = false;
      hide();
    }
    if (active || !vscode.window.state.focused) return;
    try {
      if (!current && Date.now() - fs.statSync(signal).mtimeMs > 90000) return;
      if (fs.existsSync(signal)) fs.unlinkSync(signal);
      claim();
    } catch { return; }
    show();
  }
  // A single desktop pet follows the focused editor across folder changes and windows.
  let timer;
  const watcher = fs.watch(dir, { persistent: false }, () => {
    clearTimeout(timer);
    timer = setTimeout(check, 100);
  });
  watcher.on('error', () => watcher.close());
  context.subscriptions.push(vscode.window.onDidChangeWindowState(check),
    { dispose() { clearTimeout(timer); watcher.close(); } });
  check();
  return { claim, close() {
    active = false;
    if (ownerId() !== mine) return;
    for (const file of [signal, owner]) {
      try { fs.unlinkSync(file); } catch { /* Already removed. */ }
    }
  } };
}

module.exports = { watchLauncher };
