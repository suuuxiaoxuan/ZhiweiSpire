'use strict';
const test=require('node:test'),a=require('node:assert/strict');
const {setup,sample,card,SpireReader}=require('./fixture.cjs');

function two(frame){
  const [first]=frame.fight.enemies;
  first.position='左';
  frame.fight.enemies.push({...structuredClone(first),id:2,position:'右'});
  return frame.fight;
}
for(const name of ['精致折扇','铁棒'])test(name+' counter is quiet, full still works, and the backpack needs a witnessed baseline',async()=>{
  const h=setup();h.frame.relics=[{name,amount:0,body:'计数',tips:[]}];
  a.match(await h.ask(),new RegExp(name+' 0'));h.frame.relics[0].amount++;
  a.doesNotMatch(await h.ask(),new RegExp(name));h.frame.floor++;
  a.match(await h.ask(),/遗物同前/);
  a.match(await h.ask({full:true}),new RegExp(name+' 1'));
  h.frame.floor++;a.match(await h.ask({},'spire_state',[]),new RegExp(name+' 1'));
});
test('energy pips: count the exact sprite family; other images are not guessed',async()=>{
  const h=setup(),icon='[img]res://images/packed/sprite_fonts/ironclad_energy_icon.png[/img]';
  h.frame.fight.hand[0].body='获得'+icon.repeat(3)+'，另有[img]unrelated.png[/img]';
  a.match(await h.ask(),/获得 3 点能量，另有〔图标〕/);
});
test('quiet board, single changed field and new turn only send changes plus a renewed code',async()=>{
  const v=sample(),f=two(v);
  f.proposals=false;f.direct=true;
  let count=0;
  const ask=new SpireReader(async()=>{f.ticket=String(++count).repeat(32);return v;},'direct',async()=>a.fail()).turn([]);
  const read=async()=>ask('spire_state',{},{callId:'read'+count});
  const first=await read(),idle=await read();
  a.match(first,/当前全景.*11111111/);a.match(idle,/未列部分同前.*22222222/);a.ok(idle.length<30);
  f.enemies[1].stats.hp=14;
  const hit=await read();
  a.match(hit,/33333333\n敌2：生命 20→14$/);
  a.doesNotMatch(hit,/敌1|木桩|意图|格挡|金币|易伤|手牌/);
  f.round++;
  const round=await read();
  a.match(round,/第2回合 我方.*44444444/);a.doesNotMatch(round,/金币|遗物|药水|敌1|手牌|队友|首见/);
});
test('position, intent, status count, targetability and obscured values do not expose prior hidden fields',async()=>{
  const h=setup(),f=two(h.frame),e=f.enemies[1];await h.ask();
  e.stats.block=3;e.stats.powers[0].amount=1;e.targetable=false;e.position='横向重叠';
  let s=await h.ask();
  a.match(s,/敌2：位置 横向重叠，不可指向，格挡 0→3，易伤 2→1/);
  a.doesNotMatch(s,/木桩|生命|攻击|敌1|队友/);
  e.stats.hp=e.stats.max=e.stats.block=null;e.intents=[];e.stats.powers=[];
  s=await h.ask();a.match(s,/生命未显示.*格挡未显示.*易伤不再显示.*意图 未显示/);
  a.doesNotMatch(s,/攻击|20→|20\/40|木桩/);
  e.stats.hp=12;e.stats.max=35;e.stats.block=2;e.targetable=true;
  s=await h.ask();a.match(s,/可指向.*生命 12\/35，格挡 2/);
  e.stats.max=42; a.match(await h.ask(),/生命 12\/35→12\/42/);
});
test('disappearance is not called a kill; same-name summon gets a full new row, not the old number',async()=>{
  const h=setup(),f=two(h.frame);await h.ask();
  const gone=f.enemies.shift();f.enemies[0].position='唯一可见';
  const s=await h.ask();
  a.match(s,/敌1：不再可见/);a.match(s,/敌2：位置 唯一可见/);a.doesNotMatch(s,/死亡|击杀|木桩|生命/);
  f.enemies.unshift({...gone,id:3});f.enemies[1].position='右';
  const more=await h.ask();a.match(more,/敌3 木桩（左）.*生命.*意图/);a.doesNotMatch(more,/敌1|敌2 木桩/);
});
test('identical looking hand cards can swap, change cost, leave and enter with unambiguous current indices',async()=>{
  const h=setup(),f=h.frame.fight;
  await h.ask();f.hand.reverse();
  a.match(await h.ask(),/移位（旧→新）2→1、1→2/);
  f.hand[1].cost='X';f.hand[1].star='1';f.hand[1].playable=false;
  const cheaper=await h.ask();
  a.match(cheaper,/手牌2：费用 1→X，星费 无→1，当前不可打出/);
  a.doesNotMatch(cheaper,/测试牌|离手|新入手|易伤|手牌1/);
  f.hand.shift();f.hand.push({...card(),instance:5});
  const s=await h.ask();a.match(s,/离手（旧序）1.测试牌/);a.match(s,/移位（旧→新）2→1/);
  a.match(s,/新入手 2\. 测试牌.*技能/);a.doesNotMatch(s,/已打出|抽到了|敌1 木桩|〔首见〕/);
  f.hand[1].instance=6;const swapped=await h.ask();a.match(swapped,/离手（旧序）2\.测试牌\n新入手 2\./);
});
test('only the changed card rule is echoed, but inspect still sees both full cards',async()=>{
  const h=setup();await h.ask();
  h.frame.fight.hand[0].body='新说明';const s=await h.ask();
  a.match(s,/手牌1：说明 新说明/);a.doesNotMatch(s,/测试牌|手牌2|费用/);
  const detail=await h.ask({name:'测试牌'},'spire_inspect');
  a.match(detail,/1\. 测试牌.*新说明/);a.match(detail,/2\. 测试牌.*施加/);
});
test('partial hand or missing identity never fabricates a play, a removal or a reorder',async()=>{
  const h=setup(),f=h.frame.fight;await h.ask();
  const c=f.hand.pop();f.partial=true;
  let s=await h.ask();a.match(s,/仅已显示部分/);a.doesNotMatch(s,/离手|新入手|移位/);
  f.hand.push(c);f.partial=false;
  s=await h.ask();a.match(s,/手牌：\n1\..*\n2\./);a.doesNotMatch(s,/离手|新入手|移位/);
  delete c.instance;c.cost='0';
  s=await h.ask();a.match(s,/2\. 测试牌 0费/);a.doesNotMatch(s,/离手|新入手|移位/);
  c.instance=1;a.match(await h.ask(),/未沿用旧局面/);
});
test('each resource, team member and inventory item has an independent delta',async()=>{
  const h=setup(),v=h.frame,f=v.fight;
  const make=name=>({name,amount:1,body:name+'说明',tips:[]});
  v.relics=[make('甲石'),make('乙石')];v.potions=[make('水瓶')];
  await h.ask();v.party[1].stats.block=4;f.energy--;f.discard++;v.gold++;
  let s=await h.ask();a.match(s,/自己2：格挡 0→4/);a.match(s,/能量 3→2，弃牌 2→3/);a.match(s,/金币 78→79/);
  a.doesNotMatch(s,/甲石|乙石|队友|抽牌堆|生命|水瓶/);
  v.relics[1].amount=2;v.potions=[];
  s=await h.ask();a.match(s,/遗物：乙石 1→2/);a.match(s,/药水：水瓶不再显示/);a.doesNotMatch(s,/金币|甲石|首见/);
  f.capacity=4;f.stars=2;s=await h.ask();a.match(s,/能量 2\/3→2\/4，星 2/);
  f.stars=null;a.match(await h.ask(),/星未显示/);
});
test('missing or rearranged material receipts force a full re-anchor; a missing unchanged read does not',async()=>{
  const h=setup();await h.ask();h.frame.fight.energy=2;await h.ask();await h.ask();
  h.frame.fight.hand.reverse();await h.ask();
  const all=h.history.slice(),start=all.slice(0,2),middle=all.slice(2,4),last=all.slice(-2);
  a.match(await h.ask({},'spire_state',[...start,...middle,...last]),/同前/);
  for(const ctx of [[...start,...last],[...middle,...start,...last],last]){
    const s=await h.ask({},'spire_state',ctx);a.match(s,/当前全景/);a.match(s,/手牌：/);a.match(s,/能量 2\/3/);
  }
});
test('round goes backwards, combat changes, request full or seat changes: never carry over the prior board',async()=>{
  const h=setup(),f=h.frame.fight;await h.ask();f.round=4;
  a.match(await h.ask(),/未列部分同前.*第4回合/);
  f.round=1;a.match(await h.ask(),/当前全景/);
  f.battle='9'.repeat(32);a.match(await h.ask(),/当前全景/);
  a.match(await h.ask({full:true}),/当前全景/);
  h.frame.seat=1;a.match(await h.ask(),/当前全景/);
});
test('fresh one-use code on unchanged hand, recheck after stale ally drift, only the new decision is submitted',async()=>{
  const v=sample(),f=v.fight;f.proposals=false;f.direct=true;
  let reads=0;const sent=[];
  const ask=new SpireReader(async()=>{f.ticket=String(++reads).repeat(32);return v;},'direct',async q=>{
    sent.push(q);v.party[0].stats.hp=25;
    return {v:1,status:sent.length===1?'stale':'submitted'};
  }).turn([]);
  await ask('spire_state',{},{callId:'one'});
  const play=(code,card)=>ask('spire_play',{frame:code.repeat(8),card,enemy:1},{callId:'p'+code+card});
  const s=await play('1',1);a.match(s,/未出牌.*重新选择[\s\S]*22222222\n队友1：生命 36→25/);
  a.doesNotMatch(s,/木桩|测试牌|金币|〔首见〕/);a.equal(sent.length,1);
  a.match(await play('2',2),/已接收手牌 2/);a.equal(sent.length,2);
  a.equal(sent[1].token,'2'.repeat(32));a.equal(sent[1].card,2);
});
test('typed ordinary counters stay quiet but last pip and reset remain visible',async()=>{
  const h=setup();h.frame.relics=[{counter:'Nunchaku',name:'双截棍',amount:7,body:'计数',tips:[]}];
  await h.ask();const r=h.frame.relics[0];r.amount++;
  a.doesNotMatch(await h.ask(),/双截棍/);r.amount++;
  a.match(await h.ask(),/双截棍.*9/);r.amount=0;
  a.match(await h.ask(),/双截棍.*0/);r.counter='';r.amount=1;
  a.match(await h.ask(),/双截棍.*1/);
});
test('star sprites and explicit zero or one followed by an energy icon',async()=>{
  const h=setup(),star='[img]res://images/packed/sprite_fonts/star_icon.png[/img]';
  const icon=star.replace('star_icon','regent_energy_icon');
  h.frame.fight.hand[0].body='获得'+star.repeat(2)+'，0 '+icon+'或1'+icon;
  a.match(await h.ask(),/获得 2 点星，0 点能量或1 点能量/);
});
test('late numeric tooltip cannot override a power already seen at its upgraded value',async()=>{
  const h=setup();h.frame.party[1].stats.powers=[{name:'星甲',amount:3,body:'每星 3',tips:[]}];
  h.frame.fight.hand[0].tips=[{name:'星甲',body:'每星 2',id:'test.armor'}];
  a.match(await h.ask(),/星甲（基础说明，数值以当前状态为准）/);
});
