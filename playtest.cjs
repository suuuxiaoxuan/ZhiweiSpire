// Local manual testing, one handed-off seat. No prompt or game access on startup.
// node playtest.cjs --coop 2   OR   --solo
'use strict';
const fs=require('node:fs'), path=require('node:path');
const {createInterface}=require('node:readline');
const wire=require('./host/zhiwei-spire-pipe');
function release(){return path.join(__dirname,'host');}
// Serialize public benches, including the legacy solo entry. No resident
// listener or job server. An empty SQLite file holds only an OS file lock:
// no records, no stale PID after an interrupted terminal.
function claim(){
  const {DatabaseSync}=require('node:sqlite');
  const marker=path.join(fs.realpathSync(require('node:os').tmpdir()),'aibody-spire-local-seat-v1.sqlite');
  let db;
  try{
    try{fs.closeSync(fs.openSync(marker,'wx',0o600));}catch(e){if(e.code!=='EEXIST')throw e;}
    const st=fs.lstatSync(marker);
    if(!st.isFile()||st.nlink!==1||st.size!==0||st.isSymbolicLink())throw Error('invalid marker');
    db=new DatabaseSync(marker,{timeout:0});
    db.exec('BEGIN EXCLUSIVE');
    return ()=>db.close();
  }catch{
    db?.close();
    throw Error('本机公用席位已占用或无法锁定。请先退出另一个测试台。');
  }
}
function parse(argv){
  if(argv.length===1&&argv[0]==='--solo')return 1;
  if(argv.length===2&&argv[0]==='--coop'&&['2','3','4'].includes(argv[1]))return Number(argv[1]);
  throw Error('请明确选择 --solo 或 --coop 2（也可 3、4）。未连接。');
}
// Reader injection is for deterministic offline tests only.
function session(players,reader){
  if(![1,2,3,4].includes(players))throw Error('需要明确的本局人数。');
  const solo=players===1, mode=solo?'单人':'联机';
  const src=release();
  const {SpireReader}=require(path.join(src,'zhiwei-spire'));

  const {inspect,sameSeat,intentKey,available}=require(path.join(src,'zhiwei-spire-plan'));
  const real=reader==null;
  reader??=new SpireReader(undefined,'player');
  // No scheduler, model requests, app history or notifications. Waiting is a
  // bounded foreground read on a previously verified local session.
  const {decision,waitingLine,withoutPaint,recap}=require('./host/decisions');
  const {lobby,notes}=require('./host/lobby');
  const {setTimeout:sleep}=require('node:timers/promises');
  reader.watch={epoch:1,canWait:()=>true};
  const allowed=new Set(['spire_wait','spire_notes','spire_chat','spire_say','spire_state','spire_inspect','spire_play','spire_sequence','spire_action','spire_recap']);
  let report,deliveredReport;
  const metrics=[];
  const stats={decisionsSent:0,calls:0,reads:0,cardRequests:0,buttonRequests:0,submitted:0,decisions:0,waits:0,repeatViews:0,
    requests:0,notSubmitted:0,settled:0,unknown:0,followUps:0,waitReads:0,lastActionMs:0,outputBytes:0,inputBytes:0};
  let seatAct,afterBoss=false,graceUntil=0,notebook,waiting=false,lastBoard,lastView;
  let receipt='',receiptAt=0,canMerge=false,receiptRequest=0,follow;
  reader.localWait=()=>{canMerge=true;};
  reader.receipt=status=>{
    if(receipt!=='已受理待结算')return;
    receipt=status;
    stats[status==='已结算'?'settled':status==='已进入后续选择'?'followUps':'unknown']++;
    if(status==='已进入后续选择'&&lastBoard?.menu?.followUp)
      follow={...lastBoard.menu.followUp,request:receiptRequest};
    stats.lastActionMs=Math.round(performance.now()-receiptAt);
  };
  const team=reader.team??(real?wire.team:null),say=reader.say??(real?wire.say:null);
  let seat,token,closed='',busy=false,inCombat=false,gapFrom;
  const ctrl=new AbortController();
  const chat=lobby({team,say,players,current:()=>closed||gapFrom!==undefined?null:seat,signal:ctrl.signal});
  let unlock;
  function releaseSeat(){
    const fn=unlock;unlock=null;
    fn?.();
  }
  function close(reason='已停止'){
    closed||=reason;
    token=null;
    ctrl.abort();
    if(!busy)releaseSeat();
  }
  const read=reader.read.bind(reader);
  reader.read=async signal=>{
    token=null;
    if(closed)throw Error('stopped');
    stats.reads++;
    try{
      const b=await read(signal);
      lastBoard=null;
      // Release 160 also used "disconnected" for single-player act loads.
      // Drop the ticket immediately; never hide a gap from a running plan.
      // Only a new read in the already verified solo run can bind again.
      if(b?.status!=='ok')chat.invalidate();
      if(b?.status==='outside'&&b.v===1&&seat&&Array.isArray(b.party)&&sameSeat(seat,b)&&b.recap){
        const final=recap(b);
        if(final){
          report=final;
          close('本局结束。'+(final.id===deliveredReport?'':'\n'+final.text));throw Error('end');
        }
      }
      if(!solo&&seat&&(afterBoss||performance.now()<graceUntil||gapFrom!==undefined)&&b?.v===1&&['outside','transition'].includes(b.status)){
        gapFrom??=performance.now();
        if(performance.now()-gapFrom<20000)return {v:1,status:'transition'};
        close('转幕等待超时，需重新交棒。');throw Error('timeout');
      }
      if(solo&&b?.v===1&&seat&&(b.status==='outside'&&inCombat||b.status==='disconnected'&&!inCombat)){
        gapFrom??=performance.now();
        if(performance.now()-gapFrom<=4000)return {v:1,status:b.status};
      }
      if(b?.v===1&&(b.status==='transition'||seat&&b.status==='timeout'))return b;
      if(b?.status==='outside')close('本局已结束或尚未开局。');
      if(b?.status!=='ok'&&!closed)close('局面暂不可核对（'+(['no_seat','disconnected','oversize','timeout'].includes(b?.status)?b.status:'unknown')+'），停止本局。');
      if(closed)throw Error('stopped');
      if(!Array.isArray(b.party)||b.party.length!==players)
        close(solo?'不是单人局，停止测试。':'与指定的 '+players+' 人局不符，未接管。');
      if(closed)throw Error('stopped');
      inspect(b);
      if(seat&&!sameSeat(seat,b)){
        close('局或席位变化，不接下一局。');
        throw Error('seat');
      }
      seat??={run:b.run,seat:b.seat,locale:b.locale,party:b.party.map(p=>({name:p.name}))};
      notebook??=notes([seat.run,players,seat.seat,...seat.party.map(p=>p.name)].join('/'),real?
        path.join(process.env.LOCALAPPDATA||require('node:os').homedir(),'ZhiweiSpire','runs'):reader.notesRoot);
      if(seatAct!=null&&b.act===seatAct+1)graceUntil=performance.now()+20000;
      gapFrom=undefined;inCombat=!!b.fight;lastBoard=b;
      const summary=recap(b);
      if(summary)report=summary;
      afterBoss=b.screen==='Boss'||(afterBoss&&seatAct===b.act&&['Overlay','Reward','Map','Unassigned'].includes(b.screen));
      seatAct=b.act;
      token=b.fight?.ticket||b.menu?.ticket;
      return b;
    }catch(e){
      chat.invalidate();
      if(!closed&&seat&&!signal?.aborted&&e?.code==='timeout')return {v:1,status:'timeout'};
      close(mode+'局读数中断或版本不符。');throw e;
    }
  };
  for(const key of ['send','actions']){
    const send=reader[key].bind(reader);
    reader[key]=async(p,signal)=>{
      if(closed||!seat||!token||p.token!==token||signal.aborted)throw Error('no current decision');
      token=null;
      stats[key==='send'?'cardRequests':'buttonRequests']++;
      receiptAt=performance.now();
      let answer;
      try{answer=await send(p,signal);}
      catch(e){receipt='结果未知';stats.unknown++;throw e;}
      if(answer?.v===1&&answer.status==='submitted'){stats.submitted++;receipt='已受理待结算';}
      else if(answer?.v===1&&['invalid','expired','stale','blocked','unsupported','rejected','cancelled','declined'].includes(answer.status)){
        stats.notSubmitted++;receipt='未提交';
      }else{receipt='结果未知';stats.unknown++;}
      return answer;
    };
  }
  const turn=reader.turn([],{guard:()=>!closed});
  const run=(tool,args,initial)=>turn(tool,args,{signal:ctrl.signal,showFrame:true,initial,
    requestIndex:stats.calls+1,callId:(solo?'solo-':'coop-')+(++stats.calls)});
  function withCard(result,force=false){
    if(!lastBoard||closed||!notebook)return result;
    if(follow){
      const f=lastBoard.fight,r=lastBoard.recap;
      const log=f?.battle===follow.battle?f.settlement:r?.battle===follow.battle?r.settlement:null;
      if(log?.attempt===follow.attempt && log.serial===follow.serial+1 && log.finished===follow.instance){
        result+='\n〔#'+follow.request+' 原牌已结算〕';
        follow=null;
      }else if((f&&f.battle!==follow.battle)||log?.serial>follow.serial||log?.attempt>follow.attempt||
          f?.battle===follow.battle&&f.round!==follow.round){
        result+='\n〔#'+follow.request+' 原牌最终结果未核实，不重试〕';follow=null;
      }
    }
    const view=withoutPaint(lastBoard);
    if(lastView===view)stats.repeatViews++;
    else if(decision(lastBoard))stats.decisions++;
    lastView=view;
    const note=(force||lastBoard.screen==='Reward'||lastBoard.menu?.choices.some(x=>['select','buy','rest','map'].includes(x.kind)))&&notebook.show();
    if(report&&report.id!==deliveredReport){
      result+='\n'+report.text;
      deliveredReport=report.id;
    }
    return note?result+'\n'+note:result;
  }
  // Readiness is local to this decision, not an invitation to wait
  // through the end of the turn. No operation is queued behind a wait.
  async function wait(ms,readyOnly=false,args={}){
    const start=performance.now();
    let key,failures=0,origin=lastBoard;
    stats.waits++;waiting=true;
    try{
      while(!closed&&performance.now()-start<ms){
        let b;
        try{stats.waitReads++;b=await reader.read(ctrl.signal);}catch{return closed||'等候中断，未发操作。';}
        if(closed)return closed;
        if(b.status==='timeout')failures++;
        else failures=0;
        const wasReady=chat.ready;
        const news=b.status==='ok'?await chat.collect():'';
        const why=decision(b);
        let id=why&&(why==='出牌'&&b.fight?.actionScope&&available(b.fight)?intentKey(b):withoutPaint(b));
        let stop='';
        if(readyOnly && b.status==='ok'){
          origin??=b;
          const f=b.fight,o=origin.fight;
          if(origin.act!==b.act||origin.floor!==b.floor||origin.screen!==b.screen||
             o?.battle!==f?.battle||o?.round!==f?.round||o?.phase==='Select'&&f?.phase!=='Select'||
             origin.menu?.grid?.page!==b.menu?.grid?.page)
            stop='页面或回合已变，请重新决定';
          else if(f&&(f.ended||f.side==='Enemy'))stop='不在本机操作窗口';
          else if(f?.phase==='Select'&&!o?.ended&&o?.phase!=='Select'&&why)stop='等待选择';
          else if(why==='出牌'){
            if(!token)id='';
            else id=JSON.stringify([id,f.hand,f.orbs?.slots,f.enemies,b.party[b.seat-1].stats]);
          }
        }
        const unavailable=news===null&&wasReady;
        if(failures>=3||news||unavailable||stop||why==='需要人工核对'||(id&&key===id)){
          const idle=waitingLine(b);
          const state=await run('spire_state',idle&&!readyOnly?{}:args,b);
          const label=stop||(readyOnly&&why!=='需要人工核对'?'操作就绪 · ':'')+why;
          return withCard((news?'〔新队聊〕':unavailable?'〔队聊暂不可用〕':failures?'〔连续读取超时〕':'〔'+label+'〕')+'\n'+state+(news||''),!idle);
        }
        key=id;
        const delay=Math.min(readyOnly?65:why?95:300,Math.max(0,ms-(performance.now()-start)));
        try{await sleep(delay,undefined,{signal:ctrl.signal});}catch{return closed||'已取消等候。';}
      }
      // Discard the ticket, including the one held by turn(), on timeout.
      token=null;
      await run('spire_state',{},{v:1,status:'timeout'});
      return closed||'等候到时，未发操作；'+(failures?'':waitingLine(lastBoard))+'可继续等候或主动查看。';
    }finally{waiting=false;}
  }
  async function perform(command,request){
    if(closed)return closed;
    let {tool,...args}=command??{};
    if(tool==='wait_for_decision')tool='spire_wait';
    if(tool==='wait_for_ready'||tool==='spire_wait_ready'){tool='spire_state';args.waitReady=true;}
    if(tool==='spire_delta'){tool='spire_state';args.delta=true;}
    if(tool==='spire_brief'){tool='spire_state';args.brief=true;}
    if(!allowed.has(tool))return '未知工具，未执行。';
    if(!seat&&tool!=='spire_state')return '先用 spire_state 确认'+mode+'席位。';
    if(tool==='spire_chat')return chat.history(args);
    if(tool==='spire_say')return chat.speak(args);
    if(tool==='spire_notes')return notebook.update(args);
    if(tool==='spire_recap')return Object.keys(args).length?'复盘不接参数。':report?.text??'本次连接尚无已核见的战后复盘。';
    if(busy)return waiting?'正在等候，可发队聊，动作不排队。':'上一项还未完成，不排队。';
    const action=['spire_action','spire_sequence','spire_play'].includes(tool);
    if('wait' in args&&!action)return '仅出牌、连出或页面操作可合并 wait。';
    let readyMs;
    if(tool==='spire_state'){
      const modes=['brief','mini','delta'].filter(k=>k in args);
      if(modes.length>1||Object.keys(args).some(k=>k!=='timeoutMs'&&
        (!['waitReady','full','map',...modes].includes(k)||typeof args[k]!=='boolean')))
        return 'brief、mini、delta 三选一；与 full、map、waitReady 一样只接受布尔值。';
      if('timeoutMs' in args&&(!args.waitReady||!Number.isInteger(args.timeoutMs)||args.timeoutMs<100||args.timeoutMs>180000))
        return '仅 waitReady:true 可设 timeoutMs，范围 100–180000。';
      if(args.waitReady)readyMs=args.timeoutMs??12000;
      delete args.waitReady;delete args.timeoutMs;
      if(modes.length){
        reader.decisionBrief=args.brief===true;reader.mini=args.mini===true;
        reader.structured=args.delta===true;delete args[modes[0]];
      }
    }
    if(!seat&&Object.keys(args).some(k=>!['full','map'].includes(k)||typeof args[k]!=='boolean'))
      return '首次读数只接 full、map 两项布尔参数。';
    if(real&&!unlock){
      try{unlock=claim();}catch(e){close(e.message);return closed;}
    }
    busy=true;
    reader.viewRequest=request;
    try{
      if(readyMs)return await wait(readyMs,true,args);
      if(tool==='spire_wait'){
        if(Object.keys(args).some(k=>k!=='timeoutMs'&&k!=='full')||('full' in args&&typeof args.full!=='boolean')||
           ('timeoutMs' in args&&(!Number.isInteger(args.timeoutMs)||args.timeoutMs<100||args.timeoutMs>600000)))
          return 'timeoutMs 为 100–600000；full 只接受布尔值。';
        return await wait(args.timeoutMs??90000,false,args.full?{full:true}:{});
      }
      canMerge=false;
      if(action){receipt='';receiptRequest=request;}
      // A foreground continuation never implies an end-turn or a scheduler
      // request. A refusal, uncertain settlement or interrupted plan wins.
      reader.untilDecision=action&&args.wait===true;
      if(reader.untilDecision)delete args.wait;
      const sent=stats.cardRequests+stats.buttonRequests;
      if(action)stats.decisionsSent++;
      let result=await run(tool,args);
      if(action){
        if(receipt==='已受理待结算')reader.receipt('结果未知');
        if(stats.cardRequests+stats.buttonRequests===sent){receipt='未提交';stats.notSubmitted++;}
        result='〔'+(receipt||'结果未知')+'〕'+result;
        if(receipt==='已结算'&&canMerge&&!closed)return result+'\n'+await wait(90000);
        if(reader.untilDecision&&receipt==='已结算'&&seat&&!solo&&!closed&&gapFrom===undefined)
          result+=(await chat.collect()??'\n队聊暂不可用。');
      }
      if(seat&&!solo&&!closed&&gapFrom===undefined&&tool==='spire_state')
        result+=(await chat.collect()??'\n队聊暂不可用。');
      return closed?result+'\n'+closed:withCard(result,tool==='spire_state'&&args.full);
    }catch(e){close('本局中断，不重发。');throw e;}
    finally{busy=false;if(closed)releaseSeat();}
  }
  async function step(command){
    // Allocate before the first await. A fast chat reply may overtake a
    // pending action; its number is not a frame or an action capability.
    const request=++stats.requests;
    const {requestId,...body}=command??{};
    if('requestId' in Object(command)&&
      !(typeof requestId==='string'&&/^[A-Za-z0-9_-]{1,32}$/.test(requestId)||
        Number.isSafeInteger(requestId)&&requestId>=0))
      return '〔#'+request+'〕requestId 格式无效，未执行。';
    const tag='〔#'+request+(requestId==null?'':':'+requestId)+'〕';
    const start=performance.now(),before=stats.decisionsSent,reads=stats.reads,requests=stats.submitted;
    const pending=perform(body,request),ordinal=stats.decisionsSent;
    let result;
    try{result=tag+await pending;}
    catch{close('测试中断，不重试。');return tag+closed;}
    const inputBytes=Buffer.byteLength(JSON.stringify(command??{})),outputBytes=Buffer.byteLength(result);
    stats.inputBytes+=inputBytes;stats.outputBytes+=outputBytes;
    if(ordinal>before){
      metrics.push({request,decision:ordinal,inputBytes,outputBytes,reads:stats.reads-reads,submitted:stats.submitted-requests,
        ms:Math.round(performance.now()-start),receipt});
      if(metrics.length>32)metrics.shift();
    }
    return result;
  }
  return {step,close,get closed(){return !!closed;},stats:()=>({...stats,waiting,receipt,receiptRequest}),metrics:()=>metrics.slice()};
}
const help=[
  '只操作本机席位；先读局面，frame 可省略，绑定上条已见局面。每行一项决定，等回执再发。',
  '每个工具请求返回〔#序号〕；可加 requestId（1–32 位英文数字 _ -）作对照，不是局面码。',
  '{"tool":"spire_state"}  全景加 "full":true，回看本幕地图加 "map":true',
  '{"tool":"spire_inspect","name":"确切名称"}',
  '{"tool":"spire_play","frame":"1234abcd","card":1,"enemy":2}',
  '{"tool":"spire_sequence","frame":"1234abcd","cards":[{"card":1,"enemy":2},{"card":3}],"endTurn":true}',
  '{"tool":"spire_action","frame":"1234abcd","choice":"map1"}',
   'player 只指定目标。只投自己一票。动作串遇额外抽牌仅续可核原牌，不代结束。结果未知不重试。',
  '{"tool":"spire_brief"} 启用决策简报，spire_state 加 brief:false 恢复，full:true 临时展开。',
  '{"tool":"spire_delta"} 启用结构化战斗增量；spire_state 加 delta:false 恢复，full:true 看全。',
  '{"tool":"wait_for_ready","timeoutMs":12000} 同 spire_state 加 waitReady:true；只等当前动画，不跨回合，不排队发牌。',
  '{"tool":"wait_for_decision","timeoutMs":90000,"full":true} 同 spire_wait，最长 600 秒；full 只在需要决定时展开。动作可加 wait:true，不隐含结束；队聊、中断或未知立即返回。',
  '{"tool":"spire_state","mini":true} 极简战斗读数，false 还原，full:true 临时展开。{"tool":"spire_recap"} 回看最近一战，不动局面码。',
  '{"tool":"spire_notes","text":"本局战术"} 省略 text 只读，空串清空。',
  '{"tool":"spire_chat","limit":20} 查历史，可加 before 序号；队聊不占出牌锁。',
  '{"tool":"spire_say","name":"小星","text":"队伍短句"}  仅联机，先 spire_state 读取队聊。',
  'stats 仅本次计数，metrics 近32次决定的字节数与耗时（非模型 token）；quit 停止。'
].join('\n');
function cli(argv){
  let players;
  try{players=parse(argv);}catch(e){console.error(e.message);process.exitCode=2;return;}
  const s=session(players),rl=createInterface({input:process.stdin,terminal:false});
  function stop(){s.close();rl.close();process.stdin.pause();}
  process.once('SIGINT',stop);
  rl.once('close',()=>s.close());
  console.log('0.8.2 · '+players+' 人 · 未连接。进局交棒后发送 {"tool":"spire_state"}；help 查看用法。');
  rl.on('line',async line=>{
    if(line==='quit')return stop();
    if(line==='help')return console.log(help);
    if(line==='metrics')return console.log(JSON.stringify(s.metrics()));
    if(line==='stats')return console.log(JSON.stringify(s.stats()));
    let input;
    try{input=JSON.parse(line);}catch{return console.log('需要一行 JSON。');}
    try{console.log(await s.step(input));}
    catch{console.log('测试中断，不重试。');stop();}
    if(s.closed)stop();
  });
}
module.exports={session,release,parse,cli,claim};
if(require.main===module)cli(process.argv.slice(2));
