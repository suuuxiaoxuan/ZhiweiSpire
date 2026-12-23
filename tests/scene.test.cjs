'use strict';
const a=require('node:assert/strict'),test=require('node:test'),p=require('node:path'),{execFileSync}=require('node:child_process');
const {setup,SpireReader}=require('./fixture.cjs');
const [frames,play,player]=execFileSync('pwsh',['-NoProfile','-NonInteractive','-File',p.join(__dirname,'scene.ps1')],
  {env:{...process.env,DIRECT_TEST_SRC:p.join(__dirname,"../host")},windowsHide:true,timeout:20000,encoding:'utf8'}).trim().split(/\r?\n/).map(row=>JSON.parse(row));
a.equal(frames.length,18);
test('visible local Osty only',()=>{
  a.equal(frames[0].fight.osty.hp,31);
  a.equal(frames[1].fight.osty,null);
});

test('player projection: end, targeted potions, discard, Fool, deck; no control or credential objects',async()=>{
  let state=player.ready;
  const run=new SpireReader(async()=>state,'player',null,null,async()=>player.deck).turn([]);
  const ask=()=>run('spire_state',{full:true},{callId:'case'});
  const start=await ask();a.match(start,/end1 · 结束本机回合/);a.match(start,/旋律：2/);
  a.ok(!start.includes(state.menu.ticket));a.equal(state.menu.ticket,state.fight.ticket);
  state=player.pots;const jars=await ask();
  a.match(jars,/discard\d+ · 丢弃药水/);a.match(jars,/use\d+ · 使用药水.*敌1/);
  a.match(await run('spire_deck',{},{callId:'deck'}),/常驻牌/);
  a.doesNotMatch(JSON.stringify(player),/netId|playerId|account|credential|GetCurrentScreen/);
});
test('player projection: reachable vote, no hidden nodes, shop, event, one reward or alternative',async()=>{
  const ask=(key)=>new SpireReader(async()=>player[key],'player').turn([])('spire_state',{},{callId:key});
  const map=await ask('route');a.match(map,/只投自己的票/);a.match(map,/map1 · 行1列2·\? → 行2列3·营地/);
  a.match(map,/幕1全图.*当前位置 1:2\n1:2\?→2:3；2:3营地→3:1；3:1精英/);
  a.doesNotMatch(map,/map2|首领|Boss/);
  a.match(await ask('shop'),/buy1 · 50 金.*\nremove2.*删牌.*\nback3/);
  a.match(await ask('story'),/共同事件.*新的事件\n.*event1/s);
  a.match(await ask('loot'),/take1 · 金币\nskip2/);
  a.match(await ask('picks'),/select\d+ · 奖励牌/);
});

test('v0.115.0 hides enemy numbers for suppressed, missing, transparent or foreign UI nodes',async()=>{
  const f=setup();
  for(const frame of frames.slice(9,17)){
    const {hp,max,block}=frame.fight.enemies[0].stats;
    a.deepEqual([hp,max,block],[null,null,null]);
    f.frame=frame;
    const text=await f.ask({full:true});
    a.match(text,/生命未显示/);a.doesNotMatch(text,/421|456|格挡 37/);
  }
});
test('returning HP is readable; identical skin titles do not change the local seat or expose the other hand',async()=>{
  const f=setup();f.frame=frames[17];
  const text=await f.ask({full:true});
  a.match(text,/生命 421\/456 格挡 37/);a.match(text,/自己2 Claude大小姐/);
  a.match(text,/队友1 Claude大小姐/);a.match(text,/合成手牌/);a.doesNotMatch(text,/他人手牌/);
});

test('C# projection to JS: second seat; remote hand access would throw; hidden labels never cross the pipe',async()=>{
  const f=setup();f.frame=frames[0];
  const text=await f.ask();
  a.match(text,/本机 2\/2/);a.match(text,/合成手牌/);a.match(text,/意图 攻击 7/);
  a.equal((text.match(/规则说明/g)||[]).length,1);
  a.doesNotMatch(JSON.stringify(frames),/他人手牌|未揭示卡牌|不可见状态|netId|account|playerId/);
});
test('C# hidden container is never queried, hidden icon and invisible enemy are omitted',()=>{
  for(const index of [1,2]){
    const foe=frames[index].fight.enemies[0];a.deepEqual(foe.intents,[]);a.equal(foe.stats.hp,null);
    a.doesNotMatch(JSON.stringify(frames[index]),/意图明文/);
  }
  a.deepEqual(frames[7].fight.enemies,[]);
});
test('C# duplicate, missing, disconnected, mismatched seat all lack battle payload',()=>{
  a.deepEqual(frames.slice(3,7),['no_seat','no_seat','disconnected','no_seat'].map(status=>({v:1,status})));
});
test('C# reward overlay reports only its visible options, no battle beneath',async()=>{
  const f=setup();f.frame=frames[8];
  a.equal(f.frame.fight,null);a.equal(f.frame.offers.length,1);
  const text=await f.ask();a.match(text,/可见奖励/);a.doesNotMatch(text,/合成手牌|攻击 7/);
});

test('C# combat id, stable enemy numbers, positions, summons and visibility survive JS projection',async()=>{
  const f=setup();
  const read=async key=>{f.frame=play[key];return f.ask({full:true});};
  a.match(await read('first'),/敌1 合成角色（左）.*\n敌2 合成角色（右）/);
  a.match(await read('shifted'),/敌2 合成角色（左）.*\n敌1 合成角色（右）/);
  a.match(await read('last'),/敌2 合成角色（唯一可见）/);
  a.match(await read('joined'),/敌3 合成角色（左）.*\n敌2 合成角色（右）/);
  a.match(await read('hidden'),/敌3 合成角色（唯一可见）/);
  a.match(await read('returned'),/敌2 合成角色（右）/);
  a.match(await read('unplaced'),/敌2 合成角色（方位未确认）/);
  a.match(await read('reset'),/敌1 合成角色（唯一可见）/);
  a.notEqual(play.reset.fight.battle,play.first.fight.battle);
});
test('real proposal logic with simulated button: strict target identity, round/ally/cost drift and no repeat',()=>{
  a.match(play.prompt,/手牌 1.*合成手牌.*1 费.*敌2 合成角色（右）/);
  a.equal(play.plays,6); // one enemy, one ally, two unpointed, one refusal and one fault
});

test('direct game path has no popup, guards the underlying actor, expired request and commit race',()=>{
  a.equal(play.directPlays,4); // enemy, group, ally and indeterminate engine response
});

test('engine instance ids track visually identical holder swaps; only old-to-new slots reach the chat',async()=>{
  const f=setup();f.frame=play.first;await f.ask();
  const ids=v=>v.fight.hand.map(c=>c.instance);
  a.deepEqual(ids(play.movedHand),ids(play.first).reverse());a.notEqual(...ids(play.first));
  f.frame=play.movedHand;const text=await f.ask();
  a.match(text,/移位（旧→新）2→1、1→2/);a.doesNotMatch(text,/instance|合成手牌|易伤|金币/);
});

