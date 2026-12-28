'use strict';
const {quietCounter}=require('./zhiwei-spire-plan');

// Compare only sanitized projections, never game objects or command tickets.
const join=parts=>parts.filter(Boolean).join('，');
function change(label,a,b) {
  if(a===b)return '';
  if(b===null)return label+'未显示';
  return label+' '+(a===null?'':a+'→')+b;
}
function pair(label,a,maxA,b,maxB) {
  if(b===null||maxA===maxB)return change(label,a,b);
  return change(label,a===null?null:a+'/'+maxA,b+'/'+maxB);
}

// A name can occur twice. Compare the group, not one arbitrary member.
function grouped(rows) {
  const map=new Map();
  for(const {name,text} of rows){
    if(!map.has(name))map.set(name,[]);
    map.get(name).push(text);
  }
  return map;
}
function inventory(old,now) {
  const a=grouped(old),b=grouped(now),out=[];
  for(const name of new Set([...a.keys(),...b.keys()])){
    const p=a.get(name)||[],q=b.get(name)||[];
    if(p.length===q.length&&p.every((t,i)=>t===q[i]))continue;
    if(!q.length)out.push(name+'不再显示');
    else if(!p.length)out.push('新增 '+q.join('、'));
    else if(p.length===1&&q.length===1&&p[0].startsWith(name+' ')&&q[0].startsWith(name+' '))
      out.push(p[0]+'→'+q[0].slice(name.length+1));
    else out.push('现为 '+q.join('、'));
  }
  // The ordering of persistent items can be meaningful in the game.
  if(!out.length&&old.some((v,i)=>v.text!==now[i]?.text))
    out.push('顺序 '+now.map(x=>x.text).join('、'));
  return join(out);
}
function actors(a,b,out) {
  let lost=false, any=false;
  for(const id of a.keys())if(!b.has(id)){out.push(id+'：不再可见');lost=true;}
  for(const [id,y] of b){
    if(id.startsWith('敌'))any=true;
    const x=a.get(id);
    if(!x){out.push('现可见 '+y.line);continue;}
    const parts=[
      change('名称',x.name,y.name),
      x.position===y.position?'':'位置 '+y.position,
      x.targetable===y.targetable?'':y.targetable?'可指向':'不可指向',
      pair('生命',x.hp,x.max,y.hp,y.max),
      change('格挡',x.block,y.block),
      inventory(x.powers,y.powers),
      x.intent===y.intent?'':'意图 '+y.intent
    ];
    const text=join(parts);
    if(text)out.push(id+'：'+text);
  }
  if(lost&&!any)out.push('当前未核见敌人');
}
function resources(a,b,out) {
  const text=join([pair('能量',a.energy,a.capacity,b.energy,b.capacity),change('星',a.stars,b.stars),
    change('抽牌堆',a.draw,b.draw),change('弃牌',a.discard,b.discard),change('消耗',a.exhaust,b.exhaust)]);
  if(text)out.push(text);
}
function hand(a,b,out) {
  // With occluded cards or an older Mod, do not infer which copy moved.
  if(a.partial||b.partial||!a.identified||!b.identified){
    if(a.text!==b.text||a.identified!==b.identified)out.push(b.text);
    return;
  }
  const prev=new Map(a.cards.map(c=>[c.instance,c]));
  const now=new Map(b.cards.map(c=>[c.instance,c]));
  const removed=a.cards.filter(c=>!now.has(c.instance)).map(c=>c.slot+'.'+c.name);
  const moved=[],added=[],updated=[];
  for(const c of b.cards){
    const old=prev.get(c.instance);
    if(!old){added.push('新入手 '+c.line);continue;}
    if(c.slot!==old.slot)moved.push(old.slot+'→'+c.slot);
    const text=join([
      change('名称',old.name,c.name),change('费用',old.energy,c.energy),
      change('星费',old.star||'无',c.star||'无'),change('类型',old.type,c.type),
      change('目标',old.target||'无',c.target||'无'),
      old.playable===c.playable?'':c.playable===null?'可用性未核实':c.playable?'当前可打出':'当前不可打出',
      old.shot===c.shot?'':c.shot||'箭矢未核见',
      old.detail===c.detail?'':'说明 '+c.detail
    ]);
    if(text)updated.push('手牌'+c.slot+'：'+text);
  }
  // Snapshots show membership, not why a card disappeared or entered.
  if(removed.length)out.push('离手（旧序）'+removed.join('、')+(b.cards.length?'':'；手牌已空'));
  if(moved.length)out.push('手牌移位（旧→新）'+moved.join('、'));
  out.push(...added,...updated);
}

