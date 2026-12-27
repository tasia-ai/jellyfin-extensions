const start=document.querySelector('#start'),statusLine=document.querySelector('output'),download=document.querySelector('#download');
start.onclick=async()=>{
    start.disabled=true;download.hidden=true;
    if(download.href)URL.revokeObjectURL(download.href);
    statusLine.textContent='Wczytuję kolejne kanały…';
    try{
        const [tab]=await chrome.tabs.query({active:true,currentWindow:true});
        if(!/^https:\/\/www\.youtube\.com\/feed\/channels\/?(?:[?#]|$)/.test(tab.url))throw Error();
        const [{result}]=await chrome.scripting.executeScript({target:{tabId:tab.id},world:'MAIN',func:collect});
        const rows=result.rows.filter(([id,name])=>/^UC[\w-]{22}$/.test(id)&&typeof name==='string');
        statusLine.textContent='Zebrano '+rows.length+' · pominięto '+result.skipped+'. '+(result.complete?'Sprawdź liczbę przed importem.':'Osiągnięto limit czasu. Lista może być niepełna.');
        if(!rows.length||result.skipped)statusLine.textContent+=' Brakujące kanały możesz zaimportować z Google Takeout.';
        if(!rows.length)return;
        const csv=['Channel Id,Channel Url,Channel Title'];
        for(const [id,title] of rows){
            const name=title.replace(/[\x00-\x1f]/g,' ').trim().replace(/^[=+@-]/,"'$&").replace(/"/g,'""');
            csv.push(id+',https://www.youtube.com/channel/'+id+',"'+name+'"');
        }
        download.href=URL.createObjectURL(new Blob(['\ufeff'+csv.join('\r\n')],{type:'text/csv;charset=utf-8'}));
        download.hidden=false;
    }catch{statusLine.textContent='Otwórz listę subskrypcji w aktywnej karcie, odśwież ją i spróbuj ponownie.'}
    finally{start.disabled=false}
};

const el=id=>document.getElementById(id);
async function paint(){
    const {device,message,mirror}=await chrome.storage.local.get(['device','message','mirror']);
    el('setup').hidden=!!device;el('linked').hidden=!device;
    el('server').textContent=device?new URL(device.base).host+' · co 12 godzin':'';
    el('mirror').checked=!!mirror;
    statusLine.textContent=message||'';
}
el('pair').onclick=async()=>{
    try{
        const url=new URL(el('code').value.trim());
        if(!(/^https:$/.test(url.protocol)||(url.protocol==='http:'&&['127.0.0.1','localhost'].includes(url.hostname)))||
           !/\/TasiaYouTube\/Api\/sync\/[a-f0-9]{32}$/i.test(url.pathname)||!/^#[a-f0-9]{48}$/i.test(url.hash)||
           url.username||url.password||url.search)throw Error();
        const origins=[url.protocol+'//'+url.hostname+'/*','https://www.youtube.com/*'];
        if(!await chrome.permissions.request({origins}))return;
        if(!confirm('Wysyłać listę kanałów do '+url.origin+'?'))return;
        const [tab]=await chrome.tabs.query({currentWindow:true,active:true});
        el('pair').disabled=true;
        const code=url.hash.slice(1);url.hash='';
        const result=await chrome.runtime.sendMessage({type:'pair',base:url.href,code,tab:tab.id});
        if(!result.ok)statusLine.textContent=result.error;
        else {el('code').value='';await paint()}
    }catch{statusLine.textContent='Sprawdź kod, uprawnienia i adres Jellyfina.'}
    finally{el('pair').disabled=false}
};
el('mirror').onchange=()=>chrome.storage.local.set({mirror:el('mirror').checked});
el('now').onclick=()=>chrome.runtime.sendMessage({type:'sync'});
el('stop').onclick=()=>chrome.runtime.sendMessage({type:'stop'});
chrome.storage.onChanged.addListener(()=>paint());
paint();
