'use strict';
const a=require('node:assert/strict'),test=require('node:test');
const {sample,SpireReader}=require('./fixture.cjs');
const args={frame:'0a1b2c3d',card:1,enemy:12};
function fixture(enabled=true,result='submitted'){
  const v=sample(),sent=[];
  const f=v.fight;f.ticket=args.frame+'a'.repeat(24);
  f.enemies[0].id=12;
  const reader=new SpireReader(async()=>v,enabled,async packet=>{
    sent.push(packet);if(result==='throw')throw Error('SECRET'); return {v:1,status:result};
  });
  let serial=0;
  const turn=()=>{
    const run=reader.turn([]);
    return {state:()=>run('spire_state',{},{callId:'s'+(++serial)}),
      inspect:()=>run('spire_inspect',{name:'易伤'},{callId:'i'+(++serial)}),
      play:(values=args,signal)=>run('spire_play',values,{callId:'p'+(++serial),signal})};
  };
  return {v,f,reader,sent,turn,...turn()};
}

test('only opt-in mode can propose a single card; a fresh state is mandatory, no auto action on read',async()=>{
  const ro=fixture(false);a.doesNotMatch(await ro.state(),/局面码/);await ro.play();a.equal(ro.sent.length,0);
  const b=fixture();a.match(await b.play(),/先用 spire_state/);const s=await b.state();
  a.match(s,/局面码 0a1b2c3d/);a.match(s,/敌12 木桩（唯一可见）/);a.ok(!s.includes(b.f.ticket));a.equal(b.sent.length,0);
  a.match(await b.play(),/本机玩家已确认.*尚未核实结算/);a.match(await b.play(),/先用 spire_state/);
  a.deepEqual(b.sent,[{token:b.f.ticket,card:1,enemy:12,player:undefined}]);
});
test('no crossing owner turns; inspect or a newer state invalidates older codes',async()=>{
  const b=fixture();await b.state();a.match(await b.turn().play(),/先用/);await b.inspect();a.match(await b.play(),/先用/);
  await b.state();b.f.ticket='e'.repeat(32);await b.state();a.match(await b.play(),/先用/);a.equal(b.sent.length,0);
});
test('strict arguments, no control fields, no ordinals in place of enemy numbers, no extras sent',async()=>{
  const b=fixture();
  for(const more of [{enemy:1},{enemy:12,player:1},{enemy:0},{enemy:1.5},{card:3},{card:'1'},{frame:'deadbeef'},
    {confirm:true},{card:0},{id:1},{command:'move'},{name:'木桩'},{pipe:'local'},{player:null}]) {
    await b.state();await b.play({...args,...more});
  }
  await b.state();await b.play(args,AbortSignal.abort());a.equal(b.sent.length,0);
});
test('party seat required for allies, implicit targets forbid enemy/player, unusual targets are left to the player',async()=>{
  const b=fixture();
  for(const target of ['Self','None','AllAllies','AllEnemies','RandomEnemy']){
    b.f.hand[0].target=target;
    await b.state();a.match(await b.play(),/目标不符/);
    await b.state();a.match(await b.play({frame:args.frame,card:1}),/本机玩家已确认/);
  }
  for(const target of ['AnyPlayer','AnyAlly']){
    b.f.hand[0].target=target;await b.state();a.match(await b.play(),/目标不符/);
    await b.state();a.match(await b.play({frame:args.frame,card:1,player:1}),/本机玩家已确认/);
  }
  for(const target of ['Osty','TargetedNoCreature']){
    b.f.hand[0].target=target;await b.state();a.match(await b.play(),/暂不支持/);
  }
  a.equal(b.sent.length,7);
});
test('not playable, unknown costs and untargetable masks never produce proposals',async()=>{
  const b=fixture();b.f.enemies[0].targetable=false;
  a.match(await b.state(),/不可指向/);await b.play();b.f.enemies[0].targetable=true;
  for(const value of [false,null]){b.f.hand[0].playable=value;await b.state();await b.play();}
  b.f.hand[0].playable=true;b.f.hand[0].cost='';await b.state();await b.play();
  a.equal(b.sent.length,0);
});
test('unknown or duplicate enemy IDs, malformed position, inactive or partial hand issue no ticket',async()=>{
  for(const change of [f=>f.enemies.push({...f.enemies[0]}),f=>delete f.enemies[0].id,
    f=>f.enemies[0].position='bad',f=>f.enemies[0].id=0,f=>f.phase='Select',
    f=>f.side='Enemy',f=>f.partial=true,f=>f.proposals=false,f=>f.ticket='bad',f=>f.ticket=null]) {
    const b=fixture();change(b.f);a.doesNotMatch(await b.state(),/局面码/);await b.play();a.equal(b.sent.length,0);
  }
});
test('declined, expired, stale, rejection and uncertain outcomes are distinct and never retried',async()=>{
  for(const [code,message] of [['declined',/取消/],['expired',/到期/],['stale',/已变/],['rejected',/未接受/],
    ['throw',/不要重试/],['unknown',/不要重试/],['__proto__',/不要重试/]]){
    const b=fixture(true,code);await b.state();const s=await b.play();a.match(s,message);a.doesNotMatch(s,/SECRET|已确认/);
    await b.play();a.equal(b.sent.length,1);
  }
});
test('new combat on same floor and round forces full board, but not a repeated glossary',async()=>{
  const b=fixture();await b.state();b.f.battle='1'.repeat(32);const s=await b.state();
  a.match(s,/当前全景/);a.match(s,/敌12/);a.doesNotMatch(s,/〔首见〕/);
});
test('concurrent play attempts cannot reuse an outstanding click',async()=>{
  const b=fixture();await b.state();
  const results=await Promise.all([b.play(),b.play()]);
  a.match(results[1],/等待确认/);a.equal(b.sent.length,1);
});

