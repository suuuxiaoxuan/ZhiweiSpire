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
    const v=structuredClone(b);
    v.menu.ticket=v.menu.choices.length?(++serial).toString(16).padStart(8,'0')+'a'.repeat(24):null;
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
    sent.push(packet);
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
test('no background reads, no inherited move, wait, deck command or remote seat selector',async()=>{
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
