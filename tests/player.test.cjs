'use strict';
const {src,sample,SpireReader}=require('./fixture.cjs');
const p=require('node:path'),a=require('node:assert/strict'),test=require('node:test');
const {fromFlags}=require(p.join(src,'zhiwei-spire'));
const {choose}=require(p.join(src,'zhiwei-spire-pipe'));
const frame='abc12345',token=frame+'0'.repeat(24),args={frame,choice:'end1'};
const current=(code=frame)=>{
  const f=sample();const t=code+token.slice(8);
  Object.assign(f.fight,{direct:true,proposals:false,ticket:t});
  f.menu={ticket:t,choices:[{kind:'end',text:'结束回合',tips:[]}],info:[]};
  return f;
};
function env(read,answer) {
  const calls=[];
  const send=async v=>{calls.push(v);return answer?answer():{v:1,status:'submitted'};};
  const run=new SpireReader(read||(()=>current()),'player',send,send,
    async()=>({v:1,status:'ok',seat:1,deck:Array(11).fill(current().fight.hand[0])})).turn([]);
  let i=0;const ask=(name='spire_state',data={})=>run(name,data,{callId:'p'+ ++i});
  return {ask,calls,act:(a=args)=>ask('spire_action',a),play:()=>ask('spire_play',{frame,card:1,enemy:1})};
}
test('no privilege increase from existing or conflicting flags',()=>{
  for(const flags of [['direct'],['confirm'],['readonly'],['player','confirm'],['player','direct'],['player','readonly']]){
    const tools=fromFlags(flags.map(s=>'--zhiwei-spire-'+s)).definitions();
    a.ok(!tools.some(t=>['spire_deck','spire_action'].includes(t.name)));
  }
  a.equal(fromFlags(['--zhiwei-spire-player']).definitions().length,5);
});
test('both ways of spending a ticket cancel the other, including a failed option',async()=>{
  const r=env();
  await r.ask();await r.act();await r.play();a.equal(r.calls.length,1);
  await r.ask();await r.play();await r.act();a.equal(r.calls.length,2);
  await r.ask();await r.act({frame,choice:'remove1'});await r.act();a.equal(r.calls.length,2);
  a.deepEqual(r.calls[0],{token,option:1});
});
test('unknown, mismatching and malformed menu inputs never grant authority',async()=>{
  for(const mutate of [f=>f.menu.ticket='b'.repeat(32),f=>f.menu.choices[0].kind='console',
    f=>f.menu.choices[0].text='a'.repeat(2000),f=>f.menu.ticket=null,f=>f.menu.choices=[]]){
    const f=current();mutate(f);const r=env(()=>f);
    a.match(await r.ask(),/未收到完整/);await r.act();a.equal(r.calls.length,0);
  }
  const r=env();await r.ask();
  for(const bad of [{...args,nodePath:'x'},{...args,enemy:2},{frame,choice:'end1\n'}, {frame,choice:'end01'}])await r.act(bad);
  a.equal(r.calls.length,0);
  for(const option of [-1,0,0.1,'1',257])a.throws(()=>choose({token,option}));
});
test('pre-submit stale gets one fresh board without submitting again; post-submit unknown never retried',async()=>{
  let reads=0;
  const r=env(()=>current(++reads===1?frame:'bbbbcccc'),()=>({v:1,status:'stale'}));
  await r.ask();a.match(await r.act(),/重新选择.*\n.*bbbbcccc/);a.equal(r.calls.length,1);a.equal(reads,2);
  const u=env(()=>{reads++;return current();},()=>{throw Error('not a receipt');});
  await u.ask();a.match(await u.act(),/不要重试/);await u.act();a.equal(reads,3);a.equal(u.calls.length,1);
});
test('deck is local and paged, clears last choice, inspection cannot retain authority',async()=>{
  const r=env();await r.ask();a.match(await r.ask('spire_deck'),/11 张.*第1页[\s\S]*page 2/);
  a.match(await r.ask('spire_deck',{page:2}),/11\. 测试牌/);
  a.match(await r.ask('spire_deck',{player:1}),/只接受/);await r.act();
  await r.ask();await r.ask('spire_inspect',{name:'易伤'});await r.act();a.equal(r.calls.length,0);
});
test('lazy menu: only a changed price/label or option set is listed again',async()=>{
  const f=current();const r=env(()=>f);a.match(await r.ask(),/end1 · 结束回合/);
  const same=await r.ask();a.match(same,/局面码/);a.doesNotMatch(same,/end1/);
  f.menu.choices=[{kind:'buy',text:'75 金',tips:[]}];a.match(await r.ask(),/buy1 · 75 金/);
  f.menu.choices[0].text='80 金';a.match(await r.ask(),/80 金/);
  f.menu={ticket:null,choices:[],info:[]};a.match(await r.ask(),/没有其他可执行项/);
});
test('map without hand has a separate usable choice, not a playable card',async()=>{
  const f=current();f.screen='Map';f.fight=null;f.menu.choices[0]={kind:'map',text:'投票',tips:[]};
  const r=env(()=>f);a.match(await r.ask(),/局面码 abc12345/);await r.play();a.equal(r.calls.length,0);
  await r.ask();await r.act({frame,choice:'map1'});a.equal(r.calls.length,1);
});
