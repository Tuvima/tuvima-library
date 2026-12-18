// From the repository root after rendering the Dashboard frame. All output stays under .tmp.
const fs = require('node:fs'), path = require('node:path')
const read = p => fs.readFileSync(p, 'utf8')
const source = f => read(path.join(__dirname,f))
const web = 'src/MediaEngine.Web/wwwroot/'
const dir = '.tmp/world-render/'
const frame = read(dir+'frame.html')
if(!frame.includes('tl-editor-window__tabs') || !frame.includes('id="workspace"')) throw Error('Unexpected EditorWindowChrome layout')
const data = process.argv[2] ? JSON.parse(read(process.argv[2])) : {
  books:[{name:'Leviathan Wakes',formats:[{kind:'Book'},{kind:'Audiobook'}]}],
  people:['Alex Kamal','Amos Burton','Jim Holden','Joe Miller','Julie Mao','Naomi Nagata']
}
const css = ['tuvima.tokens','native-utilities','native-structure','native-fields','app'].map(x=>read(web+x+'.css')).join('\n')
const font = fs.readFileSync(web+'fonts/InterVariable.woff2').toString('base64')
const license = read(web+'fonts/Inter-OFL.txt')
const app = source('editor.js')
new Function('data','seeded',app)
for(const seeded of [false,true]){
 const out = '<!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta http-equiv="Content-Security-Policy" content="default-src '+ "'none'; img-src data:; font-src data:; style-src 'unsafe-inline'; script-src 'unsafe-inline'" +'"><title>The Expanse · World Builder</title><style>'+
 css.replace(/@import[^;]+;/g,'').replace(/@font-face\s*\{[^}]*\}/g,'').replace(/url\([^)]*\)/g,'none')+
 '/*'+license+'*/@font-face{font-family:Inter;src:url(data:font/woff2;base64,'+font+');font-weight:100 900}'+source('editor.css')+
 '</style><body><main id="reader"></main><dialog class="app-native-dialog tl-editor-dialog" aria-label="The Expanse World Builder">'+
 frame+'</dialog><dialog id="prompt" aria-labelledby="question"></dialog><script>const data='+JSON.stringify(data).replaceAll('<','\\u003c')+
 ',seeded='+seeded+';\n'+app+'</script></body></html>'
 fs.writeFileSync(dir+(seeded?'Shared.html':'Editor.html'),out)
}
