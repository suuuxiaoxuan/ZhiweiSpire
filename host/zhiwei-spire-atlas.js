'use strict';
// Map receipts are independent of combat/menu deltas. No tickets, commands,
// reveals behind question marks, or inference from room history.
const kinds=new Set(['?','商店','宝箱','营地','普通战','精英','首领','先古之民','未标明']);
const coord=n=>Number.isSafeInteger(n)&&n>=-99&&n<=999;
const compare=(a,b)=>a.row-b.row||a.col-b.col;
function decode(raw){
  if(!Array.isArray(raw)||!raw.length||raw.length>256)return;
  const nodes=new Map();
  let current='';
  for(const v of raw){
    if(!v||!coord(v.row)||!coord(v.col)||!kinds.has(v.kind)||typeof v.visited!=='boolean'||
      typeof v.here!=='boolean'||!Array.isArray(v.to)||v.to.length>32)return;
    const key=v.row+':'+v.col;
    if(nodes.has(key)||v.here&&current)return;
    if(v.here)current=key;
    nodes.set(key,{key,row:v.row,col:v.col,kind:v.kind,visited:v.visited,marked:v.marked===true,to:v.to});
  }
  const lines=new Map();
  for(const v of [...nodes.values()].sort(compare)){
    if(v.to.some(k=>k===v.key||!nodes.has(k))||new Set(v.to).size!==v.to.length)return;
    const to=v.to.map(k=>nodes.get(k)).sort(compare).map(n=>n.key);
    lines.set(v.key,v.key+v.kind+(v.marked?'★':'')+(v.visited?'✓':'')+(to.length?'→'+to.join(','):''));
  }
  const seen=new Set(),stack=new Set();
  function acyclic(k){
    if(seen.has(k))return true;
    if(stack.has(k))return false;
    stack.add(k);
    if(!nodes.get(k).to.every(acyclic))return false;
    stack.delete(k);seen.add(k);return true;
  }
  if([...nodes.keys()].every(acyclic))return {current,lines};
}
function full(a,live){
  return '〔幕'+a.act+(live?'全图':'上次所见地图，非实时')+'｜行:列→相连点，✓已走'+
    ([...a.lines.values()].some(v=>v.includes('★'))?'，★任务标记（如藏宝图）':'')+'〕'+
    (a.current?(live?'当前位置 ':'当时位置 ')+a.current:'位置未显示')+'\n'+[...a.lines.values()].join('；');
}
function mapView(board,events,id,args,cached){
  if(!board.mapOpen&&!args.map)return {};
  const act=board.act;
  const previous=events.findLast(e=>e.atlas?.act===act)?.atlas;
  if(!board.mapOpen){
    const remembered=cached?.run===board.run&&cached.act===act?cached:previous;
    return {text:remembered?full(remembered,false):'还没有本幕可回看的地图。'};
  }
  const now=decode(board.atlas);
  if(!now)return {text:args.map||args.full?'当前未取得有效全图，只列已核实的局面。':''};
  const atlas={act,run:board.run,...now,required:[id]};
  // Never subtract a graph whose full receipt or material changes have
  // disappeared from the visible context. Unchanged reads need no link.
  let i=0;
  if(previous)for(const e of events)if(e.id===previous.required[i])i++;
  if(args.full||args.map||!previous||i!==previous.required.length)
    return {text:full(atlas,true),atlas};
  const diff=[];
  if(now.current!==previous.current)diff.push(now.current?'当前位置 '+now.current:'位置未显示');
  for(const [k,line] of now.lines)if(line!==previous.lines.get(k)){
    const had=previous.lines.get(k)?.includes('★');
    diff.push(line+(line.includes('★')?'（任务标记，如藏宝图）':had?'（★不再显示）':''));
  }
  for(const k of previous.lines.keys())if(!now.lines.has(k))diff.push(k+'不再显示');
  if(!diff.length)return {};
  atlas.required=[...previous.required,id];
  return {text:'〔地图变化〕'+diff.join('；'),atlas};
}
module.exports={mapView};