// A delta chain is only valid when every material receipt, from the full
// anchor onwards, is still visible, in order. Unchanged reads are not links.
function witnessed(required,events) {
  let i=0;
  for(const event of events)if(event.id===required[i]&&++i===required.length)return true;
  return false;
}
function describe(board,events,id,full) {
  const prior=events.findLast(e=>e.base)?.base, b=board.state;
  const delta=!full&&prior?.key===board.key&&b.round>=prior.state.round&&witnessed(prior.required,events);
  const out=[];
  let heading='';
  if(delta){
    const a=prior.state;
    const phase=a.phase!==b.phase;
    if(a.round!==b.round)heading='第'+b.round+'回合 '+b.phase;
    else if(phase)heading=b.phase;
    actors(a.actors,b.actors,out);
    if(a.setup!==b.setup)out.push(b.setup||'布置窗口已变化，按当前目标和可打性重新判断');
    if(a.orbs!==b.orbs)out.push(b.orbs||'球：当前无读数');
    if(b.resources)resources(a.resources,b.resources,out);
    if(b.hand){
      // Only elide a previously delivered, byte-identical explanation. Keep
      // dynamic card text, duplicate positions, target and availability.
      const known=new Set();
      const key=c=>JSON.stringify([c.name,c.type,c.target,c.detail]);
      if(board.scoped)for(const e of events)if(e.base?.key===board.key && witnessed(e.base.required,events))
        for(const c of e.base.state.hand?.cards||[])known.add(key(c));
      const compact=c=>known.has(key(c))?{...c,line:c.line.slice(0,-c.detail.length-1)}:c;
      hand(a.hand,{...b.hand,cards:b.hand.cards.map(compact)},out);
    }
    if(a.offers!==b.offers&&b.offers)out.push(b.offers);
    if(a.menu!==b.menu)out.push(b.menu||'上一页选择已收起');
    else if(b.selection)out.push(b.selection); // a reread must still identify the selected copies
    const gold=change('金币',a.items.gold,b.items.gold);
    if(gold)out.push(gold);
    for(const [k,title] of [['relics','遗物'],['potions','药水']]){
      const now=b.items[k];
      const prev=k==='relics'?a.items[k].map((v,i)=>
        !board.decisionBrief&&quietCounter(v,now[i])?now[i]:v):a.items[k];
      const diff=inventory(prev,now);
      if(diff)out.push(title+'：'+diff);
    }
  }else{
    heading=board.head;
    // On room changes re-anchor combat, not the entire unchanged backpack.
    // Keep a direct witness to the last full inventory, not a chain of rooms.
    const samePack=!full&&(!board.decisionBrief||prior?.state.items.relics.every((x,i)=>x.text===b.items.relics[i]?.text))&&b.items.relics.length&&prior?.run===board.run&&prior.inventoryId&&
      events.some(e=>e.id===prior.inventoryId)&&
      b.items.relics.length===prior.state.items.relics.length&&
      b.items.relics.every((x,i)=>prior.state.items.relics[i].name===x.name);
    for(const [key,line] of board.section){
      if(key!=='items'||!samePack)out.push(line);
      else out.push('金币 '+b.items.gold+'｜药水 '+(b.items.potions.map(x=>x.text).join('、')||'无')+'｜遗物同前，计数见 full');
    }
    if(samePack)return {base:{key:board.key,run:board.run,state:b,required:[prior.inventoryId,id],inventoryId:prior.inventoryId},heading,lines:out,delta};
  }
  const required=!delta?[id]:heading||out.length?[...prior.required,id]:prior.required;
  const inventoryId=!delta?id:prior.state.items.relics.length===b.items.relics.length&&
    b.items.relics.every((x,i)=>prior.state.items.relics[i].name===x.name)?prior.inventoryId:null;
  return {base:{key:board.key,run:board.run,state:b,required,inventoryId},heading,lines:out,delta};
}
// Only sanitized projection fields become wire keys or values. The public
// hand order is independent of the immutable ids used to compare copies.
function decisionState(board){
  const s=board.state,h=s.hand;
  const byId={},actors={},intent={};
  for(const c of h.cards)byId[c.instance]={
    name:c.name,cost:c.energy,star:c.star,type:c.type,target:c.target,
    playable:c.playable,shot:c.shot,text:c.detail
  };
  for(const x of s.actors.values()){
    actors[x.id]={name:x.name,hp:x.hp,max:x.max,block:x.block,powers:x.powers.map(p=>p.text)};
    if(x.id.startsWith('敌')){
      Object.assign(actors[x.id],{pos:x.position,targetable:x.targetable});
      intent[x.id]=x.intent;
    }
  }
  const q=s.orbQueue;
  const orbs=q?.slots?{...q,slots:Object.fromEntries(q.slots.map((o,i)=>[i+1,o]))}:q;
  return {act:board.act,floor:board.floor,seat:board.seat,round:s.round,phase:s.phase,ready:s.ready,
    setup:s.setup||'',...s.resources,actors,intent,hand:{order:h.cards.map(c=>c.instance),byId},orbs,
    gold:s.items.gold,relics:s.items.relics.map(x=>x.text),potions:s.items.potions.map(x=>x.text),
    controls:require('./decisions').potionMenu((s.menu||'').split('\n').slice(1))};
}
// Diff fixed projections, never raw incoming objects. Arrays replace as a
// unit; null removes a key or means its old value is no longer known.
function patch(a,b){
  if(a===b)return;
  if(Array.isArray(b))return JSON.stringify(a)===JSON.stringify(b)?undefined:b;
  if(!a||!b||typeof a!=='object'||typeof b!=='object')return b??null;
  const out={};
  for(const k of new Set([...Object.keys(a),...Object.keys(b)])){
    const v=patch(a[k],b[k]);
    if(v!==undefined)out[k]=v;
  }
  if(Object.keys(out).length)return out;
}
function structured(board,events,id){
  const s=board.state;
  if(!s.hand?.identified||s.hand.partial||!Number.isSafeInteger(board.request))return;
  const prior=events.findLast(e=>e.base)?.base;
  const body=decisionState(board);
  const delta=!!(prior?.body&&prior.key===board.key&&s.round>=prior.state.round&&
    witnessed(prior.required,events)&&prior.required.length<128);
  const data=delta?patch(prior.body,body):body;
  const required=!delta?[id]:data?[...prior.required,id]:prior.required;
  const rev=data?board.request:prior.rev;
  const base={key:board.key,run:board.run,state:s,body,rev,required};
  const packet={base:delta?prior.rev:null,rev,set:data||{}};
  return {base,delta,structured:true,heading:'',lines:['Δ'+JSON.stringify(packet).replace(/\u2028|\u2029/g,' ')]};
}
module.exports={describe,structured};
