const {test}=require('node:test');
const assert=require('node:assert/strict');
const {scanText,supports,propose}=require('../corrections');
const {languages}=require('../languages.json');
const cases={
 c:['pritnf(1);','printf(1);'], cpp:['std::cuot << 1;','std::cout << 1;'],
 python:['pritn(1)','print(1)'],javascript:['cosnole.log(1)','console.log(1)'],
 typescript:['console.lgo(2)','console.log(2)'],java:['System.out.pritnln(1);','System.out.println(1);'],
 csharp:['Console.Writeline(1);','Console.WriteLine(1);'],go:['fmt.Prinln(1)','fmt.Println(1)'],
 rust:['pritnln!("ok");','println!("ok");'],kotlin:['pritnln(1)','println(1)'],
 swift:['pritn(1)','print(1)'],dart:['pritn(1);','print(1);'],php:['ehco 1;','echo 1;'],
 ruby:['ptus 1','puts 1'],lua:['pritn(1)','print(1)'],r:['pritn(1)','print(1)'],
 matlab:['dsip(1)','disp(1)'],sql:['SELETC 1;','SELECT 1;'],shellscript:['ehco 1','echo 1'],
 powershell:['Write-Hsot 1','Write-Host 1'],html:['<div calss="demo">','<div class="demo">'],
 vue:['<input v-mdoel="x">','<input v-model="x">'],css:['a { dispaly: flex; }','a { display: flex; }'],
 json:['{"a":1,}','{"a":1}'],yaml:['\tchild: ok','  child: ok']
};
for (const {name,ids} of languages) test(name+' detection and exact editor fix',async()=>{
 const [input,output]=cases[ids[0]];
 for (const id of ids) {
   assert.ok(supports(id));
   const [item]=await scanText(id,input);
   assert.ok(item,id);
   const doc={languageId:id,lineCount:1,lineAt:()=>({text:input})};
   const {pos,before,after}=item;
   const edit=propose(doc,{range:{start:{line:0,character:pos},end:{line:0,character:pos+before.length}},localEdit:{before,after}});
   assert.ok(edit,id);
   assert.equal(input.slice(0,pos)+edit.after+input.slice(pos+edit.before.length),output);
   assert.deepEqual(await scanText(id,output),[]);
 }
});
test('skip comments, strings, template text and declarations',async()=>{
 for (const [id,code] of [['java','/* System.out.pritnln(1); （ */'],['go','s := "fmt.Prinln(1)；"'],
   ['typescript','const cosnole = {}; \ncosnole.log(1)'],['html','<!-- <img scr="a"> -->'],
   ['sql',"SELECT '；(' -- SELETC"],['rust',"fn x<'a>(s: &'a str) {}"],['json','{"a":",}"}']])
     assert.deepEqual(await scanText(id,code),[],id);
});
test('unbalanced brackets are diagnostics only',async()=>{
 const [bad]=await scanText('java','void f() {\n  foo(1];\n}');
 assert.equal(bad.line,1);
 assert.equal(bad.after,undefined);
 assert.match(bad.message,/括号/);
});
