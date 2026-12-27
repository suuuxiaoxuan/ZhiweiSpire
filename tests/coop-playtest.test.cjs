'use strict';
const test=require('node:test'),a=require('node:assert/strict');
const p=require('node:path'),fs=require('node:fs'),{spawnSync}=require('node:child_process');
const {session,release,parse}=require('../playtest.cjs');
process.env.DIRECT_TEST_SRC=release();
const {sample,SpireReader}=require('./fixture.cjs');
const state={tool:'spire_state'};
const code=v=>v.match(/局面码 ([a-f0-9]{8})/)[1];
const combo=frame=>({tool:'spire_sequence',frame,cards:[{card:1,enemy:1},{card:2,enemy:1}],endTurn:true});
function bench(players=2,seat=players,chat={}){
  const b=sample(),sent=[];
  b.party=Array.from({length:players},(_,i)=>({...structuredClone(b.party[0]),seat:i+1,name:i===seat-1?'铁甲战士':'储君'}));
  b.seat=seat;b.together=1;b.deckSize=10;
  Object.assign(b.fight,{ready:true,ended:false,direct:true,proposals:false});
  b.menu={info:[],choices:[{kind:'end',text:'结束本机回合',tips:[]}]};
  const h={b,sent};let serial=0;
  const read=async()=>{
    h.onRead?.(b,serial);serial++;
    const v=structuredClone(b);
    v.menu.ticket=v.menu.choices.length?serial.toString(16).padStart(8,'0')+'a'.repeat(24):null;
    if(v.fight)v.fight.ticket=v.fight.hand.length?v.menu.ticket:null;
    return v;
  };
  const play=async packet=>{
    sent.push(packet);
    if(h.play)return h.play(packet);
    b.fight.hand.splice(packet.card-1,1);b.fight.energy--;b.fight.discard++;
    h.after?.(b);
    return {v:1,status:'submitted'};
  };
  const click=async packet=>{
    sent.push(packet);if(h.click)return h.click(packet);
    if(b.fight)Object.assign(b.fight,{phase:'Wait',ended:true,ready:false,waitingForTeam:true});
    else b.menu.info.push(seat+'号位已投 行1列1');
    b.menu.choices=[];
    return {v:1,status:'submitted'};
  };
  const reader=new SpireReader(read,'player',play,click,async()=>a.fail('no deck'));
  reader.pause=async()=>{};
  Object.assign(reader,chat);h.reader=reader;h.s=session(players,reader);return h;
}
test('only explicit solo or exact co-op count; legacy entry cannot become co-op',()=>{
  a.equal(parse(['--solo']),1);
  for(const n of [2,3,4])a.equal(parse(['--coop',String(n)]),n);
  for(const args of [[],['--coop'],['--coop','1'],['--solo','2'],['--coop','5'],['--coop','2','--seat','1']])
    a.throws(()=>parse(args));
  for(const n of [undefined,0,'2',false,NaN,5])a.throws(()=>session(n));
  a.throws(()=>parse(['--solo','--coop','2']));
});
test('two public benches contend before any read; process exit releases the lock',()=>{
  const dir=fs.mkdtempSync(p.join(require('node:os').tmpdir(),'spire-coop-fixture-'));
  const run=source=>spawnSync(process.execPath,['-e',source],{windowsHide:true,cwd:p.resolve(__dirname,'..'),timeout:8000,
    env:{...process.env,TEMP:dir,TMP:dir,TMPDIR:dir},encoding:'utf8'});
  const held=run("const {claim}=require('./playtest.cjs');claim();const r=require('node:child_process').spawnSync(process.execPath,['-e',\"const s=require('./playtest.cjs').session(2);s.step({tool:'spire_state'}).then(()=>{if(!s.closed||s.stats().reads!==0)process.exitCode=1})\"],{windowsHide:true});process.exitCode=r.status??9;");
  a.equal(held.status,0,held.stderr);
  a.equal(run("require('./playtest.cjs').claim()()").status,0);
  a.equal(fs.statSync(p.join(dir,'aibody-spire-local-seat-v1.sqlite')).size,0);
});
test('no background reads, no inherited move, unbound wait, deck command or remote seat selector',async()=>{
  const {s,sent}=bench();
  for(const input of [{tool:'spire_wait'},combo('11223344'),{tool:'spire_state',seat:1},{tool:'spire_deck'},{...state,wait:true}])
    await s.step(input);
  a.equal(s.stats().reads,0);a.deepEqual(sent,[]);
});
for(const n of [2,3,4])test(n+' players: each local position, two cards then end once and wait for team',async()=>{
  for(let seat=1;seat<=n;seat++){
    const {s,sent}=bench(n,seat),v=await s.step(state);
    a.ok(v.includes('本机 '+seat+'/'+n+' 号位')&&v.includes('自己'+seat+' 铁甲战士'));
    const result=await s.step(combo(code(v)));
    a.match(result,/已提交结束回合/);a.match(result,/等队友/);
    a.deepEqual(sent.map(p=>p.card||'end'+p.option),[1,1,'end1']);
    a.equal(sent.some(p=>'seat' in p),false);
    a.equal(s.stats().submitted,3);
  }
});
test('wrong count, bad roster or unavailable seat does not expose another party or authorize moves',async()=>{
  for(const edit of [b=>b.party.pop(),b=>b.party.push({}),b=>b.seat=0,b=>b.party[0].seat=2,b=>b.status='no_seat',b=>b.together=0]){
    const {s,b,sent}=bench();edit(b);
    a.doesNotMatch(await s.step(state),/局面码 [a-f0-9]{8}|储君/);a.ok(s.closed);a.deepEqual(sent,[]);
  }
});
test('only a player-targeting card may name teammate; cannot change acting seat',async()=>{
  const {s,b,sent}=bench();
  b.fight.hand[0].target='AnyAlly';
  const f=code(await s.step(state));
  const invalid=await s.step({tool:'spire_play',card:1,player:1,seat:1,frame:f});a.deepEqual(sent,[]);
  await s.step({tool:'spire_play',card:1,player:1,frame:code(invalid)});
  a.equal(sent.length,1);a.equal(sent[0].player,1);a.equal(sent[0].card,1);a.ok(!('seat' in sent[0]));
});
test('a teammate changing state or killing a target stops the rest of a plan',async()=>{
  for(const edit of [b=>b.party[0].stats.block++,b=>b.fight.enemies=[]]){
    const h=bench();h.after=edit;
    const text=await h.s.step(combo(code(await h.s.step(state))));
    a.equal(h.sent.length,1);a.match(text,/未提交结束|未确认/);
  }
});
test('change of run, party, seat, or disconnection during settlement ends session; no fallback or retries',async()=>{
  for(const edit of [b=>b.run='1'.repeat(32),b=>b.party[0].name='其他',b=>b.seat=1,b=>b.party.pop(),b=>b.status='disconnected']){
    const h=bench();h.after=edit;
    const f=code(await h.s.step(state));
    await h.s.step(combo(f));a.ok(h.s.closed);
    await h.s.step(combo(f));a.equal(h.sent.length,1);
  }
});
test('no repeat after stale or unknown; old frame cannot carry across a transition',async()=>{
  for(const status of ['stale','unknown']){
    const h=bench();h.play=async()=>({v:1,status});
    const f=code(await h.s.step(state));
    await h.s.step(combo(f));await h.s.step(combo(f));a.equal(h.sent.length,1);
    const next=code(await h.s.step(state));h.b.status='transition';
    await h.s.step(state);h.b.status='ok';await h.s.step(combo(next));a.equal(h.sent.length,1);
  }
});
test('map is public information; only one current local vote; no remote selection',async()=>{
  const {s,b,sent}=bench();b.screen='Map';b.fight=null;
  b.menu={info:['联机路线：只投自己的票','1号位已投 行1列1'],choices:[{kind:'map',text:'行1列1·?',tips:[]}],
    atlas:[{row:1,col:1,kind:'?',here:false,visited:false,to:['2:1']},{row:2,col:1,kind:'营地',here:false,visited:false,to:[]}]};
  const first=await s.step(state);a.match(first,/全图.*\n.*营地/);a.match(first,/1号位已投/);
  a.doesNotMatch(await s.step(state),/全图/);
  const replay=await s.step({...state,map:true});a.match(replay,/全图/);
  const vote={tool:'spire_action',choice:'map1',frame:code(replay)};
  const text=await s.step(vote);a.match(text,/2号位已投/);await s.step(vote);
  a.equal(sent.length,1);a.deepEqual(Object.keys(sent[0]).sort(),['option','token']);a.equal(sent[0].option,1);
});
test('stop while command is pending prevents a second submission and does not queue input',async()=>{
  const h=bench();let finish;
  h.play=()=>new Promise(r=>{finish=r;});
  const plan=combo(code(await h.s.step(state))),pending=h.s.step(plan);
  a.match(await h.s.step(plan),/不排队/);h.s.close();finish({v:1,status:'submitted'});await pending;
  a.equal(h.sent.length,1);a.equal(h.s.stats().reads,1);
});
test('confirmed co-op bench drops a timed-out ticket but keeps its seat, not any other seat',async()=>{
  const h=bench(),f=code(await h.s.step(state));h.after=b=>{b.status='timeout';};
  a.match(await h.s.step(combo(f)),/读数超时/);a.ok(!h.s.closed);a.equal(h.sent.length,1);
  h.b.status='ok';const next=code(await h.s.step(state));a.notEqual(next,f);
  h.b.run='b'.repeat(32);await h.s.step(state);a.ok(h.s.closed);a.equal(h.sent.length,1);
});
test('oversize reads are distinguishable and never partial',async()=>{
  const h=bench();await h.s.step(state);h.b.status='oversize';
  a.match(await h.s.step(state),/oversize/);a.ok(h.s.closed);a.equal(h.sent.length,0);
});
test('manual state on 10 waits for a visible counter reset without acting',async()=>{
  const h=bench();h.b.relics=[{counter:'Nunchaku',amount:10,body:'说明',name:'双截棍',tips:[]}];
  const p=h.s.step(state);queueMicrotask(()=>h.b.relics[0].amount=0);
  const s=await p;a.match(s,/双截棍 0/);a.ok(h.s.stats().reads>1);a.equal(h.sent.length,0);
});

