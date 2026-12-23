'use strict';
const p=require('node:path');
const src=p.join(__dirname,'../host');
const {SpireReader}=require(p.join(src,'zhiwei-spire'));
const tip=()=>({id:'POWER.TEST',name:'易伤',body:'[gold]测试说明[/gold]：受到的攻击伤害增加。'});
const power=()=>({name:'易伤',amount:2,body:'本次剩余 2。',tips:[tip()]});
const stats=(hp=36)=>({hp,max:40,block:0,powers:[]});
const card=()=>({name:'测试牌',cost:'1',star:null,type:'Skill',target:'AnyEnemy',body:'施加 2 易伤。',playable:true,tips:[tip()]});
function sample() {
  return {v:1,status:'ok',run:'f'.repeat(32),locale:'zhs',act:1,floor:2,screen:'Monster',seat:2,
    party:[{name:'甲',seat:1,stats:stats()},{name:'乙',seat:2,stats:stats(39)}],
    gold:78,relics:[],potions:[],offers:[],
    fight:{battle:'e'.repeat(32),ticket:null,proposals:true,round:1,side:'Player',phase:'Play',energy:3,capacity:3,stars:null,draw:4,discard:2,exhaust:0,
      hand:[{...card(),instance:1},{...card(),instance:2}],partial:false,
      enemies:[{id:1,position:'唯一可见',targetable:true,name:'木桩',stats:{...stats(20),powers:[power()]},intents:[{title:'攻击',label:'6',body:'合成意图。'}]}]}};
}
function pair(id,text,name='spire_state') {
  return [{role:'assistant',content:[{type:'tool_use',id,name,input:{}}]},
    {role:'user',content:[{type:'tool_result',tool_use_id:id,content:[{type:'text',text}]}]}];
}
function setup() {
  let current=sample(), seq=0, count=0;
  const reader=new SpireReader(async()=>{count++;return current;});
  const history=[];
  const ask=async (args={},name='spire_state',ctx=history)=>{
    const id='local-'+(++seq);
    const result=await reader.turn(ctx)(name,args,{callId:id});
    history.push(...pair(id,result,name));
    return result;
  };
  return {reader,history,ask,get count(){return count;},get frame(){return current;},set frame(v){current=v;}};
}
module.exports={SpireReader,src,setup,pair,sample,card};
