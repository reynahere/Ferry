(() => {
  'use strict';
  const $=id=>document.getElementById(id);
  const tasks=new Map(), box=$('recovery'), mode=$('mode');
  const supported=window.ReadableStream && window.AbortController && 'body' in Response.prototype;
  if(!supported) { mode.value='native'; mode.disabled=true; }
  function note() {
    $('modeinfo').textContent=mode.value==='native'
      ? 'Uses your browser’s download manager. Best for large files or low storage. Resume depends on the browser.'
      : 'Keep this tab open. If Wi-Fi drops, reconnect and tap Resume. The browser temporarily stores received data.';
  }
  mode.onchange=note; note();

  // One continuous request per attempt. Store blocks as Blobs so browsers can
  // back large parts with disk instead of one growing JavaScript byte array.
  const MB=1048576;
  const size=n=>n>=MB?(n/MB).toFixed(1)+' MB':n>=1024?(n/1024).toFixed(1)+' KB':n+' B';
  const key='ferry-parts:'+location.pathname;
  let database;
  function openCache() {
    if(database)return database;
    database=new Promise(resolve=>{
      try {
        const r=indexedDB.open('FerryDownloads',1);
        r.onupgradeneeded=()=>r.result.createObjectStore('parts');
        r.onblocked=r.onerror=()=>resolve(null);
        r.onsuccess=()=>resolve(r.result);
      } catch {resolve(null);}
    });
    return database;
  }
  // Only incomplete transfers are retained. Session storage binds the lookup
  // to this browser tab and the original session URL.
  function records() {
    try {return JSON.parse(sessionStorage.getItem(key)||'{}');} catch {return {};}
  }
  function record(t,remove) {
    try {
      const meta=records();
      if(remove) delete meta[t.ticket];
      else meta[t.ticket]={name:t.name,url:t.url,ticket:t.ticket,zip:t.zip,revision:t.revision,total:t.total,job:t.job,at:Date.now(),number:t.stored};
      if(Object.keys(meta).length)sessionStorage.setItem(key,JSON.stringify(meta));
      else sessionStorage.removeItem(key);
    }catch{}
  }
  function op(db,fn) {
    return new Promise((resolve,reject)=>{
      const tx=db.transaction('parts','readwrite');
      const request=fn(tx.objectStore('parts'));
      tx.oncomplete=()=>resolve(request.result);
      tx.onerror=tx.onabort=()=>reject(new Error('Storage unavailable'));
    });
  }
  async function clearCache(t) {
    t.final=true;
    record(t,true);
    try {
      const db=await openCache();
      if(db)await op(db,os=>os.delete(IDBKeyRange.bound([t.ticket,0],[t.ticket,Number.MAX_SAFE_INTEGER])));
    }catch{}
  }
  function checkpoint(t,blob,index) {
    if(t.noCache || t.final)return;
    t.writes=(t.writes||Promise.resolve()).then(async()=>{
      if(t.final || t.noCache)return;
      const db=await openCache();
      if(!db){t.noCache=true;return;}
      if(t.final)return;
      const stored=await blob.arrayBuffer();
      if(t.final)return;
      await op(db,os=>os.put(stored,[t.ticket,index]));
      if(!t.final) {t.stored=index+1;record(t,false);}
    }).catch(()=>{t.noCache=true;});
  }
  function notice(msg) { $('notice').hidden=false;$('notice').textContent=msg; }
  function discard(t) {
    clearTimeout(t.expiry);
    t.abort?.abort();
    tasks.delete(t.ticket); t.card?.remove(); t.parts=[];
    clearCache(t);
    if(t.link)setTimeout(()=>URL.revokeObjectURL(t.link),30000);
  }
  function card(t,message,button,action) {
    t.card?.remove();
    const node=document.createElement('article');node.className='box';
    const name=document.createElement('strong');name.textContent=t.name;
    const text=document.createElement('small');text.textContent=message;
    const actions=document.createElement('div');actions.className='actions';
    const primary=document.createElement(t.link?'a':'button');
    primary.textContent=button;
    if(t.link) {primary.href=t.link;primary.download=t.name;}
    else primary.onclick=action;
    const clear=document.createElement('button');clear.textContent=t.link?'Done':'Discard';clear.className='cancel';
    clear.onclick=()=>discard(t);
    actions.append(primary,clear);node.append(name,text,actions);box.prepend(node);t.card=node;
  }
  function failed(t) {
    clearTimeout(t.expiry);
    t.expiry=setTimeout(()=>{if(t.failed)discard(t);},1200000);
    t.failed=true;
    card(t,t.n?size(t.n)+' received. Reconnect to the same session to continue.':'Connection interrupted. Reconnect to the PC and try again.',t.n?'Resume':'Retry',()=>run(t));
  }
  function save(t) {
    const blob=new Blob(t.parts,{type:'application/octet-stream'});
    t.link=URL.createObjectURL(blob);
    clearCache(t);
    t.parts=[];
    card(t,'Transfer complete. If the download did not start, tap Save file.','Save file');
    t.card.querySelector('a').click();
    setTimeout(()=>{if(tasks.has(t.ticket))discard(t);},180000);
  }
  async function run(t) {
    if(t.running || t.final)return;
    t.card?.remove();t.failed=false;t.running=true;
    const controller=t.abort=new AbortController();
    const headers={'X-Ferry-Resume':'1'};
    if(t.n && t.zip) {
      headers['X-Ferry-Skip']=String(t.n);headers['X-Ferry-Version']=String(t.revision);
    } else if(t.n)headers.Range='bytes='+t.n+'-';
    let chunks=[],pending=0,last=Date.now();
    const flush=()=>{
      if(!pending || t.final)return;
      const b=new Blob(chunks);chunks=[];pending=0;
      const index=t.parts.push(b)-1;
      if(t.n>=MB || t.failed)checkpoint(t,b,index);
    };
    const watchdog=setInterval(()=>{
      if(t.paused)last=Date.now();
      else if(Date.now()-last>22000)controller.abort();
    },1500);
    try {
      if(!t.zip && t.total!=null && t.total===t.n) {save(t);return;}
      const r=await fetch(t.url,{headers,cache:'no-store',signal:controller.signal});
      if([404,409,410,416].includes(r.status)) {
        discard(t);
        if(r.status!==410)notice('This selection changed or expired. Start a new download.');
        return;
      }
      if(!r.ok)throw Error('Unavailable');
      t.job=r.headers.get('X-Ferry-Job');
      if(t.zip) {
        if(Number(r.headers.get('X-Ferry-Skip'))!==t.n)throw Error('ZIP offset mismatch');
        t.revision=r.headers.get('X-Ferry-Version');
      } else {
        const len=Number(r.headers.get('Content-Length'));
        if(t.n && (r.status!==206 || r.headers.get('Content-Range')!=='bytes '+t.n+'-'+(t.total-1)+'/'+t.total || len!==t.total-t.n))throw Error('Range mismatch');
        t.total=t.n+len;
      }
      const reader=r.body.getReader();
      while(!t.final) {
        const {done,value}=await reader.read();
        if(done) break;
        last=Date.now(); chunks.push(value); pending+=value.byteLength;t.n+=value.byteLength;
        if(pending>=4*MB)flush();
      }
      if(t.final)return;
      if(!t.zip && t.n!==t.total)throw Error('Partial response');
      flush();save(t);
    } catch(e) {
      if(!t.final) {
        controller.abort();t.failed=true;flush();failed(t);
      }
    } finally {clearInterval(watchdog);t.running=false;t.paused=false;}
  }
  async function restore() {
    for(const meta of Object.values(records())) {
      try {
        if(!meta || !/^[a-f0-9]{32}$/.test(meta.ticket) || !meta.url.startsWith(location.href.split('?')[0]))continue;
        const db=await openCache();
        if(!db || Date.now()-meta.at>1200000) { clearCache(meta);continue; }
        const parts=[];
        for(let i=0;i<meta.number;i++) {
          const block=await op(db,os=>os.get([meta.ticket,i]));
          if(!block)break;
          parts.push(new Blob([block]));
        }
        if(!parts.length || parts.length!==meta.number) {clearCache(meta);continue;}
        const t={...meta,parts,n:parts.reduce((n,b)=>n+b.size,0),stored:parts.length};
        tasks.set(t.ticket,t);
        failed(t);
      }catch{clearCache(meta);}
    }
  }
  window.ferryResume={
    start(a) {
      const existing=[...tasks.values()].find(t=>!t.final && new URL(t.url).pathname===a.pathname);
      if(existing) {if(existing.failed)run(existing);else $('transfers').scrollIntoView({block:'center'});return;}
      const t={ticket:new URL(a.href).searchParams.get('d'),name:a.download,url:a.href,zip:a.id==='zip',parts:[],n:0,stored:0};
      tasks.set(t.ticket,t);run(t);
    },
    update(jobs) {
      for(const j of jobs) {
        const t=tasks.get(j.ticket);
        if(!t || t.final || (t.job && t.job!==j.id))continue;
        t.paused=j.state==='Paused';
        if(j.state==='Canceled')discard(t);
        else if(j.retry && t.failed && t.retry!==j.retry){ t.retry=j.retry;run(t); }
      }
    }
  };
  restore();
})();