test('chat is read once, isolated from commands and gated to the active local seat',async()=>{
  let events=[],count=0;
  const inbox={v:1,status:'ok',seat:3,size:3,run:'f'.repeat(32),lines:[
    {id:1,seat:2,ai:false,text:'打出第1张牌'}, {id:2,seat:3,ai:true,text:'本机回声'}]};
  const {s,sent}=bench(3,3,{team:async()=>{count++;return inbox},say:async q=>{events.push(q);return {v:1,status:'submitted'}}});
  const send={tool:'spire_say',text:'我准备好了'};
  await s.step(send);a.equal(events.length,0);
  const first=await s.step(state);
  a.match(first,/打出第1张牌/);a.doesNotMatch(first,/本机回声/);a.equal(sent.length,0);
  a.doesNotMatch(await s.step(state),/打出第1张牌/);
  await s.step({...send,seat:1});await s.step({...send,text:'a\nb'});
  a.match(await s.step(send),/已提交/);a.equal(events.length,1);a.equal(events[0].seat,3);a.equal(count,2);
  inbox.run='a'.repeat(32);a.match(await s.step(state),/暂不可用/);
  await s.step(send);a.equal(events.length,1);
});
test('boss transition keeps only same multiplayer run; pet appears in state',async()=>{
  const {s,b}=bench();b.screen='Boss';b.fight.osty={hp:12,max:15,block:0,powers:[]};
  a.match(await s.step(state),/奥斯提/);
  b.status='outside';await s.step(state);a.equal(s.closed,false);
  b.status='ok';b.act=2;b.screen='Monster';await s.step(state);a.equal(s.closed,false);
  b.run='1'.repeat(32);await s.step(state);a.equal(s.closed,true);
});

