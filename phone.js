(() => {
  'use strict';
  const el = id => document.getElementById(id);
  const list = el('files'), active = el('active'), history = el('history');
  let version = Number(list.dataset.revision), timer, running=false, again=false, misses=0, lastHistory='';
  function filter() {
    const term=el('search').value.toLowerCase().trim();
    let visible=0;
    for (const row of list.children) {
      row.hidden=!!term && !row.querySelector('bdi').textContent.toLowerCase().includes(term);
      if (!row.hidden) visible++;
    }
    list.hidden=!visible;
    el('empty').hidden=visible>0;
    el('empty').textContent=list.children.length?'No files match your search.':'Waiting for more files from the PC…';
    el('search').hidden=list.children.length<6 && !term;
  }
  function renderJobs(data) {
    const current=data.jobs.filter(j=>j.live);
    el('transfers').hidden=!current.length;
    el('scope').textContent=data.shared?'All active transfers':'Your transfers';
    const ids=new Set(current.map(j=>j.id));
    for(const node of Array.from(active.children)) if(!ids.has(node.dataset.id)) node.remove();
    for(const j of current) {
      let node=el('x'+j.id);
      if(!node) {
        node=el('progress').content.firstElementChild.cloneNode(true);
        node.id='x'+j.id;
        node.dataset.id=j.id;
        node.querySelector('bdi').textContent=j.name;
        node.querySelector('.hold').onclick=()=>control(j.id,node.dataset.action,node);
        node.querySelector('.cancel').onclick=()=>control(j.id,'cancel',node);
        active.appendChild(node);
      }
      const paused=j.state==='Paused';
      node.dataset.action=paused?'resume':'pause';
      node.querySelector('.hold').textContent=paused?'Resume':'Pause';
      node.querySelector('.pct').textContent=j.percent+'%';
      node.querySelector('progress').value=j.percent;
      node.querySelector('small').textContent=j.amount;
      node.querySelector('.timing').textContent=paused?'Paused · Resume within 5 minutes':([j.speed,j.remaining].filter(Boolean).join(' · ')||'Sending…');
    }
    const done=data.jobs.filter(j=>!j.live).slice(0,8);
    el('recent').hidden=!done.length;
    const stamp=done.map(j=>j.id+j.state).join();
    if(stamp!==lastHistory) {
      lastHistory=stamp;
      el('count').textContent=done.length;
      history.textContent='';
      for(const j of done) {
        const line=document.createElement('div');
        const file=document.createElement('bdi'),state=document.createElement('strong');
        file.textContent=j.name; state.textContent=j.state;
        line.append(file,state); history.append(line);
      }
    }
  }
  async function control(id,action,row) {
    const buttons=row.querySelectorAll('button');
    buttons.forEach(b=>b.disabled=true);
    try {
      const res=await fetch('./control/'+id+'/'+action,{method:'POST',headers:{'X-Ferry':'1'},cache:'no-store'});
      if(!res.ok) throw new Error();
      el('notice').hidden=true;
    } catch(e) {
      el('notice').textContent='Couldn’t '+action+'. Check if the transfer is still active.';
      el('notice').hidden=false;
    } finally { buttons.forEach(b=>b.disabled=false); sync(); }
  }
  async function sync() {
    if(running) {again=true;return;}
    running=true;
    clearTimeout(timer);
    const abort=new AbortController();
    const timeout=setTimeout(()=>abort.abort(),5000);
    let delay=1400;
    try {
      const res=await fetch('./state/'+version,{cache:'no-store',signal:abort.signal});
      if(!res.ok)throw new Error();
      const d=await res.json();
      if(d.list!==null) {
        list.innerHTML=d.list;
        version=d.revision;
        el('summary').textContent=d.summary;
        el('zip').hidden=!d.zip;
        filter();
      }
      window.ferryResume?.update(d.jobs);
      renderJobs(d);
      misses=0;
      el('offline').hidden=true;
      el('status').textContent='Local transfer';
      if(d.jobs.some(j=>j.live)) delay=650;
    } catch(e) {
      if(++misses>1) {
        el('status').textContent='Disconnected';
        el('offline').hidden=false;
      }
      delay=2500;
    } finally {
      clearTimeout(timeout);
      running=false;
      if(!document.hidden) timer=setTimeout(sync,again?75:delay);
      again=false;
    }
  }
  // Assign each download a separate cancellation ticket.
  document.addEventListener('click',e=>{
    const a=e.target.closest('a[download]');
    if (!a || !a.matches('.row,.all'))return;
    const bytes=crypto.getRandomValues(new Uint8Array(16));
    a.search='?d='+Array.from(bytes,n=>n.toString(16).padStart(2,'0')).join('');
    el('notice').hidden=true;
    if (window.ferryResume && el('mode').value==='save') {
      e.preventDefault();
      window.ferryResume.start(a);
    }
    setTimeout(sync,200);
  });
  document.addEventListener('visibilitychange',()=>{if(document.hidden)clearTimeout(timer);else sync();});
  window.addEventListener('pageshow',sync);
  el('search').addEventListener('input',filter);
  el('retry').onclick=sync;
  el('iphone').hidden=!/iPhone|iPad|iPod/.test(navigator.userAgent);
  filter();
  sync();
})();
