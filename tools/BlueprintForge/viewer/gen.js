const fs=require('fs'),path=require('path');
const dir=process.argv[2], out=process.argv[3];
const list=[];
for(const f of fs.readdirSync(dir).filter(f=>f.endsWith('.json')).sort()){
  const raw=fs.readFileSync(path.join(dir,f),'utf8').split('\n');
  const notes=raw.filter(l=>l.trim().startsWith('//')).map(l=>l.trim().replace(/^\/\/\s?/,''));
  const j=JSON.parse(raw.filter(l=>!l.trim().startsWith('//')).join('\n'));
  list.push({code:j.code,m:j.manifest,notes:notes.join(' '),pal:j.palette,layers:j.layers.flatMap(L=>Array.isArray(L)?[L]:Array(L.repeat||1).fill(L.rows))});
}
fs.writeFileSync(out,'const SPECS='+JSON.stringify(list)+';');
console.log(list.length,'specs',fs.statSync(out).size,'bytes');
