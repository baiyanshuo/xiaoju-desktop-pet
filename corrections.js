const { execFile } = require('node:child_process');
const fs = require('node:fs');
const path = require('node:path');

const MAX_SCAN = 256 * 1024;
const jsLanguages = new Set(['javascript', 'javascriptreact', 'typescript', 'typescriptreact']);
const punctuation = new Map(Object.entries({ '，': ',', '：': ':', '；': ';', '（': '(', '）': ')', '。': '.' }));

function installedPython() {
  // Never resolve interpreters from the user's project or run startup customizations.
  if (!process.env.LOCALAPPDATA) return;
  const base = path.join(process.env.LOCALAPPDATA, 'Programs', 'Python');
  try {
    return fs.readdirSync(base).filter(name => /^Python3\d+$/.test(name))
      .sort((a, b) => Number(b.slice(6)) - Number(a.slice(6)))
      .map(name => path.join(base, name, 'python.exe')).find(file => fs.existsSync(file));
  } catch { return undefined; }
}

const python = installedPython();
function pythonIssues(text) {
  if (!python) return Promise.resolve([]);
  return new Promise(resolve => {
    const job = execFile(python, ['-I', '-S', '-B', path.join(__dirname, 'python_check.py')],
      { windowsHide: true, timeout: 1800, maxBuffer: 65536 }, (error, stdout) => {
        if (error) return resolve([]);
        try {
          const lines = text.split('\n');
          const items = JSON.parse(stdout);
          for (const issue of items) {
            // Editor positions are UTF-16, not Python character indices.
            issue.pos = Array.from(lines[issue.line]).slice(0, issue.pos).join('').length;
          }
          resolve(items);
        } catch { resolve([]); }
      });
    job.stdin.on('error', () => {});
    job.stdin.end(text, 'utf8');
  });
}


const catalog = require('./languages.json');
const profiles = new Map();
for (const language of catalog.languages) {
  const profile = {
    ...language, mask: new RegExp(catalog.masks[language.syntax], 'g'),
    patterns: language.rules.map(([pattern, after]) => [new RegExp(pattern), after]),
  };
  for (const id of language.ids) profiles.set(id, profile);
}
const calls = new RegExp(catalog.call, 'g');
const header = new RegExp(catalog.pythonHeader);
const supports = id => profiles.has(id);

