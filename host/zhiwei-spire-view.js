'use strict';
// Only project fields on this list. Never stringify arbitrary game objects.
const {createHash} = require('node:crypto');
const stamp = value => createHash('sha256').update(value).digest('base64url');
const rooms = {Map:'地图', Monster:'普通战斗', Elite:'精英战斗', Boss:'首领战斗', Treasure:'宝箱',
  RestSite:'营地', Shop:'商店', Event:'事件', Reward:'选牌奖励', Overlay:'覆盖页面', Unassigned:'房间'};
const types = {Attack:'攻击', Skill:'技能', Power:'能力', Status:'状态', Curse:'诅咒', Quest:'任务', None:'—'};
const targets = {None:'',Self:'自己',AnyEnemy:'单个敌人',AllEnemies:'所有敌人',RandomEnemy:'随机敌人',
  AnyPlayer:'一名玩家',AnyAlly:'一名友方',AllAllies:'全体友方',TargetedNoCreature:'非生物目标',Osty:'奥斯提'};
const sides = {Enemy:'敌方', Player:'我方', None:'过渡'};
const phases = {Play:'本机出牌阶段',Select:'正在选牌',Wait:'等待'};
const check = ok => { if (!ok) throw Error('invalid frame'); };
function list(value, cap) { check(Array.isArray(value) && value.length <= cap); return value; }
function n(v, lo=-999999, hi=999999) { check(Number.isSafeInteger(v) && v >= lo && v <= hi); return v; }
function label(map, key) { check(typeof key==='string' && Object.hasOwn(map,key)); return map[key]; }
function clean(value, max=512) {
  check(typeof value === 'string' && value.length <= 8192);
  // EnergyIconsFormatter emits one inline sprite per pip, in the hero's color.
  function pips(unit){
    return (match,prefix,icons)=>{
      const count=icons.match(/\[img\]/giu).length;
      return count===1&&prefix?prefix.trimEnd()+' 点'+unit:(prefix||'')+' '+count+' 点'+unit;
    };
  }
  const s = value.replace(/(\d+[ \t]*)?((?:\[img\]res:\/\/images\/packed\/sprite_fonts\/[a-z0-9_-]+_energy_icon\.png\[\/img\])+)/giu,pips('能量'))
    .replace(/(\d+[ \t]*)?((?:\[img\]res:\/\/images\/packed\/sprite_fonts\/star_icon\.png\[\/img\])+)/giu,pips('星'))
    .replace(/\[img[^\]]*\][^\[]*\/(?:[a-z0-9_-]+_)?energy(?:_icon)?\.png\[\/img\]/giu,'〔能量〕')
    .replace(/\[img[^\]]*\][^\[]*\/star_icon\.png\[\/img\]/giu,'〔星〕')
    .replace(/\{ApplierName\}/giu,'施加者')
    .replace(/\{(?:Energy|EnergyIcon)\}/giu,'〔能量〕')
    .replace(/\{(?:Star|StarIcon)\}/giu,'〔星〕')
    .replace(/\[img[^\]]*\][^\[]*\[\/img\]/giu, '〔图标〕')
    .replace(/\[energy(?::[^\]]+)?\]/giu,'能量').replace(/\[star\]/giu,'星')
    .replace(/\[\/?(?:[a-z][\w-]*)(?:[ =:][^\]]*)?\]/giu, '')
    .replace(/[\p{Cc}\p{Cf}\s]+/gu, ' ').trim();
  if (s.length <= max) return s;
  return s.slice(0,max).replace(/[\uD800-\uDBFF]$/,'') + '…〔截短〕';
}
function cost(v) {
  check(typeof v === 'string' && /^(?:X|-?\d{1,6})?$/.test(v));
  return v || '?';
}
function checkSeat(frame) {
  check(frame?.v===1 && frame.status==='ok' && typeof frame.run==='string' && /^[0-9a-f]{32}$/.test(frame.run));
  check(typeof frame.locale==='string' && /^[a-zA-Z0-9_-]{1,24}$/.test(frame.locale));
  const players=list(frame.party,4);
  n(frame.seat,1,players.length);
  players.forEach((p,i) => check(p.seat===i+1));
}

// Definitions are keyed by the rule, not by its holder or its remaining stacks.
// 'body' here is the generic localized hover; per-instance text is inspection only.
const kinds=new Set(['end','map','take','select','skip','proceed','confirm','back','alternative',
  'buy','remove','shop','rest','event','relic','chest','discard','use']);
