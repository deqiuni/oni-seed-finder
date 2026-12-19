const fs=require('fs'),util=require('util');
const sh={isObject:v=>v!==null&&typeof v=="object",isArray:Array.isArray,isString:v=>typeof v=="string",isNumber:v=>typeof v=="number",isBoolean:v=>typeof v=="boolean",isFunction:v=>typeof v=="function",isNull:v=>v===null,isNullOrUndefined:v=>v==null};
for(const [k,f] of Object.entries(sh)) if(typeof util[k]!="function") util[k]=f;
const {parseSaveGame}=require('oni-save-parser');
const b=fs.readFileSync(process.argv[2]);
const s=parseSaveGame(b.buffer.slice(b.byteOffset,b.byteOffset+b.byteLength),{versionStrictness:'none'});
const total=s.gameObjects.reduce((a,g)=>a+g.gameObjects.length,0);
console.log('groups',s.gameObjects.length,'objects total',total);
// 找 WorldGenSpawner / 待生成模板
let found=0;
for(const g of s.gameObjects) for(const go of g.gameObjects){
  for(const bh of go.behaviors){
    if(bh.name==='WorldGenSpawner'||bh.name==='SaveLoadRoot'){
      found++;
      const d=bh.templateData||{};
      console.log('behavior',bh.name,'on',g.name,'keys',Object.keys(d).slice(0,20));
      if(bh.name==='WorldGenSpawner'){ try{ console.log('  spawner json len',JSON.stringify(d).length); console.log('  preview',JSON.stringify(d).slice(0,600)); }catch(e){console.log('  err',e.message);} }
    }
  }
}
console.log('found',found);