async function scanText(language, text) {
  const profile = profiles.get(language);
  if (!profile || !text || text.length > MAX_SCAN) return [];
  if (language === 'python' && python) return pythonIssues(text);
  const {syntax, mask, patterns, typos} = profile;
  const source = text.replace(/\r\n?/g, '\n');
  // Keep columns in UTF-16 units so fixes apply at the right offset even after emoji.
  const clean = source.replace(mask, s => s.replace(/[^\n]/g, /^[\x60"']/.test(s) ? '_' : ' '));
  const lines = clean.split('\n');
  const issues = [];
  const trailing = syntax === 'json' ? clean.search(/,(?=\s*[}\]])/) : -1;
  let offset = 0;
  for (let line = 0; line < lines.length && issues.length < 40; line++) {
    const code = lines[line];
    const comma = trailing - offset;
    offset += code.length + 1;
    if (code.length > 2000 || !code.trim()) continue;
    const add = (pos, before, after, message) => issues.push({line, pos, before, after, message, warning:true});
    if (comma >= 0 && comma < code.length) {
      add(comma, ',', '', 'JSON 末项后多了一个逗号');
      continue;
    }
    if (!['html','yaml','shell','ps'].includes(syntax)) {
      const pos = code.search(/[，；：（）｛｝【】＝]/);
      if (pos >= 0) {
        add(pos, code[pos], catalog.ascii[catalog.wide.indexOf(code[pos])], '请检查中文标点');
        continue;
      }
    }
    if (language === 'python' && header.test(code) && !/[:\\\[{]/.test(code) &&
        code.split('(').length === code.split(')').length && lines[line+1]?.trim() &&
        lines[line+1].search(/\S/) > code.search(/\S/)) {
      add(code.trimEnd().length, '', ':', '代码块开头可能缺少冒号');
      continue;
    }
    for (const [pattern, after] of patterns) {
      const m = pattern.exec(code);
      if (!m) continue;
      const prefix = m[1].length;
      add(m.index+prefix, m[0].slice(prefix), after, profile.name+' · 请检查'+(after.trim()?'拼写':'缩进'));
      break;
    }
    for (const m of code.matchAll(calls)) {
      const key = m[2];
      if (!Object.hasOwn(typos,key)) continue;
      const root = key.split('.')[0].replace(/!$/, '');
      if (new RegExp('\\b(?:def|func|function|fn|class|let|var|const|void|int|local|fun|val)\\s+'+root+'\\b').test(clean)) continue;
      add(m.index+m[1].length, key, typos[key], profile.name+' · 函数名可能拼错了');
    }
  }
  if (!issues.length && ['python','js','c','php','rust','json','css','lua','sql'].includes(syntax) &&
      !(syntax==='js' && clean.includes('/')) && !(syntax==='rust' && source.includes("'")) &&
      !(syntax==='c' && /#if|#define/.test(clean))) {
    const stack = [], opens='([{', closes=')]}';
    for (const m of clean.matchAll(/[()[\]{}]/g)) {
      const i = closes.indexOf(m[0]);
      if (i < 0) stack.push(m.index);
      else if (stack.length && clean[stack.at(-1)] === opens[i]) stack.pop();
      else return [bracket(clean,m.index,'右括号 '+m[0]+' 与前面的代码不匹配')];
    }
    const pos=stack.at(-1);
    if (pos!==undefined) return [bracket(clean,pos,'左括号 '+clean[pos]+' 可能缺少对应的 '+closes[opens.indexOf(clean[pos])])];
  }
  return issues;
}
function bracket(clean,pos,message) {
  const prefix=clean.slice(0,pos);
  return {line:prefix.split('\n').length-1, pos:pos-prefix.lastIndexOf('\n')-1, message, warning:true};
}
// Only construct a small, reviewable edit from an editor diagnostic or our local parser.
// No command, range or replacement text is ever taken from the model response.
function propose(document, diagnostic) {
  const { start, end } = diagnostic.range;
  if (start.line >= document.lineCount || start.line !== end.line) return;
  const text = document.lineAt(start.line).text;
  const pos = start.character;
  const old = text.slice(pos, end.character);
  const code = Number(diagnostic.code?.value ?? diagnostic.code);
  const token = text[pos];
  let edit = diagnostic.localEdit;
  if (!edit && document.languageId === 'json' && token === ',' && document.lineCount < 12000) {
    const raw = document.getText();
    if (raw.length > MAX_SCAN) return;
    const offset = document.offsetAt(start);
    if (!/^,\s*[}\]]/.test(raw.slice(offset))) return;
    try { JSON.parse(raw.slice(0, offset) + raw.slice(offset + 1)); } catch { return; }
    edit = { before: ',', after: '' };
  }
  if (!edit && diagnostic.severity === 0 && punctuation.has(token) && old.length <= 1) {
    edit = { before: token, after: punctuation.get(token) };
  }
  if (!edit && [2551, 2552].includes(code) && jsLanguages.has(document.languageId) && /^[\w$]{1,40}$/.test(old)) {
    const match = /(?:Did you mean|你是否指的是|你的意思是)\s*['"“‘]([\w$]{1,40})['"”’]/i.exec(diagnostic.message);
    if (match && match[1] !== old) edit = { before: old, after: match[1] };
  }
  if (!edit || pos > text.length || !text.startsWith(edit.before, pos)) return;
  const { before, after } = edit;
  const label = !before ? '补上 ' + after : !after ? '删除多余的逗号' : before + ' → ' + after;
  return { line: start.line, pos, before, after, label };
}

module.exports = { MAX_SCAN, scanText, propose, supports };
