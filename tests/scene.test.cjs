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

test('transform carousel is neither a new decision nor a settlement signal',async()=>{
  const {withoutPaint,decision,effect}=require('../host/decisions');
  const {transformBefore:x,transformAfter:y}=player;
  a.notEqual(x.menu.ticket,y.menu.ticket);
  a.equal(withoutPaint(x),withoutPaint(y));
  a.equal(decision(y),'选择');
  a.equal(effect(x,y,'confirm',0),false);
  const ask=new SpireReader(async()=>y,'player').turn([]);
  const out=await ask('spire_state',{full:true},{callId:'transform'});
  a.match(out,/待变化原牌.*打击/);
  a.match(out,/confirm1/);
  a.doesNotMatch(out,/轮播甲|轮播乙/);
});

test('visible zero arrows annotate rather than override game legality; only credited facts in recap',async()=>{
  const f=player.noArrow;
  const run=new SpireReader(async()=>f,'player').turn([]);
  const text=await run('spire_state',{full:true},{callId:'zero'});
  a.match(text,/射击× 当前无可用箭矢/);
  a.equal(f.fight.hand[0].playable,true);
  a.equal(player.proof.finished,f.fight.hand[0].instance);
  const {recap}=require('../host/decisions');
  const report=recap(player.route);
  a.match(report.text,/P1｜4｜13｜0｜0｜1\/1｜1/);
  a.deepEqual(player.recap.links,[{from:1,to:2,factor:3,hits:1,hp:15}]);
  a.match(report.text,/P1 击倒×3 → P2.*扣血15/);
  a.match(report.text,/P2｜20｜5｜8｜6｜0\/0｜0/); // the late block in the continuation fixture
  a.match(report.text,/协助增伤无法单独核算/);
});
test('crystal sphere: explicit switch, compact coordinates, current ticket and no repeat charge',async()=>{
  const {menu,inspect}=require('../host/zhiwei-spire-plan');
  const {decision,effect}=require('../host/decisions');
  const {sphereBig:big,sphereSmall:small,sphereNext:next,sphereDone:done}=player;
  const run=new SpireReader(async()=>big,'player').turn([]);
  const text=await run('spire_state',{},{callId:'crystal'});
  a.equal(decision(big),'选择');
  a.match(text,/水晶球｜余3次｜当前：大占卜/);
  a.match(text,/event1 · 切换占卜：小/);
  a.match(text,/· 2 3 4 5 6 7 8 9 10 11\n12 13/);
  a.match(text,/119 120 121/);
  a.doesNotMatch(text,/不能读的雾下物品|占卜格 行|event2 ·/);
  const start=inspect(small),after=inspect(next);
  a.equal(start.codes.includes('cell1'),false);
  const i=start.codes.indexOf('cell40');
  a.equal(start.labels[i],'占卜格 行4列7');
  a.equal(after.codes.includes('cell40'),false);
  a.equal(after.labels[after.codes.indexOf('cell41')],'占卜格 行4列8');
  a.equal(effect(big,small,'event',0),true);
  a.equal(effect(big,next,'event',0),false);
  a.equal(effect(small,done,'event',i),false);
  const partial=structuredClone(next);
  partial.menu.info=small.menu.info;
  a.equal(effect(small,partial,'event',i),false);
  partial.menu.info=next.menu.info;
  partial.menu.choices=small.menu.choices;
  a.equal(effect(small,partial,'event',i),false);
  const one=structuredClone(small);
  one.menu.info[0]=one.menu.info[0].replace('余3次','余1次');
  a.equal(effect(one,done,'event',i),true);
  a.deepEqual(inspect(done).codes,['proceed1']);
  const sends=[];
  const ctx={active:()=>true,delay:async()=>{},read:async()=>next,
    act:async packet=>{sends.push(packet);return {v:1,status:'submitted'};}};
  const result=await menu(ctx,small,{choice:'cell40'},start.codes);
  a.equal(result.board?.menu.ticket,next.menu.ticket);
  await menu(ctx,next,{choice:'cell40'},after.codes);
  a.deepEqual(sends,[{token:small.menu.ticket,option:i+1}]);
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


test('two same-name upgrades: instance receipt at 1/2, separate preview at 2/2',async()=>{
  const {gridBefore:b,gridOne:x,gridTwo:y}=player;
  const {inspect,menu}=require('../host/zhiwei-spire-plan'),{effect}=require('../host/decisions');
  const ids=b.menu.choices.map(c=>c.pickId);
  a.equal(ids.length,2);a.notEqual(ids[0],ids[1]);
  a.deepEqual(x.menu.grid.selected.map(p=>p.instance),[ids[0]]);
  a.equal(x.menu.choices[0].pickId,ids[1]);
  a.deepEqual(inspect(x).codes,['select2']);
  a.match(inspect(x).state.menu,/已选 1\/2.*合成手牌#/);
  a.equal(y.menu.grid.preview,true);
  a.deepEqual(y.menu.grid.selected.map(p=>p.instance),ids);
  a.match(inspect(y).state.menu,/已选 2\/2/);
  a.deepEqual(inspect(y).codes,['confirm1']);
  for(const [before,after,rx] of [[b,x,/已选 1\/2.*选中不等于确认/],[x,y,/已选 2\/2.*尚未确认/]]){
    let presses=0;
    const r=await menu({manual:true,read:async()=>after,delay:async()=>{},active:()=>true,act:async q=>{
      a.equal(q.option,1);presses++;return {v:1,status:'submitted'};
    }},before,{choice:before===b?'select1':'select2'},inspect(before).codes);
    a.match(r.text,rx);a.equal(presses,1);
  }
  a.equal(effect(b,x,'select',1),false);
  a.equal(effect(y,y,'confirm',0),false);
});
test('a hover, another grid, the wrong copy and replacing an earlier pick never confirm',()=>{
  const {gridBefore:b,gridOne:x,gridTwo:y}=player;
  const {effect}=require('../host/decisions'),{inspect}=require('../host/zhiwei-spire-plan');
  const paint=structuredClone(b);paint.menu.choices[0].text+='〔高亮〕';
  a.equal(effect(b,paint,'select',0),false);
  const other=structuredClone(x);other.menu.grid.page='b'.repeat(32);
  a.equal(effect(b,other,'select',0),false);
  const swapped=structuredClone(y);swapped.menu.grid.selected[0].instance+=50;
  a.equal(effect(x,swapped,'select',0),false);
  const dup=structuredClone(x);dup.menu.choices[0].pickId=dup.menu.grid.selected[0].instance;
  a.throws(()=>inspect(dup));
});

test('native foreground combat-pile selection is a handoff, not a play finish or failure',async()=>{
  const {inspect,sequence}=require('../host/zhiwei-spire-plan');
  const {priorFollow:b,follow:f,pileOne:g}=player;
  const calls=[],statuses=[];
  a.equal(f.menu.followUp.battle,b.fight.battle);
  a.equal(f.menu.followUp.instance,b.fight.hand[0].instance);
  a.equal(f.fight,null);a.equal(f.screen,'Overlay');
  const r=await sequence({active:()=>true,manual:true,read:async()=>f,delay:async()=>{},
    receipt:s=>statuses.push(s),play:async p=>{calls.push(p);return {v:1,status:'submitted'};}},
    b,{cards:[{card:1,enemy:1}],endTurn:true});
  a.deepEqual(statuses,['已进入后续选择']);a.equal(calls.length,1);
  a.match(r.text,/等待玩家决策/);a.equal(r.board,f);
  a.match(inspect(g).state.menu,/已选 1\/2/);a.equal(g.menu.choices[0].pickId!==g.menu.grid.selected[0].instance,true);
});

test('simple two-card event through native controls: two copies, picked, confirm separately',async()=>{
  const {inspect,menu}=require('../host/zhiwei-spire-plan');
  const {cheeseBefore:b,cheeseOne:x,cheeseTwo:y}=player;
  a.deepEqual(inspect(b).codes,['select1','select2']);
  a.deepEqual(inspect(x).codes,['select2']);a.deepEqual(inspect(y).codes,['confirm1']);
  const clicks=[];
  for(const [v,w,code,rx] of [[b,x,'select1',/已选 1\/2：合成手牌#1/],
      [x,y,'select2',/已选 2\/2：合成手牌#1、合成手牌#2；可确认，尚未确认/]]){
    const r=await menu({active:()=>true,manual:true,read:async()=>w,delay:async()=>{},
      act:async p=>{clicks.push(p);return {v:1,status:'submitted'};}},v,{choice:code},inspect(v).codes);
    a.match(r.text,rx);a.match(inspect(w).state.menu,/已选 [12]\/2/);
  }
  a.equal(clicks.length,2);a.equal(clicks[0].option,1);a.equal(clicks[1].option,1);
  a.notEqual(clicks[0].token,clicks[1].token);
});

test('only a visible quest icon on a real map node reaches full and delta; no extra vote',async()=>{
  let b=player.route;
  const run=new SpireReader(async()=>b,'player').turn([]);
  a.doesNotMatch(await run('spire_state',{},{callId:'start'}),/★/);
  b=player.markedRoute;
  a.match(await run('spire_state',{},{callId:'show'}),/地图变化.*3:1精英★.*藏宝图/);
  a.doesNotMatch(await run('spire_state',{},{callId:'same'}),/地图变化/);
  const full=await run('spire_state',{map:true},{callId:'all'});
  a.match(full,/3:1精英★/);a.doesNotMatch(full,/map\d+ · 行3列1|600/);
  b=player.route;
  a.match(await run('spire_state',{},{callId:'gone'}),/★不再显示/);
});

test('a reread repeats 1/2 and the exact copy, even when only the enchanted preview is on the holder',async()=>{
  for(const [first,second] of [[player.cheeseBefore,player.cheeseOne],[player.enchantFirst,player.enchanted]]){
    const {picked}=require('../host/decisions');
    a.equal(picked(first,second,0).instance,1);
    a.equal(picked(first,second,1),undefined);
    const run=new SpireReader(async()=>second,'player').turn([]);
    for(const callId of ['once','again']){
      const text=await run('spire_state',{},{callId});
      a.match(text,/已选 1\/2.*合成手牌#1/);a.doesNotMatch(text,/select1 ·/);
    }
  }
});
test('scene history separates overflow from actual loss and keeps attribution and timeline apart',()=>{
  const r=require('../host/decisions').recap(player.route);
  a.match(r.text,/P2 溢出 10｜最高单击 合成手牌 25（扣血15＋溢出10）/);
  a.match(r.text,/可核对最高单击：P2 25/);
  a.match(r.text,/击杀 敌1 .*P2 合成手牌 25/);
  a.match(r.text,/时间顺序，非归因.*P1·合成手牌 → P2·合成手牌/);
  a.doesNotMatch(r.text,/999/);
  a.match(r.text,/出牌前钢笔尖8/);
  a.match(r.text,/命中时核见 P1 击倒×3/);
  a.equal(player.terminal.recap.battle,player.recap.battle);
  a.equal(player.proof.autoIndex,1);
  a.equal(player.proof.automatic.length,1);
  a.equal(player.proof.automatic[0].seat,2);
});

