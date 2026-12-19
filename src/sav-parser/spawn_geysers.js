const fs=require('fs'),util=require('util');
const sh={isObject:v=>v!==null&&typeof v=="object",isArray:Array.isArray,isString:v=>typeof v=="string",isNumber:v=>typeof v=="number",isBoolean:v=>typeof v=="boolean",isFunction:v=>typeof v=="function",isNull:v=>v===null,isNullOrUndefined:v=>v==null};
for(const [k,f] of Object.entries(sh)) if(typeof util[k]!="function") util[k]=f;
const {parseSaveGame}=require('oni-save-parser');
const b=fs.readFileSync(process.argv[2]);
const s=parseSaveGame(b.buffer.slice(b.byteOffset,b.byteOffset+b.byteLength),{versionStrictness:'none'});
let sp=null;
for(const g of s.gameObjects) for(const go of g.gameObjects) for(const bh of go.behaviors)
  if(bh.name==='WorldGenSpawner') sp=bh.templateData;
const infos=sp.spawnInfos||[];
console.log('hasPlacedTemplates',sp.hasPlacedTemplates,'spawnInfos',infos.length);
const ids=new Set(infos.map(i=>i.id));
console.log('unique ids',ids.size);
const gey=infos.filter(i=>/geyser/i.test(i.id));
console.log('geyser-ish spawnInfos',gey.length);
for(const g of gey){
  console.log(`  ${String(g.id).padEnd(30)} loc=(${g.location_x},${g.location_y}) type=${g.internal_Type} elem=${g.element} rot=${g.rotationOrientation}`);
}
