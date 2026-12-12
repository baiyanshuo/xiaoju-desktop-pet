"""Read one unsaved Python buffer from stdin. Never import or run the program."""
import ast
import json
import sys


def check(source):
    try:
        tree = ast.parse(source)
    except SyntaxError as error:
        text = (error.text or "").rstrip("\r\n")
        pos = max(0, (error.offset or 1) - 1)
        result = dict(line=max(0, (error.lineno or 1) - 1), pos=pos, message=error.msg)
        if error.msg == "expected ':'" and pos <= len(text):
            result.update(before="", after=":", message="这里缺少冒号")
        elif error.msg.startswith("invalid character") and pos < len(text):
            old = text[pos]
            new = {"，": ",", "：": ":", "（": "(", "）": ")", "。": ".", "；": ";"}.get(old)
            if new:
                result.update(before=old, after=new, message="代码中使用了中文标点")
        return [result]
    # AST offsets are in UTF-8 bytes. Convert them before returning to the editor.
    typos = {"pritn": "print", "prnit": "print", "pirnt": "print",
             "prinrt": "print", "rnage": "range", "inptu": "input", "imput": "input"}
    names = set()
    calls = []
    for node in ast.walk(tree):
        if isinstance(node, ast.Name) and isinstance(node.ctx, ast.Store):
            names.add(node.id)
        elif isinstance(node, (ast.FunctionDef, ast.AsyncFunctionDef, ast.ClassDef)):
            names.add(node.name)
        elif isinstance(node, ast.arg):
            names.add(node.arg)
        elif isinstance(node, ast.alias):
            names.add(node.asname or node.name.split(".")[0])
        elif isinstance(node, ast.Call) and isinstance(node.func, ast.Name) and node.func.id in typos:
            calls.append(node.func)
    lines = source.split("\n")
    issues = []
    for call in calls:
        if call.id in names:
            continue
        line = call.lineno - 1
        pos = len(lines[line].encode("utf-8")[:call.col_offset].decode("utf-8"))
        issues.append(dict(line=line, pos=pos, before=call.id, after=typos[call.id],
                           message="内置函数名可能拼错了", warning=True))
    return issues[:40]


if __name__ == "__main__":
    print(json.dumps(check(sys.stdin.buffer.read().decode("utf-8"))))