const {fromFlags}=require(require('node:path').join(require('./fixture.cjs').src,'zhiwei-spire'));
test('mode flag is local to desktop startup, read-only wins; old confirm and missing game opt-in never play direct',async()=>{
  const ro='--zhiwei-spire-readonly',yes='--zhiwei-spire-confirm',go='--zhiwei-spire-direct';
  a.equal(fromFlags([]),null);
  for(const flags of [[ro],[ro,yes],[ro,go],[yes,go]])a.equal(fromFlags(flags).send,null);
  a.equal(fromFlags([go]).direct,true);a.equal(fromFlags([yes]).direct,false);
  for(const [mode,fields] of [['direct',{}],['direct',{direct:true,proposals:true}],
      ['direct',{direct:false,proposals:false}],[true,{direct:true,proposals:false}]]){
    const b=fixture(mode);Object.assign(b.f,fields);
    a.doesNotMatch(await b.state(),/局面码/);await b.play();a.equal(b.sent.length,0);
  }
});
test('direct path is single-use, rejects made-up control arguments and carries no confirmation wording',async()=>{
  const b=fixture('direct');Object.assign(b.f,{direct:true,proposals:false});
  a.match(await b.state(),/可直接打一张/);await b.play({...args,confirm:true});await b.play({...args,action:'end_turn'});
  a.equal(b.sent.length,0);const out=await b.play();a.match(out,/游戏已接收手牌 1/);
  a.doesNotMatch(out,/确认|提议/);await b.play();a.equal(b.sent.length,1);
});
test('uncertain, denied or rejected direct play never fetches a new code or attempts another card',async()=>{
  for(const outcome of ['unknown','throw','rejected','blocked','cancelled','declined']){
    let reads=0,calls=0;const b=sample();Object.assign(b.fight,{direct:true,proposals:false,ticket:args.frame+'b'.repeat(24)});
    const run=new SpireReader(async()=>{reads++;return b;},'direct',async()=>{
      calls++;if(outcome==='throw')throw Error('private');return {v:1,status:outcome};
    }).turn([]);
    await run('spire_state',{},{callId:'see'});
    const reply=await run('spire_play',{...args,enemy:1},{callId:'try'});
    a.doesNotMatch(reply,/已接收|局面码|private/);
    await run('spire_play',{...args,enemy:1},{callId:'again'});a.equal(reads,1);a.equal(calls,1);
  }
});
test('refresh after stale must be fresh and verified; failed refresh never restores the prior ticket',async()=>{
  for(const kind of ['throw','reused','outside','partial']){
    let reads=0,calls=0;
    const b=sample();Object.assign(b.fight,{direct:true,proposals:false,ticket:args.frame+'b'.repeat(24)});
    const run=new SpireReader(async()=>{
      if(reads++===0)return b;
      if(kind==='throw')throw Error('broken');
      if(kind==='outside')return {v:1,status:'outside'};
      if(kind==='partial'){b.fight.partial=true;b.fight.ticket='c'.repeat(32);}
      return b;
    },'direct',async()=>{calls++;return {v:1,status:'stale'};}).turn([]);
    await run('spire_state',{},{callId:'see'});
    const msg=await run('spire_play',{...args,enemy:1},{callId:'try'});
    a.match(msg,/未出牌/);a.doesNotMatch(msg,/局面码 [a-f0-9]{8}/);
    await run('spire_play',{...args,enemy:1},{callId:'again'});a.equal(reads,2);a.equal(calls,1);
  }
});
