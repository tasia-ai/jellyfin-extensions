// Runs only after an action click. Read the channel cards rendered by YouTube.
async function collect(){
    if(location.origin!=='https://www.youtube.com'||location.pathname.replace(/\/$/,'')!=='/feed/channels')
        throw Error('Open the channels page');
    const seen=new Map(),unresolved=new Set(),top=scrollY;
    let stable=0,last='',complete=false;
    try{
        for(let step=0;step<120;step++){
            if(location.pathname.replace(/\/$/,'')!=='/feed/channels')throw Error('Page changed');
            for(const card of document.querySelectorAll('ytd-channel-renderer,ytd-grid-channel-renderer,yt-lockup-view-model')){
                const data=card.data?.channelRenderer||card.data||{};
                const anchor=card.querySelector('a[href^="/channel/"],a[href^="/@"],a[href^="https://www.youtube.com/channel/"]');
                const path=anchor?.pathname||'';
                const id=[data.channelId,data.navigationEndpoint?.browseEndpoint?.browseId,
                    data.contentId,card.getAttribute('channel-id'),path.split('/channel/')[1]?.split('/')[0]]
                    .find(value=>typeof value==='string'&&/^UC[\w-]{22}$/.test(value));
                if(!id){unresolved.add(path||card.textContent.slice(0,100));continue}
                unresolved.delete(path);
                const name=card.querySelector('#channel-title,#text.ytd-channel-name,.yt-lockup-metadata-view-model__title')?.textContent ||
                    data.title?.simpleText || data.title?.runs?.[0]?.text || anchor?.textContent || id;
                seen.set(id,String(name).replace(/\s+/g,' ').trim().slice(0,160)||id);
            }
            const signature=seen.size+':'+unresolved.size+':'+document.documentElement.scrollHeight;
            stable=signature===last?stable+1:0;last=signature;
            if(stable>=5){complete=true;break}
            window.scrollTo(0,document.documentElement.scrollHeight);
            await new Promise(resolve=>setTimeout(resolve,700));
        }
    }finally{window.scrollTo(0,top)}
    return {rows:[...seen],skipped:unresolved.size,complete};
}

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
