'use strict';
// A plan is a list of the player's own explicit choices on one observation.
// A frame nonce is consumed even on refusal. Never re-issue a failed action.
const {project}=require('./zhiwei-spire-view');
const {setTimeout:pause}=require('node:timers/promises');
const {isDeepStrictEqual:eq}=require('node:util');
const frame={type:'string',pattern:'^[0-9a-f]{8}$'};
const uint=max=>({type:'integer',minimum:1,maximum:max});
const definitions=[
  {name:'spire_sequence',description:'同一回合已决定的 1–8 张可一次报完。按原手牌号 card 顺序填，不重复；单敌填 enemy，指定玩家填 player。逐张核对，不选牌、不替换；核对星费、已知回星和计数遗物，普通推进可继续，测试台仅在能核对原牌时跨抽牌续串，抽牌后不代结束；费用改变、目标失效即停；无关的队友变化不打断，核见自动出牌或后续决策条件改变则停。全串正常后，endTurn:true 才结束；再加 wait:true 就等下次决定（可等候时放在本批最后，想说的话写在调用前）。有新局面码直接接着选，勿照旧重发。',
    input_schema:{type:'object',properties:{frame,cards:{type:'array',minItems:1,maxItems:8,items:{type:'object',properties:{card:uint(32),enemy:uint(999999),player:uint(4)},required:['card'],additionalProperties:false}},endTurn:{type:'boolean'},wait:{type:'boolean'}},required:['frame','cards'],additionalProperties:false}},
  {name:'spire_wait',description:'本机已结束或等敌方时，你可自己登记，放本批最后。白天默认可等；暂停和自定禁醒不等，23:30–07:30 仅本机玩家明确允许本局跨夜才等。等待本局下一次需要你决定的局面，最多三分钟；本机回合尚未结束不会替你结束。等候期间不请求模型；你可先说话，也可只调本工具。不重复操作，局面不明不要用等候代替核对。',input_schema:{type:'object',properties:{},additionalProperties:false}}
];
const pos=(x,max)=>Number.isInteger(x)&&x>0&&x<=max;
const plain=x=>x!==null&&typeof x==='object'&&!Array.isArray(x);
const only=(x,keys)=>plain(x)&&Object.keys(x).every(k=>keys.includes(k));
const nonce=t=>typeof t==='string'&&/^[0-9a-f]{32}$/.test(t);
const sameSeat=(a,b)=>a.run===b.run&&a.locale===b.locale&&a.seat===b.seat&&a.party.length===b.party.length&&a.party.every((p,i)=>p.name===b.party[i].name);
const snapshot=b=>JSON.stringify({...b,fight:b.fight&&{...b.fight,ticket:null},menu:b.menu&&{...b.menu,ticket:null}});
const okMode=b=>b?.together===1&&b.status==='ok'&&(!b.fight||b.fight.direct===true&&b.fight.proposals===false);
function inspect(b){
  if(!okMode(b))throw Error('mode');
  const v=project(b,true);
  if(b.menu?.ticket&&b.fight?.ticket&&b.menu.ticket!==b.fight.ticket)throw Error('tickets');
  return v;
}
function available(f){
  return f?.ready===true && !f.ended && f.phase==='Play' && f.side==='Player' && f.partial===false;
}
function waiting(f){
  return f?.phase==='Wait'&&f.ready===false&&(f.side==='Enemy'||f.side==='Player'&&f.ended===true);
}
// One legality check for a single play, a play + end, and every step of a
// sequence. HP visibility and targetability are independent in the game.
// The mod still checks the actual actors and CanPlayTargeting on submission.
function cardIssue(b,c,step){
  if(!c)return '牌已不在手中';
  if(c.playable!==true)return c.playable===false?'这张牌当前不可打出':'无法核实这张牌能否打出';
  if(!c.name||!c.cost||c.star==='')return '牌名或费用不完整';
  if(c.target==='AnyEnemy'){
    if(!step.enemy||step.player)return '需单独指定敌号 enemy';
    const e=b.fight.enemies.find(x=>x.id===step.enemy);
    if(!e)return '敌'+step.enemy+'不在当前敌人列表';
    if(!e.name||!e.targetable||e.stats.hp!==null&&!(e.stats.hp>0))return '敌'+step.enemy+'当前不可指向';
  }else if(c.target==='AnyAlly'||c.target==='AnyPlayer'){
    if(!step.player||step.enemy)return '需单独指定座位号 player';
    if(!(b.party[step.player-1]?.stats.hp>0))return '无法核实该座位的存活玩家';
  }else if(!['Self','None','AllEnemies','AllAllies','RandomEnemy'].includes(c.target))return '此类目标暂不支持';
  else if(step.enemy||step.player)return '这张牌不能指定目标';
}
function phaseIssue(f){
  if(!f)return '并非战斗画面';
  if(f.ended)return '本机已结束回合';
  if(f.partial!==false)return '手牌显示不全';
  if(!available(f))return '当前不是本机可操作的出牌阶段';
  if(!nonce(f.ticket))return '没有可核对的出牌凭证';
}
function locate(b,step){
  const why=phaseIssue(b.fight);
  if(why)return {why};
  // An untracked single can only use its original slot, never a new frame.
  const {hand,ticket}=b.fight;
  const index=step.instance==null?step.card-1:hand.findIndex(c=>c.instance===step.instance);
  const issue=cardIssue(b,hand[index],step);
  if(issue)return {why:issue};
  if(step.shotArrows>0 && !(hand[index].shotArrows>0))
    return {why:'原有可用箭矢已耗尽或读数缺失，请重新决定'};
  return {packet:{token:ticket,card:index+1,enemy:step.enemy,player:step.player}};
}
function stepName(i,choice){
  return '第'+(i+1)+'张'+(pos(choice?.card,32)?'（原手牌'+choice.card+'）':'');
}
function checkPlan(b,a){
  if(!only(a,['frame','cards','endTurn','wait']))return {why:'含未支持的参数'};
  if(!Array.isArray(a.cards)||!pos(a.cards.length,8))return {why:'cards 需为 1–8 项'};
  if(['endTurn','wait'].some(k=>k in a&&typeof a[k]!=='boolean'))return {why:'endTurn 和 wait 只接受布尔值'};
  if(a.wait&&!a.endTurn)return {why:'等候需明确 endTurn:true'};
  const issue=phaseIssue(b?.fight);
  if(issue)return {why:issue};
  const used=new Set(),plan=[],hand=b.fight.hand;
  for(const [i,choice] of a.cards.entries()){
    const invalid=why=>({why:stepName(i,choice)+'：'+why});
    if(!only(choice,['card','enemy','player']))return invalid('只接受 card 和需要的目标');
    if(!pos(choice.card,Math.min(32,hand.length)))return invalid('原手牌号不存在');
    if('enemy' in choice&&!pos(choice.enemy,999999))return invalid('敌号 enemy 无效');
    if('player' in choice&&!pos(choice.player,b.party.length))return invalid('座位号 player 无效');
    if(used.has(choice.card))return invalid('原手牌号重复');
    const c=hand[choice.card-1],why=cardIssue(b,c,choice);
    if(why)return invalid(why);
    // Only named cards are rebound across hands. Missing IDs on unrelated
    // cards do not block a play; all remaining faces are still compared.
    if(a.cards.length>1&&!pos(c.instance,2147483647))return invalid('无法跟踪这张牌的实例，不连出');
    used.add(choice.card);plan.push({...choice,instance:c.instance,shotArrows:c.shotArrows});
  }
  return {plan};
}
function prepare(b,a){return checkPlan(b,a).plan;}
// Compare counters by rule, not by a blanket exemption for amount changes.
// 0.5.5 supplies a built-in type tag. Only the legacy reader needs display names.
const legacy=new Map([
  ['精致折扇','OrnamentalFan'],['Ornamental Fan','OrnamentalFan'],['铁棒','IronClub'],
  ['怀表','Pocketwatch'],['Pocketwatch','Pocketwatch'],['双截棍','Nunchaku'],['Nunchaku','Nunchaku'],
  ['开信刀','LetterOpener'],['Letter Opener','LetterOpener']
]);
const kindOf=r=>Object.hasOwn(r,'counter')?r.counter:legacy.get(r.name);
const rules=new Map([
  // qualifying play, rollover, effect at threshold
  ['Pocketwatch',['*',Infinity]],['IronClub',['*',4,'draw']],
  ['Nunchaku',['Attack',10,'energy']],['LetterOpener',['Skill',3,'area']],
  ['OrnamentalFan',['Attack',3,'block']],['Shuriken',['Attack',3,'status']],
  ['Kunai',['Attack',3,'status']],['PenNib',['Attack',10,'damage']],
  ['VelvetChoker',['*',6,'limit']]
]);
// A display delta is not a play authorization. Report resets, trigger steps,
// jumps, or arrivals at the last pip even when ordinary progress is quiet.
function quietCounter(a,b){
  if(!b||a.name!==b.name||kindOf(a)!==kindOf(b)||a.note!==b.note||!Number.isInteger(a.amount)||
     a.amount<0||b.amount!==a.amount+1)return false;
  const limit=rules.get(kindOf(a))?.[1];
  return limit===Infinity?b.amount!==4:b.amount<limit-1;
}
function ticking(r,card){
  const rule=rules.get(kindOf(r));
  return rule&&card&&(rule[0]==='*'||card.type===rule[0])?rule:null;
}
function counters(before,after,card){
  if(before.length!==after.length)return {why:'遗物发生增减'};
  const seen=new Set(),result={energy:0,area:false,block:0};
  for(const [i,r] of before.entries()){
    const next=after[i],kind=kindOf(r),rule=ticking(r,card);
    if(!rule){
      if(!eq(r,next))return {why:'其他遗物或计数变化'};
      continue;
    }
    if(seen.has(kind)||!eq({...r,amount:next.amount},next))return {why:'计数遗物重复或内容变化'};
    seen.add(kind);
    const [,limit,effect]=rule;
    if(!Number.isSafeInteger(r.amount)||r.amount<0||r.amount>=limit)return {why:'遗物计数尚未稳定'};
    const fire=r.amount+1===limit;
    if(fire&&!['energy','area','block'].includes(effect))return {why:'计数遗物触发，重新看局面'};
    if(next.amount!==(fire?0:r.amount+1))return {why:'遗物计数未按预期变化'};
    if(fire&&effect==='energy')result.energy=1;
    if(fire&&effect==='block')result.block=4;
    if(fire&&effect==='area')result.area=true;
  }
  return result;
}
// Fresh manual reads can also land on the last frame before a reset.
// Wait briefly for an observed reset, never predict or synthesize it.
function rolling(b){
  return !!b.fight&&b.relics.some(r=>{
    const rule=rules.get(kindOf(r));
    return rule&&['energy','area','block'].includes(rule[2])&&r.amount===rule[1];
  });
}
function pendingCounters(a,b,old,i){
  return a.relics.some((r,j)=>{
    const rule=ticking(r,old),now=b.relics[j];
    if(!rule||!now||kindOf(now)!==kindOf(r))return false;
    return (now.amount===rule[1] && ['energy','area','block','draw','status','damage'].includes(rule[2]))||
      (now.amount===r.amount&&i<5);
  });
}
const returningStrike=c=>c.type==='Attack'&&/^(明耀打击|Gleaming Strike)\+?$/u.test(c.name);
function starsOK(f,g,c){
  if(f.stars===null||g.stars===null)return f.stars===g.stars&&(c.star==null||c.star==='0');
  const spend=c.star==null?0:c.star==='X'?f.stars:/^\d+$/.test(c.star)?Number(c.star):NaN;
  // Only fixed, visible immediate gains. Do not count future stars or infer
  // resources from an arbitrary difference between observations.
  let gain=0;
  if(returningStrike(c))gain=2;
  else if(c.type==='Skill'&&c.name==='崇拜+')gain=3;
  else if(c.type==='Skill'&&/^收集光辉\+?$/.test(c.name))gain=1;
  return spend<=f.stars&&g.stars===f.stars-spend+gain;
}
// A v0.5.6 command binds the actor instances. Numeric descriptions, hits,
// powers, other seats and displayed counters are observations, not authority.
function intentKey(b){
  const g=b.fight;
  return JSON.stringify([b.run,b.seat,b.floor,b.act,b.screen,g.battle,g.round,g.phase,g.ready,g.ended,
    g.energy,g.stars,g.hand.map(c=>[c.instance,c.name,c.cost,c.star,c.type,c.target,c.playable,c.shotArrows]),
    g.enemies.map(e=>[e.id,e.targetable,e.stats.hp!==0]),b.party.map(p=>p.stats.hp>0),
    combatChoices(b)]);
}
// Potion targets can disappear during a teammate's turn. They are not
// authority for a card. End-turn always resolves against the final menu.
const combatChoices=b=>b.menu?.choices.filter(c=>c.kind!=='discard'&&c.kind!=='use').map(c=>c.kind);
function changed(a,b,step,allowDraw=false,continueSetup=false){
  const f=a.fight,g=b.fight;
  if(!sameSeat(a,b)||a.screen!==b.screen||a.floor!==b.floor||a.act!==b.act||!g||f.battle!==g.battle||g.round!==f.round)return '已换战斗、回合或页面';
  if(!available(g))return '进入等待或选择阶段';
  if(!g.enemies.length&&!continueSetup)return '当前无可见敌人，仍在本机出牌阶段';
  if(!f.enemies.length&&g.enemies.length)return '敌人重新出现，请重新决定';
  if(step.instance==null)return '无法核对该牌实例，不继续或自动结束';
  const old=f.hand.find(c=>c.instance===step.instance), rest=f.hand.filter(c=>c!==old);
  const added=g.hand.filter(c=>!rest.some(r=>r.instance===c.instance));
  const back=added.find(c=>c.instance===step.instance);
  if(back){
    if(!returnedPlay(a,b,step)||b.fight.settlement.isolated!==true||
       !Number.isSafeInteger(f.settlement?.external)||g.settlement.external!==f.settlement.external)
      return '回手牌已结算，来源或同时行动需重新核对';
    if(['name','type','target','cost','star'].some(k=>old[k]!==back[k]))return '回手牌身份、目标类型或费用变化';
  }
  if(added.some(c=>c!==back)&&!(allowDraw&&f.actionScope&&g.actionScope&&added.every(c=>c.instance)))
    return '有新牌或不明牌出现';
  if(f.actionScope===true){
    if(!g.actionScope || !old || g.hand.length!==rest.length+added.length || g.hand.some(c=>!c.instance))
      return '手牌实例或操作范围变化';
    if(rest.some(c=>!c.instance||!g.hand.some(r=>r.instance===c.instance)))return '原手牌实例已消失';
    for(const c of g.hand){
      if(added.includes(c))continue;
      const prev=rest.find(r=>r.instance===c.instance);
      if(!prev||['name','type','target','cost','star'].some(k=>prev[k]!==c[k]))return '手牌身份、目标类型或费用变化';
    }
    if(!eq(combatChoices(a),combatChoices(b)))return '可选操作变化';
    if(step.enemy && !g.enemies.some(e=>e.id===step.enemy && e.targetable && e.stats.hp!==0))return '指定目标已失效';
    if(step.player && !(b.party[step.player-1]?.stats.hp>0))return '指定队友已失效';
    if(g.energy==null || g.energy<0 || g.stars<0)return '资源读数不可核对';
    return null;
  }
  const returned=returningStrike(old)&&g.draw===f.draw+1;
  if(!returned&&f.draw!==g.draw||g.hand.length!==rest.length)return '抽牌堆或手牌数有额外变化';
  const face=({playable,...card})=>card;
  if(!eq(rest.map(face),g.hand.map(face)))return '剩余手牌内容或顺序变化';
  const drop=g.discard-f.discard,exhaust=g.exhaust-f.exhaust;
  const copy=old.type==='Attack'&&/^(愤怒|Anger)\+?$/u.test(old.name)&&drop===2&&exhaust===0;
  const power=old.type==='Power'&&drop===0&&exhaust===0;
  if(returned?drop!==0||exhaust!==0:!copy&&!power&&(![0,1].includes(drop)||![0,1].includes(exhaust)||drop+exhaust!==1))return '牌堆变化无法核对';
  const cost=old.cost==='X'?f.energy:/^\d+$/.test(old.cost)?Number(old.cost):NaN;
  const count=counters(a.relics,b.relics,old);
  if(count.why)return count.why;
  if(cost>f.energy||g.energy!==f.energy-cost+count.energy||f.capacity!==g.capacity||!starsOK(f,g,old))
    return '能量或星数变化不符';
  if(a.gold!==b.gold||a.deckSize!==b.deckSize||!eq(a.potions,b.potions)||
     !eq(a.menu?.info,b.menu?.info)||!eq(a.menu?.choices,b.menu?.choices))return '物品、队友状态或可选操作变化';
  if(count.block&&b.party[a.seat-1].stats.block<a.party[a.seat-1].stats.block+count.block)
    return '折扇触发后未核见对应格挡';
  for(const [i,p] of a.party.entries()){
    const now=b.party[i];
    if(eq(p,now))continue;
    if(p.seat!==a.seat||now.stats.block<p.stats.block||!eq({...p.stats,block:now.stats.block},now.stats))return '玩家生命或其他状态变化';
  }
  if(f.enemies.length!==g.enemies.length)return '敌人数量变化';
  let randomHit=false;
  for(const [i,e] of f.enemies.entries()){
    const now=g.enemies[i];
    if((e.stats.hp===null)!==(now.stats.hp===null)||(e.stats.block===null)!==(now.stats.block===null))return '敌方数值可见性变化';
    if(e.id!==now.id||e.targetable!==now.targetable||e.stats.hp>0&&now.stats.hp<=0)return '敌人变化或目标已失效';
    if(count.area){
      // Letter Opener: require the visible five damage on every living enemy.
      // No guessing through intangible, hidden HP, overkill, etc.
      const {hp,block}=e.stats;
      if(hp==null||block==null||!eq({...e,stats:{...e.stats,hp:hp-Math.max(0,5-block),block:Math.max(0,block-5)}},now))
        return '开信刀触发后伤害或敌人状态变化';
      continue;
    }
    if(eq(e,now))continue;
    if(old.target==='RandomEnemy'){
      if(randomHit)return '随机目标以外还有敌人变化';
      randomHit=true;
    }
    const {hp,block}=now.stats;
    if(!(e.id===step.enemy||old.target==='AllEnemies'||old.target==='RandomEnemy')||hp==null||block==null||hp>e.stats.hp||block>e.stats.block||
       !eq({...e,stats:{...e.stats,hp,block}},now))return '敌人、状态或意图变化';
  }
  return null;
}
// Local-only sampling. A stable image never certifies an action by itself.
// We need the chosen physical card out of hand or a visible screen change.
function discardSeen(before,now,label){
  const names=now.potions.map(p=>p.name);
  return before.potions.length===names.length+1&&before.potions.some((p,i)=>
    p.name&&label?.replace(/^丢弃药水[1-9]\d* /u,'')===p.name&&
    eq(before.potions.filter((_,j)=>j!==i).map(x=>x.name),names));
}
function hasFollowUp(before,now,step){
  // A changed screen is not proof. The mod binds a foreground selector to
  // a *started*, still unfinished local play of this exact instance.
  const f=before.fight,s=f.settlement,p=now.menu?.followUp;
  return !!p && pos(step.instance,2147483647) && Number.isSafeInteger(s?.serial) &&
    pos(p.attempt,2147483647) && Number.isSafeInteger(s.attempt) && p.attempt===s.attempt+1 &&
    Number.isSafeInteger(s?.autoIndex) && s.serial===p.serial && s.autoIndex===p.autoIndex &&
    s.serial>=0 && s.autoIndex>=0 && p.instance===step.instance &&
    p.battle===f.battle && p.round===f.round && now.floor===before.floor && now.act===before.act &&
    ((now.screen==='Overlay'&&!now.fight)||(now.screen===before.screen&&now.fight?.battle===p.battle&&
       now.fight.round===p.round&&now.fight.phase==='Select')) &&
    nonce(now.menu.ticket) && now.menu.ticket!==f.ticket &&
    now.menu.choices.some(x=>['select','confirm','back','skip'].includes(x.kind));
}
async function settle(ctx,before,step,kind,label,index) {
  const result=await track(ctx,before,step,kind,label,index);
  // A visible move after a request is not proof of *who* played it. If
  // the new bridge promised a native event, do not substitute a hand diff.
  if(step&&result.stable&&Number.isSafeInteger(before.fight?.settlement?.autoIndex)){
    const log=playback(before,result.board,step);
    if(!log.active){
      result.stable=false;result.problem='未核实该实例的主动出牌记录';
    }
  }
  ctx.receipt?.(result.followUp?'已进入后续选择':result.stable?'已结算':'结果未知');
  return result;
}
async function track(ctx,before,step,kind,label,index) {
  let prev=null,latest=null,gap=false;
  // Some menus expose the first button well before skip/locked rows. Wait
  // locally for those screens, not on each ordinary card play.
  const slowMenu=['chest','map','event','use'].includes(kind);
  const marker=before.fight?.settlement;
  const proof=step && before.fight.actionScope && pos(step.instance,2147483647) &&
    Number.isSafeInteger(marker?.serial) && marker.serial>=0;
  const limit=ctx.manual?55:18,until=Date.now()+12000;
  for(let i=0;i<limit&&Date.now()<until;i++){
    await ctx.delay(proof&&i===0?16:i<3?90:170);
    if(!ctx.active())return {};
    let b;
    try { b=await ctx.read(); }
    catch(e){if(e?.code!=='timeout'||!ctx.active())throw e;b={v:1,status:'timeout'};}
    if(b?.v===1&&b.status==='oversize')return {problem:'画面超限'};
    if(b?.v===1&&b.status==='timeout'){
      // One read-only recovery, never authorize the rest of a plan across a gap.
      if(gap)return {problem:'连续读数超时'};
      gap=true;prev=null;latest=null;continue;
    }
    if(b?.status==='transition'){prev=null;latest=null;if(step)gap=true;continue;}
    inspect(b);
    if(!sameSeat(before,b)||!ctx.active())return {};
    latest=b;
    if(step && !gap && hasFollowUp(before,b,step)){
      const key='choice:'+require('./decisions').withoutPaint(b);
      if(prev===key)return {board:b,followUp:true};
      prev=key;continue;
    }
    const g=b.fight, sameBattle=g&&g.battle===before.fight?.battle&&g.round===before.fight?.round;
    if(sameBattle&&g.phase==='Play'&&!available(g)){prev=null;continue;}
    if(step&&sameBattle&&g.phase==='Play'&&(step.instance==null?
        g.hand.length>=before.fight.hand.length:g.hand.some(c=>c.instance===step.instance))&&
        (gap||!returnedPlay(before,b,step))){prev=null;continue;}
    if(step&&sameBattle&&g.phase==='Wait'&&!waiting(g)){prev=null;continue;}
    // An animation with player input temporarily disabled is not an end-turn
    // receipt. Neither is another player's ready flag.
    if(kind==='end'&&sameBattle&&!waiting(g)&&g.phase!=='Select'){prev=null;continue;}
    if(kind==='discard'&&!discardSeen(before,b,label)){prev=null;continue;}
    // Gold and the button can settle on different ticks. A vanished button
    // alone is not a receipt. Do not hand off a transient empty overlay.
    if(kind==='gold'&&b.screen==='Overlay'&&(b.gold===before.gold||b.menu?.choices.length===before.menu.choices.length)){prev=null;continue;}
    if(kind==='openCards'&&(b.screen==='Overlay'||b.screen==='Reward'&&
        (!b.offers.length||!b.menu?.choices.some(r=>r.kind==='select')))){prev=null;continue;}
    if(step&&sameBattle&&g.phase==='Play'){
      // A split can briefly hide every enemy. A multi-phase boss can also
      // stay there until an explicit end. Return the board, not an auto-end.
      if(!g.enemies.length&&(i<7||b.menu?.choices.filter(r=>r.kind==='end').length!==1)||
          pendingCounters(before,b,before.fight.hand.find(c=>c.instance===step.instance),i)){
        prev=null;continue;
      }
    }
    if(!g&&b.menu?.choices.length&&b.menu.choices.every(r=>['discard','use'].includes(r.kind))){prev=null;continue;}
    if(kind==='shop'&&!b.menu?.info.some(row=>row.startsWith('商店；'))){prev=null;continue;}
    if(kind&&kind!=='end'&&kind!=='gold'&&kind!=='openCards'&&kind!=='discard'&&
       !require('./decisions').effect(before,b,kind,index)){prev=null;continue;}
    // v0.7.1: the native CardPlayFinished event identifies our physical
    // card. It cannot replace hand, phase, counter, ticket or target checks.
    if(proof&&!gap&&sameBattle&&available(g)&&g.actionScope&&b.screen===before.screen&&
       b.floor===before.floor&&b.act===before.act&&g.settlement?.serial===marker.serial+1&&
       g.settlement.finished===step.instance&&
       (g.hand.length?nonce(g.ticket)&&g.ticket!==before.fight.ticket:nonce(b.menu?.ticket)&&b.menu.ticket!==before.fight.ticket))
      return {board:b,stable:true};
    const key=step&&sameBattle&&g.actionScope&&available(g)?intentKey(b):kind?require('./decisions').withoutPaint(b):snapshot(b);
    if(!step&&key===(kind?require('./decisions').withoutPaint(before):snapshot(before))){prev=null;continue;}
    if(prev===key&&(!slowMenu||i>=5||b.fight&&kind==='map'))
      return gap?{board:b,problem:'读数超时后重新核见同席局面，请重新决定'}:{board:b,stable:true};
    prev=key;
  }
  return gap?{problem:'读数超时'}:{board:latest,stable:false};
}
const drift=new Map(Object.entries({
  phase:'当前不可操作、动画中或页面已换',battle:'本局或战斗已切换',seat:'本机或队伍席位已变化',
  round:'回合或语言已变化',resource:'能量或星数已变化',hand:'手牌实例已变化',cost:'费用已变化',
  effect:'牌面效果、可打性或箭数已变化',self:'本机状态、召唤物或计数已变化',recipient:'目标生命、格挡、状态或意图已变化',
  block:'格挡变化未能核对为本机原牌效果',orbs:'充能球顺序、数值或来源变化',
  target:'原目标已不在场',enemies:'全体目标或意图已变化',option:'操作项、绑定对象或页面已变化',
  selection:'多选进度或页面已变化',board:'当前操作依赖的读数变化',token:'凭证已使用或已被新读数替换'
}));
const refusalMessages=new Map([
  ['expired','局面码已过期'],['stale','局面、席位或操作项已变化'],
  ['blocked','游戏当前不允许该操作或目标'],['invalid','参数、序号或目标不符'],
  ['unsupported','游戏接口不支持此类操作'],['rejected','游戏未接受请求']
]);
// Only a definite non-submission can trigger a replacement observation.
// Neither a lost reply nor an unsettled submission authorizes a retry.
function refused(r,where,suffix=''){
  const why=r?.v===1&&((r.status==='stale'&&drift.get(r.reason))||refusalMessages.get(r.status));
  if(why)return {text:where+'：'+why+'，本项未执行，已停'+suffix+'。',refresh:true};
  if(r?.v===1&&['cancelled','declined'].includes(r.status))return {text:where+'已撤回或取消，已停'+suffix+'。'};
  return {text:where+'结果未确认，已停，不重试'+suffix+'。'};
}
function notSent(why){return {text:'未操作：'+why+'。',refresh:true};}
const faceName=x=>typeof x==='string'&&x.length>0&&x.length<=96&&!/[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]/u.test(x)?x:'牌名未知';
function playback(before,after,step){
  const old=before.fight.settlement;
  const current=before.fight.battle===after.fight?.battle?after.fight.settlement:
    before.fight.battle===after.recap?.battle?after.recap.settlement:null;
  if(!Number.isSafeInteger(old?.autoIndex))return {};
  const active=pos(step.instance,2147483647)&&Number.isSafeInteger(old.serial)&&old.serial>=0&&
    (old.attempt==null||Number.isSafeInteger(old.attempt)&&current?.attempt===old.attempt+1)&&
    current?.serial===old.serial+1&&current.finished===step.instance;
  const start=old.autoIndex,end=current?.autoIndex;
  if(start<0||!Number.isSafeInteger(end)||end<start||!Array.isArray(current.automatic))return {active,problem:'连带记录不全'};
  const rows=current.automatic.filter(r=>r&&r.seq>start);
  if(end-start!==rows.length||rows.length>16||rows.some((r,i)=>r.seq!==start+i+1||r.auto!==true||
     r.seat!==before.seat||!pos(r.instance,2147483647)||r.round!==before.fight.round))return {active,problem:'连带记录不完整或已跨回合'};
  return {active,rows};
}
// A same-instance return is not a draw and not a second authorization.
// Neither a changed slot nor a change to HP or a power proves it was played.
function returnedPlay(a,b,step){
  const f=a.fight,g=b.fight,prior=f?.settlement;
  if(!f?.actionScope||!g?.actionScope||!available(g)||f.battle!==g.battle||f.round!==g.round||
     a.act!==b.act||a.floor!==b.floor||a.screen!==b.screen||!sameSeat(a,b)||
     !nonce(g.ticket)||f.ticket===g.ticket||!Number.isSafeInteger(prior?.attempt)||prior.attempt<0||
     g.settlement?.started===false||!Number.isSafeInteger(g.settlement?.autoIndex)||
     !playback(a,b,step).active)return false;
  return [f,g].every(x=>x.hand.filter(c=>c.instance===step.instance).length===1);
}
function ownBuffs(old,now,proof,feral){
  if(!proof?.isolated || !Array.isArray(proof.buffs) ||
     !Array.isArray(old)||!Array.isArray(now))return false;
  // Match every actual gain. A disappearance, duplicate name, unexplained
  // rewrite or teammate's effect is not a positive receipt.
  const prev=new Map(old.map(p=>[p.name,p])),current=new Set(now.map(p=>p.name));
  const spent=feral&&prev.get(feral)?.amount===1;
  if(prev.size!==old.length||current.size!==now.length||
     old.some(p=>!current.has(p.name)&&!(spent&&p.name===feral)))return false;
  return now.every(p=>{
    const was=prev.get(p.name);
    if(eq(was,p))return true;
    if(spent&&p.name===feral&&p.amount===0)return true;
    const matches=proof.buffs.filter(x=>x?.name===p.name);
    return matches.length===1&&Number.isSafeInteger(matches[0].amount)&&matches[0].amount>0&&
      Number.isSafeInteger(p.amount)&&(!was||Number.isSafeInteger(was.amount))&&
      p.amount-(was?.amount??0)===matches[0].amount;
  });
}
// A targeted skill can also trigger Letter Opener. Do not explain away
// damage by the mere presence of a relic: verify its reset and every target.
function opener(a,b,card,proof){
  if(card?.type!=='Skill'||proof?.isolated!==true||!Number.isSafeInteger(a.fight.settlement?.external)||
     a.fight.settlement.external!==proof.external||!playback(a,b,{instance:card.instance}).active)return false;
  const i=a.relics.findIndex(r=>r.counter==='LetterOpener');
  if(i<0||a.relics[i].amount!==2||b.relics[i]?.counter!=='LetterOpener'||b.relics[i].amount!==0||
     a.fight.enemies.length!==b.fight.enemies.length)return false;
  return a.fight.enemies.every(e=>{
    const now=b.fight.enemies.find(t=>t.id===e.id), {hp,block}=e.stats;
    return Number.isInteger(hp)&&Number.isInteger(block)&&block>=0&&now?.stats.hp>0&&
      eq({...e,stats:{...e.stats,hp:hp-Math.max(0,5-block),block:Math.max(0,block-5)}},now);
  });
}
const queue=o=>o&&[o.capacity,o.unknown,o.slots];
// Re-evaluate the remaining named steps, not another player's unrelated
// shield. A change caused by our own card may also deserve a new decision.
function decisionDrift(a,b,remaining,last){
  if(!a.fight?.actionScope||!b.fight?.actionScope||!remaining.length)return;
  const self=board=>board.party[board.seat-1].stats;
  const proof=b.fight.settlement, prior=a.fight.settlement;
  const outside=Number.isSafeInteger(prior?.external)&&prior.external!==proof?.external;
  const cardBefore=a.fight.hand.find(c=>c.instance===last.instance);
  const feral=cardBefore?.cost==='0'&&cardBefore.type==='Attack'&&returnedPlay(a,b,last)&&
    Number.isSafeInteger(prior.external)&&typeof proof.feral==='string'&&proof.feral;
  if(self(a).hp!==self(b).hp || self(a).max!==self(b).max)return '本机生命或状态变化';
  if(!eq(self(a).powers,self(b).powers) && !(proof?.finished===last.instance &&
     proof.serial===prior?.serial+1 && !outside && ownBuffs(self(a).powers,self(b).powers,proof,feral)))
    return '本机生命或状态变化';
  if(self(b).block<self(a).block)return '本机格挡减少';
  if(self(a).block!==self(b).block&&proof&&Object.hasOwn(proof,'blockGain')&&
     (!Number.isSafeInteger(proof.blockGain)||proof.blockGain!==self(b).block-self(a).block))
    return '格挡增量与本机结算记录不符';
  if(self(a).block!==self(b).block||!eq(queue(a.fight.orbs),queue(b.fight.orbs))){
    if(outside)return '有其他行动且本机格挡或充能球变化，重新判断';
    if(prior?.attempt!=null&&(!Number.isSafeInteger(prior.external)||proof?.isolated!==true))
      return '本机格挡或充能球变化来源未核实，重新判断';
  }
  for(const step of remaining){
    const card=a.fight.hand.find(c=>c.instance===step.instance);
    const live=b.fight.hand.find(c=>c.instance===step.instance);
    if(!card||!live||live.body!==card.body)return '后续牌实例或效果变化';
    if(prior?.attempt!=null && cardIssue(b,live,step))return '后续牌或指定目标不再可用';
    if(step.player&&!eq(a.party[step.player-1].stats,b.party[step.player-1].stats))return '后续队友目标状态变化';
    if(step.enemy||['AllEnemies','RandomEnemy'].includes(card.target)){
      if(outside){
        const affected=x=>x.fight.enemies.filter(e=>!step.enemy||step.enemy===e.id).map(e=>[e.id,e.stats]);
        if(!eq(affected(a),affected(b)))return '其他行动期间后续目标状态变化';
      }
      if(step.enemy&&last.enemy!==step.enemy&&(last.enemy||
         cardBefore?.type==='Skill'&&a.relics.some(r=>r.counter==='LetterOpener'&&r.amount===2))){
        const target=x=>x.fight.enemies.find(e=>e.id===step.enemy)?.stats;
        if(!eq(target(a),target(b))&&!opener(a,b,cardBefore,proof))return '后续另一目标受到伤害或状态变化';
      }
      const aims=x=>x.fight.enemies.filter(e=>!step.enemy||e.id===step.enemy)
        .map(e=>[e.id,e.name,e.targetable,e.stats.powers,e.intents]);
      if(!eq(aims(a),aims(b)))return '后续目标、状态或意图变化';
    }
  }
}
async function sequence(ctx,b,a) {
  const {plan,why}=checkPlan(b,a);
  if(why)return {text:'出牌预检未通过：'+why+'。本次未提交任何牌。',refresh:true};
  if(a.wait&&!ctx.canWait(b))return notSent('当前无法等候，未出牌也未结束回合');
  let energy=b.fight.energy,stars=b.fight.stars;
  for(const step of plan){
    const c=b.fight.hand[step.card-1];
    step.expectedEnergy=energy;step.expectedStars=stars;
    energy-=c.cost==='X'?energy:Number(c.cost);stars-=c.star==='X'?stars:Number(c.star??0);
  }
  let extraDraw=false;
  const facts=[],active=[],auto=[],pending=[];
  const original=plan.map(x=>faceName(b.fight.hand[x.card-1].name)+(x.instance?'#'+x.instance:''));
  const autoIds=new Set();
  let cursor=0,unconfirmed=false,incomplete=false;
  function receipt(note,board){
    const base=[...facts,note].filter(Boolean).join('；')+'。';
    if(plan.length===1&&!auto.length&&!incomplete&&!unconfirmed&&!note.includes('已停')&&!note.includes('未执行'))return base;
    const rest=original.slice(cursor).filter((_,i)=>!autoIds.has(plan[cursor+i].instance));
    const end=board?available(board.fight)&&nonce(board.menu?.ticket)&&board.menu.choices.filter(x=>x.kind==='end').length===1?'可':'不可':'待重读';
    return base+(board?.menu?.followUp?'\n主动已结算：':'\n主动打出：')+(active.join('、')||'未核见')+'｜连带打出：'+(auto.join('、')||'未核见')+(incomplete?'（记录不全）':'')+
      (pending.length?'｜仅提交或未核实：'+pending.join('、'):'')+'｜尚未主动提交：'+(rest.join('、')||'无')+'｜当前结束：'+end;
  }
  const report=(note,board,wait=false)=>({text:receipt(note,board),board,wait});
  const stop=(r,where)=>{
    const result=refused(r,where);
    return {...result,text:receipt(result.text)};
  };
  let issue='尚未提交';
  try{
    const used=new Set();
    for(const [i,step] of plan.entries()){
      const label=stepName(i,step);
      if(!ctx.active())return report('已停，未提交后续项');
      if(i && b.fight.actionScope && b.fight.hand.some(c=>c.instance===step.instance&&
          (c.cost==='X'&&step.expectedEnergy!==b.fight.energy||c.star==='X'&&step.expectedStars!==b.fight.stars)))
        return report(label+'的X费用已变化或无法预测，后续已停',b);
      const {packet,why}=locate(b,step);
      if(why)return report(label+'未提交：'+why+'，后续已停',b);
      if(used.has(packet.token))return report(label+'凭证重复，已停');
      used.add(packet.token);issue=label+'是否提交未确认，已停，不重试';
      cursor=i+1;unconfirmed=true;pending.push(original[i]);
      const result=await ctx.play(packet);
      if(result?.v===1&&refusalMessages.has(result.status)){cursor=i;pending.pop();unconfirmed=false;}
      if(result?.v!==1||result.status!=='submitted')return stop(result,label);
      facts.push('已提交原手牌'+step.card);
      issue=label+'结算未确认，后续未执行，不重试';
      const next=await settle(ctx,b,step);
      if(next.followUp){
        pending.pop();unconfirmed=false;
        facts.push('已开始：'+original[i]+'（尚未结算）');
        return report('等待玩家决策；后续计划已停，未自动选择或结束回合，不重发',next.board);
      }
      if(!next.stable){
        if(next.board){
          const log=playback(b,next.board,step);
          incomplete=!!log.problem;
          for(const x of log.rows||[]){auto.push(faceName(x.name)+'#'+x.instance);autoIds.add(x.instance);}
        }
        return report(issue+(next.problem?'；'+next.problem:''),next.problem?next.board:undefined);
      }
      const observed=playback(b,next.board,step);
      const back=observed.active&&returnedPlay(b,next.board,step);
      if(back){facts.push(original[i]+' 已回手');extraDraw=true;}
      if(observed.active){pending.pop();active.push(original[i]);unconfirmed=false;}
      if(observed.problem)incomplete=true;
      for(const x of observed.rows||[]){auto.push(faceName(x.name)+'#'+x.instance);autoIds.add(x.instance);}
      // An already visible setup window is not a victory. Never cross into
      // or out of it, target a hidden foe, or turn the final step into "end".
      const rest=plan.slice(i+1),f=b.fight,g=next.board.fight;
      const continueSetup=ctx.manual===true && observed.active && f.actionScope && g?.actionScope &&
        !f.enemies.length && !g.enemies.length && g.settlement?.isolated===true && rest.length>0 &&
        [step,...rest].every(x=>['None','Self'].includes(f.hand.find(c=>c.instance===x.instance)?.target));
      const reason=observed.problem||(observed.rows?.length?'核见本机自动出牌，需重新决定':'')||
        changed(b,next.board,step,ctx.manual===true,continueSetup)||decisionDrift(b,next.board,rest,step);
      if(!reason&&next.board.fight.hand.length>b.fight.hand.length-(back?0:1)){
        extraDraw=true;facts.push('另有新牌；只续原计划');
      }
      if(reason){
        if(observed.active&&!observed.problem&&!observed.rows?.length&&!next.board.fight&&i===plan.length-1)
          return {...report('已离开战斗，未自动结束',next.board),waitable:true};
        const remains=plan.slice(i+1).filter(p=>!autoIds.has(p.instance)).length;
        return report(label+'后已停：'+reason+(remains?'；余下 '+remains+' 张未提交':'')+
          (a.endTurn?'；未提交结束回合':'')+(a.wait?'，未登记等候':''),next.board);
      }
      b=next.board;
    }
    if(!a.endTurn)return {...report('未代为结束回合',b),waitable:true};
    if(extraDraw)return report('有新牌或回手牌，未提交结束回合，请重新决定',b);
    const ends=b.menu?.choices.map((r,i)=>r.kind==='end'?i+1:0).filter(Boolean)||[];
    const token=b.menu?.ticket;
    if(!ctx.active())return report('已停止，未结束回合');
    if(a.wait&&!ctx.canWait(b))return report('等候条件已变化，未结束回合',b);
    if(ends.length!==1||!nonce(token)||used.has(token)||b.fight.ticket&&token!==b.fight.ticket)
      return report('未能核实唯一的结束按钮，未结束回合',b);
    issue='结束请求是否提交未确认，不重试';
    const result=await ctx.act({token,option:ends[0]});
    if(result?.v!==1||result.status!=='submitted')return stop(result,'结束回合');
    facts.push('已提交结束回合');issue='结束未确认，不重试';
    const next=await settle(ctx,b,null,'end');
    if(!next.stable)return report(issue+(next.problem?'；'+next.problem:''),next.problem?next.board:undefined);
    return {...report('',next.board,!!a.wait&&waitAfter(b,next.board)),waitable:true};
  }catch{return report(issue);}
}
function waitAfter(old,b){
  return !!old.fight&&waiting(b.fight)&&old.fight.battle===b.fight.battle&&old.fight.round===b.fight.round;
}
async function menu(ctx,b,a,codes){
  if(!only(a,['frame','choice','wait','thenTake']))return notSent('含未支持的选择参数');
  if('wait' in a&&typeof a.wait!=='boolean')return notSent('wait 只接受布尔值');
  const index=codes.indexOf(a.choice);
  if(index<0||!nonce(b.menu?.ticket))return notSent('choice 不在当前可选项内');
  const kind=b.menu.choices[index].kind;
  if(a.wait&&(kind!=='end'||'thenTake' in a||!available(b.fight)||!ctx.canWait(b)))
    return notSent('仅在可等候时给结束回合加 wait');
  if('thenTake' in a){
    if(!codes.includes(a.thenTake)||a.choice===a.thenTake)return notSent('第二项 thenTake 需为当前页另一项有效代号');
    return rewards(ctx,b,a);
  }
  if(!ctx.active())return {text:'已停止，未发出选择。'};
  let note=a.choice+' 是否提交未确认，不重试。';
  try{
    const result=await ctx.act({token:b.menu.ticket,option:index+1});
    if(result?.v!==1||result.status!=='submitted')return refused(result,a.choice);
    const msg='已提交 '+a.choice+'；';
    note=msg+'结算未确认，不重试。';
    const next=await settle(ctx,b,null,kind,b.menu.choices[index].text,index);
    if(next.problem)return {text:note+next.problem+'。',board:next.board};
    if(kind==='select'&&b.menu.grid){
      const picked=next.stable&&require('./decisions').picked(b,next.board,index);
      if(!picked)return {text:msg+'未核实选中该实例；请重读，不重复点选。',refresh:true};
      const g=next.board.menu.grid;
      const confirm=next.board.menu.choices.some(c=>c.kind==='confirm');
      return {text:msg+'已选 '+g.selected.length+'/'+g.max+'：'+g.selected.map(c=>faceName(c.name)+'#'+c.instance).join('、')+
        (g.preview?'；已到确认页，尚未确认。':confirm?'；可确认，尚未确认。':'；选中不等于确认。'),board:next.board};
    }
    if(kind==='confirm'&&b.menu.grid&&next.stable){
      const preview=next.board.menu?.grid?.preview;
      return {text:msg+(preview?'已到预览，仍需确认。':'已核见页面变化；实际升级等结果另核。'),board:next.board,waitable:true};
    }
    if(kind==='rest'&&/^愈合 [1-4]号位$/.test(b.menu.choices[index].text)){
      const seat=Number(/^愈合 ([1-4])号位$/.exec(b.menu.choices[index].text)?.[1]);
      const prev=b.party[seat-1]?.stats.hp, hp=next.stable?next.board.party[seat-1]?.stats.hp:null;
      return {text:msg+(hp!=null&&prev!=null&&hp>prev?seat+'号位生命 '+prev+'→'+hp+'。':'未核见该队友回复，不重试。'),board:next.stable?next.board:undefined};
    }
    if(kind==='relic'&&next.stable&&b.party.length>1&&next.board.menu?.choices.some(r=>r.kind==='relic'))
      return {text:msg+'仍在遗物页，投票不等于已获得。',board:next.board,waitable:true};
    if(kind==='discard')return next.stable
      ?{text:msg+'已核见药水从库存移除。',board:next.board}
      :{text:msg+'未核见对应药水从库存移除，不重试。'};
    return {text:msg+fact(b,next),board:next.stable?next.board:undefined,waitable:next.stable,
      wait:next.stable&&kind==='end'&&a.wait===true&&waitAfter(b,next.board)};
  }catch{return {text:note};}
}
// 0.5.1 exports visible button captions, not durable reward IDs. This is a
// narrow pair of explicit choices, not a script runner. No "take all", no
// inferred second choice, and no looking at the cards behind a reward.
function rewardPair(b,choice,thenTake){
  if(b?.screen!=='Overlay'||b.fight!==null||b.offers?.length!==0||
     !Number.isSafeInteger(b.deckSize)||!nonce(b.menu?.ticket)||
     !b.menu.info.includes('战后奖励（每项分别决定）'))return;
  const {codes,labels}=inspect(b),rows=b.menu.choices;
  const i=codes.indexOf(choice),j=codes.indexOf(thenTake);
  if(i<0||j<0||i===j||rows[i].kind!=='take'||rows[j].kind!=='take')return;
  const zh=b.locale==='zhs';
  if(!zh&&b.locale!=='eng')return;
  const amount=(zh?/^([1-9]\d{0,5})金币(?:（偷回）)?$/u:/^([1-9]\d{0,5}) Gold(?: \(stolen back\))?$/u).exec(labels[i]);
  const card=zh?'将一张牌添加到你的牌组。':'Add a card to your deck.';
  if(!amount||labels[j]!==card||[i,j].some(k=>labels.filter(t=>t===labels[k]).length!==1))return;
  return {i,j,gold:Number(amount[1])};
}
async function rewards(ctx,b,a){
  const pair=rewardPair(b,a.choice,a.thenTake);
  if(!pair)return notSent('第一项应为唯一可核的金币，第二项为同页普通选牌入口');
  if(!ctx.active())return {text:'已停止，未领取奖励。'};
  const {i,j,gold}=pair,token=b.menu.ticket;
  let note='金币请求结果未确认，未开选牌。';
  try{
    const first=await ctx.act({token,option:i+1});
    if(first?.v!==1||first.status!=='submitted')return refused(first,'第一项金币','；未开选牌');
    note='已提交金币；未核实结算，未开选牌。';
    const next=await settle(ctx,b,null,'gold'),now=next.board;
    if(next.problem)return {text:note+next.problem+'。',board:next.board};
    if(!next.stable||!ctx.active())return {text:note};
    const fresh=now.menu?.ticket,remaining=b.menu.choices.filter((_,k)=>k!==i);
    // Full comparison, including seat, visible items, other rows in order
    // and their tips. Only one exact removal and one exact credit are allowed.
    const expected={...b,gold:b.gold+gold,menu:{...b.menu,ticket:fresh,choices:remaining}};
    const normalized={...now,party:now.party.map((p,k)=>p.seat!==b.seat&&p.stats.hp>0&&b.party[k].stats.hp>0?
      {...p,stats:{...p.stats,hp:b.party[k].stats.hp}}:p)};
    if(!nonce(fresh)||token===fresh||!eq(expected,normalized))
      return {text:'已提交金币；局面变化与预期不符，未开选牌。',board:now};
    const at=j-(i<j?1:0);
    const credit='金币 '+b.gold+'→'+now.gold+'；';
    note=credit+'选牌入口提交与否未确认。';
    const second=await ctx.act({token:fresh,option:at+1});
    if(second?.v!==1||second.status!=='submitted')return refused(second,credit+'第二项选牌入口');
    note=credit+'已提交打开选牌，未核见选牌页。';
    const final=await settle(ctx,now,null,'openCards');
    if(final.problem)return {text:note+final.problem+'。',board:final.board};
    if(final.stable&&final.board.screen==='Reward'&&final.board.floor===b.floor&&final.board.act===b.act&&
       ![token,fresh].includes(final.board.menu.ticket))
      return {text:credit+'已打开选牌，尚未选牌。',board:final.board};
  }catch{ /* A lost reply cannot be retried. */ }
  return {text:note+'不重试。'};
}

function fact(old,next){
  if(!next.stable)return '未见可核实的结算，不要重复操作。';
  if(old.screen!=='Reward')return '已核见画面变化。';
  const b=next.board;
  if(b.screen==='Reward')return '仍在选牌页，未确认入组。';
  const change=Number.isSafeInteger(old.deckSize)&&Number.isSafeInteger(b.deckSize)?'；牌组 '+old.deckSize+'→'+b.deckSize:'';
  return '已离开选牌页'+change+'。';
}
module.exports={rolling,quietCounter,definitions,prepare,changed,sequence,menu,rewards,settle,inspect,available,waiting,waitAfter,snapshot,sameSeat,fact,pause,intentKey};
