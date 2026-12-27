importScripts('collect.js');
const store=chrome.storage.local;
const alarm='channels';
const feed='https://www.youtube.com/feed/channels';
const wait=ms=>new Promise(resolve=>setTimeout(resolve,ms));
let busy=false;
store.setAccessLevel({accessLevel:'TRUSTED_CONTEXTS'});

async function fingerprint(src){
    if(!/^https:\/\/[^/]+\.googleusercontent\.com\/|^https:\/\/yt3\.(ggpht\.com|googleusercontent\.com)\//.test(src||''))
        throw Error('Sprawdź, czy jesteś zalogowana/y w YouTube i widać zdjęcie profilu.');
    const hash=await crypto.subtle.digest('SHA-256',new TextEncoder().encode(src));
    return Array.from(new Uint8Array(hash)).join('.');
}

async function post(url,body,key){
    const headers={'Content-Type':'application/json',Accept:'application/json; profile="CamelCase"'};
    if(key)headers['X-Tasia-Channel-Sync']=key;
    const r=await fetch(url,{method:'POST',headers,body:JSON.stringify(body),credentials:'omit',
        redirect:'error',cache:'no-store',signal:AbortSignal.timeout(20000)});
    if(r.status===401||r.status===403)throw Error('Kod wygasł lub dostęp został cofnięty. Sparuj ponownie.');
    if(!r.ok)throw Error('Jellyfin zwrócił HTTP '+r.status+'. Sprawdź wersję wtyczki i limit 2000 kanałów.');
    return r.json();
}

async function pair({tab,base,code}){
    if(busy)throw Error('Poczekaj na zakończenie synchronizacji.');
    const [{result}]=await chrome.scripting.executeScript({target:{tabId:tab},func:()=>{
        if(location.origin!=='https://www.youtube.com'||location.pathname.replace(/\/$/,'')!=='/feed/channels')return '';
        return document.querySelector('#avatar-btn img')?.src?.split('=')[0]||'';
    }});
    const profile=await fingerprint(result);
    const {key}=await post(base+'/exchange',code);
    if(!/^[A-F0-9]{64}$/i.test(key))throw Error('Nieprawidłowa odpowiedź Jellyfina.');
    await store.set({device:{base,key,profile},mirror:false,message:'Połączono.'});
    await chrome.alarms.create(alarm,{periodInMinutes:720,delayInMinutes:720});
    void sync();
}

async function sync(){
    if(busy)return;
    busy=true;
    let tab,device;
    try{
        ({device}=await store.get('device'));
        if(!device)return;
        await store.set({message:'Odczytuję subskrypcje w tle…'});
        tab=await chrome.tabs.create({active:false,url:feed});
        let ready=false;
        for(let i=0;i<30;i++){
            await wait(1000);
            const t=await chrome.tabs.get(tab.id);
            if(t.status==='complete'&&t.url?.startsWith(feed)){ready=true;break}
        }
        if(!ready)throw Error('Nie udało się otworzyć subskrypcji. Sprawdź logowanie YouTube.');
        await wait(1800);
        const [{result}]=await chrome.scripting.executeScript({target:{tabId:tab.id},world:'MAIN',func:collect});
        if(!result||!result.rows?.length)throw Error('Nie odczytano kanałów. Lista w Jellyfinie pozostała bez zmian.');
        if(await fingerprint(result.avatar)!==device.profile)
            throw Error('Zmieniło się konto lub zdjęcie YouTube. Sprawdź profil i sparuj ponownie.');
        const rows=result.rows.map(([id,title])=>({id,title})).filter(c=>/^UC[\w-]{22}$/.test(c.id)&&typeof c.title==='string'&&c.title.length<=180);
        if(!rows.length)throw Error('Nie wykryto poprawnych kanałów.');
        const current=await store.get(['device','mirror']);
        if(current.device?.key!==device.key)return;
        const full=result.complete&&!result.skipped&&rows.length===result.rows.length;
        const answer=await post(device.base+'/push?mirror='+!!(current.mirror&&full),rows,device.key);
        if((await store.get('device')).device?.key===device.key)
            await store.set({message:new Date().toLocaleString('pl-PL')+' · odczytano '+rows.length+' · w synchronizacji '+answer.channels+(full?'':' · częściowy odczyt, bez usuwania')});
    }catch(e){
        if(device&&(await store.get('device')).device?.key===device.key)
            await store.set({message:'Synchronizacja wstrzymana. '+e.message});
    }finally{
        if(tab)try{
            const t=await chrome.tabs.get(tab.id);
            if(!t.active&&t.url?.startsWith(feed))await chrome.tabs.remove(tab.id);
        }catch{}
        busy=false;
    }
}

chrome.alarms.onAlarm.addListener(a=>{if(a.name===alarm)void sync()});
chrome.runtime.onStartup.addListener(async()=>{
    if((await store.get('device')).device&&!await chrome.alarms.get(alarm)){
        await chrome.alarms.create(alarm,{periodInMinutes:720,delayInMinutes:720});
        await sync();
    }
});
chrome.runtime.onMessage.addListener((msg,sender,reply)=>{
    if(sender.url!==chrome.runtime.getURL('popup.html'))return;
    (async()=>{
        if(msg.type==='pair')await pair(msg);
        if(msg.type==='sync')await sync();
        if(msg.type==='stop'){
            await chrome.alarms.clear(alarm);
            await store.clear();
        }
    })().then(()=>reply({ok:true}),e=>reply({ok:false,error:e.message}));
    return true;
});
