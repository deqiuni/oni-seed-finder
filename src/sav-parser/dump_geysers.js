// 只读解析 ONI .sav：输出所有 Geyser 的坐标/预制体/类型哈希，并输出世界种子
const fs = require('fs');
const util = require('util');
const shims = {
  isObject: v => v !== null && typeof v === 'object',
  isArray: Array.isArray,
  isString: v => typeof v === 'string',
  isNumber: v => typeof v === 'number',
  isBoolean: v => typeof v === 'boolean',
  isFunction: v => typeof v === 'function',
  isNull: v => v === null,
  isNullOrUndefined: v => v === null || v === undefined,
};
for (const [k, fn] of Object.entries(shims)) {
  if (typeof util[k] !== 'function') util[k] = fn;
}

const { parseSaveGame } = require('oni-save-parser');

const path = process.argv[2];
const outPath = process.argv[3];
const buf = fs.readFileSync(path);
const ab = buf.buffer.slice(buf.byteOffset, buf.byteOffset + buf.byteLength);
const save = parseSaveGame(ab, { versionStrictness: 'none' });

const result = {
  version: save.version,
  groupCount: save.gameObjects.length,
  geyserGroups: save.gameObjects.filter(g => g.name.startsWith('GeyserGeneric')).map(g => `${g.name}:${g.gameObjects.length}`),
  geysers: [],
  worldSeed: undefined,
};

// 世界种子（worldgen 数据）
try {
  const wd = save.gameData && save.gameData.worldDetail;
  result.worldSeed = wd ? {
    globalWorldSeed: wd.globalWorldSeed,
    globalWorldLayoutSeed: wd.globalWorldLayoutSeed,
    globalTerrainSeed: wd.globalTerrainSeed,
    globalNoiseSeed: wd.globalNoiseSeed,
  } : null;
} catch (e) {
  result.worldSeed = 'ERR ' + e.message;
}

for (const group of save.gameObjects) {
  for (const go of group.gameObjects) {
    const geyser = go.behaviors.find(b => b.name === 'Geyser');
    if (!geyser) continue;
    const cfg = geyser.templateData && geyser.templateData.configuration;
    result.geysers.push({
      prefab: group.name,
      x: go.position.x,
      y: go.position.y,
      cellX: Math.floor(go.position.x),
      cellY: Math.floor(go.position.y),
      typeHash: cfg ? cfg.typeId && cfg.typeId.hash : undefined,
      typeName: cfg && cfg.typeId && cfg.typeId.name,
      behaviors: go.behaviors.map(b => b.name).join('|'),
    });
  }
}

fs.writeFileSync(outPath, JSON.stringify(result, null, 2), 'utf8');
console.log('geysers:', result.geysers.length, '| groups:', result.geyserGroups.join(', '));
console.log('worldSeed:', JSON.stringify(result.worldSeed));
for (const g of result.geysers) {
  console.log(`  ${g.prefab.padEnd(28)} cell=(${g.cellX},${g.cellY})  pos=(${g.x},${g.y})  hash=${g.typeHash} name=${g.typeName}`);
}
