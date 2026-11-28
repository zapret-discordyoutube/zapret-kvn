// The bridge between the app and Monaco (the editor of VS Code). Messages from the app: {t:'init'|'text'|'theme'|'readonly'|'focus'|'goto'}.
// Messages to the app: {t:'ready'}, {t:'changed', text}, {t:'save'}, {t:'markers', errors, warnings}.
const post = m => window.chrome.webview.postMessage(m);
let editor = null, quiet = false, timer = 0, schemaLoaded = false;

function themeFor(o) {
  const dark = !!o.dark, bg = o.background || (dark ? '#1f1f1f' : '#ffffff');
  monaco.editor.defineTheme('kvn', { base: dark ? 'vs-dark' : 'vs', inherit: true, rules: [], colors: { 'editor.background': bg, 'editorGutter.background': bg } });
  monaco.editor.setTheme('kvn');
}

function setSchema(text) {
  if (schemaLoaded || !text) return; schemaLoaded = true;
  try {
    const schema = JSON.parse(text); const json = monaco.json ?? monaco.languages?.json;
    json.jsonDefaults.setDiagnosticsOptions({ validate: true, allowComments: false, enableSchemaRequest: false, schemas: [{ uri: 'https://kvn.schema/singbox.json', fileMatch: ['*'], schema }] });
  } catch (e) { /* the editor works without the schema: no completion from it */ }
}

function init(o) {
  themeFor(o);
  editor = monaco.editor.create(document.getElementById('e'), {
    value: o.text || '', language: o.language || 'plaintext', readOnly: !!o.readOnly, automaticLayout: true, fontFamily: 'Cascadia Mono, Consolas, monospace', fontSize: o.fontSize || 13,
    minimap: { enabled: o.minimap !== false }, lineNumbers: 'on', folding: true, glyphMargin: false, wordWrap: o.wordWrap ? 'on' : 'off', tabSize: 2, insertSpaces: true, detectIndentation: false,
    bracketPairColorization: { enabled: true }, guides: { bracketPairs: true, indentation: true }, scrollBeyondLastLine: false, renderWhitespace: 'selection', smoothScrolling: true, cursorSmoothCaretAnimation: 'on',
    cursorBlinking: 'smooth', multiCursorModifier: 'alt', mouseWheelZoom: true, formatOnPaste: o.language === 'json', matchBrackets: 'always', occurrencesHighlight: 'singleFile', selectionHighlight: true,
    renderLineHighlight: 'all', contextmenu: true, quickSuggestions: o.language === 'json', links: false, unicodeHighlight: { ambiguousCharacters: false, invisibleCharacters: false }, padding: { top: 6, bottom: 6 },
  });
  editor.onDidChangeModelContent(() => { if (quiet) return; clearTimeout(timer); timer = setTimeout(() => post({ t: 'changed', text: editor.getValue() }), 200); });
  editor.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.KeyS, () => post({ t: 'save' }));
  monaco.editor.onDidChangeMarkers(() => {
    const all = monaco.editor.getModelMarkers({}); post({ t: 'markers', errors: all.filter(m => m.severity === monaco.MarkerSeverity.Error).length, warnings: all.filter(m => m.severity === monaco.MarkerSeverity.Warning).length });
  });
}

window.chrome.webview.addEventListener('message', e => {
  const m = e.data;
  if (m.t === 'init') init(m);
  else if (m.t === 'schema') setSchema(m.text);
  else if (!editor) return;
  else if (m.t === 'text') { if (editor.getValue() !== m.text) { quiet = true; editor.setValue(m.text); quiet = false; } }
  else if (m.t === 'theme') themeFor(m);
  else if (m.t === 'readonly') editor.updateOptions({ readOnly: !!m.value });
  else if (m.t === 'focus') editor.focus();
  else if (m.t === 'goto') { editor.revealLineInCenter(m.line); editor.setPosition({ lineNumber: m.line, column: m.column || 1 }); editor.focus(); }
});
post({ t: 'ready' });