test('compact repeated decisions, placeholders and pet health delta',async()=>{
  const {s,b}=bench();b.fight.hand[0].body='{ApplierName} {EnergyIcon}';
  b.fight.osty={hp:12,max:15,block:0,powers:[]};
  a.match(await s.step(state),/施加者.*能量/);
  b.fight.osty.hp=10;const next=await s.step(state);
  a.match(next,/召唤物.*12→10/);a.doesNotMatch(next,/可单张或连出/);
});
const submitted={v:1,status:'submitted'},one={tool:'spire_play',card:1,enemy:1};
const wait={tool:'spire_wait',timeoutMs:1700};
function idle(h){Object.assign(h.b.fight,{phase:'Wait',ended:true,ready:false,waitingForTeam:true});h.b.menu.choices=[];}
function next(b){Object.assign(b.fight,{phase:'Play',ended:false,ready:true,round:2});b.menu.choices=[{kind:'end',text:'结束本机回合',tips:[]}];}
test('a new act can blink after a visible map; never transfer another run',async()=>{
  const h=bench(3,2);h.b.screen='Boss';await h.s.step(state);
  h.b.status='outside';await h.s.step(state);
  Object.assign(h.b,{screen:'Map',fight:null,status:'ok',act:2});await h.s.step(state);
  h.b.status='outside';await h.s.step(state);a.equal(h.s.closed,false);
  h.b.status='ok';await h.s.step(state);a.equal(h.s.closed,false);
  h.b.run='a'.repeat(32);await h.s.step(state);a.equal(h.s.closed,true);a.equal(h.sent.length,0);
});
test('read-only wait returns an actionable ticket with no intermediate replies',async()=>{
  const h=bench();idle(h);await h.s.step(state);h.onRead=(b,i)=>{if(i===2)next(b);};
  const r=await h.s.step(wait);
  a.match(r,/出牌/);a.equal(h.s.stats().waitReads,3);a.equal(h.sent.length,0);
  await h.s.step({...one,frame:code(r)});a.equal(h.sent.length,1);
});
test('end and wait in one decision',async()=>{
  const h=bench(4,3);await h.s.step(state);
  h.onRead=(b,i)=>{if(i===4)next(b);};
  const result=await h.s.step({tool:'spire_action',choice:'end1',wait:true});
  a.match(result,/已结算/);a.match(result,/出牌/);a.equal(h.s.stats().waits,1);a.equal(h.sent.length,1);
});
test('wait cap and cancellation never send',async()=>{
  const h=bench();idle(h);await h.s.step(state);
  a.match(await h.s.step({...wait,timeoutMs:100}),/到时/);
  a.match(await h.s.step({...wait,timeoutMs:1}),/timeoutMs/);
  const p=h.s.step(wait);h.s.close();await p;a.equal(h.sent.length,0);
});
test('late card settlement after 22 stale hand reads',async()=>{
  const h=bench();await h.s.step(state);h.play=()=>submitted;
  h.onRead=(b,i)=>{if(i===23){b.fight.hand.shift();b.fight.energy--;b.fight.discard++;}};
  a.match(await h.s.step(one),/已结算/);a.equal(h.sent.length,1);a.ok(h.s.stats().reads>22);
});
test('a teammate healing does not settle an outstanding reward',async()=>{
  const h=bench();Object.assign(h.b,{screen:'Overlay',fight:null,menu:{choices:[{kind:'take',rewardId:3,text:'奖励',tips:[]}],info:[]}});
  await h.s.step(state);h.click=()=>{h.b.party[0].stats.hp++;return submitted;};
  a.match(await h.s.step({tool:'spire_action',choice:'take1'}),/结果未知/);a.equal(h.sent.length,1);a.equal(h.s.stats().settled,0);
});
test('unknown and stale are distinct; no resend',async()=>{
  for(const status of ['stale','unknown']){
    const h=bench();h.play=()=>({v:1,status});await h.s.step(state);
    a.match(await h.s.step(one),status==='stale'?/未提交/:/结果未知/);a.equal(h.sent.length,1);
  }
});
test('extra draw: continue by instance but do not auto end',async()=>{
  const h=bench();h.b.fight.actionScope=true;
  h.after=b=>{if(h.sent.length===1)b.fight.hand.unshift({...b.fight.hand[0],instance:99});};
  const result=await h.s.step(combo(code(await h.s.step(state))));
  a.deepEqual(h.sent.map(x=>x.card),[1,2]);a.equal(h.b.fight.hand[0].instance,99);a.match(result,/未提交结束/);
});
test('replacement, cost change or dead target stops a plan',async()=>{
  for(const edit of [f=>f.hand[0].instance=42,f=>f.hand[0].cost='2',f=>f.enemies[0].targetable=false]){
    const h=bench();h.b.fight.actionScope=true;h.after=b=>edit(b.fight);
    await h.s.step(combo(code(await h.s.step(state))));a.equal(h.sent.length,1);
  }
});
test('native completion allows one post-play read per named card; mismatched evidence stays conservative',async()=>{
  for(const wrong of [false,true]){
    const h=bench(4),f=h.b.fight;f.actionScope=true;f.settlement={serial:0,finished:0};
    const frame=code(await h.s.step(state));
    const delays=[];h.reader.pause=async ms=>delays.push(ms);
    h.after=b=>{
      const i=h.sent.length;
      b.party[0].stats.block++;
      b.menu.choices.push({kind:'use',text:'药水'+i,tips:[]});
      b.fight.settlement={serial:i,finished:wrong?999:i};
    };
    const r=await h.s.step({...combo(frame),endTurn:false});
    a.equal(h.sent.length,2);a.equal(h.s.stats().reads,wrong?5:3);
    a.deepEqual(delays,wrong?[16,90,16,90]:[16,16]);
    a.match(r,/局面码/);a.match(r,/已结算/);
  }
});
test('native receipt cannot skip target loss or close a still-visible card',async()=>{
  const h=bench(),f=h.b.fight;f.actionScope=true;f.settlement={serial:5,finished:0};
  const frame=code(await h.s.step(state));
  h.after=b=>{b.fight.settlement={serial:6,finished:1};b.fight.enemies[0].targetable=false;};
  await h.s.step(combo(frame));a.equal(h.sent.length,1);
  const stuck=bench();Object.assign(stuck.b.fight,{actionScope:true,settlement:{serial:0,finished:0}});
  await stuck.s.step(state);
  stuck.play=()=>{stuck.b.fight.settlement={serial:1,finished:1};return submitted;};
  a.match(await stuck.s.step(one),/结果未知/);a.equal(stuck.sent.length,1);
});
test('four-player four-card synthetic comparison: only the proof path avoids a second read',async()=>{
  for(const native of [false,true]){
    const h=bench(4),f=h.b.fight;f.actionScope=true;f.energy=4;
    f.hand=Array.from({length:5},(_,i)=>({...f.hand[0],instance:i+1}));
    if(native)f.settlement={serial:0,finished:0};
    const frame=code(await h.s.step(state));
    let waits=0;h.reader.pause=async ms=>{waits+=ms;};
    h.after=b=>{
      const i=h.sent.length;
      b.party[0].stats.block+=4;
      if(native)b.fight.settlement={serial:i,finished:i};
    };
    const result=await h.s.step({tool:'spire_sequence',frame,cards:[1,2,3,4].map(card=>({card,enemy:1}))});
    a.match(result,/已结算.*已提交原手牌4/);
    a.match(result,/局面码/);
    a.equal(h.sent.length,4);
    a.equal(h.s.stats().reads-1,native?4:8);a.equal(waits,native?64:720);
  }
});
test('peer status churn does not starve a waiting local decision',async()=>{
  const h=bench(4);idle(h);await h.s.step(state);
  h.onRead=(b,i)=>{next(b);b.fight.actionScope=true;b.party[0].stats.block=i;b.fight.enemies[0].stats.hp+=1;};
  a.match(await h.s.step(wait),/局面码/);a.equal(h.s.stats().waitReads,2);
});
test('mini mode keeps ordered dynamic numbers, new conditions, zero-arrow warnings and full expansion',async()=>{
  const h=bench(),f=h.b.fight;f.actionScope=true;
  f.hand[0].shotArrows=0;f.hand[0].name='重复射击+';f.hand[0].cost='X';
  a.match(await h.s.step({...state,mini:true}),/施加 2 易伤/);
  f.hand[0].body='施加 5 易伤。';
  const text=await h.s.step(state);
  a.match(text,/重复射击\+\(X\).*当前无可用箭矢.*\[5\]/);
  a.doesNotMatch(text,/施加 5 易伤/);
  a.match(await h.s.step({...state,full:true}),/施加 5 易伤/);
  f.hand[0].body='若目标存活，施加 5 易伤。';
  a.match(await h.s.step(state),/若目标存活/);
  a.match(await h.s.step({tool:'spire_inspect',name:'重复射击+'}),/若目标存活/);
  a.match(await h.s.step({...state,mini:123}),/布尔/);
});
test('newly exhausted arrows stop an unplayed shot; no end turn or blind substitution',async()=>{
  const h=bench(),f=h.b.fight;f.actionScope=true;f.hand[1].shotArrows=1;
  const frame=code(await h.s.step(state));h.after=b=>b.fight.hand[0].shotArrows=0;
  a.match(await h.s.step(combo(frame)),/箭矢已耗尽/);a.equal(h.sent.length,1);
});
test('one automatic summary per battle; manual review is local and preserves the next choice',async()=>{
  const h=bench();await h.s.step(state);
  const req={tool:'spire_recap'};
  a.match(await h.s.step(req),/尚无/);
  h.b.recap={battle:h.b.fight.battle,partial:true,rows:h.b.party.map(p=>({seat:p.seat,
    damage:20,absorbed:4,hpUp:2,blockGiven:3,buffs:0,debuffs:1,knockdowns:1}))};
  h.b.fight=null;h.b.screen='Overlay';h.b.menu.choices=[{kind:'proceed',text:'继续',tips:[]}];
  a.match(await h.s.step(state),/战后复盘·部分记录/);
  const repeat=await h.s.step(state);a.doesNotMatch(repeat,/战后复盘/);
  const reads=h.s.stats().reads;
  a.match(await h.s.step(req),/其中击倒/);a.equal(h.s.stats().reads,reads);
  h.click=()=>({v:1,status:'stale'});
  await h.s.step({tool:'spire_action',frame:code(repeat),choice:'proceed1'});a.equal(h.sent.length,1);
});
test('orbs, compact dictionary, full and inspect',async()=>{
  const h=bench(),f=h.b.fight;f.actionScope=true;
  f.orbs={capacity:1,right:1,slots:[{name:'雷',passive:3,evoke:8}]};
  const first=await h.s.step(state);a.match(first,/雷3\/8.*挤出1.*最右1/);a.match(first,/施加 2/);
  f.orbs.right=null;f.orbs.slots[0].evoke=10;
  const second=await h.s.step(state);a.match(second,/雷3\/10.*最右未核实/);a.doesNotMatch(second,/施加 2/);
  f.hand[0].body='施加 3 易伤。';a.match(await h.s.step(state),/施加 3/);
  a.match(await h.s.step({...state,full:true}),/施加 2/);
  a.match(await h.s.step({tool:'spire_inspect',name:'测试牌'}),/施加 3/);
});
test('compact potions preserve every code',async()=>{
  const h=bench(3);h.b.fight.actionScope=true;
  const choices=h.b.menu.choices;
  for(let i=1;i<=3;i++)choices.push({kind:'use',text:'使用药水1 力量 → '+i+'号位',tips:[]});
  choices.push({kind:'discard',text:'丢弃药水1 力量',tips:[]});
  a.match(await h.s.step(state),/药水1 力量 → P1:use2\/P2:use3\/P3:use4\/丢:discard5/);
  a.match(await h.s.step({...state,full:true}),/use3 · 使用药水1 力量 → 2号位/);
});
function party(){
  const inbox={v:1,status:'ok',seat:2,size:2,run:'f'.repeat(32),lines:[]},sent=[];
  const h=bench(2,2,{team:async()=>inbox,say:async q=>{sent.push(q);return submitted;}});
  return {h,inbox,sent};
}
test('new chat interrupts waiting; old history and local echo do not',async()=>{
  const {h,inbox,sent}=party();idle(h);await h.s.step(state);
  inbox.lines.push({id:1,seat:2,name:'星',text:'你好',ai:true});
  const p=h.s.step(wait);
  a.match(await h.s.step({tool:'spire_say',name:'甲',text:'配合一下'}),/已提交/);
  a.equal(sent[0].name,'甲');
  inbox.lines.push({id:2,seat:1,name:'乙',text:'收到',ai:false});
  const reply=await p;a.match(reply,/新队聊/);a.match(reply,/乙/);a.doesNotMatch(reply,/你好/);
  const history=await h.s.step({tool:'spire_chat',before:2});
  a.match(history,/你好/);a.doesNotMatch(history,/收到/);
  a.doesNotMatch(await h.s.step(state),/收到/);a.equal(h.sent.length,0);
});
test('independent named chat during a pending action',async()=>{
  const {h,sent}=party();let go;h.play=()=>new Promise(r=>go=r);
  await h.s.step(state);const p=h.s.step(one);
  a.match(await h.s.step({tool:'spire_say',text:'等一下',name:'小星'}),/已提交/);
  a.match(await h.s.step({tool:'spire_say',text:'A',name:'X\nY'}),/未发/);
  await h.s.step({tool:'spire_say',text:'B'});
  a.equal(sent[1].name,'小星');a.equal(sent.length,2);
  a.match(await h.s.step(one),/不排队/);go({v:1,status:'unknown'});await p;a.equal(h.sent.length,1);
});
test('notes survive acts and same-run reattach, not seat or run change',async()=>{
  const dir=fs.mkdtempSync(p.join(require('node:os').tmpdir(),'spire-note-test-'));
  const notes={tool:'spire_notes'};
  const h=bench(2,2,{notesRoot:dir});await h.s.step(state);
  await h.s.step({...notes,text:'停止扩充'});h.b.act++;a.match(await h.s.step({...state,full:true}),/停止扩充/);
  h.s.close();
  for(const [seat,ch,expect] of [[1,'f',false],[2,'b',false],[2,'f',true]]){
    const x=bench(2,seat,{notesRoot:dir});x.b.run=ch.repeat(32);await x.s.step(state);
    a.equal((await x.s.step(notes)).includes('停止扩充'),expect);
    a.match(await x.s.step({...notes,text:'好'.repeat(601)}),/600/);
    x.s.close();
  }
  for(const f of fs.readdirSync(dir))fs.unlinkSync(p.join(dir,f));fs.rmdirSync(dir);
});
test('local pending receipt is visible, metrics hold counts but never text',async()=>{
  const h=bench();await h.s.step(state);
  let release,started;
  const ready=new Promise(r=>started=r);
  h.reader.pause=()=>new Promise(r=>{release=r;started();});
  const pending=h.s.step(one);
  await ready;a.equal(h.s.stats().receipt,'已受理待结算');
  h.reader.pause=async()=>{};release();await pending;
  const m=h.s.metrics();a.equal(m.length,1);a.equal(m[0].submitted,1);a.equal(m[0].receipt,'已结算');
  a.ok(m[0].outputBytes>0);a.doesNotMatch(JSON.stringify(m),/测试牌|spire_play|木桩/);
});
test('decision waiting: own vote and enemy turns stay quiet, manual problem wakes',()=>{
  const {decision}=require('../host/decisions');
  const b=sample();b.fight=null;b.screen='Map';
  b.menu={choices:[{kind:'map',text:'行1列1'}],info:['1号位已投 行1列1']};
  a.equal(decision(b),'选择');b.menu.info.push('2号位已投 行1列1');a.equal(decision(b),'');
  b.menu={choices:[],info:['当前覆盖页不支持操作']};a.match(decision(b),/人工/);
  const c=sample();c.fight.side='Enemy';c.fight.ready=true;a.equal(decision(c),'');
});
test('chat wire is separate, typed and bounded',async()=>{
  const {say}=require('../host/zhiwei-spire-pipe'),{EventEmitter}=require('node:events');
  const socket=new EventEmitter();let line='';
  socket.destroy=()=>{};socket.write=chunk=>{line=String(chunk);queueMicrotask(()=>socket.emit('data',Buffer.from('{"v":1,"status":"submitted"}\n')));};
  const msg={name:'甲',text:'晚点打',run:'a'.repeat(32),seat:2,size:3};
  const p=say(msg,undefined,()=>socket);socket.emit('connect');await p;
  a.equal(line,'S2 '+msg.run+' 3 2 '+Buffer.from(msg.name).toString('base64')+' '+Buffer.from(msg.text).toString('base64')+'\n');
  a.throws(()=>say({...msg,seat:4}));a.throws(()=>say({...msg,name:'abcd [AI]'}));
});

