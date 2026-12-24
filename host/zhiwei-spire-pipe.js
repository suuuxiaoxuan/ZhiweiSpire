'use strict';
const net = require('node:net');
const PIPE = '\\\\.\\pipe\\ZhiweiSpire.Visible.v1';
const PROPOSE = '\\\\.\\pipe\\ZhiweiSpire.Propose.v1';
const DIRECT = '\\\\.\\pipe\\ZhiweiSpire.Direct.v1';
const DECK = '\\\\.\\pipe\\ZhiweiSpire.Deck.v1';
const MAX = 256 * 1024;

// No request bytes: connecting asks the mod for a single fresh scene frame.
// Caller-supplied names, context and game choices never cross this boundary.
async function receive(signal, connect = () => net.createConnection(PIPE), timeoutMs = 2850) {
  // Windows can have a short gap between successive single-client listeners.
  // Only a read that never connected may wait for the listener. No command
  // path, partial frame, connected read or expired budget enters this branch.
  const until=performance.now()+timeoutMs;
  try{return await exchange(signal,connect,timeoutMs,null);}
  catch(e){
    if(!e.unopened||until-performance.now()<=60||signal?.aborted)throw e;
    await new Promise(resolve=>setTimeout(resolve,50));
    const left=Math.floor(until-performance.now());
    if(left<=0)throw e;
    return exchange(signal,connect,left,null);
  }
}

// A desktop startup setting chooses the transport; the model has no mode,
// endpoint, command-text or confirmation field. The two protocols are disjoint.
function packet({token,card,enemy=0,player=0}) {
  if(typeof token!=='string'||!/^[0-9a-f]{32}$/.test(token)||
    !Number.isInteger(card)||card<1||card>32||!Number.isInteger(enemy)||enemy<0||enemy>999999||
    !Number.isInteger(player)||player<0||player>4||enemy&&player) throw Error('invalid proposal');
  return token+' '+card+' '+enemy+' '+player+'\n';
}

function propose(data,signal,connect=()=>net.createConnection(PROPOSE)) {
  return exchange(signal,connect,35000,packet(data));
}

function directPlay(data,signal,connect=()=>net.createConnection(DIRECT)) {
  return exchange(signal,connect,4500,'D1 '+packet(data));
}

function exchange(signal, connect, timeoutMs, request) {
  return new Promise((resolve, reject) => {
    let socket, done = false, size = 0;
    const parts = [];
    const abort = () => fail('cancelled');
    function close() {
      done = true;
      clearTimeout(timer);
      signal?.removeEventListener('abort', abort);
      socket?.destroy();
    }
    function fail(code,unopened=false) {
      if (done) return;
      close();
      reject(Object.assign(new Error('spire read failed'), {code,unopened}));
    }
    const timer = setTimeout(() => fail('timeout'), timeoutMs);
    if (signal?.aborted) return abort();
    signal?.addEventListener('abort', abort, {once:true});
    try { socket = connect(); } catch { return fail('offline'); }
    let connected=false;
    socket.once('connect', () => {connected=true;if(!done&&request!==null)socket.write(request,'ascii');});
    socket.once('error', e => fail('offline',request===null&&!connected&&!size&&
      e.syscall==='connect'&&['ENOENT','EBUSY'].includes(e.code)));
    socket.once('close', () => fail('incomplete'));
    socket.on('data', chunk => {
      if (done) return;
      size += chunk.length;
      if (size > (request === null ? MAX + 1 : 128)) return fail('oversize');
      parts.push(chunk);
      const end = chunk.indexOf(10);
      if (end < 0) return;
      if (end !== chunk.length - 1) return fail('incomplete');
      let value;
      try {
        value = JSON.parse(new TextDecoder('utf-8', {fatal:true}).decode(Buffer.concat(parts)));
      } catch { return fail('incomplete'); }
      close();
      resolve(value);
    });
  });
}

function readDeck(signal,connect=()=>net.createConnection(DECK)) {
  return exchange(signal,connect,2850,null);
}
function choose({token,option},signal,connect=()=>net.createConnection(DIRECT)) {
  if(typeof token!=='string'||!/^[a-f0-9]{32}$/.test(token)||
     !Number.isInteger(option)||option<1||option>256)throw Error('invalid choice');
  return exchange(signal,connect,4500,'A1 '+token+' '+option+'\n');
}
function team(signal,connect=()=>net.createConnection('\\\\.\\pipe\\ZhiweiSpire.Team.v1')){
  return exchange(signal,connect,850,null);
}
function validText(s){
  return typeof s==='string'&&s.length>0&&s===s.trim()&&s.isWellFormed()&&
    !/[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]/u.test(s)&&[...s].length<=80&&Buffer.byteLength(s)<=240;
}
function validName(s){return typeof s==='string'&&(s===''||/^[\p{L}\p{N}_·-]{1,16}$/u.test(s)&&s.length<=16&&Buffer.byteLength(s)<=48);}
function say({run,size,seat,text,name=''},signal,connect=()=>net.createConnection('\\\\.\\pipe\\ZhiweiSpire.Speech.v2')){
  if(!/^[a-f0-9]{32}$/.test(run)||!Number.isInteger(size)||size<2||size>4||
     !Number.isInteger(seat)||seat<1||seat>size||!validName(name)||!validText(text))throw Error('invalid team message');
  const nick=name?Buffer.from(name).toString('base64')+' ':'';
  return exchange(signal,connect,4500,(name?'S2 ':'S1 ')+run+' '+size+' '+seat+' '+nick+Buffer.from(text).toString('base64')+'\n');
}
module.exports = {team,say,validName,validText,receive,propose,directPlay,readDeck,choose};
