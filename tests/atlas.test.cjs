'use strict';
const {sample,pair,SpireReader}=require('./fixture.cjs');
const a=require('node:assert/strict'),test=require('node:test');
function setup(){
  const f=sample();f.screen='Map';f.fight=null;f.together=1;
  const node=(row,col,kind,...to)=>({row,col,kind,visited:false,here:false,to});
  const atlas=[node(0,1,'先古之民','1:1','1:2'),node(1,1,'?','2:3'),node(1,2,'商店','2:3'),
    node(2,3,'营地','3:3'),node(3,3,'精英','4:1'),node(4,1,'首领')];
  atlas[0].here=true;
  f.menu={ticket:'a'.repeat(32),info:['联机路线'],choices:[{kind:'map',text:'行1列1·?',tips:[]}],atlas};
  let order=0,calls=0;
  const reader=new SpireReader(async()=>f,'player',null,async()=>{calls++;return {v:1,status:'submitted'};});
  let turn=reader.turn([]);
  return {f,reader,atlas,get calls(){return calls;},reset(messages=[]){turn=reader.turn(messages);},
    read(args={}){return turn('spire_state',args,{callId:'r'+ ++order});},
    action(choice){return turn('spire_action',{choice,frame:'aaaaaaaa'},{callId:'a'+ ++order});}};
}
test('full act paths once; unknown stays unknown; unchanged votes and graph cost nothing',async()=>{
  const h=setup();const text=await h.read();
  a.match(text,/幕1全图.*位置 0:1\n0:1先古之民→1:1,1:2；1:1\?→2:3；1:2商店→2:3；2:3营地→3:3；3:3精英→4:1；4:1首领/);
  h.atlas.reverse();h.atlas.at(-1).to.reverse();
  a.doesNotMatch(await h.read(),/全图|地图变化|首领|商店|联机路线/);
  h.f.menu.info.push('1号位已投 行1列1');
  const changed=await h.read();a.match(changed,/已投/);a.doesNotMatch(changed,/全图|首领/);
});
test('progress survives entering another room and moving; no stale action for a far point',async()=>{
  const h=setup();await h.read();const m=h.f.menu;
  h.f.screen='Overlay';h.f.menu=null;await h.read();
  h.f.screen='Map';h.f.floor++;h.f.menu=m;
  Object.assign(h.atlas[0],{here:false,visited:true});h.atlas[1].here=true;
  h.atlas[2].to=[];
  const s=await h.read();a.match(s,/地图变化.*当前位置 1:1.*0:1先古之民✓.*1:2商店/);
  a.doesNotMatch(s,/全图|首领|精英/);await h.action('map2');a.equal(h.calls,0);
});
test('full view and dedicated reread; bookmark from same act cannot grant a vote',async()=>{
  const h=setup();await h.read();
  for(const q of [{map:true},{full:true}])a.match(await h.read(q),/全图.*\n.*首领/);
  h.reset();h.f.screen='Overlay';h.f.menu=null;
  a.doesNotMatch(await h.read(),/首领/);
  const s=await h.read({map:true});a.match(s,/非实时.*\n.*首领/);a.doesNotMatch(s,/局面码|map1/);
  await h.action('map1');a.equal(h.calls,0);
  h.f.act++;a.match(await h.read({map:true}),/还没有/);
});
test('act, run and seat reset independently even for identical layouts',async()=>{
  const h=setup();await h.read();
  for(const edit of [{act:2},{seat:1},{run:'b'.repeat(32)}]){
    Object.assign(h.f,edit);a.match(await h.read(),/全图/);
    a.doesNotMatch(await h.read(),/全图/);
  }
});
test('cross-turn deltas require exact delivered graph receipts; edited or missing base reanchors',async()=>{
  const h=setup(),s=await h.read();h.reset(pair('r1',s));
  h.atlas[1].kind='普通战';const d=await h.read();
  a.match(d,/地图变化.*1:1普通战/);a.doesNotMatch(d,/首领/);
  h.reset([...pair('r1',s),...pair('r2',d)]);a.doesNotMatch(await h.read(),/首领/);
  h.reset(pair('r2',d));a.match(await h.read(),/全图/);
  h.reset(pair('r1',s+' '));a.match(await h.read(),/全图/);
});
test('older Mod or malformed optional graph never fabricates a route or destroys available actions',async()=>{
  for(const bad of [undefined,[],[{kind:'fake'}],['text'],{nodes:[]},'secret']){
    const h=setup();h.f.menu.atlas=bad;
    const s=await h.read({map:true});a.match(s,/未取得有效全图/);a.match(s,/map1 ·/);
    a.doesNotMatch(s,/secret|fake|首领/);
  }
  for(const edit of [{to:['9:9']},{to:['0:1']},{here:true},{kind:'secret'},{row:0,col:1}]){
    const h=setup();Object.assign(h.atlas[1],edit);
    a.match(await h.read({map:true}),/未取得有效全图/);
  }
});
test('player schema advertises map, no new controls or read-only mode expansion',async()=>{
  const h=setup();a.equal(h.reader.definitions()[0].input_schema.properties.map.type,'boolean');
  const ro=new SpireReader(async()=>h.f);
  a.equal(ro.definitions()[0].input_schema.properties.map,undefined);
  a.doesNotMatch(await ro.turn([])('spire_state',{},{callId:'ro'}),/全图|首领/);
  a.match(await h.read({map:1}),/只支持/);
});
