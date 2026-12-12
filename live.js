const vscode = require('vscode');
const { nearestIssue } = require('./diagnosis');
const { MAX_SCAN, scanText, propose, supports } = require('./corrections');

function createLiveChecks(context, notify) {
  const { window, workspace, languages, commands } = vscode;
  const hint = window.createTextEditorDecorationType({
    after: { margin: '0 0 0 1.5em', fontStyle: 'italic' },
    light: { after: { color: '#a54a16' } },
    dark: { after: { color: '#ffbb83' } },
  });
  const fixButton = window.createStatusBarItem(vscode.StatusBarAlignment.Right, 51);
  fixButton.command = 'bugPet.correct';
  let enabled = false, timer, generation = 0, cached, shown, canCorrect = false;

  function setCorrection(on) {
    if (canCorrect !== on) {
      canCorrect = on;
      void commands.executeCommand('setContext', 'bugPet.canCorrect', on);
    }
    if (!on) fixButton.hide();
  }

  function clear() {
    clearTimeout(timer);
    generation++;
    if (shown?.editor) shown.editor.setDecorations(hint, []);
    shown = undefined;
    setCorrection(false);
  }

  function localIssues(doc) {
    if (cached?.doc === doc && cached.version === doc.version && cached.language === doc.languageId) return cached.items;
    const supported = supports(doc.languageId);
    const small = supported && doc.lineCount < 12000 && doc.offsetAt(doc.lineAt(doc.lineCount - 1).range.end) <= MAX_SCAN;
    const items = small ? scanText(doc.languageId, doc.getText()) : Promise.resolve([]);
    cached = { doc, language: doc.languageId, version: doc.version, items };
    return items;
  }

  async function read(editor) {
    if (!editor) return {};
    const doc = editor.document;
    const version = doc.version;
    const cursor = editor.selection.active;
    const local = await localIssues(doc);
    if (doc.isClosed || doc.version !== version || editor !== window.activeTextEditor) return { stale: true };
    const diagnostics = languages.getDiagnostics(doc.uri).filter(d => d.severity <= 1);
    for (const item of local) {
      if (item.line < 0 || item.line >= doc.lineCount) continue;
      const width = item.before?.length || 0;
      const range = new vscode.Range(item.line, item.pos, item.line, item.pos + width);
      const localEdit = item.after === undefined ? undefined : { before: item.before, after: item.after };
      const native = diagnostics.find(d => d.range.start.line === item.line &&
        d.range.start.character <= item.pos + width && d.range.end.character >= item.pos);
      if (native) {
        if (localEdit) diagnostics[diagnostics.indexOf(native)] = {
          range, localEdit, message: native.message, code: native.code, source: native.source, severity: native.severity,
        };
        continue;
      }
      const suggestion = localEdit && width && item.after?.trim() ? '，' + item.before + ' 是否应为 ' + item.after + '？' : '';
      diagnostics.push({ range, severity: item.warning ? 1 : 0, source: '小橘', message: item.message + suggestion, localEdit });
    }
    const issue = nearestIssue(diagnostics, cursor);
    const fix = issue && ['file', 'untitled'].includes(doc.uri.scheme) ? propose(doc, issue) : undefined;
    return { editor, doc, version, issue, fix };
  }

  function schedule(delay = 650, reset = false) {
    if (!enabled) return;
    if (reset) clear();
    clearTimeout(timer);
    const ticket = ++generation;
    timer = setTimeout(async () => {
      const state = await read(window.activeTextEditor);
      if (ticket !== generation || state.stale) return;
      clear();
      shown = state;
      const { editor, issue, fix } = state;
      notify(Boolean(issue), fix?.label, issue?.message?.slice(0, 120),
        issue ? (editor.document.isUntitled ? '未命名文件' : editor.document.uri.path.split('/').pop()) +
           ' · 第 ' + (issue.range.start.line + 1) + ' 行' : undefined);
      if (!issue) return;
      const line = issue.range.start.line;
      const message = issue.message.replace(/\s+/g, ' ').slice(0, 76);
      const text = fix ? fix.label + '   Alt+Q 修正' : message + '   Alt+Q 查看修复';
      editor.setDecorations(hint, [{
        range: editor.document.lineAt(line).range,
        renderOptions: { after: { contentText: '小橘 · ' + text } },
      }]);
      fixButton.text = '$(lightbulb) 第 ' + (line + 1) + ' 行' + (fix ? '修正' : '快速修复');
      fixButton.tooltip = (fix?.label || '查看 VS Code 提供的修复选项') + '  (Alt+Q)';
      fixButton.show();
      setCorrection(true);
    }, delay);
  }

  async function correct(state) {
    const stale = '代码已变化，请重新查看小橘提示。';
    if (!enabled || !state?.issue || state.editor !== window.activeTextEditor ||
        state.doc !== state.editor.document || state.doc.isClosed || state.doc.version !== state.version) return stale;
    if (!state.fix) {
      const pos = state.issue.range.start;
      state.editor.selection = new vscode.Selection(pos, pos);
      state.editor.revealRange(state.issue.range);
      await commands.executeCommand('editor.action.quickFix');
      return '';
    }
    const { line, pos, before, after } = state.fix;
    const range = new vscode.Range(line, pos, line, pos + before.length);
    if (state.doc.getText(range) !== before) return stale;
    try {
      const changed = await state.editor.edit(builder => builder.replace(range, after),
        { undoStopBefore: true, undoStopAfter: true });
      if (changed) {
        schedule(200, true);
        window.setStatusBarMessage('小橘已修正第 ' + (line + 1) + ' 行，Ctrl+Z 可撤销', 4000);
        return '';
      }
    } catch { /* The editor may have closed or become read-only. */ }
    return '未能修改当前文件，请检查是否只读。';
  }

  context.subscriptions.push(hint, fixButton,
    commands.registerCommand('bugPet.correct', async () => {
      const error = await correct(shown);
      if (error) window.setStatusBarMessage(error, 3500);
    }),
    window.onDidChangeActiveTextEditor(() => { cached = undefined; schedule(200, true); }),
    window.onDidChangeTextEditorSelection(e => {
      if (e.textEditor === window.activeTextEditor) schedule(450, true);
    }),
    workspace.onDidChangeTextDocument(e => {
      if (e.document === window.activeTextEditor?.document && e.contentChanges.length) schedule(700, true);
    }),
    languages.onDidChangeDiagnostics(e => {
      const current = window.activeTextEditor?.document.uri.toString();
      if (current && e.uris.some(uri => uri.toString() === current)) schedule(300, true);
    }),
    { dispose() { clearTimeout(timer); generation++; } });
  return { read, correct, start() { enabled = true; schedule(100, true); },
    stop() { enabled = false; cached = undefined; clear(); } };
}

module.exports = { createLiveChecks };
