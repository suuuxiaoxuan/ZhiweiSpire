'use strict';
const test=require('node:test'),a=require('node:assert/strict');
const {setup,card,sample,pair,SpireReader}=require('./fixture.cjs');

test('local seat 2, no screen name, deck order, ally hand, RNG or transport info',async()=>{
  const f=setup(),frame=f.frame;
  frame.netId='SECRET';frame.party[0].hand=['SECRET'];frame.party[1].account='SECRET';
  frame.seed='SECRET';frame.fight.drawOrder=['SECRET'];frame.fight.enemies[0].future='SECRET';
  const s=await f.ask();
  for(const x of ['基本规则','本机 2/2','自己2 乙','队友1 甲','木桩','意图 攻击 6','3/3','抽牌堆 4','施加 2 易伤'])a.ok(s.includes(x),x);
  a.doesNotMatch(s,/SECRET|\[gold\]|ffff|\.dll/);
  a.equal((s.match(/测试说明/g)||[]).length,1);
});
test('same turn: no duplication, changed stacks and target still reported, full is independent',async()=>{
  const f=setup();await f.ask();
  const quiet=await f.ask();a.match(quiet,/同前/);a.doesNotMatch(quiet,/基本规则|测试说明|测试牌/);
  const foe=f.frame.fight.enemies[0];
  foe.stats.hp=14;foe.stats.powers[0].amount=1;foe.stats.powers[0].body='本次剩余 1。';
  const next=await f.ask();a.match(next,/敌1：生命 20→14.*易伤 2→1/);a.doesNotMatch(next,/测试说明|手牌|〔首见〕/);
  const all=await f.ask({full:true});a.match(all,/当前全景.*\n[^]*手牌/);a.doesNotMatch(all,/〔首见〕/);
  const more=await f.ask({name:'易伤'},'spire_inspect');a.match(more,/本次剩余 1/);a.match(more,/测试说明/);
});
test('ally changes the fight, hidden intent and missing hand slots are not inferred',async()=>{
  const f=setup();await f.ask();
  f.frame.party[0].stats.block=8;f.frame.fight.enemies[0].intents=[];f.frame.fight.partial=true;
  f.frame.fight.hand=[];f.frame.fight.phase='Wait';
  const s=await f.ask();a.match(s,/队友1.*格挡 0→8/);a.match(s,/意图 未显示/);a.match(s,/仅已显示部分/);
  a.match(s,/等待/);a.doesNotMatch(s,/意图 攻击|手牌：空|自己.*测试牌/);
});
test('new round keeps the same combat baseline, seat/run/locale changes do not',async()=>{
  const f=setup();await f.ask();f.frame.fight.round++;
  const s=await f.ask();a.match(s,/未列部分同前.*第2回合/);a.doesNotMatch(s,/〔首见〕|当前全景|遗物|手牌|金币|木桩/);
  f.frame.seat=1;a.match(await f.ask(),/〔首见〕/);
  f.frame.locale='eng';a.match(await f.ask(),/〔首见〕/);
  f.frame.run='d'.repeat(32);a.match(await f.ask(),/〔首见〕/);
});
test('a new definition really is new; explanation can be looked up afterwards',async()=>{
  const f=setup();await f.ask();
  for(const x of [...f.frame.fight.hand,...f.frame.fight.enemies[0].stats.powers])x.tips[0].body='新的规则。';
  a.match(await f.ask(),/词条说明有变.*新的规则/);
  f.frame.fight=null;f.frame.screen='Shop';
  a.match(await f.ask(),/商店.*仅房间概况/);
  a.match(await f.ask({name:'易伤'},'spire_inspect'),/先前的解释.*\n.*新的规则/);
  a.match(await f.ask({name:'易'},'spire_inspect'),/未在当前/);
  a.match(await f.ask({name:'易伤'},'spire_inspect',[]),/未在当前/);
});
test('only successful matching call-result pairs in this context can suppress an explanation',async()=>{
  const f=setup();const first=await f.ask();
  for(const ctx of [[],pair('wrong',first),pair('local-1',first,'other'),pair('local-1',first+'...'),
    [f.history[1]], [{role:'user',content:first}], [f.history[0],{role:'user',content:[{...f.history[1].content[0],is_error:true}]}]]) {
    a.match(await f.ask({},'spire_state',ctx),/〔首见〕易伤/);
  }
  a.doesNotMatch(await f.ask({},'spire_state',f.history.slice(0,2)),/首见/);
});
test('a sparse day window loses its board base: full state and absent terms return',async()=>{
  const f=setup();await f.ask();f.frame.fight.energy--;await f.ask();
  const tail=f.history.slice(2);const s=await f.ask({},'spire_state',tail);
  a.match(s,/当前全景/);a.match(s,/〔首见〕易伤/);
});
test('failed attempt, old results not delivered, and multiple reads in one batch',async()=>{
  const f=setup(),batch=f.reader.turn([]);
  a.match(await batch('spire_state',{}, {callId:'a'}),/首见/);
  a.doesNotMatch(await batch('spire_state',{}, {callId:'b'}),/首见/);
  a.match(await f.ask(),/首见/);
});
test('bad seat, schema, stale connection, malformed frame or timeout do not fall back to last good state',async()=>{
  const f=setup();await f.ask();
  for(const broken of [{v:2},{seat:0},{seat:3},{party:[]},{party:[{seat:1},{seat:1}]},{fight:{}},
    {fight:null,screen:'__proto__'}, {status:'no_seat'},{status:'timeout'},{status:'outside'},{status:'disconnected'}]) {
    f.frame={...sample(),...broken};
    const s=await f.ask();
    a.match(s,/未沿用旧局面/);a.doesNotMatch(s,/木桩|易伤|测试牌/);
  }
  const down=new SpireReader(async()=>{throw Error('private path');});
  const result=await down.turn([])('spire_state',{}, {callId:'d'});
  a.match(result,/未沿用/);a.doesNotMatch(result,/private/);
});
test('phase-only change is explicit; reconnect rebuilds the board while preserving seen terms',async()=>{
  const f=setup();await f.ask();
  f.frame.fight.phase='Wait';
  const wait=await f.ask();a.match(wait,/等待/);a.doesNotMatch(wait,/各项与上次相同/);
  f.frame.status='disconnected';a.match(await f.ask(),/断开/);
  f.frame.status='ok';
  const again=await f.ask();a.match(again,/当前全景/);a.match(again,/合成|测试牌/);a.doesNotMatch(again,/〔首见〕/);
});
test('inspection is exact, no guess on duplicates or unavailable text',async()=>{
  const f=setup();f.frame.fight.hand[1].cost='X';f.frame.fight.hand[1].playable=false;
  const s=await f.ask({name:'测试牌'},'spire_inspect');
  a.match(s,/1费/);a.match(s,/X费.*当前不可打出/);
  a.match(await f.ask({name:'测试'},'spire_inspect'),/未在/);
  f.frame.fight.hand[1].body='';a.match(await f.ask(),/牌面说明未取得/);
});
test('relic/potion, new visible reward, removed foe and no active combat state',async()=>{
  const f=setup();f.frame.relics.push({name:'试验石',amount:3,tips:[],body:'遗物样例。'});
  f.frame.potions.push({name:'试验瓶',amount:null,tips:[],body:'药水样例。'});
  const s=await f.ask();a.match(s,/试验石 3/);a.match(s,/药水样例/);
  f.frame.fight.enemies=[];a.match(await f.ask(),/未核见敌人/);
  f.frame.fight=null;f.frame.screen='Reward';f.frame.offers=[{...card(),name:'奖励甲',playable:null}];
  const reward=await f.ask();a.match(reward,/可见奖励牌.*\n.*奖励甲/);a.doesNotMatch(reward,/木桩|〔首见〕|手牌/);
  a.match(await f.ask({name:'试验瓶'},'spire_inspect'),/药水样例/);
});
test('opening tools, invalid input, unrecognized operation and aborted read perform no I/O',async()=>{
  const f=setup();a.deepEqual(f.reader.definitions().map(x=>x.name),['spire_state','spire_inspect']);
  for(const [op,input] of [['spire_move',{}],['spire_state',{url:'x'}],['spire_inspect',{name:' '}],['spire_state',{full:1}]]){
    a.match(await f.ask(input,op),/只支持/);
  }
  a.match(await f.reader.turn([])('spire_state',{}, {callId:'end',signal:AbortSignal.abort()}),/停止/);
  a.equal(f.count,0);
});
test('oversized glossary leaves remaining terms unseen for the next read',async()=>{
  const f=setup();f.frame.relics=Array.from({length:30},(_,i)=>({name:'石'+i,amount:null,tips:[],body:'量'.repeat(500)}));
  const a1=await f.ask(),a2=await f.ask();a.ok(a1.length<=12000&&a2.length<=12000);
  a.match(a1,/未计作已提示/);a.doesNotMatch(a1,/首见〕石29/);a.match(a2,/首见〕石29/);
});