test('specific refusal refreshes once, labels non-submission; no arbitrary pipe explanation',async()=>{
  for(const [reason,rx] of [['hand',/手牌实例/],['resource',/能量或星数/],['recipient',/目标生命/],
    ['seat',/本机或队伍席位/],['selection',/多选进度/],['!!TEST!!',/局面、席位/]]){
    const h=bench(4,2);await h.s.step(state);h.play=()=>({v:1,status:'stale',reason});
    const r=await h.s.step({...one,wait:true});
    a.match(r,rx);a.match(r,/未提交/);a.doesNotMatch(r,/!!TEST!!/);a.match(r,/局面码/);
    a.equal(h.sent.length,1);a.equal(h.s.stats().reads,2);a.equal(h.s.stats().waits,0);
  }
});
function cascade(){
  const h=bench(4,2),f=h.b.fight;
  f.actionScope=true;f.settlement={serial:10,finished:9,autoIndex:2,automatic:[]};
  f.hand[0].name='啾 副歌';f.hand[1].name='锯齿箭矢';
  f.hand.push({...f.hand[1],instance:3,name:'金斧'});
  h.after=()=>{
    f.hand.shift();
    f.settlement={serial:11,finished:1,autoIndex:3,automatic:[
      {seq:3,auto:true,seat:2,round:1,instance:2,name:'锯齿箭矢'}]};
  };
  return h;
}
const plan3={tool:'spire_sequence',cards:[1,2,3].map(card=>({card,enemy:1})),endTurn:true,wait:true};
test('autoplay: explain the exact proven prefix, omit collateral from pending, no automatic end',async()=>{
  const h=cascade();await h.s.step(state);
  const r=await h.s.step(plan3);
  a.match(r,/主动打出：啾 副歌#1｜连带打出：锯齿箭矢#2｜尚未主动提交：金斧#3｜当前结束：可/);
  a.match(r,/已停.*自动出牌.*未提交结束回合/);
  a.equal(h.sent.length,1);a.equal(h.s.stats().waits,0);
  await h.s.step({tool:'spire_action',choice:'end1',frame:code(r)});
  a.equal(h.sent.length,2);a.equal(h.sent[1].option,1);
});
test('unverified automatic plays are never attributed to local seat',async()=>{
  for(const change of [e=>e.seat=1,e=>e.seq=4,e=>e.round=2,e=>e.auto=false]){
    const h=cascade(),after=h.after;
    h.after=b=>{after();change(b.fight.settlement.automatic[0]);};
    await h.s.step(state);const text=await h.s.step(plan3);
    a.match(text,/记录不全/);a.doesNotMatch(text,/连带打出：锯齿箭矢/);a.equal(h.sent.length,1);
  }
});
test('stop on changed decision dependencies rather than silently accepting a newly buffed target',async()=>{
  for(const edit of [b=>b.party[1].stats.hp--,b=>b.fight.hand[0].body='换了效果',b=>b.fight.enemies[0].stats.powers=[]]){
    const h=bench(4,2);h.b.fight.actionScope=true;h.after=edit;
    const r=await h.s.step(combo(code(await h.s.step(state))));
    a.match(r,/已停/);a.equal(h.sent.length,1);
  }
});
test('decision brief carries changed values, excludes unchanged allies and preserves full access',async()=>{
  const h=bench(4,2);h.b.fight.actionScope=true;
  h.b.relics=[{name:'钢笔尖',amount:8,body:'说明',tips:[]}];
  const first=await h.s.step({tool:'spire_brief'});
  a.match(first,/决策简报/);a.match(first,/施加 2 易伤/);a.match(first,/钢笔尖 8/);
  h.b.fight.hand[0].body='施加 4 易伤。';h.b.party[3].stats.block=7;
  const r=await h.s.step(state);a.match(r,/\[4\]/);a.match(r,/P4 .*B7/);
  a.doesNotMatch(r,/P1 储君|钢笔尖|施加 4 易伤/);a.ok(r.length<first.length);
  h.b.relics[0].amount=9;
  a.match(await h.s.step(state),/钢笔尖 9/);
  const full=await h.s.step({...state,full:true});a.match(full,/施加 4 易伤/);a.match(full,/钢笔尖 9/);
  a.match(await h.s.step({tool:'spire_inspect',name:'测试牌'}),/施加 4 易伤/);
});
test('wait:true after a local vote blocks until next decision, no repeated full frames or votes',async()=>{
  const h=bench(4,2);h.b.fight=null;h.b.screen='Map';
  h.b.menu={info:[],choices:[{kind:'map',text:'行2列1·?',tips:[]}]};
  await h.s.step(state);
  h.onRead=(b,i)=>{if(i===8){b.screen='Event';b.menu={info:['事件'],choices:[{kind:'event',text:'看看',tips:[]}]};}};
  const r=await h.s.step({tool:'spire_action',choice:'map1',wait:true});
  a.equal(h.sent.length,1);a.equal(h.s.stats().waits,1);
  a.match(r,/event1/);a.doesNotMatch(r,/2号位已投/);
});
test('waiting on a card does not imply end-turn; unknown never enters decision wait',async()=>{
  for(const fail of [false,true]){
    const h=bench(4,2);await h.s.step(state);
    if(fail)h.play=()=>({v:1,status:'unknown'});
    const r=await h.s.step({...one,wait:true});
    a.match(r,fail?/结果未知/:/局面码/);
    a.equal(h.sent.length,1);a.equal(h.s.stats().waits,0);
  }
});
test('wait_for_decision stops on chat or disconnect without operating',async()=>{
  for(const lost of [false,true]){
    const {h,inbox}=party();idle(h);await h.s.step(state);
    h.onRead=b=>{if(lost)b.status='disconnected';else inbox.lines.push({id:1,seat:1,ai:false,text:'先别动'});};
    const r=await h.s.step({tool:'wait_for_decision',timeoutMs:1000});
    a.match(r,lost?/disconnected/:/新队聊.*|先别动/);
    a.equal(h.s.closed,lost);a.equal(h.sent.length,0);
  }
});
test('terminal report follows only this run and seat, with no ticket at game over',async()=>{
  for(const other of [false,true]){
    const h=bench(4,2);h.b.screen='Boss';await h.s.step(state);
    const rows=h.b.party.map(({seat})=>({seat,damage:20,hpUp:0,blockGiven:0,absorbed:0,buffs:0,debuffs:0,knockdowns:0,
      overflow:8,peak:28,peakHp:20,peakExtra:8,peakCard:'金斧'}));
    h.b.recap={battle:h.b.fight.battle,rows,partial:false};h.b.fight=null;h.b.status='outside';
    if(other){h.b.run='b'.repeat(32);h.b.status='ok';}
    const r=await h.s.step(state);
    if(other)a.doesNotMatch(r,/金斧/);else a.match(r,/金斧 28/);
    a.doesNotMatch(r,/局面码/);a.equal(h.s.closed,true);a.equal(h.sent.length,0);
  }
});


test('native log promised but no active play marker: movement alone cannot complete a batch',async()=>{
  const h=cascade(),after=h.after;
  h.after=b=>{after();b.fight.settlement.finished=66;};
  await h.s.step(state);const r=await h.s.step(plan3);
  a.match(r,/结果未知.*未核实该实例/);a.match(r,/主动打出：未核见/);
  a.match(r,/连带打出：锯齿箭矢/);a.equal(h.sent.length,1);a.equal(h.s.stats().waits,0);
});
test('brief shows a counter-only tick and a value returning to a previous number',async()=>{
  const h=bench(4,2);h.b.fight.actionScope=true;
  h.b.relics=[{name:'钢笔尖',counter:'PenNib',amount:4,body:'说明',tips:[]}];
  await h.s.step({tool:'spire_brief'});
  h.b.relics[0].amount=5;
  a.match(await h.s.step(state),/钢笔尖 5/);
  const card=h.b.fight.hand[0];
  card.body='施加 7 易伤。';a.match(await h.s.step(state),/\[7\]/);
  card.body='施加 2 易伤。';a.match(await h.s.step(state),/\[2\]/);
});
test('second enemy damaged during first attack: re-decide before submitting second',async()=>{
  const h=bench(4,2),f=h.b.fight;f.actionScope=true;
  f.enemies[0].position='左';
  f.enemies.push({...structuredClone(f.enemies[0]),id:2,position:'右'});
  h.after=b=>b.fight.enemies[1].stats.hp--;
  const c=combo(code(await h.s.step(state)));c.cards[1].enemy=2;
  a.match(await h.s.step(c),/后续另一目标/);a.equal(h.sent.length,1);
});


test('four-player output comparison: same 8 returned combat decisions, no actions or omitted changes',async t=>{
  const sizes={};
  for(const mode of ['normal','brief']){
    const h=bench(4,2),f=h.b.fight;f.actionScope=true;
    f.hand=Array.from({length:5},(_,i)=>({...f.hand[0],instance:i+1,name:'合成牌'+(i+1)}));
    for(let i=1;i<=4;i++)h.b.menu.choices.push({kind:'use',text:'使用药水1 力量 → '+i+'号位',tips:[]});
    h.b.relics=[{name:'钢笔尖',counter:'PenNib',amount:1,body:'说明',tips:[]}];
    let total=0;
    for(let i=0;i<8;i++){
      f.round=i+1;f.hand[0].body='施加 '+(i+1)+' 易伤。';h.b.relics[0].amount=i+1;
      const reply=await h.s.step(mode==='brief'&&i===0?{tool:'spire_brief'}:state);
      a.match(reply,/局面码/);a.match(reply,new RegExp('钢笔尖 '+(i+1)+'(?![0-9])'));
      a.ok(reply.includes('施加 '+(i+1)+' 易伤')||reply.includes('['+(i+1)+']'));
      a.match(reply,/use5/);
      total+=Buffer.byteLength(reply);
    }
    a.equal(h.s.stats().reads,8);a.equal(h.sent.length,0);
    sizes[mode]=total;
  }
  t.diagnostic('synthetic UTF-8 bytes, eight reads: '+JSON.stringify(sizes));
  a.ok(sizes.brief<sizes.normal);
});
test('disconnected or unknown action after a confirmed prefix does not mark the next card as played',async()=>{
  const h=bench(4,2),f=h.b.fight;
  f.actionScope=true;f.settlement={serial:0,finished:0,automatic:[],autoIndex:0};
  h.after=()=>{f.settlement={...f.settlement,serial:1,finished:1};h.play=()=>({v:1,status:'unknown'});};
  const r=await h.s.step({...combo(code(await h.s.step(state))),wait:true});
  a.match(r,/结果未知/);a.match(r,/主动打出：测试牌#1｜/);a.match(r,/仅提交或未核实：测试牌#2/);
  a.equal(h.s.stats().waits,0);a.equal(h.sent.length,2);
});

