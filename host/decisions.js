'use strict';
const {sphereState,sphereNumber}=require('./zhiwei-spire-view');
// All keys here describe a visible decision, never a capability to send a command.
const choices=b=>b?.menu?.choices||[];
const withoutPaint=b=>JSON.stringify([b.run,b.seat,b.act,b.floor,b.screen,b.fight?.battle,
  b.fight?.round,b.fight?.phase,b.fight?.ended,b.fight?.energy,b.fight?.stars,b.fight?.orbs,
  b.fight?.hand,b.fight?.enemies,b.offers,b.gold,b.deckSize,b.menu?.info,choices(b),
  b.potions?.map(p=>p.name),b.relics?.map(r=>r.name)]);
function localVote(b){
  const prefix=b.seat+'号位已投 ';
  return b.menu?.info?.find(x=>x.startsWith(prefix)) ||
    choices(b).find(x=>x.kind==='relic'&&/〔已投：([^〕]+)〕/u.exec(x.text)?.[1].split('、').includes(b.seat+'号位'))?.text.split('〔已投：')[0];
}
function decision(b){
  if(b?.status!=='ok')return '';
  const f=b.fight, rows=choices(b);
  if(b.menu?.info.some(x=>/不支持|人工查看|未能核实|无法核对|手动操作/u.test(x)))return '需要人工核对';
  if(f){
    if(f.phase==='Select')return rows.length?'选择':'';
    if(f.phase==='Wait'||f.ended||f.side==='Enemy')return '';
    if(!f.ready||f.partial||f.phase!=='Play')return '';
    return f.hand.some(c=>c.playable)||rows.length?'出牌':'';
  }
  if(!rows.length)return '';
  const options=rows.filter(c=>!['discard','use'].includes(c.kind));
  if(!options.length)return '';
  if(options.every(x=>['map','relic'].includes(x.kind))&&localVote(b))return '';
  return '选择';
}
const page=b=>JSON.stringify([b.act,b.floor,b.screen,b.fight?.battle,b.fight?.round,b.fight?.phase]);
const inventory=b=>JSON.stringify([b.gold,b.deckSize,b.potions,b.relics?.map(x=>x.name)]);
const destinations=b=>JSON.stringify(choices(b).filter(c=>!['use','discard'].includes(c.kind)).map(c=>[c.kind,c.rewardId,c.text]));
// A stable unrelated read (including HP, a teammate's vote or a new ticket)
// does not confirm our click. The verdict refers to the UI, not item ownership.
function effect(a,b,kind,index){
  const puzzle=kind==='event' && sphereState(a);
  if(puzzle?.left){
    const next=sphereState(b),text=choices(a)[index]?.text;
    if(!next || !text)return false;
    if(sphereNumber(text)){
      if(next.left!==puzzle.left-1)return false;
      if(!next.left)return choices(b).some(c=>c.kind==='proceed');
      return next.mode===puzzle.mode && choices(b).some(c=>sphereNumber(c.text)) &&
        !choices(b).some(c=>c.text===text);
    }
    return next.left===puzzle.left && next.mode!==puzzle.mode && text==='切换占卜：'+next.mode;
  }
  if(page(a)!==page(b))return true;
  if(kind==='map'||kind==='relic')return !!localVote(b)&&localVote(a)!==localVote(b)||
    kind==='relic'&&JSON.stringify(a.relics.map(x=>x.name))!==JSON.stringify(b.relics.map(x=>x.name));
  const item=choices(a)[index];
  if(kind==='take'&&item?.rewardId!=null)
    return !choices(b).some(x=>x.rewardId===item.rewardId)&&inventory(a)!==inventory(b);
  if(kind==='use')return JSON.stringify(a.potions)!==JSON.stringify(b.potions);
  if(kind==='proceed'||kind==='skip')return false; // button loss alone is not a transition
  if(kind==='buy'||kind==='remove'||kind==='take')return inventory(a)!==inventory(b);
  if(kind==='rest'&&/^愈合 [1-4]号位$/.test(item?.text)){
    const i=Number(item.text[3])-1;
    return b.party[i]?.stats.hp>a.party[i]?.stats.hp;
  }
  if(kind==='event'||kind==='select'||kind==='confirm'||kind==='alternative'||kind==='back'||kind==='rest'||kind==='chest'||kind==='shop')
    return destinations(a)!==destinations(b)||inventory(a)!==inventory(b)||JSON.stringify(a.offers)!==JSON.stringify(b.offers);
  return false;
}
function orbText(o){
  if(o==null)return '';
  if(o.unknown||!Number.isInteger(o.capacity)||o.capacity<1||o.capacity>64||!Array.isArray(o.slots)||
     o.slots.length>o.capacity||o.slots.some(x=>typeof x?.name!=='string'||!x.name||x.name.length>96||
     /[\p{Cc}\p{Cf}]/u.test(x.name)||!Number.isFinite(x.passive)||!Number.isFinite(x.evoke)))return '球：未核实';
  const n=o.slots.length;
  return '球 '+n+'/'+o.capacity+'（被动/激发）：'+o.slots.map((x,i)=>(i+1)+x.name+x.passive+'/'+x.evoke).join(' ') +
    (n?'｜下次激发1':'')+(n===o.capacity?'，再生成挤出1':'｜空'+(o.capacity-n))+
    (n?'｜最右'+(Number.isInteger(o.right)&&o.right>=1&&o.right<=n?o.right:'未核实'):'');
}
function potionMenu(lines){
  const out=[],groups=new Map();
  for(const line of lines){
    const m=/^((?:discard|use)\d+) · (丢弃|使用)(药水\d+ .+?)(?: → (.+))?$/u.exec(line);
    if(!m){out.push(line);continue;}
    const [,code,verb,name,dest]=m;
    if(!groups.has(name))groups.set(name,[]);
    const target=dest?.replace(/^([1-4])号位$/,'P$1');
    groups.get(name).push((verb==='丢弃'?'丢':target||'用')+':'+code);
  }
  for(const [name,actions] of groups)out.push(name+' → '+actions.join('/'));
  return out;
}
function compact(board,events){
  const b=board.state,r=b.resources;
  if(!r||!b.hand)return null;
  const previous=events.findLast(x=>x.base?.run===board.run)?.base;
  const prior=previous?.state;
  const out=[];
  for(const x of b.actors.values()){
    const id=x.id.replace(/^(自己|队友)(\d)$/,'P$2');
    out.push(id+' '+x.name+(x.position?'('+x.position+')':'')+(x.targetable===false?'〔不可指向〕':'')+
      ' '+(x.hp==null?'HP?':x.hp<=0?'倒地':x.hp+'/'+x.max)+' B'+(x.block??'?')+
      (x.powers.length?' '+x.powers.map(p=>p.text).join(' '):'')+(x.intent?' → '+x.intent:''));
  }
  if(b.orbs)out.push(b.orbs);
  else if(prior?.orbs)out.push('球：当前无读数');
  const known=new Set(),details=[];
  const key=c=>JSON.stringify([c.name,c.type,c.target,c.detail]);
  const template=c=>JSON.stringify([c.name,c.type,c.target,c.detail.replace(/\d+(?:\.\d+)?/gu,'#')]);
  const seenNumbers=new Set();
  for(const e of events)if(e.base?.run===board.run)for(const c of e.base.state.hand?.cards||[]){
    known.add(key(c));if(board.mini)seenNumbers.add(template(c));
  }
  out.push('手'+(b.hand.partial?'〔不全〕':'')+'：'+(b.hand.cards.map(c=>{
    // Only elide prose that was delivered in this run. Preserve all
    // numbers, in text order; a changed condition still gets a full line.
    const numeric=board.mini&&seenNumbers.has(template(c))?c.detail.match(/[+-]?\d+(?:\.\d+)?%?/gu):null;
    if(!known.has(key(c))&&!numeric){details.push(c.line);known.add(key(c));}
    return c.slot+c.name+'('+c.energy+(c.star?'费/'+c.star+'星':'')+')'+(c.playable?'':c.playable===false?'×':'?')+
      (c.shot||'')+(numeric?'['+numeric.join('/')+']':'');
  }).join(' ')||'空'),...details);
  if(!board.mini||!prior||prior.items.gold!==b.items.gold||JSON.stringify(prior.items.potions)!==JSON.stringify(b.items.potions))
    out.push('药：'+(b.items.potions.map(x=>x.text).join(' ')||'无')+'｜金'+b.items.gold);
  if(b.menu)out.push(...potionMenu(b.menu.split('\n').slice(1)));
  if(!prior||prior.items.relics.length!==b.items.relics.length)out.push('遗物：'+(b.items.relics.map(x=>x.text).join(' ')||'无'));
  else {
    const delta=b.items.relics.filter((x,i)=>x.text!==prior.items.relics[i].text);
    if(delta.length)out.push('遗物变化：'+delta.map(x=>x.text).join(' '));
  }
  return {heading:(board.mini?'极简〔数值按牌面顺序〕 ':'')+'A'+board.act+' F'+board.floor+' T'+b.round+'｜P'+board.seat+' '+b.phase+' E'+r.energy+'/'+r.capacity+
    (r.stars==null?'':' 星'+r.stars)+' 抽'+r.draw+' 弃'+r.discard+' 耗'+r.exhaust,lines:out};
}
function recap(frame){
  const r=frame?.recap;
  if(!r||frame.fight||typeof r.battle!=='string'||!/^[a-f0-9]{32}$/u.test(r.battle)||
     typeof r.partial!=='boolean'||!Array.isArray(r.rows)||r.rows.length!==frame.party?.length)return;
  const fields=['damage','blockGiven','absorbed','hpUp','buffs','debuffs','knockdowns'];
  const lines=['〔战后复盘·'+(r.partial?'部分记录':'本机观察')+'〕席位｜对敌扣血｜牌授格挡｜挡伤｜回血↑｜增益/减益次｜其中击倒'];
  for(const [i,p] of r.rows.entries()){
    if(p?.seat!==i+1||!fields.every(k=>Number.isSafeInteger(p[k])&&p[k]>=0)||p.knockdowns>p.debuffs)return;
    lines.push('P'+p.seat+'｜'+[p.damage,p.blockGiven,p.absorbed,p.hpUp,p.buffs+'/'+p.debuffs,p.knockdowns].join('｜'));
  }
  if(Array.isArray(r.links))for(const link of r.links.slice(0,24)){
    const {from,to,factor,hits,hp}=link??{};
    if(![from,to,factor,hits,hp].every(x=>Number.isSafeInteger(x)&&x>0)||
       from===to||factor<2||from>r.rows.length||to>r.rows.length||hp>r.rows[to-1].damage)continue;
    lines.push('P'+from+' 击倒×'+factor+' → P'+to+' 在效果下命中'+hits+'次，扣血'+hp+'（已计入输出）');
  }
  lines.push('扣血不计溢出；回血↑按受方生命回升。协助增伤无法单独核算，不作零。');
  return {id:r.battle,text:lines.join('\n')};
}
module.exports={decision,orbText,compact,potionMenu,withoutPaint,localVote,effect,recap};
