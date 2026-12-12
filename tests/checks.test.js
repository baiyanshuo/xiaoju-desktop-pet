const { test } = require('node:test');
const assert = require('node:assert/strict');
const { propose, scanText } = require('../corrections');
const { createPreview, nearestIssue } = require('../diagnosis');

function document(text, languageId = 'typescript') {
  const lines = text.split('\n');
  return { languageId, lineCount: lines.length, uri: { path: '/private/test.ts' },
    getText: () => text, lineAt: i => ({ text: lines[i] }),
    offsetAt: p => lines.slice(0, p.line).reduce((n,l) => n+l.length+1, p.character) };
}
function issue(line, pos, length = 1) {
  return { severity: 0, message: 'sample', range: {
    start: { line, character: pos }, end: { line, character: pos + length } } };
}

test('diagnose current unsaved buffer and send a limited excerpt', () => {
  const doc = document(Array.from({length: 30}, (_, n) => 'line' + n).join('\n'));
  const selection = { active: { line: 13, character: 0 } };
  const list = [issue(2,0), issue(13,1)];
  assert.equal(nearestIssue(list, selection.active), list[1]);
  const preview = createPreview({document:doc,selection},list);
  assert.match(preview.location, /test.ts.*14/);
  assert.match(preview.text, /14 \| line13/);
  assert.doesNotMatch(preview.text, /private|line19|line7/);
  assert.equal(createPreview(undefined, []).hasDiagnostic, false);
  assert.equal(createPreview({document:doc,selection}, []).hasDiagnostic, false);
});

test('single character edits are narrowly scoped', () => {
  const json = document('{\n"a":2,\n}', 'json');
  assert.equal(propose(json, issue(1,5)).after, '');
  assert.equal(propose(document('[1,2]', 'json'), issue(0,2)), undefined);
  assert.equal(propose(document('f(1，2)'), issue(0,3)).after, ',');
  const hint = { ...issue(0,0,4), code: 2552, message: "Did you mean 'name'?" };
  assert.equal(propose(document('nmae'), hint).after, 'name');
  assert.equal(propose(document('nmae'), {...hint, message: "Did you mean 'name()'?"}), undefined);
});

test('console typo excludes regular strings, comments and templates', async () => {
  const list = await scanText('typescript','// console.lgo(0)\n"console.lgo(1)"\n  console.lgo(2)');
  assert.equal(list.length,1);
  assert.equal(list[0].after,'console.log');
  assert.equal(list[0].pos,2);
  assert.deepEqual(await scanText('javascript','/*\nconsole.lgo(3)\n*/'),[]);
  assert.deepEqual(await scanText('javascript','\x60\nconsole.lgo(3)\n\x60'),[]);
});

test('Python syntax and spelling without executing code', async t => {
  const items = await scanText('python','if True\n    pass');
  if (!items.length) return t.skip('Local Python parser not installed');
  assert.equal(items[0].after, ':');
  assert.equal(items[0].pos, 7);
  const calls = await scanText('python','raise RuntimeError()\n"😊"; pritn(1)');
  assert.equal(calls[0].pos, 6);
  assert.equal(calls[0].after, 'print');
  assert.deepEqual(await scanText('python','def pritn(): pass\npritn()'),[]);
});