// Cell numbers refer to stable coordinates, not to the shrinking list of
// remaining buttons. The wire still gets the index in the current ticket.
function sphereState(frame){
  if(frame?.screen!=='Overlay')return;
  const title=frame.menu?.info?.[0];
  if(title==='水晶球｜占卜结束')return {left:0,mode:''};
  const match=/^水晶球｜余([1-9]\d*)次｜当前：(大|小|待选择)占卜$/u.exec(title);
  if(match)return {left:Number(match[1]),mode:match[2]};
}
function sphereNumber(text){
  const match=/^占卜格 行([1-9]|1[01])列([1-9]|1[01])$/u.exec(text);
  return match?(Number(match[1])-1)*11+Number(match[2]):0;
}
function project(frame,player=false) {
  checkSeat(frame);
  const run = frame.run + ':' + frame.locale + ':' + frame.seat;
  const screen=label(rooms,frame.screen), fight=frame.fight;
  const act=n(frame.act,1), floor=n(frame.floor,0);
  const head=['尖塔 2 · 幕'+act+' 层'+floor+' · '+screen, '本机 '+frame.seat+'/'+frame.party.length+' 号位'];
  const activePowers=new Set(), section=new Map(), glossary=new Map(), details=new Map();
  // Only normalized, visible values can be retained for future comparisons.
  // Never cache model-visible action codes or an arbitrary incoming object.
  const state={actors:new Map(),round:null,phase:'',resources:null,hand:null,items:null,offers:''};
  function addDetail(name,text) {
    if (!name || !text) return;
    if (!details.has(name)) details.set(name,new Set());
    details.get(name).add(text);
  }
  function term(id,name,body) {
    if (!name || !body) return;
    if (!glossary.has(id)) glossary.set(id,{id,name,body,rule:stamp(name+'\0'+body)});
  }
  function tips(rows) {
    const names=new Set();
    for(const row of list(rows,24)) {
      const name=clean(row.name,96), body=clean(row.body);
      if (!name || !body) continue;
      const id=clean(row.id || '',192) || name;
      term('tip:'+id,name,body);
      names.add(name);
    }
    return [...names];
  }
  function item(raw,kind,owner) {
    const name=clean(raw.name,96) || '名称未显示', info=clean(raw.body,900);
    const title=name+(raw.amount===null?'':' '+n(raw.amount));
    if(kind!=='状态') term(kind+':'+name,name,info);
    const extra=tips(raw.tips).filter(t=>t!==name);
    // A generic definition (e.g. the non-upgraded form) must not
    // contradict the visible, current amount of an active power.
    if(kind==='状态'&&raw.amount!==null)activePowers.add(name);
    const note=extra.length?'〔'+extra.join('、')+'〕':'';
    if (info) addDetail(name,owner+' · '+title+'：'+info+note);
    const row={name,text:title+note};
    if(kind==='遗物'){
      row.amount=raw.amount;row.note=note;
      if(Object.hasOwn(raw,'counter'))row.counter=typeof raw.counter==='string'&&/^[A-Za-z]{1,24}$/.test(raw.counter)?raw.counter:'';
    }
    return row;
  }
  function actor(id,name,s,position='',targetable=null,intent='') {
    const who=id+' '+name+(position?'（'+position+'）':'')+(targetable===false?'〔不可指向〕':'');
    const hp=s.hp===null?null:n(s.hp), max=hp===null?null:n(s.max,0);
    const block=s.block===null?null:n(s.block,0);
    const powers=list(s.powers,96).map(x=>item(x,'状态',who));
    const line=who+'｜'+(hp===null?'生命未显示':'生命 '+hp+'/'+max)+(block===null?'':' 格挡 '+block)
      +(powers.length?'｜'+powers.map(p=>p.text).join('、'):'')+(intent?'｜意图 '+intent:'');
    state.actors.set(id,{id,name,position,targetable,hp,max,block,powers,intent,line});
    return line;
  }
  function card(raw,index) {
    const name=clean(raw.name,96)||'名称未显示', info=clean(raw.body,1000);
    const type=label(types,raw.type), target=label(targets,raw.target);
    check(raw.playable===null || typeof raw.playable==='boolean');
    const tags=tips(raw.tips).filter(t=>!info.includes(t));
    const slot=index+1, energy=cost(raw.cost), star=raw.star===null?'':cost(raw.star);
    const arrows=raw.shotArrows==null?null:n(raw.shotArrows,0);
    const shot=arrows===0?'〔射击× 当前无可用箭矢〕':arrows==null?'':'〔箭'+arrows+'〕';
    const detail=(info||'牌面说明未取得')+(tags.length?'〔'+tags.join('、')+'〕':'');
    const line=slot+'. '+name+' '+energy+'费'+(star?' '+star+'星':'')
      +' '+type+(target?'·'+target:'')+(raw.playable===false?'〔当前不可打出〕':'')+shot+'：'+detail;
    addDetail(name,line);
    return {slot,name,energy,star,type,target,playable:raw.playable,detail,line,shot,
      instance:raw.instance==null?null:n(raw.instance,1,2147483647)};
  }
  const party=frame.party.map(p=>actor((p.seat===frame.seat?'自己':'队友')+p.seat,clean(p.name,96)||'?',p.stats));
  section.set('party',party.join('\n'));
  if (fight!==null) {
    check(['Monster','Boss','Elite'].includes(frame.screen));
    state.orbs=require('./decisions').orbText(fight.orbs);
    state.orbQueue=require('./decisions').orbState(fight.orbs);
    state.ready=fight.ready===true&&!fight.partial&&fight.phase==='Play'&&fight.side==='Player'&&fight.ended===false;
    if(state.orbs)section.set('orbs',state.orbs);
    if(fight.osty)section.set('osty',actor('召唤物','奥斯提',fight.osty));
    state.round=n(fight.round,0);
    state.phase=label(sides,fight.side)+' · '+label(phases,fight.phase);
    head.push('第'+state.round+'回合 '+state.phase);
    check(typeof fight.battle==='string'&&/^[0-9a-f]{32}$/.test(fight.battle));
    const ids=new Set();
    const foes=list(fight.enemies,32).map(e=>{
      const id=n(e.id,1);
      check(!ids.has(id)&&typeof e.targetable==='boolean'&&typeof e.position==='string'&&
        /^(?:唯一可见|方位未确认|横向重叠|左|中|右|从左第(?:[1-9]|[12][0-9]|3[0-2]))$/.test(e.position));
      ids.add(id);
      const title=clean(e.name,96)||'名称未显示';
      const who='敌'+id+' '+title+'（'+e.position+'）';
      const actions=list(e.intents,12).map(intent=>{
        const label=clean(intent.label,64), name=clean(intent.title,96);
        const desc=clean(intent.body);
        const short=[name,label].filter(Boolean).join(' ');
        if (desc && name) addDetail(name,who+' · '+short+'：'+desc);
        return short || desc;
      }).filter(Boolean);
      return actor('敌'+id,title,e.stats,e.position,e.targetable,actions.join('、')||'未显示或无法核对');
    });
    section.set('enemies',foes.join('\n')||'当前未核见敌人');
    section.set('cost','能量 '+n(fight.energy,0)+'/'+n(fight.capacity,0)+(fight.stars===null?'':' 星 '+n(fight.stars,0))
      +'｜抽牌堆 '+n(fight.draw,0)+' 弃牌 '+n(fight.discard,0)+' 消耗 '+n(fight.exhaust,0));
    state.resources={energy:fight.energy,capacity:fight.capacity,stars:fight.stars,
      draw:fight.draw,discard:fight.discard,exhaust:fight.exhaust};
    const cards=list(fight.hand,32).map(card);
    check(typeof fight.partial==='boolean');
    const idsInHand=cards.map(c=>c.instance).filter(x=>x!==null);
    check(new Set(idsInHand).size===idsInHand.length);
    const text='手牌'+(fight.partial?'（仅已显示部分）':'')+'：'+(cards.length?'\n'+cards.map(c=>c.line).join('\n'):fight.partial?'未核见':'空');
    state.hand={cards,text,partial:fight.partial,identified:idsInHand.length===cards.length};
    if(!foes.length && fight.side==='Player' && fight.phase==='Play' && fight.ready===true &&
        fight.ended===false && !fight.partial && fight.ticket && cards.some(c=>c.playable===true&&(!c.target||c.target==='自己'))){
      state.setup='暂无可见敌人，仍可出牌：可用合法的无目标/自身牌布置能力或充能球；不代表战斗结束。';
      section.set('enemies',state.setup);
    }
    section.set('hand',text);
  } else if (frame.screen==='Reward') {
    const choices=list(frame.offers,32).map(card);
    state.offers='可见奖励牌：'+(choices.length?'\n'+choices.map(c=>c.line).join('\n'):'未核见');
    section.set('offers',state.offers);
  } else if(!player||!frame.menu) {
    head.push('仅房间概况');
  }
  const codes=[],labels=[];
  if(player&&frame.menu!=null){
    const m=frame.menu;
    const lines=list(m.info,256).map(s=>clean(s,1600)).filter(Boolean);
    const choices=list(m.choices,256);
    if(m.grid!=null){
      const g=m.grid,ids=new Set();
      check(typeof g.page==='string'&&/^[a-f0-9]{32}$/.test(g.page)&&typeof g.preview==='boolean');
      n(g.max,2,256);n(g.min,0,g.max);
      for(const x of list(g.selected,g.max)){
        n(x.instance,1,2147483647);check(!ids.has(x.instance)&&clean(x.name,96)===x.name&&!!x.name);
        ids.add(x.instance);
      }
      for(const x of choices)if(x.kind==='select'){
        n(x.pickId,1,999);
        check(!g.preview&&!ids.has(x.pickId));ids.add(x.pickId);
      }
      state.selection='已选 '+g.selected.length+'/'+g.max+
        (g.selected.length?'：'+g.selected.map(x=>x.name+'#'+x.instance).join('、'):'')+
        (g.preview?'；预览待确认':choices.some(c=>c.kind==='confirm')?'；可确认，尚未确认':'');
      if(!lines.some(x=>x.startsWith('已选 ')))lines.push(state.selection);
    }else check(!choices.some(x=>x.pickId!=null));
    const sphere=sphereState(frame),cells=new Set();
    check(choices.length?typeof m.ticket==='string'&&/^[a-f0-9]{32}$/.test(m.ticket):m.ticket===null);
    if(fight?.ticket && m.ticket)check(fight.ticket===m.ticket);
    for(const row of choices){
      check(kinds.has(row.kind));
      const text=clean(row.text,1600);
      check(text.length>0&&!text.endsWith('…〔截短〕'));
      const cell=sphere?.left && row.kind==='event' && sphereNumber(text);
      // A repeated select1 must never toggle that
      // card or silently choose the next copy after the list shrinks.
      const code=cell?'cell'+cell:row.kind+(row.pickId??codes.length+1);
      check(!codes.includes(code));
      codes.push(code);
      labels.push(text);
      if(cell){check(!cells.has(cell));cells.add(cell);}
      else lines.push(code+' · '+text);
      tips(row.tips);
    }
    if(cells.size){
      lines.push('格盘从左上起，向右再向下。· 已开，数字是雾格代号；用 choice:cell 加数字，如 cell'+cells.values().next().value+'。');
      for(let y=0;y<11;y++)lines.push(Array.from({length:11},(_,x)=>{
        const index=y*11+x+1;
        return cells.has(index)?index:'·';
      }).join(' '));
    }
    state.menu=(choices.length?'当前选择（spire_action）':'当前没有其他可执行项')+
      (lines.length?'\n'+lines.join('\n'):'');
    section.set('menu',state.menu);
  }
  const own=(arr,kind)=>list(arr,160).map(x=>item(x,kind,'自己'));
  const inventory=state.items={gold:n(frame.gold,0),relics:own(frame.relics,'遗物'),potions:own(frame.potions,'药水')};
  const names=rows=>rows.map(x=>x.text).join('、')||'无';
  section.set('items','金币 '+inventory.gold+'｜遗物 '+names(inventory.relics)+'｜药水 '+names(inventory.potions));
  // A new round is a delta, a new combat or seat isn't.
  const key=[run,act,floor,frame.screen,fight?.battle??'-',frame.party.length,player?frame.menu?.grid?.page:''].join('/');
  for(const t of glossary.values())if(activePowers.has(t.name)&&/\d/u.test(t.body))t.contextual=true;
  return {run,seat:frame.seat,floor,key,head:head.join('｜'),section,glossary,details,state,codes,labels,
    act,mapOpen:player&&frame.screen==='Map',atlas:player&&frame.screen==='Map'?frame.menu?.atlas:null};
}

function deckText(frame,page) {
  check(frame.v===1&&frame.status==='ok');
  const seat=n(frame.seat,1,4),cards=list(frame.deck,4000),offset=(page-1)*10;
  if(offset>=cards.length&&page!==1)return '这页超出当前牌组。';
  const lines=cards.slice(offset,offset+10).map((c,i)=>{
    const name=clean(c.name,96)||'名称未显示';
    return (i+offset+1)+'. '+name+' '+cost(c.cost)+'费'+(c.star===null?'':' '+cost(c.star)+'星')+
      ' '+label(types,c.type)+'：'+(clean(c.body,850)||'说明未取得');
  });
  return ['本机'+seat+'号位 · 永久牌组 '+cards.length+' 张（非抽牌顺序，编号不可操作） · 第'+page+'页',
    ...lines,...(offset+10<cards.length?['还有下一页：page '+(page+1)]:[])].join('\n');
}
module.exports={project,stamp,deckText,sphereState,sphereNumber};
